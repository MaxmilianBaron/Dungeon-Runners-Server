// Generated from verification/HealthWire.dfy by dr-tools generate.
namespace DungeonRunners.Combat;

internal static class HealthWire
{
    public static uint AddDamage(uint a, uint b)
    {
      return HealthWire.AfterHealing(a, b, 4294967295U);
    }
    public static int AddSigned(int a, int b)
    {
      long _0_sum = ((long)(a)) + ((long)(b));
      if ((_0_sum) > (2147483647L)) {
        return 2147483647;
      } else if ((_0_sum) < (-2147483648L)) {
        return -2147483648;
      } else {
        return (int)(_0_sum);
      }
    }
    public static int FixedProduct(int a, int b)
    {
      long _0_p = ((long)(a)) * ((long)(b));
      ulong _1_positive = ((ulong)((_0_p) + (4611686016279904256L))) + (2147483648UL);
      ulong _2_bits = (((_1_positive) / (256UL)) + (2147483648UL)) % (4294967296UL);
      return (int)(((long)(_2_bits)) - (2147483648L));
    }
    public static int RoundDamage(int @value) {
      ulong _0_biased = ((ulong)(((long)(@value)) + (2147483648L))) + (129UL);
      return (int)(((long)((((_0_biased) % (4294967296UL)) / (256UL)) * (256UL))) - (2147483648L));
    }
    public static int PercentStage(int @base, int modF32)
    {
      int _0_n = HealthWire.FixedProduct(@base, modF32);
      if ((_0_n) < (0)) {
        return (0) - ((int)(((uint)((0L) - ((long)(_0_n)))) / (100U)));
      } else {
        return (int)(((uint)(_0_n)) / (100U));
      }
    }
    public static int WeaponBase(int levelBonusF32, int weaponF32, int modF32)
    {
      return HealthWire.PercentStage(HealthWire.FixedProduct(levelBonusF32, weaponF32), modF32);
    }
    public static int SpellBase(int baseF32, int spellF32, int magicF32, int modF32)
    {
      return HealthWire.PercentStage(HealthWire.PercentStage(HealthWire.FixedProduct(baseF32, spellF32), magicF32), modF32);
    }
    public static int DamageBound(int @base, int spread, bool upper)
    {
      long _0_n = ((long)(@base)) + (((upper) ? ((long)(spread)) : ((0L) - ((long)(spread)))));
      ulong _1_bits = ((ulong)((_0_n) + (6442450944L))) % (4294967296UL);
      int _2_rounded = HealthWire.RoundDamage((int)(((long)(_1_bits)) - (2147483648L)));
      if ((_2_rounded) < (256)) {
        return 256;
      } else {
        return _2_rounded;
      }
    }
    public static int EffectBudget(uint duration, uint frequency, bool immediate)
    {
      if ((duration) == (0U)) {
        return 2147483647;
      } else {
        uint _0_p = (((frequency) == (0U)) ? (1U) : (frequency));
        uint _1_count = ((duration) - (1U)) / (_0_p);
        return ((int)(_1_count)) + (((immediate) ? (1) : (0)));
      }
    }
    public static uint WholeHP(int @value) {
      if ((@value) < (256)) {
        return 1U;
      } else {
        return ((uint)(@value)) / (256U);
      }
    }
    public static int SpellRoll(int low, int high, uint raw)
    {
      uint _0_lo = HealthWire.WholeHP(low);
      uint _1_hi = HealthWire.WholeHP(high);
      uint _2_hp = (((_1_hi) <= (_0_lo)) ? (_0_lo) : ((_0_lo) + ((raw) % ((_1_hi) - (_0_lo)))));
      return (int)((_2_hp) * (256U));
    }
    public static int WeaponRoll(int low, int high, uint raw)
    {
      uint _0_width = (uint)((((long)(high)) - ((long)(low))) + (1L));
      return (int)(((long)(low)) + ((long)((raw) % (_0_width))));
    }
    public static uint AfterDamage(uint hp, uint damage)
    {
      if ((hp) > (damage)) {
        return (hp) - (damage);
      } else {
        return 0U;
      }
    }
    public static int DamagePoints(uint amount) {
      return (int)((((ulong)(amount)) + (255UL)) / (256UL));
    }
    public static uint Lost(uint before, uint after)
    {
      return HealthWire.AfterDamage(before, after);
    }
    public static uint AfterHealing(uint hp, uint amount, uint maximum)
    {
      ulong _0_sum = ((ulong)(hp)) + ((ulong)(amount));
      if ((_0_sum) >= ((ulong)(maximum))) {
        return maximum;
      } else {
        return (uint)(_0_sum);
      }
    }
    public static uint Shift(uint @value, uint maximum, int delta)
    {
      long _0_shifted = ((long)(@value)) + ((long)(delta));
      if ((_0_shifted) <= (0L)) {
        return 0U;
      } else if ((_0_shifted) >= ((long)(maximum))) {
        return maximum;
      } else {
        return (uint)(_0_shifted);
      }
    }
    public static uint Scale(uint damageWire, int percent)
    {
      if ((percent) <= (0)) {
        return 0U;
      } else {
        ulong _0_scaled = (((ulong)(damageWire)) * ((ulong)(percent))) / (100UL);
        if ((_0_scaled) >= (4294967295UL)) {
          return 4294967295U;
        } else {
          return (uint)(_0_scaled);
        }
      }
    }
    public static int Elapsed(uint previous, uint tick)
    {
      uint _0_delta = HealthWire.AfterDamage(tick, previous);
      if ((_0_delta) > (2147483647U)) {
        return 2147483647;
      } else {
        return (int)(_0_delta);
      }
    }
    public static uint PacketHP(uint current, uint maximum, uint before, uint after, bool pending)
    {
      if (((pending) && ((((0U) < (current)) && ((current) == (after))) && ((after) < (before)))) && ((current) <= (maximum))) {
        if ((before) > (maximum)) {
          return maximum;
        } else {
          return before;
        }
      } else {
        return current;
      }
    }
}
