--------------------------- MODULE HealthSync ---------------------------
EXTENDS Naturals
CONSTANTS MaxHP, LastTick
VARIABLES frontier, elapsed, hp, visible, before, applied, pending, sameRevision, deaths, epoch

vars == <<frontier, elapsed, hp, visible, before, applied, pending, sameRevision, deaths, epoch>>

Init ==
    /\ frontier = 0 /\ elapsed = 0 /\ epoch = 0
    /\ hp = MaxHP /\ visible = MaxHP /\ applied = MaxHP
    /\ pending = FALSE /\ deaths = 0 /\ before = MaxHP /\ sameRevision = FALSE

\* A direct hit precedes the owner's entity update. A second hit or a heal
\* invalidates the historical value. A lethal hit is visible immediately.
Hit(d) ==
    /\ hp > 0 /\ pending = FALSE
    /\ hp' = IF d >= hp THEN 0 ELSE hp - d
    /\ visible' = IF hp' = 0 THEN 0 ELSE hp
    /\ before' = hp /\ applied' = hp' /\ pending' = TRUE /\ sameRevision' = TRUE
    /\ deaths' = IF hp' = 0 THEN deaths + 1 ELSE deaths
    /\ UNCHANGED <<frontier, elapsed, epoch>>

OtherDamage ==
    /\ hp > 0 /\ hp' = hp - 1
    /\ visible' = hp' /\ sameRevision' = FALSE
    /\ deaths' = IF hp' = 0 THEN deaths + 1 ELSE deaths
    /\ UNCHANGED <<frontier, elapsed, before, applied, pending, epoch>>

Complete ==
    /\ pending /\ pending' = FALSE /\ visible' = hp
    /\ sameRevision' = FALSE
    /\ UNCHANGED <<frontier, elapsed, hp, before, applied, deaths, epoch>>

\* Reordered, duplicate and skipped samples. One unit of healing per new tick.
Sample(origin, t) ==
    IF origin # epoch THEN UNCHANGED vars
    ELSE /\ frontier' = IF t > frontier THEN t ELSE frontier
         /\ LET dt == IF t > frontier THEN t - frontier ELSE 0 IN
            /\ elapsed' = elapsed + dt
            /\ hp' = IF hp = 0 THEN 0 ELSE IF hp + dt > MaxHP THEN MaxHP ELSE hp + dt
         /\ sameRevision' = (sameRevision /\ hp' = hp)
         /\ visible' = IF hp' = hp THEN visible ELSE hp'
         /\ UNCHANGED <<pending, before, applied, deaths, epoch>>

Respawn ==
    /\ hp = 0 /\ epoch = 0
    /\ epoch' = 1 /\ frontier' = 0 /\ elapsed' = 0 /\ deaths' = 0
    /\ hp' = MaxHP /\ visible' = MaxHP /\ applied' = MaxHP /\ pending' = FALSE
    /\ before' = MaxHP /\ sameRevision' = FALSE

Next == (\E d \in 1..(MaxHP+1) : Hit(d)) \/ OtherDamage \/ Complete
        \/ (\E e \in 0..epoch, t \in 0..LastTick : Sample(e, t)) \/ Respawn

\* The wire retains the old hit until completion. Equality of HP alone
\* cannot distinguish unchanged HP from damage followed by an equal heal.
Packet(owner) == IF owner /\ pending /\ sameRevision /\ hp > 0 /\ hp = applied /\ hp < before
                 THEN before ELSE hp

\* A late pre-respawn clock must not heal or advance the new life.
EpochIsolation == [] [(\A e \in 0..epoch, t \in 0..LastTick :
    (e # epoch /\ Sample(e,t)) => UNCHANGED vars)]_vars
PredictionBounds == hp <= Packet(TRUE) /\ Packet(TRUE) <= MaxHP
Invalidated == (~sameRevision \/ ~pending) => Packet(TRUE) = hp
ClockOnce == elapsed = frontier /\ frontier \in 0..LastTick
HealthBounds == hp \in 0..MaxHP /\ visible \in 0..MaxHP
SingleDeath == deaths = (IF hp = 0 THEN 1 ELSE 0)
Replicas == Packet(TRUE) = visible /\ Packet(FALSE) = hp
NoRevival == hp = 0 => Packet(TRUE) = 0
=============================================================================
