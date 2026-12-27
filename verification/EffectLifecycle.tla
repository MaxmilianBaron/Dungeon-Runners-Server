--------------------------- MODULE EffectLifecycle ---------------------------
EXTENDS Naturals, FiniteSets
VARIABLES now, expiry, due, pulses, refreshed
vars == <<now, expiry, due, pulses, refreshed>>
Init == /\ now=0 /\ expiry=3 /\ due=2 /\ pulses={} /\ refreshed=FALSE

Refresh == /\ ~refreshed /\ now<expiry /\ refreshed'=TRUE
           /\ expiry'=now+3 /\ UNCHANGED <<now,due,pulses>>
Advance == /\ now<6 /\ now'=now+1
           /\ IF now'=due /\ due<expiry THEN
                  /\ pulses'=pulses \cup {due} /\ due'=due+2
              ELSE UNCHANGED <<due,pulses>>
           /\ UNCHANGED <<expiry,refreshed>>
Next == Refresh \/ Advance \/ (now=6 /\ UNCHANGED vars)

Safety == pulses={t \in 1..now: t%2=0 /\ t<expiry}
=============================================================================
