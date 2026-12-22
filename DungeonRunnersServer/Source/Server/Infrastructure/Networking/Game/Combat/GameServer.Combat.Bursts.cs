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

        private void FireSkillBurst(SkillSource cast, SkillPoint point)
        {
            // ActiveSkill::doSkillEffect supplies the same position twice for self casts.
            var shot = CreatePendingSpellProjectileFixed(cast.Conn, cast.State, null, cast.Spell, 0, 0, 0,
                point.X, point.Y, point.X, point.Y, true, 0, true, false, _combatTick, 0, 0, point.Z);
            shot.SkillUseCommitted = true;
            shot.SkillUseCommitAttempted = true;
            shot.AwaitingActionResponsePacket = false;
            shot.FireTick = (int)_combatTick;
            shot.EffectLevel = cast.Level;
            EnqueueBurst(shot, point, point, point.X, point.Y, shot.FireTick);
        }

        private void EnqueueBurst(PendingSpell original, SkillPoint actor, SkillPoint start, int aimX, int aimY, int tick)
        {
            var spell = original.Spell;
            int count = spell.BurstCountMinF32 >> 8;
            if (count < 1 || count > 16 || !original.ProjectileRuntimeInitialized || !original.SkillUseCommitted) return;
            int heading = UnitMover.VectorToHeadingFixed(aimX - start.X, aimY - start.Y);
            for (int i = 0; i < count; i++)
            {
                var shot = original;
                if (i > 0) shot.Sequence = ++_nextPendingSpellProjectileSequence;
                int angle = ProjectileSpread.Direction(heading, spell.BurstArcMinF32, count, i);
                if (!TryResolveSpellProjectileGeometryFixed(shot.Conn, shot.InstanceKey, spell, actor.X, actor.Y,
                    start.X, start.Y, aimX, aimY, shot.StepDistanceF32, out var geometry, burstHeadingFixed: angle))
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
