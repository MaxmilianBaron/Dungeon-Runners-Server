using DungeonRunners.Combat;
using DungeonRunners.Networking;
using Transition = DungeonRunners.Combat.MonsterDeathClock.Event;

internal static class CombatBoundaryTests
{
    internal static void Run()
    {
        VerifyResponses();
        Console.WriteLine("PASS ActionResponseBoundaries");
        VerifyDeath(false, 5);
        VerifyDeath(true, 60);
        Console.WriteLine("PASS MonsterDeathTiming");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static void VerifyResponses()
    {
        byte[] position = [0x35, 3, 4, 1, 2, 0x51, 7, 105, 255, 255, 255, 255, 0, 0, 0, 128, 1, 2, 3, 4];
        static bool Matches(ReadOnlySpan<byte> data) =>
            ActionResponse.MatchesPosition(data, 1027, 2, 7, 105, -1, int.MinValue, 0x04030201);
        Require(Matches(position), "Signed aim coordinates");
        for (int i = 0; i < position.Length; i++)
        {
            Require(!Matches(position.AsSpan(0, i)), $"Truncated position at {i}");
            position[i] ^= 1;
            Require(!Matches(position), $"Mismatched position byte {i}");
            position[i] ^= 1;
        }
        byte[] target = [0x35, 3, 4, 1, 2, 0x50, 7, 105, 1, 2];
        Require(ActionResponse.MatchesTarget(target, 1027, 2, 7, 105, 513), "Target identity");
        Require(!ActionResponse.MatchesTarget(target, 1027, 2, 7, 105, 1), "Target high byte");
        Require(ActionResponse.MatchesCancel([0x35, 3, 4, 3, 9], 1027, 9), "Cancel session");
        Require(ActionResponse.MatchesActivation([0x35, 3, 4, 1, 9, 6, 0, 1, 2], 1027, 513), "Activation");
        Require(ActionResponse.MatchesSelfCast([0x35, 3, 4, 1, 2, 0x52, 7, 105], 1027, 2, 7, 105), "Self cast");
    }

    private static void VerifyDeath(bool respawn, int delay)
    {
        var monster = new Monster
        {
            AutoRespawn = respawn, EntityFlags = respawn ? (byte)0x41 : (byte)1,
            CorpseLingerTicks = 2, RespawnRateTicks = 8
        };
        MonsterDeathClock.Begin(monster);
        for (int i = 1; i < delay; i++)
            Require(!MonsterDeathClock.TryDispatchDeath(monster), $"Early death at {i}");
        Require(MonsterDeathClock.TryDispatchDeath(monster), "Missing death");
        Require(!MonsterDeathClock.TryDispatchDeath(monster), "Repeated death");
        MonsterDeathClock.BeginCorpse(monster);
        void Expect(Transition expected, int ticks)
        {
            for (int i = 1; i < ticks; i++)
                Require(MonsterDeathClock.Advance(monster) == Transition.None, $"Early transition before {expected}");
            Require(MonsterDeathClock.Advance(monster) == expected, $"Expected {expected}");
        }
        Expect(Transition.Fading, 2);
        Expect(respawn ? Transition.WaitingToRespawn : Transition.Remove, 35);
        Require(monster.EntityFlags == 1 && monster.DeathRemoveSent != respawn, "Fade cleanup");
        if (!respawn) return;
        Expect(Transition.CheckSpawn, 8);
        MonsterDeathClock.DeferSpawn(monster);
        Expect(Transition.CheckSpawn, 2);
    }
}
