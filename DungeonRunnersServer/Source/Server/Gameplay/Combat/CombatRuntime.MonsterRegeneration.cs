using System;
using System.Collections.Generic;
using DungeonRunners.Engine;
using DungeonRunners.Networking;
using DungeonRunners.Networking.EntitySynchInfo;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Combat.Behavior;
using System.Linq;
using System.IO;
using System.Text;

namespace DungeonRunners.Combat;

public partial class CombatRuntime
{
    private uint PeekRuntimeMonsterHPWire(Monster monster)
    {
        return monster?.CurrentHPWire ?? 0;
    }

    private int ResolveMonsterHealthRegenFactor(Monster monster)
    {
        if (monster == null)
            return 0;
        int unitDescHealthRegenF32 = monster.HasAuthoredHealthRegen ? monster.HealthRegenF32 : 0x100;
        return ComputeUnitDescRegenFactor(unitDescHealthRegenF32, GetRequiredGlobalKnobFixed32("MonsterHealthRegen"));
    }

    private int ResolveMonsterHealthRegenModPct(Monster monster)
    {
        return 0;
    }

    private int ResolveMonsterAdditiveHealthRegen(Monster monster)
    {
        int additive = ResolveMonsterHitPointRegenBonusBase();
        if (monster?.AttributeModifiers == null || monster.AttributeModifiers.Count == 0)
            return additive;
        for (int i = 0; i < monster.AttributeModifiers.Count; i++)
            additive += monster.AttributeModifiers[i].HitPointRegenBonus
                + ResolveMonsterModifierAttributeValue(monster.AttributeModifiers[i], "HIT_POINT_REGEN_BONUS");
        return additive;
    }

    private int ResolveMonsterHitPointRegenBonusBase()
    {
        return 0;
    }

    private int ResolveMonsterManaPointRegenBonusBase()
    {
        return 0;
    }

    internal static int ComputeUnitRegenDeltaWire(uint maxHPWire, int baseRegen, int regenModPct, int additiveRegen, bool cooldownActive)
    {
        if (maxHPWire == 0) return 0;
        long regen;
        long bonus = additiveRegen;
        if (cooldownActive)
        {
            if (bonus == 0) return 0;
            regen = bonus;
        }
        else
        {
            regen = (((long)regenModPct + CLIENT_PERCENT_SCALE) * baseRegen) / CLIENT_PERCENT_SCALE + bonus;
        }

        long delta = (regen * maxHPWire) / CLIENT_UNIT_REGEN_DIVISOR;
        if (!cooldownActive)
            delta += 1;
        if (delta > int.MaxValue) return int.MaxValue;
        if (delta < int.MinValue) return int.MinValue;
        return (int)delta;
    }

    internal static uint ApplyUnitHPShiftWire(uint hpWire, uint maxHPWire, int deltaWire)
    {
        long shifted = (long)hpWire + deltaWire;
        if (shifted <= 0) return 0;
        if (shifted >= maxHPWire) return maxHPWire;
        return (uint)shifted;
    }

    private int ComputeMonsterHealthRegenDeltaWire(Monster monster, bool cooldownActive)
    {
        if (monster == null) return 0;
        return ComputeUnitRegenDeltaWire(
            monster.MaxHPWire,
            ResolveMonsterHealthRegenFactor(monster),
            ResolveMonsterHealthRegenModPct(monster),
            ResolveMonsterAdditiveHealthRegen(monster),
            cooldownActive);
    }

    private void ResetMonsterHPRegenClock(Monster monster, uint tick)
    {
        if (monster == null) return;
        _monsterHPRegenLastTick[monster.EntityId] = tick;
    }

    private int ResolveMonsterManaRegenFactor(Monster monster)
    {
        if (monster == null)
            return 0;
        int unitDescManaRegenF32 = monster.HasAuthoredManaRegen ? monster.ManaRegenF32 : 0x100;
        return ComputeUnitDescRegenFactor(unitDescManaRegenF32, GetRequiredGlobalKnobFixed32("MonsterPowerRegen"));
    }

    private static int ComputeUnitDescRegenFactor(int authoredUnitF32, int authoredGlobalF32)
    {
        if (authoredUnitF32 <= 0 || authoredGlobalF32 <= 0)
            return 0;
        long value = ((long)authoredUnitF32 * authoredGlobalF32) >> 16;
        if (value <= 0) return 0;
        return value > ushort.MaxValue ? ushort.MaxValue : (int)value;
    }

