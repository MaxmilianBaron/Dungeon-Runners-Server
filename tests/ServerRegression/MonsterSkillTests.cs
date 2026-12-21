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

    internal static void TargetRange()
    {
        var range = new MonsterSkillRange(5 << 8, 3 << 8);
        if (!range.Contains(-768, 0, 1024, out long distance) || distance != 25 << 8
            || range.Contains(767, 0, 1024, out _) || range.Contains(768, 0, 1025, out _)
            || !new MonsterSkillRange(0, -1).Contains(15, 15, 15, out _))
            throw new InvalidOperationException("Skill range lost inclusive bounds or per-axis truncation");
    }

    internal static void TargetMovementSnapshot()
    {
        var runtime = new CombatRuntime();
        var state = new DungeonRunners.Networking.PlayerState();
        var player = runtime.RegisterPlayer(17, "demo", state, -47532, -54452, 2561, "room");
        runtime.UpdatePlayerOwnerAckFollowClientStateFixed(17, -47532, -54452, 2561, false, UnitMover.StoppedMode);
        runtime.UpdatePlayerUnitFollowClientStateFixed(17, -47000, -54000, 2560, true);
        runtime.CaptureMonsterFollowTargetStateForEntity(17, true, UnitMover.FollowClientMode);
        if (player.MonsterActionTargetMoverMode != UnitMover.FollowClientMode || player.MonsterActionTargetPosFixedX != -47000)
            throw new InvalidOperationException("Moving target lost its follow position");
        runtime.CaptureMonsterFollowTargetStateForEntity(17, false, UnitMover.FollowClientMode);
        if (player.MonsterActionTargetMoverMode != UnitMover.StoppedMode || player.MonsterActionTargetPosFixedX != -47532)
            throw new InvalidOperationException("A stationary target inherited a queued movement");
        runtime.CaptureMonsterFollowTargetStateForEntity(17, false, UnitMover.StoppedMode, UnitMover.FollowClientMode);
        if (player.MonsterActionTargetMoverMode != UnitMover.FollowClientMode)
            throw new InvalidOperationException("Observer stop overrode an active owner movement");
    }

    internal static void TargetPriority()
    {
        int[] scores = [int.MinValue, -1, 0, 1, int.MaxValue];
        uint[] ids = [1, 2, uint.MaxValue];
        foreach (int score in scores)
        foreach (int best in scores)
        foreach (uint id in ids)
        foreach (uint current in ids)
        {
            int order = best.CompareTo(score);
            if (order == 0) order = id.CompareTo(current);
            if (CombatRuntime.HasHigherTargetPriority(score, id, best, current) != (order < 0))
                throw new InvalidOperationException("Target selection disagrees with aggro ordering");
        }
    }

    internal static void Selection()
    {
        ModifierSchedule schedule = default;
        schedule.Add(9, ModifierKind.PlayerDamage, "m9");
        if (schedule.Count != 1 || schedule[0] != (9L, ModifierKind.PlayerDamage, "m9"))
            throw new InvalidOperationException("Single effect was lost");
        schedule.Add(3, ModifierKind.Aura, "m3");
        schedule.Add(7, ModifierKind.Monster, "m7");
        schedule.Add(12, ModifierKind.Aura, "m12");
        if (schedule.Count != 4 || schedule[0] != (3L, ModifierKind.Aura, "m3")
            || schedule[1] != (7L, ModifierKind.Monster, "m7") || schedule[2] != (9L, ModifierKind.PlayerDamage, "m9")
            || schedule[3] != (12L, ModifierKind.Aura, "m12"))
            throw new InvalidOperationException("Mixed effects lost application order");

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
