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
        var option = options.FirstOrDefault(o => LabelMatches(key, o.Label));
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
