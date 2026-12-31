// Generated from verification/HealthWire.dfy and CombatAdmission.dfy by dr-tools generate.
namespace DungeonRunners.Combat;

internal static class HealthWire
{
    public static long AxisSquare(int a, int b)
    {
      long _0_delta = ((long)(a)) - ((long)(b));
      ulong _1_magnitude = (ulong)((uint)((((_0_delta) < (0L)) ? ((0L) - (_0_delta)) : (_0_delta))));
      return (long)(((_1_magnitude) * (_1_magnitude)) / (256UL));
    }
    public static int RewardDistance(int x, int y, int z, int cx, int cy, int cz)
    {
      long _0_d = ((HealthWire.AxisSquare(x, cx)) + (HealthWire.AxisSquare(y, cy))) + (HealthWire.AxisSquare(z, cz));
      return (int)((((_0_d) <= (2147483647L)) ? (_0_d) : (2147483647L)));
    }
    public static long ImpactDistance(int x, int y, int cx, int cy)
    {
      return (HealthWire.AxisSquare(x, cx)) + (HealthWire.AxisSquare(y, cy));
    }
    public static bool ProjectileOverlap(long distance, int radius)
    {
      return ((radius) >= (16)) && (((0L) <= (distance)) && ((distance) <= (HealthWire.AxisSquare(radius, 0))));
    }
    public static long ImpactRank(int x, int y, int z, int cx, int cy, int cz, int scan, int radius)
    {
      long _0_horizontal = HealthWire.ImpactDistance(x, y, cx, cy);
      if ((!(HealthWire.ProjectileOverlap(_0_horizontal, radius))) || ((scan) <= (0))) {
        return 9223372036854775807L;
      } else {
        long _1_spatial = (_0_horizontal) + (HealthWire.AxisSquare(z, cz));
        if ((_1_spatial) <= (HealthWire.AxisSquare(scan, 0))) {
          return _1_spatial;
        } else {
          return 9223372036854775807L;
        }
      }
    }
    public static bool PreferImpact(long distance, uint id, long best, uint bestId)
    {
      return (((0L) <= (distance)) && ((distance) < (9223372036854775807L))) && (((distance) < (best)) || (((distance) == (best)) && ((id) < (bestId))));
    }
    public static int SnapshotStep(int used, int record)
    {
      if (((((used) < (1)) || ((used) > (1047551))) || ((record) < (0))) || ((record) > (1047550))) {
        return -1;
      } else if ((record) > ((1047551) - (used))) {
        return 0;
      } else {
        return 1;
      }
    }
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
    public static long TruncateRatio(long n, long d)
    {
      if ((d) == (0L)) {
        return 0L;
      } else {
        ulong _0_a = (ulong)((((n) < (0L)) ? ((0L) - (n)) : (n)));
        ulong _1_b = (ulong)((((d) < (0L)) ? ((0L) - (d)) : (d)));
        long _2_q = (long)((_0_a) / (_1_b));
        if (((n) < (0L)) != ((d) < (0L))) {
          return (0L) - (_2_q);
        } else {
          return _2_q;
        }
      }
    }
    public static int ClampSigned(long a) {
      if ((a) < (-2147483648L)) {
        return -2147483648;
      } else if ((a) > (2147483647L)) {
        return 2147483647;
      } else {
        return (int)(a);
      }
    }
    public static int PvpDefense(int rating, int average, int curve)
    {
      long _0_adjusted = ((((rating) > (0)) ? ((long)(rating)) : (0L))) - (140L);
      int _1_ratio = HealthWire.ClampSigned(HealthWire.TruncateRatio((_0_adjusted) * (65536L), (long)(average)));
      int _2_scaled = HealthWire.FixedProduct(curve, _1_ratio);
      return (int)(((long)(((ulong)(((long)(_2_scaled)) + (2147483648L))) / (256UL))) - (8388608L));
    }
    public static int ClampedLevel(int level) {
      if ((level) < (0)) {
        return 0;
      } else if ((level) > (110)) {
        return 110;
      } else {
        return level;
      }
    }
    public static int ContactThreshold(int attack, int defense, int attacker, int defender, bool pvp)
    {
      long _0_ar = ((((attack) < (0)) ? (0L) : ((long)(attack)))) - (((pvp) ? (140L) : (0L)));
      long _1_dr = (((pvp) || ((defense) >= (0))) ? ((long)(defense)) : (0L));
      long _2_pct = HealthWire.TruncateRatio((_0_ar) * (100L), (_0_ar) + (_1_dr));
      int _3_delta = ((pvp) ? (0) : ((HealthWire.ClampedLevel(attacker)) - (HealthWire.ClampedLevel(defender))));
      int _4_fixed = HealthWire.ClampSigned((((long)(HealthWire.ClampSigned(_2_pct))) * (256L)) + (((long)(_3_delta)) * (1280L)));
      if ((!(pvp)) && ((_4_fixed) < (2560))) {
        return 2560;
      } else {
        return _4_fixed;
      }
    }
    public static int PvpCrit(int chance) {
      uint _0_scale = (((chance) <= (0)) ? (0U) : ((((chance) >= (25600)) ? (25600U) : ((uint)(chance)))));
      return (int)(((_0_scale) * (3U)) / (4U));
    }
    public static int ContactRoll(uint raw) {
      return (int)((raw) % (25700U));
    }
    public static int ShieldRoll(uint raw) {
      return (int)(((((raw) / (256U)) % (256U)) % (100U)) + (1U));
    }
    public static uint AvatarFlags(uint hp) {
      if ((hp) == (0U)) {
        return 2054U;
      } else {
        return 6U;
      }
    }
    public static bool StartsActivation(bool restore, uint target, bool locked)
    {
      return ((!(restore)) && ((target) != (0U))) && (!(locked));
    }
    public static long FinderCell(long x) {
      return ((long)(((ulong)((x) + (4294967296L))) / (32768UL))) - (131072L);
    }
    public static bool FinderAxis(int x, int r, int other)
    {
      long _0_radius = (((r) < (0)) ? ((long)(0L)) : ((long)(r)));
      long _1_cell = HealthWire.FinderCell((long)(other));
      return ((HealthWire.FinderCell(((long)(x)) - (_0_radius))) <= (_1_cell)) && ((_1_cell) <= (HealthWire.FinderCell(((long)(x)) + (_0_radius))));
    }
    public static int ContactRadius(int actor, int target)
    {
      int _0_a = (((actor) < (0)) ? ((int)(0)) : (actor));
      int _1_b = (((target) < (0)) ? ((int)(0)) : (target));
      if ((_0_a) > ((2147483647) - (_1_b))) {
        return 2147483647;
      } else {
        return (_0_a) + (_1_b);
      }
    }
    public static bool Contact(int x, int y, int r, int cx, int cy, int cr)
    {
      int _0_radius = HealthWire.ContactRadius(r, cr);
      return (HealthWire.ImpactDistance(x, y, cx, cy)) <= (HealthWire.AxisSquare(_0_radius, 0));
    }
    public static uint FramesLeft(int deadline, uint now, bool inclusive)
    {
      if (((deadline) <= (0)) || (((uint)(deadline)) < (now))) {
        return 0U;
      } else {
        uint _0_n = (((uint)(deadline)) - (now)) + (((inclusive) ? (1U) : (0U)));
        if ((_0_n) > (65535U)) {
          return 65535U;
        } else {
          return _0_n;
        }
      }
    }
    public static uint WeaponFrames(int deadline, uint now, bool pending, int commit, bool skill, uint target)
    {
      if ((((pending) && ((commit) > (0))) && (!(skill))) && ((target) != (0U))) {
        return HealthWire.FramesLeft(deadline, now, true);
      } else {
        return 0U;
      }
    }
    public static ulong WidenProduct(uint a, uint b)
    {
      return ((ulong)(a)) * ((ulong)(b));
    }
    public static int AttackSpeed(int @base, int mult, int bonus, int weapon)
    {
      ulong _0_scaled = (((@base) <= (0)) ? ((ulong)(0UL)) : ((HealthWire.WidenProduct((uint)(@base), (((mult) <= (0)) ? (256U) : ((uint)(mult))))) / (256UL)));
      ulong _1_raw = (((_0_scaled) > (2147483647UL)) ? (2147483647UL) : (_0_scaled));
      ulong _2_rounded = (((_1_raw) + (127UL)) + (((_1_raw) / (256UL)) % (2UL))) / (256UL);
      long _3_sum = ((long)(_2_rounded)) + ((long)(bonus));
      ulong _4_pct = (((_3_sum) <= (0L)) ? ((ulong)(1UL)) : ((ulong)(_3_sum)));
      ulong _5_result = (((weapon) <= (0)) ? (0UL) : ((HealthWire.WidenProduct((uint)(_4_pct), (uint)(weapon))) / (100UL)));
      if ((_5_result) <= (0UL)) {
        return 1;
      } else if ((_5_result) > (65535UL)) {
        return 65535;
      } else {
        return (int)(_5_result);
      }
    }
    public static int FrameDelay(int frame, int speed, bool melee)
    {
      if ((frame) <= (0)) {
        return 0;
      } else {
        ulong _0_divisor = (((speed) <= (0)) ? ((ulong)(1UL)) : ((ulong)(speed)));
        ulong _1_ticks = (((ulong)(frame)) * (100UL)) / (_0_divisor);
        if (((_1_ticks) == (0UL)) && (melee)) {
          return 1;
        } else if ((_1_ticks) > (2147483647UL)) {
          return 2147483647;
        } else {
          return (int)(_1_ticks);
        }
      }
    }
    public static uint WanderDelay(uint raw, bool grouped)
    {
      uint _0_delay = (90U) + ((raw) % (150U));
      if (grouped) {
        return (3U) * (_0_delay);
      } else {
        return _0_delay;
      }
    }
    public static uint WanderRetry(uint raw) {
      if (((raw) % (100U)) < (30U)) {
        return 0U;
      } else {
        return 450U;
      }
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
    public static uint EffectTimer(int secondsF32, bool lifetime)
    {
      if ((secondsF32) <= (0)) {
        return 0U;
      } else {
        ulong _0_frames = ((((ulong)(secondsF32)) * (30UL)) / (256UL)) + (((lifetime) ? (1UL) : (0UL)));
        if ((_0_frames) > (65535UL)) {
          return 65535U;
        } else {
          return (uint)(_0_frames);
        }
      }
    }
    public static int PointIndex(uint draw, int count)
    {
      if ((count) <= (1)) {
        return 0;
      } else {
        return (int)((draw) % ((uint)(count)));
      }
    }
    public static int EffectStep(uint age, uint lifetime, uint period)
    {
      if (((age) >= (lifetime)) || ((period) == (0U))) {
        return -1;
      } else if (((age) > (0U)) && (((age) % (period)) == (0U))) {
        return 1;
      } else {
        return 0;
      }
    }
    public static bool CanDeliverInventory(bool connected, bool spawned, bool flushed, bool closing, bool container)
    {
      return ((((connected) && (spawned)) && (flushed)) && (!(closing))) && (container);
    }
    public static bool AdmitRevive(uint request, uint room, bool ready, bool closing)
    {
      return ((((request) != (0U)) && ((request) == (room))) && (ready)) && (!(closing));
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
    public static uint ReflectedDamage(uint lost, int percent)
    {
      if ((percent) <= (0)) {
        return 0U;
      } else {
        return (uint)(((HealthWire.WidenProduct(lost, (uint)(percent))) % (4294967296UL)) / (100UL));
      }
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
    public static uint PvpCurve(uint amount, int source, int target)
    {
      if (((source) <= (0)) || ((target) <= (0))) {
        return 0U;
      } else {
        ulong _0_divisor = (ulong)(source);
        ulong _1_factor = (ulong)(target);
        ulong _2_ratio = ((((ulong)(amount)) * (65536UL)) / (_0_divisor)) + (1UL);
        if ((_2_ratio) > ((281474976710655UL) / (_1_factor))) {
          return 4294967295U;
        } else {
          return (uint)(((_2_ratio) * (_1_factor)) / (65536UL));
        }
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

internal static class AdmissionWire
{
    public static void PutHP(byte[] data, int at, uint hp)
    {
      (data)[(int)((at))] = (byte)((hp) % (256U));
      int _index0 = (at) + (1);
      (data)[(int)(_index0)] = (byte)(((hp) / (256U)) % (256U));
      int _index1 = (at) + (2);
      (data)[(int)(_index1)] = (byte)(((hp) / (65536U)) % (256U));
      int _index2 = (at) + (3);
      (data)[(int)(_index2)] = (byte)((hp) / (16777216U));
    }
    public static void PeerValidation(byte[] data, int size, ushort component, uint hp)
    {
      if ((((((size) < (9)) || (((data)[(int)((int)(0))]) != ((byte)(53)))) || (((data)[(int)((int)(1))]) != ((byte)((ushort)((component) % ((ushort)(256))))))) || (((data)[(int)((int)(2))]) != ((byte)((ushort)((component) / ((ushort)(256))))))) || (((data)[(int)((size) - (5))]) != ((byte)(2)))) {
        return ;
      }
      byte _0_op;
      _0_op = (data)[(int)((int)(3))];
      if (((_0_op) == ((byte)(100))) && (((size) == (20)) || ((size) == (23)))) {
        if (((((((data)[(int)((int)(5))]) != ((byte)(2))) || (((data)[(int)((int)(10))]) != ((byte)(53)))) || (((data)[(int)((int)(11))]) != ((data)[(int)((int)(1))]))) || (((data)[(int)((int)(12))]) != ((data)[(int)((int)(2))]))) || (((data)[(int)((int)(13))]) != ((((size) == (20)) ? ((byte)(100)) : ((byte)(4)))))) {
          return ;
        }
        AdmissionWire.PutHP(data, 6, hp);
      } else if (!((((((_0_op) == ((byte)(5))) && ((size) == (9))) || ((((_0_op) == ((byte)(100))) || ((_0_op) == ((byte)(3)))) && ((size) == (10)))) || (((_0_op) == ((byte)(4))) && (((((size) == (12)) && (((data)[(int)((int)(4))]) == ((byte)(82)))) || (((size) == (14)) && (((data)[(int)((int)(4))]) == ((byte)(80))))) || (((size) == (24)) && (((data)[(int)((int)(4))]) == ((byte)(81))))))) || (((_0_op) == ((byte)(1))) && (((((size) == (13)) && (((data)[(int)((int)(5))]) == ((byte)(82)))) || (((size) == (15)) && (((data)[(int)((int)(5))]) == ((byte)(80))))) || (((size) == (25)) && (((data)[(int)((int)(5))]) == ((byte)(81)))))))) {
        return ;
      }
      AdmissionWire.PutHP(data, (size) - (4), hp);
    }
    public static void ReadPlayerAction(byte[] data, int size, out ushort id, out bool direct, out byte generation, out byte op, out byte session, out ushort target, out bool accepted)
    {
      id = 0;
      direct = false;
      generation = 0;
      op = 0;
      session = 0;
      target = 0;
      accepted = false;
      ushort _rhs0 = (ushort)(0);
      bool _rhs1 = false;
      byte _rhs2 = (byte)(0);
      byte _rhs3 = (byte)(0);
      byte _rhs4 = (byte)(0);
      ushort _rhs5 = (ushort)(0);
      bool _rhs6 = false;
      id = _rhs0;
      direct = _rhs1;
      generation = _rhs2;
      op = _rhs3;
      session = _rhs4;
      target = _rhs5;
      accepted = _rhs6;
      if ((((size) < (7)) || (((data)[(int)((int)(0))]) != ((byte)(53)))) || ((((data)[(int)((int)(3))]) != ((byte)(4))) && (((data)[(int)((int)(3))]) != ((byte)(1))))) {
        return ;
      }
      id = (ushort)(((ushort)((data)[(int)((int)(1))])) + ((ushort)(((ushort)((data)[(int)((int)(2))])) * ((ushort)(256)))));
      direct = ((data)[(int)((int)(3))]) == ((byte)(4));
      if (!(direct)) {
        generation = (data)[(int)((int)(4))];
      }
      int _0_at;
      if (direct) {
        _0_at = 4;
      } else {
        _0_at = 5;
      }
      op = (data)[(int)(_0_at)];
      if (((op) == ((byte)(80))) && ((size) >= ((_0_at) + (5)))) {
        session = (data)[(int)((_0_at) + (1))];
        target = (ushort)(((ushort)((data)[(int)((_0_at) + (3))])) + ((ushort)(((ushort)((data)[(int)((_0_at) + (4))])) * ((ushort)(256)))));
        accepted = true;
      } else if (((op) == ((byte)(81))) && ((size) >= ((_0_at) + (15)))) {
        byte _rhs7 = (data)[(int)((_0_at) + (1))];
        bool _rhs8 = true;
        session = _rhs7;
        accepted = _rhs8;
      } else if (((op) == ((byte)(82))) && ((size) >= ((_0_at) + (3)))) {
        byte _rhs9 = (data)[(int)((_0_at) + (2))];
        bool _rhs10 = true;
        session = _rhs9;
        accepted = _rhs10;
      } else if (((direct) && ((op) == ((byte)(17)))) && ((size) >= (19))) {
        accepted = true;
      }
    }
    public static void Spawn(DungeonRunners.Utilities.LEWriter w, int x, int y, int z, byte phase, byte count)
    {
      (w).WriteUInt16((ushort)(4));
      (w).WriteInt32(x);
      (w).WriteInt32(y);
      (w).WriteInt32(z);
      (w).WriteUInt16((ushort)(0));
      (w).WriteByte(phase);
      (w).WriteByte(count);
    }
    public static void Wander(DungeonRunners.Utilities.LEWriter w, int distance, bool current, byte state, ushort timer, bool moves)
    {
      (w).WriteUInt16((ushort)(21));
      (w).WriteUInt16((((distance) < (0)) ? ((ushort)(0)) : ((((distance) > (65535)) ? ((ushort)(65535)) : ((ushort)(distance))))));
      if (current) {
        (w).WriteByte(state);
        (w).WriteUInt16(timer);
        (w).WriteByte(((moves) ? ((byte)(1)) : ((byte)(0))));
      }
    }
    public static void MoveTo(DungeonRunners.Utilities.LEWriter w, int x, int y, bool current, bool moving)
    {
      (w).WriteUInt16((ushort)(1));
      (w).WriteInt32(x);
      (w).WriteInt32(y);
      if (current) {
        (w).WriteByte(((moving) ? ((byte)(1)) : ((byte)(100))));
      }
    }
    public static void Attack(DungeonRunners.Utilities.LEWriter w, ushort target, bool current, bool entering)
    {
      (w).WriteUInt16((ushort)(240));
      (w).WriteUInt16(target);
      if (current) {
        if (entering) {
          (w).WriteByte((byte)(13));
          (w).WriteUInt16((ushort)(0));
        } else {
          (w).WriteByte((byte)(4));
        }
        (w).WriteUInt16((ushort)(5));
      }
    }
    public static void Track(DungeonRunners.Utilities.LEWriter w, ushort target, bool search)
    {
      (w).WriteUInt16(((search) ? ((ushort)(13)) : ((ushort)(22))));
      (w).WriteUInt16(target);
    }
    public static void Search(DungeonRunners.Utilities.LEWriter w, int steps, int heading, int x, int y, int score, int near, int far, int retreatMin, int retreatMax)
    {
      (w).WriteByte((((steps) < (0)) ? ((byte)(0)) : ((((steps) > (255)) ? ((byte)(255)) : ((byte)(steps))))));
      (w).WriteInt32(heading);
      (w).WriteInt32(x);
      (w).WriteInt32(y);
      (w).WriteInt32(score);
      (w).WriteInt32(near);
      (w).WriteInt32(far);
      (w).WriteInt32(retreatMin);
      (w).WriteInt32(retreatMax);
    }
    public static void Weapon(DungeonRunners.Utilities.LEWriter w, bool ranged, int cooldown, uint now, byte animation, uint remaining, int speed, ushort target)
    {
      (w).WriteUInt16((ushort)(HealthWire.FramesLeft(cooldown, now, false)));
      if (!(ranged)) {
        (w).WriteByte(animation);
      }
      (w).WriteUInt16((ushort)(remaining));
      if ((remaining) != (0U)) {
        (w).WriteUInt16((ushort)(speed));
        (w).WriteUInt16(target);
        (w).WriteInt32(0);
        (w).WriteInt32(0);
        (w).WriteInt32(0);
      }
    }
}
