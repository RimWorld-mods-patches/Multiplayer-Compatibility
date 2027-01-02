using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Fixtures a mod's cases need and the harness does not make: values set on named things, entries in a mod's own
// collections, a second colonist, a minified building to carry. They run as synchronized commands, so both peers start
// a case from the same state. Choosing from a gizmo's right-click menu runs from one peer's interface, as a player's
// click does.
public static partial class Actions
{
    static partial void RegisterFixtures()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SetNamed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(CallStatic));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PutInComponent));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(NameColonist));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GiveMinified));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SpawnColonist));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(Injure));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(Teleport));
        RegisterBillFixtures();
    }

    /// <summary>
    /// Moves a named pawn on every peer to the cell at an offset from where it stands, as if it had walked there. For
    /// example {"thing": "alice", "dx": 3, "dz": 0}.
    /// </summary>
    [DebugAction(Category, "Live: teleport", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void TeleportRequest()
    {
        var request = Request();
        var name = Str(request, "thing");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn is { Spawned: true }, $"{name} is not a spawned pawn");
        var cell = pawn.Position + new IntVec3(Int(request, "dx", 0), 0, Int(request, "dz", 0));
        Require(cell.InBounds(pawn.Map) && cell.Standable(pawn.Map), $"{name} cannot stand at {cell}");
        Teleport(name, cell.x, cell.z);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Teleport(string name, int x, int z)
    {
        RequireSynchronized("Moving a pawn must be synchronized");
        var pawn = (Pawn)NamedThing(name);
        pawn.Position = new IntVec3(x, 0, z);
        pawn.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        Emit("teleported", new { thing = name, cell = new[] { x, z } });
    }

    /// <summary>
    /// Calls the static "method" of "type" from this peer's interface, as a mod's button or dialog does: "args" are text,
    /// converted to each parameter's type (see ConvertText), and the overload whose parameters all take them is called.
    /// In a multiplayer game only a synced method reaches the other peer.
    /// </summary>
    [DebugAction(Category, "Live: ui call", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void UiCall()
    {
        RequireInterface("Call from the interface, like a player");
        var request = Request();
        var type = GenTypes.GetTypeInAnyAssembly(Str(request, "type") ?? "");
        Require(type != null, $"No type {Str(request, "type")}; is its mod loaded?");
        var texts = request.GetProperty("args").EnumerateArray().Select(a => a.GetString()).ToArray();
        var methodName = Str(request, "method");
        foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => (m.Name == methodName) && (m.GetParameters().Length == texts.Length)))
        {
            var args = TryConvertAll(texts, method.GetParameters());
            if (args == null)
            {
                continue;
            }

            method.Invoke(null, args);
            Emit("ui_called", new { type = type.FullName, method = methodName, args = texts });
            return;
        }

        throw new InvalidOperationException($"No static {type.Name}.{methodName} takes ({string.Join(", ", texts)})");
    }

    // Null when a text does not convert to its parameter, such as a def name for a Thing.
    private static object[] TryConvertAll(string[] texts, ParameterInfo[] parameters)
    {
        var args = new object[texts.Length];
        for (var i = 0; i < texts.Length; i++)
        {
            var type = parameters[i].ParameterType;
            if (typeof(Thing).IsAssignableFrom(type))
            {
                var thing = Named.ids.ContainsKey(texts[i]) ? NamedThing(texts[i]) : null;
                if (!type.IsInstanceOfType(thing))
                {
                    return null;
                }

                args[i] = thing;
                continue;
            }

            if (typeof(Def).IsAssignableFrom(type) && (GenDefDatabase.GetDefSilentFail(type, texts[i]) == null))
            {
                return null;
            }

            try
            {
                args[i] = ConvertText(texts[i], type);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        return args;
    }

    /// <summary>
    /// Spawns "name", a new player colonist who can do the work type "work", rested and fed, on a free cell near the
    /// named thing "near", on every peer. For a case that needs a colonist with a skill whatever colonists the game
    /// generated.
    /// </summary>
    [DebugAction(Category, "Live: spawn colonist", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnColonistRequest()
    {
        var request = Request();
        Require(DefDatabase<WorkTypeDef>.GetNamedSilentFail(Str(request, "work") ?? "") != null, $"Unknown work type {Str(request, "work")}");
        SpawnColonist(Str(request, "name"), Str(request, "near"), Str(request, "work"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnColonist(string name, string near, string work)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name} already exists");
        var center = NamedThing(near);
        Require(center is { Spawned: true }, $"{near} is not spawned");
        var map = center.Map;
        var workType = DefDatabase<WorkTypeDef>.GetNamed(work);
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false, validatorPostGear: p => !p.WorkTypeIsDisabled(workType)));
        pawn.needs.rest.CurLevel = 1f;
        pawn.needs.food.CurLevel = 1f;
        var cell = GenRadial.RadialCellsAround(center.Position, 10, false)
            .Where(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && (c.GetFirstPawn(map) == null))
            .DefaultIfEmpty(IntVec3.Invalid)
            .First();
        Require(cell.IsValid, $"No free cell near {near} for {name}");
        GenSpawn.Spawn(pawn, cell, map);
        Named.ids[name] = pawn.thingIDNumber;
        Emit("spawned", new { name, id = pawn.thingIDNumber, def = pawn.def.defName, downed = pawn.Downed });
    }

    /// <summary>
    /// Gives the named pawn "pawn" a fresh, untended injury of "hediff" (such as Cut) and "severity" on its torso, on
    /// every peer; with "downed", also anesthetic, so a doctor tends it where it lies.
    /// </summary>
    [DebugAction(Category, "Live: injure", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void InjureRequest()
    {
        var request = Request();
        Require(DefDatabase<HediffDef>.GetNamedSilentFail(Str(request, "hediff") ?? "") != null, $"Unknown hediff {Str(request, "hediff")}");
        Injure(Str(request, "pawn"), Str(request, "hediff"), request.GetProperty("severity").GetSingle(), Flag(request, "downed"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Injure(string name, string hediffName, float severity, bool downed)
    {
        RequireSynchronized("Injuring must be synchronized");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn?.health != null, $"{name} is not a pawn with health");
        var torso = pawn.health.hediffSet.GetNotMissingParts().FirstOrDefault(p => p.def == BodyPartDefOf.Torso);
        var hediff = HediffMaker.MakeHediff(DefDatabase<HediffDef>.GetNamed(hediffName), pawn, torso);
        hediff.Severity = severity;
        pawn.health.AddHediff(hediff, torso);
        if (downed)
        {
            pawn.health.AddHediff(HediffDefOf.Anesthetic);
        }

        Emit("injured", new { pawn = name, hediff = hediffName, load_id = hediff.loadID, tendable = hediff.TendableNow() });
    }

    /// <summary>
    /// Chooses an option of a mod's menu for the named pawn "pawn"'s first tendable hediff, from this peer's interface:
    /// "type" and "method", a static method taking the hediff and returning the menu's options, as the health tab
    /// builds them; "option_key" the label key of the option.
    /// </summary>
    [DebugAction(Category, "Live: hediff option", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void HediffOption()
    {
        RequireInterface("Choose from the interface, like a player");
        var request = Request();
        var pawn = NamedThing(Str(request, "pawn")) as Pawn;
        Require(pawn?.health != null, $"{Str(request, "pawn")} is not a pawn with health");
        var hediff = pawn.health.hediffSet.hediffs.FirstOrDefault(h => h.TendableNow());
        Require(hediff != null, $"{Str(request, "pawn")} has no tendable hediff");
        var type = GenTypes.GetTypeInAnyAssembly(Str(request, "type") ?? "");
        Require(type != null, $"No type {Str(request, "type")}; is its mod loaded?");
        var method = AccessTools.Method(type, Str(request, "method"), [typeof(Hediff)]);
        Require(method != null, $"No {type.Name}.{Str(request, "method")} taking a hediff");
        var options = ((System.Collections.Generic.IEnumerable<FloatMenuOption>)method.Invoke(null, [hediff])).ToList();
        var key = Str(request, "option_key");
        // Mods capitalize labels whose translation starts in lower case, such as the medical care categories.
        var option = options.FirstOrDefault(o => LabelMatches(key, o.Label) || (o.Label == key.Translate().CapitalizeFirst().ToString()));
        Require((option?.action != null) && !option.Disabled, $"{method.Name} offers no option with key {key}; it offers: "
            + string.Join(", ", options.Select(o => $"\"{o.Label}\"")));
        option.Chosen(colonistOrdering: false, null);
        Emit("hediff_option", new { pawn = Str(request, "pawn"), hediff = hediff.def.defName, option = option.Label });
    }

    /// <summary>Sets "path" of the named "thing" to "value" on every peer; see ConvertText for values.</summary>
    [DebugAction(Category, "Live: set", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SetRequest()
    {
        var request = Request();
        SetNamed(Str(request, "thing"), Str(request, "path"), Str(request, "value"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetNamed(string thing, string path, string value)
    {
        RequireSynchronized("Setting must be synchronized");
        var after = SetText(NamedThing(thing), path, value);
        Emit("set", new { thing, path, value = ShowRead(after) });
    }

    /// <summary>
    /// Sets a static "path" of "type" to "value" on this peer only, such as a mod setting each player keeps for
    /// themselves. Run it on every peer that needs it.
    /// </summary>
    [DebugAction(Category, "Live: set static", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SetStaticRequest()
    {
        RequireInterface("A player's own setting is set from their interface");
        var request = Request();
        var type = GenTypes.GetTypeInAnyAssembly(Str(request, "type") ?? "");
        Require(type != null, $"No type {Str(request, "type")}; is its mod loaded?");
        var segments = Str(request, "path").Split('.');
        var owner = Traverse.Create(type).Field(segments[0]);
        Require(owner.FieldExists(), $"{type.Name} has no static field {segments[0]}");
        var after = segments.Length == 1
            ? SetStatic(owner, Str(request, "value"))
            : SetText(owner.GetValue(), string.Join(".", segments.Skip(1)), Str(request, "value"));
        Emit("set", new { type = type.FullName, path = Str(request, "path"), value = ShowRead(after) });
    }

    private static object SetStatic(Traverse field, string value)
    {
        var converted = ConvertText(value, field.GetValueType());
        field.SetValue(converted);
        return converted;
    }

    /// <summary>Calls the static "method" of "type" on every peer, with "args", names of things.</summary>
    [DebugAction(Category, "Live: call", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void CallRequest()
    {
        var request = Request();
        var args = request.GetProperty("args").EnumerateArray().Select(a => a.GetString()).ToArray();
        CallStatic(Str(request, "type"), Str(request, "method"), args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void CallStatic(string typeName, string methodName, string[] args)
    {
        RequireSynchronized("Calls that set up a fixture must be synchronized");
        var things = args.Select(NamedThing).ToArray();
        var type = GenTypes.GetTypeInAnyAssembly(typeName);
        Require(type != null, $"No type {typeName}; is its mod loaded?");
        var method = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name == methodName && m.GetParameters().Length == things.Length
                && m.GetParameters().Zip(things, (p, t) => p.ParameterType.IsInstanceOfType(t)).All(fits => fits));
        Require(method != null, $"No static {type.Name}.{methodName} taking {string.Join(", ", things.Select(t => t.GetType().Name))}");
        method.Invoke(null, things.Cast<object>().ToArray());
        Emit("called", new { type = typeName, method = methodName, args });
    }

    /// <summary>
    /// Sets an entry of a dictionary field of a map, game or world component on every peer: "component" is its type,
    /// "field" the dictionary, "key" and "value" names of things.
    /// </summary>
    [DebugAction(Category, "Live: put", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PutRequest()
    {
        var request = Request();
        PutInComponent(Str(request, "component"), Str(request, "field"), Str(request, "key"), Str(request, "value"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PutInComponent(string component, string field, string key, string value)
    {
        RequireSynchronized("Fixtures must be synchronized");
        var type = GenTypes.GetTypeInAnyAssembly(component);
        Require(type != null, $"No component type {component}; is its mod loaded?");
        var owner = Find.Maps.SelectMany(m => m.components).Cast<object>().Concat(Current.Game.components).Concat(Find.World.components)
            .FirstOrDefault(type.IsInstanceOfType);
        Require(owner != null, $"No map, game or world component of type {component}");
        var dictionary = Traverse.Create(owner).Field(field).GetValue() as System.Collections.IDictionary;
        Require(dictionary != null, $"{type.Name}.{field} is not a dictionary");
        dictionary[NamedThing(key)] = NamedThing(value);
        Emit("put", new { component, field, key, value });
    }

    /// <summary>Names the free colonist at "index", by thing ID, on every peer: for a case that needs a second colonist.</summary>
    [DebugAction(Category, "Live: name colonist", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void NameColonistRequest()
    {
        var request = Request();
        NameColonist(Str(request, "name"), request.GetProperty("index").GetInt32());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void NameColonist(string name, int index)
    {
        RequireSynchronized("Naming must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var colonists = Find.Maps.First().mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).ToList();
        Require(index < colonists.Count, $"There are only {colonists.Count} colonists");
        Named.ids[name] = colonists[index].thingIDNumber;
        Emit("named", new { name, id = colonists[index].thingIDNumber, def = colonists[index].def.defName });
    }

    /// <summary>Puts a minified "def" (a building, such as a bedroll) into the named pawn "to"'s inventory, on every peer.</summary>
    [DebugAction(Category, "Live: give minified", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GiveMinifiedRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { Minifiable: true }, $"{Str(request, "def")} is not a minifiable building");
        GiveMinified(Str(request, "to"), def.defName);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GiveMinified(string to, string defName)
    {
        RequireSynchronized("Giving must be synchronized");
        var pawn = NamedThing(to) as Pawn;
        Require(pawn?.inventory != null, $"{to} is not a pawn with an inventory");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var building = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
        building.SetFactionDirect(Faction.OfPlayer);
        var minified = building.MakeMinified();
        Require(pawn.inventory.innerContainer.TryAdd(minified), $"{to} could not take a minified {defName}");
        Emit("given", new { to, def = defName, count = 1 });
    }

    /// <summary>
    /// Chooses an option of the right-click menu of a named thing's gizmo, from this peer's interface: "gizmo" is its
    /// type, "option_key" the label key of the option.
    /// </summary>
    [DebugAction(Category, "Live: gizmo option", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GizmoOption()
    {
        RequireInterface("Choose from the interface, like a player");
        var request = Request();
        var gizmo = FindGizmo(NamedThing(Str(request, "thing")), Str(request, "gizmo"), null);
        var options = gizmo.RightClickFloatMenuOptions.ToList();
        var key = Str(request, "option_key");
        // Allow Tool indents the labels of its options.
        var option = options.FirstOrDefault(o => LabelMatches(key, o.Label.TrimStart()));
        Require(option?.action != null && !option.Disabled, $"{gizmo.GetType().Name} offers no option with key {key}; it offers: "
            + string.Join(", ", options.Select(o => $"\"{o.Label}\"")));
        option.Chosen(colonistOrdering: true, null);
        Emit("gizmo_option", new { thing = Str(request, "thing"), gizmo = gizmo.GetType().Name, option = option.Label });
    }

    // Sets owner.a.b.c from text, through fields and properties. Returns the new value.
    private static object SetText(object owner, string path, string value)
    {
        var segments = path.Split('.');
        var parent = segments.Length == 1 ? owner : ReadPath(owner, string.Join(".", segments.Take(segments.Length - 1)));
        var traverse = Traverse.Create(parent);
        var last = segments[segments.Length - 1];
        var member = traverse.Field(last).FieldExists() ? traverse.Field(last) : traverse.Property(last);
        Require(member.FieldExists() || member.PropertyExists(), $"{parent.GetType().Name} has no field or property {last}");
        var converted = ConvertText(value, member.GetValueType());
        member.SetValue(converted);
        return converted;
    }

    // A bool, number, enum member, def name or the name of a thing.
    private static object ConvertText(string value, Type type)
    {
        if (type == typeof(bool))
        {
            return bool.Parse(value);
        }

        if (type == typeof(float))
        {
            return float.Parse(value, CultureInfo.InvariantCulture);
        }

        if (type == typeof(int))
        {
            return int.Parse(value, CultureInfo.InvariantCulture);
        }

        if (type.IsEnum)
        {
            return Enum.Parse(type, value);
        }

        if (typeof(Def).IsAssignableFrom(type))
        {
            return GenDefDatabase.GetDef(type, value);
        }

        return typeof(Thing).IsAssignableFrom(type) ? NamedThing(value) : value;
    }
}
