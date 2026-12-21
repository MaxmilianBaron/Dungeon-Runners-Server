using System;
using System.Collections.Generic;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Engine;

namespace DungeonRunners.Networking
{
    public sealed partial class BlingGnomeLockstepRuntime
    {
        internal IEnumerable<(uint Id, int X, int Y, int Z)> GetFearTargets(string instanceKey)
        {
            string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
            if (_states.Count == 0)
                yield break;
            for (int index = 0; index < _states.Count; index++)
            {
                State state = _states.GetAt(index).Value;
                if (state.Initialized && state.FollowStarted && !state.UnSpawnActionActive && !state.UnSpawnRemovalPending
                    && string.Equals(state.InstanceKey, key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(RoomRuntime.NormalizeInstanceKey(state.Owner.RuntimeInstanceKey), key, StringComparison.OrdinalIgnoreCase))
                    yield return (state.EntityId, state.FixedX, state.FixedY, state.FixedZ);
            }
        }

        internal void ApplyFear(uint entityId, MersenneTwister rng, int durationTicks, bool avoidCorners,
            bool giveBravery, uint tick)
        {
            if (!_states.TryGetValue(entityId, out State state) || rng == null || state.BraveryTicks > 0
                || state.FleeTicks > 0 || durationTicks < 1)
                return;
            const string type = "creatures.summon.blinggnome.base.BlingGnome_Summon";
            var desc = GCDatabase.Instance.ResolveWithInheritance(type)?.GetChild("Description");
            int resist = (desc?.GetFixed32("FearResist", 0) ?? 0) >> 8;
            if (FearEffect.IsResisted(rng, entityId, state.InstanceKey, resist)
                || state.ConvertActive || state.ConvertRequested || state.RetrieveActive)
                return;

            // CowardiceModifier shortens player-owned actions before granting Bravery.
            state.FleeTicks = giveBravery ? Math.Max(1, durationTicks * 70 / 100) : durationTicks;
            state.BraveryTicks = giveBravery ? state.FleeTicks * 6 : 0;
            state.FleeAvoidCorners = avoidCorners;
            state.FleeBlocked = false;
            // Fear interrupts speed matching. Flee starts at the companion's base
            // speed even if the previous follow action had already stopped moving.
            StopFollowMover(state);
            state.FollowSpeedMod = FollowBaseSpeedMod;
            state.FollowState = -1;
            ChooseFleeDirection(state, rng, true);
            BlingGnomeRuntime.Instance.UpdateGnomeLockstepPose(state.Owner.ConnId, entityId, state.FixedX, state.FixedY, state.FixedZ, state.HeadingFixed);
            Debug.LogError($"[GNOME-FLEE] entity={entityId} tick={tick} heading={state.HeadingFixed} desired={state.FollowDirectionHeadingFixed} duration={state.FleeTicks} rngPos={rng.CallsSinceReseed}");
        }

        private static void ChooseFleeDirection(State state, MersenneTwister rng, bool reverse)
        {
            // A gold search can stop movement without cancelling the fear timer.
            state.FollowMoverMode = FollowMoverModeDirection;
            state.FollowMoving = true;
            state.FollowMoverAdmissionTick = uint.MaxValue;
            if (reverse)
                state.HeadingFixed = FearEffect.NormalizeHeading(state.HeadingFixed + 180 * Fixed8);
            uint raw = RngLedger.Generate(rng, "room", reverse ? "Flee::initState" : "Flee::updateState", state.InstanceKey, state.EntityId);
            state.FollowDirectionHeadingFixed = FearEffect.NormalizeHeading(state.HeadingFixed + FearEffect.OffsetDegrees(raw) * Fixed8);
            state.FleeTurnTicks = FearEffect.DirectionTicks;
        }

        private static void TickFear(State state, MersenneTwister rng, uint tick)
        {
            if (--state.FleeTicks == 0)
            {
                StopFollowMover(state);
                state.BehaviorSessionCounter++;
                if (!state.RetrievePending)
                    StartFollow(state, rng, tick, "Flee::terminate");
                return;
            }

            bool reverse = state.FleeAvoidCorners && state.FleeBlocked;
            if (reverse || --state.FleeTurnTicks == 0)
                ChooseFleeDirection(state, rng, reverse);
            int x = state.FixedX, y = state.FixedY;
            MoveFollow(state, tick);
            state.FleeBlocked = state.FollowMoverMovingThisFrame && state.FixedX == x && state.FixedY == y;
        }
    }
}
