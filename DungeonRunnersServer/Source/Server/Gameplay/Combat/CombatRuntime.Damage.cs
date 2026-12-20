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

            newHPWire = HealthWire.AfterDamage(oldHPWire, adjustedDamageWire);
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
            uint primaryAppliedWire = HealthWire.Lost(oldHPWire, newHPWire);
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

                    uint appliedWire = HealthWire.Lost(addOldHPWire, addNewHPWire);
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
    }
}
