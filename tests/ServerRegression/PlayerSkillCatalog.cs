using System.IO.Compression;
using DungeonRunners.Combat;
using DungeonRunners.Data;
using DungeonRunners.Runtime;
using DungeonRunners.Gameplay;

internal static class PlayerSkillCatalog
{
    private static void VerifyEquipmentPrice()
    {
        var shield = new MerchantItemRuntimeData
        {
            gcType = "items.pal.MageShieldPAL.Normal002",
            level = 5,
            rarity = ItemRarity.Normal,
            goldValue = 2.5f,
            hasGeneratedItemState = true,
            itemModifiers = ["items.modpal.LevelPrefixModPAL.XXLight01.Mod1",
                "items.modpal.MageModPal.Binder.Mod1", "items.modpal.MageModPal.Superior.Mod2"]
        };
        uint actual = shield.EquipmentBuyPrice(5, "member_");
        if (actual != 70)
            throw new InvalidOperationException($"Generated shield price {actual}, expected 70");
        var inventory = shield.CreateInventoryItem(shield.gcType, "Armor");
        inventory.GeneratedItemModifiers.Clear();
        if (shield.itemModifiers.Count != 3)
            throw new InvalidOperationException("Purchase mutated stock modifiers");
    }

    // Run independently with --catalog <server directory> after extracting Database/data.zip.
    internal static void Verify(string root)
    {
        // Resolving item modifiers may rebuild the cache. Never attach the running world's databases.
        string source = Path.Combine(Path.GetFullPath(root), "Database");
        var fixture = Directory.CreateTempSubdirectory("dr-catalog-");
        try
        {
            string database = fixture.CreateSubdirectory("Database").FullName;
            File.Copy(Path.Combine(source, "authored.db"), Path.Combine(database, "authored.db"));
            string archive = Path.Combine(source, "data.zip");
            string cache = Path.Combine(database, "cache.db");
            if (File.Exists(archive))
            {
                using var package = ZipFile.OpenRead(archive);
                var entry = package.GetEntry("cache.db") ?? throw new InvalidDataException("Missing cache.db");
                entry.ExtractToFile(cache);
            }
            else
                File.Copy(Path.Combine(source, "cache.db"), cache);

            EngineRuntime.DataPath = fixture.FullName;
            VerifyCatalog();
        }
        finally
        {
            // The SQLite provider can retain native file handles until finalization on Windows.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            fixture.Delete(recursive: true);
        }
    }

    private static void VerifyCatalog()
    {
        GCDatabase.Instance.Load();
        AuthoredGameplayCatalog.LoadAll();
        SpellDatabase.Initialize();
        ItemStatDatabase.Instance.Load();
        VerifyEquipmentPrice();

        if (!DungeonRunners.Gameplay.WorldEntitySpawner.TracksActivatingPlayers("world.dungeon00.data.Entity_HermitLockbox")
            || DungeonRunners.Gameplay.WorldEntitySpawner.TracksActivatingPlayers("terrain.misc.interactives.chest"))
            throw new InvalidOperationException("Chest activation layout differs from the authored description");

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

        var blast = SpellDatabase.GetSpell("skills.generic.PoisonBlastRadius");
        var snap = blast.OrderedEffects.FindIndex(e => e.Family == "SpellSnapToGroundEffect" && e.ChanceF32 >= 25600);
        if (snap < 0 || snap >= blast.OrderedEffects.FindIndex(e => e.Family == "SpellAOEEffect"))
            throw new InvalidOperationException("Gaseous Blast must snap to ground before selecting enemies");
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
