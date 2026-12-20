using System;
using System.Collections.Generic;
using DungeonRunners.Engine;
using DungeonRunners.Networking;
using DungeonRunners.Core;
using System.Linq;

namespace DungeonRunners.Combat;

public partial class CombatRuntime
{
    public IEnumerable<Monster> GetAllMonsters()
    {
        foreach (uint entityId in _entityUpdates)
            if (_activeMonsters.TryGetValue(entityId, out Monster monster))
                yield return monster;
    }

    private IEnumerable<CombatPlayer> GetPlayersInEntityOrder()
    {
        foreach (uint entityId in _entityUpdates)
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
        // Retreat clears the target before the movement home finishes. A
        // different player leaving the world must not end that movement.
        if (!touchesLostPlayer)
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
