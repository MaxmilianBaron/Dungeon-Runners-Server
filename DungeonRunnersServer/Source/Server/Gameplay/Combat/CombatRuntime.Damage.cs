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
namespace DungeonRunners.Combat
{
public partial class CombatRuntime
    {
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
            _monsterHPRegenLastTick[monster.EntityId] = _combatTick;
            _monsterManaRegenLastTick[monster.EntityId] = _combatTick;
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

        public void LogMonsterClientVisibleSwingNoDamage(Monster monster, string reason)
        {
            if (monster == null || !monster.IsAlive) return;
            uint hp = GetRuntimeMonsterHPWire(monster, "SWING-NO-DAMAGE");
            Debug.LogError($"[MON-HP-TRUTH] NO-DAMAGE {monster.Name}#{monster.EntityId} hp={hp / 256f:F2}/{monster.MaxHPWire / 256f:F2} reason={reason ?? "unknown"}");
        }

        public bool ApplyPlayerDamageToMonsterWire(Monster monster, uint damageWire, string source, out uint oldHPWire, out uint newHPWire, out bool died, uint clientDamageTick = 0, int damageTypeId = 0, int weaponClassId = 0, uint rawDamageWire = 0, int attackerLevel = 1, byte damageKind = 0, bool spellEffectResistResolved = false, bool spellEffectVulnerable = false, uint sourceEntityId = 0)
        {
            oldHPWire = 0;
            newHPWire = 0;
            died = false;
            if (monster == null || !monster.IsAlive || damageWire == 0) return false;

            oldHPWire = PeekRuntimeMonsterHPWire(monster);
            newHPWire = oldHPWire;

            DamageQueryResult query = ApplyDamageQueryWire(damageWire, monster, damageTypeId, damageKind, source, attackerLevel, spellEffectResistResolved, spellEffectVulnerable);
            uint adjustedDamageWire = query.AdjustedDamageWire;
            if (adjustedDamageWire == 0)
            {
                newHPWire = oldHPWire;
                Debug.LogError($"[MONSTER-DAMAGE] source={source ?? "unknown"} target={monster.Name}#{monster.EntityId} damageWire={damageWire} adjustedWire=0 hp={oldHPWire}->{newHPWire}/{monster.MaxHPWire} died=False clientTick={clientDamageTick} result={query.ResultName}");
                Debug.LogError($"[CLIENT-DAMAGE-CONTRACT] source={source ?? "unknown"} target={monster.Name}#{monster.EntityId} weaponClassId={weaponClassId} damageTypeId={damageTypeId} rawRollWire={(rawDamageWire != 0 ? rawDamageWire : damageWire)} preQueryWire={damageWire} damageTakenMod={query.DamageTakenMod:F2} typeMod={query.DamageTypeMod:F2} postQueryWire=0 hp={oldHPWire}->{newHPWire}/{monster.MaxHPWire} resist={query.ResultName} resistRaw=0x{query.ResistRaw:X8} resistChance={query.ResistChanceWire / 256f:F2} clientTick={clientDamageTick}");
                TraceDesyncForensics(monster, "damage-resolve", source, null, oldHPWire, newHPWire, damageWire, clientDamageTick == 0 ? (uint?)null : clientDamageTick, null);
                return false;
            }

            newHPWire = adjustedDamageWire >= oldHPWire ? 0u : oldHPWire - adjustedDamageWire;
            RecordMonsterCombatParticipation(monster, sourceEntityId, oldHPWire - newHPWire);
            SetRuntimeMonsterHPWire(monster, newHPWire, true, source ?? "damage");
            if (SimulationParityLedger.OperationTracking)
                SimulationParityLedger.RecordOperation("damage", "apply/monster", new
                {
                    TargetEntityId = monster.EntityId, DamageWire = adjustedDamageWire, source, Before = oldHPWire, After = newHPWire
                }, sourceEntityId);

            if (newHPWire == 0)
            {
                MarkMonsterDead(monster, source);
                died = true;
            }

            Debug.LogError($"[MONSTER-DAMAGE] source={source ?? "unknown"} target={monster.Name}#{monster.EntityId} damageWire={damageWire} adjustedWire={adjustedDamageWire} hp={oldHPWire}->{newHPWire}/{monster.MaxHPWire} died={died} clientTick={clientDamageTick} result={query.ResultName}");
            Debug.LogError($"[CLIENT-DAMAGE-CONTRACT] source={source ?? "unknown"} target={monster.Name}#{monster.EntityId} weaponClassId={weaponClassId} damageTypeId={damageTypeId} rawRollWire={(rawDamageWire != 0 ? rawDamageWire : damageWire)} preQueryWire={damageWire} damageTakenMod={query.DamageTakenMod:F2} typeMod={query.DamageTypeMod:F2} postQueryWire={adjustedDamageWire} hp={oldHPWire}->{newHPWire}/{monster.MaxHPWire} resist={query.ResultName} resistRaw=0x{query.ResistRaw:X8} resistChance={query.ResistChanceWire / 256f:F2} clientTick={clientDamageTick}");
            Debug.LogError($"[MON-HP-TRUTH] COMPUTED {monster.Name}#{monster.EntityId} source={source ?? "unknown"} hp={oldHPWire / 256f:F2}->{newHPWire / 256f:F2}/{monster.MaxHPWire / 256f:F2} dmg={adjustedDamageWire / 256f:F2}");
            TraceDesyncForensics(monster, "damage-apply", source, null, oldHPWire, newHPWire, adjustedDamageWire, clientDamageTick == 0 ? (uint?)null : clientDamageTick, null);
            return true;
        }

