using DungeonRunners.Combat;
using DungeonRunners.Networking.EntitySynchInfo;

namespace DungeonRunners.Networking;

public partial class GameServer
{
    private EntitySynchInfoDecision ResolveMonsterReplicationHP(
        RRConnection conn, Monster monster, ushort componentId, byte subtype, EntitySynchInfoContext context,
        string packetName, uint? writerTick = null, DirectWeaponHit hit = default,
        bool includeHP = true)
    {
        var runtime = CombatRuntime.Instance;
        EntitySynchInfoAuthority.Instance.RegisterMonster(monster);
        string label = writerTick.HasValue ? $"{packetName} client-writer" : packetName;
        var cutoff = runtime.GetEntitySynchInfoValidationCutoff(context, label);
        string instanceKey = !string.IsNullOrWhiteSpace(monster.InstanceKey) ? monster.InstanceKey : monster.ZoneName;
        int rngPosition = runtime.GetRoomRngPosForInstance(instanceKey);
        conn?.EntitySchedulerMirror.ObserveSuffixCutoff(instanceKey, cutoff.Tick, cutoff.IncludeSubEntityEffects, cutoff.Phase, packetName);
        if (!includeHP)
            return EntitySynchInfoDecision.Empty(EntitySynchInfoOwner.Monster, packetName);

        var snapshot = MonsterHealthSnapshot.Capture(monster, runtime.CombatTick, cutoff, hit);
        string provenance = $"{snapshot.Reason}; visibleCutoffTick={cutoff.Tick}; cutoffPhase={cutoff.Phase}; includeSubEntity={cutoff.IncludeSubEntityEffects}; cutoffReason={cutoff.Reason}; lastEntity={cutoff.LastEntityTick}; lastSubEntity={cutoff.LastSubEntityTick}";
        if (writerTick is uint writerFrame)
        {
            provenance = $"{provenance}; beforeHP={snapshot.CurrentHPWire}; writerTick={writerFrame}";
            runtime.TraceDesyncForensics(monster, "entity-synch-outbound", packetName, runtime.GetPlayer(monster.TargetId),
                snapshot.CurrentHPWire, snapshot.PacketHPWire, null, writerFrame, cutoff.Tick);
        }

        string source = writerTick.HasValue ? $"{packetName} {snapshot.Reason}" : packetName;
        EntitySynchInfoAuthority.Instance.RecordMonsterOutboundHP(monster, snapshot.PacketHPWire, source);
        return EntitySynchInfoDecision.HP(EntitySynchInfoOwner.Monster, snapshot.PacketHPWire,
            $"{packetName} {snapshot.Reason}", monster.EntityId, componentId != 0 ? componentId : monster.BehaviorId,
            subtype, provenance, cutoff.Tick, instanceKey, conn?.EntitySchedulerMirror.SchedulerTick ?? writerTick ?? cutoff.Tick,
            cutoff.IncludeSubEntityEffects, rngPosition, snapshot.Reason);
    }

    private EntitySynchInfoDecision ResolveMonsterRuntimeHPDecision(Monster monster, string packetName, string reason)
    {
        var runtime = CombatRuntime.Instance;
        var snapshot = MonsterHealthSnapshot.Capture(monster, runtime.CombatTick);
        runtime.GetValidationCutoff(out uint cutoffTick);
        return EntitySynchInfoDecision.HP(EntitySynchInfoOwner.Monster, snapshot.PacketHPWire,
            $"{packetName} {snapshot.Reason} {reason}", monster.EntityId, monster.BehaviorId, 0x04,
            $"{snapshot.Reason}; validationCutoffTick={cutoffTick}", cutoffTick, hpMutationSource: snapshot.Reason);
    }
}
