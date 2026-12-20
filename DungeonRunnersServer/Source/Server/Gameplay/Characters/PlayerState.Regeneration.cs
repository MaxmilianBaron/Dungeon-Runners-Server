using System;
using DungeonRunners.Combat;
using DungeonRunners.Data;
using DungeonRunners.Engine;

namespace DungeonRunners.Networking
{
    public partial class PlayerState
    {
        private UnitRegenClock _regenClock;

        public void AnchorEntitySynchInfoHPToTick(uint tick)
        {
            _regenClock.Anchor(tick);
        }

        private int ResolveHitPointRegenBase()
        {
            return ResolveHeroDescRegenBase("HeroHealthRegen");
        }

        private int ResolveManaPointRegenBase()
        {
            return ResolveHeroDescRegenBase("HeroPowerRegen");
        }

        private static int ResolveHeroDescRegenBase(string knobName)
        {
            const int heroDescDefaultRegenF32 = 0x100;
            int knobF32 = GCDatabase.Instance.GetRequiredKnobFixed32(knobName);
            long value = (((long)knobF32 * heroDescDefaultRegenF32) >> 8) >> 8;
            return (ushort)value;
        }

        // True only on the live-to-dead edge of the unit update. Direct hits
        // have already released control in the attack phase.
        public bool AdvanceEntitySynchInfoHPToTick(uint tick, string source = null, bool clientDriven = false)
        {
            bool initialized = _regenClock.IsInitialized;
            if (!_regenClock.TryAdvance(tick, out int ticks))
                return false;

            if (_hasStagedAllocatedStats)
                ApplyAllocatedStats(_stagedAllocatedStrength, _stagedAllocatedAgility, _stagedAllocatedEndurance, _stagedAllocatedIntellect);
            bool wasAlive = _currentHPWire != 0;
            AdvanceEntitySynchInfoHPCore(ticks, source, clientDriven);
            return initialized && wasAlive && _currentHPWire == 0;
        }

        private void AdvanceEntitySynchInfoHPCore(int ticks, string source = null, bool clientDriven = false)
        {
            if (!HasEntitySynchInfoHP)
            {
                SetEntitySynchInfoHP(_currentHPWire);
                return;
            }

            uint maxHP = MaxHPWire;
            if (_passiveMaxTransition)
            {
                if (clientDriven)
                {
                    _passiveMaxTransition = false;
                    Debug.LogError($"[MAX-TRANSITION] end source={source ?? "client-mover"} newMax={maxHP} curHp={_currentHPWire}");
                }
                else
                    maxHP = _passiveTransitionMaxWire;
            }
            uint maxMana = MaxManaWire;
            if (_currentHPWire > maxHP)
                _currentHPWire = maxHP;
            if (_currentManaWire > maxMana)
                _currentManaWire = maxMana;

            uint oldCurrentHP = _currentHPWire;
            uint oldMana = _currentManaWire;
            ushort oldHPCooldown = _regenCooldown;
            ushort oldManaCooldown = _manaRegenCooldown;
            int totalModifierDelta = 0;
            int totalModifierTicks = 0;
            int hitPointRegenBonus = ResolveHitPointRegenBonus();

            if (maxHP > 0)
            {
                uint runtimeHP = Math.Min(maxHP, _currentHPWire);
                _currentHPWire = runtimeHP;
            }

            if (ticks <= 0)
            {
                if (oldCurrentHP != _currentHPWire)
                    Debug.LogError($"[PLAYER-REGEN] source={source ?? "entity-synch-info"} hp={oldCurrentHP}->{_currentHPWire} mana={oldMana}->{_currentManaWire}/{maxMana} hpCooldown={oldHPCooldown}->{_regenCooldown} manaCooldown={oldManaCooldown}->{_manaRegenCooldown} ticks=0 hpFactor={_regenFactor} manaFactor={_manaRegenFactor}");
                return;
            }

            if (_passiveMaxTransition)
            {
                _passiveMaxTransition = false;
                maxHP = MaxHPWire;
                if (maxHP > 0 && _currentHPWire > maxHP)
                    _currentHPWire = maxHP;
                Debug.LogError($"[MAX-TRANSITION] end source=tick-clamp newMax={maxHP} curHp={_currentHPWire} sourceFunction=Unit::update@0x005093E0");
            }

            if (_regenFactor == 0)
                _regenFactor = ResolveHitPointRegenBase();
            if (_manaRegenFactor == 0)
                _manaRegenFactor = ResolveManaPointRegenBase();

            uint runtime = _currentHPWire;
            uint mana = _currentManaWire;
            for (int tickIndex = 0; tickIndex < ticks; tickIndex++)
            {
                maxHP = MaxHPWire;
                maxMana = MaxManaWire;
                if (runtime > maxHP)
                    runtime = maxHP;
                if (mana > maxMana)
                    mana = maxMana;
                if (_regenCooldown > 0)
                    _regenCooldown--;
                if (_manaRegenCooldown > 0)
                    _manaRegenCooldown--;

                if (runtime > 0 && (runtime < maxHP || hitPointRegenBonus < 0))
                {
                    int regenDelta = UnitRegeneration.Delta(maxHP, _regenFactor, hitPointRegenBonus, _regenCooldown > 0);
                    if (regenDelta != 0)
                    {
                        uint beforeRuntime = runtime;
                        runtime = HealthWire.Shift(runtime, maxHP, regenDelta);
                        if (hitPointRegenBonus != 0 && beforeRuntime != runtime)
                        {
                            totalModifierTicks++;
                            totalModifierDelta += (int)runtime - (int)beforeRuntime;
                        }
                    }
                }

                if (maxMana > 0 && mana < maxMana)
                {
                    int manaRegenDelta = UnitRegeneration.Delta(maxMana, _manaRegenFactor, ManaPointRegenBonus, _manaRegenCooldown > 0);
                    if (manaRegenDelta != 0)
                        mana = HealthWire.Shift(mana, maxMana, manaRegenDelta);
                }
            }

            _currentHPWire = runtime;
            if (_currentHPWire == 0)
                ClearAttributeModifiers("death-regen");
            _currentManaWire = mana;
            if (_currentHPWire > 0)
            {
                HasClientHP = true;
                HasEntitySynchInfoHP = true;
            }
            if (oldMana != _currentManaWire)
                HasClientMana = true;
            if (oldCurrentHP != _currentHPWire
                || oldMana != _currentManaWire
                || (oldHPCooldown > 0 && _regenCooldown == 0)
                || (oldManaCooldown > 0 && _manaRegenCooldown == 0))
            {
                Debug.LogError($"[PLAYER-REGEN] source={source ?? "tick"} hp={oldCurrentHP}->{_currentHPWire} mana={oldMana}->{_currentManaWire}/{maxMana} hpCooldown={oldHPCooldown}->{_regenCooldown} manaCooldown={oldManaCooldown}->{_manaRegenCooldown} ticks={ticks} hpFactor={_regenFactor} manaFactor={_manaRegenFactor}");
            }
            if (totalModifierTicks > 0)
            {
                Debug.LogError($"[PLAYER-REGEN-MOD] source={source ?? "tick"} hp={oldCurrentHP}->{_currentHPWire}/{maxHP} ticks={ticks} modTicks={totalModifierTicks} bonus={hitPointRegenBonus} modDelta={totalModifierDelta} active={_attributeModifiers.Count} sourceFunction=Unit::update@0x005093E0 attr=HIT_POINT_REGEN_BONUS");
            }
        }
    }
}