        public bool ApplyPlayerWeaponDamageToMonsterWire(Monster monster, WeaponDamageResult damageResult, string source, out uint oldHPWire, out uint newHPWire, out bool died, out uint effectRaw, MersenneTwister effectRng, string effectActor, uint clientDamageTick = 0, uint sourceEntityId = 0, byte damageKind = 0, bool hasDamagePosition = false, int damagePositionFixedX = 0, int damagePositionFixedY = 0)
        {
            oldHPWire = 0;
            newHPWire = monster != null ? PeekRuntimeMonsterHPWire(monster) : 0;
            died = false;
            effectRaw = 0;
            if (monster == null || damageResult == null || !damageResult.IsHit || damageResult.IsBlocked || damageResult.DamageWire == 0)
                return false;

            string baseSource = source ?? "WeaponDamage";
            string rngActor = effectActor ?? "player-weapon";
            bool applied = ApplyPlayerDamageToMonsterWire(
                monster,
                damageResult.DamageWire,
                baseSource,
                out oldHPWire,
                out newHPWire,
                out died,
                clientDamageTick,
                damageResult.DamageTypeId,
                damageResult.WeaponClassId,
                damageResult.DamageWire,
                damageResult.AttackerLevel,
                damageKind, sourceEntityId: sourceEntityId);
            if (!applied)
                return false;

            int stunMod = ResolveWeaponDamageStunMod(damageResult);
            uint primaryAppliedWire = oldHPWire > newHPWire ? oldHPWire - newHPWire : 0;
            effectRaw = ConsumeOnApplyDamageEffectRng(effectRng, rngActor, monster, oldHPWire, newHPWire, primaryAppliedWire, stunMod, damageResult.AttackerLevel, sourceEntityId, baseSource, hasDamagePosition, damagePositionFixedX, damagePositionFixedY);
            DispatchPlayerDamageEvents(sourceEntityId, monster, primaryAppliedWire, null, baseSource);


            uint totalAppliedWire = primaryAppliedWire;
            if (damageResult.DamageAdds != null)
            {
                foreach (WeaponDamageEvent add in damageResult.DamageAdds)
                {
                    if (add == null || add.DamageWire == 0)
                        continue;

                    string addSource = $"{baseSource}-WeaponDamageAdd-{add.Element}";
                    if (died)
                    {
                        // Weapon::ApplyWeaponDamageAdds still queries each element after a lethal hit.
                        // No HP change, reaction or second death can follow that query.
                        ApplyDamageQueryWire(add.DamageWire, monster, add.DamageTypeId, 3, addSource, damageResult.AttackerLevel);
                        continue;
                    }
                    if (!monster.IsAlive || PeekRuntimeMonsterHPWire(monster) == 0)
                        break;

                    bool addApplied = ApplyPlayerDamageToMonsterWire(
                        monster,
                        add.DamageWire,
                        addSource,
                        out uint addOldHPWire,
                        out uint addNewHPWire,
                        out bool addDied,
                        clientDamageTick,
                        add.DamageTypeId,
                        damageResult.WeaponClassId,
                        add.DamageWire,
                        damageResult.AttackerLevel,
                        3, sourceEntityId: sourceEntityId);
                    if (!addApplied)
                        continue;

                    uint appliedWire = addOldHPWire > addNewHPWire ? addOldHPWire - addNewHPWire : 0;
                    uint addEffectRaw = ConsumeOnApplyDamageEffectRng(effectRng, rngActor, monster, addOldHPWire, addNewHPWire, appliedWire, stunMod, damageResult.AttackerLevel, sourceEntityId, addSource);
                    DispatchPlayerDamageEvents(sourceEntityId, monster, appliedWire, null, addSource);

                    totalAppliedWire = ClampWireAdd(totalAppliedWire, appliedWire);
                    newHPWire = addNewHPWire;
                    died |= addDied;
                    Debug.LogError($"[CLIENT-DAMAGE-ADD] source={baseSource} target={monster.Name}#{monster.EntityId} element={add.Element} damageTypeId={add.DamageTypeId} weaponAdd={add.WeaponAdd} bonus={add.DamageBonus} mod={add.DamageMod} weaponDamageF32={add.WeaponDamageF32} preQueryWire={add.DamageWire} hp={addOldHPWire}->{addNewHPWire}/{monster.MaxHPWire} died={addDied} effectRaw=0x{addEffectRaw:X8} clientTick={clientDamageTick}");
                }
            }

            if (primaryAppliedWire > 0 && !died && damageResult.AttackerState?.ShadowRage != null)
            {
                OnPlayerWeaponSkillHit?.Invoke(sourceEntityId, monster);
                newHPWire = PeekRuntimeMonsterHPWire(monster);
                died = !monster.IsAlive || newHPWire == 0;
            }
            if (damageResult.AttackerState != null && primaryAppliedWire > 0)
                damageResult.AttackerState.ApplyOnDamageCallback(primaryAppliedWire, baseSource);

            Debug.LogError($"[CLIENT-WEAPON-DAMAGE-REPLAY] source={baseSource} target={monster.Name}#{monster.EntityId} primaryWire={damageResult.DamageWire} addCount={(damageResult.DamageAdds != null ? damageResult.DamageAdds.Count : 0)} totalRawWire={damageResult.TotalDamageWire} totalAppliedWire={totalAppliedWire} hp={oldHPWire}->{newHPWire}/{monster.MaxHPWire} result={damageResult.ResultName} died={died} effectRaw=0x{effectRaw:X8}");
            return true;
        }

