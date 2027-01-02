using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

public static partial class Actions
{
    private static Building_Storage DeepShelf => (Building_Storage)NamedThing("shelf");

    private static ThingComp DeepComp => DeepShelf.AllComps.Single(c => c.GetType().FullName == "LWM.DeepStorage.CompDeepStorage");

    [DebugAction(Category, "Live: stock deep shelf", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void StockDeepShelfRequest()
    {
        Request();
        StockDeepShelf();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void StockDeepShelf()
    {
        RequireSynchronized("Stocking the shelf must be synchronized");
        var shelf = DeepShelf;
        foreach (var (name, count) in new[] { ("steel", 13), ("wood", 7) })
        {
            var stack = NamedThing(name);
            stack.DeSpawn();
            stack.stackCount = count;
            GenSpawn.Spawn(stack, shelf.Position, shelf.Map);
            stack.SetForbidden(false, false);
        }
        Emit("shelf_stocked", new { });
    }

    private static int DeepLimit(ThingComp comp) => (int)AccessTools.Property(comp.GetType(), "MaxNumberStacks").GetValue(comp);

    // Reading through the mod's dialog helper would create the very settings being checked.
    private static int? BlueprintLimit()
    {
        if (!Named.ids.ContainsKey("plan")) return null;
        var plan = NamedThing("plan");
        var mapComp = plan.Map.GetComponent(AccessTools.TypeByName("LWM.DeepStorage.MapComponentDS"));
        var settings = (IDictionary)AccessTools.Field(mapComp.GetType(), "settingsForBlueprintsAndFrames").GetValue(mapComp);
        return settings[plan] is ThingComp comp ? DeepLimit(comp) : null;
    }

    private static object DeepShelfState()
    {
        var shelf = DeepShelf;
        var steel = NamedThing("steel");
        var wood = NamedThing("wood");
        Require(steel.Spawned && wood.Spawned && steel.Map == shelf.Map && wood.Map == shelf.Map,
            "Both stacks must still be on the shelf's map");
        var contents = shelf.AllSlotCells().SelectMany(c => shelf.Map.thingGrid.ThingsListAt(c))
            .Where(t => t.def.EverStorable(false)).ToList();
        return new
        {
            cell = shelf.Position.ToString(),
            stacks = contents.Count,
            steel = steel.Position.ToString(), steelCount = steel.stackCount, steelStored = contents.Contains(steel),
            wood = wood.Position.ToString(), woodCount = wood.stackCount, woodStored = contents.Contains(wood),
            group = ((IStorageGroupMember)shelf).Group?.RenamableLabel,
            members = ((IStorageGroupMember)shelf).Group?.MemberCount ?? 0,
            forbidden = wood.IsForbidden(Faction.OfPlayer),
            limit = DeepLimit(DeepComp), blueprintLimit = BlueprintLimit(),
        };
    }

    private static void RegisterDeepStorage()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(StockDeepShelf));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DeepStoreLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(LinkDeepShelves));
        StateGroups["deepStorage"] = _ => DeepShelfState();
        StateGroups["deepSettings"] = DeepSettings;
        SettingsWindows["storage kinds"] = _ => DeepKindsWindow();
        SettingsWindows["LWM_BigShelf"] = _ => DeepUnitWindow("LWM_BigShelf");
        GuiHarmony.Patch(AccessTools.Method(typeof(Building_Storage), nameof(Building_Storage.Notify_ReceivedThing)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(NoteShelved)));
    }

    private static void NoteShelved(Building_Storage __instance, Thing newItem)
    {
        HaulLog.Add(new { what = "shelved", tick = Find.TickManager.TicksGame, def = newItem.def.defName, cell = newItem.Position.ToString() });
    }

    private static ThingDef bigShelf;

