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

    private int ResolveMonsterAdditiveHealthRegen(Monster monster)
    {
        int additive = 0;
        if (monster?.AttributeModifiers == null || monster.AttributeModifiers.Count == 0)
            return additive;
        for (int i = 0; i < monster.AttributeModifiers.Count; i++)
            additive += monster.AttributeModifiers[i].HitPointRegenBonus
                + ResolveMonsterModifierAttributeValue(monster.AttributeModifiers[i], "HIT_POINT_REGEN_BONUS");
        return additive;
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

    private void ApplyMonsterHealthRegen(Monster monster, int ticks, string source)
    {
        uint hp = PeekRuntimeMonsterHPWire(monster);
        if (!monster.IsAlive || hp == 0 || monster.MaxHPWire == 0)
        {
            monster.HealthCooldown = 0;
            return;
        }
        ushort cooldown = monster.HealthCooldown;
        int additiveRegen = ResolveMonsterAdditiveHealthRegen(monster);
        if (hp >= monster.MaxHPWire && additiveRegen >= 0 && cooldown == 0)
            return;

        uint oldHP = hp;
        int regenFactor = ResolveMonsterHealthRegenFactor(monster);
        bool diedFromRegen = false;
        for (int tickIndex = 0; tickIndex < ticks && (hp < monster.MaxHPWire || additiveRegen < 0 || cooldown > 0); tickIndex++)
        {
            if (cooldown > 0)
                cooldown--;
            bool cooldownActive = cooldown > 0;
            int regenWire = UnitRegeneration.Delta(monster.MaxHPWire, regenFactor, additiveRegen, cooldownActive);
            if (regenWire != 0)
            {
                hp = HealthWire.Shift(hp, monster.MaxHPWire, regenWire);
                if (hp == 0)
                {
                    diedFromRegen = true;
                    break;
                }
            }
        }

        monster.HealthCooldown = cooldown;

        if (oldHP == hp) return;

        if (hp >= monster.MaxHPWire)
        {
            hp = monster.MaxHPWire;
            _monsterRuntimeDamageCommitted.Remove(monster.EntityId);
        }

        monster.CurrentHPWire = hp;
        Debug.LogError($"[MON-REGEN] {monster.Name}#{monster.EntityId} source={source ?? "unknown"} hp={oldHP / 256f:F2}->{hp / 256f:F2}/{monster.MaxHPWire / 256f:F2} ticks={ticks} cooldown={cooldown} base={regenFactor} mod=0 additive={additiveRegen}");
        if (diedFromRegen && monster.IsAlive)
        {
            Debug.LogError($"[MON-REGEN-DEATH] {monster.Name}#{monster.EntityId} curHp wire reached 0 via negative regen source={source ?? "regen"} sourceFunction=Unit::update@0x5093E0->setDead@0x50cb70");
            BeginMonsterDeathLifecycle(monster, "regen-to-zero");
        }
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
            Sequence = ++monster.ModifierSequence,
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
            monster.AttributeModifiers.RemoveAt(existingIndex);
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

    private void ApplyMonsterManaRegen(Monster monster, int ticks, string source)
    {
        if (monster == null) return;
        if (!monster.IsAlive || monster.MaxManaWire == 0)
        {
            monster.ManaCooldown = 0;
            return;
        }
        if (monster.CurrentManaWire > monster.MaxManaWire)
            monster.CurrentManaWire = monster.MaxManaWire;
        ushort cooldown = monster.ManaCooldown;
        if (monster.CurrentManaWire >= monster.MaxManaWire && cooldown == 0)
        {
            return;
        }
        uint oldMana = monster.CurrentManaWire;
        uint mana = oldMana;
        int regenFactor = ResolveMonsterManaRegenFactor(monster);
        for (int tickIndex = 0; tickIndex < ticks && (mana < monster.MaxManaWire || cooldown > 0); tickIndex++)
        {
            if (cooldown > 0)
                cooldown--;

            int regenWire = UnitRegeneration.Delta(monster.MaxManaWire, regenFactor, 0, cooldown > 0);
            if (regenWire == 0) continue;
            mana = HealthWire.Shift(mana, monster.MaxManaWire, regenWire);
        }

        monster.ManaCooldown = cooldown;

        if (oldMana == mana) return;
        monster.CurrentManaWire = mana;
        Debug.LogError($"[MON-MANA-REGEN] {monster.Name}#{monster.EntityId} source={source ?? "unknown"} mana={oldMana / 256f:F2}->{mana / 256f:F2}/{monster.MaxManaWire / 256f:F2} ticks={ticks} cooldown={cooldown} factor={regenFactor}");
    }

    public void AdvanceMonsterUnitUpdateForEntity(uint entityId)
    {
        if (!_activeMonsters.TryGetValue(entityId, out var monster) || monster == null
            || !monster.RegenClock.TryAdvance(_combatTick, out int ticks, includeFirstTick: true))
            return;

        AdvanceMonsterAttributeModifierTick(monster);
        AdvanceMonsterCowardiceModifierTick(monster);
        AdvanceMonsterAuraModifierTick(monster);
        if ((monster.UnitFlags & 0x400) == 0 || ticks == 0)
            return;

        const string source = "Unit::update@0x5093E0";
        ApplyMonsterHealthRegen(monster, ticks, source);
        ApplyMonsterManaRegen(monster, ticks, source);
    }

    private uint GetRuntimeMonsterHPWire(Monster monster, string source = null)
    {
        return PeekRuntimeMonsterHPWire(monster);
    }
}
