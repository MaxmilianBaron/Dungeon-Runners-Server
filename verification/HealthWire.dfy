// The executable functions use native integers. Specifications use mathematical integers.
module VerifiedHealth {
  newtype {:native "uint"} Wire = n: int | 0 <= n <= 0xFFFFFFFF
  newtype {:native "ulong"} Wide = n: int | 0 <= n <= 0xFFFFFFFFFFFFFFFF
  newtype {:native "int"} Signed = n: int | -0x80000000 <= n <= 0x7FFFFFFF

  newtype {:native "long"} Offset = n: int | -0x8000000000000000 <= n <= 0x7FFFFFFFFFFFFFFF

  class HealthWire {
    static lemma SquareBound(n: int, bound: int)
      requires 0 <= n <= bound
      ensures 0 <= n*n <= bound*bound
    {
      assert 0 <= (bound-n)*(bound+n);
    }

    // The client truncates each squared axis before summing in fixed8.
    // Difference of two signed world coordinates needs up to 33 signed bits.
    static function AxisSquare(a: Signed, b: Signed): Offset
      ensures AxisSquare(a,b) as int ==
        ((a as int)-(b as int))*((a as int)-(b as int))/256
      ensures 0 <= AxisSquare(a,b) <= 0xFFFFFFFFFFFFFF
    {
      var delta := (a as Offset) - (b as Offset);
      var magnitude := ((if delta < 0 then -delta else delta) as Wire) as Wide;
      SquareBound(magnitude as int,0xFFFFFFFF);
      ((magnitude*magnitude)/256) as Offset
    }

    // Award eligibility uses the sum of three fixed8 squares. Preserve every
    // representable result and saturate remote coordinates before narrowing.
    static function RewardDistance(x: Signed, y: Signed, z: Signed,
                                   cx: Signed, cy: Signed, cz: Signed): Signed
      ensures 0 <= RewardDistance(x,y,z,cx,cy,cz)
      ensures var d := AxisSquare(x,cx) + AxisSquare(y,cy) + AxisSquare(z,cz);
              RewardDistance(x,y,z,cx,cy,cz) as int ==
                (if d <= 0x7FFFFFFF then d as int else 0x7FFFFFFF)
      ensures RewardDistance(x,y,z,cx,cy,cz) < 0x049DA400 <==>
                AxisSquare(x,cx) + AxisSquare(y,cy) + AxisSquare(z,cz) < 0x049DA400
    {
      var d := AxisSquare(x,cx) + AxisSquare(y,cy) + AxisSquare(z,cz);
      (if d <= 0x7FFFFFFF then d else 0x7FFFFFFF) as Signed
    }

    static function ImpactDistance(x: Signed, y: Signed, cx: Signed, cy: Signed): Offset
      ensures ImpactDistance(x,y,cx,cy) as int ==
        ((x as int)-(cx as int))*((x as int)-(cx as int))/256 +
        ((y as int)-(cy as int))*((y as int)-(cy as int))/256
      ensures 0 <= ImpactDistance(x,y,cx,cy) <= 0x1FFFFFFFFFFFFFE
    { AxisSquare(x,cx) + AxisSquare(y,cy) }

    static function ProjectileOverlap(distance: Offset, radius: Signed): bool
      ensures ProjectileOverlap(distance,radius) <==>
        radius > 0 && 0 <= (distance as int) <= (radius as int)*(radius as int)/256
          && (radius as int)*(radius as int)/256 > 0
    { radius >= 16 && 0 <= distance <= AxisSquare(radius,0) }

