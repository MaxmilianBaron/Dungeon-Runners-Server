namespace DungeonRunners.Combat;

internal static class MonsterDeathClock
{
    internal enum Event { None, Fading, Remove, WaitingToRespawn, CheckSpawn }

    private const byte Spawn = 3, Waiting = 6, Corpse = 7, Dying = 8, Fade = 9;
    private const ushort FadeTicks = 35;

    internal static void Begin(Monster monster)
    {
        monster.DeathLifecycleActive = true;
        monster.DeathRemoveSent = false;
        monster.StockUnitState = Dying;
        monster.OnDeadTicksRemaining = (byte)((monster.EntityFlags & 0x40) != 0 ? 60 : 5);
        monster.OnDeadDispatched = false;
        monster.DeathExperienceDispatched = false;
        monster.StockUnitStateTicksRemaining = 0;
    }

    internal static bool TryDispatchDeath(Monster monster)
    {
        if (monster.OnDeadDispatched || (monster.OnDeadTicksRemaining > 0 && --monster.OnDeadTicksRemaining != 0))
            return false;
        monster.OnDeadDispatched = true;
        return true;
    }

    internal static void BeginCorpse(Monster monster)
    {
        monster.StockUnitState = Corpse;
        monster.StockUnitStateTicksRemaining = monster.CorpseLingerTicks;
    }

    internal static void DeferSpawn(Monster monster)
    {
        monster.StockUnitState = Waiting;
        monster.StockUnitStateTicksRemaining = (ushort)(monster.RespawnRateTicks >> 2);
    }

    internal static Event Advance(Monster monster)
    {
        if (monster.StockUnitState == Spawn)
            return Event.CheckSpawn;
        if (monster.StockUnitState is not (Corpse or Fade or Waiting))
            return Event.None;
        if (monster.StockUnitStateTicksRemaining > 0 && --monster.StockUnitStateTicksRemaining != 0)
            return Event.None;

        switch (monster.StockUnitState)
        {
            case Corpse:
                monster.StockUnitState = Fade;
                monster.UnitFlags |= 0x1000;
                monster.StockUnitStateTicksRemaining = FadeTicks;
                return Event.Fading;
            case Fade:
                monster.EntityFlags &= 0xBF;
                if (!monster.AutoRespawn)
                {
                    monster.DeathRemoveSent = true;
                    return Event.Remove;
                }
                monster.StockUnitState = Waiting;
                monster.StockUnitStateTicksRemaining = monster.RespawnRateTicks;
                return Event.WaitingToRespawn;
            case Waiting:
                monster.StockUnitState = Spawn;
                return Event.CheckSpawn;
            default:
                return Event.None;
        }
    }
}
