----------------------------- MODULE PeerHealth -----------------------------
EXTENDS Integers, Sequences
\* The queue stores commands, not the validation cut. A movement record
\* limit can postpone a control pair while damage or regeneration advances.
CONSTANTS MaxHP, Steps, Limit, Restamp
VARIABLES hp, tick, queue, sent, delivered, seen
vars == <<hp, tick, queue, sent, delivered, seen>>

Init ==
    /\ hp \in 0..MaxHP /\ tick = 0
    /\ queue = <<>> /\ sent = 0 /\ delivered = <<>> /\ seen = <<>>

Enqueue(kind) ==
    /\ sent < Limit
    /\ queue' = Append(queue, [id |-> sent+1, action |-> kind, captured |-> hp])
    /\ sent' = sent + 1
    /\ UNCHANGED <<hp,tick,delivered,seen>>

Simulate(next) ==
    /\ tick < Steps
    /\ hp' = next /\ tick' = tick + 1
    /\ UNCHANGED <<queue,sent,delivered,seen>>

Write ==
    /\ queue # <<>>
    /\ LET cmd == Head(queue)
           sample == IF Restamp THEN hp ELSE cmd.captured
           footer == IF cmd.action = "reset" THEN <<sample,sample>> ELSE <<sample>>
       IN /\ delivered' = Append(delivered, [id |-> cmd.id, footer |-> footer])
          /\ seen' = Append(seen,hp)
    /\ queue' = Tail(queue)
    /\ UNCHANGED <<hp,tick,sent>>

Next == (\E kind \in {"stop","cast","reset"}: Enqueue(kind))
        \/ (\E next \in 0..MaxHP: Simulate(next))
        \/ Write
        \/ (tick = Steps /\ sent = Limit /\ queue = <<>> /\ UNCHANGED vars)

Ordered == sent = Len(queue)+Len(delivered) /\ Len(delivered)=Len(seen)
           /\ \A i \in DOMAIN delivered: delivered[i].id = i
Current == \A i \in DOMAIN delivered: \A j \in DOMAIN delivered[i].footer:
                  delivered[i].footer[j] = seen[i]
=============================================================================
