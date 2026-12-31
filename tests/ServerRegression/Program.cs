using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using DungeonRunners.Combat;
using DungeonRunners.Combat.Behavior;
using DungeonRunners.Core;
using DungeonRunners.Gameplay;
using DungeonRunners.Networking;
using DungeonRunners.Networking.EntitySynchInfo;
using DungeonRunners.Runtime;

if (bool.TryParse(Environment.GetEnvironmentVariable("DR_EXPECT_NATIVE"), out bool expectedNative)
    && File.Exists(Path.Combine(AppContext.BaseDirectory, "dr_terrain.dll")) != expectedNative)
    throw new InvalidOperationException("Unexpected navigation backend in regression output");

if (args is ["--monster-catalog" or "--encounter-coverage", var dataRoot])
{
    CatalogFixture.Run(dataRoot, () =>
    {
        if (args[0] == "--encounter-coverage")
        {
            MonsterCatalog.WriteReflectionSamples(Console.Out);
            MonsterCatalog.WriteSpawnSamples(Console.Out);
            MonsterCatalog.WriteBurstSample(Console.Out);
            MonsterCatalog.WriteChainTargets(Console.Out);
            MonsterCatalog.WriteWanderSamples(Console.Out);
        }
        MonsterCatalog.Write(Console.Out);
    });
    return;
}

if (args is ["--catalog", var serverRoot])
{
    CatalogFixture.Run(serverRoot, () =>
    {
        DungeonScalingTests.Run();
        NavigationTests.CachedMaps(false);
        NavigationTests.AlgernonCornerStart();
        CombatTerrainTests.RunCatalog();
        EquipmentDefenseRating();
        Console.WriteLine("PASS EquipmentDefenseRating");
        FireBoltOverlappingTargets();
        Console.WriteLine("PASS FireBoltOverlappingTargets");
        ZoneEntityIdTests.SharedNpcLifetime();
        Console.WriteLine("PASS SharedNpcLifetime");
        GeneratedChestTests.OpenAdjacentChests();
        Console.WriteLine("PASS OpenAdjacentChests");
        FacingAfterChestDespawn();
        Console.WriteLine("PASS FacingAfterChestDespawn");
        PlayerSkillCatalog.Verify();
    }, verifySharedCatalog: true);
    return;
}

if (args is ["--audit-worlds", var auditRoot])
{
    CatalogFixture.Run(auditRoot, WorldMapAudit.Run);
    return;
}

if (args is ["--benchmark-dungeons", var benchmarkRoot])
{
    CatalogFixture.Run(benchmarkRoot, DungeonBenchmark.Run);
    return;
}

CombatBoundaryTests.Run();

static void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}

static void IncomingDamageStages()
{
    int rating = CombatRuntime.ResistanceRating(10 * 256, 14);
    Check(rating == 17 && CombatRuntime.ResistanceRating(-10 * 256, 14) == -18
        && CombatRuntime.ResistanceRating(40 * 256, 14) == 72
        && CombatRuntime.ResistanceRating(60 * 256, 14) == 108,
        "Level-scaled resistance lost fixed-point rounding");
    int chance = CombatRuntime.ResolveResistanceChanceWire(rating * 256, 256, 14, 14, true, false);
    Check(chance == 1725 && DamageQueryResult.ResolveResistanceRoll(chance, (int)(0x8FA2555F % 25600))
        == DamageResistResult.Resisted, "Fire Mutant Hulk must resist before Stomp rolls damage");
    var elemental = DamageQueryResult.ApplyModifiers(263, 3, 73, 52);
    Check(elemental.AdjustedDamageWire == 99 && elemental.ResultName == "NONE",
        "Each fixed8 modifier must truncate before the next stage");
    elemental.ApplyResistance(DamageResistResult.Vulnerable, -20, 19);
    Check(elemental.AdjustedDamageWire == 198 && elemental.ResistRaw == 19,
        "Vulnerability did not double the adjusted damage");
    var physical = DamageQueryResult.ApplyModifiers(263, 0, 73, 0);
    Check(physical.AdjustedDamageWire == 191, "An elemental modifier affected physical damage");
    var absorbed = DamageQueryResult.ApplyModifiers(263, 3, 73, 0);
    Check(absorbed.AdjustedDamageWire == 0 && absorbed.Outcome == DamageResistResult.TypeAbsorb,
        "Elemental absorption did not cancel the hit");
    Check(DamageQueryResult.ResolveResistanceRoll(-20, 20) == DamageResistResult.None
        && DamageQueryResult.ResolveResistanceRoll(20, 19) == DamageResistResult.Resisted,
        "The resistance boundary changed");
}

static void HealthWireBoundaries()
{
    Check(HealthWire.AfterDamage(58624, 34788) == 23836, "Fixed8 partial hit");
    Check(HealthWire.AfterDamage(23836, 23836) == 0, "Exact lethal hit");
    Check(HealthWire.AfterDamage(23836, uint.MaxValue) == 0, "Overkill wrapped HP");
    foreach (uint amount in new uint[] { 0, 1, 255, 256, 257, int.MaxValue, 0x80000000u, uint.MaxValue })
        Check(HealthWire.DamagePoints(amount) == (int)((amount + 255UL) / 256), $"Damage rounding failed at {amount}");
    Check(HealthWire.Lost(350097, 352256) == 0, "Healing became damage");
    Check(HealthWire.Lost(352256, 350097) == 2159, "Fractional HP lost");
    Check(HealthWire.AfterHealing(350097, uint.MaxValue, 352256) == 352256, "Heal overflow");
}

static void MonsterHealthPacketSnapshot()
{
    var monster = new Monster { EntityId = 0xB120, MaxHPWire = 2_560, CurrentHPWire = 768, LastOutboundHPWire = 2_560 };
    var cutoff = new CombatRuntime.EntitySynchInfoVisibilityCutoff { HasEntityCutoff = true, LastEntityTick = 29 };
    try
    {
        var hit = new DirectWeaponHit(30, 1_280, 768, monster.HealthRevision);
        var before = MonsterHealthSnapshot.Capture(monster, 30, cutoff, hit);
        Check(before.PacketHPWire == 1_280 && before.CurrentHPWire == 768 && monster.LastOutboundHPWire == 2_560,
            "Preparing a pre-hit snapshot changed the last recorded packet HP");
        EntitySynchInfoAuthority.Instance.RecordMonsterOutboundHP(monster, before.PacketHPWire, "combat");
        Check(monster.LastOutboundHPWire == 1_280 && monster.CurrentHPWire == 768,
            "Recording packet HP changed authoritative combat HP");

        cutoff.LastEntityTick = 30;
        var after = MonsterHealthSnapshot.Capture(monster, 31, cutoff, hit);
        Check(after.PacketHPWire == 768, "The old HP survived after the hit became visible");
        monster.CurrentHPWire = 0;
        Check(MonsterHealthSnapshot.Capture(monster, 31).PacketHPWire == 0, "A lethal hit lost the zero HP snapshot");
    }
    finally
    {
        EntitySynchInfoAuthority.Instance.UnregisterMonster(monster.EntityId);
    }
}

static void SelfCastAdmission()
{
    Check(!GameServer.SupportsSelfCast(null, out var missing) && missing == "skill-unresolved", "Unresolved self cast accepted");
    var other = new SpellData { TargetType = "ENEMY" };
    Check(!GameServer.SupportsSelfCast(other, out _), "Targeted skill accepted as self cast");
    var incomplete = new SpellData { TargetType = "SELF" };
    Check(!GameServer.SupportsSelfCast(incomplete, out var reason) && reason == "ordered-effect-graph-missing",
        "Missing effect graph accepted");
}

static void EntityAdmissionAndDeferredRemoval()
{
    var runtime = new CombatRuntime();
    uint firstTick = runtime.CombatTick + 10;
    runtime.SetNextClientEntityUpdateTick(firstTick);

    runtime.RegisterItemObjectEntity(30, "forest");
    runtime.RegisterItemObjectEntity(20, "forest");
    Check(runtime.GetEntityUpdateOrderSnapshot(firstTick - 1).Count == 0,
        "Items updated before admission");
    Check(runtime.GetEntityUpdateOrderSnapshot(firstTick).SequenceEqual(new uint[] { 30, 20 }),
        "Items updated in ID order instead of registration order");

    uint removalTick = firstTick + 3;
    runtime.SetNextClientEntityUpdateTick(removalTick);
    runtime.ScheduleItemObjectEntityRemoval(30);
    runtime.SetNextClientEntityUpdateTick(removalTick + 1);
    runtime.ScheduleItemObjectEntityRemoval(30);
    runtime.CommitEntityWriterRemovals(removalTick - 1);
    Check(runtime.IsItemObjectEntity(30)
        && runtime.GetEntityUpdateOrderSnapshot(removalTick - 1).SequenceEqual(new uint[] { 30, 20 }),
        "An item stopped updating before its scheduled removal");
    Check(runtime.GetEntityUpdateOrderSnapshot(removalTick).SequenceEqual(new uint[] { 20 })
        && runtime.IsItemObjectEntity(30),
        "The item still updated at removal, or its ID was retired before the writer committed");

    runtime.CommitEntityWriterRemovals(removalTick);
    Check(!runtime.IsItemObjectEntity(30)
        && runtime.GetEntityOrderSnapshot().SequenceEqual(new uint[] { 20 }),
        "Writer commit left a retired item registered");

    runtime.RegisterItemObjectEntity(30, "forest");
    Check(runtime.GetEntityUpdateOrderSnapshot(removalTick + 1).SequenceEqual(new uint[] { 20, 30 }),
        "An ID reused after writer commit kept its old tick bounds or order");
}

static void SkillBindings()
{
    var slots = new SkillSlotMap("Mage", [
        new() { skill = "skills.generic.Teleport", slot = 100 },
        new() { skill = "skills.generic.FireBolt", slot = 102 },
        new() { skill = "skills.generic.ShadowResistPassive", slot = 200 }
    ]);
    Check(slots.Assign("skills.generic.ShadowLightning") == 201, "Default overwrote a saved skill");
    Check(slots.Assign("skills.generic.teleport") == 100, "Hotbar changed during zone transition");
    Check(slots.Assign("skills.generic.FireBolt") == 102, "Moved starter reverted to default");
    Check(slots.Assign("skills.generic.IceBolt") == 202, "Unbound skills share a slot");
    Check(new SkillSlotMap("Ranger", null).Assign("skills.generic.PoisonShot") == 105, "Ranger default");
    Check(new SkillSlotMap("Fighter", []).Assign("skills.generic.Stomp") == 100, "Fighter default");
}

static void MonsterCooldown()
{
    var skill = new MonsterActiveSkillRuntime { CooldownTicks = 300 };
    skill.AdvanceCooldown(1087);
    skill.StartCooldown();
    Check(skill.AdvanceCooldown(1088) && skill.CooldownRemainingTicks == 299, "Lost cast frame");
    Check(!skill.AdvanceCooldown(1088) && skill.CooldownRemainingTicks == 299, "Duplicate child update");
    for (uint tick = 1089; tick < 1388; tick++) skill.AdvanceCooldown(tick);
    Check(skill.CooldownRemainingTicks == 0, "Rend missed its next skill selection");
    skill.AdvanceCooldown(1388);
    skill.StartCooldown();
    Check(!skill.AdvanceCooldown(1388) && skill.CooldownRemainingTicks == 300, "Cast after child updated twice");

    // Rend starts at 3663 and is interrupted at 3690. The next scan is at 3972.
    var runtime = new CombatRuntime();
    var warg = new Monster { SelectedActiveSkill = skill, ActiveSkillBusyTicksRemaining = 3,
        ActiveSkillEffectPending = true, ActiveSkillUseCommittedThisAttack = true };
    for (uint tick = 3663; tick < 3690; ++tick) skill.AdvanceCooldown(tick);
    StopMonsterUse(runtime, warg);
    for (uint tick = 3690; tick < 3972; ++tick) skill.AdvanceCooldown(tick);
    Check(skill.CooldownRemainingTicks == 18 && warg.ActiveSkillBusyTicksRemaining == 0,
        "Interrupted Rend became selectable before its new cooldown ended");
    warg.SelectedActiveSkill = skill;
    StopMonsterUse(runtime, warg);
    Check(skill.CooldownRemainingTicks == 18, "Stopping an inactive skill restarted cooldown");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ClearMonsterUseTargetAction")]
static extern void StopMonsterUse(CombatRuntime runtime, Monster monster);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_activeMonsters")]
static extern ref Dictionary<uint, Monster> Monsters(CombatRuntime runtime);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "IsMonsterBehaviorAssistSourceValid")]
static extern bool HasAssistSource(CombatRuntime runtime, Monster listener, uint sourceId);

static void ShoutBeforeDeath()
{
    var runtime = new CombatRuntime();
    var listener = new Monster { EntityId = 32928, InstanceKey = "forest", BehaviorAssistSourceEntityId = 32940 };
    var caller = new Monster
    {
        EntityId = 32940, InstanceKey = "forest",
        Behavior = new DungeonRunners.Combat.Behavior.MonsterBehavior2()
    };
    Monsters(runtime)[caller.EntityId] = caller;
    Check(HasAssistSource(runtime, listener, caller.EntityId), "Living caller was not visible");
    // The listener updates after the player kills the caller, one tick after the alert.
    caller.IsAlive = false;
    caller.DeathLifecycleActive = true;
    caller.StockUnitState = 8;
    Check(HasAssistSource(runtime, listener, caller.EntityId), "A lethal hit discarded an already delivered alert");
    Check(!runtime.CanReceiveMonsterShout(caller, 8130), "A dead caller could take a new alert");
    listener.BehaviorAssistSourceEntityId = 0;
    Check(!HasAssistSource(runtime, listener, caller.EntityId), "New alert came from a dead caller");
    listener.BehaviorAssistSourceEntityId = caller.EntityId;
    caller.InstanceKey = "other";
    Check(!HasAssistSource(runtime, listener, caller.EntityId), "Alert crossed a room boundary");
    caller.InstanceKey = "forest";
    caller.DeathRemoveSent = true;
    Check(!HasAssistSource(runtime, listener, caller.EntityId), "Removed caller still visible");
    Monsters(runtime).Remove(caller.EntityId);
    Check(!HasAssistSource(runtime, listener, caller.EntityId), "Unregistered caller still visible");
}

static void MonsterShoutAdmission()
{
    var runtime = new CombatRuntime();
    var listener = new Monster { EntityId = 2, EntityUpdateAdmissionTick = 104 };
    Check(!runtime.CanReceiveMonsterShout(listener, 101), "Alert crossed the spawn boundary");
    Check(!runtime.CanReceiveMonsterShout(listener, 103), "Alert before the first entity update");
    Check(runtime.CanReceiveMonsterShout(listener, 104), "First visible tick missed the alert");
    listener.TargetId = 3;
    Check(!runtime.CanReceiveMonsterShout(listener, 105), "Alert replaced a selected target");
    listener.TargetId = 0;
    listener.IsAlive = false;
    Check(!runtime.CanReceiveMonsterShout(listener, 106), "Dead unit received an alert");
}

static void AttackPositionReached()
{
    var runtime = new CombatRuntime();
    runtime.RegisterPlayer(1, "demo", null, 0, 0, 0, "test");
    var monster = new Monster
    {
        EntityId = 2,
        TargetId = 1,
        RetiredWanderMoverActive = true,
        RetiredWanderTargetFixedX = 20 << 8,
        UnitMoverMovingThisFrame = true
    };
    runtime.OnAttackPositionReached(monster);
    Check(!monster.RetiredWanderMoverActive && !monster.UnitMoverMovingThisFrame,
        "An in-range monster continued towards its old wander destination");
    Check(monster.LocalAttackActionUsePending && monster.LocalAttackActionUseTargetId == 1
        && monster.LocalAttackActionUseTick == runtime.CombatTick + 1, "Lost next attack on arrival");

    monster.UnitMoverPathOwner = 1;
    monster.UnitMoverPathFixed.Add((20 << 8, 0));
    monster.LocalAttackActionUseSuppressPacket = true;
    monster.LocalAttackActionUseTick = 42;
    runtime.OnAttackPositionReached(monster);
    Check(monster.UnitMoverPathOwner == 0 && monster.UnitMoverPathFixed.Count == 0,
        "Queued movement survived attack positioning");
    Check(monster.LocalAttackActionUseSuppressPacket && monster.LocalAttackActionUseTick == 42,
        "Replaced a pending attack while stopping movement");
}

static void InteractiveActivation()
{
    byte[] plain = [0x03, 0xC7, 0x03, 0x0A, 0xA9, 0x03, 0, 0, 0x02, 0, 0x3C, 0, 0];
    byte[] tracked = [..plain[..8], 0x78, 0x56, 0x34, 0x12, ..plain[8..]];
    Check(GameServer.BuildInteractiveActivation(967, 937, null, 60 << 8).SequenceEqual(plain),
        "Unexpected character field on an untracked chest");
    Check(GameServer.BuildInteractiveActivation(967, 937, 0x12345678, 60 << 8).SequenceEqual(tracked),
        "Activation displaced the entity HP payload");
}

static void IdleAction()
{
    Check(!CombatRuntime.ShouldRegisterWander("GUARD", 0), "Boss guards have no roaming radius");
    Check(!CombatRuntime.ShouldRegisterWander("GUARD", 150 << 8), "Guards must hold their post");
    Check(!CombatRuntime.ShouldRegisterWander("NOTHING", 150 << 8), "Idle unit started wandering");
    Check(!CombatRuntime.ShouldRegisterWander("FOLLOW", 150 << 8), "Follower started wandering");
    Check(!CombatRuntime.ShouldRegisterWander("WANDER", 1), "Sub-unit radius would serialize as zero");
    Check(CombatRuntime.ShouldRegisterWander("WANDER", 150 << 8), "Wandering creature became stationary");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StopPlayerUsePositionAction")]
static extern void EndPositionCast(GameServer server, RRConnection conn, uint tick, bool cancel, string source, bool peer);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvancePlayerKnockback")]
static extern bool AdvancePush(GameServer server, RRConnection conn);

static void PlayerFear()
{
    var gate = new KnockbackMotion();
    var fear = new PlayerFearMotion();
    var room = new CombatRuntime().GetRoomRuntime("banshee");
    room.Initialize(123);
    var rng = room.RoomRng;
    int heading = 0;
    bool Start(int resist) => fear.Start(ref gate, rng, 12, "banshee", resist, 150, true, true, ref heading);
    int baseline = rng.CallsSinceReseed;
    Check(!Start(101) && !gate.BlocksActions && rng.CallsSinceReseed == baseline + 1, "Resisted fear moved player");
    Check(Start(0) && heading == (180 << 8) && fear.BraveryTicks == 630, "Fear duration or direction incorrect");
    Check(!gate.TryStartStun() && !Start(0) && rng.CallsSinceReseed == baseline + 2, "Overlapping interrupt");
    for (int i = 1; i < 105; i++)
    {
        Check(!gate.AdvanceRecovery(), "Early fear release");
        fear.Step(0, 0, 100, 30 << 8, ref heading, out int x, out int y);
        if (i == 15) Check(rng.CallsSinceReseed == baseline + 3 && (x != 0 || y != 0), "Missing flee movement");
        fear.Blocked = i == 15;
        if (i == 16) Check(rng.CallsSinceReseed == baseline + 4, "Missing corner turn");
    }
    Check(gate.AdvanceRecovery() && !gate.BlocksActions, "Fear did not expire");
    fear.End();
    Check(!Start(0) && !fear.Active, "Bravery did not prevent a second fear");
}

static void DepartedSearchTarget()
{
    var context = DispatchProxy.Create<IMonsterBehaviorContext, LostSearchContext>();
    var probe = (LostSearchContext)(object)context;
    var behavior = new MonsterBehavior2();
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.SearchForAttack),
        "Could not start search before departure");
    probe.Target = 0;
    behavior.UpdateActions(context);
    Check(!behavior.HasCurrentAction && probe.Stopped && probe.Draws == 0,
        "An abandoned search advanced the room RNG after re-entry");
}

static void ChargeBeforeFireBolt()
{
    var server = new GameServer();
    var player = new RRConnection(4, null, null)
    {
        LoginName = "demo", IsSpawned = true, IsConnected = true, RuntimeInstanceKey = "mine",
        Avatar = new DungeonRunners.Data.GCObject { Id = 2126 }, UnitBehaviorId = 2155,
        UsePositionActionMirrored = true, UsePositionActionComponentId = 2155,
        UsePositionActionSessionId = 1, UsePositionSpellSequence = 17
    };
    var pending = (System.Collections.Concurrent.ConcurrentQueue<GameServer.PendingSpell>)typeof(GameServer)
        .GetField("_pendingSpells", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
    pending.Enqueue(new() { Conn = player, Sequence = 16, FireTick = 4780, ProjectileSubEntityRegistered = true });
    pending.Enqueue(new() { Conn = player, Sequence = 17, FireTick = 4793 });
    pending.Enqueue(new() { Conn = player, Sequence = 18, FireTick = 4805 });
    player.Knockback.Schedule(355, 90);
    KnockbackInterrupt(server, player, 4790);
    Check(!player.UsePositionActionMirrored && pending.Select(s => s.Sequence).SequenceEqual(new long[] { 16, 18 }),
        "Charge failed to cancel only the unreleased position spell");
}

static void KnockbackOnCastEntry()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", UnitBehaviorId = 0x38f, IsSpawned = true, IsConnected = true,
        MovementGeneration = 61, OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode,
        UnitFollowClientClientControlEnabled = true, UsePositionActionMirrored = true,
        UsePositionSpellSequence = 1, UsePositionActionApplyTick = 0,
        Avatar = new DungeonRunners.Data.GCObject { Id = 997 }
    };
    conn.Knockback.Schedule(24, 90);
    server.EnterPlayerKnockback(conn, 58022, 75011, 2559);
    Check(conn.MovementGeneration == 63, "Cast entry and displacement must retire separate movement queues");
}

static void KnockbackMovementGeneration()
{
    var server = new GameServer();
    foreach (byte mode in new[] { UnitMover.StoppedMode, UnitMover.FollowClientMode })
    foreach (byte before in new byte[] { 14, 255 })
    {
        var conn = new RRConnection(1, null, null)
        {
            LoginName = "demo", UnitBehaviorId = 0x38f, IsSpawned = true, IsConnected = true,
            MovementGeneration = before, OwnerUnitBehaviorMoverMode = mode,
            UnitFollowClientClientControlEnabled = true, OwnerFollowClientRetries = 4,
            UsePositionActionMirrored = mode == UnitMover.StoppedMode, UsePositionSpellSequence = 1,
            UsePositionActionStoppedFollowClient = mode == UnitMover.StoppedMode
        };
        conn.Knockback.Schedule(24, 90);
        server.EnterPlayerKnockback(conn, 100, 200, 300);
        byte after = unchecked((byte)(before + 1));
        Check(conn.MovementGeneration == after && conn.OwnerFollowClientRetries == 0,
            $"Expected movement generation {after} after knockback from mode {mode}, received {conn.MovementGeneration}");
        var frame = new byte[19];
        new byte[] { 0x35, 0x8f, 3, 0x65, after, 1 }.CopyTo(frame, 0);
        var moves = MessageQueue.ReadUnitMoverRecordsForSession(frame, 0x38f, conn.MovementGeneration, out _, out int stale);
        Check(moves.Count == 1 && stale == 0, "Movement after knockback rejected");
        frame[4] = before;
        moves = MessageQueue.ReadUnitMoverRecordsForSession(frame, 0x38f, conn.MovementGeneration, out _, out stale);
        Check(moves.Count == 0 && stale == 1, "Pre-knockback movement replayed");
    }
}

static void CastEndsDuringKnockback()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, IsConnected = true, RuntimeInstanceKey = "forest",
        Avatar = new DungeonRunners.Data.GCObject { Id = 2609 }, UnitBehaviorId = 2638,
        UsePositionActionMirrored = true, UsePositionActionComponentId = 2638,
        UsePositionActionStoppedFollowClient = true, UsePositionActionSessionId = 11,
        OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode, ReflectedAvatarUnitMoverMode = UnitMover.StoppedMode,
        UnitFollowClientMoverMode = UnitMover.StoppedMode
    };
    conn.Knockback.Schedule(24, 90);
    for (int i = 0; i < 6; i++)
        Check(conn.Knockback.TryStep(0, 0, out _, out _), "Missing knockback step");
    EndPositionCast(server, conn, 17231, false, "ActiveSkill::isBusy-false", true);
    Check(!conn.UsePositionActionMirrored && conn.OwnerUnitBehaviorMoverMode == UnitMover.StoppedMode
        && conn.ReflectedAvatarUnitMoverMode == UnitMover.StoppedMode && conn.UnitFollowClientMoverMode == UnitMover.StoppedMode,
        "Fire Bolt released movement during Blademaster knockback");
    for (int i = 0; i < 31; i++) AdvancePush(server, conn);
    Check(conn.OwnerUnitBehaviorMoverMode == UnitMover.StoppedMode, "Movement released before recovery");
    AdvancePush(server, conn);
    Check(conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode && !conn.Knockback.BlocksActions,
        "Knockback did not restore movement");
}

