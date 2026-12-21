using System;
using DungeonRunners.Core;
using DungeonRunners.Data;
using DungeonRunners.Engine;
using DungeonRunners.Networking;

namespace DungeonRunners.Combat
{
    public partial class CombatRuntime
    {
        private bool MonsterUsesProjectileWeapon(Monster monster)
        {
            return monster != null && monster.WeaponUsesProjectile && monster.WeaponProjectileSpeedF32 > 0;
        }

        private bool TryDeferMonsterProjectileImpact(Monster monster, CombatTarget target, int distF32, string marker, string source)
        {
            if (!MonsterUsesProjectileWeapon(monster) || target == null || !target.HasUnitState)
                return false;

            TryPeekMonsterClientVisiblePositionFixed(monster, target.EntityId, out int sourceX, out int sourceY, out int sourceZ);
            int targetX = monster.AttackCommitTargetFixedX;
            int targetY = monster.AttackCommitTargetFixedY;
            if (!monster.AttackCommitTargetFixedInit)
                ResolveMonsterActionTargetPositionFixed(target, out targetX, out targetY, out _);
            int sizePercent = monster.SizeModPercent + monster.GetActiveAttributeModifierValue("SIZEMOD");
            int scaleFixed = (sizePercent << 8) / 100;
            int offsetX = (int)(((long)monster.WeaponProjectileSourceOffsetX * scaleFixed) >> 8);
            int offsetY = (int)(((long)monster.WeaponProjectileSourceOffsetY * scaleFixed) >> 8);
            int heading = -(monster.HeadingFixed >> 8);
            int sideHeading = heading - 90;
            sourceX += (int)(((long)UnitMover.ZRotateSinFixed(heading) * offsetY) >> 8)
                + (int)(((long)UnitMover.ZRotateSinFixed(sideHeading) * offsetX) >> 8);
            sourceY += (int)(((long)UnitMover.ZRotateCosFixed(heading) * offsetY) >> 8)
                + (int)(((long)UnitMover.ZRotateCosFixed(sideHeading) * offsetX) >> 8);
            sourceZ += monster.WeaponProjectileSourceOffsetZ;

            // Weapon aim is a whole world point. Keep the muzzle and collision
            // centers at full precision, including on the negative side of zero.
            targetX &= ~0xff;
            targetY &= ~0xff;
            PathMap.TryBuildNativeRayDirectionFixed(targetX - sourceX, targetY - sourceY,
                out int directionX, out int directionY, out _);
            int actorRadius = ResolveUnitBehaviorRadius130F32(monster);
            int startX = sourceX + (int)(((long)directionX * actorRadius) >> 8);
            int startY = sourceY + (int)(((long)directionY * actorRadius) >> 8);
            int speedF32 = monster.WeaponProjectileSpeedF32;
            int stepF32 = WeaponUseRuntime.ProjectileStepDistanceF32(speedF32);
            int groundOffsetZ = WeaponUseRuntime.ResolveProjectileGroundZFixed(
                monster.ZoneName, monster.InstanceKey, startX, startY, sourceZ, out int groundZ, out _, describe: false)
                ? sourceZ - groundZ
                : 0;
            int fireTick = (int)_combatTick;

            var pending = new PendingMonsterProjectileImpact
            {
                Sequence = ++_nextMonsterProjectileSequence,
                Monster = monster,
                MonsterEntityId = monster.EntityId,
                TargetEntityId = target.EntityId,
                InstanceKey = RoomRuntime.NormalizeInstanceKey(monster.InstanceKey),
                ZoneName = monster.ZoneName,
                Marker = marker,
                Source = source,
                DistF32 = distF32,
                FireTick = fireTick,
                LastUpdateTick = fireTick,
                StartFixedX = startX,
                StartFixedY = startY,
                StartFixedZ = sourceZ,
                CurrentFixedX = startX,
                CurrentFixedY = startY,
                CurrentFixedZ = sourceZ,
                VelocityFixedX = (int)(((long)directionX * stepF32) >> 8),
                VelocityFixedY = (int)(((long)directionY * stepF32) >> 8),
                ProjectileSizeF32 = monster.WeaponProjectileSizeF32,
                GroundOffsetFixedZ = groundOffsetZ,
                MaxLifetimeTicks = WeaponUseRuntime.ProjectileDescriptorLifetimeTicks(monster.WeaponRangeF32, speedF32)
            };
            if (RngLedger.TraceHealthTicks)
                Console.WriteLine($"[HEALTH-SHOT] tick={fireTick} entity={monster.EntityId} target={target.EntityId} seq={pending.Sequence} start={startX},{startY},{sourceZ} aim={targetX},{targetY} step={pending.VelocityFixedX},{pending.VelocityFixedY} size={pending.ProjectileSizeF32} lifetime={pending.MaxLifetimeTicks}");
            _pendingMonsterProjectiles.Add(pending);
            RegisterClientSubEntity(ClientSubEntityKind.MonsterProjectile, pending.Sequence, pending.InstanceKey, RemoveMonsterProjectileRuntime);

            if (ServerDiagnostics.IsEnabled("verboseProjectileLogging"))
                Debug.LogError($"[MON-PROJECTILE] seq={pending.Sequence} monster={monster.EntityId} target={target.EntityId} fireTick={fireTick} positionFixed=({startX},{startY},{sourceZ}) velocityFixed=({pending.VelocityFixedX},{pending.VelocityFixedY}) lifetime={pending.MaxLifetimeTicks} size={pending.ProjectileSizeF32}");
            return true;
        }

