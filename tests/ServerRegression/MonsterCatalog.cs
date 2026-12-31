using System.Text.Json;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Gameplay;
using DungeonRunners.Networking;

internal static class MonsterCatalog
{
    private static string CheckPlan(CombatRuntime runtime, Monster monster, MonsterActiveSkillRuntime skill)
    {
        monster.SelectSkill(skill);
        return runtime.TryPrepareSelectedSkill(monster, out string reason) ? "prepared" : reason ?? "rejected";
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "DispatchMonsterDeathProcs")]
    private static extern bool OnDeath(CombatRuntime runtime, Monster monster, string source);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "DispatchMonsterHitProcs")]
    private static extern bool OnHit(CombatRuntime runtime, Monster monster, CombatTarget target, string attackType,
        int damageTypeId, uint damage, string source);

    internal static void VerifyMonsterTriggers()
    {
        const string key = "monster-triggers";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0xBB26BA63);
        var state = new PlayerState();
        state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
        var owner = runtime.RegisterPlayer(999, "demo", state, 55407, 45066, -2559, key);
        const string path = "creatures.mutants.Spitter_Melee.skills.Shadow.DelayObject";
        Monster Spawn(CombatPlayer player) => runtime.SpawnMonsterFixed(path, 56687, 40628, -2559,
            zoneName: "dungeon01_level01", instanceKey: key, summoner: player, summonLevel: 7);
        if (Spawn(null) != null) throw new InvalidOperationException("Summon accepted without an owner");
        var delay = Spawn(owner);
        if (delay == null || !OnDeath(runtime, delay, "test"))
            throw new InvalidOperationException($"Missing delayed summon: {delay?.ProcModifiers.Count} procs, {delay?.BlockedProcModifierPaths.Count} blocked");
        var units = runtime.GetMonstersInZone(key).Where(m => m != delay).ToArray();
        if (units.Length != 6 || units.Any(m => m.Summoner != owner || m.Level != 7
            || m.PosFixedX != delay.PosFixedX || m.PosFixedY != delay.PosFixedY
            || !m.GCType.EndsWith(".AuraObject", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Unexpected delayed summons: {units.Length}");
        Console.WriteLine("PASS DelayedSummons");

        int tested = 0;
        foreach (string type in GCDatabase.Instance.RegisteredPaths.Where(p =>
            p.StartsWith("creatures.relic.Relic_Guardian.Base", StringComparison.OrdinalIgnoreCase) && p.Count(c => c == '.') == 3))
        {
            var guardian = runtime.SpawnMonsterFixed(type, 56687, 40628, -2559, zoneName: "dungeon01_level01", instanceKey: key);
            var proc = guardian.ProcModifiers.Single(p => p.ModifierPath.Contains("RelicStun", StringComparison.OrdinalIgnoreCase));
            int element = proc.Conditions.Single().DamageTypeId;
            if (element < 0 || OnHit(runtime, guardian, owner, "MAGIC", element, 0, "test"))
                throw new InvalidOperationException($"Invalid hit predicate for {type}");
            for (int i = 0; i < 128 && state.GetActiveAttributeModifierValue("IMMOBILE") == 0; i++)
                OnHit(runtime, guardian, owner, "MAGIC", element, 256, "test");
            if (state.GetActiveAttributeModifierValue("IMMOBILE") == 0)
                throw new InvalidOperationException($"Missing immobilization for {type}");
            for (int tick = 0; tick < 302; tick++) state.AdvanceModifiersChild();
            if (state.GetActiveAttributeModifierValue("IMMOBILE") != 0)
                throw new InvalidOperationException($"Persistent immobilization for {type}");
            tested++;
        }
        if (tested != 14) throw new InvalidOperationException($"Expected 14 guardians, got {tested}");
        Console.WriteLine("PASS GuardianHitTriggers");
    }

    internal static void VerifyGuardianBurst()
    {
        const string key = "guardian-burst";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0xBB26BA63);
        var guardian = runtime.SpawnMonsterFixed("creatures.relic.Relic_Guardian.Base1HStaff",
            56687, 40628, -2559, zoneName: "dungeon01_level01", encounterDifficultyF32: 0, instanceKey: key);
        if (guardian.BlockedProcModifierPaths.Count != 0 || guardian.ProcModifiers.Count == 0)
            throw new InvalidOperationException("Relic Guardian has no hit proc");
        var skill = guardian.ActiveSkillInstances.Values.Single(s => s.Path.EndsWith(".SummonTrophy", StringComparison.OrdinalIgnoreCase));
        string result = CheckPlan(runtime, guardian, skill);
        if (result != "prepared" || !runtime.TryApplyMonsterSelfActiveSkillEffect(guardian, guardian))
            throw new InvalidOperationException($"Guardian burst failed: {result}");
        var spawned = runtime.GetMonstersInZone(key).Where(m => m != guardian).ToArray();
        if (spawned.Length != 4 || spawned.GroupBy(m => m.PosFixedX).Count() != 2
            || spawned.Any(m => Math.Abs(m.PosFixedX - guardian.PosFixedX) != 2560 || m.PosFixedY != guardian.PosFixedY)
            || spawned.GroupBy(m => m.GCType).Count() != 2)
            throw new InvalidOperationException($"Wrong guardian burst: {string.Join(", ", spawned.Select(m => $"{m.GCType}@{m.PosFixedX},{m.PosFixedY}"))}");
        Console.WriteLine("PASS GuardianBurst");
    }

    internal static void VerifyDarkAngelBolts()
    {
        foreach (var (element, attribute) in new[] { ("Divine", "DAMAGE_MOD"), ("Shadow", "ATTACK_RATING_MOD") })
        {
            var runtime = new CombatRuntime();
            const string key = "dark-angel";
            runtime.GetRoomRuntime(key).Initialize(0xBB26BA63);
            var path = $"creatures.shadowSpawn.darkAngel.{element}.Grunt";
            var monster = runtime.SpawnMonsterFixed(path, 56687, 40628, -2559, 3840,
                zoneName: "dungeon01_level01", encounterDifficultyF32: 0, instanceKey: key);
            var skill = monster.ActiveSkillInstances.Values.Single(s => s.Path.EndsWith(".CreatureBolt", StringComparison.OrdinalIgnoreCase));
            string result = CheckPlan(runtime, monster, skill);
            if (result != "prepared")
                throw new InvalidOperationException($"{path} bolt rejected: {result}");
            var player = new PlayerState();
            player.InitializeStats("Fighter", 7, "avatar.classes.FighterMale");
            int before = player.GetActiveAttributeModifierValue(attribute);
            if (!player.ApplyAuthoredAttributeModifier(skill.Path, new Dictionary<string, int> { [attribute] = -25 }, 2, true)
                || player.GetActiveAttributeModifierValue(attribute) != before - 25)
                throw new InvalidOperationException($"Missing {attribute} penalty");
            player.AdvanceModifiersChild();
            if (player.GetActiveAttributeModifierValue(attribute) != before - 25)
                throw new InvalidOperationException($"Premature {attribute} expiry");
            player.AdvanceModifiersChild();
            if (player.GetActiveAttributeModifierValue(attribute) != before)
                throw new InvalidOperationException($"Stale {attribute} penalty");
        }
        Console.WriteLine("PASS DarkAngelBolts");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ApplyMonsterWeaponHit")]
    private static extern (uint, uint) WeaponHit(CombatRuntime runtime, Monster monster, CombatTarget target,
        MersenneTwister rng, int damageTypeId, uint before, uint damage, string source, bool isSkill);

    internal static void WriteReflectionSamples(TextWriter output)
    {
        const string key = "weapon-reflection";
        foreach (int percent in new[] { 0, 29 })
        {
            var runtime = new CombatRuntime();
            var room = runtime.GetRoomRuntime(key);
            room.Initialize(0x9EFFDAC5);
            var state = new PlayerState();
            state.InitializeStats("Ranger", 99, "avatar.classes.RangerFemale");
            var owner = runtime.RegisterPlayer(999, "demo", state, 12800, 4327, 10240, key);
            state.EquipmentStats["MELEE_DAMAGE_REFLECT"] = percent;
            var rng = room.RoomRng;
            var attacker = new Monster
            {
                EntityId = 33001, InstanceKey = key, Level = 5, Rng = rng,
                MaxHPWire = 142336, CurrentHPWire = 142336
            };
            while (rng.CallsSinceReseed < 389) rng.Generate();
            uint before = state.CurrentHPWire;
            WeaponHit(runtime, attacker, owner, rng, 0, before, 16526, "weapon", false);
            output.WriteLine($"REFLECT {percent} {before - state.CurrentHPWire} {attacker.CurrentHPWire} {rng.CallsSinceReseed}");
        }
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "ArmMonsterRuntimeAttack")]
    private static extern void Arm(CombatRuntime runtime, Monster monster, CombatTarget target, string marker, uint tick);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "RefreshWeaponTriggers")]
    private static extern void Refresh(CombatRuntime runtime, Monster monster, int tick);

    internal static void WriteSpawnSamples(TextWriter output)
    {
        const string zone = "dungeon03_level08_boss";
        const string key = zone + "_inst91235";
        const string baseType = "creatures.whiskers.broodling.Basic.Grunt";
        const string rank = "world.dungeon00.mob.melee03.rank";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0x71B3);
        var spawner = ZoneSpawner.Instance;
        spawner.FreezeScaling(key, DungeonScaling.Resolve(zone, 100).Value);
        try
        {
            Write(baseType);
            Write(rank + "1");
            Write(baseType, rank + "2");
        }
        finally
        {
            spawner.ResetZone(key);
        }

        void Write(string type, string variant = null)
        {
            var unit = runtime.SpawnMonsterFixed(type, 20480, 27648, 10240,
                zoneName: zone, spawnGcTypeOverride: variant, instanceKey: key)
                ?? throw new InvalidDataException($"Missing creature {type}");
            output.WriteLine($"SPAWN {unit.SpawnGCType ?? unit.GCType} {unit.Level} " +
                $"{DamageResolver.ResolveMonsterAttackRating(unit)} {DamageResolver.ResolveMonsterWeaponDamageMod(unit)} " +
                $"{DamageResolver.ResolveMonsterCriticalThreshold(unit, 100)}");
        }
    }

    internal static void WriteBurstSample(TextWriter output)
    {
        const string key = "ranged-burst";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(0x71B3);
        var state = new PlayerState();
        state.InitializeStats("Ranger", 99, "avatar.classes.RangerFemale");
        var target = runtime.RegisterPlayer(999, "demo", state, 38400, 303397, 2560, key);
        var gunner = runtime.SpawnMonsterFixed("world.dungeon04.mob.upper.raceB.base2", 53973, 288259, 2560,
            11776, zoneName: "dungeon04_level03", instanceKey: key)
            ?? throw new InvalidDataException("Missing Divine Devastator");
        gunner.AttackSpeedF32 = 0x100;
        gunner.AttackPending = true;
        gunner.TargetId = target.EntityId;
        Arm(runtime, gunner, target, "weapon", 100);
        var shots = new List<int>();
        for (int tick = 100; tick <= gunner.WeaponCountdownEndTick; tick++)
        {
            Refresh(runtime, gunner, tick);
            if (gunner.AttackHitResolved || tick != gunner.AttackCommitTick) continue;
            shots.Add(tick);
            gunner.AttackHitResolved = true;
        }
        output.WriteLine($"BURST {gunner.WeaponBurstCount} {gunner.WeaponCountdownEndTick} {string.Join(',', shots)}");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method,
        Name = "TryExecuteMonsterTargetActiveSkillEffect")]
    private static extern bool Cast(CombatRuntime runtime, Monster monster, CombatTarget target, int distance,
        string marker, string source, out bool handled, out bool shifted, out bool deferred);

    internal static void WriteChainTargets(TextWriter output)
    {
        const string key = "chain-targets";
        var runtime = new CombatRuntime();
        runtime.GetRoomRuntime(key).Initialize(2212198759);
        CombatPlayer Player(uint id, int x)
        {
            var state = new PlayerState();
            state.InitializeStats("Mage", 99, "avatar.classes.WarlockMale");
            return runtime.RegisterPlayer(id, $"demo{id}", state, x, 27648, 12785, key);
        }
        Monster Lich(int x) => runtime.SpawnMonsterFixed("creatures.fade.lichLord.Fire.Grunt", x, 27648,
            12785, 0, zoneName: "dungeon03_level08_boss", instanceKey: key)
            ?? throw new InvalidDataException("Missing Lichlord");
        var caster = Lich(-140352);
        Lich(-138304);
        var first = Player(999, -137280);
        Player(1000, -132160);
        var skill = caster.ActiveSkillInstances.Values.Single(s =>
            s.Path.EndsWith(".FadeCryptLordForkedLightning", StringComparison.OrdinalIgnoreCase));
        caster.SelectSkill(skill);
        var targets = new List<uint>();
        runtime.OnMonsterAttackResolved += (_, target, _, _) => targets.Add(target.EntityId);
        Cast(runtime, caster, first, 3072, "spell", "chain", out _, out _, out _);
        for (uint tick = 1; tick <= 12; tick++)
            runtime.TickMonsterChainSubEntity(1, key, tick);
        output.WriteLine($"CHAIN {string.Join(',', targets)}");
    }

    // Replay the first unanchored walk of a Seer Brood on the static room mesh.
    internal static void WriteWanderSamples(TextWriter output)
    {
        const string room = "dungeon03_level08_boss", key = "dungeon03_level08_boss_inst10007";
        var maps = PathMapCatalog.Instance;
        var map = maps.GetPathMap(room);
        maps.RegisterInstancePathMap(key, map ?? throw new InvalidDataException("Missing boss room"));
        try
        {
            Sample(0xFA6A9B8D, 87, 129, -174592, 40959);
            Sample(0x47BFC10D, 69, 155, -182015, 26368);
        }
        finally { maps.UnregisterInstancePathMap(key); }

        void Sample(uint seed, int beforeTimer, int beforeTarget, int x, int y)
        {
            var rng = new MersenneTwister(seed);
            var unit = new Monster
            {
                EntityId = 33001, ZoneName = room, InstanceKey = key, IsAlive = true, State = MonsterState.Idle,
                PosFixedX = x, PosFixedY = y, PosFixedZ = 12800, SpawnPosFixedX = x, SpawnPosFixedY = y,
                MoveSpeedF32 = 75 << 8, WalkSpeedF32 = 25 << 8, SpeedMod = 100, TurnRateDegrees = 360,
                WanderRangeF32 = 150 << 8
            };
            var wander = new WanderSimulator();
            wander.RegisterMonster(unit, canWander: false, initialUpdateCompleted: true);
            while (rng.CallsSinceReseed < beforeTimer) rng.Generate();
            for (int tick = 0; tick <= 156; tick++)
            {
                // Other entities consume room draws between this unit's timer and destination.
                if (tick == 1)
                    while (rng.CallsSinceReseed < beforeTarget) rng.Generate();
                wander.TickEntity(unit.EntityId, rng);
                CombatRuntime.Instance.UpdateMoveToPointPathRequests((uint)tick);
                if (tick < 100) continue;
                wander.TryGetSnapshot(unit.EntityId, out var state);
                output.WriteLine($"WANDER {seed:X8} {tick} {state.FixedX} {state.FixedY} {rng.CallsSinceReseed}");
            }
        }
    }

    // Construction and effect classification only. Execution requires combat fixtures.
    internal static void Write(TextWriter output)
    {
        var db = GCDatabase.Instance;
        int count = 0;
        foreach (var path in db.RegisteredPaths.Where(p => p.StartsWith("creatures.", StringComparison.OrdinalIgnoreCase))
                     .Append("world.dungeon03.mob.boss")
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            var chain = db.GetInheritanceChainPaths(path);
            if (!chain.Contains("base.StockUnit", StringComparer.OrdinalIgnoreCase)) continue;
            count++;
            try
            {
                const string key = "monster-catalog";
                var runtime = new CombatRuntime();
                runtime.GetRoomRuntime(key).Initialize(0xBB26BA63);
                runtime.SetNextClientEntityUpdateTick(Math.Max(4u, SimulationClock.SimulationTick));
                if (chain.Contains("npc.base", StringComparer.OrdinalIgnoreCase))
                {
                    var npc = new GameServer.ZoneNPC { Id = 2000, GCClass = path };
                    var record = GameServer.BuildNpcRootRecord(npc, 2002, 2003, 2004);
                    if (record.Initialize.ToArray().Length == 0) throw new InvalidDataException("Empty NPC record");
                    output.WriteLine(JsonSerializer.Serialize(new { path, npc = true, skills = Array.Empty<string>() }));
                    continue;
                }
                CombatPlayer owner = null;
                if (AuthoredGameplayCatalog.FindSummonedUnit(path) != null)
                {
                    var state = new PlayerState();
                    state.InitializeStats("Mage", 7, "avatar.classes.WarlockMale");
                    owner = runtime.RegisterPlayer(999, "demo", state, 55407, 45066, -2559, key);
                }
                var m = runtime.SpawnMonsterFixed(path, 56687, 40628, -2559, 3840,
                    zoneName: "dungeon01_level01", encounterDifficultyF32: 0, instanceKey: key,
                    summoner: owner, summonLevel: owner == null ? null : (byte)owner.PlayerState.Level)
                    ?? throw new InvalidDataException("Spawn returned no entity");
                var skills = m.ActiveSkillInstances.Values.Select(s => new
                {
                    s.Path, s.Id, s.IsPrimaryAttack, s.SpellUse, s.TargetType, s.RangeF32,
                    s.InitUseRangeF32, s.SpellUseRangeF32, s.SpellUseMinimumRangeF32, s.CooldownTicks,
                    s.HasSelfHealthPct, s.SelfHealthPctF32, s.HasTargetHealthPct, s.TargetHealthPctF32,
                    plan = CheckPlan(runtime, m, s)
                }).ToArray();
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    path, summoned = m.Summoner != null, m.Level, m.MaxHPWire, m.AttackType, m.AttackRangeF32, m.AttackSpeedF32,
                    m.MoveSpeedF32, m.WalkSpeedF32, m.BlockedProcModifierPaths, skills
                }));
                runtime.DespawnMonster(m.EntityId);
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                output.WriteLine(JsonSerializer.Serialize(new { path, error = ex.Message }));
            }
        }
        if (count == 0) throw new InvalidDataException("No stock units found");
    }
}