        private bool ApplyMonsterOnDamageCallback(Monster monster, uint appliedDamageWire, string source)
        {
            if (monster == null || appliedDamageWire == 0 || monster.Slots == null) return false;
            int hpSteal = monster.Slots.Get(UnitSlot.HitPointSteal);
            int manaSteal = monster.Slots.Get(UnitSlot.ManaPointSteal);
            if (hpSteal <= 0 && manaSteal <= 0) return false;

            uint oldHP = PeekRuntimeMonsterHPWire(monster);
            uint oldMana = monster.CurrentManaWire;
            uint nextHP = oldHP;
            uint nextMana = oldMana;

            if (hpSteal > 0 && oldHP > 0 && monster.MaxHPWire > 0)
            {
                ulong heal = ((ulong)appliedDamageWire * (uint)hpSteal) / 100UL;
                if (heal > 0)
                {
                    ulong hp = (ulong)oldHP + heal;
                    nextHP = hp >= monster.MaxHPWire ? monster.MaxHPWire : (uint)hp;
                    if (nextHP != oldHP)
                        SetRuntimeMonsterHPWire(monster, nextHP, false, $"{source ?? "Damage::apply"}:Unit::onDamageCallback");
                }
            }

            if (manaSteal > 0 && monster.MaxManaWire > 0)
            {
                ulong restore = ((ulong)appliedDamageWire * (uint)manaSteal) / 100UL;
                if (restore > 0)
                {
                    ulong mana = (ulong)oldMana + restore;
                    nextMana = mana >= monster.MaxManaWire ? monster.MaxManaWire : (uint)mana;
                    monster.CurrentManaWire = nextMana;
                }
            }

            bool changed = oldHP != nextHP || oldMana != nextMana;
            if (changed)
                Debug.LogError($"[DAMAGE-CALLBACK] source=monster monster={monster.Name}#{monster.EntityId} hpSteal={hpSteal} manaSteal={manaSteal} appliedWire={appliedDamageWire} hp={oldHP}->{nextHP}/{monster.MaxHPWire} mana={oldMana}->{nextMana}/{monster.MaxManaWire} sourceFunction=Unit::onDamageCallback@0x0050C470");
            return changed;
        }

        private static uint ClampWireAdd(uint left, uint right)
        {
            ulong sum = (ulong)left + right;
            return sum >= uint.MaxValue ? uint.MaxValue : (uint)sum;
        }

        public bool ObserveClientMonsterHP(Monster monster, uint clientHPWire, string source)
        {
            if (monster == null) return false;
            uint runtimeHPWire = PeekRuntimeMonsterHPWire(monster);
            bool matches = clientHPWire == runtimeHPWire;
            Debug.LogError($"[{source}] Monster HP diagnostic: {monster.Name}#{monster.EntityId} received={clientHPWire} runtime={runtimeHPWire} result={(matches ? "match" : "mismatch-non-authoritative")}");
            return matches;
        }

