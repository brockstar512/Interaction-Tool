using UnityEngine;
using UnityEngine.InputSystem;
using IT.Player.Control;

namespace IT.Player.Status
{
    // DEBUG (owner-ruled 2026-12-14, built at Story 5.5 R1 ruling OQ-R1-2; remove pre-ship with the
    // H/K/J/P/O/F/G/N keys). ONE key set plus a target selector: T cycles the target
    // All → P1 → P2 → … → P{maxPlayers} → All. DEFAULT All, so every per-player debug key behaves
    // exactly as before until T is pressed. The target is drawn on screen and logged with each action.
    //
    // Debug code, NOT input code (owner, 2026-12-16): it polls Keyboard.current like the keys it
    // filters, and never touches pairing, InputUser, join policies or the pause path.
    // Hosted on SystemsRoot (DDOL), so the chosen target survives scene loads.
    public class DebugKeyTarget : MonoBehaviour
    {
        // null = All. Otherwise a slot id ("P1", "P2", …).
        public static string Target { get; private set; }

        public static string Label => Target ?? "All";

        // True when a debug key action should run on this wrapper. All matches everyone (the
        // pre-selector behaviour, including a null wrapper); a slot matches only that wrapper.
        public static bool Matches(PlayerWrapper w)
            => Target == null || (w != null && w.PlayerId == Target);

        // One line per action per affected player: "[DebugKeys] K → P2 (target P2)".
        public static void LogAction(string key, PlayerWrapper w)
            => Debug.Log($"[DebugKeys] {key} → {(w != null ? w.PlayerId : "?")} (target {Label})");

        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null || !kb.tKey.wasPressedThisFrame) return;

            int max = IT.Boot.SystemsRoot.Instance?.Config?.MaxPlayers ?? IT.Core.Config.GameConfig.FallbackMaxPlayers;
            int next = Target == null ? 1 : int.Parse(Target.Substring(1)) + 1;
            Target = next > max ? null : $"P{next}";
            Debug.Log($"[DebugKeys] target → {Label}");
        }

        void OnGUI()
        {
            const float w = 170f, h = 24f;
            GUI.Box(new Rect(Screen.width - w - 8f, 8f, w, h), $"Debug keys (T): {Label}");
        }
    }
}