    private int ComputeMonsterManaRegenDeltaWire(Monster monster, bool cooldownActive)
    {
        if (monster == null || monster.MaxManaWire == 0) return 0;
        return ComputeUnitRegenDeltaWire(
            monster.MaxManaWire,
            ResolveMonsterManaRegenFactor(monster),
            0,
            ResolveMonsterManaPointRegenBonusBase(),
            cooldownActive);
    }

    private void ResetMonsterManaRegenClock(Monster monster, uint tick)
    {
        if (monster == null) return;
        _monsterManaRegenLastTick[monster.EntityId] = tick;
    }

    private uint ApplyMonsterHealthRegen(Monster monster, uint tick, string source)
    {
        if (monster == null) return 0;
        uint hp = PeekRuntimeMonsterHPWire(monster);
        if (!monster.IsAlive || hp == 0 || monster.MaxHPWire == 0)
        {
            ResetMonsterHPRegenClock(monster, tick);
            _monsterHPRegenCooldownTicks.Remove(monster.EntityId);
            return hp;
        }
        _monsterHPRegenCooldownTicks.TryGetValue(monster.EntityId, out ushort cooldown);
        if (hp >= monster.MaxHPWire && ResolveMonsterAdditiveHealthRegen(monster) >= 0 && cooldown == 0)
        {
            ResetMonsterHPRegenClock(monster, tick);
            return hp;
        }

        if (!_monsterHPRegenLastTick.TryGetValue(monster.EntityId, out uint lastTick))
            lastTick = tick > 0 ? tick - 1u : 0u;
        int ticks = tick > lastTick ? (int)Math.Min((uint)int.MaxValue, tick - lastTick) : 0;
        if (ticks <= 0) return hp;
        _monsterHPRegenLastTick[monster.EntityId] = tick;

        uint oldHP = hp;
        int regenFactor = ResolveMonsterHealthRegenFactor(monster);
        int regenMod = ResolveMonsterHealthRegenModPct(monster);
        int additiveRegen = ResolveMonsterAdditiveHealthRegen(monster);
        bool diedFromRegen = false;
        for (int tickIndex = 0; tickIndex < ticks && (hp < monster.MaxHPWire || additiveRegen < 0 || cooldown > 0); tickIndex++)
        {
            if (cooldown > 0)
                cooldown--;
            bool cooldownActive = cooldown > 0;
            int regenWire = ComputeMonsterHealthRegenDeltaWire(monster, cooldownActive);
            if (regenWire != 0)
            {
                hp = ApplyUnitHPShiftWire(hp, monster.MaxHPWire, regenWire);
                if (hp == 0)
                {
                    diedFromRegen = true;
                    break;
                }
            }
            additiveRegen = ResolveMonsterAdditiveHealthRegen(monster);
        }
        additiveRegen = ResolveMonsterAdditiveHealthRegen(monster);

        if (cooldown > 0)
            _monsterHPRegenCooldownTicks[monster.EntityId] = cooldown;
        else
            _monsterHPRegenCooldownTicks.Remove(monster.EntityId);

        if (oldHP == hp) return hp;

        if (hp >= monster.MaxHPWire)
        {
            hp = monster.MaxHPWire;
            _monsterRuntimeDamageCommitted.Remove(monster.EntityId);
        }

        monster.CurrentHPWire = hp;
        Debug.LogError($"[MON-REGEN] {monster.Name}#{monster.EntityId} source={source ?? "unknown"} hp={oldHP / 256f:F2}->{hp / 256f:F2}/{monster.MaxHPWire / 256f:F2} ticks={ticks} cooldown={cooldown} base={regenFactor} mod={regenMod} additive={additiveRegen}");
        if (diedFromRegen && monster.IsAlive)
        {
            Debug.LogError($"[MON-REGEN-DEATH] {monster.Name}#{monster.EntityId} curHp wire reached 0 via negative regen source={source ?? "regen"} sourceFunction=Unit::update@0x5093E0->setDead@0x50cb70");
            BeginMonsterDeathLifecycle(monster, "regen-to-zero");
        }
        return hp;
    }

    private void AdvanceMonsterAttributeModifierTick(Monster monster)
    {
        if (monster?.AttributeModifiers == null || monster.AttributeModifiers.Count == 0 || (monster.UnitFlags & 0x800u) != 0)
            return;
        for (int i = monster.AttributeModifiers.Count - 1; i >= 0; i--)
        {
            var mod = monster.AttributeModifiers[i];
            if (mod.Permanent)
                continue;
            if (mod.RemainingTicks > 0 && --mod.RemainingTicks > 0)
                continue;

            monster.AttributeModifiers.RemoveAt(i);
            Debug.LogError($"[MON-ATTRMOD-EXPIRE] entity={monster.EntityId} key={mod.ModifierKey}");
            // A follow-up modifier starts at full duration on the same tick.
            ExecuteExpiredMonsterSelfEffect(monster, mod);
        }
    }