static void Knockback()
{
    var motion = new KnockbackMotion(90, 90);
    int x = -64451, y = 98086;
    for (int i = 0; i < 6; i++)
    {
        Check(motion.Starting == (i == 0), "Movement session changed twice");
        Check(motion.Active && motion.TryStep(x, y, out x, out y), "Knockback ended early");
        Check(x == -64451 - (i + 1) * 768 && y == 98086, "Knockback changed heading or strength");
    }
    Check(!motion.Active && !motion.TryStep(x, y, out _, out _), "Knockback outlived its action");
    var reverse = new KnockbackMotion(270, 90);
    Check(reverse.TryStep(0, 0, out x, out y) && x == 768 && y == 0, "Reverse heading");
    var slow = new KnockbackMotion(360, 1);
    Check(slow.TryStep(0, 0, out x, out y) && x == 0 && y == 8, "Heading wrap or fixed division");
}

static void ConsecutiveCharges()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst2", Avatar = new DungeonRunners.Data.GCObject { Id = 121 }
    };
    void Charge(ushort heading)
    {
        var action = new CombatRuntime.PlayerStunActionResolved { ActionClassId = 0x0A, HeadingWire = heading, StrengthWire = 90 };
        Check(GameServer.QueuePlayerStunAction(conn, 9, action, () => [0x35, 9, 0, 0x04, 2, 0, 0, 0, 0]), "Charge rejected");
    }
    var target = new CombatPlayer
    {
        PosFixedX = 136993, PosFixedY = 95914,
        ClientSimulationPosFixedX = 137067, ClientSimulationPosFixedY = 95511
    };
    ushort heading = CombatRuntime.ResolveReactionHeading(140731, 95219, target);
    Check(heading == 86, $"Used stale target coordinates for knockback, heading={heading}");
    Charge(heading);
    for (int tick = 10650; tick <= 10655; ++tick)
        Check(conn.Knockback.TryStep(0, 0, out _, out _), "First charge stopped early");
    for (int tick = 10656; tick <= 10686; ++tick)
    {
        Check(!conn.Knockback.AdvanceRecovery(), "First charge released early");
        if (tick == 10685) Charge(49);
    }
    Check(conn.Knockback.AdvanceRecovery(), "First charge did not finish");
    Check(!conn.Knockback.BlocksActions, "An interrupt started before its packet arrived");
    conn.MessageQueue.DequeueAll();
    Check(conn.Knockback.Starting, "An interrupt delivered after recovery did not start");
    for (int tick = 10688; tick <= 10693; ++tick)
        Check(conn.Knockback.TryStep(0, 0, out int x, out int y) && x < 0 && y > 0, "Second charge direction");
    for (int tick = 10694; tick < 10725; ++tick)
        Check(!conn.Knockback.AdvanceRecovery() && conn.Knockback.BlocksActions, "Ranged attack started during second charge");
    Check(conn.Knockback.AdvanceRecovery() && !conn.Knockback.BlocksActions, "Second charge did not release");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "QueuePendingUseTargetBehaviorAction")]
static extern void QueueMonsterTarget(GameServer server, RRConnection conn, ushort componentId,
    byte responseId, byte manipulatorId, byte useFlags, ushort targetId, Monster monster);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "QueueTargetSkillUse")]
static extern bool QueueTargetCast(GameServer server, RRConnection conn, PlayerState player, Monster target,
    SpellData skill, byte manipulator, byte flags, ushort component, string source, bool behaviorChild);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InterruptTargetForKnockback")]
static extern void KnockbackInterrupt(GameServer server, RRConnection conn, uint tick);

[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "MarkPendingPlayerActivateActionPacketFlushed")]
static extern void FlushPeerActivation(GameServer type, RRConnection conn, List<byte[]> messages, uint tick);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_remoteBehaviorIds")]
static extern ref Dictionary<string, Dictionary<string, ushort>> RemoteIds(GameServer server);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CompleteInRangeActivationMovement")]
static extern void EndActivation(GameServer server, RRConnection conn, int x, int y);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TickActionMirroredActivateMoving")]
static extern void TickActivation(GameServer server, RRConnection conn, PlayerState state, CombatPlayer player,
    uint tick, int x, int y);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_soloDungeons")]
static extern ref SoloDungeonRegistry SoloActivity(GameServer server);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AllocateSoloDungeonInstanceId")]
static extern uint SoloInstance(GameServer server, RRConnection conn, string zone);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CommitZoneIdentity")]
static extern void EnterZone(GameServer server, RRConnection conn, uint id, string zone, bool errorRecovery);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_spawnedZones")]
static extern ref HashSet<string> SpawnedRooms(ZoneSpawner spawner);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ResolveZoneJoinMobState")]
static extern bool ResolveRoom(GameServer server, RRConnection conn, bool prepared, GameServer.Zone zone,
    string name, string key, out GameServer.Zone actual, out string actualName, out string actualKey, out bool existing);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetState")]
static extern void ChangeMonsterState(MonsterBehavior2 behavior, IMonsterBehaviorContext context, int state);

static void WanderInterruptedByKnockdown()
{
    var context = DispatchProxy.Create<IMonsterBehaviorContext, ApproachContext>();
    var behavior = new MonsterBehavior2();
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.Wander), "Could not start wander");
    Check(behavior.BeginDamageReaction(context, 0x0B), "Could not interrupt wander");
    behavior.NotifyThreatNear(context);
    behavior.Sm.Reset();
    ChangeMonsterState(behavior, context, 6);
    Check(behavior.PendingAction == MonsterBehavior2.ActionSlot.AttackTarget2
        && behavior.CurrentAction == MonsterBehavior2.ActionSlot.DamageReaction
        && behavior.Sm.GetMessageETA(8) == -1, "The retired wander replaced a queued attack during knockdown");
    behavior.UpdateActions(context);
    Check(!behavior.HasCurrentAction && behavior.AlternateAction == MonsterBehavior2.ActionSlot.DamageReaction
        && behavior.PendingAction == MonsterBehavior2.ActionSlot.AttackTarget2, "Attack did not wait for knockdown retirement");
    behavior.UpdateActions(context);
    Check(behavior.AttackTarget2Active, "Pending attack was not promoted on the next update");
}

static void ReturnToClearedFloor()
{
    const string floor = "dungeon00_level02";
    var server = new GameServer();
    var zone = new GameServer.Zone { id = 42, name = floor };
    var conn = new RRConnection(5, null, null)
    {
        LoginName = "demo", CharSqlId = 5, CurrentZoneName = floor, CurrentZoneId = zone.id
    };
    conn.InstanceId = SoloInstance(server, conn, floor);
    var key = $"{floor}_inst{conn.InstanceId}";
    var rooms = SpawnedRooms(ZoneSpawner.Instance);
    Check(rooms.Add(key), "Fixture room already exists");
    try
    {
        Check(ResolveRoom(server, conn, true, zone, floor, key, out _, out _, out _, out bool existing)
            && existing, "A cleared solo floor was treated as a fresh room after re-entry");
        conn.CharSqlId = 7;
        Check(ResolveRoom(server, conn, true, zone, floor, key, out _, out _, out _, out existing)
            && !existing, "The room was restored for a different character");
    }
    finally { rooms.Remove(key); }
}

static void DungeonDeathReturn()
{
    const string floor = "dungeon01_level02";
    var server = new GameServer();
    var conn = new RRConnection(6, null, null)
    {
        LoginName = "demo", CharSqlId = 6, CurrentZoneName = floor, ZonePortalSource = "Town"
    };
    uint instance = SoloInstance(server, conn, floor);
    conn.InstanceId = instance + 1;
    Check(!server.ShouldRememberRespawnSource(conn, false), "A different instance replaced the solo return");
    conn.InstanceId = instance;
    EnterZone(server, conn, 1, "Town", server.ShouldRememberRespawnSource(conn, false));
    Check(conn.ZonePortalSource == floor && !server.ShouldRememberRespawnSource(conn, false),
        "The obelisk pointed back to the hub after a solo death");
    Check(SoloActivity(server).TryGet("char6:dungeon01_level02", out var retained) && retained == instance,
        "Solo respawn replaced the dungeon instance");
}

static void DungeonErrorReturn()
{
    const string floor = "dungeon00_level02";
    var server = new GameServer();
    var conn = new RRConnection(5, null, null)
    {
        LoginName = "demo", CharSqlId = 5, CurrentZoneName = floor, ZonePortalSource = "dungeon00_level01"
    };
    var instance = conn.InstanceId = SoloInstance(server, conn, floor);
    var activity = SoloActivity(server);
    const string key = "char5:dungeon00_level02";
    Check(activity.TryGet(key, out var registered) && registered == instance, "Solo room was not registered");
    activity.Touch(key, unchecked(SimulationClock.SimulationTick - 18001u));
    EnterZone(server, conn, 1, "tutorial", true);
    Check(conn.ZonePortalSource == floor && !activity.IsExpired(key, unchecked(SimulationClock.SimulationTick + SoloDungeonRegistry.RetentionTicks)),
        "An error return must remember the departed floor and start its timeout on exit");
    Check(SoloInstance(server, conn, floor) == instance, "Immediate return lost the cleared encounters");
    EnterZone(server, conn, 2, "Town", false);
    Check(conn.ZonePortalSource == floor, "A hub transfer overwrote the return destination");
    conn.CurrentZoneName = floor;
    conn.InstanceId = instance;
    activity.Touch(key, unchecked(SimulationClock.SimulationTick - 18001u));
    conn.ZonePortalSource = "tutorial";
    EnterZone(server, conn, 3, "dungeon00_level03", false);
    Check(conn.ZonePortalSource == "tutorial" && !activity.IsExpired(key, unchecked(SimulationClock.SimulationTick + SoloDungeonRegistry.RetentionTicks)),
        "A normal exit changed the portal or counted play time as inactivity");
}

static void DepartingActivationTarget()
{
    var server = new GameServer();
    var owner = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = 985 },
        UseTargetMovingActive = true, UseTargetMovingActionMirrored = true,
        UseTargetMovingActivate = true, UseTargetMovingActivateTargetId = 1170,
        UseTargetMovingFollowConnId = 2, UseTargetMovingMoverStarted = true,
        OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode, UnitFollowClientClientControlEnabled = true,
        MovementGeneration = 9
    };
    Registry(server).Add(owner);
    server.GetPlayerState("1").AvatarHP = 154880;
    var actors = CombatPlayers(CombatRuntime.Instance);
    actors.Add(985, new CombatPlayer { EntityId = 985 });
    try
    {
        TickTarget(server, 985, 2780);
        TickTarget(server, 985, 2780); // Duplicate completion after cancellation.
        Check(!owner.UseTargetMovingActive && owner.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode
            && owner.UnitFollowClientMoverMode == UnitMover.FollowClientMode && owner.MovementGeneration == 9,
            "Leaving the room during Activate must restore player movement once");
    }
    finally { actors.Remove(985); }
}

static void ActivationWithUnreadMovement()
{
    var server = new GameServer();
    var conn = new RRConnection(5, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest_boss",
        Avatar = new DungeonRunners.Data.GCObject { Id = 2657 }, UnitBehaviorId = 2682,
        OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, MovementGeneration = 34,
        UnitFollowClientClientControlEnabled = true, UnitFollowClientMoverMode = UnitMover.FollowClientMode,
        UseTargetMovingActive = true, UseTargetMovingActivate = true, UseTargetMovingActivateTargetId = 24605,
        UseTargetMovingActivateRangeFixed = 8960, UseTargetMovingInputAdmitted = true,
        UseTargetMovingAdmissionTick = 18960, UseTargetMovingUnitFollowClientWaitActive = true,
        UseTargetMovingUnitFollowClientWaitThroughOrdinal = 2,
        PlayerPosFixedX = 23618, PlayerPosFixedY = -246625, PlayerPosFixedZ = 10239
    };
    Registry(server).Add(conn);
    for (ulong i = 1; i <= 2; i++)
    {
        conn.OwnerAckFollowClientMovementSamples.Enqueue((0, 4608, 23618, -246625, 18960, i));
        conn.UnitFollowClientMovementSamples.Enqueue((0, 4608, 23618, -246625, 18960, i));
    }
    conn.UnitFollowClientReceivedOrdinal = conn.OwnerAckFollowClientReceivedOrdinal = 2;
    TickActivation(server, conn, null, null, 18960, 90000, -241029);
    Check(conn.UseTargetMovingActive && !conn.UseTargetMovingMoverStarted, "A distant target skipped queued movement");
    TickActivation(server, conn, null, null, 18961, 20433, -241029);
    Check(!conn.UseTargetMovingActive && conn.MovementGeneration == 34
        && conn.OwnerAckFollowClientMovementSamples.Count == 2 && conn.UnitFollowClientMovementSamples.Count == 2,
        "An in-range activation must finish before the movement queue drains without advancing its generation");
}

static void RepeatedActivationWithViewer()
{
    var server = new GameServer();
    var owner = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, IsConnected = true, RuntimeInstanceKey = "village",
        Avatar = new DungeonRunners.Data.GCObject { Id = 985 }, UnitBehaviorId = 1113,
        OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, MovementGeneration = 2,
        UnitFollowClientClientControlEnabled = true
    };
    var viewer = new RRConnection(2, null, null)
    {
        LoginName = "observer", IsConnected = true, IsSpawned = true, RuntimeInstanceKey = "village",
        AllowFlush = true, TickUpdatesActive = true
    };
    Registry(server).Add(owner);
    Registry(server).Add(viewer);
    RemoteIds(server)[viewer.LoginName] = new() { [owner.LoginName] = 1700 };
    for (int i = 0; i < 3; i++)
    {
        owner.SetViewerClientControl(i == 0);
        owner.UseTargetMovingActive = true;
        owner.UseTargetMovingActivate = true;
        owner.UseTargetMovingActivateTargetId = 240;
        EndActivation(server, owner, 1024, 1024);
    }
    Check(owner.MovementGeneration == 5 && owner.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode,
        $"Observer control stalled the owner after NPC activation at generation {owner.MovementGeneration}");
    Check(!owner.UnitFollowClientClientControlEnabled, "Owner completion changed the peer control flag");
    viewer.IsSpawned = false;
    RemoteIds(server).Remove(viewer.LoginName);
    owner.UseTargetMovingActive = owner.UseTargetMovingActivate = true;
    EndActivation(server, owner, 1024, 1024);
    Check(owner.UnitFollowClientClientControlEnabled && owner.MovementGeneration == 6 &&
        owner.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode,
        "Last viewer departure left NPC movement disabled");
    owner.UnitFollowClientClientControlEnabled = false;
    owner.SetViewerClientControl(true);
    owner.UseTargetMovingActive = owner.UseTargetMovingActivate = true;
    EndActivation(server, owner, 1024, 1024);
    Check(!owner.UnitFollowClientClientControlEnabled, "Viewer overrode disabled owner control");
}

static void PortalWithPeerMovement()
{
    var conn = new RRConnection(1, null, null)
    {
        UnitBehaviorId = 2539, UseTargetMovingActive = true, UseTargetMovingActivate = true,
        UseTargetMovingActivateTargetId = 65046, UnitFollowClientReceivedOrdinal = 395,
        UnitFollowClientAppliedOrdinal = 389
    };
    byte[] movement = new byte[37];
    Convert.FromHexString("35EB09650902000063010006").CopyTo(movement, 0);
    byte[] activate = Convert.FromHexString("35EB090100060B16FE0200290000");
    FlushPeerActivation(null, conn, [movement, movement, activate], 18212);
    Check(conn.UseTargetMovingInputAdmitted && conn.UseTargetMovingUnitFollowClientWaitActive
        && conn.UseTargetMovingUnitFollowClientWaitThroughOrdinal == 395,
        $"Portal should await only accepted peer movement, got {conn.UseTargetMovingUnitFollowClientWaitThroughOrdinal}");
    conn.UnitFollowClientAppliedOrdinal = 395;
    FlushPeerActivation(null, conn, [movement, activate], 18213);
    Check(!conn.UseTargetMovingUnitFollowClientWaitActive, "Drained peer movement blocked portal entry");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnPlayerStunActionResolved")]
static extern void ResolvePlayerStun(GameServer server, Monster monster, CombatPlayer player, CombatRuntime.PlayerStunActionResolved action);

static void StunBeforeProjectileRelease()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsConnected = true, IsSpawned = true, RuntimeInstanceKey = "mine",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1631 }, UnitBehaviorId = 1660,
        HasActiveUseTarget = true, ActiveUseTargetId = 32994, ActiveUseTargetFlags = 10,
        ActiveUseTargetSessionId = 1, ActiveUseTargetComponentId = 1660
    };
    Registry(server).Add(conn);
    // Weapon damage at 7572 must cancel the shot at 7573, before the next writer batch.
    ResolvePlayerStun(server, null, new CombatPlayer { EntityId = 1631 },
        new CombatRuntime.PlayerStunActionResolved { ActionClassId = 0x0C, EffectFamily = "Unit::onApplyDamage" });
    Check(!conn.HasActiveUseTarget && conn.Knockback.BlocksActions,
        "An interrupted weapon could fire while waiting for the stun packet");
    QueueInputs(server, conn, [[0x35, 0x7c, 6, 4, 12, 0, 2, 0x1f, 0xc1, 1, 0]], 7576, 1894);
    ApplyInputs(server, 7576);
    Check(conn.Knockback.AcceptsPendingAction(1), "Stun feedback interrupted the weapon twice");
}

static void StunPreservesFollowClient()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsConnected = true, IsSpawned = true, RuntimeInstanceKey = "forest",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1371 }, UnitBehaviorId = 1404,
        MovementGeneration = 40, OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode,
        UnitFollowClientMoverMode = UnitMover.FollowClientMode, ReflectedAvatarUnitMoverMode = UnitMover.FollowClientMode,
        UnitFollowClientClientControlEnabled = true
    };
    Registry(server).Add(conn);
    conn.OwnerAckFollowClientMovementSamples.Enqueue((0, 4608, 54165, 194473, 30206, ++conn.OwnerAckFollowClientReceivedOrdinal));
    byte[] stun = [0x35, 0x7c, 5, 4, 12, 0, 2, 0x8e, 0xcf, 2, 0];
    QueueInputs(server, conn, [stun], 30206, 7551);
    ApplyInputs(server, 30206);
    Check(conn.Knockback.BlocksActions && conn.MovementGeneration == 40 &&
        conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode && conn.OwnerAckFollowClientMovementSamples.Count == 1,
        "A stationary stun retired the active movement session or its pending samples");
    var frame = new byte[19];
    new byte[] { 0x35, 0x7c, 5, 0x65, 40, 1 }.CopyTo(frame, 0);
    var moves = MessageQueue.ReadUnitMoverRecordsForSession(frame, 1404, conn.MovementGeneration, out _, out int stale);
    Check(moves.Count == 1 && stale == 0, "Owner movement rejected after a stationary stun");
    frame[4]--;
    moves = MessageQueue.ReadUnitMoverRecordsForSession(frame, 1404, conn.MovementGeneration, out _, out stale);
    Check(moves.Count == 0 && stale == 1, "An older session was accepted after a stun");
}

static void StunDuringAttack()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsConnected = true, IsSpawned = true, RuntimeInstanceKey = "forest",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1371 }, UnitBehaviorId = 1404,
        HasActiveUseTarget = true, ActiveUseTargetId = 32939, ActiveUseTargetFlags = 10,
        ActiveUseTargetSessionId = 70, ActiveUseTargetComponentId = 1404,
        PlayerPosFixedX = 47948, PlayerPosFixedY = 109394, PlayerPosFixedZ = 2559
    };
    Registry(server).Add(conn);
    // The target response precedes the stun in the same writer batch.
    byte[] stun = [0x35, 0x7c, 5, 4, 12, 0, 2, 0x8e, 0xcf, 2, 0];
    byte[] other = (byte[])stun.Clone();
    other[1]++;
    QueueInputs(server, conn, [other], 9403, 2350);
    QueueInputs(server, conn, [[0x35, 0x7c, 5, 1, 3, 0x50, 70, 10, 0xab, 0x80], stun], 9404, 2351);
    ApplyInputs(server, 9403);
    Check(conn.HasActiveUseTarget && !conn.Knockback.BlocksActions, "An unrelated component interrupted the player");
    ApplyInputs(server, 9404);
    Check(!conn.HasActiveUseTarget && conn.Knockback.BlocksActions && !conn.Knockback.Active,
        "An admitted stun must stop the current attack without displacing the player");
    Check(!conn.Knockback.AcceptsPendingAction(0) && conn.Knockback.AcceptsPendingAction(1),
        "The stun did not advance the action generation");
    for (uint tick = 9404; tick <= 9416; tick++)
    {
        if (tick == 9410)
        {
            QueueInputs(server, conn, [stun], tick, 2352);
            ApplyInputs(server, tick);
        }
        Check(conn.Knockback.AdvanceRecovery() == (tick == 9416), "Incorrect stun duration or duplicate interrupt");
    }
    Check(!conn.Knockback.BlocksActions && conn.PlayerPosFixedX == 47948 && conn.PlayerPosFixedY == 109394,
        "Movement did not recover in place after the stun");
}

static void InterruptedSelfCast()
{
    var server = new GameServer();
    var fighter = new RRConnection(1, null, null) { UnitBehaviorId = 1021, RuntimeInstanceKey = "forest" };
    var second = new RRConnection(2, null, null) { UnitBehaviorId = 1101, RuntimeInstanceKey = "forest" };
    var state = server.GetPlayerState("1");
    var stomp = new SpellData { SkillId = "skills.generic.Stomp", CooldownF32 = 20 << 8 };
    uint now = SimulationClock.SimulationTick;
    var field = typeof(GameServer).GetField("_pendingAoECasts", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var queue = (System.Collections.IList)field.GetValue(server)!;
    Type entry = field.FieldType.GetGenericArguments()[0];
    void Queue(RRConnection conn)
    {
        object item = Activator.CreateInstance(entry)!;
        void Set(string key, object value) => entry.GetField(key)!.SetValue(item, value);
        Set("Conn", conn);
        Set("State", server.GetPlayerState(conn.ConnId.ToString()));
        Set("Spell", stomp);
        Set("SkillLevel", 1);
        Set("ComponentId", (ushort)conn.UnitBehaviorId);
        Set("SlotId", (byte)100);
        Set("SkillUseCommitted", true);
        Set("InstanceKey", "pickup_fixture_inst3");
        Set("CastTick", now);
        Set("DueTick", now + 13);
        queue.Add(item);
    }
    var late = new RRConnection(3, null, null) { UnitBehaviorId = 1201, RuntimeInstanceKey = "forest" };
    Queue(fighter);
    Queue(second);
    SkillDeadlines(server)["1:1021:100"] = now + 35;
    SkillDeadlines(server)["2:1101:100"] = now + 35;
    state.SetCurrentMana(25220, "test");
    uint mana = state.CurrentManaWire;
    KnockbackInterrupt(server, fighter, now + 1);
    Check(queue.Count == 1 && ReferenceEquals(entry.GetField("Conn")!.GetValue(queue[0]), second),
        "Knockback did not cancel exactly the interrupted Stomp");
    Check(!SkillDeadlines(server).ContainsKey("1:1021:100") && SkillDeadlines(server).ContainsKey("2:1101:100")
        && state.CurrentManaWire == mana, "Interrupted skill kept the action busy or changed committed mana");
    var writer = new DungeonRunners.Utilities.LEWriter();
    server.WriteActiveSkillManipulatorChild(writer, fighter, stomp.SkillId, 100, 1);
    Check(writer.ToArray() is [.., 1, 88, 2], "Interrupted Stomp did not start its 600 tick cooldown");
    KnockbackInterrupt(server, second, now + 13);
    Check(queue.Count == 0, "An interrupt before the skill child on its trigger tick did not stop the cast");
    Queue(late);
    KnockbackInterrupt(server, late, now + 14);
    Check(queue.Count == 1, "Late knockback recalled an already released effect");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "QueuePendingSelfSpellEffect")]
static extern void QueueSelfEffect(GameServer server, RRConnection conn, PlayerState state,
    SpellData skill, SpellModifierData modifier, ushort component, byte slot, int level, uint due);

