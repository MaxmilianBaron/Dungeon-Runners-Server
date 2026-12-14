using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using DungeonRunners.Combat;
using DungeonRunners.Core;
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
    (nameof(Knockback), Knockback),
    (nameof(MonsterShoutAdmission), MonsterShoutAdmission),
    (nameof(IdleAction), IdleAction),
    (nameof(MonsterCooldown), MonsterCooldown),
    (nameof(SkillBindings), SkillBindings),
    (nameof(SelfCastAdmission), SelfCastAdmission),
    (nameof(OverlappingKnockback), OverlappingKnockback),
    (nameof(BurstGeometry), BurstGeometry),
    (nameof(ManaShield), ManaShield),
    (nameof(SkillChances), SkillChances),
    (nameof(KnockbackBeforeFlush), KnockbackBeforeFlush),
    (nameof(ComponentWriter), ComponentWriter),
    (nameof(PoisonArea), PoisonArea),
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