        public void ClearMonsterProjectilesForMonster(uint monsterEntityId)
        {
            if (monsterEntityId == 0)
                return;
            if (_pendingMonsterProjectiles.Count > 0)
            {
                foreach (var pending in _pendingMonsterProjectiles)
                    if (pending != null && pending.MonsterEntityId == monsterEntityId)
                        RemoveClientSubEntity(ClientSubEntityKind.MonsterProjectile, pending.Sequence, pending.InstanceKey);
                _pendingMonsterProjectiles.RemoveAll(pending => pending != null && pending.MonsterEntityId == monsterEntityId);
            }
            ClearMonsterChainsForMonster(monsterEntityId);
        }

        private void RemoveMonsterProjectileRuntime(long sequence)
        {
            _pendingMonsterProjectiles.RemoveAll(pending => pending != null && pending.Sequence == sequence);
        }

        public void TickMonsterProjectileSubEntity(long sequence, string instanceKey, uint simulationTick)
        {
            int projectileIndex = -1;
            for (int i = 0; i < _pendingMonsterProjectiles.Count; i++)
            {
                if (_pendingMonsterProjectiles[i]?.Sequence != sequence)
                    continue;
                projectileIndex = i;
                break;
            }
            if (projectileIndex < 0)
            {
                RemoveClientSubEntity(ClientSubEntityKind.MonsterProjectile, sequence, instanceKey);
                return;
            }

            PendingMonsterProjectileImpact pending = _pendingMonsterProjectiles[projectileIndex];
            int nowTick = (int)simulationTick;
            if (pending.ActiveSkillProjectile)
            {
                TickMonsterActiveSkillProjectile(pending, projectileIndex, nowTick);
                return;
            }
            if (unchecked(nowTick - pending.LastUpdateTick) <= 0)
                return;
            pending.LastUpdateTick = nowTick;

            Monster monster = pending.Monster;
            if (monster == null || monster.EntityId != pending.MonsterEntityId || pending.UpdatesCompleted >= pending.MaxLifetimeTicks)
            {
                RemoveMonsterProjectileAt(projectileIndex, pending);
                return;
            }

            int previousX = pending.CurrentFixedX;
            int previousY = pending.CurrentFixedY;
            int previousZ = pending.CurrentFixedZ;
            int nextX = previousX + pending.VelocityFixedX;
            int nextY = previousY + pending.VelocityFixedY;
            int nextZ = previousZ;
            pending.UpdatesCompleted++;
            const int heightLimit = 0x0a00;
            if (WeaponUseRuntime.ResolveProjectileGroundZFixed(
                pending.ZoneName, pending.InstanceKey, nextX, nextY, previousZ, out int groundZ, out _, describe: false))
                nextZ = groundZ + pending.GroundOffsetFixedZ;
            int heightChange = nextZ - previousZ;
            if (heightChange > heightLimit || (heightChange >= -heightLimit && pending.UpdatesCompleted == pending.MaxLifetimeTicks))
            {
                RemoveMonsterProjectileAt(projectileIndex, pending);
                return;
            }
            if (heightChange < -heightLimit)
                nextZ = previousZ;

            CombatTarget target = FindMonsterProjectileEndpointTarget(pending, nextX, nextY, nextZ);
            if (target != null)
            {
                if (RngLedger.TraceHealthTicks)
                    Console.WriteLine($"[HEALTH-IMPACT] tick={nowTick} entity={monster.EntityId} target={target.EntityId} seq={pending.Sequence} point={nextX},{nextY},{nextZ}");
                RemoveMonsterProjectileAt(projectileIndex, pending);
                if (ServerDiagnostics.IsEnabled("verboseProjectileLogging"))
                    Debug.LogError($"[MON-PROJECTILE] seq={pending.Sequence} monster={monster.EntityId} target={target.EntityId} tick={nowTick} positionFixed=({nextX},{nextY},{nextZ}) result=unit-impact");
                ResolveMonsterAttackDamage(monster, target, pending.DistF32, pending.Marker, $"{pending.Source}-projectile-impact", false);
                return;
            }

            WorldCollision collision = WorldCollision.Instance;
            if (collision.TryGetPointBlockerFixed(pending.ZoneName, pending.InstanceKey, nextX, nextY, nextZ, UnitMover.Fixed, out _)
                || (WeaponUseRuntime.ResolveProjectileGroundZFixed(pending.ZoneName, pending.InstanceKey, previousX, previousY, previousZ, out int startTerrainZ, out _, describe: false)
                    && WeaponUseRuntime.ResolveProjectileGroundZFixed(pending.ZoneName, pending.InstanceKey, nextX, nextY, nextZ, out int endTerrainZ, out _, describe: false)
                    && (previousZ <= startTerrainZ) != (nextZ <= endTerrainZ)))
            {
                RemoveMonsterProjectileAt(projectileIndex, pending);
                return;
            }

            pending.CurrentFixedX = nextX;
            pending.CurrentFixedY = nextY;
            pending.CurrentFixedZ = nextZ;
        }