    // The settings the game reads, the def of the big shelf, and the limits of the shelves a request names.
    private static object DeepSettings(JsonElement request)
    {
        var settings = AccessTools.TypeByName("LWM.DeepStorage.Settings");
        // Kept, so that a kind that was switched off can still be read.
        var def = bigShelf ??= DefDatabase<ThingDef>.GetNamed("LWM_BigShelf");
        var properties = def.comps.Single(c => c.GetType().FullName == "LWM.DeepStorage.Properties");
        var stuff = GenStuff.DefaultStuffFor(ThingDefOf.Shelf);
        return new
        {
            takesTime = AccessTools.Field(settings, "storingTakesTime").GetValue(null),
            priority = def.building.defaultStorageSettings.Priority.ToString(),
            mass = ReadPath(properties, "maxTotalMass"), stacks = ReadPath(properties, "maxNumberStacks"),
            // The game works its costs out only while one is loaded.
            shelfCost = Current.Game == null ? ThingDefOf.Shelf.costStuffCount : ThingDefOf.Shelf.CostListAdjusted(stuff).Single(c => c.thingDef == stuff).count,
            inGame = DefDatabase<ThingDef>.GetNamedSilentFail("LWM_BigShelf") != null,
            takes = def.building.fixedStorageSettings.filter.AllowedDefCount,
            shelves = request.EnumerateArray().Select(n => n.GetString()).ToDictionary(n => n, n =>
            {
                var shelf = (Building_Storage)NamedThing(n);
                var comp = shelf.AllComps.Single(c => c.GetType().FullName == "LWM.DeepStorage.CompDeepStorage");
                return new { mass = ReadPath(comp, "limitingTotalFactorForCell"), stacks = DeepLimit(comp), priority = shelf.settings.Priority.ToString() };
            }),
        };
    }

    /// <summary>The settings this peer has, also in the menu.</summary>
    [DebugAction(Category, "Live: deep own settings", allowedGameStates = AllowedGameStates.Invalid)]
    public static void DeepOwnSettings()
    {
        using var none = JsonDocument.Parse("[]");
        Emit("deep_own_settings", new { settings = DeepSettings(none.RootElement) });
    }

    private static bool deepWindowHooked;

    // The mod's window for one kind of storage. The step "total mass" types a number into that
    // box, "priority" chooses one, and "own filter" ticks the box for a filter and allows nothing in it.
    private static Window DeepUnitWindow(string unit)
    {
        var type = AccessTools.Inner(AccessTools.TypeByName("LWM.DeepStorage.Dialog_DS_Settings"), "Dialog_DSU_Settings");
        HookSettingsWindow(type);
        if (!deepWindowHooked)
        {
            GuiHarmony.Patch(AccessTools.Method(type, "DoWindowContents"),
                prefix: new HarmonyMethod(typeof(Actions), nameof(TypeTotalMass)) { priority = Priority.Last });
            deepWindowHooked = true;
        }

        return (Window)System.Activator.CreateInstance(type, DefDatabase<ThingDef>.GetNamed(unit));
    }

    private static bool deepKindsHooked;

    // The mod's window with every kind of storage. The step "switch off" unticks the big shelf there.
    private static Window DeepKindsWindow()
    {
        var type = AccessTools.TypeByName("LWM.DeepStorage.Dialog_DS_Settings");
        HookSettingsWindow(type);
        if (!deepKindsHooked)
        {
            GuiHarmony.Patch(AccessTools.Method(type, "DoWindowContents"),
                prefix: new HarmonyMethod(typeof(Actions), nameof(SwitchOff)) { priority = Priority.Last });
            deepKindsHooked = true;
        }

        return (Window)System.Activator.CreateInstance(type);
    }

    private static void SwitchOff(ref HashSet<ThingDef> ___unitsToBeDisabled)
    {
        if (TakeStep("switch off", out _, whole: true))
        {
            ControlsUsed.Add(new { control = "switch off" });
            (___unitsToBeDisabled ??= []).Add(DefDatabase<ThingDef>.GetNamed("LWM_BigShelf"));
        }
    }

    private static void TypeTotalMass(ref float ___tmpMaxTotalMass, ref StoragePriority ___tmpStoragePriority, ref bool ___useCustomThingFilter, ref ThingFilter ___customThingFilter)
    {
        if (TakeStep("priority", out var chosen, whole: true))
        {
            ControlsUsed.Add(new { control = "priority", before = ___tmpStoragePriority.ToString(), after = chosen.GetString() });
            ___tmpStoragePriority = ParseHelper.FromString<StoragePriority>(chosen.GetString());
        }

        if (TakeStep("own filter", out _, whole: true))
        {
            ControlsUsed.Add(new { control = "own filter" });
            ___useCustomThingFilter = true;
            ___customThingFilter = new ThingFilter();
        }

        if (TakeStep("total mass", out var value, whole: true))
        {
            ControlsUsed.Add(new { control = "total mass", before = ___tmpMaxTotalMass, after = value.GetSingle() });
            ___tmpMaxTotalMass = value.GetSingle();
        }
    }

