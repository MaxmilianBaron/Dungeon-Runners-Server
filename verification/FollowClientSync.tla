------------------------- MODULE FollowClientSync -------------------------
EXTENDS Naturals
CONSTANT Limit
VARIABLES epoch, session, mode, action, pending, applied
vars == <<epoch, session, mode, action, pending, applied>>

\* Start near the byte boundary. Limit bounds the lifetime of a delayed packet.
Label(g) == (254 + g) % 256
Init == /\ epoch = 0 /\ session = Label(0) /\ mode = "follow"
        /\ action = 0 /\ pending = {} /\ applied = {}

\* At most one sample per logical generation. New and delayed packets may
\* coexist, and the same packet may be delivered more than once.
Send ==
    /\ mode = "follow"
    /\ pending' = pending \cup {epoch}
    /\ UNCHANGED <<epoch, session, mode, action, applied>>

Deliver(g) ==
    /\ g \in pending
    /\ IF mode = "follow" /\ Label(g) = session THEN
           /\ applied' = applied \cup {<<g, epoch>>}
           /\ UNCHANGED <<epoch, session, mode, action, pending>>
       ELSE UNCHANGED vars

Stun ==
    /\ mode = "follow" /\ action < Limit
    /\ mode' = "stunned" /\ action' = action + 1
    /\ UNCHANGED <<epoch, session, pending, applied>>

Knockback ==
    /\ mode # "pushed" /\ epoch < Limit /\ action < Limit
    /\ mode' = "pushed" /\ action' = action + 1
    /\ epoch' = epoch + 1 /\ session' = (session + 1) % 256
    /\ UNCHANGED <<pending, applied>>

Recover ==
    /\ mode # "follow" /\ mode' = "follow"
    /\ UNCHANGED <<epoch, session, action, pending, applied>>

Next == Send \/ Stun \/ Knockback \/ Recover \/ (\E g \in pending : Deliver(g))

OwnerCanResume == session = Label(epoch)
NoStaleInput == \A p \in applied : p[1] = p[2]
InterruptOrder == epoch <= action /\ action <= Limit
StunPreservesMovement == [][Stun => UNCHANGED <<session, pending>>]_vars
=============================================================================
