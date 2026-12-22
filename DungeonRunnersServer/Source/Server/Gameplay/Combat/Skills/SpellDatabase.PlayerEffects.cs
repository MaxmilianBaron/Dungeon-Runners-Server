using System;
using System.Collections.Generic;
using System.Linq;
using DungeonRunners.Data;

namespace DungeonRunners.Combat
{
    internal enum PlayerEffectKind
    {
        Buff, Debuff, Cleave, Charge, Fear, FearChain, Burst, Chain, Splash, Explosion,
        Curse, Shield, Rage, Trail, Ray, Storm, Tendrils, IceBurst, Impact
    }

    // References are resolved once when the skill catalog is built, never during a room tick.
    internal sealed record PlayerEffectPlan(PlayerEffectKind Kind, SpellData Secondary = null,
        SpellData Auxiliary = null, int Quantity = 1, int Radius = 0, int Delay = 0, GCNode ClosingSpeed = null,
        SpellEffectResistance Resistance = default);

    internal sealed record PlayerTrigger(string Event, string Filter, int ChanceDivisor, SpellData Effect, int Level);

    public static partial class SpellDatabase
    {
        private static SpellData CompileImpact(SpellData parent, GCNode skill, GCNode root)
        {
            if (root == null) return null;
            var child = new SpellData
            {
                ShortName = parent.ShortName, DisplayName = parent.DisplayName, SkillId = parent.SkillId,
                RequiredLevel = parent.RequiredLevel, RequiredLevelIncF32 = parent.RequiredLevelIncF32,
                TargetType = "ENEMY", Range = parent.Range, AttackType = parent.AttackType,
                EffectId = root.CanonicalPath, PlayerEffects = new(PlayerEffectKind.Impact)
            };
            BuildOrderedEffectIR(child, root, child.EffectId);
            ParseEffectTree(child, root, skill);
            return child;
        }

