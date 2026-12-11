using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace LiveTests;

// Values the harness's snapshots leave out, read from named things by path: a mod's unsaved field, a pawn's drafted
// state or skill. Both peers read the same paths, and the runner compares them.
public static partial class Actions
{
    /// <summary>
    /// Reads "reads", a list of {"thing": name, "path": dotted path}, from this peer. Each segment is a field or a
    /// property; "skill:Shooting" is the pawn's skill record of that def, "carried:MedicineHerbal" how many of that def
    /// its inventory holds, "tended" how many of its hediffs are tended, "room" the room a thing stands in. A missing
    /// segment fails the action with it.
    /// For example {"reads": [{"thing": "range", "path": "repairingDisabled"}, {"thing": "shooter", "path": "drafter.Drafted"}]}.
    /// </summary>
    [DebugAction(Category, "Live: read", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void Read()
    {
        var values = new Dictionary<string, string>();
        foreach (var read in Request().GetProperty("reads").EnumerateArray())
        {
            var thing = Str(read, "thing");
            var path = Str(read, "path");
            values[thing + ":" + path] = ShowRead(ReadPath(NamedThing(thing), path));
        }

        Emit("read", new { values });
    }

    private static object ReadPath(object owner, string path)
    {
        var current = owner;
        foreach (var segment in path.Split('.'))
        {
            Require(current != null, $"{path} is null before {segment}");
            if (segment.StartsWith("skill:", StringComparison.Ordinal))
            {
                var pawn = current as Pawn;
                Require(pawn?.skills != null, $"{segment} needs a pawn with skills");
                current = pawn.skills.GetSkill(DefDatabase<SkillDef>.GetNamed(segment.Substring(6)));
                continue;
            }

            if (segment.StartsWith("carried:", StringComparison.Ordinal))
            {
                var pawn = current as Pawn;
                Require(pawn?.inventory != null, $"{segment} needs a pawn with an inventory");
                current = pawn.inventory.innerContainer.TotalStackCountOfDef(DefDatabase<ThingDef>.GetNamed(segment.Substring(8)));
                continue;
            }

            if (segment == "room")
            {
                var thing = current as Thing;
                Require(thing is { Spawned: true }, $"{segment} needs a spawned thing");
                current = thing.GetRoom();
                continue;
            }

            if (segment == "tended")
            {
                var pawn = current as Pawn;
                Require(pawn?.health != null, $"{segment} needs a pawn with health");
                current = pawn.health.hediffSet.hediffs.Count(h => h.IsTended());
                continue;
            }

            var traverse = Traverse.Create(current);
            Require(traverse.Field(segment).FieldExists() || traverse.Property(segment).PropertyExists(),
                $"{current.GetType().Name} has no field or property {segment}");
            current = traverse.Field(segment).FieldExists() ? traverse.Field(segment).GetValue() : traverse.Property(segment).GetValue();
        }

        return current;
    }

    private static string ShowRead(object value)
    {
        return value switch
        {
            null => null,
            Def def => def.defName,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
    }
}