    /// <summary>After a haul layout: a big shelf instead of its stockpile, near the hauler.</summary>
    [DebugAction(Category, "Live: deep store layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DeepStoreLayoutRequest()
    {
        DeepStoreLayout(Str(Request(), "hauler"), Str(Request(), "shelf"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DeepStoreLayout(string haulerName, string name)
    {
        RequireSynchronized("The shelf must be synchronized");
        var hauler = (Pawn)NamedThing(haulerName);
        var map = hauler.Map;
        foreach (var zone in map.zoneManager.AllZones.OfType<Zone_Stockpile>().ToList())
        {
            zone.Delete();
        }

        var def = DefDatabase<ThingDef>.GetNamed("LWM_BigShelf");
        var shelf = (Building_Storage)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
        shelf.SetFactionDirect(Faction.OfPlayer);
        GenSpawn.Spawn(shelf, hauler.Position + new IntVec3(6, 0, 3), map, Rot4.North);
        shelf.settings.filter.SetAllowAll(null);
        shelf.settings.Priority = StoragePriority.Critical;
        Named.ids[name] = shelf.thingIDNumber;
        HaulLog.Clear();
        Emit("deep_store_layout", new { cell = shelf.Position.ToString() });
    }

    [DebugAction(Category, "Live: link deep shelves", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void LinkDeepShelvesRequest()
    {
        LinkDeepShelves(Str(Request(), "first"), Str(Request(), "second"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void LinkDeepShelves(string first, string second)
    {
        RequireSynchronized("Linking the shelves must be synchronized");
        var (one, two) = ((Building_Storage)NamedThing(first), (Building_Storage)NamedThing(second));
        var group = one.Map.storageGroups.NewGroup();
        group.InitFrom(one);
        one.SetStorageGroup(group);
        two.SetStorageGroup(group);
        Emit("shelves_linked", new { group.MemberCount });
    }

    /// <summary>Changes the limit of stacks per cell of the shelf "name" as the player's own dialog does.</summary>
    [DebugAction(Category, "Live: deep shelf limit", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DeepShelfLimit()
    {
        RequireInterface("Use shelf controls from the interface");
        var request = Request();
        var comp = ((Building_Storage)NamedThing(Str(request, "name"))).AllComps.Single(c => c.GetType().FullName == "LWM.DeepStorage.CompDeepStorage");
        AccessTools.Property(comp.GetType(), "MaxNumberStacks").SetValue(comp, Int(request, "limit", 0));
        Emit("deep_shelf_limit", new { });
    }

    [DebugAction(Category, "Live: deep shelf", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DeepShelfCommand()
    {
        RequireInterface("Use shelf controls from the interface");
        var command = Str(Request(), "command");
        var comp = command is "plan limit" or "plan reset"
            ? (ThingComp)AccessTools.Method("LWM.DeepStorage.DSStorageGroupUtility:GetOrTryMakeCompFrom")
                .Invoke(null, new object[] { NamedThing("plan") })
            : DeepComp;
        switch (command)
        {
            case "eject":
                var tab = DeepShelf.GetInspectTabs().Single(t => t.GetType().FullName == "LWM.DeepStorage.ITab_DeepStorage_Inventory");
                AccessTools.Method(tab.GetType(), "EjectTarget").Invoke(null, new object[] { NamedThing("steel") });
                break;
            case "forbid":
                NamedThing("wood").SetForbidden(true, false);
                break;
            case "plan limit":
            case "limit":
                AccessTools.Property(comp.GetType(), "MaxNumberStacks").SetValue(comp, 2);
                break;
            case "plan reset":
            case "reset":
                AccessTools.Method(comp.GetType(), "ResetSettings").Invoke(comp, null);
                break;
            case "rename":
            case "remove name":
                var type = AccessTools.TypeByName("LWM.DeepStorage.Dialog_CompSettings");
                var dialog = (Window)System.Activator.CreateInstance(type, DeepShelf);
                if (command == "rename")
                {
                    AccessTools.Field(type, "curName").SetValue(dialog, "Metals");
                    AccessTools.Method(type, "OnRenamed").Invoke(dialog, new object[] { "Metals" });
                }
                else
                    AccessTools.Method(type, "RemoveName").Invoke(dialog, null);
                break;
            default:
                throw new System.ArgumentException(command);
        }
        Emit("shelf_command", new { command });
    }
}
