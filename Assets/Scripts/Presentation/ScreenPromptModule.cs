using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;   // 4.6.2 R6.1: _navDevice/SetNavigationDevice use InputDevice unqualified (the Session Z gate's CS0246 pair)
using UnityEngine.UI;

namespace IT.Presentation
{
    // 4.6.1 (DD3, constraint 3 + DQ-5 ruled): THE Surface-2 module — one reused
    // window, content-injected, auto-sizing (stock VerticalLayoutGroup +
    // ContentSizeFitter per the R2 spike facts: nested control works, ForceRebuild
    // is synchronous, the fitter drives sizeDelta so size changes tween on
    // sizeDelta). Queue semantics per DQ-5(iii): GameOver PREEMPTS and CLEARS,
    // everything else FIFO. ALL UI code-built (OQ-G(3) — reskin = named debt).
    //
    // v1 INPUT: options select via number keys 1..5 (collision-checked: digits
    // 1-5 are free; 0/6-9 are harness keys) read from Keyboard.current — the
    // debug-keys pattern. Device-routed menu navigation is 4.6.2's (DQ-6);
    // gameplay keys stay live under an open prompt until the pause story lands.
    public class ScreenPromptModule : MonoBehaviour, IScreenPromptModule
    {
        readonly List<PromptRequest> _queue = new();
        PromptRequest _current;

        // 4.6.2 R2 (DQ-6 ruled: the OPENER'S device navigates; OQ-E ruled: direct
        // per-device polling, no .inputactions touch — actions migration is named
        // M4 debt): while set, THIS device's dpad moves a highlight and south
        // selects. Digits 1-5 remain the ratified keyboard fallback. Other paired
        // devices deliberately do NOT navigate (only _navDevice is polled).
        InputDevice _navDevice;
        int _highlight;
        internal void SetNavigationDevice(InputDevice device) => _navDevice = device;

        RectTransform _window;
        CanvasGroup _group;
        Text _title;
        Text _body;
        readonly List<Text> _optionRows = new();
        const float TweenSeconds = 0.15f;
        const float ContentWidth = 420f;

        public void Enqueue(PromptRequest request)
        {
            if (request == null) return;
            if (request.Priority == PromptPriority.GameOver)
            {
                _queue.Clear();                 // DQ-5(iii): preempt + clear
                ShowNow(request);
                return;
            }
            // Clean-up rung S8-3: a keyed request already showing or queued is not queued again.
            if (request.DedupeKey != null
                && ((_current != null && _current.DedupeKey == request.DedupeKey)
                    || _queue.Exists(q => q.DedupeKey == request.DedupeKey)))
            {
                Debug.Log($"[ScreenPrompt] duplicate dropped ('{request.DedupeKey}')");
                return;
            }
            if (_current == null) ShowNow(request);
            else _queue.Add(request);
        }

        // Clean-up rung S8-5: the ONE dequeue (DismissCurrent and Choose both use it). Skips a
        // queued request whose StillValid() is false, then shows the next, or closes the window.
        void ShowNextQueued()
        {
            while (_queue.Count > 0)
            {
                var next = _queue[0];
                _queue.RemoveAt(0);
                if (next.StillValid != null && !next.StillValid())
                {
                    Debug.Log($"[ScreenPrompt] queued '{next.DedupeKey ?? next.Body}' dropped — no longer applies");
                    continue;
                }
                ShowNow(next);
                return;
            }
            StopAllCoroutines();
            StartCoroutine(CloseRoutine());
        }

        // 4.6.2 R5 (OQ-F(i)): unscaled show-timestamp for the toast auto-dismiss.
        float _shownAtUnscaled;

        void ShowNow(PromptRequest request)
        {
            bool wasOpen = _current != null;
            _current = request;
            _shownAtUnscaled = Time.unscaledTime;
            if (_window == null) BuildWindow();

            Vector2 oldSize = _window.sizeDelta;
            _title.text = request.Title ?? "";
            _body.text = request.Body ?? "";
            _highlight = 0;              // R2: fresh content, highlight to the top
            RenderOptions();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_window);   // spike (ii): synchronous
            Vector2 newSize = _window.sizeDelta;

            StopAllCoroutines();
            _window.gameObject.SetActive(true);
            if (!wasOpen)
            {
                _group.alpha = 0f;
                _window.localScale = Vector3.one * 0.8f;
                StartCoroutine(UiTween.Fade(_group, 0f, 1f, TweenSeconds));
                StartCoroutine(UiTween.Scale(_window, Vector3.one * 0.8f, Vector3.one, TweenSeconds));
            }
            else if (newSize != oldSize)
            {
                _window.sizeDelta = oldSize;   // spike (iii): tween sizeDelta old→new
                StartCoroutine(UiTween.Size(_window, oldSize, newSize, TweenSeconds));
            }
        }

