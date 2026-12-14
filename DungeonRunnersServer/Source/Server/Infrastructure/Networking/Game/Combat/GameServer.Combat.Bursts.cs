using System;
using DungeonRunners.Combat;
using DungeonRunners.Core;
using DungeonRunners.Engine;

namespace DungeonRunners.Networking
{
    public partial class GameServer
    {
        private void ApplyTrailCost(SkillSource cast)
        {
            var rng = CombatRuntime.Instance.GetRoomRngForPlayerEntity(cast.Owner);
            if (rng == null) return;
            var spell = cast.Spell;
            DamageResolver.ComputeSpellDamageRange(cast.State, DamageResolver.ResolveSkillPowerLevelF32(spell, cast.Level),
                cast.State.ClientSpellIntellect, spell.DamageType, spell.DamageModF32, spell.DamageVolatilityF32,
                out int min, out int max);
            uint raw = (min >> 8) == (max >> 8) ? 0u :
                RngLedger.Generate(rng, "room", spell.SkillId, "SpellEffect::virtualA0");
            int damage = DamageResolver.RollSpellDamageRange(min, max, raw);
            cast.State.TakeDamage((uint)Math.Max(0, damage));
            CommitPlayerHPTruth(cast.Conn, cast.State, spell.SkillId, cast.State.CurrentHPWire, false, false);
        }

        internal static int BurstDirection(int heading, int arc, int count, int index)
        {
            if (count < 1 || count > 16 || (uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
            const int circle = 360 << 8;
            int angle = Math.Clamp(arc, 0, circle);
            int spread = count == 1 ? 0 : (int)((long)angle * index / (count - 1)) - angle / 2;
            return ((heading + spread) % circle + circle) % circle;
        }

        private void FireSkillBurst(SkillSource cast, SkillPoint point)
        {
            int facing = ResolveSpellSourceHeadingFixed(cast.Conn);
            HeadingVectorFixed(facing, out int x, out int y);
            var shot = CreatePendingSpellProjectileFixed(cast.Conn, cast.State, null, cast.Spell, 0, 0, 0,
                point.X, point.Y, point.X + x * 100, point.Y + y * 100, true, 0, true, false, _combatTick, 0, 0, point.Z);
            shot.SkillUseCommitted = true;
            shot.SkillUseCommitAttempted = true;
            shot.AwaitingActionResponsePacket = false;
            shot.FireTick = (int)_combatTick;
            shot.EffectLevel = cast.Level;
            EnqueueBurst(shot, point, point, facing, shot.FireTick);
        }

        private void EnqueueBurst(PendingSpell original, SkillPoint actor, SkillPoint start, int heading, int tick)
        {
            var spell = original.Spell;
            int count = spell.BurstCountMinF32 >> 8;
            if (count < 1 || count > 16 || !original.ProjectileRuntimeInitialized || !original.SkillUseCommitted) return;
            for (int i = 0; i < count; i++)
            {
                var shot = original;
                if (i > 0) shot.Sequence = ++_nextPendingSpellProjectileSequence;
                int angle = BurstDirection(heading, spell.BurstArcMinF32, count, i);
                HeadingVectorFixed(angle, out int x, out int y);
                int reach = Math.Max(1, shot.MaxDistanceF32 >> 8);
                if (!TryResolveSpellProjectileGeometryFixed(shot.Conn, shot.InstanceKey, spell, actor.X, actor.Y,
                    start.X, start.Y, start.X + x * reach, start.Y + y * reach, shot.StepDistanceF32, out var geometry))
                    continue;
                SetProjectileGeometry(ref shot, geometry, start.Z);
                RegisterSpellProjectile(ref shot, tick);
            }
        }

        private void SetProjectileGeometry(ref PendingSpell pending, SpellProjectileGeometry geometry, int sourceFixedZ)
        {
            pending.StartFixedX = pending.CurrentFixedX = geometry.ProjectileSourceFixedX;
            pending.StartFixedY = pending.CurrentFixedY = geometry.ProjectileSourceFixedY;
            pending.AimFixedX = geometry.BurstTargetFixedX;
            pending.AimFixedY = geometry.BurstTargetFixedY;
            pending.CurrentFixedZ = sourceFixedZ;
            pending.DirectionFixedX = geometry.ProjectileDirectionFixedX;
            pending.DirectionFixedY = geometry.ProjectileDirectionFixedY;
            pending.VelocityFixedX = geometry.ProjectileVelocityFixedX;
            pending.VelocityFixedY = geometry.ProjectileVelocityFixedY;
            pending.VelocityFixedZ = 0;
            var map = ResolveUseTargetMovingPathMap(pending.Conn);
            pending.GroundOffsetFixedZ = map != null &&
                map.TryGetHeightAtFixed(pending.CurrentFixedX, pending.CurrentFixedY, out int ground)
                ? pending.CurrentFixedZ - ground : 12 * UnitMover.Fixed;
            pending.ProjectileGeometryInitialized = true;
        }

        private void RegisterSpellProjectile(ref PendingSpell pending, int tick)
        {
            pending.SubEntityOrder = CombatRuntime.Instance.RegisterClientSubEntity(ClientSubEntityKind.PlayerSpellProjectile,
                pending.Sequence, pending.InstanceKey, RemovePendingSpellRuntime);
            pending.ProjectileSubEntityRegistered = true;
            pending.LastUpdateTick = tick;
            _pendingSpells.Enqueue(pending);
        }
    }
}
