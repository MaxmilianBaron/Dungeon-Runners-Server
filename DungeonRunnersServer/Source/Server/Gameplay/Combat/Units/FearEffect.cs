namespace DungeonRunners.Combat
{
    internal static class FearEffect
    {
        internal const byte DirectionTicks = 15;

        internal static bool AvoidCorners(DungeonRunners.Data.GCNode description) =>
            description.GetBool("AvoidCorners", true);

        // CowardiceModifier tests a one-based roll with a strict comparison.
        // Zero resistance skips the roll, while a value of one still consumes it.
        internal static bool IsResisted(MersenneTwister rng, uint entityId, string instanceKey, int resistance)
        {
            if (resistance <= 0)
                return false;
            uint raw = RngLedger.Generate(rng, "room", "CowardiceModifier::init", instanceKey, entityId);
            return 1 + raw % 100 < resistance;
        }

        internal static int OffsetDegrees(uint raw) => (int)(raw % 90u) - 45;

        internal static int NormalizeHeading(int heading)
        {
            const int circle = 360 << 8;
            int angle = heading % circle;
            return angle < 0 ? angle + circle : angle;
        }
    }
}