        // Debug-menu R2: the current request's identity, so a programmatic
        // dismisser can verify the open prompt is ITS OWN before killing it
        // (D-3: the debug menu must never dismiss the pause menu's prompt).
        internal PromptRequest CurrentRequest => _current;

        // Debug-menu R2: programmatic dismiss — closes the current prompt WITHOUT
        // invoking any option callback; the queue advances exactly as after a
        // choice (the F9 page-cycle's advance/close mechanism).
        // IO.1 Part A: replace the CURRENT prompt in place (no close/reopen fade), only if it is
        // still the caller's own request (the D-3 identity rule). Used by the pause menu to reshow
        // after a cycle claim, which arrives from input routing, outside Choose. Returns false
        // (nothing changed) if another prompt is current.
        internal bool ReplaceCurrent(PromptRequest expected, PromptRequest next)
        {
            if (next == null || _current == null || !ReferenceEquals(_current, expected)) return false;
            ShowNow(next);
            return true;
        }

        internal void DismissCurrent()
        {
            if (_current == null) return;
            _current = null;
            ShowNextQueued();
        }

        void Choose(int index)
        {
            var chosen = _current;
            if (chosen?.Options == null || index >= chosen.Options.Length) return;
            _current = null;
            chosen.Options[index].onChosen?.Invoke();
            if (_current != null) return;      // the callback enqueued/preempted — it already owns the window
            ShowNextQueued();
        }

        System.Collections.IEnumerator CloseRoutine()
        {
            yield return StartCoroutine(UiTween.Fade(_group, 1f, 0f, TweenSeconds));
            _window.gameObject.SetActive(false);
        }

        void Update()
        {
            PollBootNotices();
            if (_current == null) return;

            // 4.6.2 R5 (OQ-F(i)): toast auto-dismiss — UNSCALED (runs while paused,
            // the B-13 evidence), auto-selects option 0 through the normal Choose
            // flow so the queue advances exactly as a real press would.
            if (_current.AutoDismissSeconds > 0f
                && Time.unscaledTime - _shownAtUnscaled >= _current.AutoDismissSeconds)
            {
                Choose(0);
                if (_current == null) return;
            }

            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return;
            if (kb.digit1Key.wasPressedThisFrame) Choose(0);
            else if (kb.digit2Key.wasPressedThisFrame) Choose(1);
            else if (kb.digit3Key.wasPressedThisFrame) Choose(2);
            else if (kb.digit4Key.wasPressedThisFrame) Choose(3);
            else if (kb.digit5Key.wasPressedThisFrame) Choose(4);

            if (_current == null) return;   // a digit choice closed the window

            // IO.1 Part F (DD-F1, OQ-C3 ruled (i)): a PadNavigable prompt (Title, slot picker,
            // GAME OVER) is driven by ANY gamepad's NEW dpad/South press: the pad that pressed,
            // never Gamepad.current (a stale instance never presses, so it is never chosen).
            // Evaluated BEFORE _navDevice (S-F2): GAME OVER over a keyboard-opened pause leaves
            // _navDevice = keyboard, and the pad must still drive GAME OVER. Returns after acting,
            // so a choice that shows the next prompt is not re-polled this frame (S-F3).
            if (_current.PadNavigable)
            {
                if (_current.Options == null || _current.Options.Length == 0) return;
                int n = _current.Options.Length;
                foreach (var any in Gamepad.all)
                {
                    if (SeatedNow(any)) continue;   // a seat press is consumed (R6.3 rule)
                    if (any.dpad.down.wasPressedThisFrame) { _highlight = (_highlight + 1) % n; RenderOptions(); return; }
                    if (any.dpad.up.wasPressedThisFrame) { _highlight = (_highlight - 1 + n) % n; RenderOptions(); return; }
                    if (any.buttonSouth.wasPressedThisFrame) { Choose(_highlight); return; }
                }
                return;
            }

            // 4.6.2 R2 (DQ-6): opener-device navigation — dpad moves the
            // highlight, south selects. Only the routed device is polled.
            // IO.1 Part A (DD-A2, S-A3): skip the routed pad on the frame the roster seated it —
            // the press that CLAIMED it in the P1 device cycle must not also pick a menu option.
            if (_navDevice is UnityEngine.InputSystem.Gamepad pad && _current?.Options != null && !SeatedNow(pad))
            {
                int count = _current.Options.Length;
                if (count == 0) return;
                if (pad.dpad.down.wasPressedThisFrame) { _highlight = (_highlight + 1) % count; RenderOptions(); }
                else if (pad.dpad.up.wasPressedThisFrame) { _highlight = (_highlight - 1 + count) % count; RenderOptions(); }
                else if (pad.buttonSouth.wasPressedThisFrame) Choose(_highlight);
            }
        }

