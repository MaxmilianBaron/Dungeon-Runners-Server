// The executable functions use native integers. Specifications use mathematical integers.
module VerifiedHealth {
  newtype {:native "uint"} Wire = n: int | 0 <= n <= 0xFFFFFFFF
  newtype {:native "ulong"} Wide = n: int | 0 <= n <= 0xFFFFFFFFFFFFFFFF
  newtype {:native "int"} Signed = n: int | -0x80000000 <= n <= 0x7FFFFFFF

  newtype {:native "long"} Offset = n: int | -0x8000000000000000 <= n <= 0x7FFFFFFFFFFFFFFF

  class HealthWire {
    static function AfterDamage(hp: Wire, damage: Wire): Wire
      ensures AfterDamage(hp, damage) <= hp
      ensures (AfterDamage(hp, damage) == 0) <==> (damage >= hp)
      ensures damage < hp ==> (AfterDamage(hp, damage) as int) + (damage as int) == (hp as int)
    {
      if hp > damage then hp - damage else 0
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
