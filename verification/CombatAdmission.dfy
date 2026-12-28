// The only trusted operations are the three existing little-endian writes.
// The contracts assume the writer is live and not aborted. Integration
// tests must still check actual bytes, action IDs and target translation.
module VerifiedRoom {
  import opened VerifiedHealth
  newtype {:native "byte"} Octet = n: int | 0 <= n < 256
  newtype {:native "ushort"} Small = n: int | 0 <= n < 65536

  // Trusted boundary of the existing little-endian writer. Size is ghost
  // state for proving framing, not a byte counter in the server.
  class {:extern "DungeonRunners.Utilities", "LEWriter"} Sink {
    ghost var size: nat
    method {:extern} {:axiom} WriteByte(x: Octet)
      modifies this
      ensures size == old(size) + 1
    method {:extern} {:axiom} WriteUInt16(x: Small)
      modifies this
      ensures size == old(size) + 2
    method {:extern} {:axiom} WriteInt32(x: Signed)
      modifies this
      ensures size == old(size) + 4
  }

  class AdmissionWire {
    // Only the four bytes following a verified HP flag may change. The
    // managed host supplies the actual array length, never a network length.
    static method PutHP(data: array<Octet>, at: Signed, hp: Wire)
      requires 0 <= at && (at as int) + 4 <= data.Length && at <= 0x7FFFFFFB
      modifies data
      ensures forall i :: (0 <= i < data.Length && (i < at as int || i >= (at as int) + 4)) ==> data[i] == old(data[i])
      ensures data[at] as int + 256 * (data[at+1] as int) +
              65536 * (data[at+2] as int) + 16777216 * (data[at+3] as int) == hp as int
    {
      data[at] := (hp % 256) as Octet;
      data[at+1] := ((hp / 256) % 256) as Octet;
      data[at+2] := ((hp / 65536) % 256) as Octet;
      data[at+3] := (hp / 16777216) as Octet;
    }

    // Only standalone remote behavior commands and known control pairs
    // are eligible. Movement batches already serialize at the writer.
    static method PeerValidation(data: array<Octet>, size: Signed, component: Small, hp: Wire)
      requires data.Length == size as int
      modifies data
      ensures forall i :: 0 <= i < data.Length && i < 5 ==> data[i] == old(data[i])
      ensures 0 <= data.Length < 9 ==> data[..] == old(data[..])
    {
      if size < 9 || data[0 as Signed] != 0x35 || data[1 as Signed] != (component % 256) as Octet ||
         data[2 as Signed] != (component / 256) as Octet || data[size-5] != 2 {
        return;
      }
      var op := data[3 as Signed];
      if op == 0x64 && (size == 20 || size == 23) {
        if data[5 as Signed] != 2 || data[10 as Signed] != 0x35 || data[11 as Signed] != data[1 as Signed] || data[12 as Signed] != data[2 as Signed] ||
           data[13 as Signed] != (if size == 20 then 0x64 else 0x04) {
          return;
        }
        PutHP(data,6,hp);
      } else if !((op == 0x05 && size == 9) ||
                   ((op == 0x64 || op == 0x03) && size == 10) ||
                   (op == 0x04 && ((size == 12 && data[4 as Signed] == 0x52) ||
                      (size == 14 && data[4 as Signed] == 0x50) || (size == 24 && data[4 as Signed] == 0x51))) ||
                   (op == 0x01 && ((size == 13 && data[5 as Signed] == 0x52) ||
                      (size == 15 && data[5 as Signed] == 0x50) || (size == 25 && data[5 as Signed] == 0x51)))) {
        return;
      }
      PutHP(data,size-4,hp);
    }

    // Direct commands start at byte four. Pending commands insert a behavior
    // generation before the same payload. Self-casts carry their slot second.
    static method ReadPlayerAction(data: array<Octet>, size: Signed)
      returns (id: Small, direct: bool, generation: Octet, op: Octet,
               session: Octet, target: Small, accepted: bool)
      requires data.Length == size as int
      ensures accepted ==> size >= 7 && data[0 as Signed] == 0x35 && (data[3 as Signed] == 4 || data[3 as Signed] == 1)
      ensures accepted ==> id as int == data[1 as Signed] as int + (data[2 as Signed] as int) * 256
      ensures accepted ==> direct == (data[3 as Signed] == 4)
      ensures accepted && !direct ==> generation == data[4 as Signed]
      ensures accepted ==> op == data[if direct then 4 else 5]
      ensures accepted ==> op == 0x50 || op == 0x51 || op == 0x52 || (direct && op == 0x11)
      ensures accepted && op == 0x52 ==> size >= (if direct then 7 else 8)
      ensures accepted && op == 0x50 ==> size >= (if direct then 9 else 10)
      ensures accepted && op == 0x51 ==> size >= (if direct then 19 else 20)
      ensures accepted && op == 0x52 ==> session == data[if direct then 6 else 7]
      ensures accepted && op == 0x50 ==> (target as int ==
        data[if direct then 7 else 8] as int + data[if direct then 8 else 9] as int * 256)
      ensures op != 0x50 ==> target == 0
    {
      id, direct, generation, op, session, target, accepted := 0, false, 0, 0, 0, 0, false;
      if size < 7 || data[0 as Signed] != 0x35 || (data[3 as Signed] != 4 && data[3 as Signed] != 1) { return; }
      id := data[1 as Signed] as Small + (data[2 as Signed] as Small) * 256;
      direct := data[3 as Signed] == 4;
      if !direct { generation := data[4 as Signed]; }
      var at: Signed := if direct then 4 else 5;
      op := data[at];
      if op == 0x50 && size >= at + 5 {
        session := data[at + 1];
        target := data[at + 3] as Small + (data[at + 4] as Small) * 256;
        accepted := true;
      } else if op == 0x51 && size >= at + 15 {
        session, accepted := data[at + 1], true;
      } else if op == 0x52 && size >= at + 3 {
        session, accepted := data[at + 2], true;
      } else if direct && op == 0x11 && size >= 19 {
        accepted := true;
      }
    }