static void InterruptedSelfModifier()
{
    var server = new GameServer();
    var owner = new RRConnection(1, null, null) { UnitBehaviorId = 1021, RuntimeInstanceKey = "forest" };
    var other = new RRConnection(2, null, null) { UnitBehaviorId = 1101, RuntimeInstanceKey = "forest" };
    var skill = new SpellData { SkillId = "test.resistance", CooldownF32 = 12 << 8 };
    var modifier = new SpellModifierData();
    uint tick = SimulationClock.SimulationTick;
    QueueSelfEffect(server, owner, server.GetPlayerState("1"), skill, modifier, 1021, 102, 1, tick + 10);
    QueueSelfEffect(server, other, server.GetPlayerState("2"), skill, modifier, 1101, 102, 1, tick + 10);
    var effects = (System.Collections.ICollection)typeof(GameServer)
        .GetField("_pendingSelfSpellEffects", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
    SkillDeadlines(server)["1:1021:102"] = tick + 15;
    SkillDeadlines(server)["1:1021:100"] = tick + 12;
    KnockbackInterrupt(server, owner, tick + 2);
    KnockbackInterrupt(server, owner, tick + 3);
    Check(effects.Count == 1 && !SkillDeadlines(server).ContainsKey("1:1021:102")
        && SkillDeadlines(server).ContainsKey("1:1021:100"), "A second interrupt changed an unrelated skill");
    KnockbackInterrupt(server, other, tick + 11);
    Check(effects.Count == 1, "Late interrupt removed a released self modifier");
}

static void InterruptedTargetCast()
{
    var server = new GameServer();
    var effect = new SpellEffectNodeData { Family = "SpellDamageEffect", ChanceF32 = 25600 };
    var skill = new SpellData
    {
        SkillId = "test.chain", TargetType = "ENEMY", EffectRoot = effect, OrderedEffects = [effect],
        AnimationTriggerFrames = 5, PlayerEffects = new PlayerEffectPlan(PlayerEffectKind.Chain)
    };
    var target = new Monster { EntityId = 33468 };
    RRConnection Cast(int id)
    {
        var conn = new RRConnection(id, null, null)
        {
            LoginName = $"tester{id}", IsSpawned = true, RuntimeInstanceKey = "forest",
            Avatar = new DungeonRunners.Data.GCObject { Id = (ushort)(1018 + id) },
            UnitBehaviorId = 1049, HasActiveUseTarget = true, ActiveUseTargetId = 33468, ActiveUseTargetFlags = 100,
            ActiveUseTargetComponentId = 1049
        };
        Check(QueueTargetCast(server, conn, server.GetPlayerState(id.ToString()), target, skill, 100, 100, 1049,
            "UseTarget", false), "Failed to queue targeted cast");
        return conn;
    }
    var caster = Cast(1);
    var other = Cast(2);
    var queue = (System.Collections.ICollection)typeof(GameServer)
        .GetField("_pendingSpells", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
    Check(queue.Count == 2, "Expected two independent casts");
    uint tick = SimulationClock.SimulationTick;
    KnockbackInterrupt(server, caster, tick + 1);
    Check(!caster.HasActiveUseTarget && other.HasActiveUseTarget && queue.Count == 1,
        "An interrupted skill fired during knockback or cancelled another player's spell");
    KnockbackInterrupt(server, other, tick + 6);
    Check(!other.HasActiveUseTarget && queue.Count == 1, "A knockback after release recalled an effect");
}

static void StaleTargetAfterCharge()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null);
    var old = new Monster { EntityId = 33202 };
    var next = new Monster { EntityId = 33208 };
    conn.Knockback.Schedule(33, 90);
    for (int step = 0; step < 6; step++)
        Check(conn.Knockback.TryStep(0, 0, out _, out _), "Missing initial displacement");
    for (int tick = 0; tick < 32; tick++)
        conn.Knockback.AdvanceRecovery();
    conn.Knockback.Schedule(33, 90);
    QueueMonsterTarget(server, conn, 1017, 1, 10, 10, 33202, old);
    Check(!conn.HasPendingUseTargetAction, "A pre-interrupt attack must not start a chase after recovery");
    QueueMonsterTarget(server, conn, 1017, 2, 11, 100, 33208, next);
    conn.Knockback.Schedule(220, 90);
    QueueMonsterTarget(server, conn, 1017, 1, 10, 10, 33202, old);
    Check(conn.HasPendingUseTargetAction && conn.PendingUseTargetActionId == 33208 && conn.PendingUseTargetResponseId == 2,
        "An obsolete response displaced the new spell during recovery");
}

static void RetargetDuringKnockback()
{
    var conn = new RRConnection(1, null, null);
    var target = new Monster { EntityId = 32999 };
    conn.Knockback.Schedule(235, 90);
    for (int step = 0; step < 6; step++)
    {
        if (step == 2) conn.Knockback.Schedule(244, 90);
        Check(conn.Knockback.TryStep(0, 0, out int dx, out int dy) && dx > 0 && dy < 0,
            "The original displacement must finish");
    }
    for (int tick = 1; tick <= 32; tick++)
    {
        if (tick == 17) QueueMonsterTarget(new GameServer(), conn, 1054, 1, 2, 10, 32999, target);
        Check(conn.Knockback.BlocksActions && conn.Knockback.AdvanceRecovery() == (tick == 32),
            "Retargeting must preserve the current recovery");
    }
    Check(!conn.Knockback.BlocksActions && conn.HasPendingUseTargetAction && conn.PendingUseTargetActionId == 32999,
        "The earlier overlapping impact displaced the newer attack");
}

static void HitDuringPendingAttack()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst2", Avatar = new DungeonRunners.Data.GCObject { Id = 986 }
    };
    var target = new Monster { EntityId = 33150 };
    conn.Knockback.Schedule(180, 90);
    for (int tick = 3965; tick <= 3970; tick++)
        Check(conn.Knockback.TryStep(0, 0, out _, out _), "First impact stopped early");
    int writes = 0;
    for (int tick = 3971; tick <= 4002; tick++)
    {
        if (tick == 3988) QueueMonsterTarget(new GameServer(), conn, 1017, 1, 1, 10, 33150, target);
        if (tick == 3990)
        {
            var action = new CombatRuntime.PlayerStunActionResolved { ActionClassId = 0x0A, HeadingWire = 178, StrengthWire = 90 };
            Check(GameServer.QueuePlayerStunAction(conn, 1017, action, () => { writes++; return [0x35, 0xf9, 3, 4, 10]; }),
                "Second impact must still be sent");
        }
        if (tick == 3992) conn.MessageQueue.DequeueAll();
        Check(conn.Knockback.BlocksActions && conn.Knockback.AdvanceRecovery() == (tick == 4002), "First recovery changed");
    }
    Check(writes == 1 && !conn.Knockback.BlocksActions && conn.HasPendingUseTargetAction && conn.PendingUseTargetActionId == 33150,
        "An interrupt rejected both locally and on receipt displaced the pending attack");
}

static void OverlappingKnockback()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst1", Avatar = new DungeonRunners.Data.GCObject { Id = 121 }
    };
    int count = 0;
    void Hit(ushort heading)
    {
        var action = new CombatRuntime.PlayerStunActionResolved { ActionClassId = 0x0A, HeadingWire = heading, StrengthWire = 90 };
        Check(GameServer.QueuePlayerStunAction(conn, 9, action, () => { count++; return [0x35, 9, 0, 0x04, 2, 0, 0, 0, 0]; }),
            "Stun action was dropped");
    }
    int x = 103790, y = -302855;
    void Advance()
    {
        Check(conn.Knockback.TryStep(x, y, out int endX, out int endY), "Displacement ended early");
        Check(PathMap.TryBuildNativeRayDirectionFixed(endX - x, endY - y, out int dx, out int dy, out int length),
            "No displacement ray");
        x += dx * length >> 8;
        y += dy * length >> 8;
    }
    Hit(321);
    for (int step = 0; step < 3; step++) Advance();
    Hit(86);
    conn.MessageQueue.DequeueAll();
    Check(count == 2, "Overlapping hits must both be sent");
    for (int step = 0; step < 3; step++) Advance();
    Check(x == 106676 && y == -299303 && !conn.Knockback.Active, $"Second impact redirected or extended knockback at {x},{y}");
    for (int tick = 11976; tick < 12007; tick++)
        Check(conn.Knockback.BlocksActions && !conn.Knockback.AdvanceRecovery(), "Attack promoted during recovery");
    Check(conn.Knockback.AdvanceRecovery() && !conn.Knockback.BlocksActions,
        "An interrupt received while locked must not replay after recovery");
    Hit(90);
    Check(conn.Knockback.TryStep(x, y, out x, out y) && x == 105908, "Next independent impact was ignored");
}

static void BurstGeometry()
{
    Check(ProjectileSpread.Direction(10 << 8, 90 << 8, 1, 0) == 10 << 8, "Single projectile skew");
    Check(ProjectileSpread.Direction(0, 30 << 8, 3, 0) == 345 << 8, "Left burst wrap");
    Check(ProjectileSpread.Direction(0, 30 << 8, 3, 1) == 0, "Center ray");
    Check(ProjectileSpread.Direction(0, 30 << 8, 3, 2) == 15 << 8, "Right burst");
    int[] ring = [185, 216, 247, 278, 309, 340, 11, 42, 73, 104, 135, 166];
    for (int i = 0; i < ring.Length; ++i)
        Check(ProjectileSpread.Direction(0, 350 << 8, ring.Length, i) == ring[i] << 8,
            $"Ring of Fire ray {i} must use a truncated 31-degree step");
}

static void ManaShield()
{
    Check(PlayerState.SplitShieldDamage(25600, 25600, 50, 150) == (12800u, 19200u), "Shield conversion");
    Check(PlayerState.SplitShieldDamage(25600, 300, 56, 150) == (25400u, 300u), "Insufficient mana");
    Check(PlayerState.SplitShieldDamage(128, 0, 56, 150) == (128u, 0u), "Shield without mana");
    Check(PlayerState.SplitShieldDamage(256, 512, 120, 150) == (0u, 384u), "Shield over-absorption");
    Check(PlayerState.SplitShieldDamage(uint.MaxValue, uint.MaxValue, 100, 100) == (0u, uint.MaxValue), "Shield overflow");
}

static void SkillChances()
{
    var rng = new MersenneTwister(100);
    Check(!PlayerEffectValues.Roll(rng, 0, "none") && PlayerEffectValues.Roll(rng, 25600, "all"), "Chance boundaries");
    Check(rng.CallsSinceReseed == 0, "Constant probability shifted the room random sequence");
    Check(PlayerEffectValues.Proc(rng, 1, "always", 1) && !PlayerEffectValues.Proc(rng, 0, "never", 1),
        "Proc divisor boundaries");
    PlayerEffectValues.Roll(rng, 6400, "partial");
    Check(rng.CallsSinceReseed == 1, "Conditional effect draw count");
    var copy = rng.Copy();
    Check(PlayerEffectValues.Proc(rng, 3, "third", 1) == (copy.Generate() % 3 == 0),
        "Proc must use a divisor instead of a percentage");
    Check(rng.CallsSinceReseed == 2, "Proc draw count");
}

static void KnockbackBeforeFlush()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst1", Avatar = new DungeonRunners.Data.GCObject { Id = 121 }
    };
    var action = new CombatRuntime.PlayerStunActionResolved { ActionClassId = 0x0A, HeadingWire = 90, StrengthWire = 90 };
    int writes = 0;
    byte[] Build() { writes++; return [0x35, 9, 0, 0x04, 2, 0, 0, 0, 0]; }
    Check(GameServer.QueuePlayerStunAction(conn, 9, action, Build), "Missing stun response");
    int x = 0, y = 0;
    Check(writes == 0 && conn.Knockback.Starting, "Knockback waits for the packet writer");
    for (int i = 0; i < 2; i++)
        Check(conn.Knockback.TryStep(x, y, out x, out y), "Missing pre-flush movement");
    conn.MessageQueue.DequeueAll();
    Check(writes == 1 && !conn.Knockback.Starting && x == -1536, "Packet writer reset movement");
    for (int i = 0; i < 4; i++)
        Check(conn.Knockback.TryStep(x, y, out x, out y), "Missing post-flush movement");
    Check(!conn.Knockback.Active && x == -4608, "Knockback duration changed");
    conn.PortalClientEntityEpochClosing = true;
    Check(!GameServer.QueuePlayerStunAction(conn, 9, action, Build) && !conn.Knockback.Active,
        "An old room started knockback");
}

static void ActivationDuringBleeding()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst1", Avatar = new DungeonRunners.Data.GCObject { Id = 937 }
    };
    uint hp = 54443;
    int writes = 0;
    bool WriteSync(RRConnection owner, DungeonRunners.Utilities.LEWriter writer)
    {
        Check(owner == conn, "Wrong activation owner");
        writes++;
        writer.WriteByte(2);
        writer.WriteUInt32(hp);
        return true;
    }

    bool Queue() => GameServer.QueueActivationResponse(conn, 962, 967, 0, 1, WriteSync);
    Check(Queue() && writes == 0, "Activation sampled HP on receipt");
    var chest = GameServer.BuildInteractiveActivation(967, 937, 1, 60 << 8);
    conn.MessageQueue.Enqueue(chest);
    hp -= 3 * 40;
    var messages = conn.MessageQueue.DequeueAll();
    Check(messages.Count == 2 && messages[1].SequenceEqual(chest), "Activation order changed");
    byte[] expected = [0x35, 0xC2, 0x03, 1, 0, 6, 1, 0xC7, 0x03, 2, ..BitConverter.GetBytes(hp)];
    Check(writes == 1 && messages[0].SequenceEqual(expected), "Activation predates the last bleeding tick");
    Check(Queue(), "Failed to queue second activation");
    conn.Avatar.Id++;
    Check(conn.MessageQueue.DequeueAll().Count == 0 && writes == 1, "Activation crossed an avatar change");
}

static void ComponentWriter()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst1", Avatar = new DungeonRunners.Data.GCObject { Id = 121 }
    };
    int hp = 30779, calls = 0;
    bool Schedule() => GameServer.QueueSimulationComponentUpdate(conn, 9, () =>
    {
        calls++;
        return [0x35, 9, 0, 0x33, 2, .. BitConverter.GetBytes(hp)];
    });
    Check(Schedule() && calls == 0, "Response serialized before the simulation tick");
    hp -= 34;
    var packet = conn.MessageQueue.DequeueAll().Single();
    Check(calls == 1 && BitConverter.ToInt32(packet, 5) == hp, "Component HP predates bleeding tick");
    Check(Schedule(), "Could not schedule pending avatar update");
    conn.Avatar.Id++;
    Check(conn.MessageQueue.DequeueAll().Count == 0 && calls == 1, "Old avatar received component update");
    Check(Schedule(), "Could not schedule pending room update");
    conn.RuntimeInstanceKey = "forest_inst2";
    Check(conn.MessageQueue.DequeueAll().Count == 0 && calls == 1, "Old room received component update");
    conn.PortalClientEntityEpochClosing = true;
    Check(!Schedule(), "Closing room accepted an update");
}

static void Frames()
{
    Check(GameFrameReader.Length([]) == 0, "Empty frame");
    Check(GameFrameReader.Length([3, 0, 0]) == 0, "Partial fixed header");
    Check(GameFrameReader.Length([3, 0, 0, 0, 3]) == 4, "Joined frames");
    Check(GameFrameReader.Length([0xff]) == 1, "Unknown opcode must advance");
    foreach (byte opcode in new byte[] { 10, 14, 16 })
    {
        byte[] frame = [opcode, 0, 0, 0, 2, 0, 0, 0, 1, 2, 3];
        for (int n = 0; n < 10; n++)
            Check(GameFrameReader.Length(frame.AsSpan(0, n)) == 0, "Fragment consumed");
        Check(GameFrameReader.Length(frame) == 10, "Coalesced payload");
        frame[7] = 0x80;
        Check(GameFrameReader.Length(frame) == (opcode == 10 ? -1 : 10), "Size flags");
        frame[6] = 0x10;
        Check(GameFrameReader.Length(frame) == -1, "Frame > 1 MiB");
    }
}

static void Connections()
{
    var registry = new ConnectionRegistry();
    registry.Add(new RRConnection(10000, null, null));
    registry.Add(new RRConnection(7, null, null));
    var snapshot = registry.Snapshot();
    Check(snapshot.Length == 2 && snapshot[0].ConnId == 7, "Broadcast order");
    Check(ReferenceEquals(snapshot, registry.Snapshot()), "Snapshot rebuilt on read");
    registry.Remove(7);
    Check(snapshot.Length == 2 && registry.Snapshot().Length == 1, "Mutation during broadcast");
    registry.Clear();
    Check(registry.Count == 0 && registry.Snapshot().Length == 0, "Stale connection");
}

static void MovementDuringLogin()
{
    var server = new GameServer();
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var connections = (ConnectionRegistry)typeof(GameServer).GetField("_connections", flags)!.GetValue(server)!;
    var joining = new RRConnection(1, null, null) { AggroSamplePosFixedX = 0 };
    var loading = new RRConnection(2, null, null) { LoginName = "demo", AggroSamplePosFixedX = 0 };
    var active = new RRConnection(3, null, null)
    {
        LoginName = "active", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = 512 }
    };
    foreach (var connection in new[] { joining, loading, active })
    {
        connections.Add(connection);
        connection.AvatarAggroSampleQueue.Enqueue((17, 25));
    }

    typeof(GameServer).GetMethod("DrainAvatarAggroSamples", flags)!.Invoke(server, null);
    Check(server.GetPlayerAvatarId(null) == 0 && server.GetPlayerAvatarId("") == 0,
        "A pending login resolved to a spawned avatar");
    Check(joining.AggroSamplePosFixedX == 0 && loading.AggroSamplePosFixedX == 0 &&
          joining.AvatarAggroSampleQueue.Count == 0 && loading.AvatarAggroSampleQueue.Count == 0,
        "Samples crossed a spawn boundary");
    Check(active.AggroSamplePosFixedX == 17 && active.AggroSamplePosFixedY == 25 &&
          active.AvatarAggroSampleQueue.Count == 0, "A pending login blocked another player's movement");
    Check(server.GetPlayerAvatarId("active") == 512, "Active avatar missing from the registry");
    active.IsSpawned = false;
    Check(server.GetPlayerAvatarId("active") == 0, "Avatar survived a zone transition");
    active.IsSpawned = true;
    active.ReplacementConnectionId = 4;
    var replacement = new RRConnection(4, null, null)
    {
        LoginName = "active", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = 640 }
    };
    connections.Add(replacement);
    Check(server.GetPlayerAvatarId("active") == 640, "Previous connection shadowed the new avatar");
    connections.Remove(3);
    replacement.IsConnected = false;
    Check(server.GetPlayerAvatarId("active") == 0, "Disconnected avatar remained available");
}

static void MovementHeadings()
{
    int[] headings = [387, -27, 360, 27, 0];
    int[] expected = [27, 333, 0, 27, 0];
    var data = new byte[13 * headings.Length + 3];
    for (int i = 0; i < headings.Length; i++)
    {
        int offset = 13 * i;
        data[offset] = (byte)(i % 3);
        BitConverter.TryWriteBytes(data.AsSpan(offset + 1), headings[i] << 8);
        BitConverter.TryWriteBytes(data.AsSpan(offset + 5), 13554 + i);
        BitConverter.TryWriteBytes(data.AsSpan(offset + 9), 258235 - i);
    }
    var original = data.ToArray();
    Check(NormalizeMoves(null, 6, data, out byte count, out byte[] moves) && count == 5 && moves.Length == 65,
        "Movement must contain only complete records");
    Check(data.SequenceEqual(original), "Movement changed the incoming buffer");
    for (int i = 0; i < count; i++)
    {
        int offset = 13 * i;
        int target = BitConverter.ToInt32(moves, offset + 1);
        Check(target == expected[i] << 8, $"Heading {headings[i]} did not wrap");
        Check(UnitMover.InterpolateHeading(target, target, 6144) == target, "Stationary turn cannot complete");
        Check(moves[offset] == original[offset] && moves.AsSpan(offset + 5, 8).SequenceEqual(original.AsSpan(offset + 5, 8)),
            "Heading normalization changed movement type or coordinates");
    }
    Check(NormalizeMoves(null, count, moves, out _, out var unchanged) && ReferenceEquals(moves, unchanged),
        "Canonical movement should pass through without another allocation");
}

[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "TryNormalizeUnitMoverUpdateData")]
static extern bool NormalizeMoves(GameServer type, byte count, byte[] input, out byte safeCount, out byte[] output);

static void GnomeGoldDuringRegeneration()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_boss", Avatar = new DungeonRunners.Data.GCObject { Id = 1054 },
        UnitContainerId = 1072
    };
    uint hp = 215496;
    int writes = 0;
    bool WriteSync(RRConnection owner, DungeonRunners.Utilities.LEWriter writer)
    {
        writes++;
        writer.WriteByte(2);
        writer.WriteUInt32(hp);
        return true;
    }
    Check(GameServer.QueueBlingGoldUpdate(conn, 33, WriteSync) && writes == 0,
        "Gold captured the owner's HP before the outgoing frame");
    hp += 145;
    byte[] expected = [0x35, 0x30, 4, 0x20, 33, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, ..BitConverter.GetBytes(hp)];
    Check(conn.MessageQueue.DequeueAll().Single().SequenceEqual(expected) && writes == 1,
        "Wrong gold amount, duplicate despawn or stale regeneration value");
    Check(GameServer.QueueBlingGoldUpdate(conn, 10, WriteSync), "Second collection failed");
    conn.RuntimeInstanceKey = "town";
    Check(conn.MessageQueue.DequeueAll().Count == 0 && writes == 1, "Gold update crossed a room boundary");
}

static void ModifierDuringCombat()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "hall", Avatar = new DungeonRunners.Data.GCObject { Id = 996 },
        ModifiersId = 1025
    };
    var effect = new CombatRuntime.PlayerModifierNetworkEvent
    {
        Add = true, GCType = "Demo", ModifierId = 7, Level = 1, PowerLevel = 2, DurationTicks = 60
    };
    uint hp = 188730;
    int writes = 0;
    bool Schedule(byte subtype) => GameServer.QueuePlayerModifierUpdate(conn, 1025, effect, () =>
    {
        writes++;
        return new ResolvedEntitySynchInfo(EntitySynchInfoPayload.FromHP(hp), 996, 1025, subtype, "test", "modifier");
    });
    Check(Schedule(0), "Modifier add rejected");
    effect.Add = false;
    effect.DurationTicks = 0;
    Check(Schedule(1) && writes == 0, "Modifier sampled HP before the outgoing frame");
    hp += 3 * 630;
    hp -= 11545;
    var messages = conn.MessageQueue.DequeueAll().ToArray();
    byte[] add = [0x35, 1, 4, 0, 0xff, .."Demo"u8, 0, 7, 0, 0, 0, 1, 2, 0, 0, 0, 60, 0, 0, 0, 0, 2, ..BitConverter.GetBytes(hp)];
    byte[] remove = [0x35, 1, 4, 1, 7, 0, 0, 0, 2, ..BitConverter.GetBytes(hp)];
    Check(writes == 2 && messages.Length == 2 && messages[0].SequenceEqual(add) && messages[1].SequenceEqual(remove),
        "Modifier order, duration or HP changed during simultaneous damage and regeneration");
    Check(Schedule(1), "Modifier removal rejected");
    conn.RuntimeInstanceKey = "town";
    Check(conn.MessageQueue.DequeueAll().Count == 0 && writes == 2, "Modifier crossed the portal");
}

static void ExperienceDuringRegeneration()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, IsConnected = true, RuntimeInstanceKey = "hall",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1639 }
    };
    Registry(server).Add(conn);
    var player = server.GetPlayerState("1");
    player.AvatarHP = 308795;
    server.SendAdminXPUpdate(conn, 100, 15);
    player.AvatarHP = 309982;
    byte[] message = conn.MessageQueue.DequeueAll().Single();
    byte[] grant = [0x03, 0x67, 0x06, 0x0F, 0, 1, 0, 0, 15, 2];
    Check(message.Length == grant.Length + 4 && message.AsSpan().StartsWith(grant)
        && BitConverter.ToUInt32(message, grant.Length) == player.AvatarHP,
        "An XP grant emitted stale HP or changed its payload");
    server.SendAdminXPUpdate(conn, 100, 15);
    conn.RuntimeInstanceKey = "town";
    Check(conn.MessageQueue.DequeueAll().Count == 0, "An XP notification crossed an instance change");
    server.SendAdminXPUpdate(conn, 100, 15);
    conn.Avatar = new DungeonRunners.Data.GCObject { Id = 1640 };
    Check(conn.MessageQueue.DequeueAll().Count == 0, "An XP notification crossed an avatar change");
}

static void QuestRewardDuringRegeneration()
{
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "hall",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1354 }, UnitContainerId = 1373, ModifiersId = 1383
    };
    uint hp = 172301;
    int writes = 0;
    bool WriteSync(RRConnection owner, DungeonRunners.Utilities.LEWriter writer)
    {
        writes++;
        writer.WriteByte(2);
        writer.WriteUInt32(hp);
        return true;
    }
    byte[] gold = [0x20, 0xee, 2, 0, 0, 0, 0, 0, 0, 0, 1];
    byte[] modifier = [0x00, 0xff, 0x71];
    byte[] stack = [0x22, 3, 0, 0, 0, 5];
    Check(GameServer.QueueSynchronizedComponentUpdate(conn, 1373, gold, WriteSync)
        && GameServer.QueueSynchronizedComponentUpdate(conn, 1383, modifier, WriteSync)
        && GameServer.QueueSynchronizedComponentUpdate(conn, 1373, stack, WriteSync)
        && writes == 0, "Quest reward captured HP during turn-in");
    hp += 119;
    var messages = conn.MessageQueue.DequeueAll().ToArray();
    byte[] Expected(ushort id, byte[] payload) => [0x35, ..BitConverter.GetBytes(id), ..payload, 2, ..BitConverter.GetBytes(hp)];
    Check(writes == 3 && messages.Length == 3 && messages[0].SequenceEqual(Expected(1373, gold))
        && messages[1].SequenceEqual(Expected(1383, modifier)) && messages[2].SequenceEqual(Expected(1373, stack)),
        "Committed rewards changed order or used an earlier regeneration tick");
    Check(GameServer.QueueSynchronizedComponentUpdate(conn, 1373, gold, WriteSync), "Next reward rejected");
    conn.Avatar = new DungeonRunners.Data.GCObject { Id = 1355 };
    Check(conn.MessageQueue.DequeueAll().Count == 0 && writes == 3, "Reward crossed an avatar change");
}

