using System;
using System.Collections.Generic;
using System.Linq;
using DungeonRunners.Combat;
using DungeonRunners.Combat.Behavior;
using DungeonRunners.Core;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private void CaptureHealthTicks(uint tick)
        {
            var combat = CombatRuntime.Instance;
            var entities = combat.GetEntityOrderSnapshot();
            foreach (var connection in GetConnectionInsertionOrderSnapshot())
            {
                if (connection?.Avatar == null || !connection.IsConnected || !connection.IsSpawned || !connection.TickUpdatesActive)
                    continue;
                uint id = (uint)connection.Avatar.Id;
                var player = combat.GetPlayer(id);
                if (player?.PlayerState is not { } state)
                    continue;
                string instance = GetInstanceZoneKey(connection);
                string scope = $"run={RngLedger.TraceRun} connection={connection.ConnId} instance={instance} epoch={connection.VisitEpoch}";
                int position = combat.GetRoomRngPosForInstance(instance);
                if (connection.UsePositionActionMirrored || connection.HasActiveUseTarget)
                    Console.WriteLine($"[HEALTH-ACTION] tick={tick} entity={id} cast={connection.UsePositionActionSessionId} start={connection.UsePositionActionApplyTick} end={connection.UsePositionActionBusyUntilTick} stopped={connection.UsePositionActionStoppedFollowClient} target={connection.ActiveUseTargetId} queues={connection.OwnerAckFollowClientMovementSamples.Count},{connection.UnitFollowClientMovementSamples.Count} {scope}");
                if (position >= 0)
                    Console.WriteLine($"[HEALTH-TICK] tick={tick} entity={id} rng={position} hp={state.CurrentHPWire} xy={player.ClientSimulationPosFixedX},{player.ClientSimulationPosFixedY} modes={player.MonsterActionTargetMoverMode},{connection.OwnerUnitBehaviorMoverMode},{player.OwnerAckFollowClientMoverMode},{connection.UnitFollowClientMoverMode} room={combat.GetRoomSeedForInstance(instance)} {scope} z={player.ClientSimulationPosFixedZ} heading={connection.PlayerHeadingFixed} mana={state.CurrentManaWire} speed={state.SpeedF32} action={connection.UsePositionActionSessionId} target={connection.ActiveUseTargetId}");
                if (!_monsterSpawnSentByConn.TryGetValue(connection.ConnId, out var sent))
                    continue;
                foreach (uint monsterId in entities)
                {
                    if (!sent.Contains(monsterId))
                        continue;
                    var monster = combat.GetMonster(monsterId);
                    if (monster == null || !string.Equals(monster.InstanceKey, instance, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Console.WriteLine($"[HEALTH-UNIT] tick={tick} entity={monsterId} target={monster.TargetId} hp={monster.CurrentHPWire} xy={monster.PosFixedX},{monster.PosFixedY} mode={combat.GetMonsterUnitMoverMode(monster)} {scope} z={monster.PosFixedZ} heading={monster.HeadingFixed} mana={monster.CurrentManaWire}");
                }
            }
        }
    }
}
