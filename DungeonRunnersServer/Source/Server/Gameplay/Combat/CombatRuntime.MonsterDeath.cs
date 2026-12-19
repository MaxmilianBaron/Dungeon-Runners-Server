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
    public void MarkMonsterDead(Monster monster, string source)
    {
        MarkMonsterDead(monster, source, true);
    }

    private void MarkMonsterDead(Monster monster, string source, bool mirrorActive)
    {
        if (monster == null) return;

        bool alreadyDead = (monster.UnitFlags & 0x800) != 0;
        if (alreadyDead)
        {
            if (mirrorActive && _activeMonsters.TryGetValue(monster.EntityId, out var existingActive) && existingActive != monster)
                MarkMonsterDead(existingActive, source, false);
            return;
        }

        bool hadRuntimeState = monster.IsAlive
            || monster.State != MonsterState.Dead
            || monster.TargetId != 0
            || monster.AggroTriggered
            || monster.AggroSent
            || monster.AlertSourceEntityId != 0
            || monster.AttackPending
            || monster.AttackSoundPending
            || monster.AttackClientVisible
            || monster.AttackContactOnly
            || monster.CombatContactTargetId != 0;

        monster.IsAlive = false;
        monster.UnitFlags |= 0x800;
        monster.UnitFlags &= 0xFFFFFBFF;
        monster.State = MonsterState.Dead;
        MeleeBehaviorContext behaviorContext = BuildMeleeBehaviorContextForMonster(monster);
        monster.Behavior?.TerminateAllActionsForDeath(behaviorContext);
        StopMonsterMoving(monster);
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
        monster.AttackStartTick = 0;
        monster.AttackCommitTick = 0;
        monster.AttackSoundTick = 0;
        monster.AttackEndTick = 0;
        monster.AttackUseRaw = 0;
        monster.UsePrimaryActiveSkillThisAttack = false;
        ClearMonsterActiveSkillEffectCycle(monster);
        monster.SearchForAttackMoveActive = false;
        ClearMonsterAttackCommitTarget(monster);
        monster.CombatContactTargetId = 0;
        monster.CombatContactUntilTick = 0;
        ClearMonsterDamageReaction(monster);
        monster.Ai?.PostMessage(MonsterMessageId.DeathWarning, source);
        monster.Ai?.SetState(MonsterStateId.DeathWarning, "death");
        _monsterFarTargetActionLogTick.Remove(monster.EntityId);
        RemoveMonsterModifiersForTarget(monster.EntityId, source ?? "death");
        RemovePlayerModifiersFromSource(monster.EntityId, source ?? "death");
        WanderSimulator.Instance.UnregisterEntity(monster.EntityId);
        ClearMonsterViewerClientVisible(monster.EntityId);

        if (hadRuntimeState)
            Debug.LogError($"[MON-DEATH-STATE] cleared action/move target for {monster.Name}#{monster.EntityId} source={source ?? "unknown"}");

        if (mirrorActive && _activeMonsters.TryGetValue(monster.EntityId, out var active) && active != monster)
            MarkMonsterDead(active, source, false);
    }

    public void BeginMonsterDeathLifecycle(Monster monster, string source)
    {
        if (monster == null || monster.DeathLifecycleActive) return;
        if (monster.CowardiceRemoveOnDeath)
            ClearMonsterCowardiceModifier(monster, "RemoveOnDeath");
        MarkMonsterDead(monster, source);

        MonsterDeathClock.Begin(monster);
        WanderSimulator.Instance.UnregisterEntity(monster.EntityId);
        Debug.LogError($"[MON-DEATH-LIFECYCLE] state=8 onDeadTicks={monster.OnDeadTicksRemaining} entityFlags=0x{monster.EntityFlags:X2} unitFlags=0x{monster.UnitFlags:X8} monster={monster.Name}#{monster.EntityId} source={source ?? "unknown"}");
    }

    private static void InitializeMonsterStockUnitLifespan(Monster monster)
    {
        if (monster.StockUnitLifespanF32 == 0)
            return;
        int lifespanF32 = unchecked(monster.StockUnitLifespanF32 + monster.Level * monster.StockUnitLifespanIncrementF32);
        int ticksF32 = unchecked((int)(((long)lifespanF32 * 0x1E00) >> 8));
        monster.StockUnitLifespanTicksRemaining = unchecked((ushort)(ticksF32 >> 8));
    }

    public void AdvanceMonsterStockUnitLifespanForEntity(uint entityId)
    {
        if (!_activeMonsters.TryGetValue(entityId, out Monster monster)
            || monster.StockUnitState != 8 || monster.StockUnitLifespanTicksRemaining == 0)
            return;
        monster.StockUnitLifespanTicksRemaining--;
        if (monster.StockUnitLifespanTicksRemaining != 0)
            return;
        if (monster.Behavior == null)
        {
            DespawnMonster(entityId, true, true);
            return;
        }
        if (!monster.Behavior.BeginStockUnitLifespanKill(BuildMeleeBehaviorContextForMonster(monster)))
            return;
        SetRuntimeMonsterHPWire(monster, 0, false, "StockUnit::updateState:Kill");
        BeginMonsterDeathLifecycle(monster, "StockUnit::updateState:Kill");
        monster.Behavior.CompleteStockUnitLifespanKill(BuildMeleeBehaviorContextForMonster(monster));
    }

    public bool AdvanceMonsterDeathLifecycleForEntity(uint entityId)
    {
        if (!_activeMonsters.TryGetValue(entityId, out var monster)
            || !monster.DeathLifecycleActive
            || monster.DeathRemoveSent)
            return false;

        if (MonsterDeathClock.TryDispatchDeath(monster))
        {
            Debug.LogError($"[MON-ONDEAD] dispatch monster={monster.Name}#{monster.EntityId} entityFlags=0x{monster.EntityFlags:X2} unitFlags=0x{monster.UnitFlags:X8} sourceFunction=Unit::update@0x005093E0->StockUnit::onDead@0x005038F0");
            EncounterOnUnitDied(monster, "MonsterBehavior2::onDied");
            OnStockUnitDead?.Invoke(monster);
            MonsterDeathClock.BeginCorpse(monster);
            Debug.LogError($"[MON-DEATH-LIFECYCLE] state=7 corpse monster={monster.Name}#{monster.EntityId} ticks={monster.CorpseTicksRemaining} sourceFunction=StockUnit::onDead@0x005038F0->StockUnit::initState@0x005032A0");
            DispatchMonsterDeathProcs(monster, "Unit::update:onDead");
        }

        // The first corpse tick runs in the same update as the death callbacks.
        switch (MonsterDeathClock.Advance(monster))
        {
            case MonsterDeathClock.Event.Fading:
                Debug.LogError($"[MON-DEATH-LIFECYCLE] state=9 fade {monster.Name}#{monster.EntityId} ticks={monster.FadeTicksRemaining}");
                break;
            case MonsterDeathClock.Event.Remove:
                Debug.LogError($"[MON-DEATH-LIFECYCLE] remove {monster.Name}#{monster.EntityId} after corpse/fade autoRespawn=False");
                DespawnMonster(entityId, false);
                break;
            case MonsterDeathClock.Event.WaitingToRespawn:
                Debug.LogError($"[MON-DEATH-LIFECYCLE] state=6 respawn-wait {monster.Name}#{monster.EntityId} ticks={monster.RespawnTicksRemaining}");
                break;
            case MonsterDeathClock.Event.CheckSpawn:
                if (monster.RespawnWhenClear && HasEnemyWithinMonsterPerception(monster))
                {
                    MonsterDeathClock.DeferSpawn(monster);
                    Debug.LogError($"[MON-DEATH-LIFECYCLE] state=6 respawn-clear-wait {monster.Name}#{monster.EntityId} ticks={monster.RespawnTicksRemaining}");
                    break;
                }
                BeginStockUnitSpawn(monster);
                return false;
        }
        return true;
    }
}
