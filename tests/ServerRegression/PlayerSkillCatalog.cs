using DungeonRunners.Combat;
using DungeonRunners.Data;
using DungeonRunners.Runtime;

internal static class PlayerSkillCatalog
{
    // Run independently with --catalog <server directory> after extracting Database/data.zip.
    internal static void Verify(string root)
    {
        EngineRuntime.DataPath = Path.GetFullPath(root);
        if (!File.Exists(Path.Combine(EngineRuntime.DataPath, "Database", "authored.db")))
            throw new FileNotFoundException("Missing authored skill database");
        GCDatabase.Instance.Load();
        AuthoredGameplayCatalog.LoadAll();
        SpellDatabase.Initialize();

        const string catalog = """
            1HMeleeSpeedBuff 2HMeleeSpeedBuff AggroIncreaseModBuff Blight BlockKnockdownProcPassive
            Butcher Charge Cleave CleaveUpgradeProcPassive DivineDamageBuff DivineIntervention
            DivineMeleeAttack DivineRay DivineResistBuff DivineResistPassive FearMeleeAttack
            FearResistModPassive FearShot FighterClassPassive FireBolt FireCone FireCurseShot
            FireDamageBuff FireMeleeSummon FireResistBuff FireResistPassive FireRing FireShot
            FireTrail HealSelf IceBolt IceDamageBuff IceMultiBolt IceResistBuff IceResistPassive
            IceShot IceTargetedBurst IceTargetedBurstUpgradeProcPassive
            InfectiousPoisonUpgradeProcPassive MageClassPassive MagicDamageModPassive ManaSelf
            ManaShield MeleeAttackRatingModPassive MeleeAttackSpeedModPassive
            MeleeDamageReflectionBuff MinMoveSpeedBuff NoxiousShot PenetrateKnockdownShot
            PoisonBlastRadius PoisonDamageBuff PoisonResistBuff PoisonResistPassive PoisonShot
            PoisonTrail RangeAttackSpeedModPassive RangedSpeedBuff RangerClassPassive ShadowBolt
            ShadowDamageBuff ShadowLightning ShadowLightningKnockdown
            ShadowLightningUpgradeProcPassive ShadowRage ShadowResistBuff ShadowResistPassive
            ShadowTendrils SlowDebuff Sprint Stomp StrengthBuff StunResistBuff Teleport
            """;
        var names = catalog.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 73)
            throw new InvalidOperationException("Incomplete player catalog");
        int passives = 0;
        var errors = new List<string>();
        foreach (var name in names)
        {
            string path = "skills.generic." + name;
            var spell = SpellDatabase.GetSpell(path);
            if (spell == null)
            {
                errors.Add(path + " missing");
                continue;
            }
            if (spell.SkillCategory == SkillCategory.Passive)
            {
                passives++;
                if (!PassiveAttributeModifiers.TryValidateRuntime(path, out var failure))
                    errors.Add(path + " " + failure);
                continue;
            }
            if (!SpellDatabase.TryValidatePlayerResourceCommitRuntime(spell, out var reason) ||
                !(spell.TargetType switch
                {
                    "SELF" => SpellDatabase.TryValidatePlayerSelfRuntime(spell, out reason),
                    "ENEMY" => SpellDatabase.TryValidatePlayerPveTargetRuntime(spell, out reason),
                    "POSITION" => SpellDatabase.TryValidatePlayerUsePositionRuntime(spell, out reason),
                    _ => false
                }))
                errors.Add(path + " " + (reason ?? "unexpected target"));
        }
        if (passives != 18 || errors.Count != 0)
            throw new InvalidOperationException($"Passives {passives}, failures {string.Join(", ", errors)}");

        var shield = SpellDatabase.GetSpell("skills.generic.ManaShield");
        var modifier = shield.ModifierEffects.Single(m => m.ModifierFamily == "ManaShieldModifier");
        var factors = PlayerEffectValues.Attributes(modifier, 1, shield.ResolvePowerLevelF32(1));
        if (factors["SHIELD_ABSORBED"] <= 0 || factors["SHIELD_MANA_COST"] != 150)
            throw new InvalidOperationException("Shield resource conversion");
        var ice = SpellDatabase.GetSpell("skills.generic.IceShot").PlayerEffects;
        if (ice?.Secondary?.HasAoEEffect != true || ice.Auxiliary?.HasDirectDamageEffect != true ||
            ice.Secondary.DamageModF32 == ice.Auxiliary.DamageModF32)
            throw new InvalidOperationException("Ice Shot lost its distinct direct and area effects");
        var totals = PassiveAttributeModifiers.Resolve(new[]
        {
            ("skills.generic.CleaveUpgradeProcPassive", 1),
            ("skills.generic.BlockKnockdownProcPassive", 1),
            ("skills.generic.FearResistModPassive", 1)
        });
        if (totals.Triggers.Count != 2 || totals.GetInteger("FEAR_RESIST") == 0)
            throw new InvalidOperationException("Passive attribute and event registration");
        Console.WriteLine($"PASS PlayerSkillCatalog ({names.Length - passives} active, {passives} passive)");
    }
}
