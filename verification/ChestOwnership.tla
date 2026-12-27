--------------------------- MODULE ChestOwnership ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES owner, level, grants, requests
vars == <<owner, level, grants, requests>>
Init == /\ owner=0 /\ level=0 /\ grants=0 /\ requests={}

Open(p) == /\ requests'=requests \cup {p} /\ UNCHANGED <<owner,level,grants>>
Grant(p) == /\ p \in requests
            /\ IF owner=0 THEN /\ owner'=p /\ level'=p*4 /\ grants'=grants+1
               ELSE UNCHANGED <<owner,level,grants>>
            /\ UNCHANGED requests
Next == (\E p \in {1,2}: Open(p)) \/ (\E p \in requests: Grant(p))

Safety == grants \in 0..1 /\ (owner=0 <=> grants=0) /\ level=owner*4 /\ (owner#0 => owner \in requests)
=============================================================================