    private static int ResolveMonsterModifierAttributeValue(MonsterAttributeModifier modifier, string attribute)
    {
        if (modifier?.Attributes == null || string.IsNullOrWhiteSpace(attribute))
            return 0;
        string key = attribute.Replace("_", string.Empty).Replace(" ", string.Empty).Trim().ToUpperInvariant();
        return modifier.Attributes.TryGetValue(key, out int value) ? value : 0;
    }

    private bool ApplyMonsterAuthoredAttributeModifier(
        Monster monster,
        string modifierPath,
        IReadOnlyDictionary<string, int> attributes,
        int durationTicks,
        bool removeOnDeath,
        string stackRule,
        uint powerLevel,
        uint sourceEntityId,
        string skillPath,
        string effectPath,
        byte skillLevel = 1, int terminateWhenHitChance = 0, MonsterProcModifierRuntime hitProc = null,
        string removeEffectPath = null)
    {
        if (monster == null || !monster.IsAlive || string.IsNullOrWhiteSpace(modifierPath))
            return false;
        monster.AttributeModifiers ??= new List<MonsterAttributeModifier>();
        string modifierKey = string.Equals(stackRule, "UNIQUEBYSOURCE", StringComparison.OrdinalIgnoreCase)
            ? $"{sourceEntityId}:{modifierPath}"
            : modifierPath;
        bool independentInstances = string.Equals(stackRule, "NONE", StringComparison.OrdinalIgnoreCase) || stackRule == "0";
        int existingIndex = independentInstances ? -1 : monster.AttributeModifiers.FindIndex(modifier =>
            modifier != null && string.Equals(modifier.ModifierKey, modifierKey, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            MonsterAttributeModifier existing = monster.AttributeModifiers[existingIndex];
            uint existingDuration = existing.Permanent ? 0u : (uint)Math.Max(0, existing.RemainingTicks);
            uint incomingDuration = durationTicks <= 0 ? 0u : (uint)durationTicks;
            if (!ShouldAcceptModifierStack(stackRule, powerLevel, incomingDuration, existing.PowerLevel, existingDuration))
            {
                Debug.LogError($"[MON-ATTRMOD] reject target={monster.Name}#{monster.EntityId} modifier={modifierPath} incomingPower={powerLevel} existingPower={existing.PowerLevel} incomingDuration={incomingDuration} existingDuration={existingDuration} stack={stackRule ?? ""} sourceFunction=Modifiers::addModifierLocal@0x00501770");
                return false;
            }
        }
        var canonical = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (attributes != null)
            foreach (KeyValuePair<string, int> attribute in attributes)
            {
                string key = (attribute.Key ?? string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty).Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(key))
                    canonical[key] = attribute.Value;
            }
        var runtime = new MonsterAttributeModifier
        {
            LocalId = unchecked((uint)--monster.ModifierLocalIdGenerator),
            TerminateWhenHitChance = terminateWhenHitChance,
            SkillLevel = skillLevel,
            ModifierKey = modifierKey,
            ModifierPath = modifierPath,
            SkillPath = skillPath,
            EffectPath = effectPath,
            SourceEntityId = sourceEntityId,
            PowerLevel = powerLevel,
            StackRule = stackRule,
            Attributes = canonical,
            RemainingTicks = Math.Max(0, durationTicks),
            Permanent = durationTicks <= 0,
            RemoveOnDeath = removeOnDeath,
            RemoveEffectPath = removeEffectPath,
            HitProc = hitProc?.CreateAttachment()
        };
        if (existingIndex >= 0)
            monster.AttributeModifiers[existingIndex] = runtime;
        else
            monster.AttributeModifiers.Add(runtime);
        Debug.LogError($"[MON-ATTRMOD] {(existingIndex >= 0 ? "replace" : "add")} target={monster.Name}#{monster.EntityId} modifier={modifierPath} attributes={string.Join(",", canonical)} durationTicks={durationTicks} permanent={runtime.Permanent} power={powerLevel} stack={stackRule ?? ""} sourceFunction=SpellModEffect::doEffect@0x00554460 Modifiers::addModifierLocal@0x00501770");
        return true;
    }

