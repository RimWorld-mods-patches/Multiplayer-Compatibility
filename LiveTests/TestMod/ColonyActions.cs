using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

// What the two-colonies suite adds to the harness's colony actions: a mod's settings in each colony, and fixtures. A
// fixture runs for the colony of the peer that asks for it: what it spawns is that colony's, or allowed for that colony
// only.
public static partial class Actions
{
    private static void RegisterColonies()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(NameHauler));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DropItemFor));
        ColonyFields.Add(AddColonyItems);
    }

    /// <summary>
    /// Adds to the harness's colonies report when the request names a type "settings", which needs its "fields" too.
    /// "own" then has the values the fields have now. "shared" has the values they have while each colony is active, how
    /// many items each named pawn has destroyed, and the hit points of each named item, null once it is gone.
    /// </summary>
    private static void AddColonyItems(JsonElement request, Dictionary<string, object> own, Dictionary<string, object> shared)
    {
        if ((request.ValueKind != JsonValueKind.Object) || (Str(request, "settings") == null))
        {
            return;
        }

        Require(request.TryGetProperty("fields", out var names) && (names.ValueKind == JsonValueKind.Array),
            "\"settings\" needs \"fields\", the names of the fields to report");
        var type = AccessTools.TypeByName(Str(request, "settings"));
        Require(type != null, $"No type {Str(request, "settings")}; is its mod loaded?");
        var fields = names.EnumerateArray()
            .Select(f => AccessTools.DeclaredField(type, f.GetString())).ToArray();
        string Read() => string.Join(", ", fields.Select(f => $"{f.Name}={f.GetValue(null)}"));

        var settings = new Dictionary<string, string>();
        foreach (var colony in PlayerColonies())
        {
            FactionExtensions.PushFaction(null, colony);
            try
            {
                settings[colony.loadID.ToString()] = Read();
            }
            finally
            {
                FactionExtensions.PopFaction();
            }
        }

        var destroyed = DefDatabase<RecordDef>.GetNamedSilentFail("Record_ItemsDestroyed");
        var items = new Dictionary<string, int?>();
        var destroyers = new Dictionary<string, int>();
        foreach (var (name, id) in Named.ids.OrderBy(p => p.Key))
        {
            var thing = ById(id);
            if (thing is Pawn pawn)
            {
                destroyers[name] = destroyed == null ? 0 : pawn.records.GetAsInt(destroyed);
            }
            else
            {
                items[name] = thing?.HitPoints;
            }
        }

        own["settings"] = Read();
        shared["settings"] = settings;
        shared["destroyers"] = destroyers;
        shared["items"] = items;
    }

    /// <summary>
    /// Names a colonist on the asking peer's own map "name" on every peer, rested and fed, and makes hauling its only
    /// work and only its work in that colony. A colonist who has the name already keeps it.
    /// </summary>
    [DebugAction(Category, "Live: name hauler", allowedGameStates = AllowedGameStates.Playing)]
    public static void NameHaulerRequest()
    {
        NameHauler(Str(Request(), "name"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void NameHauler(string name)
    {
        RequireSynchronized("Naming a pawn must be synchronized");
        var own = Find.Maps.SelectMany(m => m.mapPawns.FreeColonistsSpawned).ToList();
        var hauler = Named.ids.ContainsKey(name)
            ? NamedThing(name) as Pawn
            : own.Where(p => p.Map.ParentFaction == Faction.OfPlayer && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
                .OrderBy(p => p.thingIDNumber).FirstOrDefault();
        Require(hauler != null && own.Contains(hauler), $"The colony has no pawn on a map to be {name}");
        foreach (var pawn in own)
        {
            pawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            if (!pawn.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
            {
                pawn.workSettings.SetPriority(WorkTypeDefOf.Hauling, 0);
            }
        }

        foreach (var work in DefDatabase<WorkTypeDef>.AllDefs.Where(w => !hauler.WorkTypeIsDisabled(w)))
        {
            hauler.workSettings.SetPriority(work, work == WorkTypeDefOf.Hauling ? 1 : 0);
        }

        hauler.needs.rest.CurLevel = 1f;
        hauler.needs.food.CurLevel = 1f;
        if (hauler.needs.joy != null)
        {
            hauler.needs.joy.CurLevel = 1f;
        }

        Named.ids[name] = hauler.thingIDNumber;
        Emit("hauler_named", new
        {
            name, id = hauler.thingIDNumber, colony = hauler.Faction.loadID, map = hauler.Map.uniqueID,
        });
    }

    /// <summary>
    /// Puts one item of "def", named "name", on the nearest free cell the named pawn "near" can reach, on every peer. It
    /// is allowed for the asking peer's colony and forbidden for the others, as an item of its own would be.
    /// </summary>
    [DebugAction(Category, "Live: item for colony", allowedGameStates = AllowedGameStates.Playing)]
    public static void DropItemForRequest()
    {
        var request = Request();
        Require(DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "") is { category: ThingCategory.Item },
            $"{Str(request, "def")} is not an item");
        Require(NamedThing(Str(request, "near")) is Pawn { Spawned: true }, $"{Str(request, "near")} is not on a map");
        DropItemFor(Str(request, "name"), Str(request, "def"), Str(request, "near"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DropItemFor(string name, string defName, string near)
    {
        RequireSynchronized("Dropping must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var pawn = (Pawn)NamedThing(near);
        var map = pawn.Map;
        var walk = TraverseParms.For(TraverseMode.PassDoors);
        var cell = GenRadial.RadialCellsAround(pawn.Position, 20, false)
            .Where(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && c.GetFirstItem(map) == null
                && c.GetFirstPawn(map) == null
                && map.reachability.CanReach(pawn.Position, c, PathEndMode.OnCell, walk))
            .DefaultIfEmpty(IntVec3.Invalid).First();
        Require(cell.IsValid, $"No free cell near {near}");
        var item = GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(defName)), cell, map);
        item.SetForbidden(false, warnOnFail: false);
        Named.ids[name] = item.thingIDNumber;
        Emit("item_dropped", new { name, id = item.thingIDNumber, map = map.uniqueID, cell = cell.ToString() });
    }
}
