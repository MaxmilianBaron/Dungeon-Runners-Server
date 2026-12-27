--------------------------- MODULE QuestProgress ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES credited, progress, rewards, turnedIn
vars == <<credited, progress, rewards, turnedIn>>
Init == /\ credited={} /\ progress=0 /\ rewards=0 /\ turnedIn=FALSE

Credit(k) == IF k \notin credited /\ ~turnedIn THEN
                  /\ credited'=credited \cup {k} /\ progress'=progress+1 /\ UNCHANGED <<rewards,turnedIn>>
             ELSE UNCHANGED vars
TurnIn == IF progress=2 /\ ~turnedIn THEN
              /\ rewards'=rewards+1 /\ turnedIn'=TRUE /\ UNCHANGED <<credited,progress>>
          ELSE UNCHANGED vars
Next == TurnIn \/ (\E k \in {1,2}: Credit(k))

Safety == progress=Cardinality(credited) /\ rewards \in 0..1 /\ (rewards=1 <=> turnedIn) /\ (turnedIn => progress=2)
=============================================================================
