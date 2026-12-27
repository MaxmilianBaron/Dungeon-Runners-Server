--------------------------- MODULE DungeonInstance ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES epoch, first, level, work, committed
vars == <<epoch, first, level, work, committed>>
Init == /\ epoch=0 /\ first=0 /\ level=0 /\ work={} /\ committed={}

Clamp(l) == IF l<3 THEN 3 ELSE IF l>20 THEN 20 ELSE l
Enter(l) == /\ first'=IF first=0 THEN l ELSE first
            /\ level'=IF level=0 THEN Clamp(l) ELSE level
            /\ work'=work \cup {<<epoch,level'>>} /\ UNCHANGED <<epoch,committed>>
Complete(w) == /\ w \in work
               /\ committed'=IF w[1]=epoch /\ w[2]=level THEN {w} ELSE committed
               /\ UNCHANGED <<epoch,level,first,work>>
Reset == /\ epoch=0 /\ epoch'=1 /\ first'=0 /\ level'=0 /\ committed'={} /\ UNCHANGED work
Next == Reset \/ (\E l \in {1,8,100}:Enter(l)) \/ (\E w \in work:Complete(w))

Safety == (first=0 => level=0) /\ (first#0 => level=Clamp(first)) /\ committed \subseteq {<<epoch,level>>}
=============================================================================