    static function ImpactRank(x: Signed, y: Signed, z: Signed,
                                cx: Signed, cy: Signed, cz: Signed,
                                scan: Signed, radius: Signed): Offset
      ensures ImpactRank(x,y,z,cx,cy,cz,scan,radius) ==
        (var horizontal := ImpactDistance(x,y,cx,cy);
         var spatial := horizontal + AxisSquare(z,cz);
         if scan > 0 && spatial <= AxisSquare(scan,0) && ProjectileOverlap(horizontal,radius)
         then spatial else 0x7FFFFFFFFFFFFFFF)
      ensures ImpactRank(x,y,z,cx,cy,cz,scan,radius) == 0x7FFFFFFFFFFFFFFF ||
              0 <= ImpactRank(x,y,z,cx,cy,cz,scan,radius) <= 0x2FFFFFFFFFFFFFD
    {
      var horizontal := ImpactDistance(x,y,cx,cy);
      if !ProjectileOverlap(horizontal,radius) || scan <= 0 then 0x7FFFFFFFFFFFFFFF
      else var spatial := horizontal + AxisSquare(z,cz);
           if spatial <= AxisSquare(scan,0) then spatial else 0x7FFFFFFFFFFFFFFF
    }

    static function PreferImpact(distance: Offset, id: Wire, best: Offset, bestId: Wire): bool
      ensures PreferImpact(distance,id,best,bestId) ==>
         0 <= distance < 0x7FFFFFFFFFFFFFFF && (distance < best || (distance == best && id < bestId))
      ensures !PreferImpact(distance,id,best,bestId) && 0 <= distance < 0x7FFFFFFFFFFFFFFF ==>
         best < distance || (best == distance && bestId <= id)
    { 0 <= distance < 0x7FFFFFFFFFFFFFFF && (distance < best || (distance == best && id < bestId)) }

    // Reserve 1 KiB of a 1 MiB transport frame for framing and compression
    // overhead. The stream opener is already counted, its terminator is not.
    // -1 rejects a single oversized record, 0 rolls to a new frame, 1 appends.
    static function SnapshotStep(used: Signed, record: Signed): Signed
      ensures SnapshotStep(used,record) in {-1,0,1}
      ensures SnapshotStep(used,record) == -1 <==>
        used < 1 || used > 1047551 || record < 0 || record > 1047550
      ensures SnapshotStep(used,record) == 1 ==>
        (used as int) + (record as int) + 1 <= 1047552
      ensures SnapshotStep(used,record) == 0 ==>
        (used as int) + (record as int) + 1 > 1047552 &&
        1 + (record as int) + 1 <= 1047552
    {
      if used < 1 || used > 1047551 || record < 0 || record > 1047550 then -1
      else if record > 1047551 - used then 0 else 1
    }

    static lemma SnapshotBoundary()
      ensures SnapshotStep(1,1047550) == 1
      ensures SnapshotStep(2,1047550) == 0
      ensures SnapshotStep(1,1047551) == -1
      ensures SnapshotStep(1047551,0) == 1
      ensures SnapshotStep(1047551,1) == 0
    {}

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

    // Truncating signed quotient. Native integer division differs from
    // Euclidean division for a negative attacker or defender offset.
    static function TruncateRatio(n: Offset, d: Offset): Offset
      requires -0x7FFFFFFFFFFFFFFF <= n && -0x7FFFFFFFFFFFFFFF <= d
      ensures d == 0 ==> TruncateRatio(n,d) == 0
      ensures d != 0 ==> (TruncateRatio(n,d) as int ==
        (var q := (if n < 0 then -(n as int) else n as int) /
                  (if d < 0 then -(d as int) else d as int);
         if (n < 0) != (d < 0) then -q else q))
    {
      if d == 0 then 0 else
        var a := (if n < 0 then -n else n) as Wide;
        var b := (if d < 0 then -d else d) as Wide;
        PeriodBound(a as int,b as int);
        var q := (a / b) as Offset;
        if (n < 0) != (d < 0) then -q else q
    }

    static function ClampSigned(a: Offset): Signed
      ensures ClampSigned(a) as int == (if a < -0x80000000 then -0x80000000
        else if a > 0x7FFFFFFF then 0x7FFFFFFF else a as int)
    { if a < -0x80000000 then -0x80000000 else if a > 0x7FFFFFFF then 0x7FFFFFFF else a as Signed }

