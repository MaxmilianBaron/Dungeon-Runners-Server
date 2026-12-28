----------------------------- MODULE PeerAction ------------------------------
EXTENDS Naturals, FiniteSets

\* A peer state belongs to one source and one viewer. Two independent
\* rooms share a simulation tick. Each stop can be scheduled in advance
\* or delivered directly by the owner at the same tick.
CONSTANTS Rooms, Viewers
Peers == Rooms \X Viewers
VARIABLES due, seen, queued, sent, promoted, retry, phase
vars == <<due, seen, queued, sent, promoted, retry, phase>>

Init ==
    /\ due \in SUBSET Peers
    /\ phase = "actions"
    /\ seen = {} /\ queued = {} /\ sent = {} /\ promoted = {} /\ retry = {}

Terminate(p) ==
    /\ phase = "actions" /\ p \in due
    /\ due' = due \ {p}
    /\ seen' = seen \cup {p}
    /\ UNCHANGED <<sent, phase>>
    /\ \/ /\ queued' = queued \cup {p}
          /\ UNCHANGED <<promoted, retry>>
       \/ /\ promoted' = promoted \cup {p}
          /\ UNCHANGED <<queued, retry>>
       \/ /\ retry' = retry \cup {p}
          /\ UNCHANGED <<queued, promoted>>

\* Delivery only occurs after all rooms finish this tick. Waiting for
\* delivery while still selecting the same due peer cannot make progress.
Finish ==
    /\ phase = "actions" /\ due = {}
    /\ phase' = "flush"
    /\ UNCHANGED <<due, seen, queued, sent, promoted, retry>>

Send(p) ==
    /\ phase = "flush" /\ p \in queued
    /\ queued' = queued \ {p} /\ sent' = sent \cup {p}
    /\ UNCHANGED <<due, seen, promoted, retry, phase>>

Advance ==
    /\ phase = "flush" /\ queued = {}
    /\ phase' = "next"
    /\ UNCHANGED <<due, seen, queued, sent, promoted, retry>>

Step == (\E p \in due: Terminate(p)) \/ Finish \/ (\E p \in queued: Send(p)) \/ Advance
Next == Step \/ (phase = "next" /\ UNCHANGED vars)
Spec == Init /\ [][Next]_vars /\ WF_vars(Step)
SingleOutcome ==
    /\ due \cap seen = {}
    /\ seen = queued \cup sent \cup promoted \cup retry
    /\ Cardinality(seen) = Cardinality(queued) + Cardinality(sent)
                             + Cardinality(promoted) + Cardinality(retry)
    /\ phase = "next" => (due = {} /\ queued = {})
Progress == <>(phase = "next")
=============================================================================
