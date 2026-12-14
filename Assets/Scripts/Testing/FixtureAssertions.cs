#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

namespace IT.Testing
{
    // TS.1 R3 (DD4 / DD11, owner-ruled 2026-12-14): the fixture checks. READ-ONLY: nothing
    // here pairs, unpairs, seats or moves anything, and none of it touches PauseMenu,
    // PlayerRoster or LocationTransporter (4.6.2 is open). Each returns pass + a detail string;
    // ScenarioRunner logs, records and fails loud.
    static class FixtureAssertions
    {
        // DD11: the stale-instance condition behind 5.4 D-1. Lists every Gamepad.all entry, then
        // FAILS if two share a non-empty serial OR a non-empty product+manufacturer pair (the
        // 12-13 stale Bluetooth instances had a serial and the live cabled one did not, so
        // serial alone would have missed it). Same-model pads trip it too (OQ-PB4-E): a
        // scenario may set allowSameModelPads to downgrade the PRODUCT match to a warning.
        public static bool GamepadIdentity(bool allowSameModelPads, int maxGamepads, out string detail, out string warning)
        {
            warning = null;
            var sb = new StringBuilder($"Gamepad.all = {Gamepad.all.Count}");
            var serials = new Dictionary<string, int>();
            var products = new Dictionary<string, int>();
            string serialClash = null, productClash = null;
            foreach (var pad in Gamepad.all)
            {
                var d = pad.description;
                sb.Append($" | deviceId={pad.deviceId} serial='{d.serial}' product='{d.product}' manufacturer='{d.manufacturer}' added={pad.added}");
                var serial = (d.serial ?? "").Trim();
                var product = $"{d.product} {d.manufacturer}".Trim();
                if (serial.Length > 0)
                {
                    if (serials.TryGetValue(serial, out var other)) serialClash ??= $"deviceId {other} and {pad.deviceId} share serial '{serial}'";
                    else serials[serial] = pad.deviceId;
                }
                if (product.Length > 0)
                {
                    if (products.TryGetValue(product, out var other)) productClash ??= $"deviceId {other} and {pad.deviceId} share product '{product}'";
                    else products[product] = pad.deviceId;
                }
            }
            detail = sb.ToString();
            if (serialClash != null) { detail = $"{serialClash} — stale-instance condition (restart the editor: sweep protocol). {detail}"; return false; }
            if (productClash != null)
            {
                if (!allowSameModelPads) { detail = $"{productClash} — stale-instance condition or two same-model pads (restart the editor: sweep protocol). {detail}"; return false; }
                warning = $"{productClash} — allowed by allowSameModelPads";
            }
            if (maxGamepads >= 0 && Gamepad.all.Count > maxGamepads)
            {
                detail = $"{Gamepad.all.Count} gamepads present, scenario allows {maxGamepads}. {detail}";
                return false;
            }
            return true;
        }

        public static bool SceneLoadable(string scene, out string detail)
        {
            bool ok = !string.IsNullOrEmpty(scene) && Application.CanStreamedLevelBeLoaded(scene);
            detail = ok ? $"'{scene}' is in Build Settings" : $"startScene '{scene}' is empty or not in Build Settings";
            return ok;
        }

        public static bool LevelConfigPresent(out string detail)
        {
            bool ok = IT.Core.Config.LevelConfig.Resolve() != null;
            detail = ok ? "LevelConfig present" : "no LevelConfig in the scene (legal for the product; the scenario expects one)";
            return ok;
        }

        // Markers register in SpawnMarker.Start — call this a frame or more after the scene loads.
        public static bool Markers(List<string> ids, out string detail)
        {
            var spawn = IT.Boot.SystemsRoot.Instance?.Spawn;
            if (spawn == null) { detail = "no SpawnManager"; return false; }
            var missing = new List<string>();
            foreach (var id in ids)
            {
                bool found = string.IsNullOrEmpty(id) ? spawn.HasMarker : spawn.TryGetNamed(id, out _);
                if (!found) missing.Add(string.IsNullOrEmpty(id) ? "(default)" : id);
            }
            detail = missing.Count == 0 ? $"markers registered: {string.Join(", ", ids)}" : $"markers NOT registered: {string.Join(", ", missing)}";
            return missing.Count == 0;
        }
    }
}
#endif