        public bool CanSendMonsterEntitySynchInfoHP(Monster monster, string packetName)
        {
            if (monster == null) return false;
            return TryResolveMonsterEntitySynchInfoHP(monster, packetName, out _);
        }

        private static bool PreserveMonsterWanderMoverState(Monster monster)
        {
            if (monster?.Behavior?.CurrentAction != Behavior.MonsterBehavior2.ActionSlot.Wander
                || !WanderSimulator.Instance.TryGetSnapshot(monster.EntityId, out WanderStateSnapshot wander))
                return false;
            if (wander.FixedInit)
            {
                monster.PosFixedX = wander.FixedX;
                monster.PosFixedY = wander.FixedY;
            }
            if (wander.FixedZInit)
                monster.PosFixedZ = wander.FixedZ;
            if (wander.HeadingInit)
            {
                monster.HeadingFixed = wander.HeadingFixed;
                monster.ChaseHeadingFixed = wander.HeadingFixed;
                monster.ChaseHeadingInit = true;
                monster.UnitMoverDesiredHeadingFixed = wander.HeadingFixed;
                monster.UnitMoverDesiredHeadingInit = true;
            }
            monster.UnitMoverMovingThisFrame = wander.MovingThisFrame;
            monster.RetiredWanderMoverActive = wander.HasTarget;
            monster.RetiredWanderTargetFixedX = wander.TargetFixedX;
            monster.RetiredWanderTargetFixedY = wander.TargetFixedY;
            return true;
        }

        private bool AdvanceRetiredWanderMover(Monster monster)
        {
            if (monster == null
                || !monster.IsAlive
                || !monster.RetiredWanderMoverActive
                || WanderSimulator.Instance.IsRegisteredEntity(monster.EntityId)
                || monster.UnitMoverPathOwner != 0
                || monster.MoveInDirectionHeadingInit
                || monster.SearchForAttackMoveActive
                || monster.FollowRepositionMoveActive
                || monster.FollowFindLineOfSightMoveActive
                || monster.Behavior?.FollowMovesTowardTarget == true
                || monster.Behavior?.UseTargetActive == true)
                return false;
            int stepFixed = ResolveMonsterMovementStepFixed(monster, out _);
            int turnRateFixed = UnitMover.TurnRatePerTickFixed(monster.TurnRateDegrees);
            UnitMover.StepTowardFixedHeading(monster.PosFixedX, monster.PosFixedY, monster.HeadingFixed, monster.RetiredWanderTargetFixedX, monster.RetiredWanderTargetFixedY,
                stepFixed, turnRateFixed, monster.UnitMoverMovingThisFrame, out int nextFixedX, out int nextFixedY, out int nextHeadingFixed, out bool arrived);
            PathMap pathMap = PathMapCatalog.Instance.GetPathMap(!string.IsNullOrWhiteSpace(monster.InstanceKey) ? monster.InstanceKey : monster.ZoneName);
            ResolveMonsterMovementFixed(monster, pathMap, monster.PosFixedX, monster.PosFixedY, monster.PosFixedZ, nextFixedX, nextFixedY, out nextFixedX, out nextFixedY, out int nextFixedZ, _combatTick);
            monster.UnitMoverMovingThisFrame = nextFixedX != monster.PosFixedX || nextFixedY != monster.PosFixedY;
            monster.PosFixedX = nextFixedX;
            monster.PosFixedY = nextFixedY;
            monster.PosFixedZ = nextFixedZ;
            monster.HeadingFixed = nextHeadingFixed;
            monster.ChaseHeadingFixed = nextHeadingFixed;
            monster.ChaseHeadingInit = true;
            if (arrived)
            {
                monster.RetiredWanderMoverActive = false;
                monster.UnitMoverDesiredHeadingFixed = nextHeadingFixed;
                monster.UnitMoverDesiredHeadingInit = true;
                monster.UnitMoverMovingThisFrame = false;
            }
            return true;
        }

