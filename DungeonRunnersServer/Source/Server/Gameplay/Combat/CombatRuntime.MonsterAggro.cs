using System.Collections.Generic;
using System;
using DungeonRunners.Engine;
using DungeonRunners.Networking;
using DungeonRunners.Core;

namespace DungeonRunners.Combat;

public partial class CombatRuntime
{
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
}