static void FacingAfterChestDespawn()
{
    var server = new GameServer();
    var owner = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, IsConnected = true, CurrentZoneName = "dungeon00_level02",
        InstanceId = 12, RuntimeInstanceKey = "dungeon00_level02_inst12",
        Avatar = new DungeonRunners.Data.GCObject { Id = 920 }, UnitBehaviorId = 951,
        OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, UnitFollowClientClientControlEnabled = true,
        PlayerPosFixedX = 57605, PlayerPosFixedY = -75500, PlayerHeadingFixed = 342 << 8,
        HasOwnerAckFollowClientPosition = true, OwnerAckFollowClientPosFixedX = 57605,
        OwnerAckFollowClientPosFixedY = -75500, OwnerAckFollowClientHeadingFixed = 342 << 8
    };
    Registry(server).Add(owner);
    server.GetPlayerState("1").AvatarHP = 175292;
    var chest = new WorldEntityData { GCType = "terrain.misc.interactives.chest", PosFixedX = 60160, PosFixedY = -71680 };
    PlayerSkillCatalog.CommitChestPackets(server, owner, 951, 954, 0, 64, chest, false);
    // The entity can disappear before the queued activation reaches the simulation.
    chest.PosFixedX = 49920;
    var messages = owner.MessageQueue.DequeueAll();
    Check(messages.Count == 2 && messages.Any(m => m.Length >= 9 && m[0] == 0x35 && m[5] == 6),
        "Expected one activation and one interaction");
    QueueInputs(server, owner, messages, 10568, 1);
    ApplyInputs(server, 10568);
    Check(owner.OwnerAckFollowClientHeadingFixed == (326 << 8)
        && owner.UnitFollowClientHeadingFixed == (326 << 8)
        && owner.UnitFollowClientPosFixedX == 57605 && owner.UnitFollowClientPosFixedY == -75500,
        $"Opening a chest left the wrong starting angle for the next approach ({owner.OwnerAckFollowClientHeadingFixed >> 8})");
}

static void FullInventoryPickupFacing()
{
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1275 }, UnitBehaviorId = 1306,
        OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, UnitFollowClientClientControlEnabled = true,
        PlayerPosFixedX = 61353, PlayerPosFixedY = 143390, PlayerHeadingFixed = 51 << 8
    };
    var server = new GameServer();
    Registry(server).Add(conn);
    int writes = 0;
    bool WriteSync(RRConnection owner, DungeonRunners.Utilities.LEWriter writer)
    {
        writes++;
        writer.WriteByte(2);
        writer.WriteUInt32(283648);
        return true;
    }
    Check(server.QueueFacingActivation(conn, 1306, 49169, 0, 2, 67774, 143216, WriteSync) && writes == 0,
        "Rejected pickup must still queue the activation");
    var messages = conn.MessageQueue.DequeueAll();
    byte[] expected = [0x35, 0x1A, 5, 1, 0, 6, 2, 0x11, 0xC0, 2, ..BitConverter.GetBytes(283648)];
    Check(writes == 1 && messages.Single().SequenceEqual(expected),
        "A full inventory must leave the drop in the world and send one activation");
    QueueInputs(server, conn, messages, 11068, 1);
    ApplyInputs(server, 11068);
    Check(conn.OwnerAckFollowClientHeadingFixed == (268 << 8)
        && conn.UnitFollowClientHeadingFixed == (268 << 8)
        && conn.UnitFollowClientPosFixedX == 61353 && conn.UnitFollowClientPosFixedY == 143390,
        "Rejected pickup did not face the item before the next movement");
}

static void PickupDuringRegeneration()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst2", Avatar = new DungeonRunners.Data.GCObject { Id = 1190 }
    };
    uint hp = 114266;
    int writes = 0;
    bool WriteSync(RRConnection owner, DungeonRunners.Utilities.LEWriter writer)
    {
        writes++;
        writer.WriteByte(2);
        writer.WriteUInt32(hp);
        return true;
    }
    var server = new GameServer();
    bool Pickup(bool activate, byte[] payload) =>
        server.QueuePickupUpdate(conn, 1220, 49166, 0, 4, activate, 1230, 512, 2048, payload, WriteSync);
    Check(Pickup(true, [0x1E, 0x0B, 0x55]) && writes == 0, "Pickup captured HP before regeneration");
    hp += 3 * 84;
    byte[] sync = [2, ..BitConverter.GetBytes(hp)];
    byte[] expected = [
        0x35, 0xC4, 4, 1, 0, 6, 4, 0x0E, 0xC0, ..sync,
        5, 0x0E, 0xC0,
        0x35, 0xCE, 4, 0x29, ..sync,
        0x35, 0xCE, 4, 0x1E, 0x0B, 0x55, ..sync];
    var messages = conn.MessageQueue.DequeueAll();
    Check(writes == 3 && messages.Single().SequenceEqual(expected), "Wrong pickup order or stale HP");
    conn.LoginName = "demo";
    conn.UnitBehaviorId = 1220;
    conn.OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode;
    conn.UnitFollowClientClientControlEnabled = true;
    conn.PlayerPosFixedX = 512;
    conn.PlayerPosFixedY = 4096;
    conn.PlayerHeadingFixed = 355 << 8;
    Registry(server).Add(conn);
    QueueInputs(server, conn, messages, 10736, 1);
    ApplyInputs(server, 10736);
    Check(conn.OwnerAckFollowClientHeadingFixed == (180 << 8)
        && conn.UnitFollowClientHeadingFixed == (180 << 8)
        && conn.UnitFollowClientPosFixedX == 512 && conn.UnitFollowClientPosFixedY == 4096,
        "An in-range pickup must face the vanished item without moving the avatar");
    foreach (byte op in new byte[] { 0x20, 0x22, 0x28 })
    {
        Check(Pickup(false, [op, 1]), "Approach pickup rejected");
        byte[] body = [5, 0x0E, 0xC0, 0x35, 0xCE, 4, op, 1, ..sync];
        Check(conn.MessageQueue.DequeueAll().Single().SequenceEqual(body), "Duplicate activation after approach");
    }
    Check(Pickup(true, [0x20, 1]), "Gold pickup rejected");
    conn.RuntimeInstanceKey = "forest_inst3";
    conn.MessageQueue.DequeueAll();
    Check(writes == 6, "Pickup crossed a zone boundary");
}

static void PortalDuringRegeneration()
{
    var conn = new RRConnection(1, null, null)
    {
        IsSpawned = true, RuntimeInstanceKey = "forest_inst1", Avatar = new DungeonRunners.Data.GCObject { Id = 1137 },
        QuestManagerId = 12, CurrentZoneId = 37, CurrentZoneName = "forest"
    };
    var server = new GameServer();
    uint hp = 109095;
    int writes = 0;
    bool WriteSync(RRConnection owner, DungeonRunners.Utilities.LEWriter writer)
    {
        writes++;
        if (BitConverter.ToUInt16(writer.GetBuffer(), 1) == owner.QuestManagerId)
            return server.WritePlayerEntitySynch(owner, writer);
        writer.WriteByte(2);
        writer.WriteUInt32(hp);
        return true;
    }
    Check(GameServer.QueueTownPortalUpdates(conn, 1154, 3, [0x55], WriteSync) && writes == 0,
        "Town portal sampled HP before the outgoing frame");
    hp += 3 * 75;
    byte[] sync = [2, ..BitConverter.GetBytes(hp)];
    byte[] expected = [
        0x35, 0x82, 4, 0x1F, 3, 0, 0, 0, ..sync,
        0x35, 0x82, 4, 0x1E, 0x0B, 0x55, ..sync,
        0x35, 12, 0, 0x0A, 1, 37, 0, 0, 0, .."forest"u8, 0, 0, 0];
    var messages = conn.MessageQueue.DequeueAll();
    Check(writes == 3 && messages.Count == 1 && messages[0].SequenceEqual(expected),
        "Portal inventory needs current HP, destination needs the non-unit suffix");
    Check(GameServer.QueueTownPortalUpdates(conn, 1154, 3, null, WriteSync), "Single scroll was rejected");
    messages = conn.MessageQueue.DequeueAll();
    Check(writes == 5 && messages.Single().Length == expected.Length - 11, "Final scroll returned an empty stack");
}

static void ObeliskActivation()
{
    const string entity = "world.checkpoints.TutorialCheckpointEntity";
    const string destination = "world.checkpoints.TutorialCheckpoint";
    var conn = new RRConnection(703, null, null);
    string id = conn.ConnId.ToString();
    var quests = QuestManager.Instance;
    quests.InitializePlayer(id, [], [], []);
    var state = quests.GetPlayerState(id);
    var click = new QuestProgress { Type = "activate", Target = entity, Required = 1 };
    state.ActiveQuests.Add(new ActiveQuest { QuestId = "test.obelisk", Objectives = [click] });
    Check(!GameServer.TrySaveCheckpointActivation(conn, entity, destination, _ => false, out _, out _)
        && state.UnlockedCheckpoints.Count == 0 && click.Current == 0, "Failed save left partial obelisk progress");
    quests.UnlockCheckpoint(id, destination);
    int saves = 0;
    bool Save(RRConnection _) { saves++; return true; }
    Check(GameServer.TrySaveCheckpointActivation(conn, entity, destination, Save, out var progress, out bool unlocked)
        && !unlocked && click.Current == 1 && progress.Updates.Count == 1, "Known obelisk did not advance activation");
    Check(GameServer.TrySaveCheckpointActivation(conn, entity, destination, Save, out var repeated, out _)
        && repeated.Updates.Count == 0 && saves == 1, "Repeated click awarded duplicate credit");
    quests.RemovePlayer(id);
}

static void ElevatedAttackCandidate()
{
    PathMap map = PathMap.CreateEmptyFixed("cliff", 0, 40 << 8, 0, 40 << 8);
    var ledge = new PathNode { GridX = 1, GridY = 1 };
    map.SetNodeFixed(ledge, 15 << 8, 15 << 8, 30 << 8);
    Check(map.CanReachPointFixed(15 << 8, 11 << 8, 15 << 8, 16 << 8),
        "Direct movement on a raised tile was lost");
    Check(!map.CanReachPointFixed(15 << 8, 9 << 8, 15 << 8, 16 << 8),
        "An attack candidate outside the map borrowed a high ledge");
    Check(!map.TryCanReachPointFixed(15 << 8, 9 << 8, 15 << 8, 16 << 8, out _),
        "Reachability found a start node across a cliff");
    map.SetNodeFixed(ledge, 15 << 8, 15 << 8, 10 << 8);
    Check(map.CanReachPointFixed(15 << 8, 9 << 8, 15 << 8, 16 << 8),
        "A neighboring tile at the height limit was excluded");
}

static void GnomeFollowHeading()
{
    Check(BlingGnomeLockstepRuntime.TryResolveFollowDirection(null, 0, 0, 6982, -11203, 0, out int heading)
        && heading == 213 << 8, "Southeast follow heading lost fixed-point normalization");
    Check(BlingGnomeLockstepRuntime.TryResolveFollowDirection(null, 0, 0, -8692, -8146, 0, out heading)
        && heading == 134 << 8, "Southwest follow heading lost fixed-point normalization");
    Check(BlingGnomeLockstepRuntime.TryResolveFollowDirection(null, 4, 5, 4, 5, 123 << 8, out heading)
        && heading == 123 << 8, "Overlapping follower must use the owner heading");
}

static void BlockedWaypointRetry()
{
    byte countdown = 0;
    for (int tick = 4219; tick <= 4234; tick++)
    {
        countdown = UnitMover.UpdatePathRetry(countdown, false, out bool retry);
        Check(retry == (tick == 4234), $"Incorrect path request at {tick}");
    }
    Check(countdown == 0, "Retry counter did not finish");
    countdown = UnitMover.UpdatePathRetry(1, true, out bool cancelled);
    Check(!cancelled && countdown == 0, "Reachable waypoint triggered a stale retry");
    countdown = UnitMover.UpdatePathRetry(countdown, false, out bool immediate);
    Check(!immediate && countdown == 15, "Next blocked segment did not get its own interval");
}

static void GnomeWaypointSteering()
{
    bool popped = BlingGnomeLockstepRuntime.StepPathPoint(113792, 173571, 27904, 113920, 172800,
        610, 1457, true, true, false, out int x, out int y, out int heading, out bool moving);
    Check(popped && !moving && x == 113792 && y == 173571 && heading == 34048,
        "Skipping a visible waypoint must preserve its steering direction for this frame");
    popped = BlingGnomeLockstepRuntime.StepPathPoint(111473, 172833, 27392, 111360, 172800,
        610, 1457, true, false, true, out x, out y, out heading, out moving);
    Check(popped && moving && x < 111360 && y < 172800,
        "Reached an intermediate waypoint without applying the remaining step");
    popped = BlingGnomeLockstepRuntime.StepPathPoint(111473, 172833, 27392, 111360, 172800,
        610, 1457, false, false, true, out x, out y, out heading, out moving);
    Check(popped && !moving && x == 111360 && y == 172800, "Overshot the final waypoint");
}

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_loaded")]
static extern ref bool MapsLoaded(PathMapCatalog catalog);

static void GnomePickupRace()
{
    var runtime = typeof(BlingGnomeLockstepRuntime);
    var type = runtime.GetNestedType("State", BindingFlags.NonPublic);
    var state = Activator.CreateInstance(type);
    void Set(string key, object value) => type.GetField(key).SetValue(state, value);
    T Read<T>(string key) => (T)type.GetField(key).GetValue(state);
    Set("Owner", new RRConnection(3, null, null));
    Set("EntityId", 24581u);
    Set("InstanceKey", "pickup_fixture_inst3");
    Set("FixedX", -52115);
    Set("FixedY", -87330);
    Set("FixedZ", 2559);
    Set("HeadingFixed", 61952);
    Set("FollowMoving", true);
    Set("FollowMoverMode", 2);
    Set("RetrieveActive", true);
    Set("RetrieveState", 2);
    Set("RetrieveItemEntityId", (ushort)49201);
    Read<List<(int, int)>>("RetrievePathFixed").Add((-46435, -90354));
    var tick = runtime.GetMethod("TickRetrieve", BindingFlags.NonPublic | BindingFlags.Static);
    var server = new GameServer();
    var maps = PathMapCatalog.Instance;
    bool loaded = MapsLoaded(maps);
    var map = PathMap.CreateEmptyFixed("pickup_fixture_inst3", -220 << 8, -160 << 8, -370 << 8, -310 << 8);
    for (int i = 0; i < 6; i++)
        for (int j = 0; j < 6; j++)
            map.SetNodeFixed(new PathNode { GridX = i, GridY = j, ConnectionFlags = 0xff },
                (-215 + i * 10) << 8, (-365 + j * 10) << 8, 10 << 8);
    maps.RegisterInstancePathMap(map.ZoneName, map);
    try
    {
        MapsLoaded(maps) = true;
        tick.Invoke(null, [server, state, 7643u]);
    }
    finally
    {
        maps.UnregisterInstancePathMap(map.ZoneName);
        MapsLoaded(maps) = loaded;
    }
    Check(Read<bool>("RetrieveActive") && Read<int>("FixedX") == -51646 && Read<int>("FixedY") == -87580,
        $"Ranger pickup stopped the gnome at {Read<int>("FixedX")},{Read<int>("FixedY")}");
    Set("FollowMoving", false);
    tick.Invoke(null, [server, state, 7656u]);
    Check(!Read<bool>("RetrieveActive") && !Read<bool>("RetrieveItemAcquired"),
        "Gnome acquired an item that the player already collected");
}

static void GnomeRetrieveTiming()
{
    var timer = new DungeonRunners.Combat.Behavior.StateMachine();
    const int search = BlingGnomeLockstepRuntime.SearchMessage;
    timer.SendMessageA(search, 30, 30);
    var deliveries = new List<int>();
    for (int tick = 0; tick < 93; tick++)
        timer.DeliverMessages((id, _) =>
        {
            Check(id == search, "Unrelated gnome message");
            deliveries.Add(timer.Clock);
            if (timer.Clock == 31)
                timer.ReplaceRepeatingMessage(search, 15);
            else if (timer.Clock == 61)
                timer.ReplaceRepeatingMessage(search, 30);
        });
    Check(deliveries.SequenceEqual(new[] { 31, 47, 61, 91, 92 }),
        "Rescheduling during a gold pickup discarded the original search repeat");
}

static void TargetDeathDuringCast()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        HasActiveUseTarget = true, ActiveUseTargetId = 99, ActiveUseTargetComponentId = 18, ActiveUseTargetFlags = 100,
        OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode
    };
    SkillDeadlines(server)["1:18:100"] = uint.MaxValue;
    OnKilledTarget(server, conn, "skill");
    Check(conn.HasActiveUseTarget && conn.OwnerUnitBehaviorMoverMode == UnitMover.StoppedMode,
        "Impact released movement before the skill animation completed");
    SkillDeadlines(server)["1:18:100"] = 0;
    OnKilledTarget(server, conn, "skill");
    Check(!conn.HasActiveUseTarget, "Expired skill retained the target");
}

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_activeSkillBusyUntilTick")]
static extern ref Dictionary<string, uint> SkillDeadlines(GameServer server);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReleaseKilledTarget")]
static extern void OnKilledTarget(GameServer server, RRConnection conn, string source);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_droppedItems")]
static extern ref Dictionary<ushort, GameServer.DroppedItemInfo> GroundItems(GameServer server);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SendGoldPileSpawnPacket")]
static extern void QueueGoldSpawn(GameServer server, RRConnection conn, ushort id, GameServer.DroppedItemInfo drop);

static void StationaryMonsterAfterRoomReturn()
{
    var runtime = new CombatRuntime();
    var unit = new Monster
    {
        EntityId = 33240, PosFixedX = 69050, PosFixedY = -71680, PosFixedZ = 2560, HeadingFixed = 12800
    };
    runtime.ResetMonsterClientVisiblePositionFixed(unit, 98170, -51200, "previous action");
    runtime.CommitMonsterClientVisibleSnapshotFixed(unit, 27, 98170, -51200, 2560, -47360, -56320, 0, false);
    foreach (uint viewer in new uint[] { 0, 27, 28 })
    {
        Check(runtime.TryPeekMonsterClientVisibleMoverFixed(unit, viewer, out int x, out int y, out int z,
                out int tx, out int ty, out int heading, out bool moving)
            && (x, y, z) == (unit.PosFixedX, unit.PosFixedY, unit.PosFixedZ)
            && (tx, ty) == (x, y) && !moving && heading == unit.HeadingFixed,
            $"Stationary monster reused an old destination or position for viewer {viewer}");
    }
    Check(!runtime.TryGetMonsterWanderClientVisiblePositionFixed(unit, out int fx, out int fy)
        && (fx, fy) == (unit.PosFixedX, unit.PosFixedY),
        "Active range was measured from the origin for a unit without a wander mover");
}

static void GoldAfterRoomReturn()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null) { RuntimeInstanceKey = "forest_inst1" };
    var other = new RRConnection(2, null, null) { RuntimeInstanceKey = conn.RuntimeInstanceKey };
    var pile = new GameServer.DroppedItemInfo
    {
        Zone = conn.CurrentZoneName, InstanceId = conn.InstanceId, RuntimeInstanceKey = conn.RuntimeInstanceKey,
        GoldAmount = 32, IsGoldDrop = true
    };
    GroundItems(server)[49213] = pile;
    QueueGoldSpawn(server, conn, 49213, pile);
    var roles = new List<ClientEntityMessageRole>();
    var messages = conn.MessageQueue.DequeueAll(int.MaxValue, roles);
    Check(messages.Count == 1 && !server.WasGoldPilePublishedTo(conn, pile), "Gold visible before delivery");
    server.ApplyFlushedRoomSpawns(conn, messages, roles, 100);
    Check(server.WasGoldPilePublishedTo(conn, pile) && !server.WasGoldPilePublishedTo(other, pile),
        "Initial snapshot did not publish gold to its recipient alone");
    conn.AdvanceZoneSourceAddress();
    Check(!server.WasGoldPilePublishedTo(conn, pile), "Gold leaked across visits");
    conn.RuntimeInstanceKey = "forest_inst2";
    server.ApplyFlushedRoomSpawns(conn, messages, null, 200);
    Check(!server.WasGoldPilePublishedTo(conn, pile), "Gold leaked across instances");
    conn.RuntimeInstanceKey = pile.RuntimeInstanceKey;
    server.ApplyFlushedRoomSpawns(conn, messages, null, 300);
    Check(server.WasGoldPilePublishedTo(conn, pile), "Restored gold missing after shared room snapshot");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PrepareTargetInteraction")]
static extern bool PrepareInteraction(GameServer server, RRConnection conn, byte action, ushort component, ushort target);

static void PickupDuringTargetApproach()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest_inst1",
        Avatar = new DungeonRunners.Data.GCObject { Id = 2796 }, UnitBehaviorId = 2821,
        HasActiveUseTarget = true, ActiveUseTargetId = 35558, ActiveUseTargetFlags = 10,
        ActiveUseTargetStartedWeaponUse = false, IsConnected = true, UseTargetMovingMoverStarted = true, ActiveUseTargetComponentId = 2821,
        PlayerPosFixedX = 10410, PlayerPosFixedY = 33898, MovementGeneration = 90,
        OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode, UseTargetMovingActive = true
    };
    Registry(server).Add(conn);
    var drop = new GameServer.DroppedItemInfo
    {
        Zone = conn.CurrentZoneName, InstanceId = conn.InstanceId, RuntimeInstanceKey = conn.RuntimeInstanceKey,
        PosFixedX = 10410 + 4096, PosFixedY = 33898
    };
    GroundItems(server)[49213] = drop;
    Check(PrepareInteraction(server, conn, 6, 2821, 49213) && conn.HasActiveUseTarget,
        "Pickup stopped the approach before its response");
    Check(conn.MessageQueue.DequeueAll().Count == 0,
        "Pickup during approach queued an extra client control reset");
    Check(server.QueueFacingActivation(conn, 2821, 49213, 1, 22, drop.PosFixedX, drop.PosFixedY,
        (_, writer) => { writer.WriteByte(0); return true; }), "Pickup response missing");
    var messages = conn.MessageQueue.DequeueAll();
    QueueInputs(server, conn, messages, 10836, 1);
    Check(conn.HasActiveUseTarget && conn.MovementGeneration == 90, "Approach interrupted before admission");
    ApplyInputs(server, 10836);
    Check(!conn.HasActiveUseTarget, "Admitted pickup left the previous approach active");
    Check(conn.MovementGeneration == 91 && conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode,
        "The replacement pickup must retire exactly one movement generation");
}

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_spawnPhase")]
static extern ref byte SpawnPhase(MonsterBehavior2 behavior);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_scanSub")]
static extern ref int SearchPhase(MonsterBehavior2 behavior);

static void CancelDuringPositionCast()
{
    var conn = new RRConnection(1, null, null) { UsePositionActionMirrored = true, UsePositionActionBusyUntilTick = 4965 };
    Check(!GameServer.CanCancelPositionAction(conn, 4948), "Input release interrupted the active cast");
    Check(GameServer.CanCancelPositionAction(conn, 4964), "Final frame kept movement locked");
    conn.UsePositionWeaponAction = true;
    Check(GameServer.CanCancelPositionAction(conn, 4948), "Weapon release was deferred");
    conn.UsePositionActionMirrored = false;
    Check(!GameServer.CanCancelPositionAction(conn, 4965), "Inactive action was terminated twice");
}

static void SearchMovementDuringTargetedCast()
{
    var runtime = new CombatRuntime();
    var behavior = new MonsterBehavior2 { TopState = 11 };
    SpawnPhase(behavior) = 100;
    var context = DispatchProxy.Create<IMonsterBehaviorContext, LostSearchContext>();
    var unit = new Monster { EntityId = 33186, Behavior = behavior, UnitMoverMovingThisFrame = true };
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.SearchForAttack), "Could not begin approach");
    SearchPhase(behavior) = 0x12;
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.UseTarget), "Could not queue targeted cast");
    Check(runtime.GetMonsterUnitMoverMode(unit) == UnitMover.MoveToPointMode,
        "A later scanner treated an interrupted moving unit as a stationary blocker");
    unit.UnitMoverMovingThisFrame = false;
    Check(runtime.GetMonsterUnitMoverMode(unit) == UnitMover.StoppedMode, "Movement leaked past the handoff");
}

