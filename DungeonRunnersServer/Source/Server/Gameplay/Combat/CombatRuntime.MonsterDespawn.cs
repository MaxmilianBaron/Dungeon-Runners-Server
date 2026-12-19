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
    public void DespawnMonster(uint entityId, bool destroyRoomOwnedSubEntities = false, bool deferRoomOwnedSubEntities = false)
    {
        if (!_activeMonsters.TryGetValue(entityId, out var monster))
            return;

        if (!destroyRoomOwnedSubEntities)
        {
            if (!_pendingMonsterFinalRemovals.Add(entityId))
                return;
            OnMonsterDespawned?.Invoke(monster);
            ScheduleEntityOrderRemoval(entityId, _nextClientEntityUpdateTick);
            return;
        }

        FinalizeMonsterDespawn(entityId, destroyRoomOwnedSubEntities, deferRoomOwnedSubEntities);
    }

    private void FinalizeMonsterDespawn(uint entityId, bool destroyRoomOwnedSubEntities, bool deferRoomOwnedSubEntities)
    {
        if (!_activeMonsters.TryGetValue(entityId, out var monster))
            return;

        _pendingMonsterFinalRemovals.Remove(entityId);
        _pendingSummonInitializations.Remove(entityId);
        ClearMonsterMoveToPointPath(monster, 0);
        string reason = destroyRoomOwnedSubEntities ? "manager-destroy" : "despawn";
        EncounterOnUnitRemoved(monster, reason);
        RemovePlayerModifiersFromSource(monster.EntityId, reason);
        DiscardRemovedCombatTargetModifiers(entityId);

        _componentToEntityMap.Remove(monster.EntityId);
        _componentToEntityMap.Remove(monster.BehaviorId);
        _componentToEntityMap.Remove(monster.SkillsId);
        _componentToEntityMap.Remove(monster.ManipulatorsId);
        _componentToEntityMap.Remove(monster.ModifiersId);
        _componentToEntityMap.Remove(monster.UnitId);
        _monsterRuntimeDamageCommitted.Remove(entityId);
        _monsterHPRegenLastTick.Remove(entityId);
        _monsterHPRegenCooldownTicks.Remove(entityId);
        _monsterManaRegenLastTick.Remove(entityId);
        _monsterManaRegenCooldownTicks.Remove(entityId);
        _monsterStateTraceSignatures.Remove(entityId);
        _meleeBehaviorContexts.Remove(entityId);
        if (destroyRoomOwnedSubEntities && !deferRoomOwnedSubEntities)
            ClearMonsterProjectilesForMonster(entityId);

        WanderSimulator.Instance.UnregisterEntity(entityId);
        if (destroyRoomOwnedSubEntities)
            OnMonsterDespawned?.Invoke(monster);
        UnregisterEntityOrder(entityId);
        _activeMonsters.Remove(entityId);
        ReleaseCombatNetworkId(monster.EntityId);
        ReleaseCombatNetworkId(monster.BehaviorId);
        ReleaseCombatNetworkId(monster.SkillsId);
        ReleaseCombatNetworkId(monster.ManipulatorsId);
        ReleaseCombatNetworkId(monster.ModifiersId);
        ReleaseCombatNetworkId(monster.UnitId);
    }
}
