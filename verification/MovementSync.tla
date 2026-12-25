-------------------------- MODULE MovementSync --------------------------
EXTENDS Naturals
CONSTANT Limit
VARIABLES room, session, target, pos, frontier, steps, active, delivered
vars == <<room, session, target, pos, frontier, steps, active, delivered>>

Reset(r) ==
    /\ room = r /\ session = 0 /\ target = 0 /\ pos = 0
    /\ frontier = 0 /\ steps = 0 /\ active = FALSE /\ delivered = {}
Init == Reset(0)

\* Clicking the same object again replaces its session. The room clock persists.
Select(t) ==
    /\ session < 3 /\ session' = session + 1
    /\ active' = TRUE /\ target' = t
    /\ UNCHANGED <<room, pos, frontier, steps, delivered>>

Cancel ==
    /\ active /\ active' = FALSE
    /\ UNCHANGED <<room, session, target, pos, frontier, steps, delivered>>

Move(r,s,t) ==
    IF active /\ r = room /\ s = session /\ t > frontier THEN
        /\ frontier' = t
        /\ pos' = IF pos < target THEN pos+1 ELSE IF pos > target THEN pos-1 ELSE pos
        /\ steps' = IF pos = target THEN steps ELSE steps+1
        /\ UNCHANGED <<room, session, target, active, delivered>>
    ELSE UNCHANGED vars

Activate(r,s) ==
    IF active /\ r = room /\ s = session /\ pos = target THEN
        /\ delivered' = delivered \cup {s} /\ active' = FALSE
        /\ UNCHANGED <<room, session, target, pos, frontier, steps>>
    ELSE UNCHANGED vars

Next == (\E t \in 0..2 : Select(t)) \/ Cancel \/ (room = 0 /\ room' = 1 /\ session' = 0 /\ target' = 0 /\ pos' = 0 /\ frontier' = 0 /\ steps' = 0 /\ active' = FALSE /\ delivered' = {})
        \/ (\E r \in 0..room, s \in 1..session :
            Activate(r,s) \/ (\E t \in 1..Limit : Move(r,s,t)))

Bounded == steps <= frontier /\ frontier <= Limit /\ pos \in 0..2
SingleActivation == delivered \subseteq 1..session /\ (active => session \notin delivered)
Monotone == [][room' = room => (frontier' >= frontier /\ delivered \subseteq delivered')]_vars
StaleIgnored == [][\A r \in 0..room, s \in 1..session :
    (r # room \/ s # session) =>
      ((Activate(r,s) \/ (\E t \in 1..Limit : Move(r,s,t))) => UNCHANGED vars)]_vars
=============================================================================
