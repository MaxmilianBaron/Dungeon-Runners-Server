using System;
using System.Diagnostics;

namespace DungeonRunners.Infrastructure;

internal static class TickTiming
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("DR_PROFILE_TICKS") == "1";

    internal static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    internal static void End(long start, uint tick)
    {
        if (Enabled)
            Console.WriteLine($"[SIM-TIME] tick={tick} elapsed100ns={Stopwatch.GetElapsedTime(start).Ticks}");
    }
}
