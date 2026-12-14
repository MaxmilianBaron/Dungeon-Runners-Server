using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Gameplay;
using DungeonRunners.Networking;
using DungeonRunners.Runtime;

if (args is ["--catalog", var serverRoot])
{
    PlayerSkillCatalog.Verify(serverRoot);
    return;
}

static void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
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
    conn.MessageQueue.DequeueAll();
    Check(conn.Knockback.Starting, "Lost the second charge during recovery");
    for (int tick = 10688; tick <= 10693; ++tick)
        Check(conn.Knockback.TryStep(0, 0, out int x, out int y) && x < 0 && y > 0, "Second charge direction");
    for (int tick = 10694; tick < 10725; ++tick)
        Check(!conn.Knockback.AdvanceRecovery() && conn.Knockback.BlocksActions, "Ranged attack started during second charge");
    Check(conn.Knockback.AdvanceRecovery() && !conn.Knockback.BlocksActions, "Second charge did not release");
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
    Check(conn.Knockback.AdvanceRecovery() && conn.Knockback.Starting, "Pending impact did not take the released slot");
    for (int step = 0; step < 6; ++step)
        Check(conn.Knockback.TryStep(0, 0, out int dx, out int dy) && dx == -765 && dy == 51,
            "Queued impact lost its heading or strength");
    for (int tick = 0; tick < 32; ++tick) conn.Knockback.AdvanceRecovery();
    Check(!conn.Knockback.BlocksActions, "Knockback did not release its action slot");
    Hit(90);
    Check(conn.Knockback.TryStep(x, y, out x, out y) && x == 105908, "Next independent impact was ignored");
}

static void BurstGeometry()
{
    Check(GameServer.BurstDirection(10, 90 << 8, 1, 0) == 10, "Single projectile skew");
    Check(GameServer.BurstDirection(0, 30 << 8, 3, 0) == 345 << 8, "Left burst wrap");
    Check(GameServer.BurstDirection(0, 30 << 8, 3, 1) == 0, "Center ray");
    Check(GameServer.BurstDirection(0, 30 << 8, 3, 2) == 15 << 8, "Right burst");
    Check(Enumerable.Range(0, 12).Select(i => GameServer.BurstDirection(0, 350 << 8, 12, i)).Distinct().Count() == 12,
        "Fire Ring reused a direction");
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

[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StopLogicalFollowClientForUseTarget")]
static extern void StopForCast(GameServer server, RRConnection conn);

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

static void GroundedArea()
{
    var snap = new SpellEffectNodeData { Family = "SpellSnapToGroundEffect", ChanceF32 = 25600 };
    var area = new SpellEffectNodeData { Family = "SpellAOEEffect", ChanceF32 = 25600 };
    var spell = new SpellData { OrderedEffects = [snap, area] };
    var owner = new RRConnection(1, null, null)
    {
        HasOwnerAckFollowClientPosition = true,
        OwnerAckFollowClientPosFixedX = 96029, OwnerAckFollowClientPosFixedY = 65284, OwnerAckFollowClientPosFixedZ = 2559
    };
    int z = AreaHeight(null, spell, owner, 96029, 65284, 5375);
    const long radiusSq = 10240L * 10240 >> 8;
    Check(z == 2559 && CombatRuntime.ProjectileFinderDistanceSqFixed8(94086, 55539, 2559, 96029, 65284, z) <= radiusSq,
        "Grounded area missed a fourth target near the edge");
    spell.OrderedEffects.Reverse();
    z = AreaHeight(null, spell, owner, 96029, 65284, 5375);
    Check(z == 5375 && CombatRuntime.ProjectileFinderDistanceSqFixed8(94086, 55539, 2559, 96029, 65284, z) > radiusSq,
        "A later ground effect changed an earlier area scan");
}

[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ResolveAreaHeight")]
static extern int AreaHeight(GameServer type, SpellData spell, RRConnection owner, int x, int y, int z);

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
    (nameof(RandomSequence), RandomSequence),
    (nameof(Movement), Movement),
    (nameof(GnomeGoldDuringRegeneration), GnomeGoldDuringRegeneration),
    (nameof(PickupDuringRegeneration), PickupDuringRegeneration),
    (nameof(PortalDuringRegeneration), PortalDuringRegeneration),
    (nameof(ObeliskActivation), ObeliskActivation),
    (nameof(ElevatedAttackCandidate), ElevatedAttackCandidate),
    (nameof(GnomeFollowHeading), GnomeFollowHeading),
    (nameof(BlockedWaypointRetry), BlockedWaypointRetry),
    (nameof(GnomeWaypointSteering), GnomeWaypointSteering),
    (nameof(GnomeRetrieveTiming), GnomeRetrieveTiming),
    (nameof(TargetDeathDuringCast), TargetDeathDuringCast),
    (nameof(PickupAndConversionMovement), PickupAndConversionMovement),
    (nameof(MovementHeadings), MovementHeadings),
    (nameof(Knockback), Knockback),
    (nameof(MonsterShoutAdmission), MonsterShoutAdmission),
    (nameof(AttackPositionReached), AttackPositionReached),
    (nameof(InteractiveActivation), InteractiveActivation),
    (nameof(IdleAction), IdleAction),
    (nameof(MonsterCooldown), MonsterCooldown),
    (nameof(SkillBindings), SkillBindings),
    (nameof(SelfCastAdmission), SelfCastAdmission),
    (nameof(ConsecutiveCharges), ConsecutiveCharges),
    (nameof(OverlappingKnockback), OverlappingKnockback),
    (nameof(BurstGeometry), BurstGeometry),
    (nameof(ManaShield), ManaShield),
    (nameof(SkillChances), SkillChances),
    (nameof(KnockbackBeforeFlush), KnockbackBeforeFlush),
    (nameof(ActivationDuringBleeding), ActivationDuringBleeding),
    (nameof(ComponentWriter), ComponentWriter),
    (nameof(PoisonArea), PoisonArea),
    (nameof(GroundedArea), GroundedArea),
    (nameof(DungeonQuestWaypoint), DungeonQuestWaypoint),
    (nameof(Dispatch), Dispatch),
    (nameof(Listener), Listener),
    (nameof(PartialLoginDisconnect), PartialLoginDisconnect),
    (nameof(AutoSave), AutoSave),
};
foreach (var scenario in cases)
{
    scenario.Run();
    Console.WriteLine($"PASS {scenario.Name}");
}
