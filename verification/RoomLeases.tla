----------------------------- MODULE RoomLeases -----------------------------
EXTENDS Naturals, FiniteSets

\* Each ID stands for a batch of wire IDs owned by one room. Joining
\* includes a pending connection, before its first avatar is published.
CONSTANTS Members, PartyRooms, Solo, Retention
Rooms == PartyRooms \cup {Solo}
VARIABLES active, allocated, idle
vars == <<active, allocated, idle>>
Used(r) == {m \in Members: active[m] = r}
Init ==
    /\ active = [p \in Members |-> 0]
    /\ allocated = {}
    /\ idle = 0

Enter(p, r) ==
    /\ active[p] = 0
    /\ r # Solo \/ Used(r) = {}
    /\ active' = [active EXCEPT ![p] = r]
    /\ allocated' = allocated \cup {r}
    /\ idle' = IF r = Solo THEN 0 ELSE idle

Leave(p) ==
    LET room == active[p] IN
    /\ room # 0
    /\ active' = [active EXCEPT ![p] = 0]
    /\ allocated' = IF room # Solo /\ Used(room) = {p}
                    THEN allocated \ {room} ELSE allocated
    /\ idle' = IF room = Solo THEN 0 ELSE idle

Tick ==
    /\ idle' = IF Solo \in allocated /\ Used(Solo) = {} /\ idle <= Retention
               THEN idle + 1 ELSE idle
    /\ UNCHANGED <<active,allocated>>

Sweep ==
    /\ allocated' = IF idle > Retention /\ Used(Solo) = {}
                    THEN allocated \ {Solo} ELSE allocated
    /\ idle' = IF Solo \in allocated' THEN idle ELSE 0
    /\ UNCHANGED active

Next == Tick \/ Sweep \/ (\E p \in Members: Leave(p) \/ (\E r \in Rooms: Enter(p,r)))
Spec == Init /\ [][Next]_vars /\ WF_vars(Sweep)
Ownership ==
    /\ allocated \subseteq Rooms
    /\ (\A r \in Rooms: Used(r) # {} => r \in allocated)
    /\ (\A r \in PartyRooms: (r \in allocated) <=> (Used(r) # {}))
    /\ Cardinality(allocated) <= Cardinality(Members) + 1
    /\ (idle > 0 => Solo \in allocated /\ Used(Solo) = {})
KeepSolo == (Solo \in allocated /\ idle <= Retention) => (Solo \in allocated')
Retained == [][KeepSolo]_vars
Reusable == (idle > Retention) ~> (Solo \notin allocated \/ Used(Solo) # {})
=============================================================================
