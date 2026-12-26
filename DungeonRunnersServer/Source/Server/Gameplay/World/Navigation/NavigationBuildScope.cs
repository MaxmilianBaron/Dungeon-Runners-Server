using System;

namespace DungeonRunners.Core;

[Flags]
internal enum NavigationKernels { None = 0, Heights = 1, Graph = 2, Blockers = 4 }

// A complete map is built synchronously. A comparison on one thread must
// never change which kernels handle other rooms being generated concurrently.
internal sealed class NavigationBuildScope : IDisposable
{
    [ThreadStatic] private static NavigationBuildScope current;
    private readonly NavigationBuildScope previous;
    private readonly bool allowNative;

    internal static bool AllowNative => current?.allowNative ?? true;
    internal NavigationKernels Used { get; private set; }

    internal NavigationBuildScope(bool allowNative)
    {
        this.allowNative = allowNative;
        previous = current;
        current = this;
    }

    internal static void Record(NavigationKernels kernel)
    {
        if (current != null) current.Used |= kernel;
    }

    public void Dispose()
    {
        if (current != this) throw new InvalidOperationException("Navigation scopes must unwind in order");
        current = previous;
    }
}
