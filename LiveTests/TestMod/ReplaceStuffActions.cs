using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Fixtures for Replace Stuff's cases: buildings of a given stuff at fixed offsets from each other, and names for the
// frames and blueprints the mod puts on a named thing's cell. They run as synchronized commands, so both peers start a
// case from the same layout.
public static partial class Actions
{
    private static void RegisterReplaceStuff()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SpawnStuffed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(NameAt));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DropNamed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RoofAround));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeFogPocket));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(UnfogAt));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeBridgePocket));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(CancelNamed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(TagReplaceable));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SetStorage));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SpawnOver));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(WorkOff));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SetSkill));
    }

    /// <summary>
    /// Sets the named pawn "pawn"'s skill "skill" to "level" (0 to 20) on every peer, without a passion, so a case's
    /// worker works at a known speed rather than the one a generated colonist happens to have. For example {"pawn":
    /// "builder", "skill": "Construction", "level": 20}.
    /// </summary>
    [DebugAction(Category, "Live: skill", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SkillRequest()
    {
        var request = Request();
        Require(NamedThing(Str(request, "pawn")) is Pawn { skills: not null }, $"{Str(request, "pawn")} is not a pawn with skills");
        Require(DefDatabase<SkillDef>.GetNamedSilentFail(Str(request, "skill") ?? "") != null, $"Unknown skill {Str(request, "skill")}");
        var level = Int(request, "level", SkillRecord.MaxLevel);
        Require(level is >= SkillRecord.MinLevel and <= SkillRecord.MaxLevel,
            $"level is {SkillRecord.MinLevel} to {SkillRecord.MaxLevel}, not {level}");
        SetSkill(Str(request, "pawn"), Str(request, "skill"), level);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetSkill(string pawnName, string skillName, int level)
    {
        RequireSynchronized("Skills set up a fixture, so they must be synchronized");
        var skill = ((Pawn)NamedThing(pawnName)).skills.GetSkill(DefDatabase<SkillDef>.GetNamed(skillName));
        Require(!skill.TotallyDisabled, $"{pawnName} cannot learn {skillName}");
        skill.Level = level;
        skill.xpSinceLastLevel = 0f;
        skill.passion = Passion.None;
        Emit("skill_set", new { pawn = pawnName, skill = skillName, level = skill.Level });
    }

    /// <summary>
    /// Turns the work type "work" off, priority 0, for every free player colonist on every map, on every peer, so a
    /// colonist made after it is the only one doing that work. For example {"work": "Construction"}.
    /// </summary>
    [DebugAction(Category, "Live: work off", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void WorkOffRequest()
    {
        var work = Str(Request(), "work");
        Require(DefDatabase<WorkTypeDef>.GetNamedSilentFail(work ?? "") != null, $"Unknown work type {work}");
        WorkOff(work);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WorkOff(string workName)
    {
        RequireSynchronized("Work settings set up a fixture, so they must be synchronized");
        var work = DefDatabase<WorkTypeDef>.GetNamed(workName);
        var colonists = Find.Maps.SelectMany(m => m.mapPawns.FreeColonistsSpawned)
            .Where(p => (p.workSettings?.EverWork ?? false) && !p.WorkTypeIsDisabled(work) && (p.workSettings.GetPriority(work) != 0))
            .ToList();
        foreach (var pawn in colonists)
        {
            pawn.workSettings.SetPriority(work, 0);
        }

        Emit("work_off", new { work = workName, colonists = colonists.Select(p => p.LabelShort).ToArray() });
    }

    /// <summary>
    /// Gives the defs in "defs" the replace tag "tag" on every peer, so Replace Stuff builds one over another in place, as
    /// it does for the storage of the mods it ships lists for. Defs are not saved: a game that restarts needs it again.
    /// For example {"tag": "LiveTestShelves", "defs": ["Shelf", "ShelfSmall"]}.
    /// </summary>
    [DebugAction(Category, "Live: replace tag", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ReplaceTagRequest()
    {
        var request = Request();
        var defs = request.GetProperty("defs").EnumerateArray().Select(d => d.GetString()).ToArray();
        foreach (var def in defs)
        {
            Require(DefDatabase<ThingDef>.GetNamedSilentFail(def ?? "") != null, $"Unknown def {def}");
        }

        Require(Str(request, "tag") != null, "The request is missing the tag");
        TagReplaceable(Str(request, "tag"), defs);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void TagReplaceable(string tag, string[] defNames)
    {
        RequireSynchronized("Tagging must be synchronized");
        foreach (var def in defNames.Select(n => DefDatabase<ThingDef>.GetNamed(n)))
        {
            def.replaceTags ??= new List<string>();
            if (!def.replaceTags.Contains(tag))
            {
                def.replaceTags.Add(tag);
            }
        }

        Emit("tagged", new { tag, defs = defNames });
    }

    /// <summary>
    /// Sets the named storage building "on" on every peer to hold only "allow", a thing def, at priority "priority". For
    /// example {"on": "shelf", "allow": "Steel", "priority": "Important"}.
    /// </summary>
    [DebugAction(Category, "Live: storage", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void StorageRequest()
    {
        var request = Request();
        Require(NamedThing(Str(request, "on")) is Building_Storage, $"{Str(request, "on")} is not a storage building");
        Require(DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "allow") ?? "") != null, $"Unknown def {Str(request, "allow")}");
        Require(Enum.TryParse<StoragePriority>(Str(request, "priority") ?? "", out _), $"Unknown priority {Str(request, "priority")}");
        SetStorage(Str(request, "on"), Str(request, "allow"), Str(request, "priority"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetStorage(string on, string allow, string priority)
    {
        RequireSynchronized("Storage settings set up a fixture, so they must be synchronized");
        var storage = (Building_Storage)NamedThing(on);
        storage.settings.filter.SetDisallowAll();
        storage.settings.filter.SetAllow(DefDatabase<ThingDef>.GetNamed(allow), true);
        storage.settings.Priority = (StoragePriority)Enum.Parse(typeof(StoragePriority), priority);
        Emit("storage_set", new { on, allow, priority });
    }

    /// <summary>
    /// Spawns "name", a building of "def" made of "stuff", over the named building "over" on every peer, in one
    /// synchronized command, as a finished construction spawns it. For example {"name": "small", "def": "ShelfSmall",
    /// "stuff": "Steel", "over": "shelf"}.
    /// </summary>
    [DebugAction(Category, "Live: spawn over", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnOverRequest()
    {
        var request = Request();
        Require(Str(request, "name") != null, "The request is missing the building's name");
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { category: ThingCategory.Building }, $"{Str(request, "def")} is not a building");
        Require((Str(request, "stuff") == null) || (DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "stuff")) is { IsStuff: true }),
            $"{Str(request, "stuff")} is no stuff");
        Require(NamedThing(Str(request, "over")) is { Spawned: true }, $"{Str(request, "over")} is not spawned");
        SpawnOver(Str(request, "name"), def.defName, Str(request, "stuff"), Str(request, "over"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnOver(string name, string defName, string stuffName, string over)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var old = NamedThing(over);
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var thing = ThingMaker.MakeThing(def, stuffName == null ? GenStuff.DefaultStuffFor(def) : DefDatabase<ThingDef>.GetNamed(stuffName));
        thing.SetFaction(Faction.OfPlayer);
        thing = GenSpawn.Spawn(thing, old.Position, old.Map, old.Rotation);
        Named.ids[name] = thing.thingIDNumber;
        Emit("spawned", new { name, id = thing.thingIDNumber, def = defName, over });
    }

    /// <summary>
    /// On every peer, "dx" and "dz" cells from the named thing "near": turns the ground into shallow water, places
    /// "bridge", a player blueprint of a bridge, and "name", a blueprint of "blueprint" above it, as a player plans a
    /// wall across water. For example {"bridge": "bridge", "name": "wall bp", "near": "base", "dx": 2, "blueprint": "Wall"}.
    /// </summary>
    [DebugAction(Category, "Live: bridge pocket", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void BridgePocketRequest()
    {
        var request = Request();
        Require((Str(request, "name") != null) && (Str(request, "bridge") != null), "The request needs \"name\" and \"bridge\"");
        var blueprint = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "blueprint") ?? "");
        Require(blueprint is { BuildableByPlayer: true }, $"{Str(request, "blueprint")} is not a building a player can place");
        var near = Str(request, "near");
        Require((near != null) && NamedThing(near).Spawned, $"{near} is not a spawned named thing");
        MakeBridgePocket(Str(request, "bridge"), Str(request, "name"), near, Int(request, "dx", 0), Int(request, "dz", 0), blueprint.defName);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeBridgePocket(string bridgeName, string name, string near, int dx, int dz, string blueprintName)
    {
        RequireSynchronized("Placing must be synchronized");
        Require(!Named.ids.ContainsKey(name) && !Named.ids.ContainsKey(bridgeName), $"{name} or {bridgeName} already exists");
        var center = NamedThing(near);
        var map = center.Map;
        var cell = center.Position + new IntVec3(dx, 0, dz);
        Require(cell.InBounds(map) && cell.GetThingList(map).All(t => t is not Building), $"{cell} next to {near} is not bare ground");
        map.terrainGrid.SetTerrain(cell, TerrainDefOf.WaterShallow);
        var bridge = GenConstruct.PlaceBlueprintForBuild(TerrainDefOf.Bridge, cell, map, Rot4.North, Faction.OfPlayer, null);
        var def = DefDatabase<ThingDef>.GetNamed(blueprintName);
        var above = GenConstruct.PlaceBlueprintForBuild(def, cell, map, Rot4.North, Faction.OfPlayer,
            def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        Named.ids[bridgeName] = bridge.thingIDNumber;
        Named.ids[name] = above.thingIDNumber;
        Emit("bridged", new { bridge = bridgeName, name, cell = cell.ToString() });
    }

    /// <summary>
    /// Cancels the named blueprint or frame "name" on every peer, inside a synchronized command, as the tick destroys
    /// one (DestroyMode.Cancel). For example {"name": "bridge"}.
    /// </summary>
    [DebugAction(Category, "Live: cancel", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void CancelRequest()
    {
        var name = Str(Request(), "name");
        Require((name != null) && NamedThing(name) is Blueprint or Frame, $"{name} is not a named blueprint or frame");
        CancelNamed(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void CancelNamed(string name)
    {
        RequireSynchronized("Cancelling must be synchronized");
        var thing = NamedThing(name);
        Require(thing is { Spawned: true }, $"{name} is not spawned");
        thing.Destroy(DestroyMode.Cancel);
        Emit("cancelled", new { name });
    }

    /// <summary>
    /// On every peer, "dx" and "dz" cells from the named thing "near": spawns "hidden" (a building def, such as Wall or
    /// the rock Granite), fogs the cell, and places "name", a player blueprint of "blueprint" there, as a player places
    /// one over fog without seeing what is under it. With "fog_map", also fogs the same coordinates on that named map, so
    /// a player looking at it sees fog there. For example {"name": "bp", "near": "base", "dx": 2, "hidden": "Wall",
    /// "blueprint": "Sandbags"}.
    /// </summary>
    [DebugAction(Category, "Live: fog pocket", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void FogPocketRequest()
    {
        var request = Request();
        Require(Str(request, "name") != null, "The request is missing the blueprint's name");
        var hidden = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "hidden") ?? "");
        Require(hidden is { category: ThingCategory.Building }, $"{Str(request, "hidden")} is not a building");
        var blueprint = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "blueprint") ?? "");
        Require(blueprint is { BuildableByPlayer: true }, $"{Str(request, "blueprint")} is not a building a player can place");
        var near = Str(request, "near");
        Require((near != null) && NamedThing(near).Spawned, $"{near} is not a spawned named thing");
        if (Str(request, "fog_map") is { } fogMap)
        {
            MapByName(fogMap);
        }

        MakeFogPocket(Str(request, "name"), near, Int(request, "dx", 0), Int(request, "dz", 0), hidden.defName, blueprint.defName,
            Str(request, "fog_map"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeFogPocket(string name, string near, int dx, int dz, string hiddenName, string blueprintName, string fogMap)
    {
        RequireSynchronized("Fogging must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var center = NamedThing(near);
        var map = center.Map;
        var cell = center.Position + new IntVec3(dx, 0, dz);
        Require(cell.InBounds(map) && cell.GetThingList(map).All(t => t is not Building), $"{cell} next to {near} is not bare ground");
        var hiddenDef = DefDatabase<ThingDef>.GetNamed(hiddenName);
        var hidden = ThingMaker.MakeThing(hiddenDef, hiddenDef.MadeFromStuff ? GenStuff.DefaultStuffFor(hiddenDef) : null);
        if (hidden.def.CanHaveFaction && !hidden.def.building.isNaturalRock)
        {
            hidden.SetFaction(Faction.OfPlayer);
        }

        GenSpawn.Spawn(hidden, cell, map);
        map.fogGrid.Refog(CellRect.SingleCell(cell));
        var def = DefDatabase<ThingDef>.GetNamed(blueprintName);
        // Placed as it stands, without the placement check a player's click makes: the check is what the cases test.
        var blueprint = GenConstruct.PlaceBlueprintForBuild(def, cell, map, Rot4.North, Faction.OfPlayer,
            def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        Named.ids[name] = blueprint.thingIDNumber;
        if (fogMap != null)
        {
            var other = MapByName(fogMap);
            Require(cell.InBounds(other), $"{cell} is outside map {fogMap}");
            other.fogGrid.Refog(CellRect.SingleCell(cell));
        }

        Emit("fogged", new { name, id = blueprint.thingIDNumber, cell = cell.ToString(), hidden = hiddenName, blueprint = blueprintName, fog_map = fogMap });
    }

    /// <summary>
    /// Unfogs the cell of the named thing "at" on every peer, inside a synchronized command, as a colonist mining next to
    /// it does in the game tick. For example {"at": "bp"}.
    /// </summary>
    [DebugAction(Category, "Live: unfog", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void UnfogRequest()
    {
        var at = Str(Request(), "at");
        Require((at != null) && NamedThing(at).Spawned, $"{at} is not a spawned named thing");
        UnfogAt(at);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void UnfogAt(string at)
    {
        RequireSynchronized("Unfogging must be synchronized");
        var thing = NamedThing(at);
        var cell = thing.Position;
        var map = thing.Map;
        map.fogGrid.Unfog(cell);
        Emit("unfogged", new { at, cell = cell.ToString(), fogged = cell.Fogged(map) });
    }

    /// <summary>
    /// Builds "def" made of "stuff" over the named thing "thing" from this peer's interface, as a player places a
    /// blueprint over a building with the architect menu. For the ui call action: {"type": "LiveTests.Actions", "method":
    /// "BuildOver", "args": ["wall", "Wall", "Steel"]}.
    /// </summary>
    public static void BuildOver(Thing thing, ThingDef def, ThingDef stuff)
    {
        RequireInterface("Build from the interface, like a player");
        Require(thing is { Spawned: true }, $"{thing?.LabelShort} is not spawned");
        var designator = new Designator_Build(def);
        designator.SetStuffDef(stuff);
        var accepted = designator.CanDesignateCell(thing.Position);
        Require(accepted.Accepted, $"{def.defName} of {stuff.defName} cannot be built over {thing.LabelShort}: {accepted.Reason}");
        designator.DesignateSingleCell(thing.Position);
    }

    /// <summary>
    /// Drops "name", a stack of "count" of item "def", "dx" and "dz" cells from the named thing "near", on every peer,
    /// such as the materials a constructor needs. For example {"name": "steel", "def": "Steel", "count": 50, "near":
    /// "wall", "dx": -2}.
    /// </summary>
    [DebugAction(Category, "Live: drop", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DropRequest()
    {
        var request = Request();
        Require(Str(request, "name") != null, "The request is missing the stack's name");
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { category: ThingCategory.Item, MadeFromStuff: false },
            $"{Str(request, "def")} is not an item made without stuff");
        var near = Str(request, "near");
        Require((near != null) && NamedThing(near).Spawned, $"{near} is not a spawned named thing");
        var count = Int(request, "count", 1);
        Require((count >= 1) && (count <= def.stackLimit), $"count is 1 to {def.stackLimit}, not {count}");
        DropNamed(Str(request, "name"), def.defName, count, Str(request, "near"), Int(request, "dx", 0), Int(request, "dz", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DropNamed(string name, string defName, int count, string near, int dx, int dz)
    {
        RequireSynchronized("Dropping must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var center = NamedThing(near);
        Require(center is { Spawned: true }, $"{near} is not spawned");
        var map = center.Map;
        var cell = center.Position + new IntVec3(dx, 0, dz);
        Require(cell.InBounds(map) && cell.Standable(map) && (cell.GetFirstItem(map) == null), $"{cell} next to {near} cannot hold an item");
        var stack = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(defName));
        stack.stackCount = count;
        stack = GenSpawn.Spawn(stack, cell, map);
        Named.ids[name] = stack.thingIDNumber;
        Emit("dropped", new { name, id = stack.thingIDNumber, def = defName, count, cell = cell.ToString() });
    }

    /// <summary>
    /// Roofs the square of "radius" cells around the named thing "around" on every peer, as if colonists had built the
    /// roof, so walls around it close a room that keeps its own temperature.
    /// </summary>
    [DebugAction(Category, "Live: roof", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RoofRequest()
    {
        var request = Request();
        var around = Str(request, "around");
        Require((around != null) && NamedThing(around).Spawned, $"{around} is not a spawned named thing");
        var radius = Int(request, "radius", 1);
        Require(radius >= 1, $"radius is at least 1, not {radius}");
        RoofAround(around, radius);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RoofAround(string around, int radius)
    {
        RequireSynchronized("Roofing must be synchronized");
        var center = NamedThing(around);
        Require(center is { Spawned: true }, $"{around} is not spawned");
        var cells = CellRect.CenteredOn(center.Position, radius).ClipInsideMap(center.Map).Cells.ToList();
        foreach (var cell in cells)
        {
            center.Map.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
        }

        Emit("roofed", new { around, radius, cells = cells.Count });
    }

    /// <summary>
    /// Spawns "name", a player building of "def" made of "stuff", on every peer: "dx" and "dz" cells from the named thing
    /// "near", or on free ground colonists can reach near the centre of the map named "map" (the home map without one).
    /// A cell that does not take the building, such as one another building stands on, fails the action. Without "near",
    /// the building stands at the centre of a platform of "platform" cells around (by default 2), laid near the map's
    /// centre where no pawn, player thing or named thing is and colonists can walk in: everything there is removed, the
    /// fog and roof are lifted and the ground becomes concrete, so a case's layout around the building fits on every map. For example {"name": "wall", "def": "Wall", "stuff": "WoodLog"}.
    /// </summary>
    [DebugAction(Category, "Live: spawn stuffed", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnStuffedRequest()
    {
        var request = Request();
        Require(Str(request, "name") != null, "The request is missing the building's name");
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { category: ThingCategory.Building }, $"{Str(request, "def")} is not a building");
        var stuff = Str(request, "stuff");
        Require((stuff == null) || (DefDatabase<ThingDef>.GetNamedSilentFail(stuff) is { IsStuff: true }), $"{stuff} is no stuff");
        Require((stuff == null) || (def.MadeFromStuff && DefDatabase<ThingDef>.GetNamed(stuff).stuffProps.CanMake(def)),
            $"{def.defName} cannot be made from {stuff}");
        Require((Str(request, "near") == null) || (Str(request, "map") == null), "Give \"near\" or \"map\", not both");
        MapByName(Str(request, "map"));
        var platform = Int(request, "platform", 2);
        Require(platform is >= 1 and <= 20, $"platform is 1 to 20 cells around, not {platform}");
        SpawnStuffed(Str(request, "name"), def.defName, stuff, Str(request, "near"), Int(request, "dx", 0), Int(request, "dz", 0),
            Str(request, "map"), platform);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnStuffed(string name, string defName, string stuffName, string near, int dx, int dz, string mapName,
        int platform)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name ?? "A building without a name"} already exists");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var stuff = stuffName == null ? GenStuff.DefaultStuffFor(def) : DefDatabase<ThingDef>.GetNamed(stuffName);
        var center = near == null ? null : NamedThing(near);
        Require((center == null) || center.Spawned, $"{near} is not spawned");
        var map = center?.Map ?? MapByName(mapName);
        IntVec3 cell;
        if (center != null)
        {
            cell = center.Position + new IntVec3(dx, 0, dz);
            var placeable = GenConstruct.CanPlaceBlueprintAt(def, cell, Rot4.North, map, godMode: true);
            Require(placeable.Accepted, $"{cell} next to {near} does not take {def.defName}: {placeable.Reason}");
        }
        else
        {
            cell = PlatformCentre(map, platform);
            LayPlatform(map, CellRect.CenteredOn(cell, platform));
        }

        var thing = ThingMaker.MakeThing(def, stuff);
        thing.SetFaction(Faction.OfPlayer);
        thing = GenSpawn.Spawn(thing, cell, map, Rot4.North);
        Named.ids[name] = thing.thingIDNumber;
        Emit("spawned", new
        {
            name, id = thing.thingIDNumber, def = defName, stuff = thing.Stuff?.defName, cell = cell.ToString(),
            platform = near == null ? platform : 0,
        });
    }

    // The first cell from the map's centre, in GenRadial's fixed order, whose square and a margin of 2 hold no pawn,
    // player thing or named thing, and whose edge colonists can already reach, so the platform joins the colony.
    private static IntVec3 PlatformCentre(Map map, int radius)
    {
        var named = Named.ids.Values.ToHashSet();
        var centre = GenRadial.RadialCellsAround(map.Center, 60, true)
            .Where(c => CellRect.CenteredOn(c, radius + 2).InBounds(map))
            .Where(c => CellRect.CenteredOn(c, radius + 2).Cells.All(o => o.GetThingList(map)
                .All(t => t is not Pawn && t.Faction != Faction.OfPlayer && !named.Contains(t.thingIDNumber))))
            .Where(c => CellRect.CenteredOn(c, radius).EdgeCells.Any(o => o.Standable(map) && !o.Fogged(map) && ReachesColony(map, o)))
            .DefaultIfEmpty(IntVec3.Invalid)
            .First();
        Require(centre.IsValid, $"No room for a platform {radius} cells around within 60 cells of the map's centre");
        return centre;
    }

    // Clears the square down to bare concrete under open sky, before anything of a case stands on it.
    private static void LayPlatform(Map map, CellRect rect)
    {
        foreach (var cell in rect)
        {
            foreach (var thing in cell.GetThingList(map).Where(t => t.def.destroyable).ToList())
            {
                thing.Destroy(DestroyMode.Vanish);
            }

            map.terrainGrid.SetTerrain(cell, TerrainDefOf.Concrete);
            map.roofGrid.SetRoof(cell, null);
            map.fogGrid.Unfog(cell);
        }
    }

    /// <summary>
    /// Names, on every peer, the thing of "kind" (blueprint, frame or building) on the cell of the named thing "at",
    /// or "dx" and "dz" cells from it, optionally of "def" (for a frame or blueprint, the def it builds), such as the
    /// replace frame Replace Stuff puts on a wall. For example {"name": "frame", "at": "wall", "kind": "frame"}.
    /// </summary>
    [DebugAction(Category, "Live: name at", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void NameAtRequest()
    {
        var request = Request();
        Require(Str(request, "name") != null, "The request is missing the name to give");
        var kind = Str(request, "kind");
        Require(kind is "blueprint" or "frame" or "building", $"kind is blueprint, frame or building, not {kind}");
        // Checked here too, so a thing not there yet fails the request rather than the command.
        ThingAt(Str(request, "at"), Int(request, "dx", 0), Int(request, "dz", 0), kind, Str(request, "def"));
        NameAt(Str(request, "name"), Str(request, "at"), Int(request, "dx", 0), Int(request, "dz", 0), kind, Str(request, "def"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void NameAt(string name, string at, int dx, int dz, string kind, string defName)
    {
        RequireSynchronized("Naming must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name ?? "A thing without a name"} already exists");
        var found = ThingAt(at, dx, dz, kind, defName);
        Named.ids[name] = found.thingIDNumber;
        Emit("named", new { name, id = found.thingIDNumber, def = found.def.defName, stuff = found.Stuff?.defName });
    }

    private static Thing ThingAt(string at, int dx, int dz, string kind, string defName)
    {
        var spot = NamedThing(at);
        Require(spot is { Spawned: true }, $"{at} is not spawned");
        var cell = spot.Position + new IntVec3(dx, 0, dz);
        var found = cell.GetThingList(spot.Map)
            .Where(t => kind switch
            {
                "blueprint" => t is Blueprint,
                "frame" => t is Frame,
                _ => t.def.category == ThingCategory.Building && t is not Blueprint && t is not Frame,
            })
            .Where(t => (defName == null) || (GenConstruct.BuiltDefOf(t.def)?.defName == defName))
            .OrderBy(t => t.thingIDNumber)
            .FirstOrDefault();
        Require(found != null, $"No {kind}{(defName == null ? "" : " of " + defName)} on {cell}, {dx}, {dz} from {at}");
        return found;
    }
}
