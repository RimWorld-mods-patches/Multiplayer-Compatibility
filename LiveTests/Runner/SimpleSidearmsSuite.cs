using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Simple Sidearms: a colonist carries several weapons, and the mod remembers which ones and which to use when. Players
/// choose with the colonist's sidearm gizmo, and the mod itself switches weapons in the tick: to the preferred one, to a
/// melee weapon when an enemy attacks at close range, and to the better gun for the distance. The peers part if a click
/// changes the memory on the clicking peer alone, or if the tick follows each player's own settings. The client alone acts
/// in every case, and the host only lays it out. The mod's Workshop build lists RimWorld up to 1.6, and players run it on
/// 1.7.
/// </summary>
internal sealed class SimpleSidearmsSuite : CompatSuite
{
    private const string ModId = "petetimessix.simplesidearms";
    private const string WeaponAssignment = "PeteTimesSix.SimpleSidearms.Utilities.WeaponAssingment";

    // The names the test mod's sidearm layout knows its pawns by.
    private const string Fighter = "fighter";
    private const string Attacker = "attacker";
    private const string Target = "target";

    private const string Revolver = "revolver";
    private const string Pistol = "pistol";
    private const string Rifle = "rifle";
    private const string Knife = "knife";
    private const string SpareKnife = "spare knife";

    // How the mod's memory names a kind of weapon: its def and what it is made of.
    private const string RevolverKind = "Gun_Revolver";
    private const string PistolKind = "Gun_Autopistol";
    private const string KnifeDef = "MeleeWeapon_Knife";
    private const string KnifeKind = KnifeDef + "/Steel";
    private const string ClubDef = "MeleeWeapon_Club";

    // The tab and the checkbox in the mod's settings window that switch to a melee weapon at close range.
    private const string TriggersTab = "button Triggers";
    private const string CloseCombatSwitch = "Melee combat autoswitch";

    // The tab with the limits on which weapons, and how many, a colonist may carry as sidearms.
    private const string LimitsTab = "button Limits";

    // How long to wait for the running game: a wait takes seconds, and a desync, which stops the game, is named after it.
    private const int RunSeconds = 60;

    // At higher speeds, the games can stop some ticks late, in which a fight goes on.
    private const string FightSpeed = "Normal";

