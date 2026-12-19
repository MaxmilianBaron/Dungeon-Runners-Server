using DungeonRunners.Combat;

internal static class MonsterSkillTests
{
    internal static void SpeedModifiers()
    {
        var player = new DungeonRunners.Networking.PlayerState();
        player.InitializeStats("Fighter", 7, "avatar.classes.FighterMale");
        int before = player.CacheAvatarMovementSpeedPerFrame(false, out _, out _);
        if (before <= 0 || !player.ApplyAuthoredAttributeModifier("Awe",
            new Dictionary<string, int> { ["IMMOBILE"] = 1, ["MIN_SPEED_MOD"] = 300 }, 2, true))
            throw new InvalidOperationException("Failed to start immobilization");
        player.AdvanceModifiersChild();
        if (player.CacheAvatarMovementSpeedPerFrame(false, out _, out int speed) != 0 || speed != 0)
            throw new InvalidOperationException("A speed floor must not override immobilization");
        player.AdvanceModifiersChild();
        if (player.CacheAvatarMovementSpeedPerFrame(false, out _, out _) != before)
            throw new InvalidOperationException("Speed did not recover after immobilization");
        var monster = new Monster { SpeedMod = 100, MoveSpeedF32 = 50 << 8,
            AttributeModifiers = [new MonsterAttributeModifier { Attributes = new()
            {
                ["MINSPEEDMOD"] = 300, ["SPEEDMOD"] = -20
            } }] };
        if (new CombatRuntime().GetMonsterMovementSpeedFixed(monster) != 150 << 8)
            throw new InvalidOperationException("Shadow Hound charge speed floor lost");
    }

    internal static void Selection()
    {
        var skill = new MonsterActiveSkillRuntime
        {
            ManaCostWire = 32, DelayBeforeUseTicks = 1, SpellUse = "combat", SelfHealthPctF32 = 128
        };
        if (skill.AdvanceSelection(true, 32, 128) || skill.AdvanceSelection(false, 31, 128)
            || skill.DelayBeforeUseTicks != 1)
            throw new InvalidOperationException("Ineligible scans must preserve the delay");
        if (skill.AdvanceSelection(false, 32, 129) || skill.DelayBeforeUseTicks != 0
            || skill.AdvanceSelection(false, 32, 129) || !skill.AdvanceSelection(false, 32, 128))
            throw new InvalidOperationException("Delay precedes the inclusive health threshold");
        skill.SpellUse = "PEACE";
        if (skill.AdvanceSelection(false, 32, 128) || !skill.AdvanceSelection(true, 32, 128))
            throw new InvalidOperationException("Idle skill not reclassified");
        if (MonsterSkillRules.HealthRatio(1, 2) != 128 || MonsterSkillRules.HealthRatio(0, 0) != int.MaxValue
            || !MonsterSkillRules.PassesHealthLimit(uint.MaxValue, uint.MaxValue, true, 256))
            throw new InvalidOperationException("Invalid fixed-point health threshold");
    }

    internal static void ResourceChecks()
    {
        var monster = new Monster { CurrentManaWire = 32 };
        var skill = new MonsterActiveSkillRuntime
        {
            ManaCostWire = 32, CooldownRemainingTicks = 3, InitUseResetsCooldown = true
        };
        if (skill.CanPayCost(monster, false) || !skill.CanPayCost(monster, true))
            throw new InvalidOperationException("Only a cast that started its cooldown can continue");
        monster.SilenceAttributeValue = 1;
        if (skill.CanPayCost(monster, true) || monster.CurrentManaWire != 32 || skill.CooldownRemainingTicks != 3)
            throw new InvalidOperationException("Validation must respect silence without spending resources");
    }

    internal static void Targets()
    {
        var skill = new MonsterActiveSkillRuntime();
        foreach (var (value, target) in new[]
        {
            ("0", MonsterSkillTarget.Self), ("friend", MonsterSkillTarget.Friend),
            ("ENEMY", MonsterSkillTarget.Enemy), ("FRIEND_CORPSE", MonsterSkillTarget.FriendCorpse),
            ("6", MonsterSkillTarget.FriendCorpse), ("invalid", MonsterSkillTarget.Unknown)
        })
        {
            skill.TargetType = value;
            if (skill.Target != target || skill.TargetType != value)
                throw new InvalidOperationException($"Target mismatch for {value}");
        }
        var runtime = new CombatRuntime();
        var monster = new Monster();
        monster.SelectSkill(skill);
        if (runtime.TryPrepareSelectedSkill(monster, out var reason) || reason != "unknown-target")
            throw new InvalidOperationException("Unknown target must not prepare an effect");
    }
}
