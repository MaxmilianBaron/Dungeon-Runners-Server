using DungeonRunners.Networking;

internal static class MonsterBehaviorScheduleTests
{
    public static void StopBeforeAttack()
    {
        var schedule = new MonsterBehaviorSchedule();
        schedule.Enqueue(Update(25, PendingMonsterBehaviorKind.AttackStop, applyTick: 124, packetQueued: true));
        schedule.Enqueue(Update(25, PendingMonsterBehaviorKind.Attack, packetQueued: true));
        schedule.Enqueue(Update(40, PendingMonsterBehaviorKind.Follow, packetQueued: true));

        var events = new List<string>();
        schedule.RecordWriterFlush(120, (ref PendingMonsterBehaviorUpdate update, uint order) =>
        {
            uint expected = update.EntityId == 25 ? 124u : 120u;
            Verify(update.SimulationApplyTick == expected && update.WireSimulationApplyTick == 120,
                "The attack-stop barrier did not apply only to that monster");
        });

        schedule.Apply(120, static _ => true, Commit, ReleaseScan);
        schedule.Apply(123, static _ => true, Commit, ReleaseScan);
        Verify(events.SequenceEqual(new[] { "40 Follow Wire", "40 scan" }),
            "An attack ran before its stop tick or blocked an unrelated monster");

        schedule.Apply(124, static _ => true, Commit, ReleaseScan);
        Verify(events.SequenceEqual(new[] { "40 Follow Wire", "40 scan", "25 AttackStop Wire", "25 Attack Wire", "25 scan" })
            && !schedule.HasPending, "The stop, attack, and deferred scan executed out of order");

        bool Commit(PendingMonsterBehaviorUpdate update, uint tick, MonsterBehaviorAdmission admission)
        {
            events.Add($"{update.EntityId} {update.Kind} {admission}");
            return true;
        }

        void ReleaseScan(uint entityId, uint tick) => events.Add($"{entityId} scan");
    }

    public static void AttackLocalThenWire()
    {
        var schedule = new MonsterBehaviorSchedule();
        schedule.Enqueue(Update(25, PendingMonsterBehaviorKind.Attack, applyTick: 50));
        var admissions = new List<MonsterBehaviorAdmission>();
        schedule.Apply(49, static _ => true, Commit, IgnoreScan);
        Verify(admissions.Count == 0, "A local attack started early");
        schedule.Apply(50, static _ => true, Commit, IgnoreScan);
        schedule.Apply(51, static _ => true, Commit, IgnoreScan);
        Verify(admissions.SequenceEqual(new[] { MonsterBehaviorAdmission.Local }) && schedule.HasPending,
            "A local attack was repeated or discarded before its wire admission");

        var batch = schedule.TakeWriterBatch();
        var sent = batch.Single();
        sent.PacketQueued = true;
        schedule.Enqueue(sent);

        Verify(MonsterBehaviorMessage.TryRead([0x35, 25, 1, 0x04, 0xF0], out var message)
            && message == new MonsterBehaviorMessage(281, PendingMonsterBehaviorKind.Attack),
            "The active skill packet was classified incorrectly");
        Verify(!schedule.TryRecordWireMessage(message, 99, 2, static update => update.ConnId, out _),
            "A different viewer acknowledged the owner's attack");
        Verify(schedule.TryRecordWireMessage(message, 7, 3, static update => update.ConnId, out _)
            && !schedule.TryRecordWireMessage(message, 7, 4, static update => update.ConnId, out _),
            "The owner's packet position was missed or overwritten");

        schedule.RecordWriterFlush(52, (ref PendingMonsterBehaviorUpdate update, uint order) =>
            Verify(update.SimulationApplyTick == 50 && update.WireSimulationApplyTick == 52 && update.WireOrder == 3,
                "The wire flush lost the original local tick or the recorded message order"));
        schedule.Apply(52, static _ => true, Commit, IgnoreScan);
        schedule.Apply(53, static _ => true, Commit, IgnoreScan);
        Verify(admissions.SequenceEqual(new[] { MonsterBehaviorAdmission.Local, MonsterBehaviorAdmission.WireAfterLocal })
            && !schedule.HasPending, "The wire packet repeated or missed the second attack phase");

        bool Commit(PendingMonsterBehaviorUpdate update, uint tick, MonsterBehaviorAdmission admission)
        {
            admissions.Add(admission);
            return true;
        }

        static void IgnoreScan(uint entityId, uint tick) { }
    }

    public static void ReplaceUnpublishedBehavior()
    {
        var schedule = new MonsterBehaviorSchedule();
        schedule.Enqueue(Update(25, PendingMonsterBehaviorKind.AttackStop));
        schedule.Enqueue(Update(40, PendingMonsterBehaviorKind.Follow));
        schedule.Enqueue(Update(25, PendingMonsterBehaviorKind.Attack));
        schedule.Enqueue(Update(25, PendingMonsterBehaviorKind.Follow));
        Verify(schedule.CancelUnpublishedFollow(25, 100), "The attack could not supersede an unpublished follow");

        var batch = schedule.TakeWriterBatch();
        Verify(batch.Select(update => (update.EntityId, update.Kind)).SequenceEqual(new[]
        {
            (25u, PendingMonsterBehaviorKind.Attack),
            (40u, PendingMonsterBehaviorKind.Follow)
        }), "Replacing an unpublished stop changed its position or removed another monster's follow");

        var sent = batch[0];
        sent.PacketQueued = true;
        schedule.Enqueue(sent);
        Verify(!schedule.Enqueue(sent), "The same published action was queued twice");
        schedule.CancelConnection(99, 100);
        Verify(!schedule.HasPending, "Leaving the target's zone did not cancel its scheduled attack");
    }

    private static PendingMonsterBehaviorUpdate Update(
        uint entityId, PendingMonsterBehaviorKind kind, uint applyTick = 0, bool packetQueued = false)
    {
        return new PendingMonsterBehaviorUpdate
        {
            EntityId = entityId,
            BehaviorId = entityId + 256,
            InstanceKey = "forest",
            ConnId = 7,
            TargetEntityId = 100,
            Kind = kind,
            SimulationApplyTick = applyTick,
            PacketQueued = packetQueued
        };
    }

    private static void Verify(bool value, string error)
    {
        if (!value)
            throw new InvalidOperationException(error);
    }
}
