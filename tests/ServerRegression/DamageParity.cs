using DungeonRunners.Combat;

// Independent reference for the fixed8 rules predating code generation.
internal static class DamageParity
{
    internal static void GeneratedRules()
    {
        int[] limits = [int.MinValue, int.MinValue + 1, -257, -256, -129, -128, -1, 0,
            1, 126, 127, 128, 255, 256, 257, int.MaxValue - 128, int.MaxValue];
        foreach (int a in limits)
        foreach (int b in limits)
            Compare(a, b, b, a, uint.MaxValue);

        var random = new Random(7103);
        int Next() => (int)random.NextInt64(int.MinValue, 1L + int.MaxValue);
        for (int i = 0; i < 100_000; i++)
            Compare(Next(), Next(), Next(), Next(), unchecked((uint)Next()));
    }

    private static void Compare(int a, int b, int c, int d, uint raw)
    {
        static int Mul(int x, int y) => unchecked((int)(((long)x * y) >> 8));
        static int Round(int x) => unchecked(((x & 255) > 126 ? x + 256 : x) & ~255);

        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        int lowHP = Math.Max(1, a >> 8), highHP = Math.Max(lowHP, b >> 8);
        int spell = lowHP + (highHP > lowHP ? (int)(raw % (uint)(highHP-lowHP)) : 0);
        uint width = unchecked((uint)(hi - lo) + 1);
        if (HealthWire.FixedProduct(a,b) != Mul(a,b) || HealthWire.RoundDamage(a) != Round(a)
            || HealthWire.WeaponBase(a,b,c) != Mul(Mul(a,b),c) / 100
            || HealthWire.SpellBase(a,b,c,d) != Mul(Mul(Mul(a,b),c) / 100,d) / 100
            || HealthWire.DamageBound(a,b,true) != Math.Max(256, Round(unchecked(a+b)))
            || HealthWire.DamageBound(a,b,false) != Math.Max(256, Round(unchecked(a-b)))
            || DamageMath.RollSpellDamageRange(a,b,raw) != spell << 8
            || (width != 0 && DamageMath.RollDamageRange(lo,hi,raw) != unchecked(lo + (int)(raw % width)))
            || HealthWire.AddDamage(raw,(uint)b) != Math.Min(uint.MaxValue,(ulong)raw+(uint)b)
            || HealthWire.AddSigned(a,b) != Math.Clamp((long)a+b, int.MinValue, int.MaxValue))
            throw new InvalidOperationException($"Damage arithmetic mismatch: {a}, {b}, {c}, {d}, {raw}");
    }
}