        private bool AggroMonster(Monster monster, CombatTarget player, string reason)
        {
            if (monster == null || player == null || !monster.IsAlive) return false;
            if (!IsMonsterEnemyOfTarget(monster, player)) return false;
            bool firstAggro = !monster.AggroTriggered || monster.TargetId != player.EntityId;
            bool hadWanderMover = firstAggro && PreserveMonsterWanderMoverState(monster);
            monster.ProximityTargetScanMatched = false;
            monster.ProximityAttackInputApplyTick = 0;
            monster.DeferredTargetScanMessagePending = false;
            monster.DeferredTargetScanMessageReleased = false;
            monster.BehaviorAssistSourceEntityId = 0;
            monster.BehaviorTargetUsesClientSimulationPosition = false;
            monster.AggroTriggered = true;
            monster.TargetId = player.EntityId;
            monster.AlertSourceEntityId = 0;
            monster.State = MonsterState.Combat;
            monster.Ai?.PostMessage(MonsterMessageId.TargetChanged, reason);
            monster.Ai?.SetState(MonsterStateId.Attack, "aggro-target");
            if (firstAggro)
            {
                if (hadWanderMover)
                    monster.WanderActionTerminationPending = true;
                monster.AttackPending = false;
                monster.AttackSoundPending = false;
                Debug.LogError($"[SERVER-AGGRO] {monster.Name} -> {player.Name} reason={reason}");
            }
            TraceMonsterState(monster, "aggro", player, Distance2DFixed(monster.PosFixedX, monster.PosFixedY, player.PosFixedX, player.PosFixedY), ResolveMonsterEffectiveAttackRangeFixed(monster), reason);
            return firstAggro;
        }

        internal bool CanReceiveMonsterShout(Monster listener, uint simulationTick)
        {
            // A spawned unit enters the client's world at its first entity update.
            // Earlier alerts must not seed its target before the client can hear them.
            return IsMonsterEntityUpdateAdmitted(listener, simulationTick)
                && listener.IsAlive && !listener.AggroTriggered && listener.TargetId == 0;
        }

        private void PropagateMonsterShout(Monster source, CombatTarget player)
        {
            int shoutFixed = ResolveMonsterShoutRangeFixed(source);
            if (source == null || player == null || shoutFixed <= 0) return;
            long shoutSq = ((long)shoutFixed * shoutFixed) >> 8;
            string pathMapKey = ResolveMonsterPathMapKey(source);
            var ranked = new List<(Monster Monster, long DistanceSq)>();
            foreach (var monster in GetAllMonsters())
            {
                if (monster == source || !CanReceiveMonsterShout(monster, _combatTick)) continue;
                if (!string.Equals(ResolveMonsterPathMapKey(monster), pathMapKey, StringComparison.OrdinalIgnoreCase)) continue;

                int dx = monster.PosFixedX - source.PosFixedX;
                int dy = monster.PosFixedY - source.PosFixedY;
                int dz = monster.PosFixedZ - source.PosFixedZ;
                long distSq = (((long)dx * dx) >> 8) + (((long)dy * dy) >> 8) + (((long)dz * dz) >> 8);
                if (distSq > shoutSq) continue;
                ranked.Add((monster, distSq));
            }
            ranked.Sort((left, right) =>
            {
                int distanceCompare = left.DistanceSq.CompareTo(right.DistanceSq);
                return distanceCompare != 0
                    ? distanceCompare
                    : left.Monster.EntityId.CompareTo(right.Monster.EntityId);
            });
            foreach (var candidate in ranked)
            {
                Monster monster = candidate.Monster;
                if (!HasAlertEncounterRelation(monster, source, out string relation))
                {
                    Debug.LogError($"[SERVER-SHOUT] source={source.EntityId} target={monster.EntityId} shoutF32={source.ShoutRangeF32} distFixed8={Distance2DFixed(source.PosFixedX, source.PosFixedY, monster.PosFixedX, monster.PosFixedY)} action=ignored relation={relation} sourceGroup={source.EncounterGroupKey ?? ""} targetGroup={monster.EncounterGroupKey ?? ""}");
                    continue;
                }

                int alertDistanceFixed = Distance2DFixed(source.PosFixedX, source.PosFixedY, monster.PosFixedX, monster.PosFixedY);
                Debug.LogError($"[SERVER-SHOUT] source={source.EntityId} target={monster.EntityId} shoutF32={source.ShoutRangeF32} distFixed8={alertDistanceFixed} action=notify-friend relation={relation} sourceTarget={source.TargetId} sourceGroup={source.EncounterGroupKey ?? ""} targetGroup={monster.EncounterGroupKey ?? ""}");
                TraceMonsterState(monster, "alert", player, alertDistanceFixed, ResolveMonsterEffectiveAttackRangeFixed(monster), $"source={source.EntityId} relation={relation}");
                AdmitMonsterAssist(monster, source, player, relation, "notifyFriends");
            }
        }

        private static int ResolveWeaponDamageStunMod(WeaponDamageResult damageResult)
        {
            PlayerState state = damageResult?.AttackerState;
            int weaponStunMod = unchecked((ushort)Math.Max(0, state?.WeaponStunMod ?? 100));
            int unitStunMod = Math.Max(0, state?.StunMod ?? 100);
            int product = unchecked(weaponStunMod * unitStunMod);
            return unchecked((ushort)(product / 100));
        }