    static function PvpDefense(rating: Signed, average: Signed, curve: Signed): Signed
      ensures -0x800000 <= PvpDefense(rating,average,curve) <= 0x7FFFFF
      ensures rating == 140 ==> PvpDefense(rating,average,curve) == 0
    {
      var adjusted := (if rating > 0 then rating as Offset else 0) - 140;
      var ratio := ClampSigned(TruncateRatio(adjusted * 65536, average as Offset));
      var scaled := FixedProduct(curve, ratio);
      (((((scaled as Offset) + 0x80000000) as Wide) / 256) as Offset - 0x800000) as Signed
    }

    static function ClampedLevel(level: Signed): Signed
      ensures 0 <= ClampedLevel(level) <= 110
    { if level < 0 then 0 else if level > 110 then 110 else level }

    static function ContactThreshold(attack: Signed, defense: Signed, attacker: Signed,
                                     defender: Signed, pvp: bool): Signed
      ensures !pvp ==> ContactThreshold(attack,defense,attacker,defender,pvp) >= 0xA00
    {
      var ar := (if attack < 0 then 0 else attack as Offset) - (if pvp then 140 else 0);
      var dr := if pvp || defense >= 0 then defense as Offset else 0;
      var pct := TruncateRatio(ar * 100, ar + dr);
      var delta := if pvp then 0 else ClampedLevel(attacker) - ClampedLevel(defender);
      var fixed := ClampSigned((ClampSigned(pct) as Offset) * 256 + (delta as Offset) * 1280);
      if !pvp && fixed < 0xA00 then 0xA00 else fixed
    }

    static function PvpCrit(chance: Signed): Signed
      ensures 0 <= PvpCrit(chance) <= 0x4B00
      ensures 0 <= chance <= 0x6400 ==> PvpCrit(chance) as int == (chance as int) * 3 / 4
    {
      var scale := if chance <= 0 then 0 else if chance >= 0x6400 then 0x6400 else chance as Wire;
      ((scale * 3) / 4) as Signed
    }

    static function ContactRoll(raw: Wire): Signed
      ensures 0 <= ContactRoll(raw) < 25700
    { (raw % 25700) as Signed }

    static function ShieldRoll(raw: Wire): Signed
      ensures 1 <= ShieldRoll(raw) <= 100
    { (((raw / 256) % 256) % 100 + 1) as Signed }

    static lemma EqualizedDuel()
      ensures PvpDefense(99,25600,25600) == -41
      ensures PvpDefense(140,25600,25600) == 0
      ensures PvpCrit(768) == 576
      ensures ContactThreshold(210,30,1,20,true) == ContactThreshold(210,30,20,1,true) == 70 * 256
      ensures ContactThreshold(140,0,20,1,true) == 0
      ensures ContactThreshold(0,0,1,20,false) == 10 * 256
      ensures ContactThreshold(210,-42,1,20,true) == 250 * 256
    {}

    static function AvatarFlags(hp: Wire): Wire
      ensures hp == 0 <==> AvatarFlags(hp) == 0x806
      ensures hp != 0 <==> AvatarFlags(hp) == 6
    { if hp == 0 then 0x806 else 6 }

    static function StartsActivation(restore: bool, target: Wire, locked: bool): bool
      ensures StartsActivation(restore,target,locked) <==> !restore && target != 0 && !locked
    { !restore && target != 0 && !locked }

    static lemma DropControlOnDeath()
      ensures !StartsActivation(false,0,false)
      ensures !StartsActivation(true,0,false)
      ensures StartsActivation(false,1,false)
      ensures !StartsActivation(false,1,true)
    {}

    // A unit is registered by the cell containing its center. The broad phase
    // scans the actor's cells before the narrow phase adds both radii.
    static function FinderCell(x: Offset): Offset
      requires -0x100000000 <= x < 0x100000000
      ensures FinderCell(x) as int == (x as int) / 0x8000
      ensures -0x20000 <= FinderCell(x) < 0x20000
    {
      (((x + 0x100000000) as Wide / 0x8000) as Offset) - 0x20000
    }

