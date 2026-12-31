--------------------------- MODULE SkillSpawn ---------------------------
EXTENDS Naturals, Sequences
CONSTANTS Count, SendOnSpawn
VARIABLES epoch, created, queue, known, started, server, client
vars == <<epoch, created, queue, known, started, server, client>>

\* One existing viewer in a room. Spawns enter the ordered entity stream
\* before the next simulation interval. The first attack can happen later.
Init == /\ epoch = 0 /\ created = 0 /\ queue = <<>> /\ known = {}
        /\ started = 0 /\ server = <<>> /\ client = <<>>

Spawn ==
    /\ created < Count /\ started = 0
    /\ created' = created + 1
    /\ queue' = IF SendOnSpawn THEN Append(queue, <<epoch,created+1>>) ELSE queue
    /\ UNCHANGED <<epoch,known,started,server,client>>

Flush ==
    /\ Len(queue) > 0
    /\ LET record == Head(queue) IN
         known' = IF record[1] = epoch THEN known \cup {record[2]} ELSE known
    /\ queue' = Tail(queue)
    /\ UNCHANGED <<epoch,created,started,server,client>>

FirstDraw ==
    /\ created = Count /\ queue = <<>> /\ started < Count
    /\ started' = started + 1
    /\ server' = Append(server, <<epoch,started+1>>)
    /\ client' = IF started+1 \in known THEN Append(client, <<epoch,started+1>>) ELSE client
    /\ UNCHANGED <<epoch,created,queue,known>>

Leave ==
    /\ epoch = 0 /\ epoch' = 1
    /\ created' = 0 /\ started' = 0 /\ known' = {}
    /\ UNCHANGED <<queue,server,client>>

Next == Spawn \/ Flush \/ FirstDraw \/ Leave \/ (started = Count /\ UNCHANGED vars)
SameDrawOrder == server = client
CurrentVisit == known \subseteq (1..created)
=========================================================================