        private static int ResolveMonsterWeaponDamageStunMod(Monster monster)
        {
            int weaponStunMod = unchecked((ushort)Math.Max(0, monster?.WeaponStunMod ?? 100));
            int unitStunMod = Math.Max(0, monster?.Slots?.Get(UnitSlot.StunMod, monster.StunMod) ?? 100);
            int product = unchecked(weaponStunMod * unitStunMod);
            return unchecked((ushort)(product / 100));
        }

        private static int ResolveSpellDamageStunMod(int effectStunMod, int unitStunMod)
        {
            int effect = unchecked((ushort)effectStunMod);
            int product = unchecked(effect * unitStunMod);
            return unchecked((ushort)(product / 100));
        }

        private bool AdmitMonsterAssist(Monster monster, Monster alertSource, CombatTarget target, string relation, string source)
        {
            if (monster == null || alertSource == null || target == null || !monster.IsAlive || monster.AggroTriggered || monster.TargetId != 0)
                return false;
            bool hadWanderMover = PreserveMonsterWanderMoverState(monster);
            monster.AlertSourceEntityId = 0;
            monster.BehaviorAssistSourceEntityId = 0;
            monster.AggroTriggered = true;
            monster.TargetId = target.EntityId;
            monster.State = MonsterState.Combat;
            monster.Ai?.SetState(MonsterStateId.Assist, source);
            monster.Ai?.PostMessage(MonsterMessageId.AlertChanged, source);
            EncounterLogAssistNotActive(monster, source);
            if (hadWanderMover)
                monster.WanderActionTerminationPending = true;
            monster.AttackPending = false;
            monster.AttackSoundPending = false;
            monster.BehaviorAssistSourceEntityId = alertSource.EntityId;
            NotifyMonsterBehaviorThreatInput(monster, target, true);
            Debug.LogError($"[SERVER-ASSIST] source={alertSource.Name}#{alertSource.EntityId} target={monster.Name}#{monster.EntityId} copiedTarget={target.Name}#{target.EntityId} relation={relation} source={source ?? "unknown"}");
            TraceMonsterState(monster, "assist", target, Distance2DFixed(monster.PosFixedX, monster.PosFixedY, target.PosFixedX, target.PosFixedY), ResolveMonsterEffectiveAttackRangeFixed(monster), $"source={alertSource.EntityId} relation={relation}");
            return true;
        }

        private bool PlayerHasIncomingAttacker(uint playerEntityId, uint exceptEntityId = 0)
        {
            foreach (var monster in GetAllMonsters())
            {
                if (monster == null || !monster.IsAlive || !monster.AggroTriggered) continue;
                if (exceptEntityId != 0 && monster.EntityId == exceptEntityId) continue;
                if (monster.TargetId == playerEntityId) return true;
            }
            return false;
        }

        public IEnumerable<Monster> GetAllMonsters()
        {
            foreach (uint entityId in _entityOrder)
                if (_activeMonsters.TryGetValue(entityId, out Monster monster))
                    yield return monster;
        }

        private IEnumerable<CombatPlayer> GetPlayersInEntityOrder()
        {
            foreach (uint entityId in _entityOrder)
                if (_players.TryGetValue(entityId, out CombatPlayer player))
                    yield return player;
        }
        public void UnregisterPlayer(uint entityId, bool preserveAttributeModifiers = false)
        {
            CancelMoveToPointPathRequestsForEntity(entityId);
            if (_players.TryGetValue(entityId, out CombatPlayer removedPlayer))
            {
                RemoveOwnedSummons(removedPlayer, preserveAttributeModifiers);
                RemovePlayerAnchoredMonsterAurasForAnchor(entityId, "UnregisterPlayer");
                RemovePlayerDamageModifiersForTarget(entityId, "UnregisterPlayer", false);
                removedPlayer.PlayerState?.InitializeEntityEpochRuntime(preserveAttributeModifiers);
            }
            if (!preserveAttributeModifiers)
            {
                string modifierKeyPrefix = entityId + ":";
                string[] modifierKeys = _playerModifierNetworkIds.Keys
                    .Where(key => key.StartsWith(modifierKeyPrefix, StringComparison.Ordinal))
                    .ToArray();
                foreach (string modifierKey in modifierKeys)
                    _playerModifierNetworkIds.Remove(modifierKey);
            }
            _players.Remove(entityId);
            UnregisterEntityOrder(entityId);
            int clearedMonsters = 0;
            foreach (var monster in GetAllMonsters())
            {
                if (monster == null) continue;
                if (removedPlayer != null)
                    monster.CombatCredit.Remove(removedPlayer);
                if (ClearMonsterTargetStateForLostPlayer(monster, entityId, "UnregisterPlayer"))
                    clearedMonsters++;
            }
            Debug.LogError($"[COMBAT-LIFECYCLE] unregistered player {entityId} and cleared monster targeting state count={clearedMonsters} preserveAttributeModifiers={preserveAttributeModifiers}");
        }