        private static PlayerEffectPlan CompilePlayerEffects(SpellData spell, GCNode skill, GCNode root)
        {
            if (root == null || spell.EffectRoot == null ||
                !string.Equals(spell.SkillId, "skills.generic." + spell.ShortName, StringComparison.OrdinalIgnoreCase))
                return null;

            SpellData Impact(string name) => CompileImpact(spell, skill,
                ResolveAuthoredNodeReference(spell.SkillId + "." + name, skill));
            GCNode WeaponImpact() => ResolveAuthoredNodeReference(spell.ProjectileEffectId, skill);
            var mods = spell.ModifierEffects;
            bool HasMod(string type) => mods.Any(m => m.ModifierFamily == type && m.Description != null);
            PlayerEffectPlan Aura(string unit, PlayerEffectKind kind, GCNode from)
            {
                GCNode spawn = ResolveInheritedNode(FindFirstEffectNode(from, "SpellSpawnEffect"));
                if (spawn == null) return null;
                string path = spell.SkillId + "." + unit + ".Modifiers.DamageModifier";
                var aura = ResolveAuthoredNodeReference(path, skill);
                GCNode desc = ResolveInheritedNode(aura?.GetChild("Description") ?? aura);
                var damage = Impact(unit + ".Modifiers.DamageModifier.Effect");
                if (damage?.HasDirectDamageEffect != true || desc == null) return null;
                int radius = desc.GetInt("Range", 0);
                if (radius <= 0) return null;
                return new(kind, damage, Quantity: Math.Clamp(spawn.GetInt("Quantity", 1), 1, 16),
                    Radius: radius, Delay: 15);
            }

            switch (spell.ShortName)
            {
                case "AggroIncreaseModBuff" when HasMod("AttributeModifier") && mods.Count == 2:
                    return new(PlayerEffectKind.Buff);
                case "ManaShield" when HasMod("ManaShieldModifier"):
                    return new(PlayerEffectKind.Shield);
                case "ShadowRage" when mods.Count == 2 && mods.All(m => m.ModifierFamily == "ProcModifier"):
                {
                    var damage = Impact("ShadowDamageEffect");
                    var haste = Impact("ProcEffect");
                    return damage?.HasDirectDamageEffect == true && haste?.ModifierEffects.Count > 0
                        ? new(PlayerEffectKind.Rage, damage, haste) : null;
                }
                case "Blight" or "SlowDebuff" when spell.HasAoEEffect && HasMod("AttributeModifier"):
                {
                    var area = ResolveInheritedNode(FindFirstEffectNode(root, "SpellAOEEffect"));
                    var effect = area?.EnumerateChildrenInOrder().Select(ResolveInheritedNode)
                        .FirstOrDefault(n => n?.HasProperty("SpellSchool") == true);
                    return new(PlayerEffectKind.Debuff, Resistance: SpellEffectResistance.From(effect));
                }
                case "Cleave" when spell.HasImmediateWeaponDamageEffect && spell.ResolveWeaponEffectArcF32(1) > 0:
                    return new(PlayerEffectKind.Cleave);
                case "Charge" when spell.HasImmediateWeaponDamageEffect && spell.HasSpellKnockDownEffect
                    && mods.Count == 2 && HasMod("AttributeModifier") && spell.HasDirectDamageEffect:
                {
                    var cast = ResolveAuthoredNodeReference(spell.CastModifierId, skill);
                    var speed = cast?.GetChild("Description")?.EnumerateChildrenInOrder()
                        .FirstOrDefault(c => c.GetString("Attribute", "") == "MIN_SPEED_MOD");
                    return speed == null ? null : new(PlayerEffectKind.Charge, ClosingSpeed: speed);
                }
                case "FearMeleeAttack" when spell.HasImmediateWeaponDamageEffect:
                {
                    var chain = CompileImpact(spell, skill, WeaponImpact());
                    if (chain?.IsChainSpell != true || chain.ModifierEffects.Count != 2) return null;
                    var impact = ResolveAuthoredNodeReference(chain.ProjectileEffectId, skill);
                    var school = impact?.EnumerateChildrenInOrder().Select(ResolveInheritedNode)
                        .FirstOrDefault(n => n?.HasProperty("SpellSchool") == true);
                    chain.PlayerEffects = new(PlayerEffectKind.Impact, Resistance: SpellEffectResistance.From(school));
                    return new(PlayerEffectKind.FearChain, chain);
                }
                case "FearShot" when spell.HasImmediateWeaponDamageEffect && HasMod("CowardiceModifier"):
                    return new(PlayerEffectKind.Fear);
                case "ShadowLightningKnockdown" when spell.IsChainSpell && spell.HasSpellKnockDownEffect && spell.HasDirectDamageEffect:
                    return new(PlayerEffectKind.Chain);
                case "NoxiousShot" or "IceShot" when spell.HasImmediateWeaponDamageEffect:
                {
                    var hit = WeaponImpact();
                    var area = CompileImpact(spell, skill, FindFirstEffectNode(hit, "SpellAOEEffect"));
                    if (area?.HasAoEEffect != true || !(area.HasProjectileModifierDamage || area.HasDirectDamageEffect))
                        return null;
                    var direct = EnumerateEffectTree(hit, 0, new HashSet<GCNode>())
                        .LastOrDefault(node => AuthoredExtends(node, "SpellDamageEffect"));
                    var single = spell.ShortName == "IceShot" ? CompileImpact(spell, skill, direct) : null;
                    return new(PlayerEffectKind.Splash, area, single);
                }
                case "FireShot" when spell.HasImmediateWeaponDamageEffect && mods.Count == 1:
                {
                    var blast = Impact("ImpactDamageEffect");
                    return blast?.HasAoEEffect == true && blast.HasDirectDamageEffect
                        ? new(PlayerEffectKind.Explosion, blast) : null;
                }
                case "FireCurseShot" when spell.HasImmediateWeaponDamageEffect && spell.HasDirectDamageEffect:
                    return Aura("FireShotObject", PlayerEffectKind.Curse, WeaponImpact());
                case "FireBolt" or "FireCone" or "FireRing" or "IceBolt" or "IceMultiBolt" or "ShadowBolt"
                    or "PenetrateKnockdownShot" when ValidBurst(spell):
                    return new(PlayerEffectKind.Burst);
                case "FireTrail" or "PoisonTrail" when mods.Count == 2 && mods.All(m => m.ModifierFamily == "EffectMod"):
                {
                    SpellData FromMod(int i) => CompileImpact(spell, skill, ResolveAuthoredNodeReference(mods[i].ModifierEffectId, skill));
                    var trail = FromMod(0);
                    var self = FromMod(1);
                    return trail?.HasDirectDamageEffect == true && self?.HasDirectDamageEffect == true
                        ? new(PlayerEffectKind.Trail, trail, self) : null;
                }
                case "DivineRay":
                    return Aura("DivineRayObject", PlayerEffectKind.Ray, root);
                case "DivineIntervention":
                {
                    var storm = Impact("StormEffect");
                    var spawn = FindFirstEffectNode(root, "SpellSpawnEffect");
                    return spawn != null && storm?.HasAoEEffect == true && storm.HasDirectDamageEffect
                        ? new(PlayerEffectKind.Storm, storm, Quantity: Math.Clamp(spawn.GetInt("Quantity", 1), 1, 16)) : null;
                }
                case "IceTargetedBurst":
                {
                    var burst = Impact("BurstEffect");
                    return ValidBurst(burst) ? new(PlayerEffectKind.IceBurst, burst, Delay: 50) : null;
                }
                case "ShadowTendrils":
                {
                    var shadow = Impact("BlobEffect");
                    var fear = Impact("FearPlaceEffect");
                    return shadow?.HasDirectDamageEffect == true && fear?.ModifierEffects.Count > 0
                        ? new(PlayerEffectKind.Tendrils, shadow, fear, Delay: 5) : null;
                }
                default:
                    return null;
            }
        }

