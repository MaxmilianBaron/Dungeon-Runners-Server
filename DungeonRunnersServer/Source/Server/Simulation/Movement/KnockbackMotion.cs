namespace DungeonRunners.Combat
{
    // KnockBack pushes for six updates, then holds the action slot in the recovery state.
    // Movement uses integral degrees, strength in world units/s and fixed8 positions.
    internal struct KnockbackMotion
    {
        private const int Duration = 6;
        // EnterKnockBack and the recovery state each schedule a message at delay + 1.
        private const int RecoveryTicks = 1 + 30 + 1;
        private byte _generation;
        private int _recovery;
        private int _remaining;
        private readonly int _dx;
        private readonly int _dy;

        internal readonly bool Active => _remaining > 0;
        internal readonly bool Starting => _remaining == Duration;
        internal readonly bool BlocksActions => Active || _recovery > 0;

        internal void Schedule(ushort heading, ushort strength)
        {
            // Behavior::doInterruptLocal rejects another interruption while locked.
            // Only ordinary actions use the pending slot.
            if (BlocksActions) return;
            // Behavior::doInterruptLocal advances the generation only for an accepted interrupt.
            byte next = unchecked((byte)(_generation + 1));
            this = new KnockbackMotion(heading, strength) { _generation = next };
        }

        // Stun starts immediately and its two phases overlap by one update.
        internal const byte StunUpdatesAfterStart = 5 + 10 - 1 - 1;
        internal bool TryStartStun() => TryStartInterrupt(StunUpdatesAfterStart);

        internal bool TryStartInterrupt(int ticks)
        {
            if (ticks <= 0 || BlocksActions) return false;
            _generation = unchecked((byte)(_generation + 1));
            _recovery = ticks;
            return true;
        }

        internal readonly bool AcceptsPendingAction(byte generation) =>
            !BlocksActions || generation == _generation;

        internal bool AdvanceRecovery() => !Active && _recovery > 0 && --_recovery == 0;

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