    static method Spawn(w: Sink, x: Signed, y: Signed, z: Signed, phase: Octet, count: Octet)
      modifies w
      ensures w.size == old(w.size) + 18
    {
      w.WriteUInt16(0x04);
      w.WriteInt32(x);
      w.WriteInt32(y);
      w.WriteInt32(z);
      w.WriteUInt16(0);
      w.WriteByte(phase);
      w.WriteByte(count);
    }

    static method Wander(w: Sink, distance: Signed, current: bool, state: Octet, timer: Small, moves: bool)
      modifies w
      ensures w.size == old(w.size) + (if current then 8 else 4)
    {
      w.WriteUInt16(0x15);
      w.WriteUInt16(if distance < 0 then 0 else if distance > 65535 then 65535 else distance as Small);
      if current {
        w.WriteByte(state);
        w.WriteUInt16(timer);
        w.WriteByte(if moves then 1 else 0);
      }
    }

    static method MoveTo(w: Sink, x: Signed, y: Signed, current: bool, moving: bool)
      modifies w
      ensures w.size == old(w.size) + (if current then 11 else 10)
    {
      w.WriteUInt16(1);
      w.WriteInt32(x);
      w.WriteInt32(y);
      if current {
        w.WriteByte(if moving then 1 else 100);
      }
    }

    // Pending actions carry action data only. Replaying a transition into
    // state 5 on an active weapon would schedule a second use.
    static method Attack(w: Sink, target: Small, current: bool, entering: bool)
      modifies w
      ensures w.size == old(w.size) + (if !current then 4 else if entering then 9 else 7)
    {
      w.WriteUInt16(0x00F0);
      w.WriteUInt16(target);
      if current {
        if entering {
          w.WriteByte(0x0D);
          w.WriteUInt16(0);
        } else {
          w.WriteByte(0x04);
        }
        w.WriteUInt16(5);
      }
    }

    static method Track(w: Sink, target: Small, search: bool)
      modifies w
      ensures w.size == old(w.size) + 4
    {
      w.WriteUInt16(if search then 0x0D else 0x16);
      w.WriteUInt16(target);
    }

    static method Search(w: Sink, steps: Signed, heading: Signed, x: Signed, y: Signed,
                         score: Signed, near: Signed, far: Signed, retreatMin: Signed, retreatMax: Signed)
      modifies w
      ensures w.size == old(w.size) + 33
    {
      w.WriteByte(if steps < 0 then 0 else if steps > 255 then 255 else steps as Octet);
      w.WriteInt32(heading);
      w.WriteInt32(x);
      w.WriteInt32(y);
      w.WriteInt32(score);
      w.WriteInt32(near);
      w.WriteInt32(far);
      w.WriteInt32(retreatMin);
      w.WriteInt32(retreatMax);
    }

    static method Weapon(w: Sink, ranged: bool, cooldown: Signed, now: Wire, animation: Octet,
                         remaining: Wire, speed: Signed, target: Small)
      requires remaining <= 65535
      requires remaining != 0 ==> target != 0 && 1 <= speed <= 65535
      modifies w
      ensures w.size == old(w.size) + (if ranged then 4 else 5) + (if remaining == 0 then 0 else 16)
    {
      w.WriteUInt16(HealthWire.FramesLeft(cooldown,now,false) as Small);
      if !ranged { w.WriteByte(animation); }
      w.WriteUInt16(remaining as Small);
      if remaining != 0 {
        w.WriteUInt16(speed as Small);
        w.WriteUInt16(target);
        // A unit target uses the watcher, not a position aim.
        w.WriteInt32(0);
        w.WriteInt32(0);
        w.WriteInt32(0);
      }
    }
  }
}
