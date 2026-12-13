namespace DungeonRunners.Combat
{
    // KnockBack::EnterKnockBack schedules termination after six updates.
    // Movement uses integral degrees, strength in world units/s and fixed8 positions.
    internal struct KnockbackMotion
    {
        private const int Duration = 6;
        private int _remaining;
        private readonly int _dx;
        private readonly int _dy;

        internal readonly bool Active => _remaining > 0;
        internal readonly bool Starting => _remaining == Duration;

        internal KnockbackMotion(ushort heading, ushort strength)
        {
            int speed = (strength << 8) / 30;
            int angle = 360 - heading;
            _dx = (int)(((long)UnitMover.ZRotateSinFixed(angle) * speed) >> 8);
            _dy = (int)(((long)UnitMover.ZRotateCosFixed(angle) * speed) >> 8);
            _remaining = Duration;
        }

        internal bool TryStep(int x, int y, out int endX, out int endY)
        {
            endX = x;
            endY = y;
            if (_remaining == 0) return false;
            _remaining--;
            endX += _dx;
            endY += _dy;
            return true;
        }
    }
}
