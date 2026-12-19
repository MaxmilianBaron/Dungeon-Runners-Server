using System;
using DungeonRunners.Data;

namespace DungeonRunners.Combat
{
    internal interface IMonsterSkillPlan { }

    internal enum MonsterSkillTarget { Unknown = -1, Self = 0, Friend = 1, Enemy = 2, FriendCorpse = 6 }
    internal enum MonsterSkillUse { Idle = 1, Combat = 2, Both = 3 }

    internal static class MonsterSkillRules
    {
        internal static MonsterSkillTarget ParseTarget(string value)
        {
            if (int.TryParse(value, out int id)) return (MonsterSkillTarget)id;
            if (string.Equals(value, "SELF", StringComparison.OrdinalIgnoreCase)) return MonsterSkillTarget.Self;
            if (string.Equals(value, "FRIEND", StringComparison.OrdinalIgnoreCase)) return MonsterSkillTarget.Friend;
            if (string.Equals(value, "ENEMY", StringComparison.OrdinalIgnoreCase)) return MonsterSkillTarget.Enemy;
            if (string.Equals(value, "FRIENDCORPSE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "FRIEND_CORPSE", StringComparison.OrdinalIgnoreCase))
                return MonsterSkillTarget.FriendCorpse;
            return MonsterSkillTarget.Unknown;
        }

        internal static MonsterSkillUse ParseUse(string value)
        {
            if (int.TryParse(value, out int id)) return (MonsterSkillUse)id;
            if (string.Equals(value, "PEACE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "IDLE", StringComparison.OrdinalIgnoreCase))
                return MonsterSkillUse.Idle;
            return string.Equals(value, "COMBAT", StringComparison.OrdinalIgnoreCase)
                ? MonsterSkillUse.Combat : MonsterSkillUse.Both;
        }

        internal static int HealthRatio(uint currentHPWire, uint maxHPWire)
        {
            if (maxHPWire == 0)
                return int.MaxValue;
            return (int)Math.Min(int.MaxValue, ((ulong)currentHPWire << 8) / maxHPWire);
        }

        internal static bool PassesHealthLimit(uint currentHPWire, uint maxHPWire, bool hasLimit, int limitF32)
        {
            if (!hasLimit)
                return true;
            return HealthRatio(currentHPWire, maxHPWire) <= Math.Max(0, limitF32);
        }
    }

    public class MonsterActiveSkillRuntime
    {
        public string Path;
        public byte Id = 10;
        public int RangeF32;
        public int SpellUseRangeF32;
        public int InitUseRangeF32 = 64000;
        public int SpellUseMinimumRangeF32 = -1;
        public string TargetType
        {
            get;
            set
            {
                field = value;
                Target = MonsterSkillRules.ParseTarget(value);
            }
        }
        internal MonsterSkillTarget Target { get; private set; } = MonsterSkillTarget.Unknown;
        public GCNode[] TargetUnitTypes = Array.Empty<GCNode>();
        public string SpellUse
        {
            get;
            set
            {
                field = value;
                _use = MonsterSkillRules.ParseUse(value);
            }
        }
        private MonsterSkillUse _use = MonsterSkillUse.Both;

        public bool HasSelfHealthPct;
        public int SelfHealthPctF32;
        public bool HasTargetHealthPct;
        public int TargetHealthPctF32;
        public ushort CooldownTicks;
        public ushort CooldownRemainingTicks;
        public uint CooldownLastTick;
        public ushort DelayBeforeUseTicks;
        public uint ManaCostWire;
        public byte SkillLevel = 1;
        public byte RepeatCount = 1;
        public int AnimationId;
        public int ProfessionTypeMask;
        public string Effect;
        public string CastModifier;
        public bool InstantUse;
        public bool AddModifierWhileClosing;
        public bool InitUseResetsCooldown;
        public bool IsPrimaryAttack;

        // Only a scheduled skill scan can consume delay. Validation during approach cannot.
        internal bool AdvanceSelection(bool idle, uint mana, int healthRatio)
        {
            if (CooldownRemainingTicks != 0 || mana < ManaCostWire)
                return false;
            if ((_use == MonsterSkillUse.Idle && !idle) || (_use == MonsterSkillUse.Combat && idle))
                return false;
            if (DelayBeforeUseTicks == 0)
                return healthRatio <= SelfHealthPctF32;
            DelayBeforeUseTicks--;
            return false;
        }

        internal bool CanPayCost(Monster owner, bool initialized) =>
            owner.SilenceAttributeValue <= 0 && owner.CurrentManaWire >= ManaCostWire
            && (CooldownRemainingTicks == 0 || (initialized && InitUseResetsCooldown));

        // Only the child update owns the tick stamp. Starting a cast during the
        // preceding behavior update must not consume this frame's decrement.
        internal void StartCooldown() => CooldownRemainingTicks = CooldownTicks;

        internal bool AdvanceCooldown(uint tick)
        {
            if (CooldownLastTick == tick) return false;
            CooldownLastTick = tick;
            if (CooldownRemainingTicks == 0) return false;
            CooldownRemainingTicks--;
            return true;
        }
    }
}
