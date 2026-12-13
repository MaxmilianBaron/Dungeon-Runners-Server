using System;
using System.Collections.Generic;
using DungeonRunners.Data;

namespace DungeonRunners.Networking
{
    // One id identifies one manipulator on the client and on the server.
    // Saved bindings take precedence over the initial two skills of each class.
    internal sealed class SkillSlotMap
    {
        private readonly Dictionary<string, uint> _bindings = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<uint> _reserved = new();
        private uint _next = 200;

        internal SkillSlotMap(string className, IEnumerable<HotbarSlotEntry> saved)
        {
            if (saved != null)
            {
                foreach (var binding in saved)
                {
                    if (binding == null || string.IsNullOrWhiteSpace(binding.skill)
                        || _bindings.ContainsKey(binding.skill) || !_reserved.Add(binding.slot))
                        continue;
                    _bindings.Add(binding.skill, binding.slot);
                }
            }

            string profession = className ?? string.Empty;
            if (profession.Contains("fight", StringComparison.OrdinalIgnoreCase)
                || profession.Contains("warrior", StringComparison.OrdinalIgnoreCase))
            {
                AddDefault("skills.generic.Stomp", 100);
                AddDefault("skills.generic.Butcher", 105);
            }
            else if (profession.Contains("ranger", StringComparison.OrdinalIgnoreCase))
            {
                AddDefault("skills.generic.PoisonBlastRadius", 100);
                AddDefault("skills.generic.PoisonShot", 105);
            }
            else
            {
                AddDefault("skills.generic.ShadowLightning", 100);
                AddDefault("skills.generic.FireBolt", 105);
            }
        }

        private void AddDefault(string skill, uint slot)
        {
            if (!_bindings.ContainsKey(skill) && _reserved.Add(slot))
                _bindings.Add(skill, slot);
        }

        internal uint Assign(string skill)
        {
            if (_bindings.Remove(skill, out uint slot)) return slot;
            while (_reserved.Contains(_next)) _next++;
            return _next++;
        }
    }
}