        // 4.6.2 R2: option rows in one place — ShowNow's content fill and the
        // highlight redraw share it. The "▶ " marker renders only while a
        // navigation device is routed (keyboard-only prompts look as before).
        void RenderOptions()
        {
            var request = _current;
            if (request == null) return;
            for (int i = 0; i < _optionRows.Count; i++)
            {
                bool used = request.Options != null && i < request.Options.Length;
                _optionRows[i].gameObject.SetActive(used);
                if (used)
                    _optionRows[i].text = $"{((_navDevice != null || request.PadNavigable) && i == _highlight ? "▶ " : "")}{i + 1}) {request.Options[i].label}";
            }
        }

        // IO.1: the roster's one-frame seat record (4.6.2 R6.3 MarkSeated). Read-only.
        static bool SeatedNow(InputDevice device)
            => IT.Player.Control.PlayerRoster.TryGetInstance()?.SeatedThisFrame(device) ?? false;

        // 4.6.1 R5 (DD7 + OQ-E): boot/restore notices POLL here because module
        // lifetime vs restore timing is unordered (ApplyLevelBaseline runs a frame
        // after scene load — a Start-time check could race it). Consume-on-read.
        void PollBootNotices()
        {
            // 4.6.1 R6.1 (Session A defect, consumption half — belt for BOTH fixes
            // above): only the REGISTERED module may consume boot notices. An
            // unregistered module (ordering accident, future stray root) must never
            // eat a notice it cannot reliably present — consume-then-die was the
            // observed failure.
            var coordinator = IT.Boot.SystemsRoot.Instance != null
                ? IT.Boot.SystemsRoot.Instance.Presentation : null;
            if (coordinator == null || !ReferenceEquals(coordinator.Screen, this)) return;

            if (IT.Boot.SessionInfo.ConsumeLoadFailedNotice())
                Enqueue(new PromptRequest
                {
                    Title = "Save Data Damaged",
                    Body = "Your save could not be read — started fresh. A backup of the damaged file was kept.",
                    Options = new (string, System.Action)[] { ("OK", () => { }) },
                });
            if (IT.Boot.SessionInfo.ConsumeRestoreDegraded())
                Enqueue(new PromptRequest
                {
                    Title = "Restore Incomplete",
                    // SV-1 B-7 (owner OQ-R1-2, 2026-12-19): the 4.6.1 R5 text ("saving will keep it that way")
                    // is no longer true — unloaded items are carried through every save (SV-1 Part B).
                    Body = "Some items could not be loaded. They are kept in your save and will come back when the game can load them.",
                    Options = new (string, System.Action)[] { ("OK", () => { }) },
                });
        }

        // ── code-built window (OQ-G(3); layout per spike facts) ────────────────
        void BuildWindow()
        {
            var root = GetComponentInParent<PresentationRoot>();
            var canvas = root != null ? root.ScreenCanvas : GetComponentInParent<Canvas>();

            var windowGo = new GameObject("PromptWindow",
                typeof(RectTransform), typeof(Image), typeof(CanvasGroup),
                typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            windowGo.transform.SetParent(canvas.transform, false);
            _window = (RectTransform)windowGo.transform;
            _window.anchorMin = _window.anchorMax = _window.pivot = new Vector2(0.5f, 0.5f);
            windowGo.GetComponent<Image>().color = new Color(0.08f, 0.08f, 0.12f, 0.92f);
            _group = windowGo.GetComponent<CanvasGroup>();

            var fitter = windowGo.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            var layout = windowGo.GetComponent<VerticalLayoutGroup>();
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            layout.padding = new RectOffset(24, 24, 18, 18);
            layout.spacing = 8f;

            _title = BuildText("Title", 28, FontStyle.Bold);
            _body = BuildText("Body", 18, FontStyle.Normal);
            for (int i = 0; i < 5; i++)   // 5 = the option cap (digits 1-5; saveSlotLimit max)
                _optionRows.Add(BuildText($"Option{i + 1}", 20, FontStyle.Normal));

            _window.gameObject.SetActive(false);
        }

        Text BuildText(string name, int size, FontStyle style)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            go.transform.SetParent(_window, false);
            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = size;
            text.fontStyle = style;
            text.color = Color.white;
            go.GetComponent<LayoutElement>().preferredWidth = ContentWidth;
            return text;
        }
    }
}