    static function FinderAxis(x: Signed, r: Signed, other: Signed): bool
      ensures FinderAxis(x,r,other) <==>
        ((x as int) - (if r < 0 then 0 else r as int))/32768 <= (other as int)/32768 <=
        ((x as int) + (if r < 0 then 0 else r as int))/32768
    {
      var radius := if r < 0 then 0 as Offset else r as Offset;
      var cell := FinderCell(other as Offset);
      FinderCell((x as Offset)-radius) <= cell <= FinderCell((x as Offset)+radius)
    }

    static function ContactRadius(actor: Signed, target: Signed): Signed
      ensures 0 <= ContactRadius(actor,target)
      ensures ContactRadius(actor,target) as int ==
        var r := (if actor < 0 then 0 else actor as int) + (if target < 0 then 0 else target as int);
        if r > 0x7FFFFFFF then 0x7FFFFFFF else r
    {
      var a := if actor < 0 then 0 as Signed else actor;
      var b := if target < 0 then 0 as Signed else target;
      if a > 0x7FFFFFFF - b then 0x7FFFFFFF else a+b
    }

    static function Contact(x: Signed, y: Signed, r: Signed,
                            cx: Signed, cy: Signed, cr: Signed): bool
      ensures Contact(x,y,r,cx,cy,cr) <==>
        ImpactDistance(x,y,cx,cy) <= AxisSquare(ContactRadius(r,cr),0)
    {
      var radius := ContactRadius(r,cr);
      ImpactDistance(x,y,cx,cy) <= AxisSquare(radius,0)
    }

    static lemma ContactCases()
      ensures !FinderAxis(-1,0,0) && FinderAxis(-1,1,0)
      ensures FinderAxis(-32768,0,-1) && !FinderAxis(-32769,0,-1)
      ensures Contact(-110347,36291,1280,-112245,37055,1280)
      ensures !Contact(-109832,36106,1280,-112245,37055,1280)
      ensures Contact(-2560,0,1280,0,0,1280)
      ensures !Contact(-0x80000000,0,0x7FFFFFFF,0x7FFFFFFF,0,0x7FFFFFFF)
    { }

    // The clock is sampled before the first replicated update. Cooldowns
    // expire at their deadline. A weapon still plays its final frame there.
    static function FramesLeft(deadline: Signed, now: Wire, inclusive: bool): Wire
      ensures FramesLeft(deadline,now,inclusive) <= 65535
      ensures FramesLeft(deadline,now,inclusive) as int ==
        (var n := (deadline as int) - (now as int) + (if inclusive then 1 else 0);
         if deadline <= 0 || n <= 0 then 0 else if n >= 65535 then 65535 else n)
    {
      if deadline <= 0 || (deadline as Wire) < now then 0 else
        var n := (deadline as Wire) - now + (if inclusive then 1 else 0);
        if n > 65535 then 65535 else n
    }

    static function WeaponFrames(deadline: Signed, now: Wire, pending: bool,
                                 commit: Signed, skill: bool, target: Wire): Wire
      ensures WeaponFrames(deadline,now,pending,commit,skill,target) <= 65535
      ensures WeaponFrames(deadline,now,pending,commit,skill,target) ==
        (if !pending || commit <= 0 || skill || target == 0 then 0
         else FramesLeft(deadline,now,true))
    {
      if pending && commit > 0 && !skill && target != 0
      then FramesLeft(deadline,now,true) else 0
    }

    static lemma ProductBound(m: int, n: int, bound: int)
      requires 0 <= m <= bound && 0 <= n <= bound
      ensures 0 <= m*n <= bound*bound
    {
      assert 0 <= (bound-m)*n;
      assert 0 <= (bound-n)*bound;
    }

    static function WidenProduct(a: Wire, b: Wire): Wide
      ensures WidenProduct(a,b) as int == (a as int) * (b as int)
    {
      ProductBound(a as int,b as int,0xFFFFFFFF);
      (a as Wide) * (b as Wide)
    }

