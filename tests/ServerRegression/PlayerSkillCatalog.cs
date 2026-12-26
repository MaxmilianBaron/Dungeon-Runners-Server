using System.Runtime.CompilerServices;
using DungeonRunners.Combat;
using DungeonRunners.Combat.Behavior;
using DungeonRunners.Data;
using DungeonRunners.Database;
using DungeonRunners.Networking;
using DungeonRunners.Runtime;
using DungeonRunners.Gameplay;

internal static class PlayerSkillCatalog
{
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TryReserveConsumableModifierAdmission")]
    private static extern bool ReserveConsumable(UnitContainer container, string key);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ResolveHitPointRegenBonus")]
    private static extern int HealthBonus(PlayerState player);

    private static void ReorderedHealthSamples()
    {
        var state = new PlayerState();
        state.InitializeStats("Fighter", 11, "avatar.classes.FighterMale");
        state.AddTotalHealthBonus(1376 - (int)(state.MaxHPWire >> 8));
        state.SetCurrentHP(350288, applyDamageCooldown: true);
        state.AnchorEntitySynchInfoHPToTick(35048);
        if (!state.ApplyAttributeModifier("test.heal", 8, 0, 0, 0, 0, 0, 3, true))
            throw new InvalidOperationException("Healing modifier was not applied");

        foreach (uint tick in new uint[] { 35049, 35050 })
        {
            state.AdvanceModifiersChild();
            state.AdvanceEntitySynchInfoHPToTick(tick);
        }
        uint afterTwo = state.CurrentHPWire;
        int cooldown = state.HealthRegenCooldownTicks;
        if (afterTwo != 352166)
            throw new InvalidOperationException($"Unexpected health while healing: {afterTwo}");

        state.AdvanceEntitySynchInfoHPToTick(35048);
        state.AdvanceEntitySynchInfoHPToTick(35050);
        if (state.CurrentHPWire != afterTwo || state.HealthRegenCooldownTicks != cooldown)
            throw new InvalidOperationException($"Repeated health interval: {afterTwo} -> {state.CurrentHPWire}");
        state.AdvanceModifiersChild();
        state.AdvanceEntitySynchInfoHPToTick(35051);
        if (state.CurrentHPWire != afterTwo || state.HealthRegenCooldownTicks != cooldown - 1)
            throw new InvalidOperationException("Expired healing or stale regeneration clock");
        Console.WriteLine("PASS ReorderedHealthSamples");
    }

