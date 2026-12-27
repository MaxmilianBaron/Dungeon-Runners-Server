--------------------------- MODULE ProjectileSync ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES epoch, pending, spent, hits, alive
vars == <<epoch, pending, spent, hits, alive>>
Init == /\ epoch=0 /\ pending={} /\ spent={} /\ hits=0 /\ alive=TRUE

Launch == /\ alive /\ epoch \notin spent
          /\ pending'=pending \cup {epoch} /\ UNCHANGED <<epoch,spent,hits,alive>>
Impact(e) == /\ e \in pending
             /\ IF alive /\ e=epoch /\ e \notin spent THEN
                    /\ hits'=hits+1 /\ spent'=spent \cup {e} /\ alive'=FALSE
                ELSE UNCHANGED <<hits,spent,alive>>
             /\ UNCHANGED <<pending,epoch>>
Leave == /\ epoch=0 /\ epoch'=1 /\ alive'=TRUE /\ UNCHANGED <<spent,hits,pending>>
Next == Launch \/ Leave \/ (\E e \in pending: Impact(e))

Safety == hits=Cardinality(spent) /\ (alive <=> epoch \notin spent)
=============================================================================