static void RetreatDuringSelfCast()
{
    // A lookout commits the retreat path before queuing its area fear.
    foreach (var next in new[] { MonsterBehavior2.ActionSlot.Use, MonsterBehavior2.ActionSlot.UseTarget })
    {
        var behavior = new MonsterBehavior2 { TopState = 11 };
        SpawnPhase(behavior) = 100;
        var context = DispatchProxy.Create<IMonsterBehaviorContext, LostSearchContext>();
        Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.SearchForAttack), "Could not begin search");
        SearchPhase(behavior) = 0x13; // RetreatMove
        Check(StartLocal(behavior, context, next), "Could not queue skill");
        Check(((LostSearchContext)(object)context).Stopped == (next != MonsterBehavior2.ActionSlot.Use),
            "Only a self cast should preserve the retreat path when replacing search");
    }
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryResolvePendingSpellTargetAlongSegment")]
static extern bool SpellContact(GameServer server, ref GameServer.PendingSpell pending, int start, int end,
    out CombatTarget hit, out int distance, out bool blocked, out bool expired);

static void EquipmentDefenseRating()
{
    var state = new PlayerState { Strength = 0 };
    var runtime = CombatRuntime.Instance;
    state.AddArmorDefenseRating(211);
    Check(runtime.ResolveAvatarDefenseRating(state, false) == 211, "base equipment defense");
    state.EquipmentStats.TryGetValue("DEFENSE_RATING", out int equipmentDefense);
    state.EquipmentStats["DEFENSE_RATING"] = equipmentDefense + 1;
    int defense = runtime.ResolveAvatarDefenseRating(state, false);
    Check(defense == 212, $"flat ring defense missing, got {defense}");
    const int hitRoll = (int)(0x77964C76u % 25700u);
    Check(hitRoll == 16778 && hitRoll < DamageResolver.ResolveHitThreshold(1299, 211, 5, 9)
        && hitRoll >= DamageResolver.ResolveHitThreshold(1299, defense, 5, 9), "Prospector hit boundary");
    state.EquipmentStats["RANGE_DEFENSE_RATING"] = 8;
    state.EquipmentStats["DEFENSE_RATING_MOD"] = 10;
    Check(runtime.ResolveAvatarDefenseRating(state, true) == 242
        && runtime.ResolveAvatarDefenseRating(state, false) == 233, "equipment defense before multiplier");
}

static void FireBoltOverlappingTargets()
{
    const string zone = "dungeon01_level01", room = "dungeon01_level01_inst908";
    var server = new GameServer();
    var runtime = CombatRuntime.Instance;
    Monster Add(uint id, int x, int y, int z, int radius)
    {
        var unit = new Monster
        {
            EntityId = id, InstanceKey = room, ZoneName = zone, IsAlive = true, FactionID = 1,
            CurrentHPWire = 71168, MaxHPWire = 71168, PosFixedX = x, PosFixedY = y, PosFixedZ = z,
            CollisionRadiusF32 = radius, BoundingBoxRadiusXYF32 = radius
        };
        Monsters(runtime).Add(id, unit);
        RegisterEntityOrder(runtime, id, 0);
        return unit;
    }
    var prospector = Add(34045, 51162, 137223, -2335, 1280);
    var blade = Add(34051, 48245, 134418, -1471, 1792);
    try
    {
        var shot = new GameServer.PendingSpell
        {
            Conn = new RRConnection(4, null, null) { CurrentZoneName = zone, RuntimeInstanceKey = room, PlayerPosFixedZ = -1992 },
            Spell = new SpellData { DisplayName = "Fire Bolt" }, InstanceKey = room,
            StartFixedX = 47723, StartFixedY = 138203, ProjectileGeometryInitialized = true,
            CurrentFixedX = 48797, CurrentFixedY = 136736, CurrentFixedZ = 1080,
            VelocityFixedX = 1306, VelocityFixedY = -1093, ProjectileSizeF32 = 2048, MaxDistanceF32 = 51200
        };
        void Expect(GameServer.PendingSpell pending, Monster expected)
        {
            Check(SpellContact(server, ref pending, 1280, 2986, out var hit, out int distance,
                out bool blocked, out bool expired) && hit?.Monster == expected && !blocked && !expired && distance == 2986,
                $"Expected projectile contact {expected.EntityId}, got {hit?.EntityId}");
        }
        Expect(shot, blade);
        shot.PiercedTargets = [blade.EntityId];
        Expect(shot, prospector);
    }
    finally
    {
        foreach (var unit in new[] { prospector, blade })
        {
            Monsters(runtime).Remove(unit.EntityId);
            UnregisterEntityOrder(runtime, unit.EntityId);
        }
    }
}

static void ReturnWithProjectilesInFlight()
{
    const string key = "dungeon01_level02_inst904";
    var runtime = new CombatRuntime();
    var removed = new List<long>();
    runtime.RegisterPlayer(4571, "demo", null, 31232, 225280, 2560, key);
    runtime.RegisterClientSubEntity(ClientSubEntityKind.PlayerWeaponProjectile, 128, key, removed.Add);
    runtime.RegisterClientSubEntity(ClientSubEntityKind.PlayerSpellProjectile, 129, key, removed.Add);
    runtime.RegisterClientSubEntity(ClientSubEntityKind.MonsterProjectile, 130, key, removed.Add);
    runtime.RegisterClientSubEntity(ClientSubEntityKind.PlayerSpellChainProjectile, 131, key, removed.Add);
    runtime.RegisterClientSubEntity(ClientSubEntityKind.MonsterSpellChainProjectile, 132, key, removed.Add);
    runtime.RegisterClientSubEntity(ClientSubEntityKind.PlayerWeaponProjectile, 133, "other", removed.Add);
    runtime.PrepareSoloRoomSnapshot(4571, "other");
    Check(removed.Count == 0, "Invalid room request removed projectiles");
    runtime.PrepareSoloRoomSnapshot(4571, key);
    runtime.PrepareSoloRoomSnapshot(4571, key);
    Check(removed.Order().SequenceEqual(new long[] { 128, 129, 130, 131, 132 }),
        "Stale projectiles can resume after the player returns or were removed twice");
    var remaining = runtime.GetClientSubEntityOrderSnapshot();
    Check(remaining.Count == 1 && remaining[0].LocalId == 133, "Another room lost its projectile");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StartMonsterDamageReaction")]
static extern bool StartStun(CombatRuntime runtime, Monster target, byte actionId, int strength,
    uint sourceId, string source, bool useWeaponPosition, bool hasPosition, int x, int y);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvanceMonsterDamageReaction")]
static extern void TickReaction(CombatRuntime runtime, Monster target, MersenneTwister rng);

static void StunBeforeWargCounterattack()
{
    const string key = "dungeon01_level02_inst906";
    var runtime = new CombatRuntime();
    var room = runtime.GetRoomRuntime(key);
    room.Initialize(123);
    var behavior = new MonsterBehavior2 { TopState = 11 };
    SpawnPhase(behavior) = 100;
    var unit = new Monster
    {
        EntityId = 35844, IsAlive = true, InstanceKey = key, Behavior = behavior,
        PosFixedX = -46489, PosFixedY = 115344
    };
    Monsters(runtime)[unit.EntityId] = unit;
    int calls = room.RoomRng.CallsSinceReseed;
    Check(StartStun(runtime, unit, 0x0C, 0, 0, "test", true, true, -43008, 118784),
        "Stun failed to interrupt the unit");
    for (int tick = 31034; tick <= 31046; tick++)
    {
        TickReaction(runtime, unit, room.RoomRng);
        Check(runtime.IsMonsterDamageReactionActive(unit) == (tick < 31046),
            $"Stun state differs at update {tick}");
    }
    Check(unit.PosFixedX == -46489 && unit.PosFixedY == 115344
        && room.RoomRng.CallsSinceReseed == calls, "Stun moved the unit or consumed a random draw");
}

static void LeaveDuringMonsterRetreat()
{
    const string key = "dungeon01_level01_inst907";
    var runtime = new CombatRuntime();
    runtime.RegisterPlayer(993, "fighter", null, 0, 0, 0, key);
    runtime.RegisterPlayer(2494, "mage", null, 0, 0, 0, "Town");
    var guard = new Monster
    {
        EntityId = 33074, IsAlive = true, InstanceKey = key, State = MonsterState.Chase,
        AggroTriggered = true, PosFixedX = 73009, PosFixedY = 158476, PosFixedZ = 2559
    };
    Monsters(runtime)[guard.EntityId] = guard;
    RegisterEntityOrder(runtime, guard.EntityId, 0);
    runtime.UnregisterPlayer(2494);
    Check(guard.AggroTriggered && guard.State == MonsterState.Chase,
        "An unrelated town departure interrupted the guard returning home");
    guard.TargetId = 993;
    runtime.UnregisterPlayer(993);
    Check(!guard.AggroTriggered && guard.TargetId == 0, "A departed target remained on the guard");
}

static void ReturnDuringTemporaryFear()
{
    const string key = "dungeon01_level02_inst905";
    var runtime = new CombatRuntime();
    var room = runtime.GetRoomRuntime(key);
    room.Initialize(0x873E374D);
    var behavior = new MonsterBehavior2 { TopState = 5 };
    SpawnPhase(behavior) = 100;
    var unit = new Monster
    {
        EntityId = 34170, IsAlive = true, InstanceKey = key, Behavior = behavior,
        IdleAction = "Wander", WanderRangeF32 = 150 << 8, MoveSpeedF32 = 75 << 8,
        PosFixedX = 235008, PosFixedY = 233983, PosFixedZ = 7679,
        CowardiceRemainingTicks = 80, FleeActionActive = true, FleeTurnCountdownTicks = 12
    };
    Monsters(runtime)[unit.EntityId] = unit;
    RegisterEntityOrder(runtime, unit.EntityId, 0);
    runtime.RegisterPlayer(4763, "demo", null, 31232, 225280, 2560, key);
    var context = DispatchProxy.Create<IMonsterBehaviorContext, LostSearchContext>();
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.Flee), "Could not start flee");
    try
    {
        WanderSimulator.Instance.RegisterMonster(unit);
        unit.PosFixedX = 258945;
        unit.PosFixedY = 241046;
        int calls = room.RoomRng.CallsSinceReseed;
        runtime.PrepareSoloRoomSnapshot(4763, "another-room");
        Check(unit.FleeActionActive && unit.CowardiceRemainingTicks == 80, "Changed fear in another room");
        runtime.PrepareSoloRoomSnapshot(4763, key);
        Check(!unit.FleeActionActive && unit.FleeTurnCountdownTicks == 0 && unit.CowardiceRemainingTicks == 0
            && behavior.GetSnapshot().CurrentAction == MonsterBehavior2.ActionSlot.Wander,
            "An absent client missed the flee action but the solo room still simulates it");
        Check(WanderSimulator.Instance.TryGetSnapshot(unit.EntityId, out var idle)
            && idle.FixedX == 258945 && idle.FixedY == 241046, "Solo return sent a stale pre-fear position");
        var generation = behavior.ActionGeneration;
        unit.State = MonsterState.Attacking;
        runtime.PrepareSoloRoomSnapshot(4763, "another-room");
        Check(unit.State == MonsterState.Attacking, "Changed another room's combat state");
        runtime.PrepareSoloRoomSnapshot(4763, key);
        Check(unit.State == MonsterState.Idle, "Stale combat state froze the transmitted wander timer");
        Check(behavior.ActionGeneration == generation && calls == room.RoomRng.CallsSinceReseed,
            "Preparing the idle snapshot consumed randomness or restarted the action");
    }
    finally
    {
        WanderSimulator.Instance.UnregisterEntity(unit.EntityId);
    }
}

static void ReturnAttackSequence()
{
    const string key = "dungeon01_level01_inst903";
    var runtime = new CombatRuntime();
    runtime.RegisterPlayer(2367, "demo", null, 0, 0, 0, key);
    Monster Add(uint id, string room)
    {
        var unit = new Monster { EntityId = id, InstanceKey = room, IsAlive = true, AttackAnimationIndex = 2 };
        Monsters(runtime)[id] = unit;
        RegisterEntityOrder(runtime, id, 0);
        return unit;
    }
    var blade = Add(32994, key);
    var brood = Add(33000, key);
    var pending = Add(33001, key);
    pending.AttackPending = true;
    var other = Add(33002, "other");
    runtime.PrepareSoloRoomSnapshot(2367, key);
    Check(blade.AttackAnimationIndex == 0 && brood.AttackAnimationIndex == 0,
        "Idle monsters retained an animation sequence that the returning client cannot reconstruct");
    Check(pending.AttackAnimationIndex == 2 && other.AttackAnimationIndex == 2,
        "Preparing a solo room changed an active attack or another room");
}

static void ReturnAfterEncounterAlert()
{
    const string key = "dungeon01_level01_inst902";
    var runtime = new CombatRuntime();
    var alerted = new EncounterRuntime();
    var cleared = new EncounterRuntime();
    var other = new EncounterRuntime();
    void Add(uint id, EncounterRuntime encounter, string room)
    {
        encounter.MarkUnitSpawned(id);
        encounter.MarkActive();
        Monsters(runtime)[id] = new Monster { EntityId = id, InstanceKey = room, Encounter = encounter, IsAlive = true };
        RegisterEntityOrder(runtime, id, 0);
    }
    Add(33163, alerted, key);
    Add(33169, alerted, key);
    var abandoned = new EncounterRuntime();
    Add(34685, abandoned, key);
    var survivor = Monsters(runtime)[34685];
    survivor.AggroTriggered = true;
    survivor.AggroSent = true;
    var engaged = new EncounterRuntime();
    Add(34691, engaged, key);
    Monsters(runtime)[34691].TargetId = 3026;
    Monsters(runtime)[34691].AggroTriggered = true;
    Add(33200, cleared, key);
    cleared.MarkUnitDied(33200);
    Monsters(runtime)[33200].IsAlive = false;
    Add(33300, other, "other");
    runtime.RegisterPlayer(3026, "demo", null, 0, 0, 0, key);
    runtime.PrepareSoloRoomSnapshot(3026, key);
    Check(abandoned.StateByte == 1 && abandoned.LiveUnitCount == 1 && !survivor.AggroTriggered && !survivor.AggroSent,
        "An untargeted survivor retained combat perception after the solo player died");
    Check(engaged.StateByte == 2 && Monsters(runtime)[34691].AggroTriggered,
        "The snapshot dropped a monster's current target");
    Check(alerted.StateByte == 1 && alerted.LiveUnitCount == 2, "Old combat alert expanded the returning player's aggro range");
    Check(other.StateByte == 2 && cleared.StateByte == 3 && cleared.LiveUnitCount == 0,
        "An unrelated encounter changed or a cleared encounter reopened");
}

static void WanderAfterPlayerDeath()
{
    var rng = new MersenneTwister(0x911BAD01);
    var context = DispatchProxy.Create<IMonsterBehaviorContext, LostSearchContext>();
    ((LostSearchContext)context).Target = 0;
    var ids = new uint[] { 32802, 32808, 32814, 32820 };
    try
    {
        foreach (var id in ids)
        {
            var behavior = new MonsterBehavior2 { TopState = 5 };
            SpawnPhase(behavior) = 100;
            var monster = new Monster
            {
                EntityId = id, IsAlive = true, Behavior = behavior, State = MonsterState.Combat,
                AggroTriggered = true, IdleAction = "Wander", WanderRangeF32 = 150 << 8,
                MoveSpeedF32 = 75 << 8, EncounterGroupKey = "forest"
            };
            Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.Wander), "Wander did not start");
            CombatRuntime.RegisterPendingWander(monster);
            WanderSimulator.Instance.TickEntity(id, rng, rng);
            Check(!monster.AggroTriggered && monster.State == MonsterState.Idle,
                "The old combat state blocked the new wander action");
        }
        Check(rng.CallsSinceReseed == 0, "Early wander draw during setup");
        foreach (var id in ids) WanderSimulator.Instance.TickEntity(id, rng, rng);
        Check(rng.CallsSinceReseed == ids.Length, "Each survivor starts its idle timer exactly once");
        foreach (var id in ids) WanderSimulator.Instance.TickEntity(id, rng, rng);
        Check(rng.CallsSinceReseed == ids.Length, "Idle timer restarted");
    }
    finally
    {
        foreach (var id in ids) WanderSimulator.Instance.UnregisterEntity(id);
    }
}

static void ReturnAfterInterruptedSearch()
{
    const string key = "dungeon01_level01_inst900";
    var runtime = new CombatRuntime();
    var room = runtime.GetRoomRuntime(key);
    room.Initialize(0x3505F92D);
    var behavior = new MonsterBehavior2 { TopState = 11 };
    SpawnPhase(behavior) = 100; // The retained monster already finished its spawn animation.
    var monster = new Monster
    {
        EntityId = 33021, IsAlive = true, InstanceKey = key, Behavior = behavior,
        IdleAction = "Wander", WanderRangeF32 = 150 << 8, MoveSpeedF32 = 75 << 8
    };
    Monsters(runtime)[monster.EntityId] = monster;
    RegisterEntityOrder(runtime, monster.EntityId, 0);
    runtime.RegisterPlayer(1626, "demo", null, 31232, 225280, 2560, key);
    var context = DispatchProxy.Create<IMonsterBehaviorContext, LostSearchContext>();
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.SearchForAttack), "Search was not active");
    try
    {
        int calls = room.RoomRng.CallsSinceReseed;
        runtime.PrepareSoloRoomSnapshot(1626, "another-room");
        Check(behavior.CurrentAction == MonsterBehavior2.ActionSlot.SearchForAttack, "Changed a different room");
        runtime.PrepareSoloRoomSnapshot(1626, key);
        Check(behavior.IsIdleState && behavior.CurrentAction == MonsterBehavior2.ActionSlot.Wander
            && WanderSimulator.Instance.IsRegisteredEntity(monster.EntityId), "Missing idle action in the returning player's snapshot");
        byte generation = behavior.ActionGeneration;
        runtime.PrepareSoloRoomSnapshot(1626, key);
        Check(behavior.ActionGeneration == generation && calls == room.RoomRng.CallsSinceReseed,
            "Repeated snapshot restarted a timer or advanced the random stream");
    }
    finally
    {
        WanderSimulator.Instance.UnregisterEntity(monster.EntityId);
    }
}

static void ReturnBeforeMonsterCharge()
{
    const string room = "dungeon01_level01_inst2147483654";
    var runtime = new CombatRuntime();
    var champion = new Monster { EntityId = 34111, InstanceKey = room };
    Monsters(runtime)[champion.EntityId] = champion;
    RegisterEntityOrder(runtime, champion.EntityId, 0);
    runtime.RegisterPlayer(2239, "demo", null, 24979, 149926, 2559, room);
    runtime.RegisterBlingGnomeEntity(24599, 23229);
    runtime.PrepareSoloRoomSnapshot(2239, "another-room");
    Check(runtime.GetEntityUpdateOrderSnapshot(23228).SequenceEqual(new uint[] { 34111, 2239 }),
        "Another room changed the charge order");
    runtime.PrepareSoloRoomSnapshot(2239, room);
    runtime.PrepareSoloRoomSnapshot(2239, room);
    Check(runtime.GetEntityUpdateOrderSnapshot(23228).SequenceEqual(new uint[] { 2239, 34111 })
        && runtime.GetEntityUpdateOrderSnapshot(23229).SequenceEqual(new uint[] { 2239, 34111, 24599 }),
        "A retained champion read last tick's mover on re-entry or admitted a companion early");
}

static void PickupAfterKillingBlow()
{
    var server = new GameServer();
    var conn = new RRConnection(2, null, null)
    {
        LoginName = "demo", IsSpawned = true, IsConnected = true, RuntimeInstanceKey = "forest",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1069 }, UnitBehaviorId = 1096,
        HasActiveUseTarget = true, ActiveUseTargetId = 32922, ActiveUseTargetFlags = 10,
        ActiveUseTargetStartedWeaponUse = true, ActiveUseTargetComponentId = 1096,
        PlayerPosFixedX = 55350, PlayerPosFixedY = 250522, MovementGeneration = 8,
        UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode,
        UseTargetMovingActive = true, UseTargetMovingFixedX = 55350, UseTargetMovingFixedY = 250522
    };
    Registry(server).Add(conn);
    Check(server.QueuePickupUpdate(conn, 1096, 49154, 0, 10, true, 0, 61598, 253439, [],
        (_, writer) => { writer.WriteByte(0); return true; }), "Pickup failed");
    QueueInputs(server, conn, conn.MessageQueue.DequeueAll(), 1752, 1);
    ApplyInputs(server, 1752);
    Check(conn.MovementGeneration == 8 && conn.HasActiveUseTarget, "Pickup interrupted the finishing hit");
    conn.ActiveUseTargetWeaponReleasePending = true;
    AdvanceTargetSlot(server, 1069, 1763);
    AdvanceTargetSlot(server, 1069, 1764);
    Check(conn.MovementGeneration == 9 && conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode,
        $"Movement after pickup expected generation 9, got {conn.MovementGeneration}");
}

static void PickupDuringWeaponRecovery()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest_inst1",
        Avatar = new DungeonRunners.Data.GCObject { Id = 2796 }, UnitBehaviorId = 2821,
        HasActiveUseTarget = true, ActiveUseTargetId = 35558, ActiveUseTargetFlags = 10,
        ActiveUseTargetStartedWeaponUse = true, ActiveUseTargetComponentId = 2821,
        PlayerPosFixedX = 10410, PlayerPosFixedY = 33898, MovementGeneration = 19,
        OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode, UseTargetMovingActive = true
    };
    Registry(server).Add(conn);
    var drop = new GameServer.DroppedItemInfo
    {
        Zone = conn.CurrentZoneName, InstanceId = conn.InstanceId, RuntimeInstanceKey = conn.RuntimeInstanceKey,
        PosFixedX = 10410 + 4096, PosFixedY = 33898
    };
    GroundItems(server)[49213] = drop;
    Check(PrepareInteraction(server, conn, 6, 2821, 49213) && conn.HasActiveUseTarget
        && conn.ActiveUseTargetStartedWeaponUse && conn.UseTargetMovingActive,
        "An in-range pickup interrupted the active strike");
    byte[] pickup = [0x35, 0x05, 0x0b, 1, 1, 6, 22, 0x3d, 0xc0, 2, 0, 0, 0, 0, 5, 0x3d, 0xc0];
    QueueInputs(server, conn, [pickup], 33748, 1);
    ApplyInputs(server, 33748);
    Check(conn.MovementGeneration == 19 && conn.HasActiveUseTarget,
        "Pickup response reset the mover before weapon release");
    drop.PosFixedX += 20000;
    Check(!PrepareInteraction(server, conn, 6, 2821, 49213) && !conn.HasActiveUseTarget,
        "A distant drop must still start a separate approach");
}

static void PickupAndConversionMovement()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest_inst1",
        Avatar = new DungeonRunners.Data.GCObject { Id = 121 }, UnitBehaviorId = 0x38f,
        UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode,
        MovementGeneration = 14
    };
    Registry(server).Add(conn);
    byte[] first = [0x35, 0x8f, 3, 1, 0, 6, 1, 9, 0xc0, 2, 0, 0, 0, 0, 5, 9, 0xc0];
    byte[] second = [0x35, 0x8f, 3, 1, 0, 6, 2, 10, 0xc0, 2, 0, 0, 0, 0, 5, 10, 0xc0];
    QueueInputs(server, conn, [first, second], 22, 1);
    ApplyInputs(server, 21);
    Check(conn.MovementGeneration == 14, "Pickup applied before its packet");
    ApplyInputs(server, 22);
    Check(conn.MovementGeneration == 16 && conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode,
        "Each immediate pickup must stop and return movement control");
    StopForCast(server, conn);
    StopForCast(server, conn);
    Check(conn.MovementGeneration == 17 && conn.OwnerUnitBehaviorMoverMode == UnitMover.StoppedMode,
        "A skill in range stops movement once");
    QueueInputs(server, conn, [first], 26, 2);
    conn.RuntimeInstanceKey = "forest_inst2";
    conn.OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode;
    ApplyInputs(server, 26);
    Check(conn.MovementGeneration == 17, "Old-room activation changed current movement");
}

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_connections")]
static extern ref ConnectionRegistry Registry(GameServer server);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "QueuePendingClientActionInputBatch")]
static extern void QueueInputs(GameServer server, RRConnection conn, IReadOnlyList<byte[]> messages, uint tick, uint serial);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyPendingClientActionInputBatches")]
static extern void ApplyInputs(GameServer server, uint tick);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pendingSummonInitializations")]
static extern ref HashSet<uint> PendingSummons(CombatRuntime runtime);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnMonsterDespawned")]
static extern void NotifyMonsterDespawned(GameServer server, Monster monster);