    // Round fixed8 to nearest even. Both admission and hit scheduling use
    // the same positive speed that fits the weapon's unsigned 16-bit field.
    static function AttackSpeed(base: Signed, mult: Signed, bonus: Signed, weapon: Signed): Signed
      ensures 1 <= AttackSpeed(base,mult,bonus,weapon) <= 65535
      ensures base == 25600 && mult == 256 && bonus == 0 && 1 <= weapon <= 65535 ==>
          AttackSpeed(base,mult,bonus,weapon) == weapon
    {
      var scaled := if base <= 0 then (0 as Wide)
                    else WidenProduct(base as Wire, if mult <= 0 then 256 else mult as Wire) / 256;
      var raw := if scaled > 0x7FFFFFFF then 0x7FFFFFFF else scaled;
      var rounded := (raw + 127 + raw / 256 % 2) / 256;
      var sum := (rounded as Offset) + (bonus as Offset);
      var pct := if sum <= 0 then (1 as Wide) else sum as Wide;
      var result := if weapon <= 0 then 0 else WidenProduct(pct as Wire,weapon as Wire) / 100;
      if result <= 0 then 1 else if result > 65535 then 65535 else result as Signed
    }

    static function FrameDelay(frame: Signed, speed: Signed, melee: bool): Signed
      ensures FrameDelay(frame,speed,melee) >= 0
      ensures frame > 0 && melee ==> FrameDelay(frame,speed,melee) >= 1
      ensures frame > 0 && speed > 0 ==>
        FrameDelay(frame,speed,melee) as int ==
        (var n := (frame as int) * 100 / (speed as int);
         if n == 0 && melee then 1 else if n > 0x7FFFFFFF then 0x7FFFFFFF else n)
    {
      if frame <= 0 then 0 else
      var divisor := if speed <= 0 then (1 as Wide) else speed as Wide;
      var ticks := (frame as Wide) * 100 / divisor;
      if ticks == 0 && melee then 1 else if ticks > 0x7FFFFFFF then 0x7FFFFFFF else ticks as Signed
    }

    static function WanderDelay(raw: Wire, grouped: bool): Wire
      ensures 90 <= WanderDelay(raw,grouped) <= 717
      ensures grouped ==> WanderDelay(raw,grouped) as int == 3 * (90 + (raw as int) % 150)
      ensures !grouped ==> WanderDelay(raw,grouped) as int == 90 + (raw as int) % 150
    {
      var delay := 90 + raw % 150;
      if grouped then 3 * delay else delay
    }

