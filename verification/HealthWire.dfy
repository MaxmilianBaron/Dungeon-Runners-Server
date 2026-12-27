// The executable functions use native integers. Specifications use mathematical integers.
module VerifiedHealth {
  newtype {:native "uint"} Wire = n: int | 0 <= n <= 0xFFFFFFFF
  newtype {:native "ulong"} Wide = n: int | 0 <= n <= 0xFFFFFFFFFFFFFFFF
  newtype {:native "int"} Signed = n: int | -0x80000000 <= n <= 0x7FFFFFFF

  newtype {:native "long"} Offset = n: int | -0x8000000000000000 <= n <= 0x7FFFFFFFFFFFFFFF

  class HealthWire {
    static function AddDamage(a: Wire, b: Wire): Wire
      ensures AddDamage(a,b) as int == (if (a as int) + (b as int) > 0xFFFFFFFF then 0xFFFFFFFF else (a as int) + (b as int))
    { AfterHealing(a,b,0xFFFFFFFF) }

    static function AddSigned(a: Signed, b: Signed): Signed
      ensures AddSigned(a,b) as int ==
        (var sum := (a as int) + (b as int);
         if sum > 0x7FFFFFFF then 0x7FFFFFFF else if sum < -0x80000000 then -0x80000000 else sum)
    {
      var sum := (a as Offset) + (b as Offset);
      if sum > 0x7FFFFFFF then 0x7FFFFFFF else if sum < -0x80000000 then -0x80000000 else sum as Signed
    }

    static lemma SignedProductFits(a: int, b: int)
      requires -0x80000000 <= a <= 0x7FFFFFFF && -0x80000000 <= b <= 0x7FFFFFFF
      ensures -0x3FFFFFFF80000000 <= a*b <= 0x4000000000000000
    {
      if a >= 0 && b >= 0 {
        MulLe(a,0x80000000,b);
      } else if a < 0 && b < 0 {
        MulLe(-a,0x80000000,-b);
        assert a*b == (-a)*(-b);
      } else if a < 0 {
        MulLe(-a,0x80000000,b);
        assert a*b == -((-a)*b);
      } else {
        MulLe(-b,0x80000000,a);
        assert a*b == -((-b)*a);
      }
    }

    // Fixed8 multiplication is an arithmetic shift followed by unchecked narrowing.
    // Bias by a multiple of 2^40 to keep division unsigned even for negative values.
    static function FixedProduct(a: Signed, b: Signed): Signed
      ensures FixedProduct(a,b) as int ==
        (((a as int) * (b as int) / 256 + 0x80000000) % 0x100000000) - 0x80000000
    {
      SignedProductFits(a as int,b as int);
      var p := (a as Offset) * (b as Offset);
      var positive := ((p + 0x3FFFFFFF80000000) as Wide) + 0x80000000;
      var bits := (positive / 256 + 0x80000000) % 0x100000000;
      ((bits as Offset) - 0x80000000) as Signed
    }

    static function RoundDamage(value: Signed): Signed
      ensures RoundDamage(value) as int ==
        (((value as int) + 129 + 0x80000000) % 0x100000000 / 256) * 256 - 0x80000000
    {
      var biased := (((value as Offset) + 0x80000000) as Wide) + 129;
      (((biased % 0x100000000 / 256 * 256) as Offset) - 0x80000000) as Signed
    }

    // Truncate toward zero at each percentage stage before the next modifier.
    static function PercentStage(base: Signed, modF32: Signed): Signed
      ensures PercentStage(base,modF32) as int ==
        (var n := FixedProduct(base,modF32) as int; if n < 0 then -((-n) / 100) else n / 100)
    {
      var n := FixedProduct(base,modF32);
      if n < 0 then -((((0 - (n as Offset)) as Wire) / 100) as Signed)
      else ((n as Wire) / 100) as Signed
    }

    static function WeaponBase(levelBonusF32: Signed, weaponF32: Signed, modF32: Signed): Signed
      ensures WeaponBase(levelBonusF32,weaponF32,modF32) ==
        PercentStage(FixedProduct(levelBonusF32,weaponF32),modF32)
    { PercentStage(FixedProduct(levelBonusF32,weaponF32),modF32) }

    static function SpellBase(baseF32: Signed, spellF32: Signed, magicF32: Signed, modF32: Signed): Signed
      ensures SpellBase(baseF32,spellF32,magicF32,modF32) ==
        PercentStage(PercentStage(FixedProduct(baseF32,spellF32),magicF32),modF32)
    { PercentStage(PercentStage(FixedProduct(baseF32,spellF32),magicF32),modF32) }

