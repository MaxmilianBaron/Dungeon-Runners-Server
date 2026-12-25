--------------------------- MODULE CombatSync ---------------------------
EXTENDS Naturals, FiniteSets
CONSTANT MaxHP
VARIABLES epoch, hp, flying, done, loss, healed, deaths, draws, revision
vars == <<epoch,hp,flying,done,loss,healed,deaths,draws,revision>>
Shots == {1,2,3}

Reset(e) ==
    /\ epoch = e /\ hp = MaxHP /\ flying = Shots /\ done = {}
    /\ loss = 0 /\ healed = 0 /\ deaths = 0 /\ draws = 0 /\ revision = 0
Init == Reset(0)

\* Two attackers and a delayed damage tick may arrive in any order.
Impact(e,i) ==
    IF e = epoch /\ i \in flying /\ hp > 0 THEN
      /\ LET d == IF i > hp THEN hp ELSE i IN
         /\ hp' = hp - d /\ loss' = loss + d
      /\ flying' = flying \ {i} /\ done' = done \cup {i}
      /\ deaths' = IF hp' = 0 THEN deaths+1 ELSE deaths
      /\ draws' = draws+1 /\ revision' = revision+1
      /\ UNCHANGED <<epoch,healed>>
    ELSE UNCHANGED vars

Interrupt(i) ==
    /\ i \in flying /\ flying' = flying \ {i}
    /\ UNCHANGED <<epoch,hp,done,loss,healed,deaths,draws,revision>>

Heal ==
    /\ hp > 0 /\ hp < MaxHP /\ healed < 2
    /\ hp' = hp+1 /\ healed' = healed+1 /\ revision' = revision+1
    /\ UNCHANGED <<epoch,flying,done,loss,deaths,draws>>

Next == (\E e \in 0..epoch, i \in Shots : Impact(e,i))
        \/ (\E i \in Shots : Interrupt(i)) \/ Heal
        \/ (hp = 0 /\ epoch = 0 /\ epoch' = 1 /\ hp' = MaxHP /\ flying' = Shots /\ done' = {} /\ loss' = 0 /\ healed' = 0 /\ deaths' = 0 /\ draws' = 0 /\ revision' = 0)

Conservation == hp \in 0..MaxHP /\ hp+loss = MaxHP+healed
ExactlyOnce == draws = Cardinality(done) /\ flying \intersect done = {}
Revisions == revision = draws+healed
DeathOnce == deaths = (IF hp = 0 THEN 1 ELSE 0)
DeadStable == [][hp = 0 /\ epoch' = epoch => hp' = 0]_vars
PriorLifeIgnored == [][\A i \in Shots : (epoch = 1 /\ Impact(0,i)) => UNCHANGED vars]_vars
=============================================================================
