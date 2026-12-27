--------------------------- MODULE PartyReplication ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES epoch, online, tick, pending, applied
vars == <<epoch, online, tick, pending, applied>>
Init == /\ epoch=0 /\ online=TRUE /\ tick=0 /\ pending={} /\ applied=0

Advance == /\ tick<3 /\ tick'=tick+1
           /\ pending'=IF online THEN pending \cup {<<epoch,tick'>>} ELSE pending
           /\ UNCHANGED <<epoch,online,applied>>
Disconnect == /\ online /\ epoch=0 /\ online'=FALSE /\ epoch'=1 /\ applied'=0
              /\ UNCHANGED <<tick,pending>>
Join == /\ ~online /\ online'=TRUE /\ UNCHANGED <<epoch,tick,applied,pending>>
Receive(m) == /\ m \in pending
              /\ applied'=IF online /\ m[1]=epoch /\ m[2]>applied THEN m[2] ELSE applied
              /\ UNCHANGED <<epoch,online,tick,pending>>
Next == Advance \/ Disconnect \/ Join \/ (\E m \in pending:Receive(m)) \/ (tick=3 /\ UNCHANGED vars)

Safety == applied<=tick /\ (applied#0 => (online /\ <<epoch,applied>> \in pending)) /\ (tick<3 => ENABLED Advance)
=============================================================================