    private static readonly Weapon _revolverInHand = new(Revolver, "Gun_Revolver", "equipped");
    private static readonly Weapon _knifeCarried = new(Knife, KnifeDef, "carried");

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "simple-sidearms",
        "Simple Sidearms' gizmo, weapon switches in a fight, and settings",
        [
            new(ModId, "Simple sidearms", "https://steamcommunity.com/sharedfiles/filedetails/?id=927155256", AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new SimpleSidearmsSuite(h, c, t));

    public SimpleSidearmsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    private sealed record Weapon(string Name, string Def, string Place, int Dx = 0, int Dz = 0, bool Unknown = false);

    protected override string Prefix => "SS";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("SS01", "An armed colonist and their weapon", async () =>
                new JsonArray(await Name("colonist", "armed"), await Name("weapon", "weapon", of: "colonist"))),
            new("SS02", "Client drops the weapon", DropAsync),
            new("SS03", "Client orders a colonist to equip a knife as a sidearm; both peers carry and remember it",
                EquipAsSidearmAsync),
            new("SS04", "Client picks melee, ranged and by skill in the gizmo; the colonist draws the same weapon on the same "
                + "tick of both peers", WeaponModeAsync),
            new("SS05", "Client sets a default ranged and a preferred melee weapon in the gizmo, and clears them",
                PreferencesAsync),
            new("SS06", "Client has a colonist equip a specific weapon with the gizmo, and releases it", ForcedWeaponAsync),
            new("SS07", "Client picks a weapon for a drafted colonist, who goes back to their own once undrafted",
                DraftedWeaponAsync),
            new("SS08", "Client sets a colonist to fight unarmed with the gizmo, and back", UnarmedAsync),
            new("SS09", "Client has a colonist remember a weapon, forget a lost one, and drop and forget a third",
                ForgetAsync),
            new("SS10", "Client drops one of two knives from the Gear tab; both peers forget that one only", GearTabDropAsync),
            new("SS11", "An enemy attacks a gunman at close range; they switch to their knife on the same tick of both peers",
                () => CloseFightAsync(shooting: 10, dropsGun: false)),
            new("SS12", "The same for a colonist without skills, who drops the gun in the switch",
                () => CloseFightAsync(shooting: 0, dropsGun: true)),
            new("SS13", "A drafted colonist takes the better gun for a distant target on the same tick of both peers",
                RangedSwitchAsync),
            new("SS14", "Client rejoins; both peers remember the same, and the gizmo still works",
                () => WithOrdinaryPauseAsync(RejoinAsync)),
            // The settings come last: without synced ones the peers part here.
            new("SS15", "Client switches the close range switch off in the mod's settings, and on again; both peers fight by it",
                SettingsAsync) { NeedsWindow = true },
            new("SS16", "Client lowers the chance to keep a gun on the curve in the mod's settings; both peers drop it in the switch",
                CurveAsync) { NeedsWindow = true },
            new("SS17", "Client picks a preset in the mod's settings, and rejoins; both peers have all its settings",
                () => WithOrdinaryPauseAsync(PresetAsync)) { NeedsWindow = true },
            new("SS18", "Client takes the knife out of the allowed sidearms in the mod's settings, and puts it back; both peers "
                + "have the same weapons", SelectionAsync) { NeedsWindow = true },
        ];
    }

    private async Task<JsonNode> DropAsync()
    {
        // Pawn, weapon, intentional drop, and forget it: a remembered sidearm is picked up again at once.
        await Invoke(client, WeaponAssignment, "DropSidearm", args: ["colonist", "weapon", "true", "true"], select: "colonist");
        await RunAndStopAsync("weapon dropped", new JsonObject { ["weapon"] = "weapon" });
        return Arr(await WaitInspect(i => Spawned(i, "weapon")));
    }

    private async Task<JsonNode> EquipAsSidearmAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, new(Knife, KnifeDef, "ground", Dx: 5)]);
        await Select(client, Fighter);
        // The game's own option to equip it, which replaces the revolver, has the same key.
        var order = await RightClick(client, Knife, "Equip", "as sidearm");
        await RunAndStopAsync("weapon carried", new JsonObject { ["pawn"] = Fighter, ["weapon"] = Knife });
        var carried = await PeersAsync("The fighter must hold the revolver, and carry and remember the knife",
            f => Holds(f, Revolver) && Has(f, "carried", Knife) && Has(f, "remembered", KnifeKind));
        return new JsonObject { ["order"] = order.DeepClone(), ["carried"] = Arr(carried) };
    }

    private async Task<JsonNode> WeaponModeAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, _knifeCarried]);
        await ClickIconAsync("melee");
        var melee = await PeersAsync("The mode must be melee", f => Is(f, "mode", "Melee"));
        var drawn = await RunUntilHeldAsync(Knife);
        await ClickIconAsync("ranged");
        var ranged = await PeersAsync("The mode must be ranged", f => Is(f, "mode", "Ranged"));
        var back = await RunUntilHeldAsync(Revolver);
        await ClickIconAsync("skill");
        var skill = await PeersAsync("The mode must be by skill", f => Is(f, "mode", "BySkill"));
        return new JsonObject
        {
            ["melee"] = Arr(melee),
            ["drawn"] = drawn,
            ["ranged"] = Arr(ranged),
            ["back"] = back,
            ["skill"] = Arr(skill),
        };
    }

    private async Task<JsonNode> PreferencesAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, new(Pistol, "Gun_Autopistol", "carried"), _knifeCarried]);
        await ClickWeaponAsync(Pistol);
        await ClickWeaponAsync(Knife);
        var set = await PeersAsync("The pistol must be the default ranged weapon, and the knife the preferred melee one",
            f => Is(f, "defaultRanged", PistolKind) && Is(f, "preferredMelee", KnifeKind) && Holds(f, Revolver));
        var drawn = await RunUntilHeldAsync(Pistol);
        await ClickWeaponAsync(Pistol, right: true);
        await ClickWeaponAsync(Knife, right: true);
        var cleared = await PeersAsync("No weapon may be the default or the preferred one, and all stay with the fighter",
            f => Is(f, "defaultRanged", null) && Is(f, "preferredMelee", null) && Holds(f, Pistol) && Has(f, "carried", Knife));
        return new JsonObject { ["set"] = Arr(set), ["drawn"] = drawn, ["cleared"] = Arr(cleared) };
    }

    private async Task<JsonNode> ForcedWeaponAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, _knifeCarried]);
        await ClickWeaponAsync(Knife);
        await PeersAsync("The knife must be the preferred melee weapon", f => Is(f, "preferredMelee", KnifeKind));
        // The second click equips it at once, also in a paused game.
        await ClickWeaponAsync(Knife);
        var forced = await PeersAsync("The fighter must hold the knife, and be told to keep it",
            f => Is(f, "forced", KnifeKind) && Holds(f, Knife) && Has(f, "carried", Revolver));
        // A gunman's own choice is the revolver, so only the order keeps the knife in hand.
        await RunForAsync(400);
        var kept = await PeersAsync("The fighter must still hold the knife", f => Holds(f, Knife));
        await ClickWeaponAsync(Knife, right: true);
        var released = await PeersAsync("No weapon may be forced", f => Is(f, "forced", null));
        return new JsonObject
        {
            ["forced"] = Arr(forced),
            ["kept"] = Arr(kept),
            ["released"] = Arr(released),
            ["own"] = await RunUntilHeldAsync(Revolver),
        };
    }

    private async Task<JsonNode> DraftedWeaponAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, _knifeCarried]);
        await DraftAsync(true);
        await ClickWeaponAsync(Knife);
        var forced = await PeersAsync("The drafted fighter must hold the knife, and be told to keep it while drafted",
            f => Is(f, "draftedForced", KnifeKind) && Is(f, "forced", null) && Holds(f, Knife));
        await RunForAsync(200);
        var kept = await PeersAsync("The drafted fighter must still hold the knife", f => Holds(f, Knife));
        await DraftAsync(false);
        var undrafted = await PeersAsync("The order must end with the draft", f => Is(f, "draftedForced", null));
        return new JsonObject
        {
            ["forced"] = Arr(forced),
            ["kept"] = Arr(kept),
            ["undrafted"] = Arr(undrafted),
            ["own"] = await RunUntilHeldAsync(Revolver),
        };
    }

    private async Task<JsonNode> UnarmedAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, _knifeCarried]);
        await ClickIconAsync("unarmed");
        var preferred = await PeersAsync("The fighter must prefer to fight unarmed",
            f => IsOn(f, "preferredUnarmed") && Holds(f, Revolver));
        await ClickIconAsync("unarmed");
        var forced = await PeersAsync("The fighter must put the revolver away, and be told to stay unarmed",
            f => IsOn(f, "forcedUnarmed") && Holds(f, null) && Has(f, "carried", Revolver));
        await RunForAsync(400);
        var kept = await PeersAsync("The fighter must still be unarmed", f => Holds(f, null));
        await ClickIconAsync("unarmed", right: true);
        await PeersAsync("The fighter must be free to take a weapon", f => !IsOn(f, "forcedUnarmed") && IsOn(f, "preferredUnarmed"));
        await ClickIconAsync("unarmed", right: true);
        var cleared = await PeersAsync("The fighter must not prefer to fight unarmed", f => !IsOn(f, "preferredUnarmed"));
        return new JsonObject
        {
            ["preferred"] = Arr(preferred),
            ["forced"] = Arr(forced),
            ["kept"] = Arr(kept),
            ["cleared"] = Arr(cleared),
            ["own"] = await RunUntilHeldAsync(Revolver),
        };
    }

    private async Task<JsonNode> ForgetAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, _knifeCarried with { Unknown = true }, new("club", ClubDef, "lost")]);
        await ClickWeaponAsync(Knife);
        var remembered = await PeersAsync("The fighter must remember the knife", f => Has(f, "remembered", KnifeKind));
        await ClickAsync(new JsonObject { ["memory"] = ClubDef }, right: true);
        var forgotten = await PeersAsync("The fighter must forget the lost club, and only it",
            f => RemembersOnly(f, RevolverKind, KnifeKind));
        await ClickWeaponAsync(Knife, right: true);
        var dropped = await PeersAsync("The fighter must drop the knife and forget it",
            f => RemembersOnly(f, RevolverKind) && !Has(f, "carried", Knife), Knife);
        // A remembered weapon would be picked up again as soon as the colonist looks for something to do.
        await RunForAsync(600);
        var left = await PeersAsync("The fighter must leave the knife alone",
            f => Holds(f, Revolver) && !Has(f, "carried", Knife) && RemembersOnly(f, RevolverKind));
        return new JsonObject
        {
            ["remembered"] = Arr(remembered),
            ["forgotten"] = Arr(forgotten),
            ["dropped"] = Arr(dropped),
            ["left"] = Arr(left),
        };
    }

    private async Task<JsonNode> GearTabDropAsync()
    {
        // The mod forgets one knife for each drop. If the click forgot one on its own too, they would forget both.
        await LayOutAsync([Gunman()], [_revolverInHand, _knifeCarried, new(SpareKnife, KnifeDef, "carried")]);
        await Invoke(client, "RimWorld.ITab_Pawn_Gear", "InterfaceDrop", [Knife], select: Fighter, newInstance: true);
        await PeersAsync("The fighter must drop the knife", f => !Has(f, "carried", Knife), Knife);
        // Whatever else the click sent has run by then.
        await RunForAsync(60);
        return Arr(await PeersAsync("The fighter must forget the dropped knife, and remember the one they still have",
            f => Has(f, "carried", SpareKnife) && RemembersOnly(f, RevolverKind, KnifeKind), Knife));
    }

    private async Task<JsonNode> CloseFightAsync(int shooting, bool dropsGun)
    {
        await LayOutFightAsync(shooting);
        await RunFightUntilHeldAsync(Knife);
        var switched = await PeersAsync(dropsGun ? "The fighter must drop the revolver for the knife"
            : "The fighter must put the revolver away for the knife",
            f => Holds(f, Knife) && Has(f, "carried", Revolver) != dropsGun, dropsGun ? Revolver : null);
        var switches = await SwitchesAsync();
        // The rest of the fight, with the knife, goes the same way too.
        await RunForAsync(300, FightSpeed);
        var after = await PeersAsync("The peers must agree after the fight", _ => true);
        return new JsonObject { ["switched"] = Arr(switched), ["switches"] = switches, ["after"] = Arr(after) };
    }

    private async Task<JsonNode> RangedSwitchAsync()
    {
        // At 22 cells, the rifle hits more often than the autopistol, and both reach.
        await LayOutAsync([Gunman(dx: -12), Pawn(Target, dx: 10, enemy: true, stunned: true)],
            [new(Pistol, "Gun_Autopistol", "equipped"), new(Rifle, "Gun_BoltActionRifle", "carried")]);
        await DraftAsync(true);
        await RunFightUntilHeldAsync(Rifle);
        var switched = await PeersAsync("The fighter must hold the rifle", f => Holds(f, Rifle) && Has(f, "carried", Pistol));
        var switches = await SwitchesAsync();
        await RunForAsync(300, FightSpeed);
        var after = await PeersAsync("The peers must agree after the shots", _ => true);
        return new JsonObject { ["switched"] = Arr(switched), ["switches"] = switches, ["after"] = Arr(after) };
    }

    private async Task<JsonNode> RejoinAsync()
    {
        await LayOutAsync([Gunman()], [_revolverInHand, _knifeCarried, new(Pistol, "Gun_Autopistol", "carried")]);
        await ClickIconAsync("melee");
        await ClickWeaponAsync(Pistol);
        await ClickWeaponAsync(Knife);
        await PeersAsync("The knife must be the preferred melee weapon", f => Is(f, "preferredMelee", KnifeKind));
        await ClickWeaponAsync(Knife);
        var before = await PeersAsync("The fighter must hold the knife, and be told to keep it",
            f => Is(f, "mode", "Melee") && Is(f, "defaultRanged", PistolKind) && Is(f, "forced", KnifeKind) && Holds(f, Knife));
        var join = await WarmJoinAsync();
        var after = await PeersAsync("The fighter must still hold the knife", f => Holds(f, Knife));
        var evidence = new JsonObject { ["before"] = Arr(before), ["join"] = join, ["after"] = Arr(after) };
        // Loading the game starts the colonist's job again, which is not the mod's.
        var (kept, loaded) = (WithoutJob(FighterOf(before[0])), WithoutJob(FighterOf(after[0])));
        if (!JsonNode.DeepEquals(kept, loaded))
        {
            throw new CaseFailure("The rejoin changed what the fighter has or remembers: "
                + $"{kept.ToJsonString()} -> {loaded.ToJsonString()}", evidence);
        }

        await ClickIconAsync("ranged");
        await ClickWeaponAsync(Knife, right: true);
        evidence["released"] = Arr(await PeersAsync("The mode must be ranged, and no weapon forced",
            f => Is(f, "mode", "Ranged") && Is(f, "forced", null)));
        // The new client game has noted no switch from before it joined, so only those that follow are compared.
        evidence["drawn"] = await RunUntilHeldAsync(Pistol, since: (int)join["after"]![0]!["maps"]![0]!["ticks"]!);
        return evidence;
    }

    private async Task<JsonNode> SettingsAsync()
    {
        var evidence = new JsonObject();
        await LayOutFightAsync(shooting: 10);
        return await WithCleanup(async () =>
        {
            evidence["off"] = await SetCloseCombatSwitchAsync(false);
            await RunForAsync(300, FightSpeed);
            evidence["fought_off"] = Arr(await PeersAsync("The fighter must keep the revolver, as the switch is off",
                f => Holds(f, Revolver) && Has(f, "carried", Knife)));
            await LayOutFightAsync(shooting: 10);
            evidence["on"] = await SetCloseCombatSwitchAsync(true);
            await RunFightUntilHeldAsync(Knife);
            evidence["fought_on"] = Arr(await PeersAsync("The fighter must hold the knife, as the switch is on again",
                f => Holds(f, Knife)));
            evidence["switches"] = await SwitchesAsync();
            return evidence;
        }, () => SetCloseCombatSwitchAsync(true));
    }

    private async Task<JsonNode> CurveAsync()
    {
        // The mod's own curve lets every colonist of skill 7 or more keep the gun, as SS11 checks.
        var click = await DrawnAsync(client, "sidearm curve", "sidearm_curve", new JsonObject { ["skill"] = 10, ["percent"] = 0 });
        if ((string?)click["chosen"] == null)
        {
            throw new CaseFailure("The click on the curve opened no menu", click.DeepClone());
        }

        var settings = await SettingsAgreeAsync("The curve must be 0 at skill 10", s => Curve(s).Contains("10:0"));
        return new JsonObject
        {
            ["click"] = click.DeepClone(),
            ["settings"] = settings,
            ["fight"] = await CloseFightAsync(shooting: 10, dropsGun: true),
        };
    }

    private async Task<JsonNode> PresetAsync()
    {
        var before = await SettingsAgreeAsync("The peers must start with the same settings", _ => true);
        return await WithCleanup(async () =>
        {
            await PickPresetAsync("Brawler mode");
            // Each preset sets the curve back too.
            var picked = await SettingsAgreeAsync("The preset must be Brawler",
                s => Is(s, "ActivePreset", "Brawler") && !Curve(s).Contains("10:0"));
            var join = await WarmJoinAsync();
            var after = await SettingsAgreeAsync("The preset must still be Brawler", s => Is(s, "ActivePreset", "Brawler"));
            return JsonNode.DeepEquals(picked, after)
                ? new JsonObject { ["before"] = before, ["picked"] = picked, ["join"] = join }
                : throw new CaseFailure("The rejoin changed the settings: "
                    + string.Join("; ", Acceptance.Differences(picked, after, "before", "after").Take(10)));
        }, () => PickPresetAsync("Basic"));
    }

    private async Task<JsonNode> SelectionAsync()
    {
        return await WithCleanup(async () =>
        {
            // The mod's own settings limit melee and ranged sidearms separately, and the melee limit is drawn first.
            await PickPresetAsync("Basic");
            await UseSettingsAsync(client, ModId, [(LimitsTab, true), ("button Specific weapons", true)]);
            var before = await SettingsAgreeAsync("The melee limit must be a selection with the knife",
                s => Is(s, "LimitModeSingleMelee", "Selection") && MeleeSelection(s).Contains(KnifeDef));
            var weapons = MeleeSelection(before);
            await ClickInSelectionAsync(KnifeDef);
            var without = await SettingsAgreeAsync("The melee selection must lose the knife, and only it",
                s => MeleeSelection(s).SequenceEqual(weapons.Where(w => w != KnifeDef)));
            await ClickInSelectionAsync(KnifeDef);
            await SettingsAgreeAsync("The melee selection must have the knife again",
                s => MeleeSelection(s).SequenceEqual(weapons));
            return new JsonObject
            {
                ["before"] = before["LimitModeSingleMelee_Selection"]!.DeepClone(),
                ["without"] = without["LimitModeSingleMelee_Selection"]!.DeepClone(),
            };
        }, () => PickPresetAsync("Basic"));
    }

    private Task<JsonObject> ClickInSelectionAsync(string weapon)
    {
        return UseSettingsAsync(client, ModId, [(LimitsTab, true), ($"weapon {weapon}", true)]);
    }

    // The defs of the melee weapons that the limit allows, in order.
    private static string[] MeleeSelection(JsonNode settings)
    {
        return ((string)settings["LimitModeSingleMelee_Selection"]!).Split(',');
    }

    private Task<JsonObject> PickPresetAsync(string preset)
    {
        return UseSettingsAsync(client, ModId, [("button Presets", true), (preset, true)]);
    }

    private async Task<JsonNode> SettingsAgreeAsync(string expected, Func<JsonNode, bool> condition)
    {
        try
        {
            var pair = await WaitPeersAsync(new JsonObject { ["sidearm_settings"] = true }, [],
                r => condition(r["state"]!["sidearm_settings"]!));
            return pair[0]["state"]!["sidearm_settings"]!.DeepClone();
        }
        catch (CaseFailure failure)
        {
            throw new CaseFailure($"{expected}. {failure.Message}", failure.Evidence);
        }
    }

    // Its points, each a skill level and a chance.
    private static string[] Curve(JsonNode settings)
    {
        return ((string)settings["FumbleRecoveryChance"]!).Split(' ');
    }

    private Task<JsonObject> SetCloseCombatSwitchAsync(bool on)
    {
        return UseSettingsAsync(client, ModId, [(TriggersTab, true), (CloseCombatSwitch, on)]);
    }

    private static JsonObject Pawn(string name, int dx = 0, bool enemy = false, bool stunned = false, string? attacks = null,
        int shooting = 10)
    {
        return new JsonObject
        {
            ["name"] = name,
            ["dx"] = dx,
            ["dz"] = 0,
            ["enemy"] = enemy,
            ["stunned"] = stunned,
            ["attacks"] = attacks,
            ["shooting"] = shooting,
            ["melee"] = Math.Min(shooting, 5),
        };
    }

    // Better with a gun than with a knife, so by skill they hold a gun.
    private static JsonObject Gunman(int dx = 0, int shooting = 10)
    {
        return Pawn(Fighter, dx, shooting: shooting);
    }

    // An enemy without a weapon stands next to the drafted gunman and goes for them.
    private async Task LayOutFightAsync(int shooting)
    {
        await LayOutAsync([Gunman(shooting: shooting), Pawn(Attacker, dx: 1, enemy: true, attacks: Fighter)],
            [_revolverInHand, _knifeCarried]);
        await DraftAsync(true);
    }

    private async Task LayOutAsync(JsonObject[] pawns, Weapon[] weapons)
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("sidearm layout", "sidearm_layout", new JsonObject
        {
            ["pawns"] = new JsonArray(pawns),
            ["weapons"] = new JsonArray(weapons.Select(w => (JsonNode)new JsonObject
            {
                ["name"] = w.Name,
                ["def"] = w.Def,
                ["place"] = w.Place,
                ["of"] = Fighter,
                ["dx"] = w.Dx,
                ["dz"] = w.Dz,
                ["unknown"] = w.Unknown,
            }).ToArray()),
        }, ct);
        await BothHaveAsync();
        await PeersAsync("The peers must agree before the client acts", _ => true);
    }

    private Task ClickIconAsync(string icon, bool right = false)
    {
        return ClickAsync(new JsonObject { ["icon"] = icon }, right);
    }

    private Task ClickWeaponAsync(string weapon, bool right = false)
    {
        return ClickAsync(new JsonObject { ["weapon"] = weapon }, right);
    }

    // The gizmo decides by the client's own state, so the next click waits until this one has had its effect there.
    private async Task ClickAsync(JsonObject click, bool right)
    {
        click["pawn"] = Fighter;
        click["button"] = right ? 1 : 0;
        await client.RequestAsync("sidearm click", "sidearm_clicked", click, ct);
        await BothHaveAsync();
    }

    private async Task DraftAsync(bool drafted)
    {
        await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = Fighter, ["drafted"] = drafted }, ct);
        await PeersAsync($"The fighter must be {(drafted ? "drafted" : "undrafted")}", f => IsOn(f, "drafted") == drafted);
    }

    private Task RunForAsync(int ticks, string? speed = null)
    {
        return RunAndStopAsync("ticks", new JsonObject { ["count"] = ticks }, speed, RunSeconds);
    }

    // Until the mod gives the fighter this weapon in a fight, which starts at once.
    private Task RunFightUntilHeldAsync(string weapon)
    {
        return RunAndStopAsync("weapon held", new JsonObject { ["pawn"] = Fighter, ["weapon"] = weapon, ["within"] = 600 },
            FightSpeed, RunSeconds);
    }

    // Colonists choose a weapon when they look for something to do, which the end of a stroll gives them.
    // The speed is for SS14, where the ordinary pause would run at Normal: too slow for so many ticks in the time allowed.
    private async Task<JsonNode> RunUntilHeldAsync(string weapon, int since = 0)
    {
        await RunAndStopAsync("weapon held", new JsonObject { ["pawn"] = Fighter, ["weapon"] = weapon, ["within"] = 5000 },
            "Superfast", RunSeconds);
        var held = await PeersAsync($"The fighter must hold the {weapon}", f => Holds(f, weapon));
        return new JsonObject { ["held"] = Arr(held), ["switches"] = await SwitchesAsync(since) };
    }

    // Waits until both peers report the same of the fighter, and what the case expects of them. "onGround" is a weapon that
    // must lie on the map.
    private async Task<JsonObject[]> PeersAsync(string expected, Func<JsonNode, bool> condition, string? onGround = null)
    {
        try
        {
            return await WaitPeersAsync(new JsonObject { ["sidearms"] = new JsonArray(Fighter) }, [],
                r => condition(FighterOf(r)) && ((onGround == null) || (r["state"]!["sidearms"]!["ground"]![onGround] != null)));
        }
        catch (CaseFailure failure)
        {
            throw new CaseFailure($"{expected}. {failure.Message}", failure.Evidence);
        }
    }

    // The weapon switches each peer noted for the fighter, with their ticks.
    private async Task<JsonNode> SwitchesAsync(int since = 0)
    {
        var pair = await WaitPeersAsync(new JsonObject
        {
            ["sidearm_switches"] = new JsonObject { ["pawn"] = Fighter, ["since"] = since },
        }, [], r => r["state"]!["sidearm_switches"]!.AsArray().Count > 0);
        return pair[0]["state"]!["sidearm_switches"]!.DeepClone();
    }

    private static JsonNode FighterOf(JsonObject report)
    {
        return report["state"]!["sidearms"]!["pawns"]![Fighter]!;
    }

    private static JsonObject WithoutJob(JsonNode fighter)
    {
        var copy = fighter.DeepClone().AsObject();
        copy.Remove("job");
        return copy;
    }

    private static bool Is(JsonNode fighter, string field, string? value)
    {
        return (string?)fighter[field] == value;
    }

    private static bool IsOn(JsonNode fighter, string field)
    {
        return (bool)fighter[field]!;
    }

    private static bool Holds(JsonNode fighter, string? weapon)
    {
        return Is(fighter, "equipped", weapon);
    }

    private static bool Has(JsonNode fighter, string list, string item)
    {
        return fighter[list]!.AsArray().Any(i => (string?)i == item);
    }

    private static bool RemembersOnly(JsonNode fighter, params string[] kinds)
    {
        return fighter["remembered"]!.AsArray().Select(k => (string)k!).Order(StringComparer.Ordinal)
            .SequenceEqual(kinds.Order(StringComparer.Ordinal));
    }
}
