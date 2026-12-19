using System;

namespace DungeonRunners.Combat
{
    internal struct PlayerFearMotion
    {
        private MersenneTwister _rng;
        private uint _actor;
        private string _room;
        private bool _avoidCorners;
        private int _turnTicks;
        private int _direction;
        private bool _moving;
        internal bool Blocked;
        internal int BraveryTicks;
        internal readonly bool Active => _rng != null;
        internal void End() => this = new PlayerFearMotion { BraveryTicks = BraveryTicks };

        internal bool Start(ref KnockbackMotion gate, MersenneTwister rng, uint actor, string room,
            int resistance, int ticks, bool avoidCorners, bool giveBravery, ref int heading)
        {
            if (rng == null || ticks <= 0 || Active || BraveryTicks > 0 ||
                FearEffect.IsResisted(rng, actor, room, resistance))
                return false;
            int duration = giveBravery ? Math.Max(1, ticks * 70 / 100) : ticks;
            if (!gate.TryStartInterrupt(duration)) return false;
            _rng = rng;
            _actor = actor;
            _room = room;
            _avoidCorners = avoidCorners;
            BraveryTicks = giveBravery ? duration * 6 : 0;
            Turn(ref heading, true);
            return true;
        }

        private void Turn(ref int heading, bool reverse)
        {
            if (reverse) heading = FearEffect.NormalizeHeading(heading + (180 << 8));
            uint raw = RngLedger.Generate(_rng, "room", reverse ? "Flee::initState" : "Flee::updateState", _room, _actor);
            _direction = FearEffect.NormalizeHeading(heading + (FearEffect.OffsetDegrees(raw) << 8));
            _turnTicks = FearEffect.DirectionTicks;
        }

        internal bool Step(int x, int y, int speed, int turnRate, ref int heading, out int nx, out int ny)
        {
            bool reverse = _avoidCorners && Blocked;
            if (reverse || --_turnTicks == 0) Turn(ref heading, reverse);
            UnitMover.StepInDirectionFixedHeading(x, y, heading, _direction, speed, turnRate,
                true, _moving, out nx, out ny, out heading, out _moving);
            return _moving;
        }
    }
}