static void SummonsFollowTheirFlushedBatch()
{
    var runtime = CombatRuntime.Instance;
    var server = new GameServer();
    var owner = new RRConnection(1, null, null);
    var viewer = new RRConnection(2, null, null);
    const uint first = 0xB101;
    const uint second = 0xB102;
    const uint replaced = 0xB103;

    Monster Prepare(uint id)
    {
        var monster = new Monster { EntityId = id, PlainUnitBehavior = true };
        Monsters(runtime).Add(id, monster);
        PendingSummons(runtime).Add(id);
        return monster;
    }

    void Notify(Monster monster) => NotifyMonsterDespawned(server, monster);
    static byte[] SpawnMessage(uint id) => [0x08, (byte)id, (byte)(id >> 8)];

    runtime.OnMonsterDespawned += Notify;
    try
    {
        Monster a = Prepare(first);
        Monster b = Prepare(second);
        QueueInputs(server, owner, [SpawnMessage(first)], 120, 1);
        QueueInputs(server, owner, [SpawnMessage(second)], 120, 1);
        QueueInputs(server, viewer, [SpawnMessage(first)], 120, 1);

        ApplyInputs(server, 119);
        Check(runtime.IsSummonInitializationPending(first) && runtime.IsSummonInitializationPending(second),
            "A summon initialized before its spawn batch");
        ApplyInputs(server, 120);
        Check(!runtime.IsSummonInitializationPending(first) && !runtime.IsSummonInitializationPending(second)
            && a.EntityUpdateAdmissionTick == 120 && b.EntityUpdateAdmissionTick == 120,
            "Two summons at the same message index in separate batches did not both initialize");
        Check(runtime.GetEntityOrderSnapshot().Where(id => id == first || id == second).SequenceEqual(new[] { first, second }),
            "A second viewer changed the summons' admission order");

        Prepare(replaced);
        QueueInputs(server, owner, [SpawnMessage(replaced)], 121, 2);
        runtime.DespawnMonster(replaced, destroyRoomOwnedSubEntities: true);
        Monster replacement = Prepare(replaced);
        QueueInputs(server, owner, [SpawnMessage(replaced)], 122, 3);
        ApplyInputs(server, 121);
        Check(runtime.IsSummonInitializationPending(replaced) && replacement.EntityUpdateAdmissionTick == 0,
            "An old batch initialized a replacement that reused the same entity ID");
        ApplyInputs(server, 122);
        Check(!runtime.IsSummonInitializationPending(replaced) && replacement.EntityUpdateAdmissionTick == 122,
            "The replacement missed initialization from its own batch");
    }
    finally
    {
        runtime.OnMonsterDespawned -= Notify;
        runtime.DespawnMonster(first, destroyRoomOwnedSubEntities: true);
        runtime.DespawnMonster(second, destroyRoomOwnedSubEntities: true);
        runtime.DespawnMonster(replaced, destroyRoomOwnedSubEntities: true);
    }
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StopLogicalFollowClientForUseTarget")]
static extern void StopForCast(GameServer server, RRConnection conn);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvanceActionMirroredMoveToPoint")]
static extern bool AdvanceApproach(GameServer server, RRConnection conn, PathMap map, int speed,
    int arrival, bool sendMovement);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "EndFailedTargetApproach")]
static extern void EndApproach(GameServer server, RRConnection conn, string reason);

static void ChaseBeforeUpdate()
{
    var conn = new RRConnection(1, null, null)
    {
        UseTargetMovingMoverActive = true, UseTargetMovingMoverStarted = true,
        UseTargetMovingPathRequestId = 11, UseTargetMovingPathRequestTick = 9088,
        UseTargetMovingBeforeUpdateTick = 9088
    };
    for (uint tick = 9088; tick <= 9117; tick++)
    {
        Check(GameServer.AdvanceTargetRetargetTimer(conn, tick) == (tick == 9102 || tick == 9117),
            $"Direct chase refreshed at the wrong time at tick {tick}");
        conn.UseTargetMovingPathRequestId = -1;
    }
}

static void ChaseMovingBoss()
{
    var server = new GameServer();
    var map = PathMap.CreateEmptyFixed("lair", 300 << 8, 400 << 8, -1200 << 8, -1100 << 8);
    map.SetNodeFixed(new PathNode { GridX = 6, GridY = 2 }, 365 << 8, -1175 << 8, 40 << 8);
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, HasActiveUseTarget = true, ActiveUseTargetFlags = 10,
        UseTargetMovingActive = true, UseTargetMovingActionMirrored = true, UseTargetMovingMoverStarted = true,
        UseTargetMovingHasFixedState = true, UseTargetMovingMoverActive = true, UseTargetMovingHeadingFixed = 2048,
        UseTargetMovingPathRequestTick = 17919, UseTargetMovingPathRequestId = 94,
        UseTargetMovingFixedX = 93779, UseTargetMovingFixedY = -300511, UseTargetMovingFixedZ = 10239,
        OwnerUnitBehaviorMoverMode = UnitMover.MoveToPointMode, UnitFollowClientMoverMode = UnitMover.MoveToPointMode
    };
    conn.UseTargetMovingPathFixed.Add((93732, -300195));
    for (uint tick = 17919; tick <= 17933; tick++)
    {
        Check(!GameServer.AdvanceTargetRetargetTimer(conn, tick), $"Replaced the chase before arrival at tick {tick}");
        conn.UseTargetMovingPathRequestId = -1;
    }
    Check(AdvanceApproach(server, conn, map, 486, 600, false) && !conn.UseTargetMovingMoverActive
        && conn.UseTargetMovingFixedX == 93732 && conn.UseTargetMovingFixedY == -300196,
        $"Missed final chase step at {conn.UseTargetMovingFixedX},{conn.UseTargetMovingFixedY}");
    Check(GameServer.AdvanceTargetRetargetTimer(conn, 17934) && conn.UseTargetMovingRetargetCountdown == 15,
        "Expired chase skipped the moving target check");
    conn.UseTargetMovingMoverActive = true;
    for (uint tick = 17935; tick <= 17949; tick++)
        Check(GameServer.AdvanceTargetRetargetTimer(conn, tick) == (tick == 17949), "Follow-up cadence changed");
}

[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ClearUseTargetMovingPath")]
static extern void ClearApproachPath(GameServer server, RRConnection conn);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "BuildUseTargetMovingPath")]
static extern bool RebuildApproachPath(GameServer server, RRConnection conn, PathMap map, int x, int y);

static void TurningAfterRetarget()
{
    var server = new GameServer();
    var map = PathMap.CreateEmptyFixed("algernon", 340 << 8, 440 << 8, 440 << 8, 540 << 8);
    for (int i = 0; i < 10; i++)
        for (int j = 0; j < 10; j++)
            map.SetNodeFixed(new PathNode { GridX = i, GridY = j, ConnectionFlags = 0xff },
                (345 + i * 10) << 8, (445 + j * 10) << 8, 10 << 8);
    var conn = new RRConnection(5, null, null)
    {
        LoginName = "demo", IsSpawned = true, HasActiveUseTarget = true, ActiveUseTargetFlags = 10,
        UseTargetMovingActive = true, UseTargetMovingActionMirrored = true,
        UseTargetMovingHasFixedState = true, UseTargetMovingMoverActive = true,
        UseTargetMovingHeadingFixed = 37632, UseTargetMovingMoverMovingThisFrame = true,
        UseTargetMovingFixedX = 102853, UseTargetMovingFixedY = 126456, UseTargetMovingFixedZ = 2559,
        OwnerUnitBehaviorMoverMode = UnitMover.MoveToPointMode, UnitFollowClientMoverMode = UnitMover.MoveToPointMode
    };
    conn.UseTargetMovingMoverStarted = true;
    conn.RuntimeInstanceKey = "algernon_inst3178";
    conn.UnitFollowClientMovingThisFrame = true;
    conn.OwnerAckFollowClientMovingThisFrame = true;
    conn.ReflectedAvatarMovingThisFrame = true;
    Check(RebuildApproachPath(server, conn, map, 93944, 126506), "Approach path was not queued");
    Check(!conn.UnitFollowClientMovingThisFrame && !conn.OwnerAckFollowClientMovingThisFrame
        && !conn.ReflectedAvatarMovingThisFrame, "A waiting player still redirected pursuing monsters");
    ClearApproachPath(server, conn);
    conn.UseTargetMovingPathFixed.Add((93944, 126506));
    (int X, int Y, int Heading)[] expected = [
        (102853, 126456, 31488), (102371, 126379, 25344), (101881, 126379, 23040)];
    foreach (var step in expected)
    {
        Check(AdvanceApproach(server, conn, map, 490, 600, false), "Retarget approach failed");
        var actual = (conn.UseTargetMovingFixedX, conn.UseTargetMovingFixedY, conn.UseTargetMovingHeadingFixed);
        Check(actual == step, $"Retarget after a sharp turn expected {step}, got {actual}");
    }
}

static void TurningPickupApproach()
{
    var server = new GameServer();
    var map = PathMap.CreateEmptyFixed("forest", -700 << 8, -600 << 8, -200 << 8, -100 << 8);
    for (int i = 0; i < 10; i++)
        for (int j = 0; j < 10; j++)
            map.SetNodeFixed(new PathNode { GridX = i, GridY = j, ConnectionFlags = 0xff }, (-695 + i * 10) << 8, (-195 + j * 10) << 8, 10 << 8);
    var conn = new RRConnection(5, null, null)
    {
        LoginName = "demo", IsSpawned = true, UseTargetMovingActivate = true,
        UseTargetMovingActive = true, UseTargetMovingActionMirrored = true, UseTargetMovingMoverStarted = true,
        UseTargetMovingHasFixedState = true, UseTargetMovingMoverActive = true, UseTargetMovingHeadingFixed = 75776,
        UseTargetMovingFixedX = -167327, UseTargetMovingFixedY = -42958, UseTargetMovingFixedZ = 2559,
        OwnerUnitBehaviorMoverMode = UnitMover.MoveToPointMode, UnitFollowClientMoverMode = UnitMover.MoveToPointMode
    };
    conn.UseTargetMovingPathFixed.Add((-162938, -32727));
    (int X, int Y, int Heading)[] expected = [
        (-167017, -42587, 81920), (-166830, -42142, 86272), (-166643, -41697, 86272),
        (-166456, -41252, 86272), (-166269, -40807, 86272)];
    for (int i = 0; i < expected.Length; i++)
    {
        Check(AdvanceApproach(server, conn, map, 486, 600, false), "Pickup approach failed");
        var actual = (conn.UseTargetMovingFixedX, conn.UseTargetMovingFixedY, conn.UseTargetMovingHeadingFixed);
        Check(actual == expected[i], $"Pickup step {i} changed to {actual}");
    }
}

static void BlockedTargetApproach()
{
    var server = new GameServer();
    var map = PathMap.CreateEmptyFixed("corner", 0, 40 << 8, 0, 40 << 8);
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, HasActiveUseTarget = true, ActiveUseTargetFlags = 10,
        UseTargetMovingActive = true, UseTargetMovingActionMirrored = true,
        UseTargetMovingHasFixedState = true, UseTargetMovingMoverActive = true,
        UseTargetMovingMoverStarted = true, UseTargetMovingFixedX = 5120, UseTargetMovingFixedY = 5120,
        UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.MoveToPointMode,
        UnitFollowClientMoverMode = UnitMover.MoveToPointMode, MovementGeneration = 47
    };
    // A final waypoint can coincide with the current position while the target is behind a wall.
    conn.UseTargetMovingPathFixed.Add((5120, 5120));
    Check(AdvanceApproach(server, conn, map, 486, 600, false) && !conn.UseTargetMovingMoverActive,
        "An exhausted approach path stayed active");
    Check(conn.OwnerUnitBehaviorMoverMode == UnitMover.StoppedMode &&
        conn.UnitFollowClientMoverMode == UnitMover.StoppedMode && !conn.UnitFollowClientMovingThisFrame,
        "Monsters must see a stopped blocker on the last waypoint");
    EndApproach(server, conn, "state2-mover-stopped");
    Check(!conn.HasActiveUseTarget && !conn.UseTargetMovingActive &&
        conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode &&
        conn.UnitFollowClientMoverMode == UnitMover.FollowClientMode && conn.MovementGeneration == 47,
        "A failed melee approach must return movement control without another stop");
    StopForCast(server, conn);
    Check(conn.MovementGeneration == 48, "The next target reused the failed approach generation");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DoActionLocal")]
static extern bool StartLocal(MonsterBehavior2 behavior, IMonsterBehaviorContext context, MonsterBehavior2.ActionSlot action);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TerminateAllActionsLocal")]
static extern void EndLocal(MonsterBehavior2 behavior, IMonsterBehaviorContext context, bool force);

static void InterruptedMonsterApproach()
{
    var context = DispatchProxy.Create<IMonsterBehaviorContext, ApproachContext>();
    var behavior = new MonsterBehavior2();
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.UseTarget) && behavior.UseTargetActive,
        "Expected an active charge approach");
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.SearchForAttack) &&
        behavior.UseTargetActive && behavior.PendingAction == MonsterBehavior2.ActionSlot.SearchForAttack,
        "Ordinary replacement should request a deferred shutdown");
    EndLocal(behavior, context, false);
    Check(!behavior.HasCurrentAction && behavior.PendingAction == MonsterBehavior2.ActionSlot.None &&
        behavior.AlternateAction == MonsterBehavior2.ActionSlot.UseTarget,
        "Threat transition left an unlocked skill active");
    Check(StartLocal(behavior, context, MonsterBehavior2.ActionSlot.AttackTarget2) &&
        behavior.AttackTarget2Active && behavior.PendingAction == MonsterBehavior2.ActionSlot.None,
        "The new attack must start during the same state transition");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvancePlayerUseTargetActionSlot")]
static extern void AdvanceTargetSlot(GameServer server, uint entityId, uint tick);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvanceOwnerAckFollowClientQueue")]
static extern void AdvanceOwnerQueue(GameServer server, uint entityId, uint tick);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvanceUnitFollowClientQueue")]
static extern void AdvanceUnitQueue(GameServer server, uint entityId, uint tick);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateUseTargetActionFacingFromOwnerAck")]
static extern bool FaceCastTarget(GameServer server, RRConnection conn, int x, int y, bool ownsFacing);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StartActiveSkillCooldown")]
static extern ushort StartSkillCooldown(GameServer server, RRConnection conn, ushort component, byte slot,
    SpellData skill, PlayerState state, int level, bool afterSkillsChild);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "WriteClientControlUpdate")]
static extern bool WriteDeathControl(GameServer server, RRConnection conn, DungeonRunners.Utilities.LEWriter writer,
    ushort componentId, bool followClient, string packetName, uint? hpWire);

static void DeathControlPayload()
{
    var server = new GameServer();
    var owner = new RRConnection(1, null, null) { UnitBehaviorId = 1089, RuntimeInstanceKey = "forest" };
    var writer = new DungeonRunners.Utilities.LEWriter();
    Check(WriteDeathControl(server, owner, writer, 1089, false, "PLAYER-DEATH-CONTROL", 0), "Death control dropped");
    Check(writer.ToArray().AsSpan().SequenceEqual(new byte[] { 0x35, 0x41, 0x04, 0x64, 0, 0x02, 0, 0, 0, 0 }),
        "Death control must release control and carry zero HP");
}

static void MonsterSkillReentry()
{
    var monster = new Monster();
    var proc = new ManipulatorData { NativeSkillLevel = 3 };
    var skill = new MonsterActiveSkillRuntime { CooldownTicks = 12000 };
    monster.ActiveSkillInstances.Add(proc, skill);
    byte[] Init(ManipulatorData child)
    {
        var writer = new DungeonRunners.Utilities.LEWriter();
        CombatPackets.WriteMonsterSkillInit(writer, monster, child, 42);
        return writer.ToArray();
    }

    byte[] ready = [42, 0, 0, 0, 3, 0];
    Check(Init(proc).SequenceEqual(ready), "Fresh skill has a cooldown");
    skill.StartCooldown();
    skill.AdvanceCooldown(4707);
    byte[] cooling = [42, 0, 0, 0, 3, 1, 0xdf, 0x2e];
    Check(Init(proc).SequenceEqual(cooling) && Init(proc).SequenceEqual(cooling),
        "Reentry omitted or consumed the champion's remaining cooldown");
    Check(Init(new ManipulatorData { NativeSkillLevel = 3 }).SequenceEqual(ready),
        "Cooldown leaked to a different manipulator");
    skill.CooldownRemainingTicks = 1;
    skill.AdvanceCooldown(4708);
    Check(Init(proc).SequenceEqual(ready), "Expired cooldown changed the next child's offset");
}

static void ActiveSkillZoneCooldown()
{
    var server = new GameServer();
    var owner = new RRConnection(1, null, null) { UnitBehaviorId = 1703 };
    var other = new RRConnection(2, null, null);
    var stomp = new SpellData { SkillId = "skills.generic.Stomp", CooldownF32 = 20 << 8 };
    byte[] Init(RRConnection conn, string skill = "skills.generic.stomp")
    {
        var writer = new DungeonRunners.Utilities.LEWriter();
        server.WriteActiveSkillManipulatorChild(writer, conn, skill, 101, 1);
        return writer.ToArray();
    }
    byte[] ready = Init(owner);
    Check(ready.Length == 11 && ready[^1] == 0, "Ready skill has unexpected init flags");
    Check(StartSkillCooldown(server, owner, (ushort)owner.UnitBehaviorId, 100, stomp, server.GetPlayerState("1"), 1, true) == 600,
        "Expected twenty second cooldown");
    for (int i = 0; i < 433; i++) SimulationClock.Advance();
    owner.UnitBehaviorId = 1740;
    byte[] restored = Init(owner);
    Check(restored.Length == ready.Length + 2 && restored.AsSpan(0, ready.Length - 1).SequenceEqual(ready.AsSpan(0, ready.Length - 1))
        && restored[^3] == 1 && restored[^2] == 168 && restored[^1] == 0, "Cooldown lost on zone entry");
    Check(Init(other).SequenceEqual(ready) && Init(owner, "skills.generic.other")[^1] == 0, "Cooldown leaked to another player or skill");
    Check(Init(owner).SequenceEqual(restored), "Serializing a skill consumed its cooldown");
    for (int i = 0; i < 168; i++) SimulationClock.Advance();
    Check(Init(owner).SequenceEqual(ready), "Expired cooldown retained in zone init");
}

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_players")]
static extern ref Dictionary<uint, CombatPlayer> CombatPlayers(CombatRuntime runtime);

[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_activeCycles")]
static extern ref Dictionary<string, WeaponUseState> WeaponCycles(WeaponUseRuntime runtime);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TickUseTargetMoving")]
static extern void TickTarget(GameServer server, uint entityId, uint tick);

static void WithActiveAttack(ushort hero, ushort target, Action<GameServer, RRConnection, Monster, WeaponUseState> update)
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = hero },
        HasActiveUseTarget = true, ActiveUseTargetId = target, ActiveUseTargetFlags = 10,
        ActiveUseTargetInitUsePassed = true, ActiveUseTargetStartedWeaponUse = true,
        UseTargetMovingActive = true, UseTargetMovingActionMirrored = true, UseTargetMovingUsing = true,
        UseTargetMovingEntityId = target, HasOwnerAckFollowClientPosition = true,
        HasUnitFollowClientPosition = true, UnitFollowClientClientControlEnabled = true,
        OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, UnitFollowClientMoverMode = UnitMover.FollowClientMode
    };
    Registry(server).Add(conn);
    server.GetPlayerState("1").AvatarHP = 283648;
    var monster = new Monster { EntityId = target, AggroTriggered = true };
    var cycle = new WeaponUseState { Monster = monster, Connection = conn, IsActive = true };
    var actors = CombatPlayers(CombatRuntime.Instance);
    var monsters = Monsters(CombatRuntime.Instance);
    var cycles = WeaponCycles(WeaponUseRuntime.Instance);
    Check(!actors.ContainsKey(hero) && !monsters.ContainsKey(target) && !cycles.ContainsKey("1"), "Fixture IDs already in use");
    try
    {
        actors.Add(hero, new CombatPlayer { EntityId = hero });
        monsters.Add(target, monster);
        cycles.Add("1", cycle);
        update(server, conn, monster, cycle);
    }
    finally
    {
        cycles.Remove("1");
        monsters.Remove(target);
        actors.Remove(hero);
    }
}

static void FinalHitFacing()
{
    const ushort hero = 989;
    WithActiveAttack(hero, 33085, (server, conn, monster, cycle) =>
    {
        conn.UnitFollowClientPosFixedX = conn.OwnerAckFollowClientPosFixedX = 116511;
        conn.UnitFollowClientPosFixedY = conn.OwnerAckFollowClientPosFixedY = 65226;
        monster.PosFixedX = 117065;
        monster.PosFixedY = 65549;
        TickTarget(server, hero, 5081);
        Check(conn.OwnerAckFollowClientHeadingFixed == 76800, $"Approach heading {conn.OwnerAckFollowClientHeadingFixed}");
        monster.PosFixedX = 116514;
        monster.PosFixedY = 65230;
        monster.IsAlive = false;
        conn.ActiveUseTargetRemoved = true;
        cycle.TargetDiedDuringCycle = true;
        TickTarget(server, hero, 5082);
        Check(conn.OwnerAckFollowClientHeadingFixed == 0 && conn.UseTargetMovingTargetFixedX == 116514,
            $"Final hit retained stale heading {conn.OwnerAckFollowClientHeadingFixed}");
        cycle.IsActive = false;
        monster.PosFixedX += 1024;
        TickTarget(server, hero, 5083);
        Check(conn.OwnerAckFollowClientHeadingFixed == 0, "Expired attack kept tracking the dead target");
    });
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RegisterEntityOrder")]
static extern void RegisterEntityOrder(CombatRuntime runtime, uint entityId, uint admissionTick);

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UnregisterEntityOrder")]
static extern void UnregisterEntityOrder(CombatRuntime runtime, uint entityId);

static void ContactAcrossFinderCells()
{
    var runtime = new CombatRuntime();
    var state = new PlayerState();
    state.SetMovementSpeed(50 << 8, 118);
    var player = new CombatPlayer
    {
        EntityId = 1416, PlayerState = state, InstanceKey = "forest",
        PosFixedX = 507, PosFixedY = -228328,
        PredictedLocation2DFixedX = 1566, PredictedLocation2DFixedY = -229392
    };
    var rat = new Monster
    {
        EntityId = 33970, InstanceKey = player.InstanceKey, AggroTriggered = true,
        PosFixedX = -769, PosFixedY = -229888, CollisionRadiusF32 = 1280
    };
    CombatPlayers(runtime).Add(player.EntityId, player);
    Monsters(runtime).Add(rat.EntityId, rat);
    RegisterEntityOrder(runtime, rat.EntityId, 0);
    // The circles overlap, but the predicted scan only reaches the cell to the right of x=0.
    runtime.UpdatePlayerUnitMoverTouchingMonsters(player.EntityId, 21744);
    Check(!player.OwnerAckFollowClientTouchingMonsters && player.OwnerAckFollowClientEffectiveSpeedModF32 == 118 << 8,
        $"Out-of-cell contact halved follower speed to {player.OwnerAckFollowClientEffectiveSpeedModF32 >> 8}");

    // Translate both points by the same distance. The cell now contains both centers.
    player.PredictedLocation2DFixedX += 4096;
    rat.PosFixedX += 4096;
    runtime.UpdatePlayerUnitMoverTouchingMonsters(player.EntityId, 21745);
    Check(player.OwnerAckFollowClientTouchingMonsterEntityId == rat.EntityId
        && player.OwnerAckFollowClientEffectiveSpeedModF32 == 59 << 8, "In-cell contact did not slow movement");

    player.PredictedLocation2DFixedY += 4096;
    runtime.UpdatePlayerUnitMoverTouchingMonsters(player.EntityId, 21746);
    Check(!player.OwnerAckFollowClientTouchingMonsters && player.OwnerAckFollowClientTouchingMonsterEntityId == 0,
        "Grid membership alone was treated as a collision");
}

static void MovingWeaponFacing()
{
    const ushort hero = 1453;
    WithActiveAttack(hero, 33714, (server, conn, monster, cycle) =>
    {
        server.GetPlayerState("1").SetMovementSpeed(50 << 8, 118);
        conn.UnitFollowClientPosFixedX = conn.OwnerAckFollowClientPosFixedX = -162459;
        conn.UnitFollowClientPosFixedY = conn.OwnerAckFollowClientPosFixedY = 63099;
        conn.UnitFollowClientHeadingFixed = conn.OwnerAckFollowClientHeadingFixed = 45312;
        monster.PosFixedX = -161281;
        monster.PosFixedY = 67839;
        int[] headings = [88576, 88832, 89088, 89088, 89344, 89344];
        for (int i = 0; i < headings.Length; ++i)
        {
            int steps = Math.Min(5, i + 1);
            int x = -162459 - 26 * steps;
            int y = 63099 - 502 * steps;
            byte moveType = (byte)(i == 5 ? 1 : 0);
            conn.OwnerAckFollowClientMovementSamples.Enqueue((moveType, 45312, x, y, 17760, ++conn.OwnerAckFollowClientReceivedOrdinal));
            conn.UnitFollowClientMovementSamples.Enqueue((moveType, 45312, x, y, 17760, ++conn.UnitFollowClientReceivedOrdinal));
        }
        // The projectile kills the target while the last four steps are still queued.
        for (int i = 0; i < headings.Length; ++i)
        {
            if (i == 2)
            {
                monster.IsAlive = false;
                conn.ActiveUseTargetRemoved = true;
                cycle.TargetDiedDuringCycle = true;
            }
            uint tick = 17760 + (uint)i;
            TickTarget(server, hero, tick);
            AdvanceOwnerQueue(server, hero, tick);
            AdvanceUnitQueue(server, hero, tick);
            Check(conn.UnitFollowClientAppliedOrdinal == (ulong)i + 1 && conn.OwnerAckFollowClientAppliedOrdinal == (ulong)i + 1
                && conn.UnitFollowClientHeadingFixed == headings[i] && conn.OwnerAckFollowClientHeadingFixed == headings[i],
                $"Moving attack at {tick}: unit {conn.UnitFollowClientAppliedOrdinal}/{conn.UnitFollowClientHeadingFixed}, owner {conn.OwnerAckFollowClientAppliedOrdinal}/{conn.OwnerAckFollowClientHeadingFixed}");
        }
        Check(conn.UnitFollowClientPosFixedX == -162589 && conn.UnitFollowClientPosFixedY == 60589,
            "Follower received a stale attack position");
    });
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateUsePositionActionFacing")]
static extern void AdvancePositionCast(GameServer server, uint entityId, uint tick);

static void PositionCastMovement()
{
    const ushort hero = 948;
    const int x = 142107, y = 159881;
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = hero },
        UnitBehaviorId = 979, UsePositionActionMirrored = true, UsePositionActionComponentId = 979,
        UsePositionManipulatorId = 105, UsePositionActionSessionId = 1, UsePositionActionApplyTick = 4164, UsePositionActionBusyUntilTick = 4184,
        UsePositionActionTargetFixedX = 142080, UsePositionActionTargetFixedY = 157440,
        HasOwnerAckFollowClientPosition = true, OwnerAckFollowClientPosFixedX = x, OwnerAckFollowClientPosFixedY = y,
        OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, MovementGeneration = 255,
        UnitFollowClientClientControlEnabled = true, UnitFollowClientFollowingClient = true
    };
    Registry(server).Add(conn);
    server.GetPlayerState("1").SetMovementSpeed(50 << 8, 115);
    AdvancePositionCast(server, hero, 4164);
    Check(conn.UsePositionActionStoppedFollowClient && conn.OwnerUnitBehaviorMoverMode == UnitMover.StoppedMode
        && conn.MovementGeneration == 0, $"Position cast retained movement generation {conn.MovementGeneration}");
    for (uint tick = 4165; tick < 4184; ++tick) AdvancePositionCast(server, hero, tick);
    Check(!conn.UsePositionActionMirrored && conn.MovementGeneration == 0
        && conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode && conn.OwnerAckFollowClientHeadingFixed == 46080,
        $"Position cast did not release its own movement at completion: {conn.OwnerAckFollowClientHeadingFixed}");
    StopForCast(server, conn);
    Check(conn.MovementGeneration == 1, "The next targeted cast must own generation 1");
}