        private CombatTarget FindMonsterProjectileEndpointTarget(PendingMonsterProjectileImpact pending, int nextX, int nextY, int nextZ)
        {
            int scanRadius = pending.ProjectileSizeF32 + 0x1e00;
            long scanRadiusSquared = ((long)scanRadius * scanRadius) >> 8;
            CombatTarget closest = null;
            long closestDistanceSquared = long.MaxValue;
            foreach (CombatTarget candidate in GetCombatTargetsInEntityOrder())
            {
                if (!TryTestMonsterProjectileEndpointCandidate(pending, candidate, (nextX, nextY, nextZ), scanRadiusSquared,
                    false, out long distanceSquared))
                    continue;
                if (distanceSquared < closestDistanceSquared
                    || (distanceSquared == closestDistanceSquared && (closest == null || candidate.EntityId < closest.EntityId)))
                {
                    closest = candidate;
                    closestDistanceSquared = distanceSquared;
                }
            }
            return closest;
        }

        private static bool HasMatchingOwnedProjectileFilter(PendingMonsterProjectileImpact pending, CombatTarget candidate)
        {
            return pending.ProjectileFilter != -1
                && pending.Monster.Summoner is { } owner
                && candidate.Monster is { UnitDescProjectileFilter: not -1 } henchman
                && ReferenceEquals(owner, henchman.Summoner)
                && (pending.ProjectileFilter & henchman.UnitDescProjectileFilter) != 0;
        }

        private bool TryTestMonsterProjectileEndpointCandidate(
            PendingMonsterProjectileImpact pending, CombatTarget candidate, (int X, int Y, int Z) endpoint,
            long scanRadiusSquared, bool requireNewContact, out long distanceSquared)
        {
            distanceSquared = 0;
            if (candidate.EntityId == 0 || candidate.EntityId == pending.Monster.EntityId
                || !candidate.HasUnitState || !candidate.IsAlive || candidate.CurrentHPWire == 0
                || !string.Equals(RoomRuntime.NormalizeInstanceKey(candidate.InstanceKey), pending.InstanceKey, StringComparison.OrdinalIgnoreCase)
                || !HasActiveMonsterTargetFlags(candidate))
                return false;
            if (!IsMonsterTargetEnemy(pending.Monster, candidate)
                && (requireNewContact || !HasMatchingOwnedProjectileFilter(pending, candidate)))
                return false;

            ResolveMonsterActionTargetPositionFixed(candidate, out int candidateX, out int candidateY, out int candidateZ);
            int radius;
            if (candidate.Monster is Monster candidateMonster)
            {
                if (!IsProjectileUnitHittableMonster(candidateMonster))
                    return false;
                TryPeekMonsterClientVisiblePositionFixed(candidateMonster, 0, out candidateX, out candidateY, out candidateZ);
                radius = ResolveProjectileUnitCollisionRadiusF32(candidateMonster);
            }
            else
                radius = ResolvePlayerUnitBehaviorRadiusF32(candidate.PlayerState);
            distanceSquared = ProjectileFinderDistanceSqFixed8(candidateX, candidateY, candidateZ, endpoint.X, endpoint.Y, endpoint.Z);
            if (distanceSquared > scanRadiusSquared)
                return false;
            int hitRadius = WeaponUseRuntime.ProjectileCollisionRadiusF32(radius, pending.ProjectileSizeF32);
            if (!WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(endpoint.X, endpoint.Y, candidateX, candidateY, hitRadius, out _))
                return false;
            return !requireNewContact || !WeaponUseRuntime.TestProjectilePointUnitCollisionFixed(
                pending.CurrentFixedX, pending.CurrentFixedY, candidateX, candidateY, hitRadius, out _);
        }
    }
}