    private static void FireBoltLaunchGeometry()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10451";
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 775196855u, 1089877371u, key, generatorLevel: 13);
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        maps.RegisterInstancePathMap(key, scene.PathMap ?? throw new InvalidOperationException("Missing bolt path map"));
        try
        {
            var conn = new RRConnection(1, null, null) { RuntimeInstanceKey = key, CurrentZoneName = room };
            var spell = SpellDatabase.GetSpell("skills.generic.FireBolt");
            void CheckFlight(int x, int y, int handX, int handY, int aimX, int aimY,
                int targetX, int targetY, int radius, int firstStep, ReadOnlySpan<long> samples,
                int aimHeight = 0, int separation = 2816)
            {
                if (!GameServer.TryResolveSpellProjectileGeometryFixed(conn, conn.RuntimeInstanceKey, spell,
                        x, y, handX, handY, aimX, aimY, 1706, out var flight, aimHeight))
                    throw new InvalidOperationException("Missing Fire Bolt geometry");
                for (int step = 1; step < firstStep + samples.Length; step++)
                {
                    int px = flight.ProjectileSourceFixedX + step * flight.ProjectileVelocityFixedX;
                    int py = flight.ProjectileSourceFixedY + step * flight.ProjectileVelocityFixedY;
                    if (step >= firstStep && CombatRuntime.ProjectileFinderDistanceSqFixed8(
                            targetX, targetY, 0, px, py, separation) != samples[step - firstStep])
                        throw new InvalidOperationException($"Fire Bolt drift at step {step} toward ({aimX},{aimY}), endpoint ({px},{py})");
                    bool hit = WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(px, py, targetX, targetY,
                        WeaponUseRuntime.ProjectileCollisionRadiusF32(radius, spell.ProjectileSizeF32), out _);
                    if (hit != (step == firstStep + samples.Length - 1))
                        throw new InvalidOperationException($"Fire Bolt contact at step {step} toward ({aimX},{aimY})");
                }
            }
            CheckFlight(44830, 152278, 44144, 154274, 45568, 140544,
                45755, 140587, 1702, 1, [296570, 197933, 122109, 69097]);
            CheckFlight(45839, 148995, 45873, 151103, 42240, 136192,
                42296, 136303, 1280, 2, [280387, 185345, 113003, 63357]);
            maps.UnregisterInstancePathMap(key);
            var slopes = DungeonMazeSpawner.GenerateSnapshot(room, 3994773445u, 2037360372u, key, generatorLevel: 13);
            maps.RegisterInstancePathMap(key, slopes.PathMap ?? throw new InvalidOperationException("Missing slopes"));
            CheckFlight(34045, 139148, 35585, 137714, 30464, 144384,
                30101, 140983, 1792, 1, [54168], 5439 - 2559);
            CheckFlight(141801, -29960, 141115, -27964, 142592, -41216,
                142016, -39225, 1792, 3, [30507], 7448 - 2652, 1343);
            // A reconstructed aim consistent with all four observed distances.
            maps.UnregisterInstancePathMap(key);
            var recovery = DungeonMazeSpawner.GenerateSnapshot(room, 4039274971u, 3230730665u, key, generatorLevel: 13);
            maps.RegisterInstancePathMap(key, recovery.PathMap ?? throw new InvalidOperationException("Missing recovery room"));
            CheckFlight(42247, -29508, 42179, -31616, 46080, -12288,
                46371, -12612, 1702, 4, [338294, 232219, 148545, 87270, 48395], 2880);
            const string bossRoom = "dungeon00_level03_boss", bossKey = "dungeon00_level03_boss_inst10461";
            var bossMap = DungeonRunners.Utilities.PathMapBuilder.BuildAuthoredStaticWorld(bossRoom)
                ?? throw new InvalidOperationException("Missing boss room");
            maps.RegisterInstancePathMap(bossKey, bossMap);
            try
            {
                conn = new RRConnection(2, null, null) { RuntimeInstanceKey = bossKey, CurrentZoneName = bossRoom };
                CheckFlight(92149, -292762, 91713, -294826, 97024, -282624,
                    97622, -285544, 1920, 1, [153403, 93591, 56444]);
            }
            finally { maps.UnregisterInstancePathMap(bossKey); }
            Console.WriteLine("PASS FireBoltLaunchGeometry");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void FireBoltContactAndRecovery()
    {
        var runtime = new CombatRuntime();
        var target = new Monster
        {
            EntityId = 32881, UnitFlags = 0x400, MaxHPWire = 53248, CurrentHPWire = 53248
        };
        Monsters(runtime).Add(target.EntityId, target);
        target.RegenClock.Anchor(runtime.CombatTick);
        var spell = SpellDatabase.GetSpell("skills.generic.FireBolt");
        int radius = WeaponUseRuntime.ProjectileCollisionRadiusF32(1702, spell.ProjectileSizeF32);
        // Replay the flight separately from launch geometry. Distances include height,
        // but contact uses the horizontal footprint of the target.
        ReadOnlySpan<long> samples = [338294, 232219, 148545, 87270];
        for (int step = 4; step <= 8; step++)
        {
            int x = 42958 + step * 339, y = -27876 + step * 1659;
            if (step < 8 && CombatRuntime.ProjectileFinderDistanceSqFixed8(46371, -12612, 0, x, y, 2816) != samples[step - 4])
                throw new InvalidOperationException($"Fire Bolt target distance at step {step}");
            bool hit = WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(x, y, 46371, -12612, radius, out _);
            if (hit != (step == 8))
                throw new InvalidOperationException($"Fire Bolt contact at step {step}");
            SimulationClock.Advance();
            if (hit) runtime.SetMonsterHPWire(target, 20480, committedDamage: true);
            runtime.AdvanceMonsterUnitUpdateForEntity(target.EntityId);
        }
        for (int elapsed = 1; elapsed <= 300; elapsed++)
        {
            SimulationClock.Advance();
            runtime.AdvanceMonsterUnitUpdateForEntity(target.EntityId);
            uint expected = elapsed < 299 ? 20480u : elapsed == 299 ? 20516u : 20552u;
            if (target.CurrentHPWire != expected)
                throw new InvalidOperationException($"Fire Bolt recovery after {elapsed} ticks: {target.CurrentHPWire}");
        }
        Console.WriteLine("PASS FireBoltContactAndRecovery");
    }

    private static void RegenerationAfterSoloReturn()
    {
        const string room = "dungeon01_level01_inst20";
        var runtime = new CombatRuntime();
        runtime.RegisterPlayer(2391, "demo", null, 0, 0, 0, room);
        var wolf = new Monster
        {
            EntityId = 33135, InstanceKey = room, UnitFlags = 0x400,
            MaxHPWire = 1233152, CurrentHPWire = 969984, HealthCooldown = 92, ManaCooldown = 150
        };
        Monsters(runtime).Add(wolf.EntityId, wolf);
        RegisterEntity(runtime, wolf.EntityId, 0);
        wolf.RegenClock.Anchor(runtime.CombatTick);
        for (int i = 0; i < 203; ++i) SimulationClock.Advance();

        // The returning client first updates the unit on the snapshot tick.
        runtime.PrepareSoloRoomSnapshot(2391, room);
        if (wolf.HealthCooldown != 92 || wolf.ManaCooldown != 150)
            throw new InvalidOperationException("Rejoining reset a transmitted regeneration cooldown");
        runtime.AdvanceMonsterUnitUpdateForEntity(wolf.EntityId);
        runtime.PrepareSoloRoomSnapshot(2391, room);
        runtime.AdvanceMonsterUnitUpdateForEntity(wolf.EntityId);
        if (wolf.HealthCooldown != 91 || wolf.CurrentHPWire != 969984)
            throw new InvalidOperationException("Rejoining replayed time from the empty room or duplicated the first tick");
        for (int i = 1; i < 348; ++i)
        {
            SimulationClock.Advance();
            runtime.AdvanceMonsterUnitUpdateForEntity(wolf.EntityId);
        }
        if (wolf.CurrentHPWire != 1181495)
            throw new InvalidOperationException($"Unexpected health after 348 visible updates: {wolf.CurrentHPWire}");
        Console.WriteLine("PASS RegenerationAfterSoloReturn");
    }

    private static void LethalRendDuringUnitUpdate()
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException(reason);
        }
        var state = new PlayerState();
        state.InitializeStats("Ranger", 11, "avatar.classes.RangerMale");
        state.AddTotalHealthBonus(971 - (int)(state.MaxHPWire >> 8));
        Check(state.MaxHPWire == 248576, "Rend requires the recorded Ranger health pool");
        state.SetCurrentHP(107, applyDamageCooldown: true);
        state.AnchorEntitySynchInfoHPToTick(8842);
        Check(state.ApplyAttributeModifier("skills.creature.CreatureRend.Modifier", -2, 0, 0, 0, 0, 0, 90, true),
            "The bleed was not applied");
        Check(state.CurrentHPWire == 107 && HealthBonus(state) == -2 && state.HealthRegenCooldownTicks > 0,
            $"Invalid starting health for Rend: {state.CurrentHPWire}, bonus {HealthBonus(state)}, cooldown {state.HealthRegenCooldownTicks}");
        Check(state.AdvanceEntitySynchInfoHPToTick(8843) && state.CurrentHPWire == 0,
            "A lethal modifier tick must signal a death at the player unit phase");
        Check(!state.AdvanceEntitySynchInfoHPToTick(8843) && !state.AdvanceEntitySynchInfoHPToTick(8844),
            "The same death was signalled twice");
        Console.WriteLine("PASS LethalRendDuringUnitUpdate");
    }

    private static void VerifyPotionAdmission()
    {
        const uint avatarId = 1058;
        var conn = new RRConnection(17, null, null)
        {
            IsConnected = true, IsSpawned = true, LoginName = "demo", CurrentZoneName = "tutorial",
            Avatar = new GCObject { Id = avatarId }, ModifiersId = 1087
        };
        var server = new GameServer();
        var container = new UnitContainer(server);
        var player = server.GetPlayerState("17");
        var runtime = CombatRuntime.Instance;
        runtime.RegisterPlayer(avatarId, "demo", player, 0, 0, 0, server.GetInstanceZoneKey(conn));
        try
        {
            var potion = new GCObject { GCClass = "PotionPAL.HealthPotion_Noob" };
            var use = new UnitContainer.ActiveItemUse(potion, 31, 1, 1, 8);
            if (!ReserveConsumable(container, "consumable:17:health-potion:268435456")
                || !container.QueueConsumableModifier(conn, use, player, 0x10000000, "PotionPAL.HealthPotion_Noob.Modifier",
                    "health-potion", 9, 0, 0, 0, 0, 0, 151, false, null))
                throw new InvalidOperationException("Potion use was not queued");
            var messages = conn.MessageQueue.DequeueAll();
            if (messages.Count != 1 || messages[0] is not [0x03, 0x22, 0x04, 0x08, ..])
                throw new InvalidOperationException($"One potion must deliver only the active item effect, got {messages.Count} messages");
            if (HealthBonus(player) != 0)
                throw new InvalidOperationException("Healing started before item admission");
            container.ApplyPendingConsumableModifierAdmission(conn, messages[0], 10640, 2);
            container.ApplyPendingConsumableModifierAdmission(conn, messages[0], 10640, 2);
            int bonus = HealthBonus(player);
            if (bonus != 9 || player.GetAttributeModifierSnapshots().Count != 1
                || UnitRegeneration.Delta(546 * 256, 2, bonus, true) != 419)
                throw new InvalidOperationException($"One health potion must regenerate 419 per update, bonus={bonus}");
        }
        finally
        {
            runtime.UnregisterPlayer(avatarId, preserveAttributeModifiers: true);
        }
        Console.WriteLine("PASS PotionAdmission");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TryApplyMonsterActiveSkillEffect")]
    private static extern bool ApplySkill(CombatRuntime runtime, Monster monster, CombatTarget target,
        int distance, string marker, string source, out bool handled, out bool hpShifted);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_players")]
    private static extern ref Dictionary<uint, CombatPlayer> Actors(CombatRuntime runtime);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ConsumeOnApplyDamageEffectRng")]
    private static extern uint ApplyReaction(CombatRuntime runtime, MersenneTwister rng, string actor, Monster target,
        uint oldHP, uint newHP, uint damage, int stun, int level, uint source, string reason,
        bool hasPosition = false, int x = 0, int y = 0);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "AdvanceMonsterDamageReaction")]
    private static extern void StepReaction(CombatRuntime runtime, Monster target, MersenneTwister rng);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_activeMonsters")]
    private static extern ref Dictionary<uint, Monster> Monsters(CombatRuntime runtime);

    private static void VerifySpellBeforePlayerDeath()
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException(reason);
        }
        const string room = "dungeon00_level03_boss";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(room).Initialize(0xE2173292);
        var player = new CombatPlayer
        {
            EntityId = 1058, InstanceKey = room, IsAlive = true, PlayerState = new PlayerState(),
            PosFixedX = 100762, PosFixedY = -298033, PosFixedZ = 10239
        };
        Actors(runtime).Add(player.EntityId, player);
        var dog = new Monster
        {
            EntityId = 33527, Name = "Scout", Level = 2, FactionID = 1, InstanceKey = room, ZoneName = room,
            PosFixedX = 107520, PosFixedY = -314880, PosFixedZ = 10240, MaxHPWire = 58624, CurrentHPWire = 33024
        };
        Monsters(runtime)[dog.EntityId] = dog;
        void Step()
        {
            SimulationClock.Advance();
            runtime.TickMonsterBehaviorForEntity(dog.EntityId);
        }
        Step();
        for (int i = 0; i < 57; i++) Step();
        Check(dog.Behavior.IsIdleState && dog.TargetId == 0, "Test scout was already engaged");
        runtime.NotifyMonsterOnAttackedAdmission(dog, player.EntityId, "SPELL-CHAIN");
        Check(dog.Behavior.PrimaryTargetEntityId == player.EntityId, "Spell was not observed");
        player.IsAlive = false;
        Step();
        Check(!dog.Behavior.IsIdleState && dog.Behavior.PrimaryTargetEntityId == player.EntityId,
            $"Death cleared the watched source before the target scan, state {dog.Behavior.TopState}");
        Step();
        // Five idle skill checks and other room updates have already run before this scout.
        var rng = runtime.GetRoomRuntime(room).RoomRng;
        for (int i = rng.CallsSinceReseed; i < 4219; i++) rng.Generate();
        Step();
        Check(rng.CallsSinceReseed == 4220, $"Expected a single search heading draw, got position {rng.CallsSinceReseed}");
        uint resist = rng.Generate();
        uint damage = rng.Generate();
        Check(resist == 0xDECD9B06 && damage == 0x89A5CBA7 && damage % (185 - 26) + 26 == 50,
            "The final Shadow Lightning jump did not follow the search heading");
        Check(dog.Behavior.CurrentAction == DungeonRunners.Combat.Behavior.MonsterBehavior2.ActionSlot.SearchForAttack && !dog.AttackPending,
            $"Expected a search without attacking a dead player, got {dog.Behavior.TopState} {dog.Behavior.CurrentAction}");
        for (int i = 0; i < 45; i++)
        {
            Step();
            Check(!dog.AttackPending, "A dead player was attacked");
        }
        Check(dog.Behavior.IsIdleState && dog.TargetId == 0 && dog.Behavior.PrimaryTargetEntityId == 0,
            "Target scan did not release a dead player");
        runtime.NotifyMonsterOnAttackedAdmission(dog, player.EntityId, "demo");
        Check(dog.TargetId == 0, "New engagement accepted from a dead player");
        Console.WriteLine("PASS SpellBeforePlayerDeath");

        player.InstanceKey = "another";
        runtime.NotifyModifierDamage(dog, player.EntityId);
        Check(dog.TargetId == 0, "A stale modifier acquired a player in another room");
        player.InstanceKey = room;
        player.PosFixedX = dog.PosFixedX - 4660;
        player.PosFixedY = dog.PosFixedY;
        runtime.NotifyModifierDamage(dog, player.EntityId);
        Step();
        Check(!dog.Behavior.IsIdleState && dog.Behavior.PrimaryTargetEntityId == player.EntityId,
            "A surviving periodic hit did not restore the source watch");
        for (int i = 0; i < 45; i++)
        {
            Step();
            Check(!dog.AttackPending, "A periodic hit allowed a new attack on a dead source");
        }
        Check(dog.Behavior.IsIdleState && dog.TargetId == 0 && dog.Behavior.PrimaryTargetEntityId == 0,
            "A periodic hit kept its source beyond the next target scan");
        Console.WriteLine("PASS ModifierAfterPlayerDeath");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field,
        Name = "_proceduralPreparations")]
    private static extern ref Dictionary<string, ZoneSpawner.ProceduralSnapshotPreparation> Preparations(ZoneSpawner spawner);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ResolveMonsterSearchAttackDistanceFixed")]
    private static extern int AttackDistance(CombatRuntime runtime, Monster monster, uint draw);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ScoreMonsterAttackLocationFixed")]
    private static extern int ScoreAttack(CombatRuntime runtime, Monster monster, int heading, int distance, out int x, out int y);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "RegisterEntityOrder")]
    private static extern void RegisterEntity(CombatRuntime runtime, uint id, uint tick);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ArmMonsterRuntimeAttack")]
    private static extern void StartAttack(CombatRuntime runtime, Monster monster, CombatTarget target, string marker, uint tick);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TryDeferMonsterProjectileImpact")]
    private static extern bool StartShot(CombatRuntime runtime, Monster monster, CombatTarget target, int distance, string marker, string source);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field,
        Name = "_pendingMonsterProjectiles")]
    private static extern ref List<PendingMonsterProjectileImpact> Shots(CombatRuntime runtime);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TryExecuteMonsterTargetActiveSkillEffect")]
    private static extern bool CastAt(CombatRuntime runtime, Monster monster, CombatTarget target, int distance,
        string marker, string source, out bool handled, out bool hpShifted, out bool deferred);

    private static void VerifyBansheeBolt()
    {
        const string key = "banshee-bolt";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0xBB26BA63);
        var state = new PlayerState();
        state.InitializeStats("Fighter", 7, "avatar.classes.FighterMale");
        var target = runtime.RegisterPlayer(999, "demo", state, 56687, 50868, -2559, key);
        var boss = runtime.SpawnMonsterFixed("creatures.fade.banshee.Divine.Boss", 56687, 40628, -2559,
            zoneName: "dungeon01_level01", encounterDifficultyF32: 0, instanceKey: key);
        boss.TargetId = target.EntityId;
        boss.SelectSkill(boss.ActiveSkillInstances.Values.Single(s => s.Path.EndsWith(".CreatureBolt", StringComparison.OrdinalIgnoreCase)));
        if (!runtime.TryPrepareSelectedSkill(boss, out string reason))
            throw new InvalidOperationException($"Banshee failed to prepare bolt: {reason}");
        int fears = 0;
        runtime.OnPlayerFearResolved += (player, ticks, avoid, bravery) =>
        {
            if (player != target || ticks != 151 || !avoid || !bravery)
                throw new InvalidOperationException($"Unexpected fear target or settings: {player.EntityId}, {ticks}, {avoid}, {bravery}");
            fears++;
        };
        for (int i = 0; i < 32; i++)
        {
            state.SetCurrentHPDeferClamp(state.MaxHPWire);
            if (!CastAt(runtime, boss, target, 10240, "bolt", "test", out bool handled, out _, out bool deferred)
                || !handled || !deferred)
                throw new InvalidOperationException("Banshee did not launch a bolt");
            var shot = Shots(runtime).Single();
            for (int j = 0; j < 300 && Shots(runtime).Count != 0; j++)
                runtime.TickMonsterProjectileSubEntity(shot.Sequence, key, (uint)shot.LastUpdateTick + 1);
            if (Shots(runtime).Count != 0) throw new InvalidOperationException("Bolt exceeded lifetime");
        }
        if (fears == 0 || fears == 32)
            throw new InvalidOperationException($"Expected conditional fear on bolt impact, got {fears} of 32");
        Console.WriteLine($"PASS BansheeBolt ({fears} fears in 32 impacts)");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "BindMonsterSkillAction")]
    private static extern bool BindMonsterSkill(CombatRuntime runtime, Monster monster,
        MonsterBehavior2.SkillActionBinding binding);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TickMonsterUpdateSkillsTimer")]
    private static extern MonsterBehavior2.ActionSlot ChooseMonsterSkill(CombatRuntime runtime, Monster monster,
        out MonsterBehavior2.SkillActionBinding binding);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ProcessMonsterSelfActiveSkillUpdate")]
    private static extern void TickSelfSkill(CombatRuntime runtime, Monster monster);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "AdvanceMonsterAttributeModifierTick")]
    private static extern void TickAttributes(CombatRuntime runtime, Monster monster);

    // These standalone combat captures predate instance scaling and used a base of 4 instead of 1.
    private const int RecordedAlgernonOffset = 3;

    private static void VerifyBlademasterSpeedRecovery()
    {
        const string room = "dungeon01_level01", key = "blade-recovery";
        var runtime = new CombatRuntime();
        var instance = runtime.GetRoomRuntime(key);
        instance.Initialize(0xBB26BA63);
        runtime.SetNextClientEntityUpdateTick(Math.Max(4u, SimulationClock.SimulationTick));
        var blade = runtime.SpawnMonsterFixed("creatures.whiskers.blademaster.Basic.Champion",
            56687, 40628, -2559, 3840, zoneName: room, encounterLevelOffset: RecordedAlgernonOffset, encounterDifficultyF32: 0, instanceKey: key)
            ?? throw new InvalidOperationException("Missing Blademaster Champion");
        var state = new PlayerState();
        state.InitializeStats("Fighter", 7, "avatar.classes.FighterMale");
        state.SetCurrentHPDeferClamp(233381);
        var fighter = runtime.RegisterPlayer(1763, "fighter", state, 55407, 45066, -2559, key);
        if (!runtime.TryGetCombatTarget(fighter.EntityId, out var target))
            throw new InvalidOperationException("Missing target for Blademaster");
        blade.Behavior.TopState = 6;
        blade.TargetId = fighter.EntityId;
        blade.AttackAnimationIndex = 1;
        blade.AttackPending = blade.AttackClientVisible = true;
        blade.AttributeModifiers = [new MonsterAttributeModifier
        {
            Attributes = new() { ["ATTACKSPEEDMOD"] = -20, ["ATTACKRATING"] = -20 },
            RemainingTicks = 29
        }];
        instance.Initialize(0xBB26BA63);
        var rng = instance.RoomRng;
        while (rng.CallsSinceReseed < 1984) rng.Generate();
        uint first = SimulationClock.Advance();
        StartAttack(runtime, blade, target, "ATTACKTARGET2-LOCAL", first);
        if (blade.AttackAnimationIndex != 0 || blade.AttackCommitTick != first + 25 || blade.AttackEndTick != first + 54)
            throw new InvalidOperationException($"Unexpected champion attack {blade.AttackAnimationIndex}/{blade.AttackCommitTick - first}/{blade.AttackEndTick - first}");
        for (int tick = 0; tick <= 54; tick++)
        {
            if (tick != 0) SimulationClock.Advance();
            // The other entities in the room consumed the intervening draws before contact.
            if (tick == 25)
                while (rng.CallsSinceReseed < 2002) rng.Generate();
            uint before = target.CurrentHPWire;
            runtime.AdvanceMonsterManipulatorsForEntity(blade.EntityId);
            TickAttributes(runtime, blade);
            uint damage = before - target.CurrentHPWire;
            if (tick == 25 ? damage == 0 : damage != (tick == 31 ? 19967u : 0u))
                throw new InvalidOperationException($"Blademaster recovery tick {tick}: damage {damage}, RNG {rng.CallsSinceReseed}, level {blade.Level}");
        }
        if (blade.AttackPending || rng.CallsSinceReseed != 2012)
            throw new InvalidOperationException($"Unexpected champion recovery duration or draws: {rng.CallsSinceReseed}");
        Console.WriteLine("PASS BlademasterSpeedRecovery");
    }

    private static void VerifyBlademasterEnergyDrink()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10006";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0xC651E56E);
        runtime.SetNextClientEntityUpdateTick(Math.Max(4u, SimulationClock.SimulationTick));
        var hero = runtime.SpawnMonsterFixed("creatures.whiskers.blademaster.Basic.Hero",
            -43479, 45950, 2559, 0, zoneName: room, encounterLevelOffset: RecordedAlgernonOffset, instanceKey: key,
            spawnGcTypeOverride: "world.dungeon01.mob.upper.raceA.base_hero3")
            ?? throw new InvalidOperationException("Missing elite Blademaster");
        hero.Behavior.TopState = 6; // Attacking
        hero.MaxHPWire = 1233152;
        hero.CurrentHPWire = 925865;
        var drink = hero.ActiveSkills.Single(s => s.Path.EndsWith(".FizzStar", StringComparison.OrdinalIgnoreCase));
        int rating = DamageResolver.ResolveMonsterAttackRating(hero);
        void Check(int attackSpeed, int speed, int radius)
        {
            int movement = runtime.GetMonsterMovementSpeedFixed(hero);
            int attack = DamageResolver.ResolveMonsterAttackRating(hero);
            int size = CombatRuntime.ResolveUnitBehaviorRadius130F32(hero);
            if (size != radius || attack != rating + attackSpeed
                || hero.GetActiveAttributeModifierValue("ATTACK_SPEED_MOD") != attackSpeed
                || movement != (hero.MoveSpeedF32 + speed * 256) * hero.SpeedMod / 100)
                throw new InvalidOperationException($"Energy drink phase {attackSpeed}: radius={size}, attack={attack}/{rating}, speed={movement}/{hero.MoveSpeedF32}*{hero.SpeedMod}%");
        }
        Check(0, 0, 2508);
        var rng = runtime.GetRoomRngForMonster(hero);
        int draws = rng.CallsSinceReseed;
        if (ChooseMonsterSkill(runtime, hero, out var selection) != MonsterBehavior2.ActionSlot.Use
            || selection.ManipulatorId != drink.Id || selection.TargetEntityId != hero.EntityId
            || !BindMonsterSkill(runtime, hero, selection) || !runtime.DoMonsterUseAction(hero)
            || drink.CooldownRemainingTicks == 0)
            throw new InvalidOperationException("Blademaster could not start FizzStar");
        if (hero.ActiveSkillEffectCommitTick - hero.ActiveSkillEffectStartTick != 21)
            throw new InvalidOperationException($"Wrong trigger {hero.ActiveSkillEffectCommitTick - hero.ActiveSkillEffectStartTick}, busy {hero.ActiveSkillBusyTicksRemaining}");
        for (int tick = 0; tick < 21; tick++)
            TickSelfSkill(runtime, hero);
        Check(0, 0, 2508);
        TickSelfSkill(runtime, hero);
        Check(20, 30, 3404);
        // The next skill update is 30 ticks after selection, while FizzStar is still animating.
        for (int tick = 22; tick < 30; tick++)
        {
            TickSelfSkill(runtime, hero);
            TickAttributes(runtime, hero);
        }
        if (ChooseMonsterSkill(runtime, hero, out _) != MonsterBehavior2.ActionSlot.None
            || rng.CallsSinceReseed != draws + 1)
            throw new InvalidOperationException("Blademaster repeated a skill draw during FizzStar");
        // A running melee attack keeps its original countdown when the drink wears off.
        for (int tick = 8; tick < 293; tick++)
        {
            TickSelfSkill(runtime, hero);
            TickAttributes(runtime, hero);
        }
        var fighter = new PlayerState();
        fighter.InitializeStats("Fighter", 7, "avatar.classes.FighterMale");
        fighter.SetCurrentHPDeferClamp(316672);
        var player = runtime.RegisterPlayer(999, "demo", fighter, -37452, 204148, 2559, key);
        if (!runtime.TryGetCombatTarget(player.EntityId, out var target))
            throw new InvalidOperationException("Missing target for Blademaster");
        hero.PosFixedX = -42388;
        hero.PosFixedY = 201793;
        hero.TargetId = player.EntityId;
        hero.ActiveSkillEffectEndTick = 0;
        hero.AttackAnimationIndex = 2;
        hero.AttackPending = hero.AttackClientVisible = true;
        hero.UsePrimaryActiveSkillThisAttack = false;
        runtime.GetRoomRuntime(key).Initialize(0xA3142362);
        rng = runtime.GetRoomRngForMonster(hero);
        for (int i = 0; i < 1024; ++i) rng.Generate();
        uint first = SimulationClock.Advance();
        StartAttack(runtime, hero, target, "ATTACKTARGET2-LOCAL", first);
        int hit = hero.AttackCommitTick - (int)first;
        int end = hero.AttackEndTick - (int)first;
        if (hero.AttackAnimationIndex != 1 || hit != 14 || end != 32)
            throw new InvalidOperationException($"Unexpected Blademaster animation: index={hero.AttackAnimationIndex}, hit={hit}, end={end}");
        for (int tick = 0; tick <= end; ++tick)
        {
            if (tick != 0) SimulationClock.Advance();
            runtime.AdvanceMonsterManipulatorsForEntity(hero.EntityId);
            if (tick == 6) Check(20, 30, 3404);
            TickAttributes(runtime, hero);
            if (tick == 7) Check(-20, -10, 1917);
        }
        if (fighter.CurrentHPWire != 316672 || rng.CallsSinceReseed != 1025 || hero.AttackPending)
            throw new InvalidOperationException($"Blademaster hit after speed change: HP={fighter.CurrentHPWire}, draw={rng.CallsSinceReseed}, animation={hit}/{end}, pending={hero.AttackPending}, speed={hero.WeaponSpeed}/{hero.AttackSpeedF32}");
        Console.WriteLine("PASS BlademasterMeleeSpeedChange");
        for (int tick = end - 7; tick < 301; tick++)
            TickAttributes(runtime, hero);
        Check(0, 0, 2508);
        Console.WriteLine("PASS BlademasterEnergyDrink");
    }

    private static void VerifyGuardMelee()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10007";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0xE28A7B3E);
        var player = runtime.RegisterPlayer(999, "demo", new GameServer().GetPlayerState("17"),
            132305, 176433, 2559, key);
        if (!runtime.TryGetCombatTarget(player.EntityId, out var target))
            throw new InvalidOperationException("Missing target for guard");
        var guard = runtime.SpawnMonsterFixed("creatures.humanoid.humanmale.Basic.Crooked_Guard_Whisker",
            134943, 178527, 2559, 8192, zoneName: room, encounterLevelOffset: RecordedAlgernonOffset, instanceKey: key,
            spawnGcTypeOverride: "world.dungeon01.mob.upper.RaceA.base8")
            ?? throw new InvalidOperationException("Missing melee Crooked Guard");
        guard.TargetId = player.EntityId;
        StartAttack(runtime, guard, target, "ATTACKTARGET2-START", 3233);
        if (guard.AttackCommitTick != 3238 || guard.AttackSoundTick != 3233
            || guard.AttackEndTick != 3263 || guard.NextAttackTick != 3285)
            throw new InvalidOperationException($"Guard melee timing: hit={guard.AttackCommitTick}, sound={guard.AttackSoundTick}, end={guard.AttackEndTick}, next={guard.NextAttackTick}");
        Console.WriteLine("PASS GuardMelee");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ResolveMonsterSearchAttackDistanceSpanFixed")]
    private static extern uint AttackDistanceSpan(CombatRuntime runtime, Monster monster);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ApplyMonsterCowardiceModifier")]
    private static extern bool ApplyFear(CombatRuntime runtime, Monster source, Monster target, string skill,
        string effect, string modifier, int power, int ticks, bool removeOnDeath, bool avoidCorners, int terminateWhenHitChance, uint playerSource, int speedMod = 0);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.StaticMethod,
        Name = "AdvanceMonsterUnitMoverFacing")]
    private static extern void FaceBeforeMove(CombatRuntime runtime, Monster target);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.StaticMethod,
        Name = "DispatchCombatTargetDamageEvent")]
    private static extern void DamageEvent(CombatRuntime runtime, CombatTarget target, MersenneTwister rng,
        uint entityId, string name, string source);

    private static void VerifyFearDamageEvents()
    {
        var target = new Monster { CowardiceRemainingTicks = 61 };
        var rng = new MersenneTwister(713043127);
        void Hit() => DamageEvent(null!, target, rng, 1, "Warg", "Fear Shot");
        Hit();
        if (rng.CallsSinceReseed != 0) throw new InvalidOperationException("Inactive break chance drew RNG");
        target.CowardiceTerminateWhenHitChance = 5;
        Hit(); // First roll is 1.
        if (rng.CallsSinceReseed != 1 || target.CowardiceRemainingTicks != 1)
            throw new InvalidOperationException("Fear break on hit");

        // Fear Shot against a Warg, after hit, block, damage, fear, flee, resist and reaction.
        rng.Seed(2837052097);
        while (rng.CallsSinceReseed < 591) rng.Generate();
        target.CowardiceRemainingTicks = 61;
        Hit();
        rng.Generate(); // Shadow resist
        rng.Generate(); // Shadow reaction
        Hit();
        if (rng.CallsSinceReseed != 595 || target.CowardiceRemainingTicks != 61)
            throw new InvalidOperationException("Physical and shadow damage checks");
        target.CowardiceTerminateWhenHitChance = 100;
        Hit();
        Hit();
        if (rng.CallsSinceReseed != 596 || target.CowardiceRemainingTicks != 1)
            throw new InvalidOperationException("Pending fear removal drew RNG");
        // Prospector hit by the second Divine tick. Rolls 97 and 4 must break only the slow.
        rng.Seed(2356064095);
        while (rng.CallsSinceReseed < 603) rng.Generate();
        var slow = new MonsterAttributeModifier { Sequence = 1, RemainingTicks = 39, TerminateWhenHitChance = 10 };
        target.AttributeModifiers = [slow];
        target.CowardiceSequence = 2;
        target.CowardiceRemainingTicks = 31;
        target.CowardiceTerminateWhenHitChance = 5;
        Hit();
        if (rng.CallsSinceReseed != 605 || target.CowardiceRemainingTicks != 31 || slow.RemainingTicks != 1)
            throw new InvalidOperationException("Fear of Gosh and Slow break order");
        // A 10% slow on the Blademaster rolls 10, followed by a reaction roll of 69.
        rng.Seed(1186709032);
        while (rng.CallsSinceReseed < 318) rng.Generate();
        var slowed = new Monster { AttributeModifiers = [new MonsterAttributeModifier
            { RemainingTicks = 300, TerminateWhenHitChance = 10 }] };
        uint reaction = new CombatRuntime().ResolvePlayerHitEvents(rng, "player-spell", slowed,
            5000, 4000, 1000, 0, 14, 2152, "SPELL-AOE");
        if (slowed.AttributeModifiers[0].RemainingTicks != 1 || reaction % 100 + 1 != 69 || rng.CallsSinceReseed != 320)
            throw new InvalidOperationException("Righteous Stomp damage event order");
        Console.WriteLine("PASS FearDamageEvents");

        var chain = SpellDatabase.GetSpell("skills.generic.FearMeleeAttack").PlayerEffects.Secondary;
        var fear = chain.ModifierEffects.Single(m => m.ModifierFamily == "CowardiceModifier");
        if (chain.PlayerEffects.Resistance != new SpellEffectResistance(7, 256)
            || PlayerEffectValues.Attributes(fear, 1, chain.ResolvePowerLevelF32(1)).GetValueOrDefault("SPEEDMOD") != -50)
            throw new InvalidOperationException("Fear of Gosh school, speed or heading");
        var lookout = new Monster { Rng = new MersenneTwister(2457264623), Level = 1,
            SpeedMod = 125, MoveSpeedF32 = 60 << 8 };
        while (lookout.Rng.CallsSinceReseed < 1699) lookout.Rng.Generate();
        var combat = new CombatRuntime();
        combat.ApplyPlayerSkillModifiers(lookout, 1, chain, 1, lookout.Rng);
        if (lookout.Rng.CallsSinceReseed != 1700 || FearEffect.OffsetDegrees(lookout.Rng.Generate()) != 11
            || lookout.EffectiveSpeedMod != 75)
            throw new InvalidOperationException("Fear of Gosh must check Divine before selecting flee direction");
        var shot = SpellDatabase.GetSpell("skills.generic.FearShot").ModifierEffects
            .Single(m => m.ModifierFamily == "CowardiceModifier");
        var runtime = new CombatRuntime();
        const string key = "dungeon01_level01_inst33326";
        var room = runtime.GetRoomRuntime(key);
        room.Initialize(2931089850);
        var stream = room.RoomRng;
        while (stream.CallsSinceReseed < 422) stream.Generate();
        var warg = new Monster
        {
            EntityId = 33326, InstanceKey = key, ZoneName = "dungeon01_level01", IsAlive = true,
            PosFixedX = -2560, PosFixedY = 138578, HeadingFixed = 90 << 8,
            FleeActionActive = true, FleeTouchingCorner = true, CowardiceRemainingTicks = 8,
            CowardiceAvoidCorners = FearEffect.AvoidCorners(shot.Description)
        };
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var context = typeof(CombatRuntime).GetMethod("BuildMeleeBehaviorContextForMonster", flags)!.Invoke(runtime, [warg]);
        typeof(CombatRuntime).GetMethod("UpdateMonsterFleeAction", flags)!.Invoke(runtime, [warg, context]);
        if (shot.TerminateWhenHitChance != 5 || stream.CallsSinceReseed != 423 || warg.FleeTouchingCorner ||
            warg.HeadingFixed != 270 << 8 || warg.MoveInDirectionHeadingFixed != 257 << 8)
            throw new InvalidOperationException("Fear Shot corner turn");
        Console.WriteLine("PASS FearShotCornerTurn");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ProcessMonsterFleeMovement")]
    private static extern bool MoveFleeingMonster(CombatRuntime runtime, Monster target, bool emit);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "DoActionLocal")]
    private static extern bool StartSearchAction(MonsterBehavior2 behavior, IMonsterBehaviorContext context, MonsterBehavior2.ActionSlot action);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TerminateAllActionsLocal")]
    private static extern void EndSearchAction(MonsterBehavior2 behavior, IMonsterBehaviorContext context, bool force);

    private static void VerifySearchDuringResize()
    {
        const string key = "dungeon01_level01_inst10012";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0xA05F32D0);
        var player = runtime.RegisterPlayer(1356, "demo", new GameServer().GetPlayerState("17"), 114874, 225418, 2560, key);
        var champion = new Monster
        {
            EntityId = 32965, InstanceKey = key, ZoneName = "dungeon01_level01", IsAlive = true, TargetId = player.EntityId,
            PosFixedX = 115116, PosFixedY = 230253, PosFixedZ = 2559, SizeModPercent = 200,
            CollisionRadiusF32 = 1280, UnitDescAttackRangeF32 = 1536, WeaponRangeF32 = 1536, Behavior = new MonsterBehavior2()
        };
        var makeContext = typeof(CombatRuntime).GetMethod("BuildMeleeBehaviorContextForMonster",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var context = makeContext?.Invoke(runtime, [champion]) as IMonsterBehaviorContext
            ?? throw new InvalidOperationException("No attack context");
        void Start()
        {
            if (!StartSearchAction(champion.Behavior, context, MonsterBehavior2.ActionSlot.SearchForAttack)
                || !champion.Behavior.AttackSearchActive)
                throw new InvalidOperationException("Expected a new attack search");
        }
        Start();
        if (AttackDistance(runtime, champion, 0) != 2560 || AttackDistanceSpan(runtime, champion) != 11)
            throw new InvalidOperationException("Unexpected initial attack interval");
        // An energy drink expires after promotion, before the next location check.
        champion.SizeModPercent = 92;
        if (AttackDistance(runtime, champion, 0) != 2560 || AttackDistanceSpan(runtime, champion) != 11)
            throw new InvalidOperationException("A change of size rewrote an ongoing attack search");
        EndSearchAction(champion.Behavior, context, true);
        Start();
        if (AttackDistance(runtime, champion, 0) != 1177 || AttackDistanceSpan(runtime, champion) != 11)
            throw new InvalidOperationException("New search did not capture the reduced size");
        Console.WriteLine("PASS SearchDuringResize");
    }

    private static void VerifyGeneratedLootCollision()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10011";
        var snapshot = DungeonMazeSpawner.GenerateSnapshot(room, 0xBCB9CE47, 0x35E9BB21, key, generatorLevel: 6);
        var map = snapshot.PathMap ?? throw new InvalidOperationException("Missing rack room");
        var rack = snapshot.WorldEntities.Single(e => e.IsChest && e.PosFixedX == 76800 && e.PosFixedY == 74240);
        if (!rack.GCType.Contains("WeaponRack", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unexpected rack placement: {rack.GCType}");
        bool Reach(int x, int y) => map.GetReachabilityFixed(47360, 43520, x * 256, y * 256)
            == DungeonRunners.Core.PathReachability.Reachable;
        if (Reach(310, 288) || map.IsWalkableFixed(305 * 256, 285 * 256))
            throw new InvalidOperationException("A wandering Broodling could cross the weapon rack");
        if (map.BossGateOpen || map.WithBossGateOpen != null || !map.IsWalkableFixed(315 * 256, 285 * 256))
            throw new InvalidOperationException("Rack incorrectly closed the adjacent tile or introduced a gate");
        var opened = map.Blockers?.RemoveChest(map, (rack.PosFixedX, rack.PosFixedY, rack.PosFixedZ))
            ?? throw new InvalidOperationException("Rack has no removable collision");
        if (!opened.IsWalkableFixed(305 * 256, 285 * 256) || opened.BossGateOpen
            || opened.Blockers.RemoveChest(opened, (rack.PosFixedX, rack.PosFixedY, rack.PosFixedZ)) != null
            || map.IsWalkableFixed(305 * 256, 285 * 256))
            throw new InvalidOperationException("Opening the rack changed another instance or failed to free its tiles");
        foreach (var (x, y) in new[] { (-670, -120), (-600, -50), (-670, 960), (-600, 1030), (230, 310), (310, 80) })
        {
            if (opened.IsWalkableFixed((x + 5) * 256, (y - 5) * 256))
                throw new InvalidOperationException($"Missing independent loot obstacle at {x},{y}");
        }
        Console.WriteLine("PASS GeneratedLootCollision");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TryApplyMonsterSelfActiveSkillEffect")]
    private static extern bool ApplySelfSkill(CombatRuntime runtime, Monster source, Monster target);

    private static void VerifyFireRing()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst906";
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0x2BFA68DB, 0x05DBCE31, key, generatorLevel: 14);
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        maps.RegisterInstancePathMap(key, scene.PathMap ?? throw new InvalidOperationException("Missing ring room"));
        try
        {
            var conn = new RRConnection(1, null, null) { RuntimeInstanceKey = key, CurrentZoneName = room };
            var spell = SpellDatabase.GetSpell("skills.generic.FireRing");
            const int x = 139534, y = 144625;
            int hits = 0;
            for (int i = 0; i < 12; ++i)
            {
                int heading = ProjectileSpread.Direction(0, spell.BurstArcMinF32, 12, i);
                if (!GameServer.TryResolveSpellProjectileGeometryFixed(conn, key, spell,
                    x, y, x, y, x, y, 512, out var ray, burstHeadingFixed: heading))
                    throw new InvalidOperationException($"Missing ring ray {i}");
                if (WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(
                    ray.ProjectileSourceFixedX + ray.ProjectileVelocityFixedX,
                    ray.ProjectileSourceFixedY + ray.ProjectileVelocityFixedY,
                    144156, 141175, WeaponUseRuntime.ProjectileCollisionRadiusF32(1971, spell.ProjectileSizeF32), out _))
                    ++hits;
            }
            if (hits != 2) throw new InvalidOperationException($"Expected two Warg impacts, got {hits}");
            Console.WriteLine("PASS FireRingFirstFrame");
        }
        finally { maps.UnregisterInstancePathMap(key); }
    }

    private static void VerifyCloseFireBolt()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst905";
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0xA140F093, 0xE1AF56ED, key, generatorLevel: 7);
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        maps.RegisterInstancePathMap(key, scene.PathMap ?? throw new InvalidOperationException("Missing bolt room"));
        try
        {
            var conn = new RRConnection(1, null, null) { RuntimeInstanceKey = key, CurrentZoneName = room };
            var spell = SpellDatabase.GetSpell("skills.generic.FireBolt");
            // The mage stands exactly on a tile edge. The casting hand extends beyond it.
            if (!GameServer.TryResolveSpellProjectileGeometryFixed(conn, key, spell,
                40960, 152110, 39604, 153726, 43008, 147712, 1706, out var geometry))
                throw new InvalidOperationException("The tile edge discarded Fire Bolt geometry");

            int x = geometry.ProjectileSourceFixedX + geometry.ProjectileVelocityFixedX;
            int y = geometry.ProjectileSourceFixedY + geometry.ProjectileVelocityFixedY;
            int bladeRadius = WeaponUseRuntime.ProjectileCollisionRadiusF32(1792, spell.ProjectileSizeF32);
            int broodRadius = WeaponUseRuntime.ProjectileCollisionRadiusF32(1280, spell.ProjectileSizeF32);
            if (!WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(x, y, 43455, 151567, bladeRadius, out long blade)
                || (WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(x, y, 42312, 152826, broodRadius, out long brood)
                    && brood <= blade))
                throw new InvalidOperationException($"Expected Fire Bolt to hit the Blademaster at the first step ({x}, {y})");
            Console.WriteLine("PASS CloseFireBolt");
        }
        finally { maps.UnregisterInstancePathMap(key); }
    }

    private static void VerifyLookoutFear()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10029";
        const uint companion = 24577;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0xE8A681C2, 0x13171B2A, key, generatorLevel: 6);
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        maps.RegisterInstancePathMap(key, scene.PathMap ?? throw new InvalidOperationException("Missing lookout room"));
        var followers = BlingGnomeLockstepRuntime.Instance;
        try
        {
            var runtime = new CombatRuntime();
            var instance = runtime.GetRoomRuntime(key);
            instance.Initialize(0x191AB2EE);
            var rng = instance.RoomRng;
            Monster Spawn(string type, int x, int y, int z, int heading)
            {
                var monster = runtime.SpawnMonsterFixed(type, x, y, z, heading, zoneName: room, encounterLevelOffset: RecordedAlgernonOffset, instanceKey: key)
                    ?? throw new InvalidOperationException(type);
                monster.UnitFlags = 0x400;
                monster.Behavior = new MonsterBehavior2();
                monster.Rng = rng;
                return monster;
            }
            const string type = "creatures.whiskers.broodling.Basic.GruntLookout";
            var lookout = Spawn(type, 134400, 139520, 2048, 0);
            lookout.SelectedActiveSkill = new MonsterActiveSkillRuntime
            {
                Path = type + ".Manipulators.LookoutFearFriendsAOE", SkillLevel = 1
            };
            var warg = Spawn("creatures.forestCreatures.Warg.base.WargBase_Grunt", 131499, 138039, 2559, 83200);
            var blade = Spawn("creatures.whiskers.blademaster.base.Whisker_BlademasterBase_Grunt", 139282, 154582, 2498, 89088);
            blade.ActiveSkillCastModifierApplied = true;
            blade.AttributeModifiers = [new MonsterAttributeModifier { Attributes = new() { ["SPEEDMOD"] = 300 } }];

            var owner = new RRConnection(1, null, null)
            {
                Avatar = new GCObject { Id = 996 }, RuntimeInstanceKey = key, CurrentZoneName = room,
                PlayerPosFixedX = 140596, PlayerPosFixedY = 161280
            };
            var player = new PlayerState();
            player.InitializeStats("Ranger", 7, "avatar.classes.RangerMale");
            CombatRuntime.Instance.GetRoomRuntime(key).Initialize(0x191AB2EE);
            CombatRuntime.Instance.RegisterPlayer(996, "ranger", player, 140596, 161280, 2559, key);
            followers.RegisterSpawned(owner, companion, 136473, 163844, 2559, 14080, 0);
            var states = (System.Collections.IDictionary)typeof(BlingGnomeLockstepRuntime)
                .GetField("_states", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(followers)!;
            var follower = states[companion]!;
            var stateType = follower.GetType();
            stateType.GetField("Initialized")!.SetValue(follower, true);
            stateType.GetField("FollowStarted")!.SetValue(follower, true);
            // The follow controller was matching the moving owner before the shout.
            stateType.GetField("FollowSpeedMod")!.SetValue(follower, 127);
            if (followers.GetFearTargets(key + "_other").Any())
                throw new InvalidOperationException("A shout crossed a room boundary");
            instance.Initialize(0x191AB2EE);
            rng = instance.RoomRng;
            for (int i = 0; i < 271; i++) rng.Generate();
            if (!ApplySelfSkill(runtime, lookout, lookout) || rng.CallsSinceReseed != 277
                || warg.MoveInDirectionHeadingFixed != 37888 || blade.MoveInDirectionHeadingFixed != 37120
                || !followers.TryGetSnapshot(companion, out var start) || start.HeadingFixed != 60160
                || (int)stateType.GetField("FleeTicks")!.GetValue(follower)! != 168)
                throw new InvalidOperationException($"Lookout RNG={rng.CallsSinceReseed} warg={warg.MoveInDirectionHeadingFixed}/{warg.FearResist} blade={blade.MoveInDirectionHeadingFixed}/{blade.FearResist} gnome={stateType.GetField("FleeTicks")!.GetValue(follower)}");
            if (start.FollowSpeedMod != 125)
                throw new InvalidOperationException($"Gnome retained follow speed {start.FollowSpeedMod} during fear");
            blade.AttributeModifiers.Clear();
            void Move(Monster unit, int x, int y, int angle)
            {
                FaceBeforeMove(runtime, unit);
                if (!MoveFleeingMonster(runtime, unit, false)
                    || (unit.PosFixedX, unit.PosFixedY, unit.HeadingFixed) != (x, y, angle))
                    throw new InvalidOperationException($"Flee {unit.Name} {unit.PosFixedX},{unit.PosFixedY},{unit.HeadingFixed}");
            }
            Move(warg, 131116, 137424, 37888);
            Move(blade, 138404, 152606, 39936);
            Move(blade, 138040, 152085, 37120);
            var update = typeof(BlingGnomeLockstepRuntime).GetMethod("TickFear",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            update.Invoke(null, [follower, rng, 2121u]);
            if (!followers.TryGetSnapshot(companion, out var next)
                || (next.FixedX, next.FixedY, next.HeadingFixed) != (136743, 163388, 54016))
                throw new InvalidOperationException($"Gnome flight {next.FixedX},{next.FixedY},{next.HeadingFixed}");
            for (uint tick = 2122; tick < 2289; tick++)
                update.Invoke(null, [follower, rng, tick]);
            if ((int)stateType.GetField("FleeTicks")!.GetValue(follower)! != 0 ||
                !followers.TryGetSnapshot(companion, out var end) || !end.FollowStarted)
                throw new InvalidOperationException("Gnome did not resume following");

            VerifyGoldSearchDuringFear(follower, key, companion);
        }
        finally
        {
            followers.Unregister(companion);
            CombatRuntime.Instance.UnregisterPlayer(996);
            maps.UnregisterInstancePathMap(key);
        }
        Console.WriteLine("PASS LookoutFear");
    }

    private static void VerifyGoldSearchDuringFear(object follower, string key, uint companion)
    {
        const uint seed = 2665646737;
        var maze = DungeonMazeSpawner.GenerateSnapshot("dungeon01_level01", 2855662923, seed, key, generatorLevel: 13);
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        maps.UnregisterInstancePathMap(key);
        maps.RegisterInstancePathMap(key, maze.PathMap ?? throw new InvalidOperationException("Missing fear path"));
        var rng = new MersenneTwister(seed);
        var followers = BlingGnomeLockstepRuntime.Instance;
        void Set(string name, object value) => follower.GetType().GetField(name)!.SetValue(follower, value);
        Set("FixedX", 40960);
        Set("FixedY", 190859);
        Set("FixedZ", 2560);
        Set("HeadingFixed", 149 << 8);
        Set("FleeTurnTicks", (byte)9);
        Set("FleeTicks", 100);
        Set("FleeAvoidCorners", true);
        Set("FleeBlocked", false);
        Set("FollowSpeedMod", 125);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var type = typeof(BlingGnomeLockstepRuntime);
        type.GetMethod("BeginGoldSearch", flags)!.Invoke(null, [follower, (ushort)12, null, 3292u]);
        var tickFear = type.GetMethod("TickFear", flags)!;
        for (uint tick = 3293; tick <= 3347; tick++)
        {
            // Other units share the stream between direction changes.
            int before = tick switch { 3301 => 324, 3316 => 335, 3331 => 343, 3346 => 363, _ => -1 };
            while (rng.CallsSinceReseed < before) rng.Generate();
            tickFear.Invoke(null, [follower, rng, tick]);
            if (!followers.TryGetSnapshot(companion, out var pose) || !pose.RetrievePending
                || (tick < 3301 && (pose.FixedX != 40960 || pose.FixedY != 190859))
                || (tick == 3347 && (pose.FixedX, pose.FixedY, pose.HeadingFixed, rng.CallsSinceReseed)
                    != (39464, 184319, 270 << 8, 364)))
                throw new InvalidOperationException($"Gold search during fear at {tick}: {pose.FixedX},{pose.FixedY},{pose.HeadingFixed}, draws={rng.CallsSinceReseed}");
        }
        Console.WriteLine("PASS GoldSearchDuringFear");
    }

    private static void VerifyPortalAtWall()
    {
        const string key = "dungeon01_level01_inst10012";
        var scene = DungeonMazeSpawner.GenerateSnapshot("dungeon01_level01", 0x3C81943B, 0, key, generatorLevel: 7);
        var map = scene.PathMap ?? throw new InvalidOperationException("Missing portal map");
        if (map.IsWalkableFixed(32219, 203433)
            || !GameServer.TryPlaceTownPortal(map, 31999, 205983, 44800, out int x, out int y)
            || !map.IsWalkableFixed(x, y))
            throw new InvalidOperationException("The saved scroll destination lies outside the walkable passage");
        if (!GameServer.TryPlaceTownPortal(map, 52568, 226620, 70656, out x, out y)
            || (x, y) != (50028, 226880))
            throw new InvalidOperationException($"Unexpected clear passage offset ({x},{y})");
        Console.WriteLine("PASS PortalAtWall");
    }

    private static void VerifyBlockedFleeTurn()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10011";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0x94735EF2, 0, key, generatorLevel: 7);
        maps.RegisterInstancePathMap(key, scene.PathMap ?? throw new InvalidOperationException("Missing passage"));
        try
        {
            var runtime = new CombatRuntime();
            var unit = new Monster
            {
                EntityId = 32923, ZoneName = room, InstanceKey = key, IsAlive = true,
                PosFixedX = 51199, PosFixedY = 81920, PosFixedZ = 2560, HeadingFixed = 58112,
                MoveSpeedF32 = 85 << 8, SpeedMod = 100, TurnRateDegrees = 360, TurnBeforeMoving = true,
                FleeActionActive = true, UnitMoverMovingThisFrame = true,
                MoveInDirectionHeadingInit = true, MoveInDirectionHeadingFixed = 64768
            };
            if (!MoveFleeingMonster(runtime, unit, false) || !unit.FleeTouchingCorner || unit.HeadingFixed != 61184)
                throw new InvalidOperationException($"Expected blocked step at passage corner, got ({unit.PosFixedX},{unit.PosFixedY}), heading {unit.HeadingFixed}");

            // Flee reverses the heading and selects a new direction on the next update.
            unit.ChaseHeadingFixed = unit.HeadingFixed = 15104;
            unit.MoveInDirectionHeadingFixed = 26368;
            if (!MoveFleeingMonster(runtime, unit, false) || unit.PosFixedX != 50513 || unit.PosFixedY != 82152
                || unit.HeadingFixed != 18176 || unit.FleeTouchingCorner)
                throw new InvalidOperationException($"Lost first step after reversal, got ({unit.PosFixedX},{unit.PosFixedY})");
            Console.WriteLine("PASS BlockedFleeTurn");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyFleeMovement()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10010";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0x713A8E91, 0, key, generatorLevel: 6);
        maps.RegisterInstancePathMap(key, scene.PathMap ?? throw new InvalidOperationException("Missing passage"));
        try
        {
            var runtime = new CombatRuntime();
            var instance = runtime.GetRoomRuntime(key);
            instance.Initialize(0xB7CD939F);
            var rng = instance.RoomRng;
            for (int i = 0; i < 530; ++i) rng.Generate();
            var lookout = new Monster { EntityId = 32786, IsAlive = true, InstanceKey = key };
            var unit = new Monster
            {
                EntityId = 32798, ZoneName = room, InstanceKey = key, IsAlive = true, Rng = rng,
                PosFixedX = 16189, PosFixedY = 118486, PosFixedZ = 2559, HeadingFixed = 16128,
                MoveSpeedF32 = 75 << 8, SpeedMod = 100, TurnRateDegrees = 360, TurnBeforeMoving = true,
                Behavior = new MonsterBehavior2(), UnitMoverMovingThisFrame = true
            };
            if (!ApplyFear(runtime, lookout, unit, "Yelp", "Effect", "CowardiceModifier", 256, 241, true, true, 0, 0)
                || !unit.FleeActionActive || unit.MoveInDirectionHeadingFixed != 51200 || rng.CallsSinceReseed != 531)
                throw new InvalidOperationException($"Failed to start flight at {unit.MoveInDirectionHeadingFixed}, RNG {rng.CallsSinceReseed}");
            void Step(int x, int y, int angle)
            {
                FaceBeforeMove(runtime, unit);
                if (!MoveFleeingMonster(runtime, unit, false) || unit.PosFixedX != x || unit.PosFixedY != y
                    || unit.HeadingFixed != angle || unit.FleeTouchingCorner)
                    throw new InvalidOperationException($"Flee position ({unit.PosFixedX},{unit.PosFixedY}), heading {unit.HeadingFixed}, corner {unit.FleeTouchingCorner}");
            }
            Step(16682, 118084, 59136);
            Step(17083, 117590, 56064);
            Step(17372, 117021, 52992);
            Step(17588, 116422, 51200);
            Console.WriteLine("PASS FleeMovement");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyLookoutSearch()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10009";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0xA546A551, 0x5B6360F8, key, generatorLevel: 6);
        maps.RegisterInstancePathMap(key, scene.PathMap ?? throw new InvalidOperationException("Missing Lookout passage"));
        try
        {
            var runtime = new CombatRuntime();
            var instance = runtime.GetRoomRuntime(key);
            instance.Initialize(0xCB4A3E53);
            var rng = instance.RoomRng;
            var state = new GameServer().GetPlayerState("17");
            var player = runtime.RegisterPlayer(996, "demo", state, 116475, 162540, 2559, key);
            Monster Enemy(uint id, int x, int y, int radius, int range) => new Monster
            {
                EntityId = id, ZoneName = room, InstanceKey = key, IsAlive = true, TargetId = player.EntityId,
                PosFixedX = x, PosFixedY = y, PosFixedZ = 2560, SizeModPercent = 100,
                CollisionRadiusF32 = radius, CollisionBand = 1, CollisionPriority = 5,
                WeaponRangeF32 = range, UnitDescAttackRangeF32 = range
            };
            var lookout = Enemy(32844, 136960, 153600, 1280, 50 << 8);
            lookout.FleeRangeF32 = 75 << 8;
            var warg = Enemy(32850, 136448, 185599, 1971, 14 << 8);
            var friend = Enemy(32856, 149502, 171774, 1280, 8 << 8);
            while (rng.CallsSinceReseed < 768) rng.Generate();
            int Scan(Monster unit, int heading, out int x, out int y)
            {
                uint raw = AttackDistanceSpan(runtime, unit) != 0 ? rng.Generate() : 0;
                int distance = AttackDistance(runtime, unit, raw);
                if (unit == lookout && distance != 376867328)
                    throw new InvalidOperationException($"Lookout sampled {distance} at draw {rng.CallsSinceReseed}");
                int score = ScoreAttack(runtime, unit, heading << 8, distance, out x, out y);
                if (score == 0) rng.Generate();
                return score;
            }
            if (Scan(lookout, 140, out _, out _) != 0 || Scan(warg, 27, out _, out _) != 0)
                throw new InvalidOperationException("Expected two unreachable candidates");
            int value = Scan(friend, 241, out int x, out int y);
            if (x != 120256 || y != 160446 || value != 113375 || rng.CallsSinceReseed != 773)
                throw new InvalidOperationException($"Lookout group: ({x},{y}) score={value} draw={rng.CallsSinceReseed}");
            lookout.FleeRangeF32 = 55 << 8;
            if (AttackDistanceSpan(runtime, lookout) != 0 || AttackDistance(runtime, lookout, 123) != 15360)
                throw new InvalidOperationException("Zero span must keep the minimum and skip the roll");
            Console.WriteLine("PASS LookoutSearch");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyBladeSearchAtWall()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10008";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0xC2E585BE, 0xEEEE9AF6, key, generatorLevel: 6);
        var map = scene.PathMap ?? throw new InvalidOperationException("Missing blade passage");
        maps.RegisterInstancePathMap(key, map);
        try
        {
            var runtime = new CombatRuntime();
            var state = new GameServer().GetPlayerState("17");
            var player = runtime.RegisterPlayer(996, "demo", state, 26893, 144652, 2559, key);
            runtime.UpdatePlayerPredictedLocation2DFixed(player.EntityId, 27899, 144652);
            var blade = new Monster
            {
                EntityId = 32791, ZoneName = room, InstanceKey = key, IsAlive = true, TargetId = player.EntityId,
                PosFixedX = 47360, PosFixedY = 143360, PosFixedZ = 2560, SizeModPercent = 100,
                CollisionRadiusF32 = 1792, CollisionBand = 1, CollisionPriority = 20,
                WeaponRangeF32 = 8 << 8, UnitDescAttackRangeF32 = 8 << 8
            };
            player.MonsterActionTargetMoverMode = 4;
            int distance = AttackDistance(runtime, blade, 0x94DD3366);
            int score = ScoreAttack(runtime, blade, 122 << 8, distance, out int x, out int y);
            foreach (int i in new[] { 9, 10 })
            {
                int centerX = i * 2560 + 1280;
                if (map.GetNodeAtWorldFixed(centerX, 55 * 2560 + 1280) != null
                    || map.GetNodeAtWorldFixed(centerX, 56 * 2560 + 1280)?.ConnectionFlags != 199)
                    throw new InvalidOperationException("The cave transition exposed a steep ledge");
            }
            if (score != 0)
                throw new InvalidOperationException($"Blade search through wall: ({x},{y}) score={score} distance={distance}");
            runtime.UpdatePlayerPredictedLocation2DFixed(player.EntityId, 29408, 144652);
            runtime.UpdatePlayerClientSimulationPositionFixed(player.EntityId, 29408, 144652, 2559);
            distance = AttackDistance(runtime, blade, 0x3E9694BD);
            score = ScoreAttack(runtime, blade, 242 << 8, distance, out x, out y);
            if (score != 93256 || x != 31841 || y != 143360)
                throw new InvalidOperationException($"Blade search after wall: ({x},{y}) score={score} distance={distance}");
            Console.WriteLine("PASS BladeSearchAtWall");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyDebuffResistance()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10004";
        var runtime = new CombatRuntime();
        var instance = runtime.GetRoomRuntime(key);
        instance.Initialize(0x22397615);
        var rng = instance.RoomRng;
        var state = new GameServer().GetPlayerState("17");
        state.InitializeStats("Ranger", 7, "avatar.classes.RangerMale");
        state.WeaponClassId = 3;
        state.WeaponStatsResolved = true;
        var player = runtime.RegisterPlayer(1438, "demo", state, -66011, 169105, 2559, key);
        var spell = SpellDatabase.GetSpell("skills.generic.Blight");
        if (!SpellDatabase.TryResolvePlayerAnimationTiming(spell.AnimationId, state, out int frames, out int trigger)
            || spell.AnimationId != 60 || frames != 20 || trigger != 5)
            throw new InvalidOperationException($"Acidic Blight with crossbow: animation {spell.AnimationId}, frames {frames}, trigger {trigger}");

        while (rng.CallsSinceReseed < 273) rng.Generate();
        Monster Target(uint id) => new Monster
        {
            EntityId = id, Level = 7, IsAlive = true, InstanceKey = key, ZoneName = room,
            CurrentHPWire = 100u << 8, MaxHPWire = 100u << 8, Rng = rng
        };
        foreach (uint id in new uint[] { 33137, 33131, 33143 })
        {
            var target = Target(id);
            runtime.ApplyPlayerSkillModifiers(target, player.EntityId, spell, 1, rng);
            if (target.GetActiveAttributeModifierValue("DEFENSE_RATING_MOD") != -25)
                throw new InvalidOperationException($"Missing defense reduction on {id}");
        }
        var immune = Target(33149);
        immune.Slots.Set(UnitSlot.DamageImmunity, 1);
        runtime.ApplyPlayerSkillModifiers(immune, player.EntityId, spell, 1, rng);
        if (immune.GetActiveAttributeModifierValue("DEFENSE_RATING_MOD") != 0 || rng.CallsSinceReseed != 276)
            throw new InvalidOperationException($"Expected one resistance check per susceptible unit, RNG at {rng.CallsSinceReseed}");
        while (rng.CallsSinceReseed < 286) rng.Generate();
        if (3840 + rng.Generate() % 7937 != 8321)
            throw new InvalidOperationException("The next Warg attack used the wrong damage roll");
        var poisonImmune = Target(33155);
        poisonImmune.Slots.Set(UnitSlot.PoisonResist, 200);
        runtime.ApplyPlayerSkillModifiers(poisonImmune, player.EntityId, spell, 1, rng);
        if (poisonImmune.GetActiveAttributeModifierValue("DEFENSE_RATING_MOD") != 0 || rng.CallsSinceReseed != 287)
            throw new InvalidOperationException("Acidic Blight ignored poison immunity");
        var slow = SpellDatabase.GetSpell("skills.generic.SlowDebuff");
        if (slow.PlayerEffects.Resistance != new SpellEffectResistance(7, 384))
            throw new InvalidOperationException("Slow must use its authored Divine resistance scale");
        Console.WriteLine("PASS DebuffResistance");
    }

    private static void VerifyBlockedTerrainCorner()
    {
        var map = DungeonMazeSpawner.GenerateSnapshot("dungeon01_level02", 1748573618u, 3820899454u,
            "dungeon01_level02_inst10008", generatorLevel: 13).PathMap;
        if (map.GetNodeAtWorldFixed(147200, 144640)?.ConnectionFlags != 64
            || map.GetNodeAtWorldFixed(149760, 147200)?.ConnectionFlags != 15)
            throw new InvalidOperationException("Blocked corner still connects the upper passages");
        Console.WriteLine("PASS BlockedTerrainCorner");
    }

    private static void VerifyRangedSlowExpiry()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10421";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0x513F1);
        var state = new PlayerState();
        state.InitializeStats("Ranger", 17, "avatar.classes.RangerMale");
        var player = runtime.RegisterPlayer(998, "demo", state, -34534, 226546, 2559, key);
        if (!runtime.TryGetCombatTarget(player.EntityId, out var target))
            throw new InvalidOperationException("Missing target for champion");
        var champion = runtime.SpawnMonsterFixed("creatures.whiskers.broodling.Basic.ChampionRanged",
            -32151, 208279, 2559, 1792, zoneName: room, encounterLevelOffset: RecordedAlgernonOffset,
            instanceKey: key, spawnGcTypeOverride: "world.dungeon01.mob.upper.raceA.base_champ5")
            ?? throw new InvalidOperationException("Missing ranged champion");
        champion.TargetId = player.EntityId;
        champion.AttackPending = champion.AttackClientVisible = true;
        champion.AttributeModifiers = [new MonsterAttributeModifier
        {
            Attributes = new() { ["ATTACKSPEEDMOD"] = -20, ["SIZEMOD"] = -33 }
        }];
        uint first = SimulationClock.Advance();
        StartAttack(runtime, champion, target, "ATTACKTARGET2-LOCAL", first);
        void Expect(int hit, int sound)
        {
            if (champion.AttackCommitTick != first + hit || champion.AttackSoundTick != first + sound ||
                champion.WeaponCountdownEndTick != first + 36 || champion.AttackHitResolved)
                throw new InvalidOperationException($"Ranged trigger hit={champion.AttackCommitTick - first}, sound={champion.AttackSoundTick - first}, end={champion.WeaponCountdownEndTick - first}");
        }
        Expect(18, 12);
        for (int tick = 1; tick <= 11; tick++)
        {
            SimulationClock.Advance();
            if (tick == 11) champion.AttributeModifiers.Clear();
            runtime.AdvanceMonsterManipulatorsForEntity(champion.EntityId);
        }
        // Five travel ticks put the hit at +27, after the next companion draw.
        Expect(22, 17);
        for (int tick = 12; tick <= 22; tick++)
        {
            SimulationClock.Advance();
            runtime.AdvanceMonsterManipulatorsForEntity(champion.EntityId);
        }
        var shot = Shots(runtime).Single();
        if (shot.FireTick != first + 22 || shot.StartFixedX != -32384 || shot.StartFixedY != 215094 ||
            shot.VelocityFixedX != -384 || shot.VelocityFixedY != 2008)
            throw new InvalidOperationException($"Champion shot {shot.FireTick - first}, origin {shot.StartFixedX},{shot.StartFixedY}, step {shot.VelocityFixedX},{shot.VelocityFixedY}");
        Console.WriteLine("PASS RangedSlowExpiry");
    }

    private static void VerifyGuardShot()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10005";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0x9D251632);
        var state = new GameServer().GetPlayerState("17");
        var player = runtime.RegisterPlayer(998, "demo", state, 55039, 136945, 2559, key);
        if (!runtime.TryGetCombatTarget(player.EntityId, out var target))
            throw new InvalidOperationException("Missing target for guard");
        var guard = runtime.SpawnMonsterFixed("creatures.humanoid.humanfemale.Basic.Crooked_Guard_Whisker",
            46080, 124160, 2560, 83200, zoneName: room, encounterLevelOffset: RecordedAlgernonOffset, instanceKey: key,
            spawnGcTypeOverride: "world.dungeon01.mob.upper.RaceA.base9")
            ?? throw new InvalidOperationException("Missing Crooked Guard");
        guard.TargetId = player.EntityId;
        StartAttack(runtime, guard, target, "ATTACKTARGET2-START", 2001);
        if (guard.AttackCommitTick != 2003 || guard.AttackSoundTick != 2003 || guard.AttackEndTick != 2017
            || guard.NextAttackTick != 2053 || guard.WeaponProjectileSourceOffsetY != 3 * 256)
            throw new InvalidOperationException($"Guard animation: hit {guard.AttackCommitTick}, sound {guard.AttackSoundTick}, end {guard.AttackEndTick}, next {guard.NextAttackTick}, offset {guard.WeaponProjectileSourceOffsetY}");
        if (!StartShot(runtime, guard, target, 15611, "MON-DAMAGE", "ProcessMonsterAttacks"))
            throw new InvalidOperationException("The guard must launch a ranged shot");
        var shot = Shots(runtime).Single();
        int hitRadius = WeaponUseRuntime.ProjectileCollisionRadiusF32(runtime.ResolvePlayerUnitBehaviorRadiusF32(state), shot.ProjectileSizeF32);
        for (int step = 1; step <= 6; ++step)
        {
            bool contact = WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(
                shot.StartFixedX + step * shot.VelocityFixedX, shot.StartFixedY + step * shot.VelocityFixedY,
                55039, 136945, hitRadius, out _);
            if (contact != (guard.AttackCommitTick + step == 2009))
                throw new InvalidOperationException($"Unexpected contact at step {step}, start ({shot.StartFixedX},{shot.StartFixedY}), velocity ({shot.VelocityFixedX},{shot.VelocityFixedY}), radius {hitRadius}");
        }
        Console.WriteLine("PASS GuardShot");

        guard.WeaponProjectileSourceOffsetX = guard.WeaponProjectileSourceOffsetY = 0;
        guard.AttackCommitTargetFixedInit = true;
        guard.CollisionRadiusF32 = 1280;
        guard.WeaponProjectileSpeedF32 = 240 * 256;
        foreach (var (sx, sy, ax, ay, cx, cy, scale, vx, vy, steps, nextHit) in new[]
        {
            (-18802, 31306, -16580, 54997, -16580, 54997, 100, 23, 254, 10, true),
            (-43409, 86084, -63794, 78507, -63794, 78507, 100, -239, -90, 9, true),
            (-41264, 214947, -21396, 206157, -21396, 206157, 100, 233, -105, 9, true),
            (48889, 157045, 42782, 153835, 42782, 155305, 133, -223, -125, 1, true),
            (57221, 28567, 49911, 14080, 53243, 14534, 133, -118, -226, 6, false)
        })
        {
            guard.PosFixedX = sx;
            guard.PosFixedY = sy;
            guard.SizeModPercent = scale;
            guard.WeaponProjectileSizeF32 = scale == 100 ? 768 : 1536;
            guard.AttackCommitTargetFixedX = ax;
            guard.AttackCommitTargetFixedY = ay;
            int dx = ax - sx, dy = ay - sy;
            if (!StartShot(runtime, guard, target, UnitMover.IntSqrt((long)dx * dx + (long)dy * dy), "MON-DAMAGE", "ProcessMonsterAttacks"))
                throw new InvalidOperationException("Missing boundary shot");
            var boundary = Shots(runtime).Last();
            if (boundary.VelocityFixedX != vx * 8 || boundary.VelocityFixedY != vy * 8)
                throw new InvalidOperationException($"Shot at ({ax},{ay}) moved by {boundary.VelocityFixedX},{boundary.VelocityFixedY}");
            bool Touches(int tick) => WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(
                boundary.StartFixedX + tick * boundary.VelocityFixedX, boundary.StartFixedY + tick * boundary.VelocityFixedY,
                cx, cy, 1280 + boundary.ProjectileSizeF32, out _);
            if (Touches(steps) || Touches(steps + 1) != nextHit)
                throw new InvalidOperationException($"Unexpected contact for ({dx},{dy}) at step {steps}");
        }
        Console.WriteLine("PASS ProjectileContactBoundary");
    }

    private static void VerifyFlingerSearch()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10004";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0x4E0E7008, 0x543FF173, key, generatorLevel: 6);
        var map = scene.PathMap ?? throw new InvalidOperationException("Missing passage in Algernon");
        maps.RegisterInstancePathMap(key, map);
        try
        {
            var runtime = new CombatRuntime();
            var state = new GameServer().GetPlayerState("17");
            var player = runtime.RegisterPlayer(1240, "demo", state, 11061, 131917, 2559, key);
            var flinger = new Monster
            {
                EntityId = 32954, ZoneName = room, InstanceKey = key, IsAlive = true, TargetId = player.EntityId,
                PosFixedX = 34560, PosFixedY = 128000, PosFixedZ = 2560, SizeModPercent = 133,
                CollisionRadiusF32 = 1280, CollisionBand = 1, CollisionPriority = 20,
                FleeRangeF32 = 30 << 8, WeaponRangeF32 = 75 << 8, UnitDescAttackRangeF32 = 75 << 8
            };
            var blade = new Monster
            {
                EntityId = 32948, ZoneName = room, InstanceKey = key, IsAlive = true,
                PosFixedX = 22259, PosFixedY = 131601, PosFixedZ = 2559,
                CollisionRadiusF32 = 1792, CollisionBand = 1, CollisionPriority = 25
            };
            Monsters(runtime).Add(blade.EntityId, blade);
            RegisterEntity(runtime, blade.EntityId, 0);
            // At tick 8066 the first candidate overlaps the other unit. A zero
            // score consumes the tie draw before the next scan.
            int distance = AttackDistance(runtime, flinger, 0x691D25A0);
            int score = ScoreAttack(runtime, flinger, 261 << 8, distance, out int x, out int y);
            if (distance != 10918 || score != 0)
                throw new InvalidOperationException($"Flinger at 8066 selected {distance} ({x},{y}), score {score}");
            runtime.UpdatePlayerPredictedLocation2DFixed(player.EntityId, 9533, 131939);
            runtime.UpdatePlayerClientSimulationPositionFixed(player.EntityId, 9533, 131939, 2559);
            distance = AttackDistance(runtime, flinger, 0xB20FA582);
            score = ScoreAttack(runtime, flinger, 21 << 8, distance, out x, out y);
            if (score != 0)
                throw new InvalidOperationException($"Second flinger candidate at 8071 ({x},{y}) scored {score}");
            distance = AttackDistance(runtime, flinger, 0xC4228FE9);
            score = ScoreAttack(runtime, flinger, 141 << 8, distance, out x, out y);
            if (score != 70046 || x != 3480 || y != 124495)
                throw new InvalidOperationException($"Flinger at 8076 selected ({x},{y}), score {score}");

            // The previous fight in the same room requires an indirect route.
            runtime.UpdatePlayerPredictedLocation2DFixed(player.EntityId, 8962, 134394);
            runtime.UpdatePlayerClientSimulationPositionFixed(player.EntityId, 8962, 134394, 2559);
            distance = AttackDistance(runtime, flinger, 0xB8B4A8F5);
            score = ScoreAttack(runtime, flinger, 161 << 8, distance, out x, out y);
            if (distance != 16294 || score != 102221 || x != 4135 || y != 120320
                || map.CanReachPointFixed(flinger.PosFixedX, flinger.PosFixedY, x, y))
                throw new InvalidOperationException($"Flinger at 2624 selected {distance} ({x},{y}), score {score}");
            flinger.FleeRangeF32 = 0;
            if (AttackDistance(runtime, flinger, 0xB8B4A8F5) != 11174)
                throw new InvalidOperationException("Attack distance without a flee range changed");
            Console.WriteLine("PASS FlingerSearch");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyNpcHealth()
    {
        const string kent = "world.dungeon01.npc.questgiver_l01_c";
        uint hp = GameServer.ResolveNpcMaxHealthWire(kent);
        if (hp != 60u * 256)
            throw new InvalidOperationException($"Sir Kent expected 15360 HP on placement, got {hp}");
        if (GameServer.ResolveNpcMaxHealthWire("world.town.npc.VendorWeapon1") != 60u * 256
            || GameServer.ResolveNpcMaxHealthWire("world.town.npc.TownGuard1") != 60u * 256)
            throw new InvalidOperationException("NPC placement must use the level sent in the unit header");
        Console.WriteLine("PASS NpcHealth");
    }

    private static void VerifyDungeonPreparation()
    {
        const string room = "dungeon01_level01", key = "test-dungeon-preparation";
        var spawner = new ZoneSpawner();
        var work = new TaskCompletionSource<DungeonMazeSpawner.ProceduralDungeonSnapshot>();
        var pending = Preparations(spawner);
        pending.Add(key, new ZoneSpawner.ProceduralSnapshotPreparation { ZoneName = room, LayoutSeed = 17, Task = work.Task });
        if (spawner.PollProceduralSnapshot(room, key, 17) != ZoneSpawner.PreparationState.Pending
            || pending[key].Task != work.Task)
            throw new InvalidOperationException("In-flight generation was replaced");
        work.SetException(new InvalidDataException("Invalid placement"));
        if (spawner.PollProceduralSnapshot(room, key, 17) != ZoneSpawner.PreparationState.Failed
            || pending.ContainsKey(key))
            throw new InvalidOperationException("Failed layout must not retry on each join tick");
        Console.WriteLine("PASS DungeonPreparation");
    }

    private static void VerifyAlgernonEntrance()
    {
        const string room = "dungeon01_level01";
        var snapshot = DungeonMazeSpawner.GenerateSnapshot(room, 0xD4BC721A, 0, "algernon-entrance", generatorLevel: 6);
        if (!snapshot.AnchorsResolved || snapshot.Spawns.Count == 0 || snapshot.PathMap == null)
            throw new InvalidOperationException("Algernon entrance has no playable layout");
        var guard = snapshot.Spawns.Single(s => s.placeholderSource ==
            "tile.level_one_cave_small_squeakeasy_entrance_1s_A.Entities.*[3]");
        var map = snapshot.PathMap;
        if (Math.Abs(guard.PosFixedX - 170 * 256) > 25 * 256 || Math.Abs(guard.PosFixedY + 160 * 256) > 25 * 256
            || !map.IsWalkableFixed(guard.PosFixedX, guard.PosFixedY)
            || !map.IsWalkableFixed(175 * 256, -15 * 256)
            || map.CanPathToFixed(175 * 256, -15 * 256, guard.PosFixedX, guard.PosFixedY))
            throw new InvalidOperationException($"Squeakeasy guard outside the closed chamber at {guard.PosFixedX},{guard.PosFixedY}");
        Console.WriteLine("PASS AlgernonEntrance");
    }

    private static void VerifyMeleeDisplacement()
    {
        const string room = "dungeon00_level03_boss";
        var runtime = new CombatRuntime();
        var instance = runtime.GetRoomRuntime(room);
        instance.Initialize(0xB85052C5);
        var rng = instance.RoomRng;
        for (int i = 0; i < 1488; i++) rng.Generate();
        var player = new CombatPlayer
        {
            EntityId = 1058, InstanceKey = room, IsAlive = true,
            PosFixedX = -8907, PosFixedY = -218858, PlayerState = new PlayerState()
        };
        Actors(runtime).Add(player.EntityId, player);
        var pup = new Monster
        {
            EntityId = 33473, Name = "Dew Valley Pup", Level = 1, ZoneName = room, InstanceKey = room,
            PosFixedX = -11887, PosFixedY = -216122, PosFixedZ = 10239, MaxHPWire = 15360, CurrentHPWire = 10256,
            Behavior = new DungeonRunners.Combat.Behavior.MonsterBehavior2()
        };
        uint roll = ApplyReaction(runtime, rng, "player-weapon", pup, pup.MaxHPWire, pup.CurrentHPWire, 5104, 100, 7,
            player.EntityId, "WeaponUseState");
        if (roll != 0xB31A3C28 || pup.DamageReactionActionId != 0x0A || rng.CallsSinceReseed != 1490)
            throw new InvalidOperationException($"Unexpected melee reaction {roll:X8} action={pup.DamageReactionActionId}");
        for (int step = 1; step <= 6; step++)
        {
            SimulationClock.Advance();
            StepReaction(runtime, pup, rng);
            if (pup.PosFixedX != -11887 - 373 * step || pup.PosFixedY != -216122 + 346 * step)
                throw new InvalidOperationException($"Melee knockback step {step}: {pup.PosFixedX},{pup.PosFixedY} heading={pup.DamageReactionHeadingFixed}");
        }
        Console.WriteLine("PASS MeleeDisplacement");
        // The recovery message is posted on update seven and delivered after 30 full updates.
        for (int step = 7; step <= 38; step++)
        {
            SimulationClock.Advance();
            StepReaction(runtime, pup, rng);
            if (runtime.IsMonsterDamageReactionActive(pup) != (step < 38))
                throw new InvalidOperationException($"Unexpected melee knockback recovery on update {step}");
        }
        if (rng.CallsSinceReseed != 1490)
            throw new InvalidOperationException("Knockback recovery consumed room randomness");
        Console.WriteLine("PASS KnockbackRecovery");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_pendingSpells")]
    private static extern ref System.Collections.Concurrent.ConcurrentQueue<GameServer.PendingSpell> Spells(GameServer server);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ApplyPendingPlayerUsePositionActionInputs")]
    private static extern void AdmitPositionCasts(GameServer server, uint tick);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "DiscardPendingPlayerSpellBehaviorAction")]
    private static extern int CancelPendingCast(GameServer server, RRConnection conn, long preserve, string source);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_connections")]
    private static extern ref ConnectionRegistry Registry(GameServer server);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "AdvancePlayerUseTargetActionSlot")]
    private static extern void AdvanceTargetSlot(GameServer server, uint entityId, uint tick);

    private static void VerifyFireBoltDuringApproach()
    {
        const string room = "dungeon01_level01_inst1";
        var server = new GameServer();
        var conn = new RRConnection(1, null, null)
        {
            IsConnected = true, IsSpawned = true, LoginName = "demo", RuntimeInstanceKey = room,
            Avatar = new GCObject { Id = 996 }, UnitBehaviorId = 1027, HasActiveUseTarget = true,
            ActiveUseTargetId = 32798, ActiveUseTargetSessionId = 1, ActiveUseTargetComponentId = 1027,
            ActiveUseTargetFlags = 10, PlayerPosFixedX = 48964, PlayerPosFixedY = 169976, PlayerPosFixedZ = 2559,
            UseTargetMovingActive = true, UseTargetMovingActionMirrored = true, UseTargetMovingMoverActive = true
        };
        Registry(server).Add(conn);
        var state = server.GetPlayerState("1");
        state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
        state.WeaponClassId = 5;
        state.WeaponStatsResolved = true;
        uint before = state.CurrentManaWire;
        var input = new GameServer.PendingSpell
        {
            Conn = conn, State = state, InstanceKey = room, Sequence = 1, EffectLevel = 1, ManipId = 2,
            Spell = SpellDatabase.GetSpell("skills.generic.FireBolt"), ComponentId = 1027, UseFlags = 105,
            AimFixedX = 47360, AimFixedY = 157440, ActionAimFixedZ = 2560, ActionReceiveTick = 2501,
            ActionAdmissionSequence = 1, ActionResponseWriterTick = 2504,
            ActionResponseSimulationApplyTick = 2504, ActionResponseSessionId = 2, ProjectileDelayTicks = 30
        };
        Spells(server).Enqueue(input);
        AdmitPositionCasts(server, 2504);
        AdvanceTargetSlot(server, 996, 2504);
        if (conn.HasActiveUseTarget || conn.UseTargetMovingActive || conn.UsePositionActionMirrored
            || state.CurrentManaWire != before || conn.PendingClientControlReset)
            throw new InvalidOperationException("The pending Fire Bolt must stop the approach before movement, without firing yet");
        if (CancelPendingCast(server, conn, 0, "test") != 1)
            throw new InvalidOperationException("Replacing the approach lost the queued Fire Bolt");

        // Test timing separately from the persisted resource transaction.
        input.SchedulePositionCast(2505, startsAfterSkillsChild: true);
        if (input.FireTick != 2511)
            throw new InvalidOperationException($"Expected Fire Bolt on tick 2511, got {input.FireTick}");
        Console.WriteLine("PASS FireBoltDuringApproach");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "QueuePendingClientActionInputBatch")]
    private static extern void QueueInput(GameServer server, RRConnection conn, IReadOnlyList<byte[]> messages,
        uint writerTick, uint updateSerial);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ApplyPendingClientActionInputBatches")]
    private static extern void AdmitActions(GameServer server, uint tick);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "HandleLocalPlayerDeath")]
    private static extern void PlayerDeath(GameServer server, RRConnection conn, Monster monster, CombatPlayer target, uint hpWire);

    private static (GameServer, RRConnection, PlayerState, Action<byte, uint>) CreateFireBoltScenario()
    {
        const string room = "dungeon01_level01_inst1";
        var server = new GameServer();
        var conn = new RRConnection(1, null, null)
        {
            IsConnected = true, IsSpawned = true, LoginName = "demo", RuntimeInstanceKey = room,
            Avatar = new GCObject { Id = 996 }, UnitBehaviorId = 1027, UsePositionActionMirrored = true,
            PlayerPosFixedX = 123991, PlayerPosFixedY = 195305, PlayerPosFixedZ = 2559
        };
        Registry(server).Add(conn);
        var state = server.GetPlayerState("1");
        state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
        state.WeaponClassId = 5;
        state.WeaponStatsResolved = true;
        void QueueBolt(byte session, uint tick)
        {
            Spells(server).Enqueue(new GameServer.PendingSpell
            {
                Conn = conn, State = state, InstanceKey = room, Sequence = session,
                Spell = SpellDatabase.GetSpell("skills.generic.FireBolt"), ComponentId = 1027, UseFlags = 105,
                AimFixedX = 125892, AimFixedY = 198609, ActionAimFixedZ = 2560,
                ActionAdmissionSequence = session, ActionResponseWriterTick = tick,
                ActionResponseSimulationApplyTick = tick, ActionResponseSessionId = session,
                // Exercise scheduling independently of the character's persistent resource transaction.
                SkillUseCommitted = true
            });
            QueueInput(server, conn, [[0x35, 0x03, 0x04, 0x51, session]], tick, session);
        }
        return (server, conn, state, QueueBolt);
    }

    private static void VerifyFireBoltAtDeath()
    {
        var (server, conn, state, QueueBolt) = CreateFireBoltScenario();

        conn.UsePositionActionMirrored = false;
        QueueBolt(3, 51341);
        AdmitActions(server, 51341);
        if (!Spells(server).TryPeek(out var released) || released.Sequence != 3)
            throw new InvalidOperationException("Expected a Fire Bolt in preparation");
        released.Sequence = 2;
        released.ProjectileSubEntityRegistered = true;
        Spells(server).Enqueue(released);
        QueueBolt(4, 51342);
        AdmitActions(server, 51342);
        state.TakeQueriedDamage(state.CurrentHPWire);
        conn.UnitBehaviorId = 0;
        PlayerDeath(server, conn, null, null, 0);
        if (!Spells(server).TryDequeue(out var flight) || flight.Sequence != 2 || !Spells(server).IsEmpty
            || conn.UsePositionActionMirrored || CancelPendingCast(server, conn, 0, "test") != 0)
            throw new InvalidOperationException("Death must cancel waiting and winding-up casts but preserve projectiles in flight");

        conn.UnitBehaviorId = 1027;
        uint mana = state.CurrentManaWire;
        QueueBolt(5, 51348);
        AdmitActions(server, 51351);
        if (!Spells(server).IsEmpty || conn.UsePositionActionMirrored || state.CurrentManaWire != mana
            || CancelPendingCast(server, conn, 0, "test") != 0)
            throw new InvalidOperationException("A late Fire Bolt after death must not claim a slot, spend mana or launch");
        Console.WriteLine("PASS FireBoltAtDeath");
    }

    private static void VerifyFireBoltInterruptedByCharge()
    {
        var (server, conn, state, queueBolt) = CreateFireBoltScenario();
        queueBolt(24, 3804);
        AdmitActions(server, 3804);
        if (!Spells(server).IsEmpty)
            throw new InvalidOperationException("Expected Fire Bolt to wait for the busy action");

        uint mana = state.CurrentManaWire;
        conn.Knockback.Schedule(53, 90);
        AdmitActions(server, 3812);
        conn.UsePositionActionMirrored = false;
        while (conn.Knockback.Active)
            conn.Knockback.TryStep(113827, 153599, out _, out _);
        while (conn.Knockback.BlocksActions)
            conn.Knockback.AdvanceRecovery();
        AdmitActions(server, 3848);
        if (!Spells(server).IsEmpty || conn.UsePositionActionMirrored || state.CurrentManaWire != mana
            || CancelPendingCast(server, conn, 0, "test") != 0)
            throw new InvalidOperationException("Pre-charge Fire Bolt resumed after knockback recovery");
        Console.WriteLine("PASS FireBoltInterruptedByCharge");
    }

    private static void VerifyFireBoltOnSlotRelease()
    {
        var (server, conn, state, QueueBolt) = CreateFireBoltScenario();

        QueueBolt(3, 2840);
        AdmitActions(server, 2840);
        if (!Spells(server).IsEmpty)
            throw new InvalidOperationException("Fire Bolt fired while the previous action occupied the slot");
        conn.UsePositionActionMirrored = false;
        QueueBolt(4, 2844);
        AdmitActions(server, 2844);
        if (!Spells(server).TryDequeue(out var direct) || direct.Sequence != 4 || direct.StartsAfterSkillsChild
            || direct.FireTick != 2849 || CancelPendingCast(server, conn, 0, "test") != 0)
            throw new InvalidOperationException($"New Fire Bolt must supersede the waiting cast at release, got {direct.Sequence}/{direct.FireTick}");

        QueueBolt(5, 2852);
        AdmitActions(server, 2852);
        conn.UsePositionActionMirrored = false;
        AdmitActions(server, 2864);
        if (!Spells(server).TryDequeue(out var queued) || queued.Sequence != 5 || !queued.StartsAfterSkillsChild
            || queued.FireTick != 2870 || !Spells(server).IsEmpty)
            throw new InvalidOperationException("An uncontested queued Fire Bolt must start after the skill update");
        Console.WriteLine("PASS FireBoltOnSlotRelease");
    }

    private static void VerifyQueuedPositionCast()
    {
        const string room = "dungeon00_level02_inst1";
        var server = new GameServer();
        var conn = new RRConnection(1, null, null)
        {
            IsConnected = true, IsSpawned = true, LoginName = "demo", RuntimeInstanceKey = room,
            Avatar = new GCObject { Id = 986 }, HasActiveUseTarget = true, ActiveUseTargetId = 33185,
            ActiveUseTargetFlags = 10, PlayerPosFixedX = -61188, PlayerPosFixedY = 61513
        };
        var state = server.GetPlayerState("1");
        state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
        state.WeaponClassId = 5;
        state.WeaponStatsResolved = true;
        var input = new GameServer.PendingSpell
        {
            Conn = conn, State = state, InstanceKey = room, Sequence = 21,
            Spell = SpellDatabase.GetSpell("skills.generic.FireBolt"), ComponentId = 1017, UseFlags = 105,
            AimFixedX = -62720, AimFixedY = 65280, ActionReceiveTick = 9937,
            ActionAdmissionSequence = 13, ActionResponseWriterTick = 9940,
            ActionResponseSimulationApplyTick = 9940, ActionResponseSessionId = 10, ProjectileDelayTicks = 30
        };
        uint before = state.CurrentManaWire;
        Spells(server).Enqueue(input);
        AdmitPositionCasts(server, 9940);
        if (!Spells(server).IsEmpty || conn.UsePositionActionMirrored || state.CurrentManaWire != before
            || CancelPendingCast(server, conn, 0, "test") != 1)
            throw new InvalidOperationException("The waiting Fire Bolt must be cancelable without spending mana or firing");
        conn.HasActiveUseTarget = false;
        conn.Knockback.Schedule(79, 90);
        input.ActionResponseId = 0;
        Spells(server).Enqueue(input);
        AdmitPositionCasts(server, 9940);
        if (!Spells(server).IsEmpty || conn.UsePositionActionMirrored || state.CurrentManaWire != before
            || CancelPendingCast(server, conn, 0, "test") != 0)
            throw new InvalidOperationException("Stale Fire Bolt was queued during Charge");
        input.ActionResponseId = 1;
        Spells(server).Enqueue(input);
        AdmitPositionCasts(server, 9940);
        if (!Spells(server).IsEmpty || conn.UsePositionActionMirrored || state.CurrentManaWire != before
            || CancelPendingCast(server, conn, 0, "test") != 1)
            throw new InvalidOperationException("Current Fire Bolt was lost during Charge");
        Console.WriteLine("PASS PositionCastAfterCharge");
        input.SchedulePositionCast(9943, startsAfterSkillsChild: true);
        if (input.FireTick != 9949 || input.DueTick != 9980 || !input.StartsAfterSkillsChild)
            throw new InvalidOperationException($"Queued Fire Bolt timing {input.FireTick}/{input.DueTick}");
        input.SchedulePositionCast(9940, startsAfterSkillsChild: false);
        if (input.FireTick != 9945 || input.DueTick != 9976 || input.StartsAfterSkillsChild)
            throw new InvalidOperationException("A direct Fire Bolt acquired a promotion frame");
        Console.WriteLine("PASS QueuedPositionCast");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TryExecuteMonsterTargetActiveSkillEffect")]
    private static extern bool ApplyTargetSkill(CombatRuntime runtime, Monster monster, CombatTarget target,
        int distance, string marker, string source, out bool handled, out bool shifted, out bool deferred);

    private static void VerifySuccessiveCharges()
    {
        const string room = "dungeon01_level01_inst1";
        var runtime = new CombatRuntime();
        var instance = runtime.GetRoomRuntime(room);
        instance.Initialize(0x3B423C87);
        var rng = instance.RoomRng;
        for (int i = 0; i < 766; ++i) rng.Generate();
        var state = new PlayerState();
        state.InitializeStats("Ranger", 7, "avatar.classes.RangerMale");
        state.SetCurrentHPDeferClamp(197109);
        var ranger = new CombatPlayer
        {
            EntityId = 1361, Name = "Ranger", PlayerState = state, InstanceKey = room,
            PosFixedX = 63501, PosFixedY = 114396, ClientSimulationPosFixedX = 63501, ClientSimulationPosFixedY = 114396, IsAlive = true
        };
        var champion = new Monster
        {
            EntityId = 32917, Name = "Warg Champion", Level = 8, InstanceKey = room,
            GCType = "creatures.forestCreatures.Warg.Basic.Champion", SizeModPercent = 125, HeadingFixed = 267 << 8,
            PosFixedX = 52127, PosFixedY = 114889, DamageModPercent = 220,
            UsePrimaryActiveSkillThisAttack = true, PrimaryActiveSkillPath = "skills.creature.CreatureCharge"
        };
        champion.Slots.Set(UnitSlot.DamageMod, 120);
        champion.Slots.Set(UnitSlot.DpsModifier, 256);
        var blade = new Monster
        {
            EntityId = 32923, Name = "Whisker Blademaster", Level = 6, InstanceKey = room,
            PosFixedX = 59422, PosFixedY = 107652, WeaponDamageF32 = 256, DamageVolatilityF32 = 128,
            DamageModPercent = 110, UsePrimaryActiveSkillThisAttack = true,
            PrimaryActiveSkillPath = "creatures.whiskers.blademaster.base.Whisker_BlademasterBase_Grunt.Manipulators.Skill1"
        };
        blade.Slots.Set(UnitSlot.AttackRating, 1999);
        blade.Slots.Set(UnitSlot.DamageMod, 10);
        blade.Slots.Set(UnitSlot.DpsModifier, 256);

        void Charge(Monster attacker, int distance, uint hp, int draws)
        {
            attacker.SelectedActiveSkill = new MonsterActiveSkillRuntime
            {
                Path = attacker.PrimaryActiveSkillPath, SkillLevel = 1, AnimationId = attacker == champion ? 10 : 12
            };
            if (!ApplyTargetSkill(runtime, attacker, ranger, distance, "MON-SKILL", "ActiveSkill::update",
                    out bool handled, out bool shifted, out bool deferred)
                || !handled || !shifted || deferred || state.CurrentHPWire != hp || rng.CallsSinceReseed != draws)
                throw new InvalidOperationException($"{attacker.Name} charge: HP={state.CurrentHPWire}, draw={rng.CallsSinceReseed}");
        }
        CombatRuntime.PlayerStunActionResolved impact = null;
        runtime.OnPlayerStunActionResolved += (source, _, action) =>
        {
            if (source == champion) impact = action;
        };
        Charge(champion, 11385, 183285, 769);
        if (impact == null || impact.StrengthWire != 90 || impact.HeadingWire != 267)
            throw new InvalidOperationException($"Unexpected Warg impact strength={impact?.StrengthWire} heading={impact?.HeadingWire}");
        void CheckMotion(uint seed, string key, ushort heading, int x, int y, int dx, int dy, int steps)
        {
            var scene = DungeonMazeSpawner.GenerateSnapshot("dungeon01_level01", seed, 0, key, generatorLevel: 6);
            var map = scene.PathMap ?? throw new InvalidOperationException("Missing knockback map");
            var conn = new RRConnection(1, null, null);
            conn.Knockback.Schedule(heading, impact.StrengthWire);
            for (int step = 1; step <= steps; step++)
            {
                if (!conn.Knockback.TryStep(x, y, out int nextX, out int nextY))
                    throw new InvalidOperationException("Warg displacement ended early");
                map.CastGroundRayFixed(x, y, 2559, nextX, nextY, out int groundX, out int groundY, out _);
                if (groundX != x + dx || groundY != y + dy)
                    throw new InvalidOperationException($"Unexpected displacement in {key}, step {step}: {groundX},{groundY}");
                x = groundX;
                y = groundY;
            }
        }
        CheckMotion(0xB8C82FBB, "ranger-charge", impact.HeadingWire, 63501, 114396, 763, -39, 3);
        Charge(blade, 7876, 174213, 775);

        instance.Initialize(0x92FBC798);
        rng = instance.RoomRng;
        for (int i = 0; i < 328; i++) rng.Generate();
        var fighterState = new PlayerState();
        fighterState.InitializeStats("Fighter", 7, "avatar.classes.FighterMale");
        fighterState.SetCurrentHPDeferClamp(316672);
        var fighter = new CombatPlayer
        {
            EntityId = 1715, Name = "Fighter", PlayerState = fighterState, InstanceKey = room, IsAlive = true,
            PosFixedX = 20206, PosFixedY = 130758, ClientSimulationPosFixedX = 20206, ClientSimulationPosFixedY = 130758
        };
        champion.PosFixedX = 31661;
        champion.PosFixedY = 126812;
        champion.HeadingFixed = 72 << 8;
        impact = null;
        if (!ApplyTargetSkill(runtime, champion, fighter, 12072, "MON-SKILL", "ActiveSkill::update",
                out bool used, out bool damaged, out bool queued)
            || !used || !damaged || queued || fighterState.CurrentHPWire != 303616 || rng.CallsSinceReseed != 331
            || impact == null || impact.StrengthWire != 90 || impact.HeadingWire != 71)
            throw new InvalidOperationException($"Warg charge against Fighter: HP={fighterState.CurrentHPWire}, draw={rng.CallsSinceReseed}, heading={impact?.HeadingWire}");
        CheckMotion(0xA0D86317, "fighter-charge", impact.HeadingWire, 20206, 130758, -725, 248, 6);
        Console.WriteLine("PASS SuccessiveCharges");
    }

    private static void VerifyLethalWeaponDamageAdds()
    {
        const string room = "dungeon01_level01_inst10014";
        var runtime = new CombatRuntime();
        var rng = new MersenneTwister(0x517AB996);
        for (int i = 0; i < 445; ++i) rng.Generate();
        var target = new Monster
        {
            EntityId = 33034, Name = "Whisker Blademaster", Level = 6, InstanceKey = room, Rng = rng,
            MaxHPWire = 170240, CurrentHPWire = 4863, IsAlive = true
        };
        var attack = new WeaponDamageResult
        {
            IsHit = true, WeaponClassId = 3, DamageTypeId = 1, AttackerLevel = 7,
            DamageWire = 13491, TotalDamageWire = 14003,
            DamageAdds = [new WeaponDamageEvent { Element = "Divine", DamageTypeId = 7, DamageWire = 512 }]
        };
        if (!runtime.ApplyPlayerWeaponDamageToMonsterWire(target, attack, "RangedProjectile", out uint before,
                out uint after, out bool died, out uint reaction, rng, "player-projectile")
            || !died || before != 4863 || after != 0 || target.CurrentHPWire != 0 || target.IsAlive || reaction != 0)
            throw new InvalidOperationException("The secondary damage changed the lethal primary hit");
        if (rng.CallsSinceReseed != 447 || rng.Generate() != 0x70FA9F21)
            throw new InvalidOperationException($"Divine damage did not check resistance on the lethal hit, draw={rng.CallsSinceReseed}");
        Console.WriteLine("PASS LethalWeaponDamageAdds");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ResolveMonsterSpellProjectileImpact")]
    private static extern void ResolveImpact(CombatRuntime runtime, PendingMonsterProjectileImpact shot,
        CombatTarget target, int distance, (int X, int Y, int Z) point);

    private static void VerifyOrokPoisonImpact()
    {
        const string room = "dungeon01_level01_off1a", key = "orok-poison";
        var runtime = new CombatRuntime();
        var instance = runtime.GetRoomRuntime(key);
        instance.Initialize(0x7C4A09D4);
        var state = new PlayerState();
        state.InitializeStats("Ranger", 8, "avatar.classes.RangerMale");
        var player = runtime.RegisterPlayer(1493, "ranger", state, -147148, -52467, 7680, key);
        if (!runtime.TryGetCombatTarget(player.EntityId, out var target))
            throw new InvalidOperationException("Missing target for Orok bolt");
        // Preserve the recorded level-6 attacker against the level-8 target.
        ZoneSpawner.Instance.FreezeScaling(key, DungeonScaling.Resolve(room, 6).Value);
        var caster = runtime.SpawnMonsterFixed("creatures.oroks.orokShaman.Poison.Grunt",
            -138240, -61440, 7680, zoneName: room, encounterDifficultyF32: 64, instanceKey: key)
            ?? throw new InvalidOperationException("Missing Orok Mystic");
        caster.TargetId = player.EntityId;
        caster.PrimaryActiveSkillPath = "creatures.oroks.orokShaman.Poison.Grunt.Manipulators.CreatureBolt";
        caster.SelectedActiveSkill = new MonsterActiveSkillRuntime
            { Path = caster.PrimaryActiveSkillPath, SkillLevel = 1, AnimationId = 61 };
        caster.UsePrimaryActiveSkillThisAttack = true;
        if (!ApplyTargetSkill(runtime, caster, target, 12647, "MON-SKILL", "ActiveSkill::update",
            out bool handled, out bool shifted, out bool deferred) || !handled || shifted || !deferred)
            throw new InvalidOperationException("Orok poison projectile was not queued");
        var shot = Shots(runtime).Single();
        var rng = instance.RoomRng;
        void VerifyImpact(int start, int end, uint expectedDamage)
        {
            while (rng.CallsSinceReseed < start) rng.Generate();
            uint before = target.CurrentHPWire;
            ResolveImpact(runtime, shot, target, 7424, (-146873, -52807, 10665));
            uint damage = before - target.CurrentHPWire;
            if (rng.CallsSinceReseed != end || damage != expectedDamage)
                throw new InvalidOperationException($"Poison impact at {start}: damage {damage}, RNG {rng.CallsSinceReseed}, levels {caster.Level}/{target.Level}");
        }
        // The school check precedes damage and reaction. A resisted bolt stops after that check.
        VerifyImpact(67, 70, 15u << 8);
        VerifyImpact(78, 79, 0);
        ZoneSpawner.Instance.ResetZone(key);
        Console.WriteLine("PASS OrokPoisonImpact");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ValidateMonsterAttackTarget2Action")]
    private static extern bool CanAttackTarget(CombatRuntime runtime, Monster source);

    private static void VerifyConsumableBuyPrices()
    {
        static void CheckPrice(string item, int level, int quantity, uint expected)
        {
            var offer = new MerchantItemRuntimeData
            {
                gcType = "items.consumables.Consumable_" + item,
                level = 1, quantity = quantity, rarity = ItemRarity.Normal
            };
            uint actual = MerchantRuntime.ConsumableBuyPrice(offer, level, "member_");
            if (actual != expected)
                throw new InvalidOperationException($"{quantity} x {item} at level {level} cost {actual}, expected {expected}");
        }
        CheckPrice("MinorHealthPotion", 8, 1, 70);
        CheckPrice("MinorHealthPotion", 7, 1, 61);
        CheckPrice("MinorManaPotion", 8, 3, 210);
        CheckPrice("TownPortal", 8, 1, 100);
        Console.WriteLine("PASS ConsumableBuyPrices");
    }

    private static void VerifyOrokScoutTiming()
    {
        const string room = "dungeon01_level01_off1a", key = "orok-scout";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0x12u);
        var scout = runtime.SpawnMonsterFixed("creatures.oroks.orokRunt.Poison.Grunt",
            -268800, 55040, -2560, zoneName: room, encounterDifficultyF32: 64, instanceKey: key)
            ?? throw new InvalidOperationException("Missing Orok Scout");
        if (!scout.WeaponUsesProjectile || scout.WeaponShotType != 0 || !scout.AttackFrameResolved[0]
            || scout.AttackTotalFrames[0] != 30 || scout.AttackHitFrames[0] != 15 || scout.AttackSoundFrames[0] != 15)
            throw new InvalidOperationException($"Scout shot timing {scout.WeaponUsesProjectile}/{scout.WeaponShotType}: {scout.AttackTotalFrames[0]}/{scout.AttackHitFrames[0]}/{scout.AttackSoundFrames[0]}");
        var state = new PlayerState();
        state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
        var mage = runtime.RegisterPlayer(1135, "mage", state, -267747, 77488, -2560, key);
        var caster = runtime.SpawnMonsterFixed("creatures.oroks.orokShaman.Poison.Grunt",
            -266240, 46080, -2560, zoneName: room, instanceKey: key)
            ?? throw new InvalidOperationException("Missing Orok Mystic");
        scout.TargetId = caster.TargetId = mage.EntityId;
        if (!CanAttackTarget(runtime, scout) || CanAttackTarget(runtime, caster))
            throw new InvalidOperationException($"Unexpected basic attack eligibility: Scout={CanAttackTarget(runtime, scout)}, Mystic={CanAttackTarget(runtime, caster)}");
        Console.WriteLine("PASS OrokScoutTiming");
    }

    private static void VerifyOrokProjectileLaunch()
    {
        const string room = "dungeon01_level01_off1a", key = "orok-attack";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0x7E2E68C7);
        var state = new PlayerState();
        state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
        var mage = runtime.RegisterPlayer(1135, "mage", state, -241909, 29416, 2559, key);
        if (!runtime.TryGetCombatTarget(mage.EntityId, out var target))
            throw new InvalidOperationException("Missing mage for Orok bolt");
        var caster = runtime.SpawnMonsterFixed("creatures.oroks.orokShaman.Poison.Grunt",
            -235777, 48638, 2559, 41728, zoneName: room, instanceKey: key)
            ?? throw new InvalidOperationException("Missing Orok Mystic");
        caster.TargetId = mage.EntityId;
        caster.PrimaryActiveSkillPath = "creatures.oroks.orokShaman.Poison.Grunt.Manipulators.CreatureBolt";
        var bolt = new MonsterActiveSkillRuntime { Path = caster.PrimaryActiveSkillPath, SkillLevel = 1, AnimationId = 61 };
        caster.SelectedActiveSkill = bolt;
        caster.UsePrimaryActiveSkillThisAttack = true;
        if (!ApplyTargetSkill(runtime, caster, target, 20180, "MON-SKILL", "ActiveSkill::update",
                out bool handled, out bool shifted, out bool deferred) || !handled || shifted || !deferred)
            throw new InvalidOperationException("Orok bolt was not queued");
        // At 163 degrees animation 161 adds (-1162, -4710, 3072) in fixed units.
        // The projectile then travels five units before the first update, without terrain clipping here.
        var shot = Shots(runtime).Single();
        if ((shot.StartFixedX, shot.StartFixedY, shot.StartFixedZ) != (-235777 - 1162 - 410, 48638 - 4710 - 1205, 2559 + 3072)
            || (shot.VelocityFixedX, shot.VelocityFixedY, shot.VelocityFixedZ) != (-492, -1446, 0))
            throw new InvalidOperationException($"Orok bolt origin=({shot.StartFixedX},{shot.StartFixedY},{shot.StartFixedZ}) velocity=({shot.VelocityFixedX},{shot.VelocityFixedY},{shot.VelocityFixedZ})");
        Console.WriteLine("PASS OrokProjectileLaunch");
    }

    private static void VerifySoulRendRating()
    {
        // The melee specialization and Soul Rend apply to the same base rating.
        var fighter = new PlayerState();
        fighter.InitializeStats("Fighter", 7, "avatar.classes.FighterMale");
        fighter.Agility = 16;
        fighter.MeleeAttackRatingModPercent = 100;
        var spell = SpellDatabase.GetSpell("skills.generic.DivineMeleeAttack");
        var target = new Monster
        {
            EntityId = 32787, Name = "Broodling", Level = 10, MaxHPWire = 1233152, CurrentHPWire = 268321,
            InstanceKey = "dungeon01_level01_inst1"
        };
        target.Slots.Set(UnitSlot.DefenseRating, 196);
        var rng = new MersenneTwister(0x8E65019C);
        for (int i = 0; i < 2937; i++) rng.Generate();
        if (DamageResolver.ResolveAvatarAttackRating(fighter) != 448 || spell.ARModMin != 25)
            throw new InvalidOperationException("Unexpected melee specialization or Soul Rend bonus");
        var apply = typeof(GameServer).GetMethod("ApplySpellWeaponDamageEffect",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var result = apply.Invoke(new GameServer(), [null, fighter, spell, target, rng, 1, "SPELL"]);
        int Field(string key) => (int)result.GetType().GetField(key).GetValue(result);
        if (Field("AttackRating") != 504 || Field("HitThreshold") != 14592 || Field("HitRoll") != 15096
            || rng.CallsSinceReseed != 2939 || target.CurrentHPWire != 268321 || rng.Generate() != 0xED1E22B0)
            throw new InvalidOperationException($"Soul Rend at level 7 vs 10: AR={Field("AttackRating")}, threshold={Field("HitThreshold")}, roll={Field("HitRoll")}, draw={rng.CallsSinceReseed}, HP={target.CurrentHPWire}");
        Console.WriteLine("PASS SoulRendRating");
    }

    private static void VerifyBlademasterCharge()
    {
        const string room = "dungeon00_level03_inst1";
        var runtime = new CombatRuntime();
        var instance = runtime.GetRoomRuntime(room);
        instance.Initialize(0xCBCEC047);
        var rng = instance.RoomRng;
        for (int i = 0; i < 280; ++i) rng.Generate();

        var state = new PlayerState();
        state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
        state.SetCurrentHPDeferClamp(148480);
        var mage = new CombatPlayer
        {
            EntityId = 1235, Name = "Mage", PlayerState = state, InstanceKey = room,
            PosFixedX = 39715, PosFixedY = 21758, IsAlive = true
        };
        var enemy = new Monster
        {
            EntityId = 33945, Name = "Whisker Blademaster", Level = 2, InstanceKey = room,
            PosFixedX = 32304, PosFixedY = 27388, WeaponDamageF32 = 256, DamageVolatilityF32 = 128,
            UsePrimaryActiveSkillThisAttack = true,
            PrimaryActiveSkillPath = "creatures.whiskers.blademaster.base.Whisker_BlademasterBase_Grunt.Manipulators.Skill1"
        };
        enemy.Slots.Set(UnitSlot.AttackRating, 499);
        enemy.Slots.Set(UnitSlot.DamageMod, 10);
        enemy.Slots.Set(UnitSlot.DpsModifier, 256);
        bool knockedBack = false;
        runtime.OnPlayerStunActionResolved += (_, _, _) => knockedBack = true;
        // The charge consumes hit, block, damage, resistance and stun rolls. No damage reaction.
        if (!ApplySkill(runtime, enemy, mage, 9306, "MON-SKILL", "ActiveSkill::update", out bool handled, out bool shifted)
            || !handled || shifted || state.CurrentHPWire != 148480 || knockedBack || rng.CallsSinceReseed != 285)
            throw new InvalidOperationException($"Charge at level 7 vs 2: HP={state.CurrentHPWire}, knockback={knockedBack}, RNG={rng.CallsSinceReseed}");
        if (rng.Generate() != 0x41FB6DA4 || rng.Generate() != 0x0E5D0D81)
            throw new InvalidOperationException("The charge consumed the next Shadow Lightning rolls");
        Console.WriteLine("PASS BlademasterCharge");
    }

    private static void VerifyChainResistance()
    {
        var spell = SpellDatabase.GetSpell("skills.generic.ShadowLightning");
        var first = new GameServer.PendingChainSpell { Spell = spell, RemainingChains = spell.NumChains };
        first.ScheduleAfterImpact(14413, GameServer.SpellImpact.Resisted);
        if (!first.WaitingForExpiry || first.DueTick != 14443)
            throw new InvalidOperationException("Resisted Shadow Lightning still forks from the primary target");

        var later = new GameServer.PendingChainSpell { Spell = spell, RemainingChains = spell.NumChains };
        later.ScheduleAfterImpact(14413, GameServer.SpellImpact.Applied);
        if (later.WaitingForExpiry || later.DueTick != 14416 || later.RemainingChains != 4)
            throw new InvalidOperationException("A landed chain must fork after its authored delay");
        later.ScheduleAfterImpact(14416, GameServer.SpellImpact.Resisted);
        if (!later.WaitingForExpiry || later.DueTick != 14446)
            throw new InvalidOperationException("The secondary resistance created another bounce");

        var other = new GameServer.PendingChainSpell
        {
            Spell = new SpellData { ChainDelayTicks = 2, ChainLifespanTicks = 10 }, RemainingChains = 2
        };
        other.ScheduleAfterImpact(100, GameServer.SpellImpact.Resisted);
        if (other.WaitingForExpiry || other.DueTick != 102)
            throw new InvalidOperationException("An uninterrupted projectile ended prematurely");
        other.ScheduleAfterImpact(102, GameServer.SpellImpact.Applied);
        if (!other.WaitingForExpiry || other.DueTick != 112)
            throw new InvalidOperationException("Last branch lifetime changed");
        Console.WriteLine("PASS ChainResistance");
    }

    private static void VerifyQuestInventoryExchange()
    {
        const string id = "13";
        var conn = new RRConnection(13, null, null)
        {
            LoginName = "demo", IsSpawned = true, RuntimeInstanceKey = "tutorial",
            Avatar = new GCObject { Id = 1054 }, UnitContainerId = 1072
        };
        var server = new GameServer();
        var player = server.GetPlayerState(id);
        player.Gold = 250;
        var quest = QuestManager.FindDefinition("world.dungeon00.quest.Q11_a5");
        var active = new ActiveQuest { QuestId = quest.id, Objectives = [new QuestProgress { Required = 1, Current = 1 }] };
        var paw = new GCObject { GCClass = quest.objectives.Single().target };
        var reward = new QuestData { id = quest.id, minLevel = 1, maxLevel = 10, cashRewardF32 = 256 };
        uint slot = server.GetNextInventorySlot(id);
        server.TrackInventoryItem(id, slot, paw, 9, 4);
        server.OccupyInventorySlots(id, 0, 0, 10, 8);
        var before = server.GetOrderedInventoryItems(id).ToArray();

        // Only a fully consumed stack releases a cell. A second reward stack must fit too.
        foreach (var (count, tokens, fits) in new[] { (1, 1, true), (2, 1, false), (1, 101, false) })
        {
            reward.tokenReward = tokens;
            server.SetStackCount(id, slot, count);
            var exchange = new GameServer.QuestInventoryExchange(server, conn);
            try
            {
                if (exchange.TryStage(active, reward, 0) != fits)
                    throw new InvalidOperationException($"Quest exchange in a full inventory, count={count}, tokens={tokens}");
                if (fits)
                {
                    var item = server.GetOrderedInventoryItems(id).Single().Value;
                    if (item.x != 9 || item.y != 4 || item.item.GCClass != "QuestItemPAL.Token" || player.Gold <= 250)
                        throw new InvalidOperationException("Quest reward did not reuse the vacated cell");
                }
            }
            finally
            {
                exchange.Rollback();
            }
            if (!server.GetOrderedInventoryItems(id).SequenceEqual(before) || server.GetStackCount(id, slot) != count
                || server.FindNextFreeInventorySlot(id, 1, 1) != (-1, -1) || player.Gold != 250)
                throw new InvalidOperationException("Quest exchange rollback changed inventory or gold");
        }
        if (server.GetNextInventorySlot(id) != slot + 1)
            throw new InvalidOperationException("Quest exchange rollback consumed an inventory slot ID");
        Console.WriteLine("PASS QuestInventoryExchange");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "AdvanceRetiredWanderMover")]
    private static extern bool AdvanceLastWander(CombatRuntime runtime, Monster monster);

    private static void VerifyWanderPathRetry()
    {
        const string room = "dungeon00_level03", key = "dungeon00_level03_inst10001";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0xC2A195F3, 0x13A66EB0, key);
        var map = scene.PathMap ?? throw new InvalidOperationException("Missing wandering creature map");
        maps.RegisterInstancePathMap(key, map);
        try
        {
            var runtime = new CombatRuntime();
            var instance = runtime.GetRoomRuntime(key);
            instance.Initialize(0x13A66EB0);
            var rng = instance.RoomRng;
            var pup = new Monster
            {
                EntityId = 33813, ZoneName = room, InstanceKey = key, IsAlive = true, State = MonsterState.Idle,
                PosFixedX = 53760, PosFixedY = 26880, PosFixedZ = 2560, SpawnPosFixedX = 53760, SpawnPosFixedY = 26880,
                MoveSpeedF32 = 68 << 8, WalkSpeedF32 = 35 << 8, SpeedMod = 125, TurnRateDegrees = 360,
                WanderRangeF32 = 150 << 8
            };
            var wander = new WanderSimulator();
            wander.RegisterMonster(pup, initialUpdateCompleted: true);
            // Other entities also use the room stream. Replay their draws up
            // to the entry into each independent wander decision.
            void AdvanceTo(int index)
            {
                while (rng.CallsSinceReseed < index) rng.Generate();
            }
            AdvanceTo(19);
            for (int tick = 25592; tick <= 27306; ++tick)
            {
                switch (tick)
                {
                    case 26069: AdvanceTo(142); break;
                    case 26132: AdvanceTo(159); break;
                    case 26695: AdvanceTo(246); break;
                    case 26742: AdvanceTo(258); break;
                    case 27279: AdvanceTo(436); break;
                    case 27281: AdvanceTo(440); break;
                }
                wander.TickEntity(pup.EntityId, rng);
                CombatRuntime.Instance.UpdateMoveToPointPathRequests((uint)tick);
                wander.TryGetSnapshot(pup.EntityId, out var state);
                bool valid = tick switch
                {
                    26088 => state.FixedX == 46240 && state.FixedY == 35594 && state.MovingThisFrame,
                    26089 => state.FixedX == 46240 && state.FixedY == 35594 && !state.MovingThisFrame,
                    26090 => state.HeadingFixed == 7680 && !state.MovingThisFrame,
                    26091 => state.FixedX == 45755 && state.FixedY == 36129 && state.HeadingFixed == 10752,
                    26132 => state.FixedX == 25856 && state.FixedY == 57343 && !state.HasTarget,
                    26134 => state.Timer == 561 && rng.CallsSinceReseed == 160,
                    26742 => state.FixedX == 41215 && state.FixedY == 38656 && !state.HasTarget,
                    26744 => state.Timer == 537 && rng.CallsSinceReseed == 259,
                    27282 => state.TargetFixedX == 28928 && state.TargetFixedY == 35584 && rng.CallsSinceReseed == 443,
                    27306 => state.FixedX == 29322 && state.FixedY == 35661,
                    _ => true
                };
                if (!valid)
                    throw new InvalidOperationException($"Wander retry at {tick}: ({state.FixedX},{state.FixedY}) heading {state.HeadingFixed}, timer {state.Timer}, draw {rng.CallsSinceReseed}");
            }
            // Five more draws from the other creatures precede the next attack.
            for (int i = 0; i < 5; i++) rng.Generate();
            var hit = DamageResolver.ResolveWeaponDamage(new WeaponDamageInput
            {
                Rng = rng, AttackRating = 100, DefenseRating = 323, AttackerLevel = 1, DefenderLevel = 7
            });
            if (hit.IsHit || hit.HitRoll != 3418 || hit.HitThreshold != 2560 || rng.CallsSinceReseed != 450)
                throw new InvalidOperationException($"Unexpected attack after wander, roll {hit.HitRoll}, threshold {hit.HitThreshold}, draw {rng.CallsSinceReseed}");
            Console.WriteLine("PASS WanderPathRetry");

            if (!wander.TryGetSnapshot(pup.EntityId, out var moving) || !moving.HasTarget)
                throw new InvalidOperationException("Missing active wander destination at solo re-entry");
            wander.RestoreSoloDestination(pup);
            wander.TickEntity(pup.EntityId, rng);
            if (!wander.TryGetSnapshot(pup.EntityId, out var waiting) || waiting.MovingThisFrame
                || waiting.FixedX != moving.FixedX || waiting.FixedY != moving.FixedY || rng.CallsSinceReseed != 450)
                throw new InvalidOperationException("Wander advanced before the returning client's path was ready");
            CombatRuntime.Instance.UpdateMoveToPointPathRequests(27307);
            wander.TickEntity(pup.EntityId, rng);
            if (!wander.TryGetSnapshot(pup.EntityId, out var resumed) || !resumed.MovingThisFrame
                || resumed.TargetFixedX != moving.TargetFixedX || resumed.TargetFixedY != moving.TargetFixedY)
                throw new InvalidOperationException("Wander did not resume toward the transmitted destination");
            Console.WriteLine("PASS WanderAfterSoloReturn");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyWanderCornering()
    {
        const string room = "dungeon00_level03", key = "dungeon00_level03_inst10002";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0xFA1CFCDF, 0x12EB7C40, key);
        var map = scene.PathMap ?? throw new InvalidOperationException("Missing wandering creature map");
        maps.RegisterInstancePathMap(key, map);
        try
        {
            var runtime = new CombatRuntime();
            var instance = runtime.GetRoomRuntime(key);
            instance.Initialize(0x12EB7C40);
            var rng = instance.RoomRng;
            var ratling = new Monster
            {
                EntityId = 33290, ZoneName = room, InstanceKey = key, IsAlive = true, State = MonsterState.Idle,
                PosFixedX = 130303, PosFixedY = 171774, PosFixedZ = 2559, SpawnPosFixedX = 120320, SpawnPosFixedY = 166400,
                MoveSpeedF32 = 75 << 8, WalkSpeedF32 = 25 << 8, SpeedMod = 100, TurnRateDegrees = 360,
                ChaseHeadingFixed = 76288, ChaseHeadingInit = true, WanderRangeF32 = 150 << 8
            };
            var wander = new WanderSimulator();
            wander.RegisterMonster(ratling, initialUpdateCompleted: true);
            for (int i = 0; i < 344; ++i) rng.Generate();
            for (int tick = 11822; tick <= 12594; ++tick)
            {
                if (tick == 12470) while (rng.CallsSinceReseed < 532) rng.Generate();
                wander.TickEntity(ratling.EntityId, rng);
                CombatRuntime.Instance.UpdateMoveToPointPathRequests((uint)tick);
                wander.TryGetSnapshot(ratling.EntityId, out var state);
                bool valid = tick switch
                {
                    12475 => state.TargetFixedX == 96512 && state.TargetFixedY == 136448 && rng.CallsSinceReseed == 543,
                    12503 => !state.MovingThisFrame && state.FixedX == 123475 && state.FixedY == 164241,
                    12515 => !state.MovingThisFrame && state.HeadingFixed == 90112,
                    12516 => state.MovingThisFrame && state.FixedX == 123691 && state.FixedY == 164839,
                    12517 => state.FixedX == 124027 && state.FixedY == 165379 && state.HeadingFixed == 83968,
                    12526 => state.FixedX == 121706 && state.FixedY == 169725 && state.HeadingFixed == 19456,
                    12565 => state.FixedX == 106599 && state.FixedY == 150755 && state.HasTarget,
                    12593 => state.FixedX == 96513 && state.FixedY == 136448 && !state.HasTarget && state.State == 2,
                    12594 => state.State == 3 && rng.CallsSinceReseed == 543,
                    _ => true
                };
                if (!valid)
                    throw new InvalidOperationException($"Wander turn at {tick}: ({state.FixedX},{state.FixedY}) heading {state.HeadingFixed}, timer {state.Timer}, draw {rng.CallsSinceReseed}");
            }
            Console.WriteLine("PASS WanderCornering");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ScoreMonsterRetreatLocationFixed")]
    private static extern int ScoreRetreat(CombatRuntime runtime, Monster monster, int heading, int distance, out int x, out int y);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AdvancePlayerKnockback")]
    private static extern bool AdvancePush(GameServer server, RRConnection conn);

    private static void VerifyProjectileKnockback()
    {
        const string room = "dungeon01_level01", key = "dungeon01_level01_inst10010";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0x56266308, 0x7EABE7CF, key);
        maps.RegisterInstancePathMap(key, scene.PathMap);
        try
        {
            var server = new GameServer();
            var conn = new RRConnection(1, null, null)
            {
                IsConnected = true, IsSpawned = true, LoginName = "demo", RuntimeInstanceKey = key,
                Avatar = new GCObject { Id = 1247 }, UnitBehaviorId = 1274,
                PlayerPosFixedX = 35422, PlayerPosFixedY = 75642, PlayerPosFixedZ = 2559
            };
            Registry(server).Add(conn);
            conn.Knockback.Schedule(297, 20);
            server.BeginProjectileKnockbacks();
            if (conn.PlayerPosFixedX != 35572 || conn.PlayerPosFixedY != 75718)
                throw new InvalidOperationException($"Missing first movement on projectile impact: {conn.PlayerPosFixedX},{conn.PlayerPosFixedY}");
            server.BeginProjectileKnockbacks();
            for (int step = 2; step <= 6; step++)
            {
                if (!AdvancePush(server, conn) || conn.PlayerPosFixedX != 35422 + 150 * step
                    || conn.PlayerPosFixedY != 75642 + 76 * step)
                    throw new InvalidOperationException($"Unexpected ground movement at step {step}: {conn.PlayerPosFixedX},{conn.PlayerPosFixedY}");
            }
            if (conn.Knockback.Active)
                throw new InvalidOperationException("Projectile knockback outlived its sixth step");
            for (int tick = 3134; tick <= 3165; tick++)
                if (conn.Knockback.AdvanceRecovery() != (tick == 3165))
                    throw new InvalidOperationException("Projectile knockback delayed the next queued attack");
            Console.WriteLine("PASS ProjectileKnockback");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyRetreatWhileMoving()
    {
        const string room = "dungeon00_level02", key = "dungeon00_level02_inst10003";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var scene = DungeonMazeSpawner.GenerateSnapshot(room, 0x05932B6B, 0x9449DD96, key);
        var map = scene.PathMap ?? throw new InvalidOperationException("Missing retreat map");
        maps.RegisterInstancePathMap(key, map);
        try
        {
            var runtime = new CombatRuntime();
            var state = new GameServer().GetPlayerState("17");
            var player = runtime.RegisterPlayer(986, "demo", state, 137100, -108650, 2559, key);
            var blademaster = new Monster
            {
                EntityId = 33251, ZoneName = room, InstanceKey = key, IsAlive = true, TargetId = player.EntityId,
                PosFixedX = 144014, PosFixedY = -115585, PosFixedZ = 2559,
                CollisionRadiusF32 = 1792, BoundingBoxRadiusXYF32 = 1024, FleeRangeF32 = 0
            };
            // The final sample is still waiting for its turn in the movement queue.
            runtime.UpdatePlayerPredictedLocation2DFixed(player.EntityId, 137299, -109096);
            int score = ScoreRetreat(runtime, blademaster, 89856, 50 << 8, out int x, out int y);
            if (score <= 0 || x != 139095 || y != -96077)
                throw new InvalidOperationException($"Retreat while moving at 9725 produced ({x},{y}), score {score}");
            runtime.UpdatePlayerClientSimulationPositionFixed(player.EntityId, 137299, -109096, 2559);
            score = ScoreRetreat(runtime, blademaster, 89856, 50 << 8, out x, out y);
            if (score != 115185 || x != 139294 || y != -96523)
                throw new InvalidOperationException($"Retreat after movement produced ({x},{y}), score {score}");
            Console.WriteLine("PASS RetreatWhileMoving");
        }
        finally
        {
            maps.UnregisterInstancePathMap(key);
        }
    }

    private static void VerifyWanderTurnOnAttack()
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }

        var runtime = new CombatRuntime();
        Monster Pup(bool moving) => new()
        {
            EntityId = 33332, ZoneName = "dungeon00_level03_boss", IsAlive = true,
            PosFixedX = -82976, PosFixedY = -156649, PosFixedZ = 40 << 8,
            MoveSpeedF32 = 68 << 8, SpeedMod = 125, TurnRateDegrees = 360,
            RetiredWanderTargetFixedX = -77312, RetiredWanderTargetFixedY = -153600,
            RetiredWanderMoverActive = true, HeadingFixed = 64000, UnitMoverMovingThisFrame = moving
        };
        var stopped = Pup(false);
        Check(AdvanceLastWander(runtime, stopped) && stopped.HeadingFixed == 67072
            && stopped.PosFixedX == -82976 && stopped.PosFixedY == -156649,
            "A stationary unit must turn before walking");
        var moving = Pup(true);
        Check(AdvanceLastWander(runtime, moving) && moving.HeadingFixed == 67072
            && moving.PosFixedX == -82263 && moving.PosFixedY == -156748 && moving.UnitMoverMovingThisFrame,
            $"Lost the moving unit's step on attack, result ({moving.PosFixedX},{moving.PosFixedY}) heading {moving.HeadingFixed}");
        Console.WriteLine("PASS WanderTurnOnAttack");
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ApplyConversionRatioFixed8")]
    private static extern uint GnomeGold(BlingGnomeRuntime _, uint value, int ratio);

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
        var axe = new GCObject
        {
            GCClass = "items.pal.1HAxePAL.Normal001", StoredLevel = 6, HasGeneratedItemState = true,
            GeneratedItemModifiers = ["items.modpal.LevelPrefixModPAL.Weapon01.Mod1"]
        };
        var behavior = GCDatabase.Instance.Resolve("creatures.summon.blinggnome.base.BlingGnome_Summon.Behavior.Description");
        int ratio = behavior.GetFixed32("ConversionRatio", 0);
        if (ratio != 128 || GnomeGold(null, 1, ratio) != 1 || GnomeGold(null, 15, ratio) != 7)
            throw new InvalidOperationException("Gnome conversion rounding");
        // The fixed-point parser rounds the authored sell multiplier 0.20 up to 52/256.
        if (GCDatabase.Instance.GetRequiredKnobFixed32("ItemSellValueModifier") != 52)
            throw new InvalidOperationException("Unexpected sell multiplier");
        foreach (var (item, expected) in new[] { (axe, (13u, 2u, 6u)), (inventory, (70u, 14u, 35u)) })
        {
            uint native = RPGSettings.CalculateNativeItemValue(item, 13, false);
            uint gnome = GnomeGold(null, native, ratio);
            if (!MerchantRuntime.TryGetSellPrice(item, 13, out uint sale)
                || (native, sale, gnome) != expected)
                throw new InvalidOperationException($"Item pricing {item.GCClass}: {native}/{sale}/{gnome}");
            Console.WriteLine($"PASS Price {item.GCClass} value={native} merchant={sale} gnome={gnome}");
        }
        inventory.GeneratedItemModifiers.Clear();
        if (shield.itemModifiers.Count != 3)
            throw new InvalidOperationException("Purchase mutated stock modifiers");

        var staff = new GCObject
        {
            GCClass = "2HStaff1PAL.2HStaff1-1", StoredLevel = 9,
            HasGeneratedItemState = true, GeneratedItemModifiers = []
        };
        if (!MerchantRuntime.TryGetSellPrice(staff, 6, out uint value) || value != 2)
            throw new InvalidOperationException($"Cardboard Bo Staff sale returned {value}, expected 2");
        staff.NoSell = true;
        if (MerchantRuntime.TryGetSellPrice(staff, 6, out _))
            throw new InvalidOperationException("NoSell must also apply to generated equipment");
        Console.WriteLine("PASS GeneratedStaffSale");
    }

    private static void VerifyStaticWorldBlockers()
    {
        var map = DungeonRunners.Utilities.PathMapBuilder.BuildAuthoredStaticWorld("dungeon00_level03_boss")
            ?? throw new InvalidOperationException("Missing boss level navigation");
        bool Walkable(int x, int y) => map.GetNodeAtWorldFixed(x * 256, y * 256)?.IsWalkable == true;

        // The wander destination lies past the shrine, on otherwise connected ground.
        if (map.CanReachPointFixed(-500 * 256, -530 * 256, -517 * 256, -619 * 256))
            throw new InvalidOperationException("The endurance shrine did not block the wander ray");
        if (Walkable(-505, -605) || Walkable(-435, -695) || Walkable(105, -1245)
            || Walkable(135, -1245) || Walkable(105, -1175) || Walkable(255, -1195))
            throw new InvalidOperationException("A world obstacle was still walkable");
        if (!Walkable(-495, -525) || !Walkable(-505, -575) || !Walkable(-505, -625) || !Walkable(405, -1195))
            throw new InvalidOperationException("A static blocker spilled into the adjacent corridor or a monster spawn");
        var open = map.WithBossGateOpen;
        if (open == null || !open.IsWalkableFixed(255 * 256, -1195 * 256)
            || open.IsWalkableFixed(-505 * 256, -605 * 256) || !Walkable(175, -1195) || !Walkable(105, -1195))
            throw new InvalidOperationException("The gate must isolate the loot room without removing it or the shrine");
        if (!GameServer.IsRattleTooth("world.dungeon00.mob.boss_posse.RattleTooth")
            || GameServer.IsRattleTooth("world.dungeon00.mob.boss_posse.Blademaster"))
            throw new InvalidOperationException("The boss and escort must not share the gate trigger");

        const string room = "dungeon00_level03_boss";
        const string first = room + "_inst100";
        const string second = room + "_inst101";
        var maps = DungeonRunners.Core.PathMapCatalog.Instance;
        var cached = maps.GetPathMap(first);
        bool AtGate(string key) => DungeonRunners.Core.WorldCollision.Instance.IsPointBlockedFixed(
            room, key, 251 * 256, -1192 * 256, 45 * 256, 256);
        bool ChestCollision(string key, int x, int y) => DungeonRunners.Core.WorldCollision.Instance.IsPointBlockedFixed(
            room, key, x * 256, y * 256, 42 * 256, 256);
        bool PathOpen(string key, int x, int y) => maps.GetPathMap(key).IsWalkableFixed(x * 256, y * 256);
        bool Take(string key, int x, int y) => maps.RemoveChest(key, x * 256, y * 256, 40 * 256);
        if (!AtGate(first)) throw new InvalidOperationException("The gate must block the passage before the boss dies");
        if (cached.WalkableCount != map.WalkableCount || cached.WalkableCount != 3733
            || cached.GetNodeAtWorldFixed(35 * 256, 145 * 256)?.HeightFixed != 10470
            || cached.IsWalkableFixed(-505 * 256, -605 * 256) || cached.IsWalkableFixed(255 * 256, -1195 * 256))
            throw new InvalidOperationException("Cached terrain does not match the boss room");
        try
        {
            if (Take(room, -440, -700) || Take(first, -510, -600)
                || !Take(first, -440, -700) || !PathOpen(first, -435, -695)
                || !AtGate(first) || PathOpen(first, 255, -1195) || PathOpen(second, -435, -695))
                throw new InvalidOperationException("The side chest must clear only its own footprint before the kill");
            if (maps.OpenBossGate(room) || !maps.OpenBossGate(first) || maps.OpenBossGate(first)
                || !maps.HasOpenBossGate(first) || maps.HasOpenBossGate(second) || AtGate(first) || !AtGate(second)
                || !maps.GetPathMap(first).IsWalkableFixed(255 * 256, -1195 * 256)
                || maps.GetPathMap(second).IsWalkableFixed(255 * 256, -1195 * 256))
                throw new InvalidOperationException("Boss gate state crossed instance boundaries");
            if (!ChestCollision(first, 140, -1250) || !Take(first, 140, -1250) || Take(first, 140, -1250)
                || !PathOpen(first, 135, -1245) || ChestCollision(first, 140, -1250)
                || !PathOpen(first, -435, -695) || !maps.HasOpenBossGate(first) || AtGate(first)
                || !PathOpen(first, 255, -1195) || PathOpen(first, 105, -1245) || PathOpen(first, -505, -605)
                || !ChestCollision(second, 140, -1250) || PathOpen(second, 135, -1245))
                throw new InvalidOperationException("Opening a chest must preserve other obstacles and the open gate");
            if (!Take(first, 100, -1250) || !PathOpen(first, 105, -1245)
                || !PathOpen(first, 135, -1245) || PathOpen(first, 105, -1175))
                throw new InvalidOperationException("The second chest changed the first chest or the portal");
        }
        finally
        {
            maps.UnregisterInstancePathMap(first);
        }
        if (maps.HasOpenBossGate(first) || !AtGate(first) || maps.GetPathMap(first).IsWalkableFixed(255 * 256, -1195 * 256))
            throw new InvalidOperationException("An instance reset left the gate open");
        if (PathOpen(first, 135, -1245) || !ChestCollision(first, 140, -1250))
            throw new InvalidOperationException("The next room inherited an opened chest");
        Console.WriteLine("PASS ChestFootprints");
        Console.WriteLine("PASS StaticWorldBlockers");
        // A chain can reach the boss, but its next jump grazes the pedestal.
        if (!GameServer.HasChainLineOfSight(room, first, 98605, -294272, 10239, 98536, -289438, 10239)
            || GameServer.HasChainLineOfSight(room, first, 98536, -289438, 10239, 97280, -308480, 10240))
            throw new InvalidOperationException("Chain spell crossed a pedestal or lost the visible primary target");
        Console.WriteLine("PASS ChainLineOfSight");
    }

    private static void VerifyCharacterWrites()
    {
        const string login = "localdemo";
        uint account = AccountRepository.CreateLocalAccount(login);
        var actor = CharacterRepository.CreateCharacter("Caster", "Mage", account, login, "avatar.classes.WarlockMale")
            ?? throw new InvalidOperationException("Failed to create a disposable test character");
        actor.currentMana = 281352;
        if (!CharacterRepository.TrySaveCharacter(actor))
            throw new InvalidOperationException("Failed to prepare character mana");
        // Release handles held until finalization before locking the temporary catalog copy.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using (File.Open(GameDatabase.CacheDbPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            if (!CharacterRepository.TryUpdateCharacterCurrentMana(actor.id, 270864))
                throw new InvalidOperationException("Saving mana required the catalog cache");
            var loaded = CharacterRepository.GetCharacter(actor.id);
            if (loaded?.currentMana != 270864 || !CharacterRepository.TrySaveCharacter(loaded))
                throw new InvalidOperationException("Failed to round-trip the character without the catalog cache");
            const string potion = "items.consumables.Consumable_MinorHealthPotion.Modifier";
            const uint first = 268435457, second = first + 1;
            if (!CharacterRepository.TrySaveCharacterWithModifier(loaded, potion, first, 1, 256, 37, 1)
                || !CharacterRepository.TrySaveCharacterWithModifier(loaded, potion, second, 1, 256, 151, 1, replaceSameType: false)
                || !CharacterRepository.TryGetCharacterModifiersInRange(actor.id, first, second, out var both)
                || both.Count != 2 || !CharacterRepository.TryDeleteCharacterModifier(actor.id, first)
                || !CharacterRepository.TryGetCharacterModifiersInRange(actor.id, first, second, out var remaining)
                || remaining.Count != 1 || remaining[0].ModifierId != second)
                throw new InvalidOperationException("Expiring one potion must preserve the other modifier");
        }
        if (CharacterRepository.GetCharacter(actor.id)?.currentMana != 270864
            || CharacterRepository.TryUpdateCharacterCurrentMana(0, 0))
            throw new InvalidOperationException("Incorrect mana after closing the transaction");
        Console.WriteLine("PASS CharacterWrites");
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "QueueCommittedWorldChestActivationPackets")]
    internal static extern void CommitChestPackets(GameServer server, RRConnection conn, ushort component, ushort target,
        byte response, byte session, WorldEntityData chest, bool acknowledged);

    private static void ChestActivationOnce()
    {
        var server = new GameServer();
        foreach (string type in new[] { "terrain.misc.interactives.chest", "terrain.interactives.loot.chest_boss" })
        foreach (bool approached in new[] { false, true })
        {
            var owner = new RRConnection(1, null, null)
            {
                IsConnected = true, IsSpawned = true, LoginName = "demo", RuntimeInstanceKey = "forest",
                Avatar = new DungeonRunners.Data.GCObject { Id = 1201 }, UnitBehaviorId = 1229
            };
            CommitChestPackets(server, owner, 1229, 1232, 1, 42, new WorldEntityData { GCType = type }, approached);
            if (owner.MessageQueue.Count != (approached ? 1 : 2))
                throw new InvalidOperationException(
                $"Chest {type} must send one interaction and only acknowledge a new activation");
        }
    }

    internal static void Verify()
    {
        VerifyProjectileKnockback();
        ChestActivationOnce();
        Console.WriteLine("PASS ChestActivationOnce");
        VerifyFireRing();
        VerifyCloseFireBolt();
        ReorderedHealthSamples();
        LethalRendDuringUnitUpdate();
        VerifyBansheeBolt();
        MonsterCatalog.VerifyMonsterTriggers();
        MonsterCatalog.VerifyGuardianBurst();
        MonsterSkillTests.SpeedModifiers();
        Console.WriteLine("PASS SpeedModifiers");
        MonsterCatalog.VerifyDarkAngelBolts();
        VerifyCharacterWrites();
        VerifyEquipmentPrice();
        VerifyFearDamageEvents();
        if (SpellDatabase.ResolveCastSpeed(100, 0, -20, -20) != 75 ||
            SpellDatabase.ResolveCastSpeed(125, 0, -20, -20) != 85 ||
            SpellDatabase.ResolveCastSpeed(125, 65531, 0, 0) != 120 ||
            SpellDatabase.ResolveCastSpeed(125, 0, 0, 0) != 125)
            throw new InvalidOperationException("Active cast speed modifiers");
        Console.WriteLine("PASS ActiveCastSpeed");
        var cleave = SpellDatabase.GetSpell("skills.generic.Cleave");
        var sweep = new MeleeSweep(36698, 158389, 0, 13 << 8, cleave.ResolveWeaponEffectArcF32(1));
        int scan = sweep.ScanRadius;
        if (!sweep.TryContact(37323, 159636, out _, out _)
            || !sweep.TryContact(39083, 155030, out _, out _)
            || sweep.TryContact(36673, 153919, out _, out _))
            throw new InvalidOperationException("Cleave rear boundary");
        // Client captures with the same weapon. The outermost hit was 25.788 units away.
        long radiusSquared = (long)scan * scan;
        if (scan != 26 << 8 || radiusSquared < 5428L * 5428 + 2070L * 2070
            || radiusSquared < 2138L * 2138 + 5753L * 5753
            || radiusSquared < 4108L * 4108 + 5168L * 5168
            || radiusSquared >= 6108L * 6108 + 2707L * 2707
            || (sweep with { Reach = int.MaxValue }).ScanRadius != int.MaxValue)
            throw new InvalidOperationException("Cleave weapon reach");
        Console.WriteLine("PASS CleaveWeaponReach");
        VerifyGuardMelee();
        VerifySoulRendRating();
        VerifyLethalWeaponDamageAdds();
        VerifyConsumableBuyPrices();
        VerifyOrokScoutTiming();
        VerifyOrokProjectileLaunch();
        VerifyOrokPoisonImpact();
        VerifySearchDuringResize();
        VerifyGeneratedLootCollision();
        VerifyPortalAtWall();
        VerifyBlockedFleeTurn();
        VerifyFleeMovement();
        VerifyLookoutFear();
        VerifySuccessiveCharges();
        VerifyLookoutSearch();
        VerifyBladeSearchAtWall();
        VerifyDebuffResistance();
        VerifyFireBoltDuringApproach();
        VerifyGuardShot();
        VerifyRangedSlowExpiry();
        VerifyBlockedTerrainCorner();
        VerifyFlingerSearch();
        VerifyNpcHealth();
        VerifyDungeonPreparation();
        VerifyAlgernonEntrance();
        VerifyWanderTurnOnAttack();
        VerifySpellBeforePlayerDeath();
        VerifyRetreatWhileMoving();
        VerifyWanderPathRetry();
        VerifyWanderCornering();
        VerifyQueuedPositionCast();
        VerifyFireBoltAtDeath();
        VerifyFireBoltOnSlotRelease();
        VerifyFireBoltInterruptedByCharge();
        VerifyMeleeDisplacement();
        VerifyBlademasterCharge();
        VerifyChainResistance();
        VerifyPotionAdmission();
        VerifyQuestInventoryExchange();
        VerifyStaticWorldBlockers();
        VerifyBlademasterEnergyDrink();
        VerifyBlademasterSpeedRecovery();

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
        // This scenario advances the shared simulation clock past the fixed spawn fixtures.
        RegenerationAfterSoloReturn();
        FireBoltContactAndRecovery();
        FireBoltLaunchGeometry();
        Console.WriteLine($"PASS PlayerSkillCatalog ({names.Length - passives} active, {passives} passive)");
    }
}
