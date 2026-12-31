using System;
using System.Runtime.InteropServices;

namespace DungeonRunners.Combat;

internal static class ProjectileSpread
{
    [DllImport("dr_terrain", EntryPoint = "dr_projectile_direction_v1", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
    private static extern int NativeDirection(int heading, int arc, int count, int index);
    private static volatile bool unavailable;

    internal static int Direction(int heading, int arc, int count, int index)
    {
        if (count < 1 || count > 16 || (uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
        if (!unavailable)
        {
            try { return NativeDirection(heading, arc, count, index); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                unavailable = true;
            }
        }
        // SpellBurstEffect truncates the step once in whole degrees before emitting rays.
        int degrees = Math.Clamp(arc >> 8, 0, 360);
        int step = count > 1 ? degrees / (count - 1) : 0;
        int spread = count > 1 ? step * index - degrees / 2 : 0;
        return (((heading >> 8) + spread) % 360 + 360) % 360 << 8;
    }
}
