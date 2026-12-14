namespace DungeonRunners.Combat
{
    // KnockBack pushes for six updates, then holds the action slot in the recovery state.
    // Movement uses integral degrees, strength in world units/s and fixed8 positions.
    internal struct KnockbackMotion
    {
        private const int Duration = 6;
        // EnterKnockBack and the recovery state each schedule a message at delay + 1.
        private const int RecoveryTicks = 1 + 30 + 1;
        private int _recovery;
        private int _remaining;
        private (ushort Heading, ushort Strength)? _pending;
        private readonly int _dx;
        private readonly int _dy;

        internal readonly bool Active => _remaining > 0;
        internal readonly bool Starting => _remaining == Duration;
        internal readonly bool BlocksActions => Active || _recovery > 0;

        internal void Schedule(ushort heading, ushort strength)
        {
            // Behavior::doActionLocal has one pending slot. A new charge cannot
            // redirect the displacement that is already in progress.
            if (BlocksActions)
                _pending = (heading, strength);
            else
                this = new KnockbackMotion(heading, strength);
        }

        internal bool AdvanceRecovery()
        {
            if (Active || _recovery == 0 || --_recovery != 0) return false;
            if (_pending is { } next)
                this = new KnockbackMotion(next.Heading, next.Strength);
            return true;
        }

        internal KnockbackMotion(ushort heading, ushort strength)
        {
            int speed = (strength << 8) / 30;
            int angle = 360 - heading;
            _dx = (int)(((long)UnitMover.ZRotateSinFixed(angle) * speed) >> 8);
            _dy = (int)(((long)UnitMover.ZRotateCosFixed(angle) * speed) >> 8);
            _remaining = Duration;
            _recovery = RecoveryTicks;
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
