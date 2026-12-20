// Generated from verification/HealthWire.dfy by verification/Verify.ps1 -Update.
namespace DungeonRunners.Combat;

internal static class HealthWire
{
    public static uint AfterDamage(uint hp, uint damage)
    {
      if ((hp) > (damage)) {
        return (hp) - (damage);
      } else {
        return 0U;
      }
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
