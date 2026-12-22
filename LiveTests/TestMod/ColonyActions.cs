using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Two player colonies in one game (Multiplayer's multifaction), founded and taken over as a player does. A fixture runs
// for the colony of the peer that asks for it: what it spawns is that colony's, or allowed for that colony only.
public static partial class Actions
{
    // How many times the starting pawns may be drawn before they suit the suite.
    private const int StartingPawnDraws = 20;

    private static bool multifactionArmed;

    private static void RegisterColonies()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(NameColonyMap));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(NameHauler));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DropItemFor));
    }

    /// <summary>
    /// Makes this game's next hosting one with several colonies: the harness's host action has no such option.
    /// </summary>
    [DebugAction(Category, "Live: multifaction", allowedGameStates = AllowedGameStates.Playing)]
    public static void Multifaction()
    {
        Require(MP.Client == null, "Already hosting");
        if (!multifactionArmed)
        {
            GuiHarmony.Patch(AccessTools.Method(typeof(HostWindow), nameof(HostWindow.HostProgrammatically)),
                prefix: new HarmonyMethod(typeof(Actions), nameof(HostMultifaction)));
            multifactionArmed = true;
        }

        Emit("multifaction_armed", new { });
    }

    private static void HostMultifaction(ServerSettings sourceSettings)
    {
        sourceSettings.multifaction = true;
    }

    /// <summary>
    /// Founds a colony with the name "name" from this peer, a spectator, with Multiplayer's own colony tab and page of
    /// starting pawns. It settles on the nearest free tile with the first colony's biome and no mountains. The pawns
    /// are drawn again, as a player would, until one can haul and none has an addiction: Multiplayer does not fully
    /// load a sent pawn with one, and both games log errors.
    /// </summary>
    [DebugAction(Category, "Live: found colony", allowedGameStates = AllowedGameStates.Playing)]
    public static void FoundColony()
    {
        RequireInterface("Found a colony from the interface, like a player");
        Require(MP.GameComp.multifaction, "The game was not hosted for several colonies");
        Require(MP.RealPlayerFaction == MP.WorldComp.spectatorFaction, "This player has a colony already");
        var tile = ColonyTile();
        Find.WorldInterface.SelectedTile = tile;
        AccessTools.Field(typeof(FactionSidebar), "factionNameTextField").SetValue(null, Str(Request(), "name"));
        Require((bool)AccessTools.Method(typeof(FactionSidebar), "FactionCreationCanBeStarted").Invoke(null, null),
            "Multiplayer refuses to found the colony: " + string.Join("; ", LiveMessages().Select(m => m.text)));
        for (var draw = 1;; draw++)
        {
            AccessTools.Method(typeof(FactionSidebar), "OpenConfigurationPages").Invoke(null, null);
            var page = Find.WindowStack.WindowOfType<Page_ConfigureStartingPawns>();
            Require(page != null, "The page of starting pawns did not open; with Ideology another page comes first");
            var pawns = Find.GameInitData.startingAndOptionalPawns.Take(Find.GameInitData.startingPawnCount).ToList();
            if (pawns.Any(p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling))
                && !pawns.Any(p => p.health.hediffSet.hediffs.Any(h => h is Hediff_Addiction))
                && !StartingPawnUtility.RequiredWorkTypesDisabledForEveryone().Any())
            {
                AccessTools.Method(typeof(Page), "DoNext").Invoke(page, null);
                Emit("colony_requested", new
                {
                    tile = tile.tileId, draws = draw, pawns = pawns.Select(p => p.LabelShort).ToArray(),
                });
                return;
            }

            page.Close(doCloseSound: false);
            Require(draw < StartingPawnDraws,
                $"No starting pawns without an addiction, one of them a hauler, after {draw} draws");
        }
    }

    private static PlanetTile ColonyTile()
    {
        var home = Find.Maps.First().Tile;
        var grid = Find.WorldGrid;
        var biome = grid[home].PrimaryBiome;
        var found = Enumerable.Range(0, grid.TilesCount).Select(i => new PlanetTile(i, home.Layer))
            .Where(t => grid[t].PrimaryBiome == biome && grid[t].hilliness is Hilliness.Flat or Hilliness.SmallHills)
            .OrderBy(t => grid.ApproxDistanceInTiles(home, t)).ThenBy(t => t.tileId)
            .Where(t => TileFinder.IsValidTileForNewSettlement(t))
            .Take(1).ToList();
        Require(found.Count == 1, $"No free tile of {biome.defName} without mountains");
        return found[0];
    }

    /// <summary>
    /// Takes over the colony with the name "name" on this peer, as the Join button of Multiplayer's colony tab.
    /// </summary>
    [DebugAction(Category, "Live: take colony", allowedGameStates = AllowedGameStates.Playing)]
    public static void TakeColony()
    {
        RequireInterface("Take a colony from the interface, like a player");
        var colony = Colony(Str(Request(), "name"));
        var home = Find.Maps.FirstOrDefault(m => m.ParentFaction == colony);
        if (home != null)
        {
            Current.Game.CurrentMap = home;
            Find.World.renderer.wantedMode = WorldRenderMode.None;
        }

        MP.Client.Send(new ClientSetFactionPacket(MP.session.playerId, colony.loadID));
        Emit("colony_taken", new { id = colony.loadID });
    }

    /// <summary>Closes the scenario's opening text, which a new colony's founder is shown.</summary>
    [DebugAction(Category, "Live: close opening text", allowedGameStates = AllowedGameStates.Playing)]
    public static void CloseOpeningText()
    {
        var closed = Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), doCloseSound: false);
        Emit("opening_text_closed", new { closed });
    }

    /// <summary>
    /// Sets the harness's no-threats settings for every colony and the spectators, on this peer. The harness sets them
    /// for the active colony only. Multiplayer copies a new colony's storyteller from the faction each peer is in, the
    /// host's colony on one and the spectators on the other, so without this the peers would generate different maps.
    /// </summary>
    [DebugAction(Category, "Live: no threats", allowedGameStates = AllowedGameStates.Playing)]
    public static void NoThreats()
    {
        foreach (var data in MP.WorldComp.factionData.Values)
        {
            StartingGame.KeepThreatsOff(data.storyteller.difficulty);
        }

        Emit("no_threats", new { colonies = MP.WorldComp.factionData.Count });
    }

    private static Faction Colony(string name)
    {
        var colony = Find.FactionManager.AllFactions.FirstOrDefault(f => f.IsPlayer && f.Name == name);
        Require(colony != null, $"No player colony named {name}");
        return colony;
    }

    /// <summary>
    /// What this peer's game holds of every colony. "own" is this player's side: its colony, and the values the fields
    /// "fields" of the type "settings" have now. "shared" must be equal on both peers once the game is paused: the
    /// colonies, the values those fields have while each is active, the maps with their ticks, the colonists, how many
    /// items each named pawn has destroyed, and the hit points of each named item, null once it is gone.
    /// </summary>
    [DebugAction(Category, "Live: colonies", allowedGameStates = AllowedGameStates.Playing)]
    public static void Colonies()
    {
        var request = Request();
        var type = AccessTools.TypeByName(Str(request, "settings"));
        Require(type != null, $"No type {Str(request, "settings")}; is its mod loaded?");
        var fields = request.GetProperty("fields").EnumerateArray()
            .Select(f => AccessTools.DeclaredField(type, f.GetString())).ToArray();
        string Read() => string.Join(", ", fields.Select(f => $"{f.Name}={f.GetValue(null)}"));

        var colonies = Find.FactionManager.AllFactions
            .Where(f => f.IsPlayer && f != MP.WorldComp.spectatorFaction)
            .OrderBy(f => f.loadID).ToList();
        var settings = new Dictionary<string, string>();
        foreach (var colony in colonies)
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

        Emit("colonies", new
        {
            own = new
            {
                multifaction = MP.GameComp.multifaction, colony = MP.RealPlayerFaction.loadID,
                spectator = MP.RealPlayerFaction == MP.WorldComp.spectatorFaction, settings = Read(),
            },
            shared = new
            {
                colonies = colonies.Select(f => new { id = f.loadID, name = f.Name }).ToArray(),
                settings,
                maps = Find.Maps.OrderBy(m => m.uniqueID).Select(m => new
                {
                    id = m.uniqueID, colony = m.ParentFaction?.loadID, ticks = m.AsyncTime().mapTicks,
                }).ToArray(),
                colonists = Find.Maps.SelectMany(m => m.mapPawns.AllPawnsSpawned)
                    .Where(p => p.Faction?.IsPlayer == true && p.RaceProps.Humanlike)
                    .OrderBy(p => p.thingIDNumber)
                    .Select(p => new
                    {
                        id = p.thingIDNumber, colony = p.Faction.loadID, map = p.Map.uniqueID,
                        cell = p.Position.ToString(),
                    }).ToArray(),
                destroyers, items,
            },
        });
    }

    /// <summary>Gives the home map of the asking peer's colony the name "name" on every peer.</summary>
    [DebugAction(Category, "Live: name colony map", allowedGameStates = AllowedGameStates.Playing)]
    public static void NameColonyMapRequest()
    {
        NameColonyMap(Str(Request(), "name"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void NameColonyMap(string name)
    {
        RequireSynchronized("Naming a map must be synchronized");
        var map = Find.Maps.First(m => m.ParentFaction == Faction.OfPlayer);
        Named.maps[name] = map.uniqueID;
        Emit("map_named", new { name, id = map.uniqueID });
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