        private bool ClearMonsterTargetStateForLostPlayer(Monster monster, uint lostPlayerEntityId, string source)
        {
            if (monster == null || !monster.IsAlive || monster.State == MonsterState.Dead)
                return false;

            uint followTargetEntityId = ResolveMonsterFollowTargetEntityId(monster);
            bool touchesLostPlayer = lostPlayerEntityId != 0 &&
                (monster.TargetId == lostPlayerEntityId ||
                 followTargetEntityId == lostPlayerEntityId ||
                 monster.CombatContactTargetId == lostPlayerEntityId ||
                 monster.SelectedActiveSkillTargetEntityId == lostPlayerEntityId);
            bool hasRuntimeTargetState =
                monster.TargetId != 0 ||
                followTargetEntityId != 0 ||
                monster.CombatContactTargetId != 0 ||
                monster.SelectedActiveSkillTargetEntityId != 0 ||
                monster.AlertSourceEntityId != 0 ||
                monster.AggroTriggered ||
                monster.AggroSent ||
                monster.AttackPending ||
                monster.AttackSoundPending ||
                monster.AttackClientVisible ||
                monster.AttackContactOnly ||
                monster.AttackHitResolved ||
                monster.UsePrimaryActiveSkillThisAttack ||
                monster.State == MonsterState.Chase ||
                monster.State == MonsterState.Combat ||
                monster.State == MonsterState.Attacking;
            uint runtimeTargetId = monster.TargetId != 0 ? monster.TargetId : followTargetEntityId;
            bool targetMissing = runtimeTargetId == 0 || !TryGetCombatTarget(runtimeTargetId, out _);
            if (!hasRuntimeTargetState || (!touchesLostPlayer && !targetMissing))
                return false;

            MonsterState oldState = monster.State;
            uint oldTarget = monster.TargetId;
            uint oldContact = monster.CombatContactTargetId;
            bool oldAggro = monster.AggroTriggered;
            bool oldPending = monster.AttackPending;

            ClearMonsterMoveToPointPath(monster, 0);
            monster.ClearTarget();
            monster.AggroTriggered = false;
            monster.AggroSent = false;
            monster.AttackPending = false;
            monster.AttackSoundPending = false;
            monster.AttackClientVisible = false;
            monster.AttackActionQueued = false;
            monster.AttackActionAdmissionTick = 0;
            monster.AttackContactOnly = false;
            monster.AttackHitResolved = false;
            monster.UsePrimaryActiveSkillThisAttack = false;
            monster.SearchForAttackMoveActive = false;
            monster.AttackStartTick = 0;
            monster.AttackCommitTick = 0;
            monster.AttackSoundTick = 0;
            monster.AttackEndTick = 0;
            monster.AttackUseRaw = 0;
            monster.AttackSoundRaw = 0;
            monster.AttackSoundGateRaw = 0;
            monster.AttackSoundRepeatRaw = 0;
            ClearMonsterActiveSkillEffectCycle(monster);
            ClearMonsterAttackCommitTarget(monster);
            ClearMonsterUseTargetAction(monster);
            monster.CombatContactTargetId = 0;
            monster.CombatContactUntilTick = 0;
            monster.ChaseHeadingInit = false;
            monster.UnitMoverDesiredHeadingFixed = monster.HeadingFixed;
            monster.UnitMoverDesiredHeadingInit = true;
            monster.ClientVisibleHeadingInit = false;
            if (monster.IsAlive)
            {
                monster.State = MonsterState.Idle;
                HealMonsterToFullOnIdle(monster, "target-clear");
            }
            _monsterFarTargetActionLogTick.Remove(monster.EntityId);

            Debug.LogError($"[MON-TARGET-CLEAR] monster={monster.Name}#{monster.EntityId} lostPlayer={lostPlayerEntityId} oldState={oldState} oldTarget={oldTarget} oldContact={oldContact} oldAggro={oldAggro} oldPending={oldPending} hp={GetRuntimeMonsterHPWire(monster, "target-clear")}/{monster.MaxHPWire} posFixed8=({monster.PosFixedX},{monster.PosFixedY},{monster.PosFixedZ}) source={source ?? "unknown"} sourceFunction=MonsterBehavior2::ClearTargets/UpdateTargets");
            TraceMonsterState(monster, "target-clear", null, -1, ResolveMonsterEffectiveAttackRangeFixed(monster), source);
            return true;
        }
        public string GetPlayerInstanceKey(uint playerEntityId)
        {
            return _players.TryGetValue(playerEntityId, out var player) && !string.IsNullOrWhiteSpace(player?.InstanceKey)
                ? player.InstanceKey
                : null;
        }

