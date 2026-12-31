using System;
using System.Collections.Generic;
using DungeonRunners.Engine;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Infrastructure;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private readonly record struct SkillSource(RRConnection Conn, PlayerState State, SpellData Spell, int Level)
        {
            public uint Owner => (uint)Conn.Avatar.Id;
        }

        private readonly record struct SkillPoint(int X, int Y, int Z);
        private enum PulseKind { Area, Burst, Trail, Blob, Tendril, SelfDamage }
        private sealed class SkillPulse
        {
            public SkillSource Source;
            public string Instance;
            public PulseKind Kind;
            public SkillPoint Center;
            public int Radius, Remaining, Interval;
            public uint Due;
            public Monster Anchor;
            public bool Placed;
        }

        private readonly Dictionary<uint, List<SkillPulse>> _skillEffects = new();

        private static SkillPoint PlayerPoint(RRConnection conn) =>
            new(conn.PlayerPosFixedX, conn.PlayerPosFixedY, conn.PlayerPosFixedZ);

        private static SkillPoint TargetPoint(Monster target, uint viewer)
        {
            CombatRuntime.Instance.TryGetMonsterClientVisiblePositionFixed(target, viewer, out int x, out int y, out int z);
            return new(x, y, z);
        }

        private void ScheduleSkill(SkillSource source, PulseKind kind, SkillPoint point, int delay, int radius = 0,
            int count = 1, int interval = 1, Monster anchor = null)
        {
            if (source.Spell == null || source.Conn?.Avatar == null || count <= 0) return;
            if (!_skillEffects.TryGetValue(source.Owner, out var pending))
                _skillEffects.Add(source.Owner, pending = new());
            pending.Add(new SkillPulse
            {
                Source = source, Instance = GetInstanceZoneKey(source.Conn), Kind = kind, Center = point,
                Due = _combatTick + (uint)Math.Max(1, delay), Radius = radius, Anchor = anchor,
                Remaining = count, Interval = Math.Max(1, interval)
            });
        }

        private void UpdateSkillEffects(uint owner, uint tick)
        {
            if (!_skillEffects.TryGetValue(owner, out var pending)) return;
            // Keep cast order for simultaneous pulses. Newly scheduled children start on a later tick.
            int initial = pending.Count;
            for (int i = 0; i < initial; i++)
            {
                var pulse = pending[i];
                var cast = pulse.Source;
                if (!cast.Conn.IsConnected || !cast.Conn.IsSpawned || cast.Conn.Avatar == null || cast.Owner != owner
                    || cast.State.CurrentHPWire == 0 || !string.Equals(pulse.Instance, GetInstanceZoneKey(cast.Conn),
                        StringComparison.OrdinalIgnoreCase) || (pulse.Anchor != null && !pulse.Anchor.IsAlive))
                {
                    pulse.Remaining = 0;
                    continue;
                }
                if (unchecked((int)(tick - pulse.Due)) < 0) continue;
                pulse.Due += (uint)pulse.Interval;
                pulse.Remaining--;
                if (pulse.Anchor != null) pulse.Center = TargetPoint(pulse.Anchor, owner);
                switch (pulse.Kind)
                {
                    case PulseKind.Burst:
                        FireSkillBurst(cast, pulse.Center);
                        break;
                    case PulseKind.Trail:
                        var here = PlayerPoint(cast.Conn);
                        long dx = here.X - pulse.Center.X, dy = here.Y - pulse.Center.Y;
                        if (pulse.Placed && dx * dx + dy * dy < (long)pulse.Radius * pulse.Radius) break;
                        pulse.Placed = true;
                        pulse.Center = here;
                        ScheduleSkill(cast, PulseKind.Blob, here, 1, Math.Max(256, cast.Spell.ProjectileSizeF32),
                            Math.Max(1, cast.Spell.ProjectileLifespanF32 >> 8));
                        break;
                    case PulseKind.Blob:
                        if (HitArea(cast, pulse.Center, pulse.Radius, 1) > 0) pulse.Remaining = 0;
                        break;
                    case PulseKind.Tendril:
                        HitArea(cast, pulse.Center, pulse.Radius, 1);
                        break;
                    case PulseKind.SelfDamage:
                        ApplyTrailCost(cast);
                        break;
                    default:
                        HitArea(cast, pulse.Center, pulse.Radius);
                        break;
                }
            }
            pending.RemoveAll(static p => p.Remaining <= 0);
            if (pending.Count == 0) _skillEffects.Remove(owner);
        }

        private int HitArea(SkillSource cast, SkillPoint center, int radius = 0, int limit = int.MaxValue)
        {
            if (radius <= 0) radius = cast.Spell.ResolveAoERadiusF32(cast.Level);
            if (radius <= 0) return 0;
            var combat = CombatRuntime.Instance;
            var targets = combat.GetMonstersInSpellEffectRangeFixed(center.X, center.Y, center.Z, radius + 0xA00,
                GetInstanceZoneKey(cast.Conn));
            if (targets == null) return 0;
            int count = 0;
            limit = Math.Min(limit, cast.Spell.ResolveNumTargets(cast.Level));
            foreach (var target in targets)
            {
                if (!target.IsAlive) continue;
                ApplySpellDamageToMonster(cast.Conn, cast.State, cast.Spell, target, combat.GetRoomRngForMonster(target),
                    cast.Level, true, effectSourcePosition: (center.X, center.Y));
                if (++count >= limit) break;
            }
            return count;
        }

        private void RunSelfEffects(PendingSelfSpellEffect pending)
        {
            var cast = new SkillSource(pending.Conn, pending.State, pending.Spell, pending.SkillLevel);
            var plan = cast.Spell.PlayerEffects;
            var point = PlayerPoint(cast.Conn);
            var rng = CombatRuntime.Instance.GetRoomRngForPlayerEntity(cast.Owner);
            switch (plan.Kind)
            {
                case PlayerEffectKind.Buff:
                case PlayerEffectKind.Shield:
                    foreach (var mod in cast.Spell.ModifierEffects)
                    {
                        pending.Modifier = mod;
                        ApplySelfModifier(pending, _combatTick);
                    }
                    break;
                case PlayerEffectKind.Rage:
                    cast.State.ShadowRage = cast.Spell;
                    cast.State.ShadowRageLevel = cast.Level;
                    cast.State.ShadowRageUntil = _combatTick + cast.Spell.ModifierEffects[0].ResolveDurationTicks(cast.Level);
                    break;
                case PlayerEffectKind.Burst:
                    // A self cast uses the same animation socket for both ends of the burst.
                    // Delayed pulses already have a world-space center.
                    ResolveSpellSourcePoint(point.X, point.Y, point.Z, ResolveSpellSourceHeadingFixed(cast.Conn),
                        cast.Spell, cast.State, out int sourceX, out int sourceY, out int sourceZ,
                        out _, out _, out _, out _, out _);
                    FireSkillBurst(cast, new SkillPoint(sourceX, sourceY, sourceZ));
                    break;
                case PlayerEffectKind.Trail:
                    var trail = cast.Spell.ModifierEffects[0];
                    int frequency = Math.Max(1, (trail.FrequencyF32 * 30 + 128) >> 8);
                    ScheduleSkill(cast with { Spell = plan.Secondary }, PulseKind.Trail, point, 1,
                        trail.Description.GetFixed32("MinEffectDist", 5 << 8), trail.ResolveDurationTicks(cast.Level) / frequency, frequency);
                    var cost = cast.Spell.ModifierEffects[1];
                    int period = Math.Max(1, (cost.FrequencyF32 * 30 + 128) >> 8);
                    ScheduleSkill(cast with { Spell = plan.Auxiliary }, PulseKind.SelfDamage, point, period,
                        count: cost.ResolveDurationTicks(cast.Level) / period, interval: period);
                    break;
                case PlayerEffectKind.Storm:
                    if (rng == null) break;
                    for (int i = 0; i < plan.Quantity; i++)
                    {
                        int angle = (int)(RngLedger.Generate(rng, "unitOwnedCombat", cast.Spell.SkillId, "Encounter::angle") % 360);
                        int radius = 15 + (int)(RngLedger.Generate(rng, "unitOwnedCombat", cast.Spell.SkillId, "Encounter::radius") % 51);
                        var origin = new SkillPoint(point.X + UnitMover.ZRotateCosFixed(angle) * radius,
                            point.Y + UnitMover.ZRotateSinFixed(angle) * radius, point.Z);
                        int offset = (int)(RngLedger.Generate(rng, "unitOwnedCombat", cast.Spell.SkillId, "Encounter::delay") % 5);
                        ScheduleSkill(cast with { Spell = plan.Secondary }, PulseKind.Area, origin, 5 + StormDelays[offset]);
                    }
                    break;
                case PlayerEffectKind.Tendrils:
                    ScheduleSkill(cast with { Spell = plan.Auxiliary }, PulseKind.Tendril, point, plan.Delay, 3 << 8);
                    ScheduleSkill(cast with { Spell = plan.Secondary }, PulseKind.Tendril, point, plan.Delay,
                        10 << 8, 40, 3);
                    break;
            }
        }

        private static readonly int[] StormDelays = { 25, 55, 85, 115, 155 };

        private void RunGroundEffects(PendingSpell pending)
        {
            var cast = new SkillSource(pending.Conn, pending.State, pending.Spell, GetPlayerSkillLevel(pending.Conn, pending.Spell));
            var point = new SkillPoint(pending.AimFixedX, pending.AimFixedY, pending.ActionAimFixedZ);
            var plan = cast.Spell.PlayerEffects;
            if (plan.Kind == PlayerEffectKind.Ray)
            {
                ScheduleAura(cast, point);
                return;
            }
            ScheduleSkill(cast with { Spell = plan.Secondary }, PulseKind.Burst, point, plan.Delay);
            var rng = CombatRuntime.Instance.GetRoomRngForPlayerEntity(cast.Owner);
            if (rng == null || RngLedger.Generate(rng, "unitOwnedCombat", cast.Spell.SkillId, "Encounter::select") % 5 != 4) return;
            foreach (var trigger in cast.State.SkillTriggers)
                if (trigger.Event == "ON_SUMMON" && trigger.Filter == cast.Spell.SkillId + ".HiddenObject")
                    ScheduleSkill(cast with { Spell = trigger.Effect, Level = trigger.Level }, PulseKind.Burst, point, 65);
        }

        private void ScheduleAura(SkillSource cast, SkillPoint point)
        {
            var plan = cast.Spell.PlayerEffects;
            int interval = plan.Kind == PlayerEffectKind.Ray ? 15 : 30;
            int life = plan.Kind == PlayerEffectKind.Ray ? 90 : 150 + 15 * cast.Level;
            for (int i = 0; i < plan.Quantity; i++)
                ScheduleSkill(cast with { Spell = plan.Secondary }, PulseKind.Area, point, plan.Delay,
                    plan.Radius << 8, life / interval, interval);
        }

        private void RunWeaponImpact(RRConnection conn, PlayerState state, SpellData spell, Monster target,
            MersenneTwister rng, int level)
        {
            var cast = new SkillSource(conn, state, spell, level);
            var plan = spell.PlayerEffects;
            var point = TargetPoint(target, cast.Owner);
            switch (plan.Kind)
            {
                case PlayerEffectKind.Charge:
                case PlayerEffectKind.Fear:
                    CombatRuntime.Instance.ApplyPlayerSkillModifiers(target, cast.Owner, spell, level, rng);
                    break;
                case PlayerEffectKind.FearChain:
                    var impact = ApplySpellDamageToMonster(conn, state, plan.Secondary, target, rng, level, false);
                    HandleChainSpell(conn, state, target, plan.Secondary, rng, level, impact);
                    break;
                case PlayerEffectKind.Splash:
                    HitArea(cast with { Spell = plan.Secondary }, point);
                    if (plan.Auxiliary != null && target.IsAlive)
                        ApplySpellDamageToMonster(conn, state, plan.Auxiliary, target, rng, level, false);
                    break;
                case PlayerEffectKind.Explosion:
                    var mod = spell.ModifierEffects[0];
                    if (PlayerEffectValues.Roll(rng, mod.ChanceF32, spell.SkillId))
                        ScheduleSkill(cast with { Spell = plan.Secondary }, PulseKind.Area, point,
                            mod.ResolveDurationTicks(level), anchor: target);
                    break;
                case PlayerEffectKind.Curse:
                    ScheduleAura(cast, point);
                    break;
            }
        }

        private void DispatchPlayerHit(RRConnection conn, PlayerState state, SpellData spell, Monster target,
            MersenneTwister rng, bool weapon)
        {
            if (spell?.PlayerEffects?.Kind == PlayerEffectKind.Impact || target == null || !target.IsAlive) return;
            foreach (var proc in state.SkillTriggers)
            {
                if (proc.Event != "ON_HIT") continue;
                bool matches = spell?.ShortName switch
                {
                    "PoisonShot" => proc.Filter == "skills.generic.base.Poison.RangedDamageEffect.Damage",
                    "ShadowLightning" when !weapon => proc.Filter == spell.SkillId + ".ProjectileEffect.Damage",
                    "Cleave" when weapon => proc.Filter == spell.SkillId + ".Effect.WeaponDamage",
                    _ => false
                };
                if (!matches || !PlayerEffectValues.Proc(rng, proc.ChanceDivisor, proc.Effect.SkillId, (uint)conn.Avatar.Id)) continue;
                var impact = spell.ShortName == "PoisonShot"
                    ? SpellImpact.NoEffect
                    : ApplySpellDamageToMonster(conn, state, proc.Effect, target, rng, proc.Level, false);
                HandleChainSpell(conn, state, target, proc.Effect, rng, proc.Level, impact);
            }
        }

        private void OnPlayerWeaponSkillHit(uint owner, Monster target)
        {
            var state = CombatRuntime.Instance.GetPlayer(owner)?.PlayerState;
            if (state == null || state.WeaponUsesProjectile || state.ShadowRage == null) return;
            if (unchecked((int)(state.ShadowRageUntil - _combatTick)) <= 0 || state.CurrentHPWire == 0)
            {
                state.ShadowRage = null;
                return;
            }
            var conn = FindConnectionByAvatarEntityId(owner);
            if (conn == null || target == null || !target.IsAlive) return;
            var rng = CombatRuntime.Instance.GetRoomRngForMonster(target);
            var rage = state.ShadowRage;
            if (!PlayerEffectValues.Proc(rng, rage.ModifierEffects[0].Description.GetInt("Chance", 1), rage.SkillId, owner)) return;
            ApplySpellDamageToMonster(conn, state, rage.PlayerEffects.Secondary, target, rng, state.ShadowRageLevel, false);
            if (!PlayerEffectValues.Proc(rng, rage.ModifierEffects[1].Description.GetInt("Chance", 1), rage.SkillId, owner)) return;
            foreach (var modifier in rage.PlayerEffects.Auxiliary.ModifierEffects)
                ApplySelfModifier(new PendingSelfSpellEffect { Conn = conn, State = state, Spell = rage,
                    Modifier = modifier, SkillLevel = state.ShadowRageLevel }, _combatTick);
        }
    }
}