    private bool RemoveMonsterAuthoredAttributeModifier(Monster monster, string modifierKey, string source)
    {
        if (monster?.AttributeModifiers == null || string.IsNullOrWhiteSpace(modifierKey))
            return false;
        int removed = monster.AttributeModifiers.RemoveAll(modifier =>
            modifier != null
            && (string.Equals(modifier.ModifierKey, modifierKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(modifier.ModifierPath, modifierKey, StringComparison.OrdinalIgnoreCase)));
        if (removed > 0)
            Debug.LogError($"[MON-ATTRMOD] remove target={monster.Name}#{monster.EntityId} modifier={modifierKey} count={removed} source={source ?? "unknown"} sourceFunction=Modifiers::removeModifierLocal@0x00501B50");
        return removed > 0;
    }

    public void ApplyMonsterRegenBonusModifier(Monster monster, string modifierKey, int hitPointRegenBonus, bool overrideTable, int durationTicks, bool removeOnDeath)
    {
        if (monster == null || !monster.IsAlive || durationTicks <= 0)
            return;
        monster.AttributeModifiers ??= new System.Collections.Generic.List<MonsterAttributeModifier>();
        for (int i = 0; i < monster.AttributeModifiers.Count; i++)
        {
            if (monster.AttributeModifiers[i].ModifierKey == modifierKey)
            {
                monster.AttributeModifiers[i].HitPointRegenBonus = hitPointRegenBonus;
                monster.AttributeModifiers[i].OverrideTable = overrideTable;
                monster.AttributeModifiers[i].RemainingTicks = durationTicks;
                monster.AttributeModifiers[i].Permanent = false;
                monster.AttributeModifiers[i].RemoveOnDeath = removeOnDeath;
                return;
            }
        }
        monster.AttributeModifiers.Add(new MonsterAttributeModifier
        {
            ModifierKey = modifierKey,
            HitPointRegenBonus = hitPointRegenBonus,
            OverrideTable = overrideTable,
            RemainingTicks = durationTicks,
            Permanent = false,
            RemoveOnDeath = removeOnDeath
        });
        Debug.LogError($"[MON-ATTRMOD-APPLY] entity={monster.EntityId} key={modifierKey} regenBonus={hitPointRegenBonus} override={overrideTable} durationTicks={durationTicks}");
    }

    private void ApplyMonsterManaRegen(Monster monster, uint tick, string source)
    {
        if (monster == null) return;
        if (!monster.IsAlive || monster.MaxManaWire == 0)
        {
            ResetMonsterManaRegenClock(monster, tick);
            _monsterManaRegenCooldownTicks.Remove(monster.EntityId);
            return;
        }
        if (monster.CurrentManaWire > monster.MaxManaWire)
            monster.CurrentManaWire = monster.MaxManaWire;
        _monsterManaRegenCooldownTicks.TryGetValue(monster.EntityId, out ushort cooldown);
        if (monster.CurrentManaWire >= monster.MaxManaWire && cooldown == 0)
        {
            ResetMonsterManaRegenClock(monster, tick);
            return;
        }
        if (!_monsterManaRegenLastTick.TryGetValue(monster.EntityId, out uint lastTick))
            lastTick = tick > 0 ? tick - 1u : 0u;
        int ticks = tick > lastTick ? (int)Math.Min((uint)int.MaxValue, tick - lastTick) : 0;
        if (ticks <= 0) return;
        _monsterManaRegenLastTick[monster.EntityId] = tick;

        uint oldMana = monster.CurrentManaWire;
        uint mana = oldMana;
        for (int tickIndex = 0; tickIndex < ticks && (mana < monster.MaxManaWire || cooldown > 0); tickIndex++)
        {
            if (cooldown > 0)
                cooldown--;

            int regenWire = ComputeMonsterManaRegenDeltaWire(monster, cooldown > 0);
            if (regenWire == 0) continue;
            mana = ApplyUnitHPShiftWire(mana, monster.MaxManaWire, regenWire);
        }

        if (cooldown > 0)
            _monsterManaRegenCooldownTicks[monster.EntityId] = cooldown;
        else
            _monsterManaRegenCooldownTicks.Remove(monster.EntityId);

        if (oldMana == mana) return;
        monster.CurrentManaWire = mana;
        Debug.LogError($"[MON-MANA-REGEN] {monster.Name}#{monster.EntityId} source={source ?? "unknown"} mana={oldMana / 256f:F2}->{mana / 256f:F2}/{monster.MaxManaWire / 256f:F2} ticks={ticks} cooldown={cooldown} factor={ResolveMonsterManaRegenFactor(monster)}");
    }

    private uint ApplyMonsterVitalsRegen(Monster monster, uint tick, string source)
    {
        uint hp = ApplyMonsterHealthRegen(monster, tick, source);
        ApplyMonsterManaRegen(monster, tick, source);
        return hp;
    }

    private uint GetRuntimeMonsterHPWire(Monster monster, string source = null)
    {
        return PeekRuntimeMonsterHPWire(monster);
    }
}
