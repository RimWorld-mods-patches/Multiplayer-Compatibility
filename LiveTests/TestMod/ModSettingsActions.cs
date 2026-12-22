using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace LiveTests;

// Fixtures and state for the mod-settings cases: what a setting changes, made visible on both peers. The fixtures run
// as synchronized commands, so both peers start a case from the same state; the calls that change a setting run on one
// peer's interface, as a player's settings window does.
public static partial class Actions
{
    private const string LandformsSettingsType = "GeologicalLandforms.GeologicalLandformsSettings";

    private static void RegisterModSettings()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(BuildRoom));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SpawnVisitor));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SetHomeAt));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceMeal));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeDirt));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RoomColonies));
        RegisterSyncedSettings();
        StateGroups["rooms"] = RoomsState;
        StateGroups["room_beauty"] = RoomBeautyState;
        StateGroups["beauty_needs"] = BeautyNeedsState;
        StateGroups["room_colonies"] = _ => roomColonyReads;
        StateGroups["lords"] = LordsState;
        StateGroups["built"] = BuiltState;
        StateGroups["experience"] = ExperienceState;
        StateGroups["def_lists"] = DefListsState;
        StateGroups["map_tiles"] = MapTilesState;
        StateGroups["home"] = HomeState;
    }

    // Whether each named thing's cell is in the home area.
    private static object HomeState(JsonElement names)
    {
        var home = new Dictionary<string, object>();
        foreach (var name in Names(names))
        {
            var thing = NamedThing(name);
            home[name] = thing is { Spawned: true } ? thing.Map.areaManager.Home[thing.Position] : null;
        }

        return home;
    }

    /// <summary>
    /// Walls in the square of "radius" cells around the named thing "around" on every peer, and roofs it, so the thing
    /// stands in a closed room of (2 x radius + 1) cells square. The ring of walls goes one cell further out: what
    /// stands there or inside is removed, other than named things, and pawns there are moved out. For example
    /// {"around": "bed", "radius": 2, "stuff": "BlocksGranite"} makes a 5x5 bedroom.
    /// </summary>
    [DebugAction(Category, "Live: room", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void BuildRoomRequest()
    {
        var request = Request();
        var radius = Int(request, "radius", 2);
        Require(radius is >= 1 and <= 10, $"radius is 1 to 10 cells, not {radius}");
        var stuff = Str(request, "stuff") ?? "BlocksGranite";
        Require(DefDatabase<ThingDef>.GetNamedSilentFail(stuff) is { IsStuff: true }, $"{stuff} is no stuff");
        BuildRoom(Str(request, "around"), radius, stuff);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void BuildRoom(string around, int radius, string stuffName)
    {
        RequireSynchronized("Building a room must be synchronized");
        var center = NamedThing(around);
        Require(center is { Spawned: true }, $"{around} is not spawned");
        var map = center.Map;
        var outer = CellRect.CenteredOn(center.Position, radius + 1);
        Require(outer.InBounds(map), $"The room around {around} does not fit on the map");
        var keep = Named.ids.Values.ToHashSet();
        foreach (var cell in outer.Cells)
        {
            foreach (var thing in cell.GetThingList(map).ToList())
            {
                if ((thing is Pawn) || keep.Contains(thing.thingIDNumber) || !thing.def.destroyable)
                {
                    continue;
                }

                thing.Destroy();
            }

            if (cell.GetTerrain(map).passability != Traversability.Standable)
            {
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Concrete);
            }
        }

        // Pawns there would be walled in or under a wall: the first free cell outside, in GenRadial's fixed order.
        foreach (var pawn in outer.Cells.SelectMany(c => c.GetThingList(map).OfType<Pawn>()).ToList())
        {
            var free = GenRadial.RadialCellsAround(center.Position, radius + 12, false)
                .First(c => !outer.Contains(c) && c.InBounds(map) && c.Standable(map) && (c.GetFirstPawn(map) == null));
            pawn.Position = free;
            pawn.Notify_Teleported();
        }

        var stuff = DefDatabase<ThingDef>.GetNamed(stuffName);
        var walls = 0;
        foreach (var cell in outer.EdgeCells)
        {
            var wall = ThingMaker.MakeThing(ThingDefOf.Wall, stuff);
            wall.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(wall, cell, map);
            walls++;
        }

        foreach (var cell in outer.Cells)
        {
            map.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
        }

        Emit("room_built", new { around, radius, walls, cells = center.GetRoom()?.CellCount ?? 0 });
    }

    // Each named thing's room: its cells, its space score and the space stage that score reaches with the stages'
    // current thresholds, which a mod may have rewritten.
    private static object RoomsState(JsonElement names)
    {
        var rooms = new Dictionary<string, object>();
        foreach (var name in Names(names))
        {
            var thing = NamedThing(name);
            Require(thing is { Spawned: true }, $"{name} is not spawned");
            var room = thing.GetRoom();
            Require(room != null, $"{name} stands in no room");
            var space = room.GetStat(RoomStatDefOf.Space);
            rooms[name] = new Dictionary<string, object>
            {
                ["cells"] = room.CellCount,
                ["space"] = space.ToString("F1", CultureInfo.InvariantCulture),
                ["space_stage"] = RoomStatDefOf.Space.GetScoreStage(space)?.untranslatedLabel,
            };
        }

        return rooms;
    }

    // What the game holds for each named thing's room; asking makes it compute a room that changed, on this peer only.
    private static object RoomBeautyState(JsonElement names)
    {
        return Names(names).ToDictionary(n => n, n =>
        {
            var room = NamedThing(n).GetRoom();
            Require(room != null, $"{n} stands in no room");
            return (object)new Dictionary<string, object>
            {
                ["beauty"] = Number(room.GetStat(RoomStatDefOf.Beauty)),
                ["impressiveness"] = Number(room.GetStat(RoomStatDefOf.Impressiveness)),
                ["wealth"] = Number(room.GetStat(RoomStatDefOf.Wealth)),
                ["space"] = Number(room.GetStat(RoomStatDefOf.Space)),
                ["cleanliness"] = Number(room.GetStat(RoomStatDefOf.Cleanliness)),
                ["dirt"] = room.ContainedAndAdjacentThings.Count(t => t.def.defName == "Filth_Dirt"),
            };
        });
    }

    // What each named pawn sees now, and the beauty need that follows it slowly.
    private static object BeautyNeedsState(JsonElement names)
    {
        return Names(names).ToDictionary(n => n, n =>
        {
            var pawn = NamedPawn(n);
            var need = pawn.needs.beauty;
            Require(need != null, $"{n} has no need for beauty");
            BeautyUtility.FillBeautyRelevantCells(pawn.PositionHeld, pawn.MapHeld);
            var cells = BeautyUtility.beautyRelevantCells.Count;
            return (object)new Dictionary<string, object>
            {
                ["sees"] = Number(need.CurrentInstantBeauty()), ["level_now"] = Number(need.CurInstantLevel),
                ["level"] = need.CurLevel.ToString("R", CultureInfo.InvariantCulture), ["cells"] = cells,
            };
        });
    }

    private static string Number(float value)
    {
        return value.ToString("F3", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Puts one layer of dirt on "count" cells of the named thing "in"'s room, on every peer. For example
    /// {"in": "bed", "count": 10}.
    /// </summary>
    [DebugAction(Category, "Live: dirt", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DirtRequest()
    {
        var request = Request();
        MakeDirt(Str(request, "in"), Int(request, "count", 10));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeDirt(string inRoomOf, int count)
    {
        RequireSynchronized("Dirt must be made on every peer");
        var thing = NamedThing(inRoomOf);
        var room = thing.GetRoom();
        Require(room is { ProperRoom: true }, $"{inRoomOf} stands in no closed room");
        var dirt = DefDatabase<ThingDef>.GetNamed("Filth_Dirt");
        var cells = room.Cells.Where(c => c.Standable(thing.Map) && c.GetFirstThing(thing.Map, dirt) == null)
            .OrderBy(c => c.x).ThenBy(c => c.z).Take(count).ToList();
        Require(cells.Count == count, $"Only {cells.Count} cells of the room are free, not {count}");
        foreach (var cell in cells)
        {
            // Placed itself: the game's own way may refuse a floor, or put the dirt next to it.
            GenSpawn.Spawn(ThingMaker.MakeThing(dirt), cell, thing.Map);
        }

        Emit("dirt", new { cells = cells.Select(c => c.ToString()).ToArray() });
    }

    private static Dictionary<string, object> roomColonyReads;

    /// <summary>
    /// On every peer, gives a second colony "values" for the settings compat keeps for "mod", and reads the beauty of
    /// the named thing "in"'s room and what the named "pawn" sees: with each colony active, computed afresh each time,
    /// and with the map, then the pawn, the other colony's for a moment without the game being told. Then measures
    /// reads. For example {"mod": "a.b", "in": "bed", "pawn": "looker", "values": {"x": "True"}}.
    /// </summary>
    [DebugAction(Category, "Live: room colonies", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RoomColoniesRequest()
    {
        var request = Request();
        var values = request.GetProperty("values").EnumerateObject().ToList();
        RoomColonies(Str(request, "mod"), Str(request, "in"), Str(request, "pawn"), values.Select(v => v.Name).ToArray(),
            values.Select(v => v.Value.GetString()).ToArray());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RoomColonies(string mod, string inRoomOf, string pawnName, string[] names, string[] values)
    {
        RequireSynchronized("Both peers must give the colony its settings");
        var thing = NamedThing(inRoomOf);
        var room = thing.GetRoom();
        var pawn = NamedPawn(pawnName);
        var need = pawn.needs.beauty;
        var own = Find.FactionManager.OfPlayer;
        var other = new Faction { loadID = OtherColony, def = own.def };
        var reads = new Dictionary<string, object>();
        void Read(string when) => reads[when] = new Dictionary<string, object>
        {
            ["beauty"] = Number(room.GetStat(RoomStatDefOf.Beauty)),
            ["impressiveness"] = Number(room.GetStat(RoomStatDefOf.Impressiveness)),
            ["sees"] = Number(need.CurrentInstantBeauty()), ["level_now"] = Number(need.CurInstantLevel),
        };
        // Sets the field itself: the game is not to be told, and gets its own value back.
        void ReadWithOther(object holder, string when)
        {
            var field = Traverse.Create(holder).Field("factionInt");
            var before = field.GetValue();
            field.SetValue(other);
            try
            {
                // The first to ask about the room is not a stat but what it would become.
                room.GetRoomRoleIfBuildingPlaced(ThingDefOf.Bed);
                Read(when);
            }
            finally
            {
                field.SetValue(before);
            }
        }

        Read("own colony");
        FactionExtensions.PushFaction(null, other);
        try
        {
            AccessTools.Method("Multiplayer.Compat.SyncedModSettings:ChangeSettings")
                .Invoke(null, [mod, names, values, "test"]);
            room.Notify_BedTypeChanged();
            Read("other colony looks first");
        }
        finally
        {
            FactionExtensions.PopFaction();
        }

        Read("own colony looks second");
        room.Notify_BedTypeChanged();
        Read("own colony looks first");

        ReadWithOther(thing.Map.Parent, "map is the other colony's");
        room.GetRoomRoleIfBuildingPlaced(ThingDefOf.Bed);
        Read("map is the own colony's again");
        ReadWithOther(pawn, "pawn is the other colony's");
        roomColonyReads = reads;
        Emit("room_colonies", new
        {
            reads,
            stat_ns = Measure(200000, () => room.GetStat(RoomStatDefOf.Beauty)),
            need_ns = Measure(2000, () => _ = need.CurInstantLevel),
        });
    }

    // Nanoseconds for one call.
    private static double Measure(int rounds, Action call)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < rounds; i++)
        {
            call();
        }

        return watch.Elapsed.TotalMilliseconds * 1e6 / rounds;
    }

    /// <summary>
    /// Spawns "name", a member of the first civil outlander faction by load ID (one is added, hidden, when the world
    /// has none), made neutral to the colony if it was hostile, "distance" cells or a little more from the named thing
    /// "near", on every peer, and gives it a visitor lord, as a visitor group's arrival does, whose chill spot is the
    /// cell it stands on. For example {"name": "visitor", "near": "spot", "distance": 12}.
    /// </summary>
    [DebugAction(Category, "Live: visitor", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnVisitorRequest()
    {
        var request = Request();
        SpawnVisitor(Str(request, "name"), Str(request, "near"), Int(request, "distance", 12));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnVisitor(string name, string near, int distance)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name ?? "A visitor without a name"} already exists");
        var center = NamedThing(near);
        Require(center is { Spawned: true }, $"{near} is not spawned");
        var faction = Find.FactionManager.AllFactionsListForReading
            .Where(f => (f.def == FactionDefOf.OutlanderCivil) && !f.defeated)
            .OrderBy(f => f.loadID)
            .FirstOrDefault();
        if (faction == null)
        {
            // A world may have none, such as the suites' seeded worlds: one is added as world generation makes it,
            // hidden, so no settlement of it appears on the world map.
            var parms = new FactionGeneratorParms(FactionDefOf.OutlanderCivil, hidden: true);
            faction = FactionGenerator.NewGeneratedFaction(parms);
            Find.FactionManager.Add(faction);
        }

        // A visit needs a faction at peace with the colony.
        if (faction.HostileTo(Faction.OfPlayer))
        {
            faction.SetRelationDirect(Faction.OfPlayer, FactionRelationKind.Neutral, false);
        }

        var kind = faction.def.basicMemberKind ?? PawnKindDefOf.Villager;
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction));
        var cell = FreeCellAt(center, distance, distance + 6);
        GenSpawn.Spawn(pawn, cell, center.Map);
        LordMaker.MakeNewLord(faction, new LordJob_VisitColony(faction, cell), center.Map, [pawn]);
        Named.ids[name] = pawn.thingIDNumber;
        Emit("spawned", new
        {
            name, id = pawn.thingIDNumber, faction = faction.GetUniqueLoadID(), cell = cell.ToString(),
        });
    }

    // Each named pawn's lord: its job, the chill spot a visit keeps, its current toil and where it leads its pawns.
    private static object LordsState(JsonElement names)
    {
        var lords = new Dictionary<string, object>();
        foreach (var name in Names(names))
        {
            var pawn = NamedThing(name) as Pawn;
            Require(pawn != null, $"{name} is not a pawn");
            var lord = pawn.GetLord();
            if (lord == null)
            {
                lords[name] = null;
                continue;
            }

            var chill = Traverse.Create(lord.LordJob).Field("chillSpot");
            lords[name] = new Dictionary<string, object>
            {
                ["job"] = lord.LordJob.GetType().Name,
                ["chill_spot"] = chill.FieldExists() ? chill.GetValue()?.ToString() : null,
                ["toil"] = lord.CurLordToil?.GetType().Name,
                ["flag"] = lord.CurLordToil?.FlagLoc.ToString(),
            };
        }

        return lords;
    }

    // Each named pawn's experience in every skill, by skill def, with what its levels took.
    private static object ExperienceState(JsonElement names)
    {
        return Names(names).ToDictionary(n => n, n => NamedPawn(n).skills.skills
            .ToDictionary(s => s.def.defName, s => s.XpTotalEarned + s.xpSinceLastLevel));
    }

    // What stands of each building def on the maps: the finished building, its blueprint or its frame, with its cell,
    // and whether it is to be deconstructed.
    private static object BuiltState(JsonElement names)
    {
        var built = new Dictionary<string, object>();
        foreach (var name in Names(names))
        {
            var defs = new[] { name, "Frame_" + name, "Blueprint_" + name };
            built[name] = Find.Maps.OrderBy(m => m.uniqueID)
                .SelectMany(m => m.listerThings.AllThings.Where(t => defs.Contains(t.def.defName))
                    .OrderBy(t => t.thingIDNumber)
                    .Select(t => $"{t.def.defName} {t.Position}"
                        + (m.designationManager.DesignationOn(t, DesignationDefOf.Deconstruct) != null
                            ? " to deconstruct" : "")))
                .ToArray();
        }

        return built;
    }

    /// <summary>
    /// Builds "def" on the cell of the named thing "at" from this peer's interface, as a player does with the architect
    /// menu. For example {"def": "TradingSpot", "at": "log"}.
    /// </summary>
    [DebugAction(Category, "Live: build", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void Build()
    {
        RequireInterface("Build from the interface, like a player");
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { category: ThingCategory.Building }, $"{Str(request, "def")} is no building");
        var at = NamedThing(Str(request, "at"));
        Require(at is { Spawned: true }, $"{Str(request, "at")} is not spawned");
        var designator = new Designator_Build(def);
        var accepted = designator.CanDesignateCell(at.Position);
        Require(accepted.Accepted, $"{def.defName} cannot be built at {at.Position}: {accepted.Reason}");
        designator.DesignateSingleCell(at.Position);
        Emit("build", new { def = def.defName, cell = at.Position.ToString() });
    }

    /// <summary>
    /// Takes the cell of the named thing "at" into the home area, or with "home": false out of it, on every peer. For
    /// example {"at": "far potatoes", "home": false}.
    /// </summary>
    [DebugAction(Category, "Live: home", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SetHomeAtRequest()
    {
        var request = Request();
        var home = !request.TryGetProperty("home", out var value) || value.GetBoolean();
        SetHomeAt(Str(request, "at"), home);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetHomeAt(string at, bool home)
    {
        RequireSynchronized("Areas set up a fixture, so they must be synchronized");
        var thing = NamedThing(at);
        Require(thing is { Spawned: true }, $"{at} is not spawned");
        thing.Map.areaManager.Home[thing.Position] = home;
        Emit("home_set", new { at, cell = thing.Position.ToString(), home });
    }

    /// <summary>
    /// Makes "name", one meal of "def" cooked from "ingredients" (comma-separated thing defs), on every peer, and puts
    /// it down: "distance" cells or a little more from the named thing "near", or with "onto" on the named meal's cell,
    /// as a hauler puts one down, where it joins that stack if the game lets the two stack. The event says whether it
    /// did. For example {"name": "meal b", "def": "MealFine", "ingredients": "RawPotatoes,Meat_Cow", "onto": "meal a"}.
    /// </summary>
    [DebugAction(Category, "Live: meal", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlaceMealRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def?.HasComp(typeof(CompIngredients)) == true, $"{Str(request, "def")} is no meal with ingredients");
        var ingredients = Str(request, "ingredients") ?? "";
        foreach (var ingredient in ingredients.Split(','))
        {
            Require(DefDatabase<ThingDef>.GetNamedSilentFail(ingredient) != null, $"Unknown ingredient {ingredient}");
        }

        Require((Str(request, "near") == null) != (Str(request, "onto") == null), "Give either \"near\" or \"onto\"");
        PlaceMeal(Str(request, "name"), def.defName, ingredients, Str(request, "near"), Int(request, "distance", 3),
            Str(request, "onto"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceMeal(string name, string defName, string ingredients, string near, int distance,
        string onto)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name ?? "A meal without a name"} already exists");
        var meal = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(defName));
        var comp = meal.TryGetComp<CompIngredients>();
        comp.ingredients.Clear();
        foreach (var ingredient in ingredients.Split(','))
        {
            comp.RegisterIngredient(DefDatabase<ThingDef>.GetNamed(ingredient));
        }

        var anchor = NamedThing(onto ?? near);
        Require(anchor is { Spawned: true }, $"{onto ?? near} is not spawned");
        var cell = onto != null ? anchor.Position : FreeCellAt(anchor, distance, distance + 6);
        Require(GenPlace.TryPlaceThing(meal, cell, anchor.Map, ThingPlaceMode.Near, out var placed), $"{name} found "
            + $"no cell");
        var joined = !ReferenceEquals(placed, meal);
        if (!joined)
        {
            placed.SetForbidden(true, false);
            Named.ids[name] = placed.thingIDNumber;
        }

        Emit("meal_placed", new
        {
            name, joined, id = placed.thingIDNumber, cell = placed.Position.ToString(), stack = placed.stackCount,
        });
    }

    /// <summary>
    /// Calls "method", an instance method of the <c>Mod</c> class of the mod "mod" (a package ID), on this peer only,
    /// as its settings window does, and writes the mod's settings when "write" is true. "args" are strings, each
    /// converted to its parameter's type: a def by its name, a bool, a number or a string. The event holds what the
    /// method returned. For example {"mod": "stevezero.fullarmorhandsfeet", "method": "ApplySettingsItem", "args":
    /// ["Apparel_PowerArmor", "false", "true"], "write": true}.
    /// </summary>
    [DebugAction(Category, "Live: mod call", allowedGameStates = AllowedGameStates.Playing)]
    public static void ModCall()
    {
        RequireInterface("Change settings from the interface, like a player");
        var request = Request();
        var mod = ModHandle(Str(request, "mod"));
        var name = Str(request, "method");
        var args = request.TryGetProperty("args", out var list)
            ? list.EnumerateArray().Select(a => a.GetString()).ToArray()
            : [];
        var method = AccessTools.GetDeclaredMethods(mod.GetType())
            .FirstOrDefault(m => (m.Name == name) && !m.IsStatic && (m.GetParameters().Length == args.Length));
        Require(method != null, $"{mod.GetType().Name} has no instance method {name} taking {args.Length} arguments");
        var values = method.GetParameters().Select((p, i) => ConvertArg(p.ParameterType, args[i])).ToArray();
        var result = method.Invoke(mod, values);
        if (Flag(request, "write"))
        {
            mod.WriteSettings();
        }

        Emit("mod_called", new
        {
            mod = mod.Content.PackageIdPlayerFacing, method = name, args, result = result?.ToString(),
        });
    }

    private static object ConvertArg(Type type, string text)
    {
        if (typeof(Def).IsAssignableFrom(type))
        {
            var def = GenDefDatabase.GetDefSilentFail(type, text, false);
            Require(def != null, $"No {type.Name} {text}");
            return def;
        }

        return type == typeof(string) ? text : Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
    }

    /// <summary>Lets this peer's game log its full number of messages again, before it stops to avoid spam.</summary>
    [DebugAction(Category, "Live: renew log", allowedGameStates = AllowedGameStates.Playing)]
    public static void RenewLog()
    {
        Log.ResetMessageCount();
        Emit("log_renewed", new { });
    }

    /// <summary>
    /// On this peer only, as a player does in Geological Landforms' landforms tab: disables the landforms "disable"
    /// (their IDs, or "all" for every landform a world tile can have), or enables every landform with "disable": [],
    /// then applies the change as the tab does and writes the settings. For example {"disable": ["all"]}.
    /// </summary>
    [DebugAction(Category, "Live: landforms", allowedGameStates = AllowedGameStates.Playing)]
    public static void Landforms()
    {
        RequireInterface("Change settings from the interface, like a player");
        var request = Request();
        Require(request.TryGetProperty("disable", out var list), "Say which landforms to \"disable\"");
        var settingsType = AccessTools.TypeByName(LandformsSettingsType);
        Require(settingsType != null, "Geological Landforms is not loaded");
        var modType = AccessTools.TypeByName("GeologicalLandforms.GeologicalLandformsMod");
        var settings = AccessTools.Field(modType, "Settings").GetValue(null);
        Require(settings != null, "Geological Landforms has no settings yet");
        var disabled = (IList<string>)AccessTools.Property(settingsType, "CurrentlyDisabledLandforms")
            .GetValue(settings);
        var ids = list.EnumerateArray().Select(e => e.GetString()).ToList();
        if (ids.Contains("all"))
        {
            ids = AllLandformIds();
        }

        disabled.Clear();
        foreach (var id in ids)
        {
            disabled.Add(id);
        }

        // What the landforms tab does when a row changes.
        AccessTools.Method(settingsType, "ApplyExclusions").Invoke(settings, [true, true]);
        var customization = AccessTools.TypeByName("GeologicalLandforms.TileMutatorsCustomization");
        AccessTools.Method(customization, "RefreshCustomization").Invoke(null, []);
        AccessTools.Method(AccessTools.TypeByName("MapPreview.MapPreviewAPI"), "NotifyWorldChanged").Invoke(null, []);
        ((ModSettings)settings).Write();
        Emit("landforms", new { disabled = disabled.ToArray() });
    }

    // Every landform a world tile can be given: those with a world tile requirement, as the landforms tab lists them.
    private static List<string> AllLandformIds()
    {
        var manager = AccessTools.TypeByName("GeologicalLandforms.GraphEditor.LandformManager");
        var landforms = (IDictionary)AccessTools.Property(manager, "LandformsById").GetValue(null);
        var ids = new List<string>();
        foreach (DictionaryEntry entry in landforms)
        {
            if (Traverse.Create(entry.Value).Property("WorldTileReq").GetValue() != null)
            {
                ids.Add((string)entry.Key);
            }
        }

        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    // Def fields that hold a list of defs, which the "defs" group shows only as the list's type: each as the defs'
    // names in order. Keyed "ThingDef/Apparel_PowerArmor/apparel.bodyPartGroups".
    private static object DefListsState(JsonElement entries)
    {
        var found = new Dictionary<string, object>();
        foreach (var entry in entries.EnumerateArray())
        {
            var type = GenTypes.GetTypeInAnyAssembly(Str(entry, "def") ?? "");
            Require((type != null) && typeof(Def).IsAssignableFrom(type), $"No def type {Str(entry, "def")}");
            var def = GenDefDatabase.GetDefSilentFail(type, Str(entry, "name") ?? "", false);
            Require(def != null, $"No {type.Name} {Str(entry, "name")}");
            var path = Str(entry, "field");
            object current = def;
            foreach (var segment in path.Split('.'))
            {
                Require(current != null, $"{path} of {def.defName} is null before {segment}");
                current = Traverse.Create(current).Field(segment).GetValue();
            }

            found[$"{type.Name}/{def.defName}/{path}"] = current is IEnumerable items
                ? string.Join(", ", items.Cast<object>().Select(i => i is Def d ? d.defName : i?.ToString()))
                : current?.ToString();
        }

        return found;
    }

    // Each named map's world tile: its tile mutators, Geological Landforms' landforms on it when that mod is loaded,
    // and the hash of the terrain the map was generated with.
    private static object MapTilesState(JsonElement names)
    {
        var maps = new Dictionary<string, object>();
        foreach (var name in Names(names))
        {
            var map = MapByName(name);
            var tile = map.Tile;
            var info = AccessTools.TypeByName("GeologicalLandforms.WorldTileInfo");
            var tileInfo = info == null
                ? null
                : AccessTools.Method(info, "Get", [typeof(int), typeof(bool)]).Invoke(null, [tile.tileId, true]);
            var landforms = tileInfo == null
                ? null
                : Traverse.Create(tileInfo).Property("Landforms").GetValue() as IEnumerable;

            maps[name] = new Dictionary<string, object>
            {
                ["tile"] = tile.tileId,
                ["mutators"] = string.Join(", ", Find.WorldGrid[tile].Mutators.Select(m => m.defName)),
                ["landforms"] = landforms == null
                    ? null
                    : string.Join(", ", landforms.Cast<object>()
                        .Select(l => (string)Traverse.Create(l).Property("Id").GetValue())),

                ["terrain_hash"] = StartingGameSetup.TerrainHash(map),
            };
        }

        return maps;
    }
}