    static function DamageBound(base: Signed, spread: Signed, upper: bool): Signed
      ensures 256 <= DamageBound(base,spread,upper) <= 0x7FFFFF00
      ensures DamageBound(base,spread,upper) as int % 256 == 0
      ensures DamageBound(base,spread,upper) as int ==
        (var n := (base as int) + (if upper then spread as int else -(spread as int));
         var rounded := (n + 129 + 0x80000000) % 0x100000000 / 256 * 256 - 0x80000000;
         if rounded < 256 then 256 else rounded)
    {
      var n := (base as Offset) + (if upper then spread as Offset else -(spread as Offset));
      var bits := ((n + 0x180000000) as Wide) % 0x100000000;
      var rounded := RoundDamage(((bits as Offset) - 0x80000000) as Signed);
      if rounded < 256 then 256 else rounded
    }

    static lemma PositivePeriod(q:int,p:int)
      requires 0 <= q && 1 <= p
      ensures q <= q * p
      decreases q
    {
      if q > 0 {
        PositivePeriod(q-1, p);
        assert q*p == (q-1)*p+p;
      }
    }

    static lemma PeriodBound(n: int, p: int)
      requires 0 <= n && 0 < p
      ensures 0 <= n / p <= n
      ensures (n / p) * p <= n < (n / p + 1) * p
    {
      var q := n / p;
      assert n == q * p + n % p;
      assert 0 <= n % p < p;
      assert 0 <= q;
      PositivePeriod(q,p);
    }

    // A regular modifier first fires after one period. An aura also fires
    // immediately. Expiry is exclusive and duration zero has no deadline.
    static function EffectBudget(duration: Wire, frequency: Wire, immediate: bool): Signed
      requires duration <= 65535 && frequency <= 65535
      ensures 0 <= EffectBudget(duration, frequency, immediate)
      ensures duration == 0 ==> EffectBudget(duration, frequency, immediate) == 0x7FFFFFFF
      ensures duration > 0 ==>
        var p := if frequency == 0 then 1 else frequency as int;
        var count := EffectBudget(duration, frequency, immediate) as int - (if immediate then 1 else 0);
        0 <= count && count * p < duration as int <= (count + 1) * p
    {
      if duration == 0 then 0x7FFFFFFF else
        var p: Wire := if frequency == 0 then 1 else frequency;
        PeriodBound((duration as int) - 1, p as int);
        var count := (duration - 1) / p;
        assert count <= duration - 1;
        (count as Signed) + (if immediate then 1 else 0)
    }

    static function WholeHP(value: Signed): Wire
      ensures 1 <= WholeHP(value) <= 0x7FFFFF
      ensures WholeHP(value) as int == (if value < 256 then 1 else (value as int) / 256)
    { if value < 256 then 1 else (value as Wire) / 256 }

    static function SpellRoll(low: Signed, high: Signed, raw: Wire): Signed
      ensures 256 <= SpellRoll(low,high,raw) <= 0x7FFFFF00
      ensures SpellRoll(low,high,raw) as int % 256 == 0
      ensures (SpellRoll(low,high,raw) as int) / 256 ==
        (var lo := WholeHP(low) as int; var hi := WholeHP(high) as int;
         if hi <= lo then lo else lo + (raw as int) % (hi - lo))
    {
      var lo := WholeHP(low);
      var hi := WholeHP(high);
      var hp := if hi <= lo then lo else lo + raw % (hi - lo);
      (hp * 256) as Signed
    }

    static function WeaponRoll(low: Signed, high: Signed, raw: Wire): Signed
      requires low <= high
      requires (high as int) - (low as int) < 0xFFFFFFFF
      ensures low <= WeaponRoll(low,high,raw) <= high
      ensures WeaponRoll(low,high,raw) as int ==
        (low as int) + (raw as int) % ((high as int) - (low as int) + 1)
    {
      var width := ((high as Offset) - (low as Offset) + 1) as Wire;
      ((low as Offset) + ((raw % width) as Offset)) as Signed
    }

    static function AfterDamage(hp: Wire, damage: Wire): Wire
      ensures AfterDamage(hp, damage) <= hp
      ensures (AfterDamage(hp, damage) == 0) <==> (damage >= hp)
      ensures damage < hp ==> (AfterDamage(hp, damage) as int) + (damage as int) == (hp as int)
    {
      if hp > damage then hp - damage else 0
    }

    // Round a positive fractional hit up once, after all wire damage is applied.
    static function DamagePoints(amount: Wire): Signed
      ensures 0 <= DamagePoints(amount) <= 0x1000000
      ensures DamagePoints(amount) == 0 <==> amount == 0
      ensures (DamagePoints(amount) as int) * 256 >= (amount as int)
      ensures (DamagePoints(amount) as int) * 256 < (amount as int) + 256
    {
      (((amount as Wide) + 255) / 256) as Signed
    }

    static function Lost(before: Wire, after: Wire): Wire
      ensures Lost(before, after) <= before
      ensures after >= before ==> Lost(before, after) == 0
      ensures after < before ==> (Lost(before, after) as int) + (after as int) == (before as int)
    {
      AfterDamage(before, after)
    }

