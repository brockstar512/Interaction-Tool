using UnityEngine;
using UnityEngine.InputSystem;
using IT.Boot;
using IT.Player.Control;

namespace IT.Presentation
{
    // 4.6.2 R2 (OQ-A ruled IN; DD1/DD2/DQ-7): the pause menu — a Surface-2 CONTENT
    // PROVIDER (no new window class, DD1) living on PresentationRoot beside the
    // ScreenPromptModule (scene-local: pause state dies with its scene, the DD5
    // disposition). DUAL FREEZE (DQ-7): players via the DD2 Paused state, world via
    // timeScale = 0 (BombTimer is scaled — R0 G2 — so fuses hold free); prompt
    // tweens run UNSCALED (4.6.1 UiTween), so the menu animates while the world
    // holds. DQ-6: any PAIRED device may open (keyboard Escape / pad Start); the
    // OPENER'S device navigates (routed to the window below).
    //
    // Known accepted edge (recorded): game-over PREEMPTS an open pause without
    // closing it (DQ-5(iii)) — timeScale stays 0 under the game-over screen (the
    // world staying frozen there is fine); Continue reloads through Boot, whose
    // timeScale belt restores 1 (the DD5 ratified home — B-3's runtime half).
    public class PauseMenu : MonoBehaviour
    {
        bool _open;
        float _savedTimeScale = 1f;
        InputDevice _opener;
        // IO.1 Part D (OQ-D1/D2): the PAUSED request this menu last showed — the identity
        // guard for Start/Escape close (only while it is the screen's CURRENT request).
        PromptRequest _request;
        // IO.1 Part A: the keyboard→pad cycle is armed (the roster holds the claim hook).
        bool _armed;
        InputDevice _armOldDevice;

        void Update()
        {
            if (!_open)
            {
                TryOpenFromInput();
                return;
            }
            // DD2/B-16 (owner row): re-assert freeze while open — a wrapper
            // RePair'd mid-pause lands Active via Resume; the still-open menu
            // re-freezes it (PauseFreeze is idempotent and Active-only).
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) return;
            foreach (var w in roster.Wrappers)
                if (w != null && w.State == WrapperState.Active) w.PauseFreeze();

            var module = GetComponent<ScreenPromptModule>();
            var current = module != null ? module.CurrentRequest : null;

            // IO.1 Part A (S-A4): GAME OVER preempts the open menu without closing it — the arm
            // ends there. The roster also drops a claim whose target is gone (§2.1 case 6).
            if (_armed && current != null && current.Priority == PromptPriority.GameOver)
                Disarm("game over");
            if (_armed && !roster.CycleClaimArmed) _armed = false;   // the roster dropped it (logged there)

