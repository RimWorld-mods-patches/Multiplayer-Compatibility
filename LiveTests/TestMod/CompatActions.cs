using System;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Multiplayer Compatibility's own test mod actions.
public static partial class Actions
{
    static partial void RegisterCasePack()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GiveNamed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ClearAround));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(NameBuilder));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RemoveAll));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceBlueprintNamed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PickUpAndDeliver));
        RegisterRunUntil();
        RegisterRunAndGun();
        RegisterFixtures();
        RegisterReplaceStuff();
        RegisterDefensivePositions();
        RegisterQualityBuilder();
        RegisterOneSpot();
        RegisterDeepStorage();
        RegisterModSettings();
        RegisterColonies();
        RegisterPatients();
        RegisterSocial();
        RegisterSettlers();
        RegisterHauling();
        RegisterAllowTool();
        RegisterFarming();
        StateGroups["mushrooms"] = MushroomZones;
        RegisterPower();
        RegisterTraits();
        RegisterMinimap();
        RegisterLandforms();
        RegisterTradeLayout();
        RegisterVehicles();
        RegisterGarages();
        RegisterRoads();
        RegisterMapPreview();
        RegisterProcessors();
        RegisterBrewing();
        RegisterMorePlants();
        RegisterEndangered();
        RegisterBarriers();
        RegisterSidearms();
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeAllowedArea));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RemoveAllowedArea));
    }

    static partial void RegisterFixtures();

    /// <summary>
    /// Drafts the named pawn "pawn", or undrafts it with "drafted" false, from this peer's interface, as its draft gizmo
    /// does; Multiplayer syncs Pawn_DraftController.Drafted. For example {"pawn": "doctor", "drafted": false}. Not tied to
    /// any mod: a candidate for the harness.
    /// </summary>
    [DebugAction(Category, "Live: draft", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DraftRequest()
    {
        RequireInterface("Draft from the interface, like the draft gizmo");
        var request = Request();
        var name = Str(request, "pawn");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn?.drafter != null, $"{name} is not a pawn that can be drafted");
        var drafted = Flag(request, "drafted");
        pawn.drafter.Drafted = drafted;
        Emit("draft", new { pawn = name, drafted });
    }

    /// <summary>
    /// Sets the named pawn "pawn"'s priority for each work type in "work" to "priority" from this peer's interface, as
    /// the work tab does; Multiplayer syncs Pawn_WorkSettings.SetPriority. For example {"pawn": "doctor", "work":
    /// ["Doctor"], "priority": 0}. Returns each work type's priority afterwards; without "priority" it only reads them,
    /// on any peer. Not tied to any mod: a candidate for the harness.
    /// </summary>
    [DebugAction(Category, "Live: work", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void WorkRequest()
    {
        var request = Request();
        var name = Str(request, "pawn");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn?.workSettings?.EverWork == true, $"{name} is not a pawn that works");
        var types = request.GetProperty("work").EnumerateArray()
            .Select(w => DefDatabase<WorkTypeDef>.GetNamed(w.GetString()))
            .ToList();
        Require(types.All(t => !pawn.WorkTypeIsDisabled(t)), $"{name} cannot do all of the work asked for");
        var priority = Int(request, "priority", -1);
        if (priority >= 0)
        {
            RequireInterface("Set work priorities from the interface, like the work tab");
            Require(priority <= 4, $"No priority from 0 to 4 for {name}");
            foreach (var type in types)
            {
                pawn.workSettings.SetPriority(type, priority);
            }
        }

        Emit("work", new { pawn = name, priorities = types.ToDictionary(t => t.defName, t => pawn.workSettings.GetPriority(t)) });
    }

    /// <summary>
    /// Makes an allowed area labelled "name" of the cells within "radius" of the named thing "around", on every peer, or
    /// with "remove" true removes the area of that label; with "read" true it only reports whether this peer has it.
    /// Making and removing are synchronized, so they reach this peer a moment later. For example {"name": "doctor area",
    /// "around": "doctor", "radius": 2}.
    /// </summary>
    [DebugAction(Category, "Live: allowed area", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void AllowedAreaRequest()
    {
        var request = Request();
        var label = Str(request, "name");
        Require(label != null, "An allowed area needs a name");
        if (Flag(request, "remove"))
        {
            RemoveAllowedArea(label);
        }
        else if (!Flag(request, "read"))
        {
            MakeAllowedArea(label, Str(request, "around"), Int(request, "radius", 2));
        }

        var area = Find.CurrentMap.areaManager.AllAreas.OfType<Area_Allowed>().FirstOrDefault(a => a.Label == label);
        Emit("allowed_area", new { name = label, exists = area != null, cells = area?.TrueCount ?? 0 });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeAllowedArea(string label, string around, int radius)
    {
        RequireSynchronized("Making an allowed area must be synchronized");
        var center = NamedThing(around);
        var map = center.Map;
        Require(map.areaManager.AllAreas.OfType<Area_Allowed>().All(a => a.Label != label), $"An allowed area {label} already exists");
        Require(map.areaManager.TryMakeNewAllowed(out var area), "The map has no room for another allowed area");
        area.SetLabel(label);
        foreach (var cell in GenRadial.RadialCellsAround(center.Position, radius, true).Where(c => c.InBounds(map)))
        {
            area[cell] = true;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RemoveAllowedArea(string label)
    {
        RequireSynchronized("Removing an allowed area must be synchronized");
        foreach (var map in Find.Maps)
        {
            map.areaManager.AllAreas.OfType<Area_Allowed>().FirstOrDefault(a => a.Label == label)?.Delete();
        }
    }

    /// <summary>
    /// Restricts the named pawn "pawn" to the allowed area labelled "area" from this peer's interface, as the assign tab
    /// does, or with no "area" lets it go anywhere; Multiplayer syncs Pawn_PlayerSettings.AreaRestrictionInPawnCurrentMap.
    /// Without "set" it only reads the restriction, on any peer. For example {"pawn": "doctor", "area": "doctor area",
    /// "set": true}. Not tied to any mod: a candidate for the harness.
    /// </summary>
    [DebugAction(Category, "Live: area restriction", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void AreaRestrictionRequest()
    {
        var request = Request();
        var name = Str(request, "pawn");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn?.playerSettings != null, $"{name} is not a pawn an area can restrict");
        if (Flag(request, "set"))
        {
            RequireInterface("Restrict a pawn from the interface, like the assign tab");
            var label = Str(request, "area");
            var area = label == null
                ? null
                : pawn.Map.areaManager.AllAreas.OfType<Area_Allowed>().FirstOrDefault(a => a.Label == label);
            Require((label == null) || (area != null), $"No allowed area {label}");
            pawn.playerSettings.AreaRestrictionInPawnCurrentMap = area;
        }

        Emit("area_restriction", new { pawn = name, area = pawn.playerSettings.AreaRestrictionInPawnCurrentMap?.Label });
    }

    /// <summary>
    /// Clears the square of "radius" cells around the named thing "around" on every peer: rock, plants and other
    /// buildings are removed, impassable ground becomes soil. For a fixture that needs open ground around it whatever
    /// map the game generated, such as a shooting range's stand cells.
    /// </summary>
    [DebugAction(Category, "Live: clear", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ClearRequest()
    {
        var request = Request();
        ClearAround(Str(request, "around"), request.GetProperty("radius").GetInt32());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ClearAround(string around, int radius)
    {
        RequireSynchronized("Clearing must be synchronized");
        var center = NamedThing(around);
        Require(center is { Spawned: true }, $"{around} is not spawned");
        var map = center.Map;
        var keep = Named.ids.Values.ToHashSet();
        var cleared = 0;
        foreach (var cell in CellRect.CenteredOn(center.Position, radius).ClipInsideMap(map))
        {
            foreach (var thing in cell.GetThingList(map).ToList())
            {
                if (thing is Pawn || !thing.def.destroyable || keep.Contains(thing.thingIDNumber) || !(thing is Building || thing is Plant))
                {
                    continue;
                }

                thing.Destroy();
                cleared++;
            }

            if (cell.GetTerrain(map).passability != Traversability.Standable)
            {
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            }
        }

        Emit("cleared", new { around, radius, cleared });
    }

    /// <summary>
    /// Puts "count" of item "def" into the inventory of the named pawn "to", on every peer; with "name", names the
    /// inventory's stack of that def.
    /// </summary>
    [DebugAction(Category, "Live: give", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GiveRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def != null, $"Unknown def {Str(request, "def")}");
        GiveNamed(Str(request, "to"), def.defName, request.GetProperty("count").GetInt32(), Str(request, "name"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GiveNamed(string to, string defName, int count, string name)
    {
        RequireSynchronized("Giving must be synchronized");
        var pawn = NamedThing(to) as Pawn;
        Require(pawn?.inventory != null, $"{to} is not a pawn with an inventory");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var left = count;
        while (left > 0)
        {
            var stack = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            stack.stackCount = Math.Min(left, def.stackLimit);
            left -= stack.stackCount;
            Require(pawn.inventory.innerContainer.TryAdd(stack), $"{to} could not take {defName}");
        }

        // A stack added to one already held merges into it, so the name goes to the stack the inventory keeps.
        if (name != null)
        {
            Require(!Named.ids.ContainsKey(name), $"{name} already exists");
            Named.ids[name] = pawn.inventory.innerContainer.First(t => t.def == def).thingIDNumber;
        }

        Emit("given", new { to, def = defName, count, name, mass = MassUtility.GearAndInventoryMass(pawn), capacity = MassUtility.Capacity(pawn) });
    }
}
