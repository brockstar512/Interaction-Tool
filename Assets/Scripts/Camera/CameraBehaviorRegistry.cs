using System;
using System.Collections.Generic;
using UnityEngine;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>
    /// Epic 6 Story 6.1: mode → behavior class, filled once from <see cref="CameraBehaviorAttribute"/>
    /// on every <see cref="ICameraBehavior"/> in the assembly. The controller asks this; it never
    /// switches on <see cref="CameraMode"/> itself (S-2).
    /// </summary>
    public static class CameraBehaviorRegistry
    {
        struct Entry
        {
            public Type Behavior;
            public Type Settings;
        }

        static Dictionary<CameraMode, Entry> _map;

        static Dictionary<CameraMode, Entry> Map
        {
            get
            {
                if (_map == null) Build();
                return _map;
            }
        }

        static void Build()
        {
            _map = new Dictionary<CameraMode, Entry>();
            foreach (var type in typeof(ICameraBehavior).Assembly.GetTypes())
            {
                if (type.IsAbstract || type.IsInterface || !typeof(ICameraBehavior).IsAssignableFrom(type)) continue;
                foreach (CameraBehaviorAttribute attr in type.GetCustomAttributes(typeof(CameraBehaviorAttribute), false))
                {
                    if (_map.TryGetValue(attr.Mode, out var existing))
                    {
                        Debug.LogWarning($"[Camera] two behaviors claim mode {attr.Mode}: {existing.Behavior.Name} and {type.Name} — the first stays.");
                        continue;
                    }
                    _map[attr.Mode] = new Entry { Behavior = type, Settings = attr.SettingsType };
                }
            }
        }

        /// <summary>A new behavior for the mode, or null when no behavior is built for it yet.</summary>
        public static ICameraBehavior Create(CameraMode mode)
            => Map.TryGetValue(mode, out var e) ? (ICameraBehavior)Activator.CreateInstance(e.Behavior) : null;

        /// <summary>The settings class a segment in this mode carries, or null.</summary>
        public static Type SettingsTypeFor(CameraMode mode)
            => Map.TryGetValue(mode, out var e) ? e.Settings : null;
    }
}
