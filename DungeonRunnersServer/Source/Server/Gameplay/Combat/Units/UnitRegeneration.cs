using System;

namespace DungeonRunners.Combat;

// During damage cooldown only additive effects (potions, bleeding) are active.
// Signed division truncates toward zero before the one-unit passive increment.
internal static class UnitRegeneration
{
    internal static int Delta(uint maximum, int factor, int bonus, bool cooldownActive)
    {
        if (maximum == 0) return 0;
        long rate = cooldownActive ? bonus : (long)factor + bonus;
        if (rate == 0) return cooldownActive ? 0 : 1;

        // Two signed 32-bit terms times a 32-bit maximum fit in an unsigned magnitude.
        long magnitude = (long)((ulong)Math.Abs(rate) * maximum / 3000UL);
        long delta = rate < 0 ? -magnitude : magnitude;
        if (!cooldownActive) delta++;
        return (int)Math.Clamp(delta, int.MinValue, int.MaxValue);
    }
}