            // IO.1 Part D (PM-1; OQ-D1/D2/D3 ruled): Start/Escape from ANY PAIRED device closes the
            // menu — only while the PAUSED request is the CURRENT one (S-D1: not under GAME OVER,
            // a toast, or a debug page). An unowned device never closes (S-D2: B-5's reject stands).
            // A device seated THIS frame is skipped (S-D3): a cycle-claiming Start must not also
            // close. The press that opened the menu was read on an earlier frame, and a closing
            // press is not re-read by TryOpenFromInput (next frame, wasPressedThisFrame false: S-D4).
            if (_request == null || !ReferenceEquals(current, _request)) return;
            InputDevice closer = null;
            var kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame && Owned(roster, kb) && !roster.SeatedThisFrame(kb))
                closer = kb;
            else
                foreach (var w in roster.Wrappers)
                    if (w != null && w.PairedDevice is Gamepad pad && pad.startButton.wasPressedThisFrame
                        && !roster.SeatedThisFrame(pad))
                    {
                        closer = pad;
                        break;
                    }
            if (closer == null) return;
            Debug.Log($"[Pause] closed by '{PlayerWrapper.DeriveDeviceId(closer)}' (Start/Escape)");
            module.DismissCurrent();
            Close("close");
        }

        void OnDestroy()
        {
            // IO.1 Part A (S-A4): the menu is scene-local; never leave a claim hook on the
            // persistent roster (OnSceneBoundary clears it too, as a belt).
            if (_armed) PlayerRoster.TryGetInstance()?.DisarmCycleClaim();
        }

        void Disarm(string reason)
        {
            if (!_armed) return;
            _armed = false;
            _armOldDevice = null;
            PlayerRoster.TryGetInstance()?.DisarmCycleClaim();
            Debug.Log($"[Pause] P1 device cycle disarmed ({reason})");
        }

        // DQ-6: only a PAIRED device opens pause. With no wrappers (Title, boot)
        // this is inert — no paired devices exist to open it.
        void TryOpenFromInput()
        {
            if (IT.Segments.LocationTransporter.InFlight) return;   // 5.4 R3 (DD5): no pause mid-transition (ignored, not queued)
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null || roster.Wrappers.Count == 0) return;
            var kb = Keyboard.current;
            // 4.6.2 R6.3 (ruling 3): skip a device seated THIS frame — its Start/Escape press
            // was the join/seat press and is consumed (one-frame; see PlayerRoster.MarkSeated).
            if (kb != null && kb.escapeKey.wasPressedThisFrame && Owned(roster, kb) && !roster.SeatedThisFrame(kb))
            {
                Open(kb);
                return;
            }
            foreach (var w in roster.Wrappers)
                if (w != null && w.PairedDevice is Gamepad pad && pad.startButton.wasPressedThisFrame
                    && !roster.SeatedThisFrame(pad))
                {
                    Open(pad);
                    return;
                }
        }

        static bool Owned(PlayerRoster roster, InputDevice device)
        {
            foreach (var w in roster.Wrappers)
                if (w != null && w.OwnsDevice(device)) return true;
            return false;
        }

        void Open(InputDevice opener)
        {
            var screen = SystemsRoot.Instance != null && SystemsRoot.Instance.Presentation != null
                ? SystemsRoot.Instance.Presentation.Screen : null;
            if (screen == null)
            {
                Debug.LogWarning("[Pause] no Screen module — cannot pause.");
                return;
            }
            _open = true;
            _opener = opener;
            _savedTimeScale = Time.timeScale;
            Time.timeScale = 0f;                       // DQ-7 world half
            var roster = PlayerRoster.TryGetInstance();
            if (roster != null)
            {
                foreach (var w in roster.Wrappers) w?.PauseFreeze();   // DQ-7 player half (DD2)
                // 4.6.2 R3 (DD3/DQ-6 cession): the menu owns the gate while open.
                roster.JoinPolicy = MenuGatePolicy.Instance;
            }
            // Opener-device navigation (DQ-6): sibling access is presentation-
            // internal wiring, not a coordinator bypass — Enqueue still routes
            // through the registered handle above.
            GetComponent<ScreenPromptModule>()?.SetNavigationDevice(opener);
            Debug.Log($"[Pause] opened by '{PlayerWrapper.DeriveDeviceId(opener)}' — timeScale {_savedTimeScale}→0, players frozen");
            ShowMenu(screen);
        }

        void ShowMenu(IScreenPromptModule screen)
        {
            _request = BuildMenu();
            screen.Enqueue(_request);
        }

        // IO.1 Part A: the menu content, built without touching the queue, so a claim can
        // reshow IN PLACE (ReplaceCurrent) instead of enqueueing a duplicate.
        PromptRequest BuildMenu()
        {
            var roster = PlayerRoster.TryGetInstance();
            var options = new System.Collections.Generic.List<(string, System.Action)>
            {
                ("Resume", () => Close("resume")),
            };

            // 4.6.2 R4 (OQ-D(i) ruled): "P1 Input Device" cycles keyboard↔pad. The
            // choice persists as SessionInfo.PreferredPrimaryDevice (DD5 justified
            // survivor). Shown only when P1 exists AND an alternative device does.
            var p1 = FindWrapper(roster, "P1");
            if (p1 != null && CycleTarget(roster, p1) != null)
                options.Add(($"P1 Input Device: {(p1.PairedDevice is Gamepad ? "Gamepad" : "Keyboard")}{(_armed ? " (press a button on the pad)" : "")}", () =>
                {
                    // IO.1 Part A (D-1, ruled): keyboard → pad is PRESS-BASED. Choosing the item
                    // ARMS; the first new press from an unowned pad claims P1 (PlayerRoster
                    // RouteUnpairedActivity), and OnCycleClaimed finishes. Re-choosing while armed
                    // keeps it armed. Pad → keyboard stays the Keyboard.current lookup below.
                    if (!(p1.PairedDevice is Gamepad))
                    {
                        if (!_armed)
                        {
                            _armed = true;
                            _armOldDevice = p1.PairedDevice;
                            roster.ArmCycleClaim(p1, OnCycleClaimed);
                            Debug.Log("[Pause] P1 device cycle armed — waiting for a pad press");
                        }
                        var sa = SystemsRoot.Instance?.Presentation?.Screen;
                        if (sa != null) ShowMenu(sa);   // reshow with the armed label + body line
                        return;
                    }
                    var target = CycleTarget(roster, p1);
                    if (target == null) return;   // vanished between render and press
                    var oldDevice = p1.PairedDevice;      // 5.4 R6 sweep fix: captured BEFORE RePair drops it
                    p1.RePair(target);            // Resume()s — the open menu's Update re-freezes (B-16 shape)
                    roster.BackfillDeviceMap(p1); // R3 seam fix's second caller
                    // 5.4 R6 sweep (owner-authorized, soft-lock fix): navigation ownership was
                    // bound at Open and never rebound, so a keyboard-opened menu cycled to a
                    // pad left the pad unable to navigate (pad-only player stranded). Rebind
                    // ONLY if P1's old device opened the menu; another slot's menu is untouched.
                    // Also keeps _opener right for the Leave owner lookup below.
                    RebindIfOpener(oldDevice, target);
                    SessionInfo.PreferredPrimaryDevice = target is Gamepad ? "gamepad" : "keyboard";
                    Debug.Log($"[Pause] P1 re-paired to '{PlayerWrapper.DeriveDeviceId(target)}' — preference saved ('{SessionInfo.PreferredPrimaryDevice}')");
                    var s = SystemsRoot.Instance?.Presentation?.Screen;
                    if (s != null) ShowMenu(s);   // reshow with the updated label (TitleScreen pattern)
                }));

            // 4.6.2 R4 (§9.2 landing; §5.E): Leave is JOINER-ONLY and offered to the
            // OPENER only (DQ-6: the opener's device navigates — leave applies to the
            // player driving the menu; another joiner opens their own pause to leave).
            // Dead-refusal (§7.2) is enforced at the roster entry; the item also
            // hides then, matching the game-over screen's fixed Continue+Quit set.
            var opener = OwnerOf(roster, _opener);
            if (opener != null && opener.PlayerId != "P1" && opener.State != WrapperState.Dead)
                options.Add(($"Leave Game ({opener.PlayerId})", () =>
                {
                    Close("other item");           // unpause everyone first…
                    roster?.Leave(opener);         // …then the §5.D-preserving exit
                }));

            return new PromptRequest
            {
                Title = "PAUSED",
                Body = _armed ? "Press a button on the pad to switch P1 to it." : "",
                Options = options.ToArray(),
            };
        }

        // IO.1 Part A: the roster has already RePair'd P1 to the pressed pad, back-filled the
        // device map, consumed the press (MarkSeated) and logged the claim. The menu finishes:
        // nav rebind (if P1's old device opened the menu), preference, reshow in place.
        void OnCycleClaimed(InputDevice pad)
        {
            var oldDevice = _armOldDevice;
            _armed = false;
            _armOldDevice = null;
            Debug.Log("[Pause] P1 device cycle disarmed (claimed)");
            RebindIfOpener(oldDevice, pad);
            SessionInfo.PreferredPrimaryDevice = "gamepad";
            Debug.Log($"[Pause] P1 re-paired to '{PlayerWrapper.DeriveDeviceId(pad)}' — preference saved ('{SessionInfo.PreferredPrimaryDevice}')");
            // Reshow IN PLACE, only if the PAUSED request is still current (the claim arrives from
            // input routing, outside Choose, so a plain Enqueue would queue a duplicate behind it).
            var module = GetComponent<ScreenPromptModule>();
            if (module == null || !ReferenceEquals(module.CurrentRequest, _request)) return;
            var next = BuildMenu();
            if (module.ReplaceCurrent(_request, next)) _request = next;
        }

        void RebindIfOpener(InputDevice oldDevice, InputDevice target)
        {
            if (oldDevice != null && ReferenceEquals(_opener, oldDevice))
            {
                _opener = target;
                GetComponent<ScreenPromptModule>()?.SetNavigationDevice(target);
            }
        }

        static PlayerWrapper FindWrapper(PlayerRoster roster, string id)
        {
            if (roster == null) return null;
            foreach (var w in roster.Wrappers)
                if (w != null && w.PlayerId == id) return w;
            return null;
        }

        static PlayerWrapper OwnerOf(PlayerRoster roster, InputDevice device)
        {
            if (roster == null || device == null) return null;
            foreach (var w in roster.Wrappers)
                if (w != null && w.OwnsDevice(device)) return w;
            return null;
        }

        // The cycle's destination: P1 on keyboard → first pad NOT owned by anyone;
        // P1 on pad → the keyboard, if unowned. Null = no legal target (item hidden).
        static InputDevice CycleTarget(PlayerRoster roster, PlayerWrapper p1)
        {
            if (p1.PairedDevice is Gamepad)
            {
                var kb = Keyboard.current;
                return kb != null && OwnerOf(roster, kb) == null ? kb : null;
            }
            foreach (var pad in Gamepad.all)
                if (OwnerOf(roster, pad) == null) return pad;
            return null;
        }

        void Close(string reason)
        {
            Disarm(reason);                            // IO.1 Part A (S-A4): every exit disarms
            _open = false;
            var roster = PlayerRoster.TryGetInstance();
            if (roster != null)
            {
                foreach (var w in roster.Wrappers) w?.PauseThaw();     // thaws ONLY Paused
                // 4.6.2 R3 (GATE DEFAULT, owner-stated): the menu restores Open on close.
                roster.JoinPolicy = OpenJoinPolicy.Instance;
            }
            Time.timeScale = _savedTimeScale;          // restore VERBATIM (B-1 evidence)
            GetComponent<ScreenPromptModule>()?.SetNavigationDevice(null);
            Debug.Log($"[Pause] closed — timeScale restored to {_savedTimeScale}");
        }
    }
}