static void MovingPositionCast()
{
    const ushort hero = 948;
    foreach (bool moreInput in new[] { false, true })
    {
        var server = new GameServer();
        var conn = new RRConnection(1, null, null)
        {
            LoginName = "demo", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = hero },
            UnitBehaviorId = 979, UsePositionActionMirrored = true, UsePositionActionComponentId = 979,
            UsePositionManipulatorId = 105, UsePositionActionSessionId = 3, UsePositionActionApplyTick = 2408,
            UsePositionActionBusyUntilTick = 2428, UsePositionActionAdmissionFollowClientRecords = 6,
            UsePositionActionTargetFixedX = 139520, UsePositionActionTargetFixedY = -52480,
            HasOwnerAckFollowClientPosition = true, OwnerAckFollowClientPosFixedX = 142121, OwnerAckFollowClientPosFixedY = -59498,
            HasUnitFollowClientPosition = true, UnitFollowClientPosFixedX = 142121, UnitFollowClientPosFixedY = -59498,
            OwnerAckFollowClientHeadingFixed = 46080, UnitFollowClientHeadingFixed = 46080,
            OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, UnitFollowClientMoverMode = UnitMover.FollowClientMode,
            UnitFollowClientClientControlEnabled = true, UnitFollowClientFollowingClient = true, MovementGeneration = 1
        };
        Registry(server).Add(conn);
        server.GetPlayerState("1").SetMovementSpeed(50 << 8, 115);
        int[] x = [142121, 142126, 142126, 142131, 142131, 142132];
        int[] y = [-59988, -60477, -60967, -61456, -61946, -61946];
        int[] angles = [97280, 96768, 96512, 96512, 96256, 96000];
        for (int i = 0; i < x.Length; ++i)
        {
            byte type = (byte)(i == 0 ? 2 : i == 5 ? 3 : 0);
            conn.OwnerAckFollowClientMovementSamples.Enqueue((type, 46080, x[i], y[i], 2408, ++conn.OwnerAckFollowClientReceivedOrdinal));
            conn.UnitFollowClientMovementSamples.Enqueue((type, 46080, x[i], y[i], 2408, ++conn.UnitFollowClientReceivedOrdinal));
        }
        for (int i = 0; i < x.Length; ++i)
        {
            uint tick = 2408 + (uint)i;
            AdvancePositionCast(server, hero, tick);
            AdvanceOwnerQueue(server, hero, tick);
            AdvanceUnitQueue(server, hero, tick);
            Check(conn.OwnerAckFollowClientHeadingFixed == angles[i] && conn.UnitFollowClientHeadingFixed == angles[i]
                && conn.OwnerAckFollowClientPosFixedX == x[i] && conn.OwnerAckFollowClientPosFixedY == y[i],
                $"Moving position cast at {tick}: {conn.OwnerAckFollowClientHeadingFixed}/{conn.UnitFollowClientHeadingFixed}");
        }
        for (uint tick = 2414; tick < 2427; tick++) AdvancePositionCast(server, hero, tick);
        Check(conn.MovementGeneration == 1 && !conn.UsePositionActionStoppedFollowClient,
            "The empty queue between steps must not stop a moving cast");
        if (moreInput)
            conn.OwnerAckFollowClientMovementSamples.Enqueue((0, 3840, x[5], y[5], 2427, ++conn.OwnerAckFollowClientReceivedOrdinal));
        AdvancePositionCast(server, hero, 2427);
        Check(!conn.UsePositionActionMirrored && conn.MovementGeneration == (moreInput ? 1 : 2)
            && conn.OwnerAckFollowClientMovementSamples.Count == (moreInput ? 1 : 0),
            "Position cast completion did not account for new movement");
    }
}

static void LethalCastFacing()
{
    const ushort hero = 1022, target = 33193, component = 1053;
    const int x = -162553, y = 60168;
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = hero },
        UnitBehaviorId = component, HasActiveUseTarget = true, ActiveUseTargetId = target,
        ActiveUseTargetComponentId = component, ActiveUseTargetFlags = 100, ActiveUseTargetInitUsePassed = true,
        HasOwnerAckFollowClientPosition = true, OwnerAckFollowClientPosFixedX = x, OwnerAckFollowClientPosFixedY = y,
        OwnerAckFollowClientHeadingFixed = 91648, OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode,
        UnitFollowClientClientControlEnabled = true, MovementGeneration = 22
    };
    Registry(server).Add(conn);
    server.GetPlayerState("1").SetMovementSpeed(50 << 8, 115);
    var monsters = Monsters(CombatRuntime.Instance);
    monsters.Add(target, new Monster
    {
        EntityId = target, IsAlive = false, DeathLifecycleActive = true, PosFixedX = -162619, PosFixedY = 66320
    });
    try
    {
        SkillDeadlines(server)["1:1053:100"] = uint.MaxValue;
        OnKilledTarget(server, conn, "skill");
        AdvanceTargetSlot(server, hero, 8585);
        Check(conn.OwnerAckFollowClientHeadingFixed == UnitMover.FullCircleFixed,
            $"Last spell hit left heading {conn.OwnerAckFollowClientHeadingFixed}");
        // After the cast, the first zero-heading sample retries for ten frames.
        conn.HasActiveUseTarget = false;
        conn.OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode;
        conn.OwnerAckFollowClientMovementSamples.Enqueue((0, 0, x, y, 8644, ++conn.OwnerAckFollowClientReceivedOrdinal));
        for (uint tick = 8644; tick <= 8653; tick++) AdvanceOwnerQueue(server, hero, tick);
        Check(conn.MovementGeneration == 23 && conn.OwnerAckFollowClientMovementSamples.Count == 0,
            "The next movement after a lethal spell still uses the previous generation");
    }
    finally
    {
        monsters.Remove(target);
    }
}

static void MovingCastFacing()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = 1058 },
        UnitBehaviorId = 1089, HasActiveUseTarget = true, ActiveUseTargetId = 33382, ActiveUseTargetFlags = 100,
        ActiveUseTargetInitUsePassed = true, UnitFollowClientClientControlEnabled = true,
        OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode, UnitFollowClientMoverMode = UnitMover.FollowClientMode,
        HasUnitFollowClientPosition = true, HasOwnerAckFollowClientPosition = true,
        UnitFollowClientPosFixedX = 71885, UnitFollowClientPosFixedY = -243175,
        OwnerAckFollowClientPosFixedX = 71885, OwnerAckFollowClientPosFixedY = -243175,
        UnitFollowClientHeadingFixed = 22784, OwnerAckFollowClientHeadingFixed = 22784
    };
    Registry(server).Add(conn);
    server.GetPlayerState("1").SetMovementSpeed(50 << 8, 115);
    // The target is behind the moving caster. Old movement records still carry the opposite heading.
    int[] x = [71640, 71395, 71150, 70905, 70905];
    int[] y = [-243169, -243163, -243157, -243151, -243150];
    int[] heading = [68096, 68096, 68352, 68352, 68352];
    for (int i = 0; i < x.Length; ++i)
    {
        byte moveType = (byte)(i == 4 ? 5 : i == 1 ? 6 : 4);
        conn.OwnerAckFollowClientMovementSamples.Enqueue((moveType, 22528, x[i], y[i], 11572, ++conn.OwnerAckFollowClientReceivedOrdinal));
        conn.UnitFollowClientMovementSamples.Enqueue((moveType, 22528, x[i], y[i], 11572, ++conn.UnitFollowClientReceivedOrdinal));
    }
    StopForCast(server, conn);
    for (int i = 0; i < x.Length; ++i)
    {
        Check(FaceCastTarget(server, conn, 74030, -243301, true), "Cannot face the spell target");
        uint tick = 11572 + (uint)i;
        AdvanceOwnerQueue(server, 1058, tick);
        AdvanceUnitQueue(server, 1058, tick);
        Check(conn.OwnerAckFollowClientHeadingFixed == heading[i] && conn.UnitFollowClientHeadingFixed == heading[i]
            && conn.OwnerAckFollowClientAppliedOrdinal == (ulong)i + 1 && conn.UnitFollowClientAppliedOrdinal == (ulong)i + 1,
            $"Cast facing at {tick}: owner {conn.OwnerAckFollowClientHeadingFixed}, unit {conn.UnitFollowClientHeadingFixed}, pending {conn.UnitFollowClientMovementSamples.Count}");
    }
    conn.HasActiveUseTarget = false;
    conn.OwnerAckFollowClientMovementSamples.Enqueue((0, 74496, 70905, -243150, 11640, ++conn.OwnerAckFollowClientReceivedOrdinal));
    conn.UnitFollowClientMovementSamples.Enqueue((0, 74496, 70905, -243150, 11640, ++conn.UnitFollowClientReceivedOrdinal));
    AdvanceOwnerQueue(server, 1058, 11640);
    AdvanceUnitQueue(server, 1058, 11640);
    Check(conn.OwnerAckFollowClientHeadingFixed == 74496 && conn.UnitFollowClientHeadingFixed == 74496
        && conn.OwnerAckFollowClientMovementSamples.Count == 0 && conn.UnitFollowClientMovementSamples.Count == 0,
        "An expired skill must release facing to the next movement record");
}

static void MovingCastCompletion()
{
    foreach (bool alreadyStopped in new[] { false, true })
    {
        var server = new GameServer();
        var conn = new RRConnection(1, null, null)
        {
            LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest",
            Avatar = new DungeonRunners.Data.GCObject { Id = 947 }, UnitBehaviorId = 977, HasActiveUseTarget = true,
            ActiveUseTargetId = 33146, ActiveUseTargetFlags = 100, MovementGeneration = 28,
            UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode
        };
        Registry(server).Add(conn);
        if (!alreadyStopped)
        {
            conn.OwnerAckFollowClientReceivedOrdinal = 1;
            conn.OwnerAckFollowClientMovementSamples.Enqueue((2, 0, -65287, -124160, 2560, 1));
        }
        StopForCast(server, conn);
        Check(conn.MovementGeneration == (alreadyStopped ? 29 : 28), "Incorrect generation at the start of the cast");
        if (!alreadyStopped)
        {
            conn.OwnerAckFollowClientMovementSamples.Dequeue();
            conn.OwnerAckFollowClientAppliedOrdinal = 1;
        }
        AdvanceTargetSlot(server, 947, 4815);
        Check(!conn.HasActiveUseTarget && conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode
            && conn.MovementGeneration == 29 && !conn.PendingClientControlReset && conn.MessageQueue.Count == 0,
            "Skill completion must retire the drained movement generation exactly once");
    }
}

static void WeaponReleaseFacesMovingTarget()
{
    CheckRelease(744, -4373, 195, 190);
    CheckRelease(2994, -2816, 219, 226);

    static void CheckRelease(int dx, int dy, int start, int expected)
    {
        const int x = -135851, y = 142726;
        var server = new GameServer();
        var runtime = CombatRuntime.Instance;
        const ushort target = 33449;
        var moving = new Monster
        {
            EntityId = target, InstanceKey = "forest", IsAlive = true, AggroTriggered = true,
            CurrentHPWire = 256, MaxHPWire = 256, PosFixedX = x + dx, PosFixedY = y + dy
        };
        var conn = new RRConnection(1, null, null)
        {
            LoginName = "demo", IsSpawned = true, IsConnected = true, RuntimeInstanceKey = "forest",
            Avatar = new DungeonRunners.Data.GCObject { Id = 1001 }, UnitBehaviorId = 1316,
            HasActiveUseTarget = true, ActiveUseTargetId = target, ActiveUseTargetFlags = 10,
            // The weapon child clears StartedWeaponUse before it queues the release.
            ActiveUseTargetStartedWeaponUse = false, ActiveUseTargetWeaponReleasePending = true,
            UseTargetMovingActive = true, UseTargetMovingActionMirrored = true, UseTargetMovingUsing = true,
            UseTargetMovingEntityId = target, UseTargetMovingInstanceKey = "forest",
            UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode,
            HasOwnerAckFollowClientPosition = true,
            PlayerPosFixedX = x, PlayerPosFixedY = y,
            OwnerAckFollowClientPosFixedX = x, OwnerAckFollowClientPosFixedY = y,
            OwnerAckFollowClientHeadingFixed = start << 8
        };
        Registry(server).Add(conn);
        Monsters(runtime).Add(target, moving);
        try
        {
            AdvanceTargetSlot(server, 1001, 17046);
            Check(!conn.HasActiveUseTarget && conn.OwnerAckFollowClientHeadingFixed == (expected << 8),
                $"Weapon release left the previous heading {conn.OwnerAckFollowClientHeadingFixed}");
        }
        finally { Monsters(runtime).Remove(target); }
    }
}

static void ActionCompletionPreservesInput()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest",
        Avatar = new DungeonRunners.Data.GCObject { Id = 947 }, UnitBehaviorId = 977, HasActiveUseTarget = true,
        ActiveUseTargetId = 32900, ActiveUseTargetFlags = 10, ActiveUseTargetWeaponReleasePending = true,
        UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode
    };
    Registry(server).Add(conn);
    // A follow-up input can already be in flight, unknown to the server at the end of the swing.
    AdvanceTargetSlot(server, 947, 2175);
    Check(!conn.HasActiveUseTarget && conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode,
        "Weapon completion did not restore movement");
    Check(conn.MessageQueue.Count == 0 && !conn.PendingClientControlReset,
        "Normal weapon completion reset the client while a skill request could be in flight");
}

static void SpellWeaponDamageBlock()
{
    // One shield, identical hit and block draws. Charge continues to the damage draw.
    var rng = new MersenneTwister(0x61EE41A0);
    for (int i = 0; i < 34; ++i) rng.Generate();
    var attack = new WeaponDamageInput
    {
        Rng = rng.Copy(), AttackerLevel = 2, DefenderLevel = 6,
        AttackRating = 240, DefenseRating = 676, BlockChance = 5,
        DamageLevel = 15, DamageMod = 75, WeaponDamageF32 = 256,
        WeaponVolatilityF32 = 128, CritThreshold = 10 << 8, CritDamagePercent = 200
    };
    var melee = DamageResolver.ResolveWeaponDamage(attack);
    Check(melee.IsBlocked && melee.BlockRoll == 4 && melee.DamageWire == 0 && melee.RoomRngAfter == 36,
        "An ordinary shield block must finish after two draws");
    attack.Rng = rng;
    var charge = DamageResolver.ResolveWeaponDamage(attack, isSpellEffect: true);
    Check(charge.BlockRaw == melee.BlockRaw && charge.HitRaw == melee.HitRaw &&
        charge.BlockChance == 0 && !charge.IsBlocked && charge.IsCritical && charge.DamageWire == 5196 &&
        charge.RoomRngAfter == 37 && charge.DamageRaw == 0x33E6AC99 && attack.BlockChance == 5,
        "A weapon spell must consume the block draw, bypass the shield and roll damage");
}

static void MovingTargetAtPathEnd()
{
    var wolf = new Monster { PosFixedX = 101250, PosFixedY = 46233 };
    var mage = new CombatPlayer
    {
        MonsterActionTargetPosFixedX = 93689, MonsterActionTargetPosFixedY = 45303,
        UnitFollowClientMovingThisFrame = true
    };
    Check(CombatRuntime.ShouldRefreshUseTargetPath(wolf, mage),
        "The chase expired on the frame the target moved beyond the old endpoint");
    mage.UnitFollowClientMovingThisFrame = false;
    Check(!CombatRuntime.ShouldRefreshUseTargetPath(wolf, mage), "A stationary target restarted a completed path");
    var ally = new Monster { UnitMoverMovingThisFrame = true, PosFixedX = 93000, PosFixedY = 45000 };
    Check(CombatRuntime.ShouldRefreshUseTargetPath(wolf, ally), "Moving unit target was ignored");
    wolf.UnitMoverPathOwner = 1;
    Check(!CombatRuntime.ShouldRefreshUseTargetPath(wolf, ally), "A refresh replaced an unrelated action");
}

static void CompanionDuringAttack()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "forest",
        Avatar = new DungeonRunners.Data.GCObject { Id = 1023 }, UnitBehaviorId = 1054,
        HasActiveUseTarget = true, ActiveUseTargetId = 33235, ActiveUseTargetFlags = 10,
        OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode, UnitFollowClientClientControlEnabled = true
    };
    Registry(server).Add(conn);
    bool WriteSync(RRConnection owner, DungeonRunners.Utilities.LEWriter writer)
    {
        writer.WriteByte(2);
        writer.WriteUInt32(283648);
        return true;
    }
    Check(server.QueueCompanionActivation(conn, 1054, 24579, 0, 2, WriteSync), "Companion click rejected");
    var messages = conn.MessageQueue.DequeueAll();
    QueueInputs(server, conn, messages, 6808, 1702);
    ApplyInputs(server, 6806);
    Check(conn.HasActiveUseTarget && !conn.HasPendingUseTargetAction && !UnitMover.IsMoving(conn.OwnerUnitBehaviorMoverMode),
        "The player stopped blocking monster positions before the companion action arrived");
    ApplyInputs(server, 6808);
    Check(conn.HasActiveUseTarget && conn.ActiveUseTargetId == 33235 && conn.HasPendingUseTargetAction
        && conn.PendingUseTargetIsActivation && conn.PendingUseTargetActionId == 24579 && conn.PendingUseTargetSessionId == 2
        && !UnitMover.IsMoving(conn.OwnerUnitBehaviorMoverMode),
        "The companion activation must wait for the attack to terminate");
}

static void TargetActionMovementGeneration()
{
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode,
        UnitFollowClientClientControlEnabled = true, OwnerFollowClientRetries = 1,
        OwnerAckFollowClientReceivedOrdinal = 119, OwnerAckFollowClientAppliedOrdinal = 119,
        UnitFollowClientReceivedOrdinal = 119, UnitFollowClientAppliedOrdinal = 113
    };
    // A follow-up skill can hold the observer's queue while the owner finishes a melee swing.
    for (ulong i = 114; i <= 119; i++)
        conn.UnitFollowClientMovementSamples.Enqueue((0, 1792, 11585, -27063, 11168, i));
    StopForCast(server, conn);
    Check(conn.MovementGeneration == 0 && conn.OwnerFollowClientRetries == 0,
        "An observer backlog blocked the owner's FF to 00 transition");
    Check(conn.UnitFollowClientMovementSamples.Count == 0 && conn.UnitFollowClientAppliedOrdinal == 119
        && conn.OwnerUnitBehaviorMoverMode == UnitMover.StoppedMode, "Stale movement survived a target stop");
    StopForCast(server, conn);
    Check(conn.MovementGeneration == 0, "One stop advanced the generation twice");

    conn.OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode;
    conn.OwnerAckFollowClientMovementSamples.Enqueue((2, 0, 11714, -16899, 11236, 120));
    conn.OwnerAckFollowClientReceivedOrdinal = 120;
    StopForCast(server, conn);
    Check(conn.MovementGeneration == 0 && conn.OwnerAckFollowClientMovementSamples.Count == 1
        && conn.OwnerUnitBehaviorMoverMode == UnitMover.FollowClientMode, "Active owner input was cut short");
}

static void PickupAtFullTurn()
{
    const int x = -149797, y = 13126;
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", IsSpawned = true, Avatar = new DungeonRunners.Data.GCObject { Id = 1051 }, UnitBehaviorId = 1081,
        UseTargetMovingHasFixedState = true, UseTargetMovingActive = true, UseTargetMovingActivate = true,
        UseTargetMovingFixedX = x, UseTargetMovingFixedY = y, UseTargetMovingFixedZ = 2559,
        PlayerPosFixedX = x, PlayerPosFixedY = y, HasOwnerAckFollowClientPosition = true,
        OwnerAckFollowClientPosFixedX = x, OwnerAckFollowClientPosFixedY = y,
        UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode,
        MovementGeneration = 87
    };
    Registry(server).Add(conn);
    server.GetPlayerState("1").SetMovementSpeed(50 << 8, 118);
    CompleteActivation(server, conn, -149823, 21590);
    Check(conn.OwnerAckFollowClientHeadingFixed == UnitMover.FullCircleFixed && conn.MovementGeneration == 87,
        $"Pickup facing changed to {conn.OwnerAckFollowClientHeadingFixed}");
    conn.OwnerAckFollowClientMovementSamples.Enqueue((0, 0, x, y, 11288, ++conn.OwnerAckFollowClientReceivedOrdinal));
    for (uint tick = 11288; tick < 11297; tick++)
        AdvanceOwnerQueue(server, 1051, tick);
    Check(conn.OwnerFollowClientRetries == 9 && conn.OwnerAckFollowClientAppliedOrdinal == 0,
        "Zero heading consumed a full-turn sample");
    AdvanceOwnerQueue(server, 1051, 11297);
    Check(conn.MovementGeneration == 88 && conn.OwnerAckFollowClientMovementSamples.Count == 0,
        "Owner movement did not restart after ten retries");
}

static void Movement()
{
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", UseTargetMovingHasFixedState = true, UseTargetMovingActive = true, UseTargetMovingActivate = true,
        UseTargetMovingFixedX = 193198, UseTargetMovingFixedY = 120805,
        UnitFollowClientClientControlEnabled = true, OwnerUnitBehaviorMoverMode = UnitMover.FollowClientMode
    };
    var server = new GameServer();
    CompleteActivation(server, conn, 193198 + 256, 120805);
    Check(conn.MovementGeneration == 0 && !conn.UseTargetMovingActive, "In-range activation must wrap FF to 00");
    var frame = new byte[19];
    new byte[] { 0x35, 0x8f, 3, 0x65, 0, 1 }.CopyTo(frame, 0);
    var moves = MessageQueue.ReadUnitMoverRecordsForSession(frame, 0x38f, conn.MovementGeneration, out int seen, out int stale);
    Check(moves.Count == 1 && seen == 1 && stale == 0, "Fresh movement rejected");
    frame[4] = 255;
    moves = MessageQueue.ReadUnitMoverRecordsForSession(frame, 0x38f, conn.MovementGeneration, out seen, out stale);
    Check(moves.Count == 0 && seen == 1 && stale == 1, "Stale movement accepted");
    conn.UseTargetMovingActive = true;
    conn.UseTargetMovingHasFixedState = true;
    conn.OwnerUnitBehaviorMoverMode = UnitMover.StoppedMode;
    CompleteActivation(server, conn, 193198, 120805);
    Check(conn.MovementGeneration == 0, "Approach already stopped movement");
}

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CompleteInRangeActivationMovement")]
static extern void CompleteActivation(GameServer server, RRConnection conn, int x, int y);

