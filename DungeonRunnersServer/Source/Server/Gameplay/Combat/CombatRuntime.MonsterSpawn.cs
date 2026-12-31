using System;
using System.Collections.Generic;
using DungeonRunners.Engine;
using DungeonRunners.Networking;
using DungeonRunners.Networking.EntitySynchInfo;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Combat.Behavior;
using System.Linq;
using System.IO;
using System.Text;

namespace DungeonRunners.Combat;

public partial class CombatRuntime
{
    private string ResolveSpawnBehaviourType(string spawnGcType, string baseGcType)
    {
        return ResolveAuthoredChildPath(spawnGcType, "Behavior") ?? ResolveAuthoredChildPath(baseGcType, "Behavior");
    }

    public Monster SpawnMonsterFixed(string gcType, int posFixedX, int posFixedY, int posFixedZ, int headingFixed = 0, string zoneName = null, string encounterGroupKey = null, int encounterDifficultyF32 = 0x100, string spawnGcTypeOverride = null, string instanceKey = null, int encounterLevelOffset = 0, CombatPlayer summoner = null, byte? summonLevel = null, FriendlySummonTransfer summonTransfer = null)
    {
        SummonedUnitData summonData = AuthoredGameplayCatalog.FindSummonedUnit(gcType);
        if (summonData != null && (summoner == null || summonLevel == null
            || !ReferenceEquals(GetPlayer(summoner.EntityId), summoner)
            || !summoner.IsAlive || summoner.PlayerState == null || summoner.PlayerState.CurrentHPWire == 0
            || !string.Equals(RoomRuntime.NormalizeInstanceKey(summoner.InstanceKey), RoomRuntime.NormalizeInstanceKey(instanceKey), StringComparison.OrdinalIgnoreCase)))
            return null;
        var creatureData = summonData?.unit ?? AuthoredGameplayCatalog.FindCreature(gcType);
        if (creatureData == null)
        {
            Debug.LogError($"[COMBAT] creature='{gcType}' state=missing");
            return null;
        }

        string spawnGcType = !string.IsNullOrEmpty(spawnGcTypeOverride)
            ? spawnGcTypeOverride
            : summonData != null ? creatureData.gcType : ResolveDungeonCreaturePath(zoneName, creatureData.gcType);
        // The client loads the entity's description, including rank-specific combat modifiers.
        string entityType = CombatPackets.MapToBaseGCType(spawnGcType ?? creatureData.gcType);
        if (entityType != creatureData.gcType)
            spawnGcType = entityType;
        GCNode authoredCreature = ResolveAuthoredCreatureNode(spawnGcType, creatureData.gcType);
        string spawnBehaviourType = ResolveSpawnBehaviourType(spawnGcType, creatureData.gcType);
        GCNode authoredDesc = authoredCreature?.GetChild("Description") ?? authoredCreature;
        GCNode authoredBehavior = ResolveAuthoredBehaviorNode(spawnBehaviourType);
        var spawnManipulators = BuildSpawnManipulators(spawnGcType, creatureData.gcType, authoredCreature, creatureData.manipulators);
        ManipulatorData primaryWeaponManipulator = spawnManipulators.FirstOrDefault(entry => entry.Key == "primaryweapon").Value;
        GCNode authoredWeapon = ResolveSpawnWeaponDescription(primaryWeaponManipulator);
        if (primaryWeaponManipulator != null && authoredWeapon == null)
            throw new InvalidDataException($"Missing WeaponDesc for primary weapon '{primaryWeaponManipulator.gcType}'.");
        bool hasWeaponDescription = NativeAuthoredClasses.IsDerivedFrom(authoredWeapon?.NativeClassName, "WeaponDesc");
        bool hasRangedWeaponDescription = NativeAuthoredClasses.IsDerivedFrom(authoredWeapon?.NativeClassName, "RangedWeaponDesc");
        string creatureDifficulty = GetAuthoredString(authoredDesc, "CreatureDifficulty", creatureData.creatureDifficulty);
        int unitDifficultyF32 = GetAuthoredFixed32(authoredDesc, "Difficulty", MonsterHealthTable.GetDifficultyModifierF32(creatureDifficulty));
        if (unitDifficultyF32 <= 0) unitDifficultyF32 = 0x100;
        int experienceValueMultF32 = Math.Max(0, GetAuthoredFixed32(authoredDesc, "ExperienceValueMult", 0x100));
        int maxHealthF32 = GetAuthoredFixed32(authoredDesc, "MaxHealth", 0x100);
        int perceptionRangeF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "Perception", 100 * 0x100);
        int aggroRangeF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "AgroRange", 40 * 0x100);
        int shoutRangeF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "ShoutRange", 50 * 0x100);
        int attackCooldownF32 = GetAuthoredFixed32(authoredWeapon, "CoolDown", 0);
        bool weaponUsesProjectile = AuthoredWeaponModes.GetUseProjectile(authoredWeapon);
        int weaponShotType = AuthoredWeaponModes.GetShotType(authoredWeapon);
        int weaponProjectileSpeedF32 = 0;
        int weaponProjectileSizeF32 = 0;
        if (hasRangedWeaponDescription)
        {
            weaponProjectileSpeedF32 = unchecked((byte)authoredWeapon.GetInt("ProjectileSpeed", 120)) << 8;
            weaponProjectileSizeF32 = unchecked((byte)authoredWeapon.GetInt("ProjectileSize", 1)) << 8;
        }
        else if (!hasWeaponDescription)
        {
            weaponProjectileSpeedF32 = Math.Max(0, GetAuthoredFixed32(authoredWeapon, "ProjectileSpeed", 180 * 0x100));
            weaponProjectileSizeF32 = Math.Max(0, GetAuthoredFixed32(authoredWeapon, "ProjectileSize", 10 * 0x100));
        }
        int weaponDescRangeF32 = hasWeaponDescription
            ? unchecked((ushort)authoredWeapon.GetInt("Range", 0)) << 8
            : Math.Max(0, GetAuthoredFixed32(authoredWeapon, "Range", 0));
        string weaponClass = GetAuthoredString(authoredWeapon, "WeaponClass", "HTH");
        int weaponClassId = hasWeaponDescription
            ? AuthoredWeaponTypes.GetWeaponClassId(authoredWeapon)
            : DamageResolver.ResolveWeaponClassId(weaponClass);
        AttackTiming attackTiming = ResolveAttackTiming(authoredDesc, weaponClassId, weaponUsesProjectile,
            weaponShotType, spawnGcType ?? creatureData.gcType);
        string attackType = GetAuthoredBehaviorString(authoredBehavior, authoredCreature, "AttackType", "0");
        string idleAction = GetAuthoredBehaviorString(authoredBehavior, authoredCreature, "IdleAction", "WANDER");
        string logicType = GetAuthoredBehaviorString(authoredBehavior, authoredCreature, "LogicType", "0");
        string attackStyle = GetAuthoredBehaviorString(authoredBehavior, authoredCreature, "AttackStyle", "0");
        bool retreatable = GetAuthoredBehaviorBool(authoredBehavior, authoredCreature, "Retreatable", CLIENT_DEFAULT_MONSTER_RETREATABLE);
        bool leashed = GetAuthoredBehaviorBool(authoredBehavior, authoredCreature, "Leashed", CLIENT_DEFAULT_MONSTER_LEASHED);
        bool useIdleTime = GetAuthoredBehaviorBool(authoredBehavior, authoredCreature, "UseIdleTime", CLIENT_DEFAULT_MONSTER_USE_IDLE_TIME);
        bool autoScan = GetAuthoredBehaviorBool(authoredBehavior, authoredCreature, "AutoScan", CLIENT_DEFAULT_UNIT_AUTO_SCAN);
        bool avoidUnits = GetAuthoredBehaviorBool(authoredBehavior, authoredCreature, "AvoidUnits", CLIENT_DEFAULT_UNIT_AVOID_UNITS);
        bool turnBeforeMoving = GetAuthoredBehaviorBool(authoredBehavior, authoredCreature, "TurnBeforeMoving", CLIENT_DEFAULT_UNIT_TURN_BEFORE_MOVING);
        bool playerControlled = GetAuthoredBehaviorBool(authoredBehavior, authoredCreature, "PlayerControlled", CLIENT_DEFAULT_UNIT_PLAYER_CONTROLLED);
        int collisionBand = GetAuthoredBehaviorInt(authoredBehavior, authoredCreature, "CollisionBand", CLIENT_DEFAULT_UNIT_COLLISION_BAND);
        int collisionPriority = GetAuthoredBehaviorInt(authoredBehavior, authoredCreature, "CollisionPriority", CLIENT_DEFAULT_UNIT_COLLISION_PRIORITY);
        int fleeRangeF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "FleeRange", 0);
        int retreatRangeSquaredF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "RetreatRangeSquared", 640000 * 0x100);
        int teleportFrequencyF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "TeleportFrequency", 150 * 0x100);
        int teleportLimboTimeF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "TeleportLimboTime", 60 * 0x100);
        ushort idleBaseTime = unchecked((ushort)GetAuthoredBehaviorInt(authoredBehavior, authoredCreature, "BaseTime", CLIENT_DEFAULT_MONSTER_BASE_TIME));
        ushort idleVariableTime = unchecked((ushort)GetAuthoredBehaviorInt(authoredBehavior, authoredCreature, "VariableTime", CLIENT_DEFAULT_MONSTER_VARIABLE_TIME));
        int leashRangeF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "LeashRange", 0);
        int unitDescAttackRangeF32 = GetAuthoredFixed32(authoredDesc, "AttackRange", 50 * 0x100);
        int attackRangeF32 = hasWeaponDescription ? weaponDescRangeF32 : unitDescAttackRangeF32;
        int clientSyncToleranceF32 = GetAuthoredFixed32(authoredWeapon, "ClientSyncTolerance", 0);
        int collisionRadiusF32 = GetAuthoredFixed32(authoredDesc, "CollisionRadius", 5 * 0x100);
        ResolveWorldEntityBoundingBoxF32(
            authoredCreature,
            spawnGcType ?? creatureData.gcType,
            out int boundingBoxRadiusXYF32,
            out int boundingBoxMinZF32,
            out int boundingBoxMaxZF32);
        int sizeModPercent = unchecked((ushort)GetAuthoredInt(authoredDesc, "SizeMod", 100));
        int scanFrequencyF32 = GetAuthoredBehaviorFixed32(authoredBehavior, authoredCreature, "ScanFrequency", 0x100);
        int moveSpeedF32 = GetAuthoredMoveSpeedF32(authoredDesc, creatureData);
        int walkSpeedF32 = GetAuthoredWalkSpeedF32(authoredCreature, authoredDesc, creatureData);
        GCNode globalKnobs = GCDatabase.Instance?.GlobalKnobs;
        if (globalKnobs == null || !globalKnobs.HasProperty("MovementSpeedModifier"))
            throw new InvalidDataException("GlobalKnobs missing client RPGSettings field MovementSpeedModifier");
        int speedMod = checked(GetAuthoredInt(authoredDesc, "SpeedMod", 100) + GetAuthoredInt(globalKnobs, "MovementSpeedModifier", 0));
        int wanderRangeF32 = GetAuthoredWanderRangeF32(authoredBehavior, authoredCreature);

        int damageTakenModPercent = GCDatabase.RoundFixed32ToInt(GetAuthoredFixed32(authoredDesc, "DamageTakenMod", 100 * 0x100));
        int damageImmunityPercent = GCDatabase.RoundFixed32ToInt(GetAuthoredFixed32(authoredDesc, "DamageImmunity", 0));
        int damageResistPercent = GCDatabase.RoundFixed32ToInt(GetAuthoredFixed32(authoredDesc, "DamageResist", 0));
        int magicResistF32 = GetAuthoredFixed32(authoredDesc, "MagicResist", GetAuthoredFixed32(authoredDesc, "MagicDamageResist", 0));

        string runtimeInstanceKey = !string.IsNullOrWhiteSpace(instanceKey) ? instanceKey : zoneName;
        RoomRuntime spawnRuntime = RequireInitializedRoomRuntime(runtimeInstanceKey, "SpawnMonster");
        if (spawnRuntime == null)
        {
            Debug.LogError($"[ROOM-RNG] Blocked monster spawn before client seed gcType='{gcType}' zone='{zoneName}' instance='{runtimeInstanceKey ?? "<null>"}'");
            return null;
        }
        if (!spawnRuntime.Initialized)
        {
            Debug.LogError($"[ROOM-RNG] Blocked monster spawn before client seed gcType='{gcType}' zone='{zoneName}' instance='{spawnRuntime.InstanceKey}'");
            return null;
        }
        SetCurrentRoomRuntime(spawnRuntime.InstanceKey, "SpawnMonster");

        byte tierLevel = GetLevelForTier(creatureDifficulty);
        var scaling = DungeonRunners.Gameplay.ZoneSpawner.Instance.ScalingFor(runtimeInstanceKey);
        byte zoneBase = scaling?.Level ?? 1;
        byte calculatedLevel = scaling?.MonsterLevel(encounterLevelOffset)
            ?? (byte)Math.Clamp((long)tierLevel + zoneBase + encounterLevelOffset, 1, 110);
        if (summonData != null)
            calculatedLevel = (byte)Math.Clamp((int)summonLevel.Value, 1, 110);
        spawnManipulators = ApplyStockUnitSkillAdmission(spawnManipulators, calculatedLevel);
        Debug.LogError($"[COMBAT] levelCalc tier={creatureDifficulty} tierLevel={tierLevel} zone={zoneName} zoneBase={zoneBase} encounterLevelOffset={encounterLevelOffset} level={calculatedLevel}");

        if (!TryAllocateMonsterComponentIds(
                out uint entityId,
                out uint behaviorId,
                out uint skillsId,
                out uint manipulatorsId,
                out uint modifiersId,
                out uint unitId))
        {
            Debug.LogError($"[COMBAT] creature='{gcType}' state=blocked reason=combat-network-id-exhausted range=0x{CombatNetworkIdMin:X4}-0x{CombatNetworkIdMax:X4}");
            return null;
        }
        if (ServerDiagnostics.IsEnabled("encounterTracking"))
            Debug.LogError($"[ENCOUNTER-TRACK] phase=monster-level entity={entityId} authoredGc='{gcType ?? ""}' authoredPath='{authoredCreature?.CanonicalPath ?? spawnGcType ?? creatureData.gcType ?? ""}' CreatureDifficulty='{creatureDifficulty ?? ""}' zoneBase={zoneBase} encounterLevelOffset={encounterLevelOffset} finalLevelWire={calculatedLevel}");

        bool isAlive = GetAuthoredBool(authoredDesc, "IsAlive", true);
        bool isOneHit = GetAuthoredBool(authoredDesc, "IsOneHit", false);
        uint initHPWire = (!isAlive && isOneHit)
            ? 256u
            : MonsterHealthTable.CalculateHPWireFixed32(calculatedLevel, unitDifficultyF32, maxHealthF32);
        bool useHenchmanCurves = GetAuthoredBool(authoredDesc, "UseHenchmanCurveTables", false);
        if (useHenchmanCurves && (isAlive || !isOneHit))
        {
            int healthCurveF32 = GCDatabase.Instance.RequireCurveValueFixed32("HenchmanHealth", calculatedLevel);
            int scaledHealthF32 = unchecked((int)(((long)maxHealthF32 * healthCurveF32) >> 8));
            int difficultyHealthF32 = unchecked((int)(((long)scaledHealthF32 * unitDifficultyF32) >> 8));
            initHPWire = unchecked((uint)(difficultyHealthF32 >> 8) << 8);
        }
        uint initManaWire = ResolveUnitDescMaxManaWire(authoredDesc);

        int healthRegenF32 = GetAuthoredFixed32(authoredDesc, "HealthRegen", 0);
        int manaRegenF32 = GetAuthoredFixed32(
            authoredDesc,
            authoredDesc != null && authoredDesc.HasProperty("ManaRegen") ? "ManaRegen" : "PowerRegen",
            0);

        if (_nextClientEntityUpdateTick < _combatTick)
            throw new InvalidOperationException($"Monster spawn client entity update tick {_nextClientEntityUpdateTick} precedes simulation tick {_combatTick}");
        uint entityUpdateAdmissionTick = _nextClientEntityUpdateTick;
        uint entityUpdateAdmissionDelayTicks = entityUpdateAdmissionTick - _combatTick;
        bool autoRespawn = GetAuthoredBool(authoredCreature, "AutoRespawn", GetAuthoredBool(authoredDesc, "AutoRespawn", false));
        bool respawnWhenClear = GetAuthoredBool(authoredCreature, "RespawnWhenClear", GetAuthoredBool(authoredDesc, "RespawnWhenClear", true));
        var monster = new Monster
        {
            Summoner = summoner,
            UseHenchmanCurveTables = useHenchmanCurves,
            ZoneAction = GetAuthoredString(authoredDesc, "ZoneAction", ""),
            EntityId = entityId,
            BehaviorId = behaviorId,
            SkillsId = skillsId,
            ManipulatorsId = manipulatorsId,
            ModifiersId = modifiersId,
            UnitId = unitId,
            UnitFlags = 0x6u | (autoRespawn ? 0x10000u : 0u) | (respawnWhenClear ? 0x20000u : 0u),

            GCType = creatureData.gcType,
            SpawnGCType = spawnGcType,
            BehaviourType = creatureData.behaviourType,
            Name = GetAuthoredString(authoredDesc, "Label", creatureData.name),
            Faction = creatureData.faction,
            FactionID = GetAuthoredInt(authoredDesc, "FactionID", 0),
            UnitDescIsAlwaysFriendly = GetAuthoredBool(authoredDesc, "IsAlwaysFriendly", false),
            UnitDescProjectileFilter = GetAuthoredInt(authoredDesc, "ProjectileFilter", -1),

            CreatureType = creatureData.creatureType,
            Element = creatureData.element,
            Tier = creatureDifficulty,
            Level = calculatedLevel,
            StockUnitLifespanF32 = GetAuthoredFixed32(authoredDesc, "Lifespan", 0),
            StockUnitLifespanIncrementF32 = GetAuthoredFixed32(authoredDesc, "LifespanInc", 0),
            DifficultyF32 = unitDifficultyF32,
            ExperienceDifficultyF32 = Math.Max(0, encounterDifficultyF32),
            ExperienceValueMultF32 = experienceValueMultF32,

            MaxHPWire = initHPWire,
            CurrentHPWire = initHPWire,
            UnitDescIsAlive = isAlive,
            MaxManaWire = initManaWire,
            CurrentManaWire = initManaWire,
            BaseDamage = creatureData.baseDamage,
            AttackRatingF32 = authoredDesc?.GetFixed32("AttackRating", 0x100) ?? 0x100,
            DamageModPercent = unchecked(100 + MonsterUnitStatsBuilder.ComputeBaseDamageMod(GetAuthoredFixed32(authoredDesc, "DamageMod", creatureData.DamageModF32), isAlive)),
            DamageTakenModPercent = damageTakenModPercent,
            DamageImmunityPercent = damageImmunityPercent,
            DamageResistPercent = damageResistPercent,
            CrushingResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "CrushingResist", 0), calculatedLevel),
            PiercingResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "PiercingResist", 0), calculatedLevel),
            SlashingResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "SlashingResist", 0), calculatedLevel),
            DefenseRatingF32 = authoredDesc?.GetFixed32("DefenseRating", 0x100) ?? 0x100,
            CritChanceF32 = authoredDesc?.GetFixed32("CriticalChance", 0x100) ?? 0x100,
            MagicCritChanceF32 = authoredDesc?.GetFixed32("MagicCriticalChance", 0x100) ?? 0x100,
            DivineResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "DivineResist", creatureData.DivineResistF32), calculatedLevel),
            FireResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "FireResist", creatureData.FireResistF32), calculatedLevel),
            IceResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "IceResist", creatureData.IceResistF32), calculatedLevel),
            PoisonResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "PoisonResist", creatureData.PoisonResistF32), calculatedLevel),
            ShadowResistRating = ResistanceRating(GetAuthoredFixed32(authoredDesc, "ShadowResist", creatureData.ShadowResistF32), calculatedLevel),
            MagicDamageResistPercent = GCDatabase.RoundFixed32ToInt(magicResistF32),
            HealthRegenF32 = healthRegenF32,
            HasAuthoredHealthRegen = authoredDesc != null && authoredDesc.HasProperty("HealthRegen"),
            ManaRegenF32 = manaRegenF32,
            HasAuthoredManaRegen = authoredDesc != null && (authoredDesc.HasProperty("ManaRegen") || authoredDesc.HasProperty("PowerRegen")),
            DamageVolatilityF32 = Math.Min(0x100, Math.Max(0, GetAuthoredWeaponFixed32(authoredWeapon, "DamageVolatility", 0x40))),
            WeaponDamageF32 = GetAuthoredWeaponFixed32(authoredWeapon, "Damage", 0x100),
            WeaponStunMod = hasWeaponDescription
                ? unchecked((ushort)authoredWeapon.GetInt("StunMod", 100))
                : Math.Max(0, GetAuthoredInt(authoredWeapon, "StunMod", 100)),
            StunMod = ResolveUnitDescStunMod(authoredDesc, isAlive),
            StunResist = ResolveUnitDescStunResist(authoredDesc, isAlive),
            FearResist = isAlive ? GetAuthoredFixed32(authoredDesc, "FearResist", 0) >> 8 : 100,
            WeaponClass = weaponClass,
            WeaponClassId = weaponClassId,
            WeaponSpeed = GetAuthoredInt(authoredWeapon, "WeaponSpeed", 100),
            WeaponDamageType = GetAuthoredString(authoredWeapon, "DamageType", "CRUSHING"),
            WeaponUsesProjectile = weaponUsesProjectile,
            WeaponShotType = weaponShotType,
            WeaponBurstCount = weaponUsesProjectile && weaponShotType == 1
                ? unchecked((byte)GetAuthoredInt(authoredWeapon, "BurstCount", 1)) : 1,
            WeaponProjectileSpeedF32 = weaponProjectileSpeedF32,
            WeaponProjectileSizeF32 = weaponProjectileSizeF32,
            WeaponProjectileSourceOffsetX = attackTiming.ProjectileSourceOffsetX,
            WeaponProjectileSourceOffsetY = attackTiming.ProjectileSourceOffsetY,
            WeaponProjectileSourceOffsetZ = attackTiming.ProjectileSourceOffsetZ,
            WeaponRangeF32 = weaponDescRangeF32,
            PosFixedX = posFixedX,
            PosFixedY = posFixedY,
            PosFixedZ = posFixedZ,
            SpawnPosFixedX = posFixedX,
            SpawnPosFixedY = posFixedY,
            SpawnPosFixedZ = posFixedZ,
            HeadingFixed = headingFixed,
            WorldEntityAnimationState = 1,
            WorldEntityAnimationId = 100,
            WorldEntityAnimationPlayTime = entityUpdateAdmissionTick,
            WorldEntityAnimationSpeed = 0x100,

            PerceptionRangeF32 = perceptionRangeF32,
            AggroRangeF32 = aggroRangeF32,
            ShoutRangeF32 = shoutRangeF32,
            LeashRangeF32 = leashRangeF32,
            AttackRangeF32 = attackRangeF32,
            UnitDescAttackRangeF32 = unitDescAttackRangeF32,
            FleeRangeF32 = fleeRangeF32,
            ClientSyncToleranceF32 = clientSyncToleranceF32,
            CollisionRadiusF32 = collisionRadiusF32,
            BoundingBoxRadiusXYF32 = boundingBoxRadiusXYF32,
            BoundingBoxMinZF32 = boundingBoxMinZF32,
            BoundingBoxMaxZF32 = boundingBoxMaxZF32,
            SizeModPercent = sizeModPercent,
            AttackType = attackType,
            IdleAction = idleAction,
            LogicType = logicType,
            AttackStyle = attackStyle,
            Retreatable = retreatable,
            RetreatRangeSquaredF32 = retreatRangeSquaredF32,
            Leashed = leashed,
            UseIdleTime = useIdleTime,
            BaseTime = idleBaseTime,
            VariableTime = idleVariableTime,
            AutoScan = autoScan,
            AvoidUnits = avoidUnits,
            TurnBeforeMoving = turnBeforeMoving,
            PlayerControlled = playerControlled,
            CollisionBand = collisionBand,
            CollisionPriority = collisionPriority,
            ScanFrequencyF32 = scanFrequencyF32,
            CorpseLingerTicks = (ushort)Mathf.Clamp(GetAuthoredInt(authoredDesc, "CorpseLingerTime", 900), 0, ushort.MaxValue),
            AutoRespawn = autoRespawn,
            RespawnRateTicks = (ushort)Mathf.Clamp(GetAuthoredInt(authoredCreature, "RespawnRate", GetAuthoredInt(authoredDesc, "RespawnRate", 3600)), 0, ushort.MaxValue),
            RespawnWhenClear = respawnWhenClear,
            AttackSpeedF32 = GetAuthoredFixed32(authoredDesc, "AttackSpeed", 0x100),
            AttackCooldownF32 = attackCooldownF32,
            HasAttackSound = HasAuthoredAttackSound(authoredDesc),
            AttackWeaponSoundCount = CountAuthoredSounds(authoredDesc, "WEAPONATTACK"),
            AttackRepeatSoundCount = CountAuthoredSounds(authoredDesc, "ATTACK"),
            AttackTotalFrames = attackTiming.TotalFrames,
            AttackHitFrames = attackTiming.HitFrames,
            AttackSoundFrames = attackTiming.SoundFrames,
            AttackFrameResolved = attackTiming.VariantResolved,
            AttackTimingSource = attackTiming.Source,
            AttackTimingReason = attackTiming.Reason,
            MoveSpeedF32 = moveSpeedF32,
            WalkSpeedF32 = walkSpeedF32,
            SpeedMod = speedMod,
            BaseSpeedMod = speedMod,
            WanderRangeF32 = wanderRangeF32,

            Manipulators = spawnManipulators.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase),
            ManipulatorOrder = new LinkedList<KeyValuePair<string, ManipulatorData>>(spawnManipulators),

            State = MonsterState.Idle,
            IsAlive = true,
            ZoneName = zoneName,
            InstanceKey = spawnRuntime.InstanceKey,
            EntityUpdateAdmissionTick = entityUpdateAdmissionTick,
            EntityUpdateAdmissionDelayTicks = entityUpdateAdmissionDelayTicks,
            AuthoredArchetypeAncestry = BuildAuthoredArchetypeAncestry(spawnGcType, creatureData.gcType),
            EncounterGroupKey = encounterGroupKey,
            SpawnBehaviourType = spawnBehaviourType,
            PlainUnitBehavior = string.Equals(
                authoredCreature?.GetChild("Behavior")?.Extends, "UnitBehavior", StringComparison.OrdinalIgnoreCase)
        };

        monster.DamageTypeId = hasWeaponDescription
            ? AuthoredWeaponTypes.GetDamageTypeId(authoredWeapon)
            : DamageResolver.ResolveDamageTypeId(monster.WeaponDamageType);
        monster.UnitMoverDesiredHeadingFixed = monster.HeadingFixed;
        monster.UnitMoverDesiredHeadingInit = true;
        int rawSpawnFixedZ = monster.PosFixedZ;
        bool terrainHeightResolved = TryResolveTerrainHeightFixed(
            monster,
            monster.PosFixedX,
            monster.PosFixedY,
            monster.PosFixedZ,
            out int terrainFixedZ,
            out string terrainSource);
        if (terrainHeightResolved)
        {
            monster.PosFixedZ = terrainFixedZ;
            monster.SpawnPosFixedZ = terrainFixedZ;
        }
        Debug.LogError($"[MON-SPAWN-Z] {monster.Name}#{entityId} rawFixedZ={rawSpawnFixedZ} resolved={terrainHeightResolved} terrainFixedZ={terrainFixedZ} appliedFixedZ={monster.PosFixedZ} posFixed=({monster.PosFixedX},{monster.PosFixedY}) source={terrainSource ?? "none"}");
        byte difficulty = 0;
        if (monster.Summoner == null && !DungeonRunners.Gameplay.WorldObjectSpawner.IsDestroyableObject(monster.GCType))
        {
            spawnRuntime.MonsterDifficulty ??= ResolveMonsterDifficulty?.Invoke(monster) ?? 0;
            difficulty = spawnRuntime.MonsterDifficulty.Value;
        }
        MonsterDifficultySettings.ApplyInitial(monster, difficulty);
        MaterializeMonsterUnitSlots(monster);
        InitializeMonsterAiRuntime(monster);
        ResetMonsterClientVisiblePositionFixed(monster, monster.PosFixedX, monster.PosFixedY, "SPAWN");
        _activeMonsters[entityId] = monster;
        RegisterEntityOrder(entityId, entityUpdateAdmissionTick);
        if (summonData != null && summonTransfer != null)
        {
            monster.CurrentHPWire = Math.Min(monster.MaxHPWire, summonTransfer.Health);
            monster.CurrentManaWire = Math.Min(monster.MaxManaWire, summonTransfer.Mana);
            monster.HealthCooldown = summonTransfer.HealthCooldown;
            monster.ManaCooldown = summonTransfer.ManaCooldown;
        }
        SetRuntimeMonsterHPWire(monster, monster.CurrentHPWire, false, "SPAWN");
        monster.RngSeed = spawnRuntime.Seed;
        monster.Rng = spawnRuntime.RoomRng;
        ConfigureMonsterPrimaryActiveSkill(monster);
        ConfigureMonsterProcModifiers(monster, authoredCreature);
        if (summonData != null)
            ConfigureSummonAuthoredAttributeModifiers(monster, authoredCreature);
        monster.Behavior = new Behavior.MonsterBehavior2();
        if (summonData != null)
            _pendingSummonInitializations.Add(entityId);
        else
            InitializeMonsterClientSimulation(monster);
        Debug.LogError($"[COMBAT] monster='{monster.Name}' roomRuntime='{monster.InstanceKey}' seed=0x{spawnRuntime.Seed:X8}");

        _componentToEntityMap[entityId] = entityId;
        _componentToEntityMap[behaviorId] = entityId;
        _componentToEntityMap[skillsId] = entityId;
        _componentToEntityMap[manipulatorsId] = entityId;
        _componentToEntityMap[modifiersId] = entityId;
        _componentToEntityMap[unitId] = entityId;

        int clientAttackRating = DamageResolver.ResolveMonsterAttackRating(monster);
        int clientDefenseRating = DamageResolver.ResolveMonsterDefenseRating(monster, 0);
        int monsterDamageTableF32 = ResolveMonsterDamageTableF32(monster.Level);
        int effectiveWeaponDamageF32 = monster.WeaponDamageF32;
        int effectiveDamageModPercent = Math.Max(100, monster.DamageModPercent);
        Debug.LogError($"[COMBAT] spawn name='{monster.Name}' id={entityId} level={calculatedLevel} hp={monster.MaxHP} damage={creatureData.baseDamage} unitDifficultyF32={monster.DifficultyF32} damageModPercent={monster.DamageModPercent} encounterDifficultyF32={monster.ExperienceDifficultyF32} effectiveDamageModPercent={effectiveDamageModPercent}");
        Debug.LogError($"[SPAWN-AUDIT] id={entityId} name='{monster.Name}' baseGc='{monster.GCType}' spawnGc='{monster.SpawnGCType}' zone='{zoneName}' group='{monster.EncounterGroupKey}' level={monster.Level} hpWire={monster.MaxHPWire} manaWire={monster.MaxManaWire} hpRegenF32={monster.HealthRegenF32} manaRegenF32={monster.ManaRegenF32} hpRegenFactor={ResolveMonsterHealthRegenFactor(monster)} manaRegenFactor={ResolveMonsterManaRegenFactor(monster)} unitDiffF32={monster.DifficultyF32} encounterDiffF32={monster.ExperienceDifficultyF32} attackRatingF32={monster.AttackRatingF32} attackRating={clientAttackRating} defenseRatingF32={monster.DefenseRatingF32} defenseRating={clientDefenseRating} critF32={monster.CritChanceF32} damageTableF32={monsterDamageTableF32} damageModPercent={monster.DamageModPercent} weaponClass={monster.WeaponClass}/{monster.WeaponClassId} damageType={monster.WeaponDamageType}/{monster.DamageTypeId} weaponDamageF32={effectiveWeaponDamageF32} volatilityF32={monster.DamageVolatilityF32} aggroF32={monster.AggroRangeF32} wanderF32={monster.WanderRangeF32} posFixed8=({monster.PosFixedX},{monster.PosFixedY},{monster.PosFixedZ})");
        Debug.LogError($"[COMBAT] componentIds entity={entityId} behavior={behaviorId} skills={skillsId} manipulators={manipulatorsId} modifiers={modifiersId} unit={unitId}");
        Debug.LogError($"[MON-ENTITY-ADMISSION] entity={entityId} creationTick={_combatTick} admissionTick={monster.EntityUpdateAdmissionTick} delay={monster.EntityUpdateAdmissionDelayTicks} sourceFunction=ServerEntityManager::updateClients@0x005DF010->updateEntities@0x005DED50");
        Debug.LogError($"[COMBAT] positionFixed=({posFixedX},{posFixedY},{posFixedZ}) perceptionRangeF32={monster.PerceptionRangeF32} aggroRangeF32={monster.AggroRangeF32} shoutRangeF32={monster.ShoutRangeF32} leashRangeF32={monster.LeashRangeF32} attackRangeF32={monster.AttackRangeF32} syncToleranceF32={monster.ClientSyncToleranceF32} collisionRadiusF32={monster.CollisionRadiusF32} boundingBoxRadiusXYF32={monster.BoundingBoxRadiusXYF32} boundingBoxZF32=({monster.BoundingBoxMinZF32},{monster.BoundingBoxMaxZF32}) attackSpeedF32={monster.AttackSpeedF32} cooldownF32={monster.AttackCooldownF32} walkSpeedF32={monster.WalkSpeedF32} wanderRangeF32={monster.WanderRangeF32} group={monster.EncounterGroupKey}");
        Debug.LogError($"[COMBAT] ai attackType={monster.AttackType} idleAction={monster.IdleAction} logicType={monster.LogicType} attackStyle={monster.AttackStyle} retreatable={monster.Retreatable} leashed={monster.Leashed} useIdleTime={monster.UseIdleTime} autoScan={monster.AutoScan} avoidUnits={monster.AvoidUnits} turnBeforeMoving={monster.TurnBeforeMoving} playerControlled={monster.PlayerControlled} collisionBand={monster.CollisionBand} collisionPriority={monster.CollisionPriority} scanFrequencyF32={monster.ScanFrequencyF32} fleeRangeF32={fleeRangeF32} retreatRangeSquaredF32={retreatRangeSquaredF32} teleportFrequencyF32={teleportFrequencyF32} teleportLimboTimeF32={teleportLimboTimeF32} baseTime={monster.BaseTime} variableTime={monster.VariableTime}");
        TraceMonsterState(monster, "spawn", null, -1, monster.AttackRangeF32, "spawn");

        OnMonsterSpawned?.Invoke(monster);
        return monster;
    }

    private bool HasEnemyWithinMonsterPerception(Monster monster)
    {
        if (monster == null || monster.PerceptionRangeF32 < 0)
            return false;
        long rangeFixed = monster.PerceptionRangeF32;
        long rangeSquared = rangeFixed * rangeFixed;
        foreach (CombatTarget player in GetCombatTargetsInEntityOrder())
        {
            if (player == null || !player.IsAlive || !player.HasUnitState || !IsMonsterEnemyOfTarget(monster, player))
                continue;
            if (!MatchesInstance(monster, player.InstanceKey))
                continue;
            long deltaX = (long)player.PosFixedX - monster.PosFixedX;
            long deltaY = (long)player.PosFixedY - monster.PosFixedY;
            if (deltaX * deltaX + deltaY * deltaY <= rangeSquared)
                return true;
        }
        return false;
    }

    private void BeginStockUnitSpawn(Monster monster)
    {
        monster.CombatCredit.Clear();
        monster.StockUnitState = 4;
        monster.UnitFlags &= 0xFFFFE7FF;
        monster.CurrentHPWire = monster.MaxHPWire;
        monster.CurrentManaWire = monster.MaxManaWire;
        monster.PosFixedX = monster.SpawnPosFixedX;
        monster.PosFixedY = monster.SpawnPosFixedY;
        monster.PosFixedZ = monster.SpawnPosFixedZ;
        monster.IsAlive = true;
        monster.State = MonsterState.Idle;
        monster.DeathLifecycleActive = false;
        monster.DeathRemoveSent = false;
        monster.StockUnitStateTicksRemaining = 0;
        monster.OnDeadTicksRemaining = 0;
        monster.OnDeadDispatched = false;
        monster.MoveInDirectionHeadingInit = false;
        monster.UnitMoverMovingThisFrame = false;
        monster.SpeedMod = monster.BaseSpeedMod;
        _monsterRuntimeDamageCommitted.Remove(monster.EntityId);
        monster.ResetRegeneration(_combatTick);
        EntitySynchInfoAuthority.Instance.RegisterMonster(monster);
        ResetMonsterClientVisiblePositionFixed(monster, monster.PosFixedX, monster.PosFixedY, "StockUnit::initState4");
        foreach (CombatPlayer player in GetPlayersInEntityOrder())
            if (player != null && MatchesInstance(monster, player.InstanceKey))
                ResetMonsterClientVisiblePositionFixed(monster, player.EntityId, monster.PosFixedX, monster.PosFixedY, "StockUnit::initState4");
        MeleeBehaviorContext context = BuildMeleeBehaviorContextForMonster(monster);
        if (monster.Behavior == null || context == null || !monster.Behavior.BeginSpawn(context))
            throw new InvalidOperationException($"StockUnit spawn action rejected for entity {monster.EntityId}");
        Debug.LogError($"[MON-DEATH-LIFECYCLE] state=4 spawn {monster.Name}#{monster.EntityId} pos=({monster.PosFixedX},{monster.PosFixedY},{monster.PosFixedZ}) sourceFunction=StockUnit::initState@0x005032A0->Behavior::doInterruptLocal@0x00515290");
    }
}