    static function WanderRetry(raw: Wire): Wire
      ensures (WanderRetry(raw) == 0) <==> (raw as int) % 100 < 30
      ensures WanderRetry(raw) == 0 || WanderRetry(raw) == 450
    {
      if raw % 100 < 30 then 0 else 450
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

    // Both counters start in the same frame. Only lifetime includes the
    // last possible pulse, so the frequency must not be rounded up.
    static function EffectTimer(secondsF32: Signed, lifetime: bool): Wire
      ensures EffectTimer(secondsF32, lifetime) <= 65535
      ensures secondsF32 <= 0 ==> EffectTimer(secondsF32, lifetime) == 0
      ensures secondsF32 > 0 ==>
        var frames := (secondsF32 as int)*30/256 + (if lifetime then 1 else 0);
        EffectTimer(secondsF32, lifetime) as int == (if frames > 65535 then 65535 else frames)
    {
      if secondsF32 <= 0 then 0 else
      var frames := (secondsF32 as Wide)*30/256 + (if lifetime then 1 else 0);
      if frames > 65535 then 65535 else frames as Wire
    }

    static function PointIndex(draw: Wire, count: Signed): Signed
      ensures count <= 1 ==> PointIndex(draw, count) == 0
      ensures count > 0 ==> 0 <= PointIndex(draw, count) < count
      ensures count > 0 ==> PointIndex(draw, count) as int == (draw as int) % (count as int)
    {
      if count <= 1 then 0 else (draw % (count as Wire)) as Signed
    }

    // One update belongs to the target, independent of caster order.
    // -1 removes an expired modifier, 0 waits, 1 applies a pulse.
    static function EffectStep(age: Wire, lifetime: Wire, period: Wire): Signed
      ensures -1 <= EffectStep(age,lifetime,period) <= 1
      ensures EffectStep(age,lifetime,period) == -1 <==> age >= lifetime || period == 0
      ensures EffectStep(age,lifetime,period) == 1 <==>
        0 < age < lifetime && period > 0 && age % period == 0
    {
      if age >= lifetime || period == 0 then -1
      else if age > 0 && age % period == 0 then 1 else 0
    }

    static lemma FourPulseModifier()
      ensures EffectTimer(256, false) == 30
      ensures EffectTimer(1024, true) == 121
      ensures EffectBudget(EffectTimer(1024, true), EffectTimer(256, false), false) == 4
      ensures EffectStep(29,121,30) == 0 && EffectStep(30,121,30) == 1
      ensures EffectStep(120,121,30) == 1 && EffectStep(121,121,30) == -1
      ensures PointIndex(0xFFFFFFFF, 4) == 3
    {}

    // A selected character keeps its live inventory across a room transfer.
    // Its previous component number is not usable in the new room.
    static function CanDeliverInventory(connected: bool, spawned: bool, flushed: bool,
                                        closing: bool, container: bool): bool
      ensures CanDeliverInventory(connected,spawned,flushed,closing,container)
              <==> (connected && spawned && flushed && !closing && container)
    { connected && spawned && flushed && !closing && container }

    static function AdmitRevive(request: Wire, room: Wire, ready: bool, closing: bool): bool
      ensures AdmitRevive(request,room,ready,closing) ==> request == room && ready && !closing
      ensures request == 0 || !ready || closing || request != room ==> !AdmitRevive(request,room,ready,closing)
      ensures request != 0 && request == room && ready && !closing ==> AdmitRevive(request,room,ready,closing)
    { request != 0 && request == room && ready && !closing }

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

    // Apply reflection to the actual loss. The client's multiply retains
    // the low 32 bits before the unsigned percentage division.
    static function ReflectedDamage(lost: Wire, percent: Signed): Wire
      ensures percent <= 0 ==> ReflectedDamage(lost,percent) == 0
      ensures percent > 0 ==> (ReflectedDamage(lost,percent) as int ==
        ((lost as int) * (percent as int)) % 0x100000000 / 100)
      ensures ReflectedDamage(lost,percent) <= 42949672
    {
      if percent <= 0 then 0 else
        (WidenProduct(lost,percent as Wire) % 0x100000000 / 100) as Wire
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

    // The damage amount already carries eight fractional bits. The extra
    // fixed-point division and the one-unit bias are both part of the curve.
    static lemma CurveProduct(r: nat, d: nat)
      requires d > 0
      ensures (r > 0xFFFFFFFFFFFF / d) <==> (r*d > 0xFFFFFFFFFFFF)
    {
      var q := 0xFFFFFFFFFFFF / d;
      assert 0xFFFFFFFFFFFF == q*d + 0xFFFFFFFFFFFF % d;
      if r > q {
        MulLe(q+1, r, d);
        assert (q+1)*d == q*d + d;
      } else {
        MulLe(r, q, d);
      }
    }

    static function PvpCurve(amount: Wire, source: Signed, target: Signed): Wire
      ensures source <= 0 || target <= 0 ==> PvpCurve(amount,source,target) == 0
      ensures source > 0 && target > 0 ==>
        var ratio := ((amount as int)*65536)/(source as int) + 1;
        var damage := (ratio*(target as int))/65536;
        PvpCurve(amount,source,target) as int ==
          (if damage > 0xFFFFFFFF then 0xFFFFFFFF else damage)
    {
      if source <= 0 || target <= 0 then 0 else
        var divisor := source as Wide;
        var factor := target as Wide;
        var ratio := (amount as Wide)*65536/divisor + 1;
        CurveProduct(ratio as int, factor as int);
        if ratio > 0xFFFFFFFFFFFF/factor then 0xFFFFFFFF
        else (ratio*factor/65536) as Wire
    }

    static lemma FractionalImpact()
      ensures PvpCurve(3876,76800,1048114) == 52904
      ensures PvpCurve(4547,76800,1048114) == 62068
      ensures PvpCurve(0xFFFFFFFF,1,0x7FFFFFFF) == 0xFFFFFFFF
    {}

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
