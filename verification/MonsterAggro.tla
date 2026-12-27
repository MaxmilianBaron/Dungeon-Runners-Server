--------------------------- MODULE MonsterAggro ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES alive, mode, wait, illegal
vars == <<alive, mode, wait, illegal>>
Init == /\ alive=TRUE /\ mode="fight" /\ wait=0 /\ illegal=FALSE

Death == /\ alive /\ alive'=FALSE /\ mode'="idle" /\ wait'=0 /\ UNCHANGED illegal
Poison == /\ ~alive /\ mode="idle" /\ mode'="watch" /\ wait'=2 /\ UNCHANGED <<alive,illegal>>
Scan == /\ wait>0 /\ wait'=wait-1 /\ mode'=IF wait=1 THEN "idle" ELSE "watch"
        /\ UNCHANGED <<alive,illegal>>
Attack == /\ mode="fight" /\ illegal'=~alive /\ UNCHANGED <<alive,mode,wait>>
Respawn == /\ ~alive /\ alive'=TRUE /\ mode'="fight" /\ wait'=0 /\ UNCHANGED illegal
Next == Death \/ Poison \/ Scan \/ Attack \/ Respawn

Safety == ~illegal /\ (mode="fight" => alive) /\ (mode="watch" <=> wait>0)
=============================================================================
