--------------------------- MODULE InventoryTransaction ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES gold, items, receipts
vars == <<gold, items, receipts>>
Init == /\ gold=6 /\ items={} /\ receipts={}

Buy(i) == IF <<i,0>> \notin receipts /\ gold>=3 THEN
              /\ items'=items \cup {i} /\ gold'=gold-3 /\ receipts'=receipts \cup {<<i,0>>}
          ELSE UNCHANGED vars
Sell(i,channel) == IF i \in items THEN
              /\ items'=items \ {i} /\ gold'=gold+channel /\ receipts'=receipts \cup {<<i,channel>>}
          ELSE UNCHANGED vars
Count(c) == Cardinality({r \in receipts: r[2]=c})
Next == \E i \in {1,2}: Buy(i) \/ (\E c \in {1,2}: Sell(i,c))

Safety == gold=6-3*Count(0)+Count(1)+2*Count(2) /\ gold>=0 /\ Cardinality(items)+Count(1)+Count(2)=Count(0)
=============================================================================