        public MersenneTwister GetRoomRngForPlayerEntity(uint playerEntityId)
        {
            string instanceKey = GetPlayerInstanceKey(playerEntityId);
            if (string.IsNullOrWhiteSpace(instanceKey) || instanceKey == RoomRuntime.DefaultInstanceKey)
            {
                RuntimeEvidence.LogFallbackHit(
                    "rng-instance",
                    "player-missing-instance",
                    $"player={playerEntityId}",
                    64);
                Debug.LogError($"[RNG-INSTANCE] source=GetRoomRngForPlayerEntity reason=player-missing-instance player={playerEntityId} rng=null");
                return null;
            }
            return GetRoomRngForInstance(instanceKey);
        }

        public uint GetRoomSeedForInstance(string instanceKey)
        {
            return TryGetInitializedRoomRuntime(instanceKey, out var runtime) ? runtime.Seed : 0u;
        }

        public int GetRoomRngPosForInstance(string instanceKey)
        {
            return TryGetInitializedRoomRuntime(instanceKey, out var runtime) ? runtime.RngCallsSinceReseed : -1;
        }

        public void InitializeRoomRng(uint seed)
        {
            InitializeRoomRng(_currentRoomRuntimeKey, seed, "legacy-current");
        }

        public void InitializeRoomRng(string instanceKey, uint seed, string source = null)
        {
            string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
            _currentRoomRuntimeKey = key;
            RoomRuntime runtime = GetRoomRuntime(key);
            runtime.Initialize(seed, source ?? "InitializeRoomRng");
            Debug.LogError($"[RNG-SEED] room initialize instance='{key}' seed=0x{seed:X8} rngPos=0 monsters={_activeMonsters.Count(m => string.Equals(ResolveMonsterRuntimeKey(m.Value), key, StringComparison.OrdinalIgnoreCase))} players={_players.Count}");
        }

        public void EnsureRoomRng(string instanceKey, uint seed, string source = null)
        {
            string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
            _currentRoomRuntimeKey = key;
            RoomRuntime runtime = GetRoomRuntime(key);
            bool initialized = runtime.EnsureInitialized(seed, source ?? "EnsureRoomRng");
            Debug.LogError($"[RNG-SEED] ensure instance='{key}' seed=0x{seed:X8} initialized={initialized} current=0x{runtime.Seed:X8} rngPos={runtime.RngCallsSinceReseed} source={source ?? "unknown"}");
        }

        public void AdvanceRoomRng(int count, string source)
        {
            CurrentRoomRuntime.Advance(count, source);
        }

        public void AdvanceRoomRng(string instanceKey, int count, string source)
        {
            GetRoomRuntime(instanceKey).Advance(count, source);
        }

        public void ReseedRoomRng(uint seed)
        {
            ReseedRoomRng(_currentRoomRuntimeKey, seed, "legacy-current");
        }

        public void ReseedRoomRng(string instanceKey, uint seed, string source = null)
        {
            string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
            _currentRoomRuntimeKey = key;
            RoomRuntime runtime = GetRoomRuntime(key);
            runtime.Reseed(seed, source ?? "ReseedRoomRng");
            foreach (uint entityId in _entityOrder)
            {
                if (!_activeMonsters.TryGetValue(entityId, out Monster monster)
                    || !string.Equals(ResolveMonsterRuntimeKey(monster), key, StringComparison.OrdinalIgnoreCase))
                    continue;
                monster.RngSeed = seed;
                monster.Rng = runtime.RoomRng;
            }
        }
        public void InitializeRandomSeed(uint seed)
        {
            RoomRuntime runtime = CurrentRoomRuntime;
            if (runtime.Initialized)
            {
                if (runtime.Seed != seed)
                    Debug.LogError($"[ROOM-RNG] Ignored legacy reseed request instance='{runtime.InstanceKey}' seed=0x{seed:X8} current=0x{runtime.Seed:X8} rngPos={runtime.RngCallsSinceReseed}");
                return;
            }
            InitializeRoomRng(seed);
        }
        public event Action<Monster, CombatTarget> OnMonsterFollowRequested;
        public CombatPlayer GetPlayer(uint entityId)
        {
            return _players.TryGetValue(entityId, out var p) ? p : null;
        }

        public void SetPlayerActiveClientAttack(uint entityId, bool active, uint targetId = 0)
        {
            if (_players.TryGetValue(entityId, out var player) && player != null)
            {
                player.HasActiveClientAttack = active;
                player.ActiveClientAttackTargetId = active ? targetId : 0;
            }
        }

        public IEnumerable<CombatPlayer> GetAllPlayers()
        {
            return GetPlayersInEntityOrder();
        }

    }
}
