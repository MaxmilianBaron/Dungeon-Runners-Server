----------------------------- MODULE MatchRevive -----------------------------
EXTENDS Naturals

\* One lethal hit, one request (with duplicates), one possible zone change.
\* A request is scoped to the room address in which death was observed.
\* The owner and observer can receive updates in either order. The
\* authoritative batch must be frozen before either view is generated.
CONSTANTS Views, Choices
VARIABLES room, pending, state, draws, writes, frozen, replica
vars == <<room, pending, state, draws, writes, frozen, replica>>
Dead(r) == [room |-> r, hp |-> 0, control |-> FALSE, point |-> 0]
Live(r, p) == [room |-> r, hp |-> 1, control |-> TRUE, point |-> p]

Init == /\ room = 1 /\ state = Dead(1) /\ pending = 0
        /\ draws = 0 /\ writes = 0 /\ frozen = Dead(0)
        /\ replica = [v \in Views |-> Dead(1)]
Request ==
    /\ state.hp = 0 /\ pending' = room
    /\ UNCHANGED <<room,state,draws,writes,frozen,replica>>
Change ==
    /\ room = 1 /\ room' = 2 /\ state' = Live(2, 0)
    /\ replica' = [v \in Views |-> state']
    /\ UNCHANGED <<pending, draws, writes, frozen>>
Admit ==
    /\ pending # 0 /\ pending' = 0
    /\ IF pending = room /\ state.hp = 0
       THEN /\ \E p \in Choices: state' = Live(room,p)
            /\ frozen' = state'
            /\ draws' = draws + (IF Choices = {1} THEN 0 ELSE 1)
            /\ writes' = writes + 1
       ELSE UNCHANGED <<state,draws,writes,frozen>>
    /\ UNCHANGED <<room,replica>>
Publish(v) ==
    /\ writes = 1 /\ frozen.room = room
    /\ replica' = [replica EXCEPT ![v] = frozen]
    /\ UNCHANGED <<room,pending,state,draws,writes,frozen>>
Next == Request \/ Change \/ Admit \/ (\E v \in Views: Publish(v))
Spec == Init /\ [][Next]_vars /\ WF_vars(Admit)
        /\ (\A v \in Views: WF_vars(Publish(v)))
SingleCommit ==
    /\ writes <= 1 /\ draws = (IF Choices = {1} THEN 0 ELSE writes)
    /\ (writes = 1 => frozen.room = 1 /\ frozen.point \in Choices)
    /\ (room = 2 => state = Live(2,0))
    /\ (pending = room => state = Dead(room))
    /\ \A v \in Views: replica[v].room = room
                      /\ replica[v].control = (replica[v].hp = 1)
                      /\ (replica[v].hp = 1 => replica[v] = state)
Progress == /\ (pending # 0 ~> pending = 0)
            /\ (state.hp = 1 ~> (\A v \in Views: replica[v] = state))
=============================================================================
