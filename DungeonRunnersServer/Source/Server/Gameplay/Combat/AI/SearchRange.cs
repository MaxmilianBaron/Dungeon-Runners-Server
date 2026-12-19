using System;

namespace DungeonRunners.Combat;

// Distances are fixed8. A Lookout can retreat farther than its maximum
// attack range, so the signed shift must precede the unsigned conversion.
internal readonly record struct SearchRange(int Minimum, int Maximum)
{
    internal uint Span => unchecked((uint)((Maximum - Minimum) >> 8));

    internal int Sample(uint raw) =>
        Span == 0 ? Minimum : unchecked(Minimum + ((int)(raw % Span) << 8));

    internal int Score(int distance, int candidateX, int candidateY, int actorX, int actorY)
    {
        int width = Maximum - Minimum;
        int distanceScore = width > 0 ? (int)(((long)distance << 8) / width) : 0x100;
        long travel = Math.Abs((long)candidateX - actorX) + Math.Abs((long)candidateY - actorY);
        long proximity = 0x1f400 - Math.Min(travel, 0x1f300);
        return (int)Math.Clamp((distanceScore * proximity) >> 8, 0, int.MaxValue);
    }
}