static void RandomSequence()
{
    var rng = new MersenneTwister(0xc2feff18);
    for (int i = 0; i < 413; i++) rng.Generate();
    Check(rng.Generate() == 0x31c584af && rng.CallsSinceReseed == 414, "Random stream");
    var copy = rng.Copy();
    for (int i = 0; i < 1000; i++) Check(rng.Generate() == copy.Generate(), "Random state rollover");
}

static void SoloPortalReturn()
{
    const string floor = "dungeon01_level01";
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", CharSqlId = 5, CurrentZoneName = "Town", HasSavedTownPortal = true,
        TownPortalZoneName = floor, PendingSpawnFixedX = -33280, PendingSpawnFixedY = 221952, PendingSpawnFixedZ = 2559
    };
    uint id = conn.TownPortalInstanceId = SoloInstance(server, conn, floor);
    Check(server.TryResolveSoloPortalMap(conn, floor, id, out string map) && map == $"{floor}_inst{id}",
        "Obelisk used the zone instead of the retained floor map");
    Check(!server.TryResolveSoloPortalMap(conn, "dungeon01_level02", id, out _), "Wrong floor accepted");
    conn.TownPortalInstanceId = id + 1;
    Check(!server.TryResolveSoloPortalMap(conn, floor, id + 1, out _), "Stale instance accepted");
    conn.TownPortalInstanceId = conn.PendingPortalInstanceId = conn.InstanceId = id;
    conn.CurrentZoneName = floor;
    Check(GameServer.TryTakePortalSpawn(conn, out int x, out int y, out int z)
        && (x, y, z) == (-33280, 221952, 2559), "Portal position replaced by procedural entrance");
    Check(!GameServer.TryTakePortalSpawn(conn, out _, out _, out _), "Portal spawn reused");
    conn.PendingPortalInstanceId = id;
    conn.InstanceId++;
    Check(!GameServer.TryTakePortalSpawn(conn, out _, out _, out _), "Coordinates leaked into a different layout");
}

static void StaleSoloWaypoint()
{
    const string floor = "dungeon00_level03_boss";
    var server = new GameServer();
    var conn = new RRConnection(1, null, null)
    {
        LoginName = "demo", CharSqlId = 5, CurrentZoneName = "Town", HasSavedTownPortal = true,
        TownPortalZoneName = floor, TownPortalZoneId = 37, TownPortalPosFixedX = 512,
        QuestManagerId = 12, RuntimeInstanceKey = "Town", IsSpawned = true,
        Avatar = new DungeonRunners.Data.GCObject { Id = 1137 }
    };
    uint active = conn.TownPortalInstanceId = SoloInstance(server, conn, floor);
    Check(!server.ClearStaleSoloWaypoint(conn, _ => throw new Exception("Retained floor cleared")), "Active waypoint lost");
    conn.TownPortalInstanceId = 0;
    Check(!server.ClearStaleSoloWaypoint(conn, _ => throw new Exception("Non-solo waypoint cleared")), "Unrelated waypoint lost");
    conn.TownPortalInstanceId = active + 1;
    Check(!server.ClearStaleSoloWaypoint(conn, _ => false) && conn.HasSavedTownPortal
        && conn.MessageQueue.Count == 0, "Failed save changed the waypoint");
    Check(server.ClearStaleSoloWaypoint(conn, _ => true) && !conn.HasSavedTownPortal
        && conn.TownPortalInstanceId == 0 && conn.TownPortalZoneName == "" && conn.TownPortalPosFixedX == 0,
        "Forgotten room still advertised a waypoint");
    byte[] clear = [0x35, 12, 0, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];
    Check(conn.MessageQueue.DequeueAll().Single().SequenceEqual(clear), "Waypoint clear changed player HP or inventory");
    Check(!server.ClearStaleSoloWaypoint(conn, _ => true), "Duplicate waypoint clear");
}

static void DungeonQuestWaypoint()
{
    var floor = new DungeonMazeSpawner.ProceduralDungeonSnapshot();
    floor.Waypoints.Add(new ZoneWaypointData
    {
        name = "boss_spawn", PosFixedX = 144640, PosFixedY = -126720, PosFixedZ = 2560
    });
    Check(FindDungeonTarget(null, floor, "BOSS_SPAWN", out int x, out int y, out int z) &&
        (x, y, z) == (144640, -126720, 2560), "Procedural waypoint lost its world position");
    Check(QuestRules.IsWithinObjectiveRange(144455, -116087, 2559, x, y, z, 200), "Lair approach was missed");
    Check(!QuestRules.IsWithinObjectiveRange(-19712, 143616, 2560, x, y, z, 200), "Lair credited at floor entrance");
    Check(!FindDungeonTarget(null, new DungeonMazeSpawner.ProceduralDungeonSnapshot(), "boss_spawn", out _, out _, out _),
        "Waypoint from another instance leaked");
    Check(!FindDungeonTarget(null, floor, "unrelated", out _, out _, out _), "Missing target accepted");
}

[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "TryFindDungeonQuestTarget")]
static extern bool FindDungeonTarget(GameServer type, DungeonMazeSpawner.ProceduralDungeonSnapshot floor,
    string name, out int x, out int y, out int z);

static void PoisonArea()
{
    var effect = new SpellEffectNodeData { Family = "SpellModEffect", ModifierId = "test.mod", ChanceF32 = 25600, Depth = 2, Order = 2 };
    var area = new SpellEffectNodeData { Family = "SpellAOEEffect", ChanceF32 = 25600, Depth = 1, Order = 1, Children = [effect] };
    var root = new SpellEffectNodeData { Family = "SpellEffect", ChanceF32 = 25600, Children = [area] };
    var modifier = new SpellModifierData
    {
        ModifierId = effect.ModifierId, ModifierFamily = "EffectMod", StackRule = "UNIQUEBYSOURCE",
        PackageEntryId = 1, CanonicalPath = "test.attach", ModifierPackageEntryId = 2, ModifierCanonicalPath = "test.mod",
        ModifierEffectPackageEntryId = 3, ModifierEffectCanonicalPath = "test.effect", ModifierEffectId = "test.effect",
        EffectOrder = 2, DurationF32 = 1024, DurationIncF32 = 64, FrequencyF32 = 256, RemoveOnDeath = true,
        ModifierEffectRoot = new SpellEffectNodeData { Family = "SpellDamageEffect", ChanceF32 = 25600 }
    };
    var spell = new SpellData
    {
        TargetType = "SELF", EffectRoot = root, OrderedEffects = [root, area, effect], IsAoE = true, HasAoEEffect = true,
        ModifierEffects = [modifier], HasProjectileModifierDamageEffect = true, ProjectileModifierStackRule = modifier.StackRule,
        ProjectileModifierId = modifier.ModifierId, ProjectileModifierEffectId = modifier.ModifierEffectId,
        ProjectileModifierDurationF32 = modifier.DurationF32, ProjectileModifierFrequencyF32 = modifier.FrequencyF32
    };
    Check(SpellDatabase.TryValidatePlayerSelfRuntime(spell, out var reason), reason);
    Check(!spell.HasDirectDamageEffect && spell.HasDeferredProjectileModifierDamage, "Unexpected instant damage");
    Check(modifier.ResolveDurationTicks(1) == 121 && modifier.ResolveDurationTicks(5) == 151, "Rank duration");
    modifier.ModifierEffectRoot.ChanceF32 = 0;
    Check(!SpellDatabase.TryValidatePlayerSelfRuntime(spell, out _), "Unsupported proc chance accepted");
    modifier.ModifierEffectRoot.ChanceF32 = 25600;
    area.Children.Clear();
    Check(!SpellDatabase.TryValidatePlayerSelfRuntime(spell, out _), "Detached modifier accepted");
}

static void Dispatch()
{
    _ = MainThreadDispatcher.Instance;
    int count = 0;
    bool produced = false;
    MainThreadDispatcher.Enqueue(() =>
    {
        count++;
        produced = Task.Run(() => MainThreadDispatcher.Enqueue(() => count++)).Wait(TimeSpan.FromSeconds(2));
    });
    EngineRuntime.Tick(0.033f, 0);
    Check(produced && count == 2, "Dispatcher held the producer lock");
}

static void Listener()
{
    var listener = new ServerTcpListener();
    int accepted = 0;
    listener.OnClientConnected += c => { c.Dispose(); accepted++; };
    for (int i = 0; i < 2; i++)
    {
        listener.Start("127.0.0.1", 0);
        try
        {
            var socket = (TcpListener)typeof(ServerTcpListener).GetField("_listener", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(listener);
            using var client = new TcpClient();
            client.Connect((IPEndPoint)socket.LocalEndpoint);
            int expected = i + 1;
            Check(SpinWait.SpinUntil(() => { EngineRuntime.Tick(.033f, 0); return accepted == expected; },
                TimeSpan.FromSeconds(5)), "TCP accept or restart failed");
        }
        finally { listener.Stop(); }
    }
}

static void PartialLoginDisconnect()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    foreach (byte[] part in new byte[][] { [], [10], [10, 0, 1, 2] })
    {
        using var client = new TcpClient();
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        using var peer = listener.AcceptTcpClient();
        var auth = new AuthConnection(peer, new ServerConfig());
        int closed = 0;
        auth.OnDisconnected += () => closed++;
        auth.StartReceiving(MainThreadDispatcher.Instance);
        client.GetStream().Write(part);
        EngineRuntime.Tick(.033f, 0);
        Check(closed == 0, "Partial login closed too early");
        client.Client.Shutdown(SocketShutdown.Send);
        Check(SpinWait.SpinUntil(() => { EngineRuntime.Tick(.033f, 1); return closed > 0; },
            TimeSpan.FromSeconds(3)), "Login EOF never released");
        auth.Disconnect();
        Check(closed == 1, "Duplicate disconnect");
    }
}

static void InterruptedSpawnPersistence()
{
    var server = new GameServer();
    var selected = new RRConnection(2, null, null) { LoginName = "demo" };
    selected.BeginCharacterSelection(12);
    Check(selected.CharSqlId == 12 && !server.ShouldCaptureDisconnectCharacter(selected),
        "Character selection attempted to save an uninitialized inventory");
    var conn = new RRConnection(1, null, null) { LoginName = "demo", CharSqlId = 12 };
    Check(server.ShouldCaptureDisconnectCharacter(conn), "Lost the previous zone before restoration began");
    conn.IsRestoringCharacter = true;
    Check(!server.ShouldCaptureDisconnectCharacter(conn), "Disconnect overwrote the durable equipment with a partial spawn");
    conn.IsSpawned = true;
    Check(!GameServer.CanAutoSave(conn), "Autosave captured an incomplete spawn");
    conn.IsRestoringCharacter = false;
    Check(server.ShouldCaptureDisconnectCharacter(conn) && GameServer.CanAutoSave(conn), "Completed spawn remained read-only");
}

static void AutoSave()
{
    var conn = new RRConnection(1, null, null) { LoginName = "demo", CharSqlId = 1 };
    Check(!GameServer.CanAutoSave(conn), "Character selected but inventory not loaded");
    conn.IsSpawned = true;
    Check(GameServer.CanAutoSave(conn), "Spawned character excluded from autosave");
    conn.IsSpawned = false;
    Check(!GameServer.CanAutoSave(conn), "Zone transition saved partial character");
    conn.IsSpawned = true;
    conn.IsConnected = false;
    Check(!GameServer.CanAutoSave(conn), "Stale connection after disconnect");
}

var cases = new (string Name, Action Run)[]
{
    (nameof(Frames), Frames),
    (nameof(Connections), Connections),
    (nameof(MovementDuringLogin), MovementDuringLogin),
    (nameof(LoginHandoffTests.SharedAddress), LoginHandoffTests.SharedAddress),
    (nameof(LoginHandoffTests.StaleReservation), LoginHandoffTests.StaleReservation),
    (nameof(ZoneEntityIdTests.RepeatedTransfers), ZoneEntityIdTests.RepeatedTransfers),
    (nameof(StationaryMonsterAfterRoomReturn), StationaryMonsterAfterRoomReturn),
    (nameof(GoldAfterRoomReturn), GoldAfterRoomReturn),
    (nameof(DamageParity.GeneratedRules), DamageParity.GeneratedRules),
    (nameof(NavigationTests.GraphParity), NavigationTests.GraphParity),
    (nameof(NavigationTests.SeparateEncounterIsland), NavigationTests.SeparateEncounterIsland),
    (nameof(TerrainTests.MaskParity), TerrainTests.MaskParity),
    (nameof(TerrainTests.HeightParity), TerrainTests.HeightParity),
    (nameof(RandomSequence), RandomSequence),
    (nameof(ChaseBeforeUpdate), ChaseBeforeUpdate),
    (nameof(ChaseMovingBoss), ChaseMovingBoss),
    (nameof(TurningPickupApproach), TurningPickupApproach),
    (nameof(TurningAfterRetarget), TurningAfterRetarget),
    (nameof(BlockedTargetApproach), BlockedTargetApproach),
    (nameof(InterruptedMonsterApproach), InterruptedMonsterApproach),
    (nameof(ActionCompletionPreservesInput), ActionCompletionPreservesInput),
    (nameof(WeaponReleaseFacesMovingTarget), WeaponReleaseFacesMovingTarget),
    (nameof(MovingCastCompletion), MovingCastCompletion),
    (nameof(FinalHitFacing), FinalHitFacing),
    (nameof(MovingWeaponFacing), MovingWeaponFacing),
    (nameof(ContactAcrossFinderCells), ContactAcrossFinderCells),
    (nameof(PositionCastMovement), PositionCastMovement),
    (nameof(MovingPositionCast), MovingPositionCast),
    (nameof(LethalCastFacing), LethalCastFacing),
    (nameof(MovingCastFacing), MovingCastFacing),
    (nameof(SpellWeaponDamageBlock), SpellWeaponDamageBlock),
    (nameof(MovingTargetAtPathEnd), MovingTargetAtPathEnd),
    (nameof(CompanionDuringAttack), CompanionDuringAttack),
    (nameof(TargetActionMovementGeneration), TargetActionMovementGeneration),
    (nameof(PickupAtFullTurn), PickupAtFullTurn),
    (nameof(Movement), Movement),
    (nameof(GnomeGoldDuringRegeneration), GnomeGoldDuringRegeneration),
    (nameof(ModifierDuringCombat), ModifierDuringCombat),
    (nameof(QuestRewardDuringRegeneration), QuestRewardDuringRegeneration),
    (nameof(ExperienceDuringRegeneration), ExperienceDuringRegeneration),
    (nameof(FullInventoryPickupFacing), FullInventoryPickupFacing),
    (nameof(PickupDuringRegeneration), PickupDuringRegeneration),
    (nameof(PortalDuringRegeneration), PortalDuringRegeneration),
    (nameof(ObeliskActivation), ObeliskActivation),
    (nameof(ElevatedAttackCandidate), ElevatedAttackCandidate),
    (nameof(GnomeFollowHeading), GnomeFollowHeading),
    (nameof(BlockedWaypointRetry), BlockedWaypointRetry),
    (nameof(GnomeWaypointSteering), GnomeWaypointSteering),
    (nameof(GnomePickupRace), GnomePickupRace),
    (nameof(GnomeRetrieveTiming), GnomeRetrieveTiming),
    (nameof(TargetDeathDuringCast), TargetDeathDuringCast),
    (nameof(PickupDuringTargetApproach), PickupDuringTargetApproach),
    (nameof(CancelDuringPositionCast), CancelDuringPositionCast),
    (nameof(SearchMovementDuringTargetedCast), SearchMovementDuringTargetedCast),
    (nameof(RetreatDuringSelfCast), RetreatDuringSelfCast),
    (nameof(ReturnWithProjectilesInFlight), ReturnWithProjectilesInFlight),
    (nameof(StunBeforeWargCounterattack), StunBeforeWargCounterattack),
    (nameof(LeaveDuringMonsterRetreat), LeaveDuringMonsterRetreat),
    (nameof(ReturnDuringTemporaryFear), ReturnDuringTemporaryFear),
    (nameof(ReturnAttackSequence), ReturnAttackSequence),
    (nameof(ReturnAfterEncounterAlert), ReturnAfterEncounterAlert),
    (nameof(ReturnAfterInterruptedSearch), ReturnAfterInterruptedSearch),
    (nameof(WanderAfterPlayerDeath), WanderAfterPlayerDeath),
    (nameof(ReturnBeforeMonsterCharge), ReturnBeforeMonsterCharge),
    (nameof(PickupAfterKillingBlow), PickupAfterKillingBlow),
    (nameof(PickupDuringWeaponRecovery), PickupDuringWeaponRecovery),
    (nameof(PickupAndConversionMovement), PickupAndConversionMovement),
    (nameof(MovementHeadings), MovementHeadings),
    (nameof(SimulationBoundaryTests.DungeonRetention), SimulationBoundaryTests.DungeonRetention),
    (nameof(SimulationBoundaryTests.ComponentReassignment), SimulationBoundaryTests.ComponentReassignment),
    (nameof(SimulationBoundaryTests.DamageBoundaries), SimulationBoundaryTests.DamageBoundaries),
    (nameof(IncomingDamageStages), IncomingDamageStages),
    (nameof(HealthWireBoundaries), HealthWireBoundaries),
    (nameof(HealthSyncTests.RegenerationEpoch), HealthSyncTests.RegenerationEpoch),
    (nameof(HealthSyncTests.OwnerPrediction), HealthSyncTests.OwnerPrediction),
    (nameof(HealthSyncTests.SmallHealthDomain), HealthSyncTests.SmallHealthDomain),
    (nameof(MonsterHealthPacketSnapshot), MonsterHealthPacketSnapshot),
    (nameof(SimulationBoundaryTests.SearchBoundaries), SimulationBoundaryTests.SearchBoundaries),
    (nameof(SimulationBoundaryTests.MovementArrival), SimulationBoundaryTests.MovementArrival),
    (nameof(PlayerFear), PlayerFear),
    (nameof(DepartedSearchTarget), DepartedSearchTarget),
    (nameof(ChargeBeforeFireBolt), ChargeBeforeFireBolt),
    (nameof(CastEndsDuringKnockback), CastEndsDuringKnockback),
    (nameof(KnockbackOnCastEntry), KnockbackOnCastEntry),
    (nameof(KnockbackMovementGeneration), KnockbackMovementGeneration),
    (nameof(Knockback), Knockback),
    (nameof(ShoutBeforeDeath), ShoutBeforeDeath),
    (nameof(MonsterShoutAdmission), MonsterShoutAdmission),
    (nameof(AttackPositionReached), AttackPositionReached),
    (nameof(InteractiveActivation), InteractiveActivation),
    (nameof(IdleAction), IdleAction),
    (nameof(MonsterCooldown), MonsterCooldown),
    (nameof(SkillBindings), SkillBindings),
    (nameof(SelfCastAdmission), SelfCastAdmission),
    (nameof(ConsecutiveCharges), ConsecutiveCharges),
    (nameof(HitDuringPendingAttack), HitDuringPendingAttack),
    (nameof(OverlappingKnockback), OverlappingKnockback),
    (nameof(StaleTargetAfterCharge), StaleTargetAfterCharge),
    (nameof(RetargetDuringKnockback), RetargetDuringKnockback),
    (nameof(InterruptedTargetCast), InterruptedTargetCast),
    (nameof(WanderInterruptedByKnockdown), WanderInterruptedByKnockdown),
    (nameof(ReturnToClearedFloor), ReturnToClearedFloor),
    (nameof(DungeonDeathReturn), DungeonDeathReturn),
    (nameof(DungeonErrorReturn), DungeonErrorReturn),
    (nameof(DepartingActivationTarget), DepartingActivationTarget),
    (nameof(ActivationWithUnreadMovement), ActivationWithUnreadMovement),
    (nameof(MonsterSkillTests.TargetRange), MonsterSkillTests.TargetRange),
    (nameof(MonsterSkillTests.TargetMovementSnapshot), MonsterSkillTests.TargetMovementSnapshot),
    (nameof(MonsterSkillTests.TargetPriority), MonsterSkillTests.TargetPriority),
    (nameof(MonsterSkillTests.Selection), MonsterSkillTests.Selection),
    (nameof(MonsterSkillTests.ResourceChecks), MonsterSkillTests.ResourceChecks),
    (nameof(MonsterSkillTests.Targets), MonsterSkillTests.Targets),
    (nameof(RepeatedActivationWithViewer), RepeatedActivationWithViewer),
    (nameof(PortalWithPeerMovement), PortalWithPeerMovement),
    (nameof(StunBeforeProjectileRelease), StunBeforeProjectileRelease),
    (nameof(StunPreservesFollowClient), StunPreservesFollowClient),
    (nameof(StunDuringAttack), StunDuringAttack),
    (nameof(InterruptedSelfCast), InterruptedSelfCast),
    (nameof(InterruptedSelfModifier), InterruptedSelfModifier),
    (nameof(BurstGeometry), BurstGeometry),
    (nameof(ManaShield), ManaShield),
    (nameof(SkillChances), SkillChances),
    (nameof(KnockbackBeforeFlush), KnockbackBeforeFlush),
    (nameof(ActivationDuringBleeding), ActivationDuringBleeding),
    (nameof(ComponentWriter), ComponentWriter),
    (nameof(EntityAdmissionAndDeferredRemoval), EntityAdmissionAndDeferredRemoval),
    (nameof(SummonsFollowTheirFlushedBatch), SummonsFollowTheirFlushedBatch),
    (nameof(MonsterBehaviorScheduleTests.StopBeforeAttack), MonsterBehaviorScheduleTests.StopBeforeAttack),
    (nameof(MonsterBehaviorScheduleTests.AttackLocalThenWire), MonsterBehaviorScheduleTests.AttackLocalThenWire),
    (nameof(MonsterBehaviorScheduleTests.ReplaceUnpublishedBehavior), MonsterBehaviorScheduleTests.ReplaceUnpublishedBehavior),
    (nameof(PoisonArea), PoisonArea),
    (nameof(CombatTerrainTests.GroundedArea), CombatTerrainTests.GroundedArea),
    (nameof(SoloPortalReturn), SoloPortalReturn),
    (nameof(StaleSoloWaypoint), StaleSoloWaypoint),
    (nameof(DungeonQuestWaypoint), DungeonQuestWaypoint),
    (nameof(Dispatch), Dispatch),
    (nameof(Listener), Listener),
    (nameof(PartialLoginDisconnect), PartialLoginDisconnect),
    (nameof(AutoSave), AutoSave),
    (nameof(InterruptedSpawnPersistence), InterruptedSpawnPersistence),
    (nameof(DeathControlPayload), DeathControlPayload),
    (nameof(MonsterSkillReentry), MonsterSkillReentry),
    (nameof(ActiveSkillZoneCooldown), ActiveSkillZoneCooldown),
};
foreach (var scenario in cases)
{
    scenario.Run();
    Console.WriteLine($"PASS {scenario.Name}");
}

public class ApproachContext : DispatchProxy
{
    protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
    {
        "get_OwnerActionValid" or "get_HasTarget" or "BindSkillAction" or "HasBoundUseTarget" or
            "ValidateAttackTarget2Action" => true,
        "get_IsUseTargetClear" or "get_HasQueuedUseTargetMoverUpdates" or "IsCurrentActionBusy" => false,
        "get_MonsterEntityId" or "get_SimulationTick" => 1u,
        "get_TargetEntityId" => 2u,
        "get_DamageReactionActionActiveAtTickEntry" or "IsPrimaryTargetValid" or "ConsumeWanderActionTermination" => true,
        "get_DamageReactionActionActiveNow" or "get_AttackTargetActionActive" => false,
        "MarkEncounterActive" => null,
        "ResolveAttackAction" => MonsterBehavior2.ActionSlot.AttackTarget2,
        "CaptureSkillAction" => new MonsterBehavior2.SkillActionBinding(1, 2),
        "MoveToUseTarget" or "ClearUseTargetAction" => null,
        _ => throw new InvalidOperationException(method.Name)
    };
}

public class LostSearchContext : DispatchProxy
{
    public uint Target = 1079;
    public bool Stopped;
    public int Draws;
    protected override object Invoke(MethodInfo method, object[] args)
    {
        switch (method.Name)
        {
            case "get_TargetEntityId": return Target;
            case "get_HasTarget": return Target != 0;
            case "get_OwnerActionValid": return true;
            case "StartFleeAction": return true;
            case "get_MonsterEntityId": return 33222u;
            case "get_SimulationTick": return 10912u;
            case "CaptureSearchDistances": return default(MonsterBehavior2.SearchDistances);
            case "CaptureSkillAction": return new MonsterBehavior2.SkillActionBinding(1, Target);
            case "IsCurrentActionBusy": return false;
            case "StopAttackSearchMove": Stopped = true; return null;
            case "FaceSearchTarget": return null;
            case "ScoreCurrentAttackLocation": return 0;
            case "RoomDraw": Draws++; return 0u;
            default: throw new InvalidOperationException(method.Name);
        }
    }
}
