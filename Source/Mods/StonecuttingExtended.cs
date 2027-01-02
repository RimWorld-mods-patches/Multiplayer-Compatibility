using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Stonecutting Extended by Scherub</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2571676542"/>
[MpCompatFor("scherub.stonecuttingextended")]
internal class StonecuttingExtended
{
    private static Func<object> _modSettings;
    private static object _settings;
    private static AccessTools.FieldRef<object, int> _usedSkill;
    private static AccessTools.FieldRef<object, float> _skillLearnFactor;

    // What the mod's DefsUpdater writes, found once: it searches every recipe each time, too slow for a colony switch.
    private static Func<float> _workAmount;
    private static Func<float> _bulkWorkAmount;
    private static Dictionary<int, SkillDef> _skills;
    private static List<RecipeDef> _recipes;
    private static List<RecipeDef> _bulkRecipes;
    private static List<SkillNeed> _speedSkillNeeds;

    public StonecuttingExtended(ModContentPack mod)
    {
        // The mod writes its settings, each player's own, into its recipes and its stonecutting speed.
        var modType = AccessTools.TypeByName("StonecuttingExtended.StonecuttingMod");
        var settings = AccessTools.TypeByName("StonecuttingExtended.Settings.StonecuttingSettings");
        _modSettings = AccessTools.MethodDelegate<Func<object>>(AccessTools.DeclaredPropertyGetter(modType, "Settings"));
        _usedSkill = AccessTools.FieldRefAccess<int>(settings, "usedSkill");
        _skillLearnFactor = AccessTools.FieldRefAccess<float>(settings, "skillLearnFactor");
        var workAmountMultiplier = AccessTools.FieldRefAccess<float>(settings, "workAmountMultiplier");
        var bulkWorkAmountMultiplier = AccessTools.FieldRefAccess<float>(settings, "bulkWorkAmountMultiplier");

        var skill = AccessTools.TypeByName("StonecuttingExtended.Skill");
        SyncedModSettings.Register(mod, modType,
        [
            new SyncedModSettings.Setting<int>("usedSkill", () => ref _usedSkill(ModSettings()),
                valid: value => Enum.IsDefined(skill, value)),
            // The window's sliders round to two decimals each time they draw.
            new SyncedModSettings.Setting<float>("workAmountMultiplier",
                () => ref workAmountMultiplier(ModSettings()), SameToSlider),
            new SyncedModSettings.Setting<float>("bulkWorkAmountMultiplier",
                () => ref bulkWorkAmountMultiplier(ModSettings()), SameToSlider),
            new SyncedModSettings.Setting<float>("skillLearnFactor",
                () => ref _skillLearnFactor(ModSettings()), SameToSlider),
        ], installedChanged: UpdateDefs);
    }

    // Looked up on first use: the mod may load after compat.
    private static object ModSettings()
    {
        return _settings ??= _modSettings();
    }

    private static bool SameToSlider(float a, float b)
    {
        return Math.Round(a, 2) == Math.Round(b, 2);
    }

    private static void UpdateDefs()
    {
        if (_recipes == null)
        {
            FindDefs();
        }

        var skill = _skills[_usedSkill(ModSettings())];
        for (var i = 0; i < _speedSkillNeeds.Count; i++)
        {
            _speedSkillNeeds[i].skill = skill;
        }

        UpdateRecipes(_recipes, _workAmount(), skill);
        UpdateRecipes(_bulkRecipes, _bulkWorkAmount(), skill);
    }

    private static void UpdateRecipes(List<RecipeDef> recipes, float workAmount, SkillDef skill)
    {
        var learnFactor = _skillLearnFactor(ModSettings());
        for (var i = 0; i < recipes.Count; i++)
        {
            var recipe = recipes[i];
            recipe.workAmount = workAmount;
            recipe.workSkill = skill;
            recipe.workSkillLearnFactor = learnFactor;
        }
    }

    // The same defs, amounts and skills as DefsUpdater's.
    private static void FindDefs()
    {
        var settings = ModSettings();
        _workAmount = AccessTools.MethodDelegate<Func<float>>(
            AccessTools.DeclaredMethod(settings.GetType(), "GetWorkAmount"), settings);
        _bulkWorkAmount = AccessTools.MethodDelegate<Func<float>>(
            AccessTools.DeclaredMethod(settings.GetType(), "GetBulkWorkAmount"), settings);

        var skillDef = AccessTools.DeclaredMethod("StonecuttingExtended.Defs.DefsUpdater:GetSkillDef");
        _skills = Enum.GetValues(AccessTools.TypeByName("StonecuttingExtended.Skill")).Cast<object>()
            .ToDictionary(Convert.ToInt32, value => (SkillDef)skillDef.Invoke(null, [value]));
        _speedSkillNeeds = DefDatabase<StatDef>.GetNamed("StonecuttingSpeed").skillNeedFactors;

        var recipes = DefDatabase<RecipeDef>.AllDefsListForReading
            .Where(r => r.defName.StartsWith("Make_StoneBlocks")).ToList();
        _bulkRecipes = recipes.Where(r => r.defName.Contains("Bulk")).ToList();
        _recipes = recipes.Except(_bulkRecipes).ToList();
    }
}