    static function AfterHealing(hp: Wire, amount: Wire, maximum: Wire): Wire
      ensures AfterHealing(hp, amount, maximum) <= maximum
      ensures hp <= maximum ==> hp <= AfterHealing(hp, amount, maximum)
      ensures (AfterHealing(hp, amount, maximum) as int) ==
        (if (hp as int) + (amount as int) > (maximum as int) then maximum as int
         else (hp as int) + (amount as int))
    {
      var sum := (hp as Wide) + (amount as Wide);
      if sum >= maximum as Wide then maximum else sum as Wire
    }

    // Capped healing by the amount actually lost restores the original HP,
    // including lethal overkill. This is arithmetic, not a respawn rule.
    static lemma DamageAccounting(hp: Wire, damage: Wire, maximum: Wire)
      requires hp <= maximum
      ensures Lost(hp, AfterDamage(hp, damage)) == (if damage < hp then damage else hp)
      ensures AfterHealing(AfterDamage(hp, damage), Lost(hp, AfterDamage(hp, damage)), maximum) == hp
    {
      var remaining := AfterDamage(hp, damage);
      assert (remaining as int) + (Lost(hp, remaining) as int) == (hp as int);
    }

    static function Shift(value: Wire, maximum: Wire, delta: Signed): Wire
      ensures Shift(value, maximum, delta) <= maximum
      ensures (Shift(value, maximum, delta) as int) ==
        (var sum := (value as int) + (delta as int);
         if sum <= 0 then 0 else if sum >= (maximum as int) then maximum as int else sum)
    {
      var shifted := (value as Offset) + (delta as Offset);
      if shifted <= 0 then 0 else if shifted >= (maximum as Offset) then maximum else shifted as Wire
    }

    static lemma MulLe(x: int, y: int, n: nat)
      requires 0 <= x <= y
      ensures 0 <= x * n <= y * n
      decreases n
    {
      if n > 0 {
        MulLe(x, y, n - 1);
        assert x * n == x * (n - 1) + x;
        assert y * n == y * (n - 1) + y;
      }
    }

    static lemma ProductFits(d: int, p: int)
      requires 0 <= d <= 0xFFFFFFFF && 0 <= p <= 0x7FFFFFFF
      ensures 0 <= d * p <= 0xFFFFFFFFFFFFFFFF
    {
      MulLe(d, 0xFFFFFFFF, p);
      calc {
        d * p;
        <= 0xFFFFFFFF * p;
        <= 0xFFFFFFFF * 0x7FFFFFFF;
        <= 0xFFFFFFFFFFFFFFFF;
      }
    }

    static function Scale(damageWire: Wire, percent: Signed): Wire
      ensures percent <= 0 ==> Scale(damageWire, percent) == 0
      ensures percent > 0 ==>
        var scaled := (damageWire as int) * (percent as int) / 100;
        (Scale(damageWire, percent) as int) == (if scaled > 0xFFFFFFFF then 0xFFFFFFFF else scaled)
    {
      if percent <= 0 then 0 else
        ProductFits(damageWire as int, percent as int);
        var scaled := (damageWire as Wide) * (percent as Wide) / 100;
        if scaled >= 0xFFFFFFFF then 0xFFFFFFFF else scaled as Wire
    }

    // SimulationClock rejects wraparound. Only an explicit epoch reset can re-anchor time.
    static function Elapsed(previous: Wire, tick: Wire): Signed
      ensures 0 <= Elapsed(previous, tick)
      ensures (Elapsed(previous, tick) == 0) <==> (tick <= previous)
      ensures (Elapsed(previous, tick) as int) ==
        (var d := (tick as int) - (previous as int);
         if d <= 0 then 0 else if d > 0x7FFFFFFF then 0x7FFFFFFF else d)
    {
      var delta := AfterDamage(tick, previous);
      if delta > 0x7FFFFFFF then 0x7FFFFFFF else delta as Signed
    }

    // Only the owner of a not-yet-visible hit may need the pre-hit value.
    static function PacketHP(current: Wire, maximum: Wire, before: Wire, after: Wire, pending: bool): Wire
      ensures current <= maximum ==> current <= PacketHP(current, maximum, before, after, pending) <= maximum
      ensures pending && 0 < current == after <= maximum < before ==>
        PacketHP(current, maximum, before, after, pending) == maximum
      ensures current == 0 ==> PacketHP(current, maximum, before, after, pending) == 0
      ensures !pending || current != after ==> PacketHP(current, maximum, before, after, pending) == current
      ensures current <= maximum ==> current <= PacketHP(current, maximum, before, after, pending) <= maximum
      ensures pending && 0 < current == after < before <= maximum ==>
        PacketHP(current, maximum, before, after, pending) == before
    {
      if pending && 0 < current == after < before && current <= maximum
      then (if before > maximum then maximum else before)
      else current
    }
  }
}
