using System.Linq;
using System;
using DungeonRunners.Engine;
using DungeonRunners.Networking;
using DungeonRunners.Core;

namespace DungeonRunners.Combat;

public partial class CombatRuntime
{
    public MersenneTwister GetRoomRngForPlayerEntity(uint playerEntityId)
    {
        string instanceKey = GetPlayerInstanceKey(playerEntityId);
        if (string.IsNullOrWhiteSpace(instanceKey) || instanceKey == RoomRuntime.DefaultInstanceKey)
        {
            RuntimeEvidence.LogFallbackHit(
                "rng-instance",
                "player-missing-instance",
                $"player={playerEntityId}",
                64);
            Debug.LogError($"[RNG-INSTANCE] source=GetRoomRngForPlayerEntity reason=player-missing-instance player={playerEntityId} rng=null");
            return null;
        }
        return GetRoomRngForInstance(instanceKey);
    }

    public uint GetRoomSeedForInstance(string instanceKey)
    {
        return TryGetInitializedRoomRuntime(instanceKey, out var runtime) ? runtime.Seed : 0u;
    }

    public int GetRoomRngPosForInstance(string instanceKey)
    {
        return TryGetInitializedRoomRuntime(instanceKey, out var runtime) ? runtime.RngCallsSinceReseed : -1;
    }

    public void InitializeRoomRng(uint seed)
    {
        InitializeRoomRng(_currentRoomRuntimeKey, seed, "legacy-current");
    }

    public void InitializeRoomRng(string instanceKey, uint seed, string source = null)
    {
        string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
        _currentRoomRuntimeKey = key;
        RoomRuntime runtime = GetRoomRuntime(key);
        runtime.Initialize(seed, source ?? "InitializeRoomRng");
        Debug.LogError($"[RNG-SEED] room initialize instance='{key}' seed=0x{seed:X8} rngPos=0 monsters={_activeMonsters.Count(m => string.Equals(ResolveMonsterRuntimeKey(m.Value), key, StringComparison.OrdinalIgnoreCase))} players={_players.Count}");
    }

    public void EnsureRoomRng(string instanceKey, uint seed, string source = null)
    {
        string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
        _currentRoomRuntimeKey = key;
        RoomRuntime runtime = GetRoomRuntime(key);
        bool initialized = runtime.EnsureInitialized(seed, source ?? "EnsureRoomRng");
        Debug.LogError($"[RNG-SEED] ensure instance='{key}' seed=0x{seed:X8} initialized={initialized} current=0x{runtime.Seed:X8} rngPos={runtime.RngCallsSinceReseed} source={source ?? "unknown"}");
    }

    public void AdvanceRoomRng(int count, string source)
    {
        CurrentRoomRuntime.Advance(count, source);
    }

    public void AdvanceRoomRng(string instanceKey, int count, string source)
    {
        GetRoomRuntime(instanceKey).Advance(count, source);
    }

    public void ReseedRoomRng(uint seed)
    {
        ReseedRoomRng(_currentRoomRuntimeKey, seed, "legacy-current");
    }

    public void ReseedRoomRng(string instanceKey, uint seed, string source = null)
    {
        string key = RoomRuntime.NormalizeInstanceKey(instanceKey);
        _currentRoomRuntimeKey = key;
        RoomRuntime runtime = GetRoomRuntime(key);
        runtime.Reseed(seed, source ?? "ReseedRoomRng");
        foreach (uint entityId in _entityUpdates)
        {
            if (!_activeMonsters.TryGetValue(entityId, out Monster monster)
                || !string.Equals(ResolveMonsterRuntimeKey(monster), key, StringComparison.OrdinalIgnoreCase))
                continue;
            monster.RngSeed = seed;
            monster.Rng = runtime.RoomRng;
        }
    }
    public void InitializeRandomSeed(uint seed)
    {
        RoomRuntime runtime = CurrentRoomRuntime;
        if (runtime.Initialized)
        {
            if (runtime.Seed != seed)
                Debug.LogError($"[ROOM-RNG] Ignored legacy reseed request instance='{runtime.InstanceKey}' seed=0x{seed:X8} current=0x{runtime.Seed:X8} rngPos={runtime.RngCallsSinceReseed}");
            return;
        }
        InitializeRoomRng(seed);
    }
}