        private static bool ValidBurst(SpellData spell) => spell?.HasBurstEffect == true && spell.HasDirectDamageEffect
            && spell.ProjectileSpeedF32 > 0 && spell.BurstCountMinF32 == spell.BurstCountMaxF32
            && spell.BurstCountMinF32 is >= 256 and <= 16 * 256 && (spell.BurstCountMinF32 & 255) == 0;

        internal static PlayerTrigger BuildPlayerTrigger(string path, GCNode desc, int level)
        {
            if (desc == null || string.IsNullOrEmpty(path)) return null;
            var condition = desc.EnumerateChildrenInOrder().FirstOrDefault(c => AuthoredExtends(c, "ProcCondition"));
            if (condition == null) return null;
            var eventName = condition.GetString("EventType", "");
            string filter = condition.GetString("EffectObjectType", null) ?? condition.GetString("SourceObjectType", null)
                ?? condition.GetString("AttackType", null);
            var skill = GCDatabase.Instance.ResolveWithInheritance(path);
            string effectPath = desc.GetString("Effect", null);
            if (skill == null || string.IsNullOrEmpty(filter) || string.IsNullOrEmpty(effectPath)) return null;
            var parent = new SpellData { SkillId = path, ShortName = path.Split('.').Last(), DisplayName = path };
            if (eventName == "ON_SUMMON")
                effectPath = path + ".DelayedEffect";
            var effect = CompileImpact(parent, skill, ResolveAuthoredNodeReference(effectPath, skill));
            if (effect == null) return null;
            bool valid = eventName switch
            {
                "ON_HIT" => effect.IsChainSpell && (effect.HasDirectDamageEffect || effect.HasProjectileModifierDamage),
                "ON_BLOCK" => effect.HasSpellKnockDownEffect && filter == "MELEE",
                "ON_SUMMON" => ValidBurst(effect),
                _ => false
            };
            return valid ? new(eventName, filter, desc.GetInt("Chance", 1), effect, level) : null;
        }
    }
}
