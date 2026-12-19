using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;   // PB.4.5 R2.1.1: ButtonControl/StickControl for the join filter
using UnityEngine.InputSystem.Users;
using UnityEngine.SceneManagement;        // PB.4.5 R3: held-state flush at scene boundaries (§7.4)
using IT.Player.Persistence;              // PB.4.5 R3: capture/restore for rejoin-reclaim (§5.D)
using IT.Items;                           // PB.4.5 R3 fix: IItemPrefabProvider lives in IT.Items, not Persistence
using IT.Boot;
using IT.Core.Utilities;
using UnityEngine.InputSystem.LowLevel;

namespace IT.Player.Control
{
    // True-global singleton (C-C) that owns all PlayerWrapper instances up to
    // GameConfig.maxPlayers (architecture D2 / FR-9 / FR-13). Coordinates:
    //   - Press-to-join: InputUser.onUnpairedDeviceUsed → TryJoin
    //   - Hot-unplug:    InputSystem.onDeviceChange (Disconnected) → wrapper.Suspend()
    //   - Reconnect:     InputUser.onChange (DeviceRegained) → wrapper.Resume()
    //   - Re-pair:       onUnpairedDeviceUsed when a wrapper is Suspended → wrapper.RePair()
    public class PlayerRoster : Singleton<PlayerRoster>
    {
        // Set by GameBootstrap (the intended home for Inspector-wired refs, architecture D1).
        // Null in the BootGuard / direct-play path — TryJoin warns and skips, which is fine
        // because press-to-join requires a second device (deferred to Story 7.1 verification).
        public GameObject PlayerPrefab { get; set; }

        [SerializeField] Vector2 _joinOffset = new Vector2(1f, 0f); // Story 7.1 replaces this

        readonly List<PlayerWrapper> _wrappers = new();
        int _maxPlayers = 4;

        public IReadOnlyList<PlayerWrapper> Wrappers => _wrappers;

        public event System.Action<PlayerWrapper> PlayerJoined;
        public event System.Action<PlayerWrapper> PlayerLeft;

        // 4.6.3 (§5.C wire): fired ONLY by Leave() — distinct from PlayerLeft,
        // which fires on EVERY Deregister (death-respawn REBINDs its panel;
        // game-over RETAINS at X0 — §5.C's intentional split). The HUD module's
        // destroy-on-leave subscribes here.
        public event System.Action<PlayerWrapper> PlayerLeftVoluntarily;

        // Set by TryJoin() before Instantiate; cleared by the new wrapper's Awake on read.
        // Null = scene-placed P1 wrapper (auto-pair to keyboard / first gamepad).
        internal static InputDevice PendingJoinDevice;

        // Story PB.4 (DD5 / slot-collision guard): set by SpawnManager before a respawn Instantiate
        // (R3) so the dying player's slot is RESERVED — excluded from fresh allocation until the
        // respawn's Awake consumes it. Mirrors PendingJoinDevice (a pending respawn reserves BOTH
        // the slot and the device). Null = no respawn in flight. At R2 nothing sets it (respawn is
        // R3), so it is always null here and every registration allocates fresh.
        internal static string PendingSlot;

        // PB.4.5 R3 (ruling iii — third of the DD10 threading trio, symmetric with PendingSlot /
        // PendingJoinDevice): held session DTO for a rejoin-reclaim. Set by RouteUnpairedActivity
        // before TryJoin's Instantiate; consumed (and cleared) by the new wrapper's Awake.
        internal static PlayerStateDTO? PendingRestoreDto;

        // Story 5.4 R3 (S-2a ruled): the transition ARRIVAL marker. While set, a wrapper whose
        // Awake finds no threaded PendingJoinDevice does NOT fall back to
        // FirstInputAssignsP1Policy.ConsultAutoPair — it waits device-less Suspended. Without
        // it, a set PreferredPrimaryDevice would auto-pair a captured-Suspended P1 onto the
        // current pad (possibly another player's). SET ONLY by LocationTransporter; cleared at
        // arrival AND in its finally (S2-c: clears even if the transition fails).
        internal static bool SuppressAutoPairForArrival;

        // PB.4.5 R3 (rulings i/§7.4/§7.5): session-scoped structures as roster INSTANCE fields —
        // they die with the SystemsRoot GameObject (= session end). The "future ResetSession()"
        // those rulings reserved LANDED at 4.6.1 R6.2 (in-game restart now exists: Continue /
        // Title→Play): ResetSession() below clears all three on every pass through Boot.
        // R2's Register empty-DeviceId guard is load-bearing for all three.
        readonly Dictionary<string, string> _deviceToSlot = new();          // survives transitions (§7.4)
        readonly Dictionary<string, PlayerStateDTO> _heldByDevice = new();  // flushed at transitions (§7.4 row 2)
        readonly HashSet<string> _gameOverReservedSlots = new();            // §7.3 — permanent for the run

        // PB.4.5 R3: prefab provider for rejoin restores (inventory rebuild, DD8). Null on the
        // production path today (Restore warn+skips items); the harness assigns itself in PB1Test.
        public IItemPrefabProvider RestoreProvider { get; set; }

        // PB.4.5 R3.1: the join gate (owner-ruled shape). Defaults Open; GameBootstrap sets
        // Locked through the boot load; OnSceneBoundary reopens. Gates JOIN only — never re-pair.
        public IJoinPolicy JoinPolicy { get; set; } = OpenJoinPolicy.Instance;

        protected override void Awake()
        {
            base.Awake();
            // 4.6.3 (OQ-C ruled): fallback reads GameConfig.FallbackMaxPlayers — audit #28.
            _maxPlayers = SystemsRoot.Instance?.Config.MaxPlayers ?? IT.Core.Config.GameConfig.FallbackMaxPlayers;
            InputUser.onUnpairedDeviceUsed += OnUnpairedDeviceUsed;
            InputSystem.onDeviceChange += OnDeviceChange;
            InputUser.onChange += OnInputUserChange;
            // PB.4.5 R2 (S1): subscribing alone does NOT arm unpaired-device listening — this
            // counter does (B0 2026-07-30 / PB.4 R7 §6: with it at 0, onUnpairedDeviceUsed
            // never fires and press-to-join is dead). Decremented symmetrically in OnDestroy.
            ++InputUser.listenForUnpairedDeviceActivity;
            // PB.4.5 R2.1 (Path B, owner-ruled): the armed callback did not deliver in-editor
            // (R2 smoke), so drop-in detection listens to the raw event stream instead. The
            // callback stays armed + subscribed — harmless, and the native-InputUser path
            // remains the post-v1 refactor target.
            InputSystem.onEvent += OnInputEvent;
            // PB.4.5 R3 (ruling ii): DEFENSIVE double-hook — either event flushes held DTOs
            // (Clear on an empty dict is a no-op), so §7.4's state-dies-at-transition holds
            // regardless of teardown/first-fire ordering. Slots survive; only held state dies.
            SceneManager.activeSceneChanged += OnSceneBoundary;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        void OnDestroy()
        {
            InputUser.onUnpairedDeviceUsed -= OnUnpairedDeviceUsed;
            InputSystem.onDeviceChange -= OnDeviceChange;
            InputUser.onChange -= OnInputUserChange;
            --InputUser.listenForUnpairedDeviceActivity;   // symmetric with Awake's arm
            InputSystem.onEvent -= OnInputEvent;
            SceneManager.activeSceneChanged -= OnSceneBoundary;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
        }

        void OnSceneBoundary(Scene from, Scene to)
        {
            _heldByDevice.Clear();                    // R3: §7.4 row 2
            // R3.1: transition over → joins reopen. 4.6.2 R3 (DD6-ii, owner-ruled
            // minimal): reopen ONLY from boot's transition lock — a menu-set policy
            // (MenuGatePolicy, reference-distinct by design) must survive the
            // boundary; the menu owns its own restore (GATE DEFAULT).
            if (ReferenceEquals(JoinPolicy, LockedJoinPolicy.Instance))
                JoinPolicy = OpenJoinPolicy.Instance;
            // IO.1 Part A (S-A4 belt): an armed cycle claim never outlives its scene-local menu.
            DisarmCycleClaim();
        }

        // IO.1 Part A (D-1, OQ-A1/DD-A2 ruled): the pause menu's keyboard→pad device cycle is
        // PRESS-BASED. The menu ARMS a claim for P1; the first NEW press from an UNOWNED Gamepad
        // claims P1 (RouteUnpairedActivity below). The pad that pressed is paired, so a stale
        // Gamepad.all instance (the 12-13 D-1 cause) can never be chosen. The roster performs the
        // claim and calls back; the menu does the preference, nav rebind and reshow (the
        // roster never references Presentation). One-shot: cleared on claim, on disarm, and at
        // every scene boundary (no unaudited survivor).
        PlayerWrapper _claimTarget;
        System.Action<InputDevice> _onClaimed;

        internal void ArmCycleClaim(PlayerWrapper target, System.Action<InputDevice> onClaimed)
        {
            _claimTarget = target;
            _onClaimed = onClaimed;
        }

        internal void DisarmCycleClaim()
        {
            _claimTarget = null;
            _onClaimed = null;
        }

        internal bool CycleClaimArmed => _claimTarget != null;

        // 4.6.2 R3: the seam-fix's one write site (also used by R4's re-pair toggle) —
        // never maps an empty DeviceId (the R2 empty-guard discipline).
        internal void BackfillDeviceMap(PlayerWrapper wrapper)
        {
            if (wrapper != null && !string.IsNullOrEmpty(wrapper.DeviceId))
                _deviceToSlot[wrapper.DeviceId] = wrapper.PlayerId;
        }

        // 4.6.2 R5 (OQ-F(i) ruled): reject presentation — a self-dismissing toast
        // through the ONE window (Normal priority: queues behind an open prompt,
        // which is B-4's FIFO fixture; UNSCALED auto-dismiss so it runs while
        // paused). Null-soft, the SpawnManager game-over posture: no Screen
        // module → the warn above stands alone.
        // Clean-up rung S8-3: dedupeKey = the reject reason, so a toast already showing or queued
        // is not queued again. S8-5: stillValid = the reject's cause; the screen module drops a
        // queued toast whose cause no longer holds when it reaches the front (e.g. a policy-locked
        // reject raised under the pause menu, shown only after the menu reopened joining).
        void ShowRejectToast(string text, string dedupeKey, System.Func<bool> stillValid)
        {
            var screen = SystemsRoot.Instance != null && SystemsRoot.Instance.Presentation != null
                ? SystemsRoot.Instance.Presentation.Screen : null;
            screen?.Enqueue(new IT.Presentation.PromptRequest
            {
                Title = "",
                Body = text,
                AutoDismissSeconds = 2.5f,
                Options = new (string, System.Action)[] { ("OK", () => { }) },
                DedupeKey = dedupeKey,
                StillValid = stillValid,
            });
        }

        // Clean-up rung S8-6: both detection sources (the raw listener and the InputUser callback)
        // route the same press on the same frame. A join exits the second call on OwnsDevice; a
        // reject owns nothing, so it is recorded here for one frame (the MarkSeated shape) and the
        // second call exits. One press = one reject line and one toast.
        readonly List<InputDevice> _rejectedDevices = new();
        int _rejectedFrame = -1;

        void MarkRejected(InputDevice device)
        {
            if (_rejectedFrame != Time.frameCount)
            {
                _rejectedDevices.Clear();
                _rejectedFrame = Time.frameCount;
            }
            _rejectedDevices.Add(device);
        }

        bool RejectedThisFrame(InputDevice device)
            => device != null && _rejectedFrame == Time.frameCount && _rejectedDevices.Contains(device);
        void OnSceneUnloaded(Scene s) => _heldByDevice.Clear();   // R3: ruling-ii safety net (flush only — mid-transition, policy stays)

        // Called by PlayerWrapper.Awake() — idempotent.
        public void Register(PlayerWrapper wrapper)
        {
            if (_wrappers.Contains(wrapper)) return;

            // PB.4.5 R2 (S3), rationale amended at R3 (ruling i): consume-side empty-guard.
            // DeriveDeviceId guarantees a PAIRED device never yields '' (PB.4 R5 spike) — an empty
            // DeviceId means a device-less wrapper. Load-bearing for THREE structures now, not one:
            // _deviceToSlot, _heldByDevice, and _gameOverReservedSlots must never gain an empty key.
            if (string.IsNullOrEmpty(wrapper.DeviceId))
                Debug.LogWarning("[PlayerRoster] wrapper registering with empty DeviceId (no device paired?) — the slot map will not track it.");

            // PB.4 (DD5): assign / reclaim the stable slot id BEFORE adding to the list.
            if (string.IsNullOrEmpty(wrapper.PlayerId))
            {
                wrapper.AssignId(AllocateFreeSlot());   // fresh join
            }
            else if (SlotHeld(wrapper.PlayerId))
            {
                // Slot-collision guard (the identity twin of the device join race): the slot this
                // respawn reclaimed was taken by a fresh join while the respawn was in flight. NEVER
                // silently duplicate an id (the per-playerId HUD map would rebind the wrong panel) —
                // warn loudly and allocate a free slot instead. The PendingSlot reservation should
                // normally prevent this; this is the belt-and-suspenders half.
                Debug.LogWarning($"[PlayerRoster] respawn reclaimed slot '{wrapper.PlayerId}' but it is " +
                    "already held by a live wrapper — allocating a free slot instead to avoid a duplicate id.");
                wrapper.AssignId(AllocateFreeSlot());
            }
            // else: reclaim honored — the wrapper keeps the id it adopted from PendingSlot.

            _wrappers.Add(wrapper);
            if (!string.IsNullOrEmpty(wrapper.DeviceId))
                _deviceToSlot[wrapper.DeviceId] = wrapper.PlayerId;   // R3 (§5.B): remembered for rejoin-reclaim
            Debug.Log($"[PlayerRoster] {wrapper.PlayerId} joined");   // R2.5-3: symmetric lifecycle logs for the sweep
            // 5.4 R6 sweep (owner logging gap): the device decision, explicit on every spawn
            // path incl. Continue/load. Device-less spawns say so (the later first-input seat
            // logs its own "seated to device" line in RouteUnpairedActivity).
            if (!string.IsNullOrEmpty(wrapper.DeviceId))
                Debug.Log($"[PlayerRoster] {wrapper.PlayerId} seated to device '{wrapper.DeviceId}' ({wrapper.SeatSource})");
            else
                Debug.Log($"[PlayerRoster] {wrapper.PlayerId} spawned device-less ({wrapper.SeatSource})");
            PlayerJoined?.Invoke(wrapper);
        }

        // PB.4 (DD3): symmetric with Register-on-Awake. PlayerWrapper.OnDestroy calls this so ANY
        // destroy path (respawn at R3, scene teardown, harness 9/0) cleans up. Fires the
        // previously-dead PlayerLeft — SegmentManager's handler (grounding seam 7) goes live here
        // for the first time (prune-only, benign). Idempotent: a not-registered wrapper is a no-op.
        public void Deregister(PlayerWrapper wrapper)
        {
            if (!_wrappers.Remove(wrapper)) return;   // R2.5: idempotent — silent no-op on the OnDestroy double-fire
            // PB.4.5 R3 (§5.D): capture session state at deregister, keyed by device — the rejoin
            // restore source. ACCEPTED WART (ruling v): the respawn path's Deregister also captures
            // a corpse DTO — harmless TODAY because the device stays owned through the respawn swap,
            // so nothing can rejoin off it and the next Deregister overwrites. If device-unown-
            // between-respawn-steps ever becomes possible, the map would carry stale state — a
            // future refactor must re-verify this assumption before changing the swap.
            if (!string.IsNullOrEmpty(wrapper.DeviceId))
                _heldByDevice[wrapper.DeviceId] = PlayerStateBuilder.Capture(wrapper);
            Debug.Log($"[PlayerRoster] {wrapper.PlayerId} left");   // R2.5-3: symmetric with the joined log
            PlayerLeft?.Invoke(wrapper);
        }

        // First free slot "P1".."Pn", excluding PendingSlot (reserved for an in-flight respawn) and
        // any slot a live wrapper already holds. NOT count-derived (OQ-PB4-D): with deregister live,
        // a count-derived id would misidentify a respawning P1 while P2 is alive.
        string AllocateFreeSlot()
        {
            for (int n = 1; n <= _maxPlayers; n++)
            {
                var slot = "P" + n;
                if (slot == PendingSlot) continue;   // reserved for an in-flight respawn
                if (_gameOverReservedSlots.Contains(slot)) continue;   // R3 (§7.3): reserved ≠ free — second predicate beside SlotHeld, not inside it
                if (!SlotHeld(slot)) return slot;
            }
            Debug.LogWarning("[PlayerRoster] no free player slot (all held or reserved) — allocating overflow id");
            return "P" + (_wrappers.Count + 1);
        }

        // PB.4.5 R4: "P1+P2"-style roster summary for the §5.J session-full line.
        string PresentSlots()
        {
            var slots = new List<string>(_wrappers.Count);
            foreach (var w in _wrappers)
                if (w != null) slots.Add(w.PlayerId);
            return string.Join("+", slots);
        }

        bool SlotHeld(string slot)
        {
            foreach (var w in _wrappers)
                if (w != null && w.PlayerId == slot) return true;
            return false;
        }

        // PB.4.5 R2.1: drop-in detection (Path B). Fires for EVERY input event, so filter order
        // is cheapest-first. Button-only is load-bearing for the DualSense specifically — it
        // streams STAT/sensor state events continuously (B0 observation), and without the
        // button filter the pad would self-join the moment it is plugged in. Consequence,
        // recorded as a §5.I deviation: stick-past-deadzone does NOT join in v1 — buttons only.
        // Keyboard is excluded by design: P1 auto-pairs it at boot (PlayerWrapper.cs:148);
        // a keyboard-only second player is its own future problem, not this rung (owner ruling).
        void OnInputEvent(InputEventPtr eventPtr, InputDevice device)
        {
            if (!eventPtr.IsA<StateEvent>() && !eventPtr.IsA<DeltaStateEvent>()) return;
            if (!(device is Gamepad)) return;
            foreach (var w in _wrappers)
                if (w.OwnsDevice(device)) return;   // paired pads exit before the button scan
            var press = InputControlExtensions.GetFirstButtonPressOrNull(eventPtr);
            if (press == null || !IsJoinButton(press)) return;   // R2.1.1: see IsJoinButton
            if (!IsNewPress(press)) return;                       // 4.6.2 R6.2: see IsNewPress
            RouteUnpairedActivity(device, IsStartPress(press));
        }

        // 4.6.2 R6.3 (owner-ruled 2026-10-19, JOIN ON START ONLY): the pause button joins —
        // pad Start, keyboard Escape (ruling 2, option A: one rule across devices). Consumed
        // ONLY by RouteUnpairedActivity's FRESH-JOIN half; the filter above still admits any
        // new non-stick press because re-pair and reclaim stay any-new-press (ruling 1).
        static bool IsStartPress(InputControl control)
            => (control.device is Gamepad pad && control == pad.startButton)
            || (control.device is Keyboard kb && control == kb.escapeKey);

        // 4.6.2 R6.2 (Session Z Block 2 fix, owner-ruled (a′)): GetFirstButtonPressOrNull is
        // STATE-based, not edge-based — it enumerates with IgnoreControlsInDefaultState, so a
        // HELD button qualifies on every event, and the DualSense streams events continuously.
        // That falsified PB.4.5 §5.K's "edge-triggered" premise: South-confirm held through
        // Leave re-seated the slot instantly. Edge = the event shows the button pressed (the
        // caller's filter) while the PRE-EVENT state shows it not pressed. onEvent listeners
        // (ours and InputUser's) run before the event is written to device state
        // (InputManager: listeners :3453, UpdateState :3529), so ReadValue() here IS the
        // pre-event value. Device state updates regardless of pairing, so this holds for an
        // unpaired pad. Known limit (named, v1): if a held button and a new press land in the
        // SAME event, first-press may be the held one and that event is dropped — the next
        // press joins (same class as IsJoinButton's stick-synthetic limit).
        static bool IsNewPress(InputControl control)
            => control is ButtonControl button && !button.IsValueConsideredPressed(button.ReadValue());

        // PB.4.5 R2.1.1 (V2.5 fix): a StickControl is COMPOSED of synthetic child ButtonControls
        // (leftStick/up, /down, /left, /right — they exist so sticks can bind to button actions),
        // so a plain ButtonControl check passes a stick nudge. A control is a JOIN button only if
        // no ancestor is a stick. Dpad directions pass (parent is DpadControl); triggers pass.
        // Known limit (accepted): if a stick-synthetic and a real button press land in the SAME
        // event, first-press may be the stick and that event is dropped — the next button event
        // joins; negligible for v1.
        static bool IsJoinButton(InputControl control)
        {
            if (!(control is ButtonControl)) return false;
            for (var p = control.parent; p != null; p = p.parent)
                if (p is StickControl) return false;
            return true;
        }

        // R2.1.1: the §5.I button-only rule gates BOTH detection sources (and, since 4.6.2 R6.2,
        // the new-press edge rule too). The callback hands us
        // the actuated control directly — filter it the same way, or a delivering callback would
        // reopen the stick-join hole the listener just closed.
        void OnUnpairedDeviceUsed(InputControl control, InputEventPtr eventPtr)
        {
            if (!IsJoinButton(control)) return;
            if (!IsNewPress(control)) return;   // 4.6.2 R6.2: same edge gate as the listener (R2.1.1 symmetry)
            RouteUnpairedActivity(control.device, IsStartPress(control));
        }

        // Extracted verbatim from the pre-R2.1 OnUnpairedDeviceUsed body — ONE routing for both
        // detection sources, so reconnect-priority (§5.F) and the max-players gate hold no
        // matter which source detects. Double-fire safe: whichever source pairs first, the
        // other exits on OwnsDevice.
        void RouteUnpairedActivity(InputDevice device, bool isStartPress)
        {
            // Ignore mouse and anything that isn't a playable device.
            if (device is Mouse) return;
            if (!(device is Keyboard || device is Gamepad)) return;

            // Ignore devices already owned by an active wrapper.
            foreach (var w in _wrappers)
                if (w.OwnsDevice(device)) return;

            // Clean-up rung S8-6: the other detection source already rejected this press.
            if (RejectedThisFrame(device)) return;

            // IO.1 Part A (OQ-A1 ruled): an ARMED cycle claim outranks the Suspended reconnect
            // below — explicit intent beats implicit reconnect, for the arming menu only. Placed
            // after OwnsDevice and BEFORE the Suspended branch, the Start filter, the policy gate
            // (MenuGatePolicy would reject it) and the empty-roster guard (S-A1). Gamepad only.
            // Any new press claims; the press is consumed (MarkSeated, S-A2) so it neither closes
            // the menu (PauseMenu, S-D3) nor picks an option (ScreenPromptModule, S-A3).
            if (_claimTarget is not null && device is Gamepad)
            {
                var target = _claimTarget;
                var onClaimed = _onClaimed;
                DisarmCycleClaim();   // one-shot
                if (target != null && _wrappers.Contains(target) && target.State != WrapperState.Dead)
                {
                    target.RePair(device);
                    BackfillDeviceMap(target);
                    MarkSeated(device);
                    Debug.Log($"[PlayerRoster] {target.PlayerId} cycle claim — device '{PlayerWrapper.DeriveDeviceId(device)}' (deviceId={device.deviceId})");
                    onClaimed?.Invoke(device);
                    return;
                }
                // §2.1 case 6: the target left, died or was destroyed while armed. Disarmed;
                // this press routes normally below.
                Debug.Log("[PlayerRoster] cycle claim dropped — target gone or dead");
            }

            // Reconnect-priority: if any wrapper is suspended, re-pair it to this device
            // instead of spawning a new player (architecture D2).
            var suspended = _wrappers.Find(w => w.State == WrapperState.Suspended);
            if (suspended != null)
            {
                suspended.RePair(device);
                MarkSeated(device);   // 4.6.2 R6.3: the seating press is consumed (PauseMenu skips it)
                // 4.6.2 R3 (owner-accepted seam fix): Register maps device→slot only at
                // registration, and a device-less-spawned P1 (DD4) registered UNMAPPED —
                // back-fill at seat/re-pair time so the seated device owns rejoin-reclaim
                // memory (B-17's row). Existing structure, already in ResetSession.
                BackfillDeviceMap(suspended);
                Debug.Log($"[PlayerRoster] {suspended.PlayerId} seated to device '{suspended.DeviceId}' (first-input / re-pair)");
                return;
            }

            // IO.1 Part C (DD-C1 + OQ-C2 + OQ-R1-1, owner-ruled): NO join into an EMPTY roster —
            // fresh join AND reclaim, refused SILENTLY. An empty roster means Title (Quit to Title
            // skips Boot, so the policy can be Open and PlayerPrefab is still wired) or the
            // session GAME OVER screen: "the title screen must not spawn players". Placed after the
            // armed claim and the Suspended branch (an empty roster has neither, S-C1). Boot and
            // direct-play P1 registers in Awake before any input routes, so first-input seating
            // (B-7a, B-8) never sees count 0.
            if (_wrappers.Count == 0) return;

            // 4.6.2 R6.3 (ruling 1): FRESH joins need Start; everything above this line (the
            // Suspended re-pair, which is also P1's first-input seating) is any-new-press and
            // never reaches this check. A RECLAIMABLE device (remembered, not game-over-
            // reserved, slot free) is RETURNING, not joining — any new press. Carve-outs:
            // (i) a remembered device whose slot is taken is a fresh join → Start required;
            // (ii) a non-Start press from a non-reclaimable device is IGNORED SILENTLY.
            var deviceId = PlayerWrapper.DeriveDeviceId(device);
            var reclaimable = _deviceToSlot.TryGetValue(deviceId, out var rememberedSlot)
                && !_gameOverReservedSlots.Contains(rememberedSlot)
                && !SlotHeld(rememberedSlot);
            if (!isStartPress && !reclaimable) return;

            // PB.4.5 R3.1: policy gate — placed AFTER the suspended re-pair above (deliberately
            // exempt, owner ruling: a transition-locked policy must never lock out reconnect)
            // and BEFORE reclaim/join. §5.J reject shape, loud and grep-able.
            if (!(JoinPolicy?.AllowJoin(device) ?? true))
            {
                if (!isStartPress) return;   // 4.6.2 R6.3: rejects are LOUD only on Start (a returning device's other buttons stay silent)
                MarkRejected(device);        // clean-up rung S8-6 (covers the quiet branch below too)
                // Clean-up rung S8-4 (roster-only; the transporter is unchanged): during a
                // transition a carried player's device is released until ARRIVE re-pairs it. It is
                // remembered with a free slot (Deregister freed it), so it computes reclaimable: a
                // returning player, not a joiner. One plain line, no toast. A pad that never joined
                // is not remembered and still takes the loud reject below (5.4 R-12 unchanged).
                if (JoinPolicy is TransitionGatePolicy && reclaimable)
                {
                    Debug.Log($"[PlayerRoster] Start from '{deviceId}' during a transition — a returning player, not a join (no toast)");
                    return;
                }
                Debug.LogWarning($"[PlayerRoster] join rejected — policy locked; device '{PlayerWrapper.DeriveDeviceId(device)}' ignored.");
                ShowRejectToast("Can't join right now.", "reject:policy-locked",
                    () => !(JoinPolicy?.AllowJoin(device) ?? true));   // 4.6.2 R5 (OQ-F(i)); S8-5: stale once joining is allowed
                return;
            }

            // PB.4.5 R3 (§5.B/§5.D): rejoin-reclaim. A remembered device reclaims its slot (only
            // if still free — no reservation against other joiners, §5.B) and its held session
            // state. A lost race falls through to a fresh join; Register's collision guard stays
            // the loud backstop. (4.6.2 R6.3: deviceId / rememberedSlot are now computed above.)
            if (rememberedSlot != null)
            {
                // OQ-R1-1 (owner-ruled REJECT): a game-over'd device does not rejoin in v1 — that
                // would be in-game game-over recovery, Epic 4.6's design space. Plain return: the
                // reject path must not wedge the roster (V3.4b) — other devices route normally.
                // (4.6.2 R6.3: reserved ⇒ not reclaimable ⇒ only a Start press reaches here.)
                if (_gameOverReservedSlots.Contains(rememberedSlot))
                {
                    Debug.LogWarning($"[PlayerRoster] join rejected — slot game-over-reserved; device '{deviceId}' ignored.");
                    MarkRejected(device);   // clean-up rung S8-6
                    var reservedSlot = rememberedSlot;
                    ShowRejectToast("That player is out of lives — no rejoining this run.", "reject:game-over-reserved",
                        () => _gameOverReservedSlots.Contains(reservedSlot));   // 4.6.2 R5 (OQ-F(i)); S8-5
                    return;
                }
                if (!SlotHeld(rememberedSlot))
                {
                    PendingSlot = rememberedSlot;                 // DD10 threading — no new pattern
                    var hasHeld = _heldByDevice.TryGetValue(deviceId, out var held);
                    if (hasHeld)
                        PendingRestoreDto = held;                 // consumed by the wrapper's Awake
                    // PB.4.5 R5: reclaim observability — completes the lifecycle line set
                    // (joined/left/rejected-full/rejected-policy/rejected-reserved/reserved/restored).
                    Debug.Log($"[PlayerRoster] slot {rememberedSlot} reclaimed for device '{deviceId}'{(hasHeld ? " + held session state" : " (no held state — fresh)")}");
                }
            }

            if (_wrappers.Count < _maxPlayers)
            {
                TryJoin(device);
            }
            else if (isStartPress)   // 4.6.2 R6.3: session-full reject is LOUD only on Start
            {
                // PB.4.5 R4 (§5.J): session-full is one of the two LOUD reject reasons (the other
                // is R3.1's policy-locked). Device-already-paired stays deliberately UNLOGGED
                // (owner-sanctioned §5.J deviation — spam-prohibitive at the event layer).
                Debug.LogWarning($"[PlayerRoster] join rejected — session full ({PresentSlots()} present); device '{deviceId}' ignored.");
                MarkRejected(device);   // clean-up rung S8-6
                ShowRejectToast("Game is full.", "reject:session-full",
                    () => _wrappers.Count >= _maxPlayers);   // 4.6.2 R5 (OQ-F(i)); S8-5
            }

            // Belt-and-suspenders (mirrors TryJoin's PendingJoinDevice clear): if nothing consumed
            // them (session full, prefab missing, inactive prefab), clear so stale identity/state
            // cannot leak into the next join. The respawn path sets PendingSlot outside this method
            // and is untouched.
            PendingSlot = null;
            PendingRestoreDto = null;
        }

        // PB.4.5 R3 (§7.3 Option A): game-over marks the slot reserved — a joiner must not inherit
        // the primary role by allocation timing. Permanent for the run (§7.5 corollary — no in-game
        // recovery in v1); ResetSession() below is the §7.5-reserved clear, landed at 4.6.1 R6.2.
        internal void ReserveSlotGameOver(string slot)
        {
            if (string.IsNullOrEmpty(slot)) return;
            _gameOverReservedSlots.Add(slot);
            Debug.Log($"[PlayerRoster] slot {slot} game-over-reserved");
        }

        // 4.6.1 R6.2 (Session A A-3, owner-ruled 2026-08-26): Continue / Play-from-Title = FULL
        // SESSION RESET — any pass through Boot ends the run. This is the §7.3/§7.5 "future
        // ResetSession()" landing, called from GameBootstrap.Start (Boot-only; direct-play never
        // runs it). RULED BOUNDARY, pinned — a reset outside it is a defect: clears the three
        // roster session structures ONLY. SessionInfo is deliberately untouched (mercy, ActiveSlot,
        // LoadOutcome, notices, PendingPrimaryRestore are the message INTO the next session — this
        // method takes no SessionInfo dependency). JoinPolicy is NOT in the reset set: Boot's
        // existing R3.1 line sets Locked immediately after this call, and OnSceneBoundary reopens
        // it post-load, unchanged. Accepted loss (ruled): pad-reclaims-old-slot-number across
        // Continue — P2+ state is session-scoped; fresh join is the design.
        internal void ResetSession()
        {
            int reservations = _gameOverReservedSlots.Count;
            int devices = _deviceToSlot.Count;
            int held = _heldByDevice.Count;
            _gameOverReservedSlots.Clear();
            _deviceToSlot.Clear();
            _heldByDevice.Clear();
            // R5-shape observability (owner-required): A-3/A-4's evidence the reset RAN, not inference.
            Debug.Log($"[PlayerRoster] session reset — reservations:{reservations} devices:{devices} held:{held} cleared");
        }

        // PB.4.5 R3: harness entry (PB.1 9/0-pattern ContextMenu drives this) — identical routing
        // to real input so a synthesized rejoin exercises the same reclaim/reject/join code.
        // 4.6.2 R6.3: simulates a JOIN press (Start), so the harness keeps exercising the full
        // reclaim/reject/join routing exactly as before the Start-only ruling.
        internal void SimulateUnpairedPress(InputDevice device) => RouteUnpairedActivity(device, isStartPress: true);

        // 4.6.2 R6.3 (ruling 3, SEAT-PRESS CONSUMPTION): the press that seats a device
        // (Suspended re-pair, reclaim, or fresh join) must not ALSO open pause — Start/Escape
        // is both the join and the pause button, and seating pairs synchronously inside input
        // processing, before PauseMenu.Update polls wasPressedThisFrame in the SAME frame.
        // ONE-FRAME by construction, never sticky: the record is keyed to Time.frameCount, so
        // on any later frame SeatedThisFrame is false and the owner's Start/Escape opens pause.
        readonly List<InputDevice> _seatedDevices = new();
        int _seatedFrame = -1;

        void MarkSeated(InputDevice device)
        {
            if (_seatedFrame != Time.frameCount)
            {
                _seatedDevices.Clear();
                _seatedFrame = Time.frameCount;
            }
            _seatedDevices.Add(device);
        }

        internal bool SeatedThisFrame(InputDevice device)
            => device != null && _seatedFrame == Time.frameCount && _seatedDevices.Contains(device);

        // 4.6.2 R4 (PB.4.5 §9.2 cascade LANDING; OQ-C re-ruled: §5.D RESTORE stands):
        // voluntary drop-out. Refusals per the record: §5.E (P1 is the primary — quit is
        // not drop-out) and §7.2 (Dead is terminal, accepts no further wrapper actions).
        // The §5.D mechanism is the SHIPPED Deregister capture: DTO held keyed by
        // DeviceId, restored on rejoin (session-bounded — flushed at transitions and
        // cleared by ResetSession, so restore never crosses a Continue). Slot releases
        // with the wrapper; the retained _deviceToSlot entry is the reclaim memory.
        internal void Leave(PlayerWrapper wrapper)
        {
            if (wrapper == null) return;
            if (wrapper.PlayerId == "P1")
            {
                Debug.LogWarning("[PlayerRoster] leave refused — P1 cannot voluntarily leave (§5.E: quit ≠ drop-out).");
                return;
            }
            if (wrapper.State == WrapperState.Dead)
            {
                Debug.LogWarning($"[PlayerRoster] leave refused — {wrapper.PlayerId} is Dead (§7.2).");
                return;
            }
            Deregister(wrapper);          // §5.D capture happens HERE (keyed by DeviceId)
            wrapper.ReleaseDevice();      // device frees now; OnDestroy's Deregister double-fire is idempotent
            PlayerLeftVoluntarily?.Invoke(wrapper);   // 4.6.3 §5.C: the destroy-on-leave signal (wrapper still valid)
            Debug.Log($"[PlayerRoster] {wrapper.PlayerId} left voluntarily — slot released; same device rejoins with held state (§5.D)");
            Destroy(wrapper.gameObject);
        }

        void TryJoin(InputDevice device)
        {
            if (PlayerPrefab == null)
            {
                Debug.LogWarning("[PlayerRoster] PlayerPrefab is not set — cannot join P2+. " +
                                 "Set PlayerRoster.Instance.PlayerPrefab from GameBootstrap.");
                return;
            }

            var spawnPos = _wrappers.Count > 0
                ? (Vector3)((Vector2)_wrappers[0].transform.position + _joinOffset)
                : Vector3.zero;

            // Thread the joining device into the new wrapper's Awake via the static.
            // Awake fires synchronously during Instantiate and clears PendingJoinDevice on read.
            PendingJoinDevice = device;
            Instantiate(PlayerPrefab, spawnPos, Quaternion.identity);
            MarkSeated(device);   // 4.6.2 R6.3: fresh join + reclaim both seat here — consume the press
            // Belt-and-suspenders: in the normal path the wrapper's Awake already cleared this on
            // read. But if the prefab lacks a PlayerWrapper (or was instantiated inactive), nothing
            // consumed the static — clear it here so a stale device can't leak into the next join.
            PendingJoinDevice = null;
        }

        // IO.1 Part B (OQ-B1, owner-ruled: keep): BELT ONLY. A paired device's unplug is handled by
        // OnInputUserChange's DeviceLost branch; this stays for any path where the device is still
        // paired when Disconnected arrives. Suspend is idempotent, so a double-fire is harmless.
        void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (change != InputDeviceChange.Disconnected) return;
            foreach (var wrapper in _wrappers)
            {
                if (wrapper.OwnsDevice(device))
                {
                    wrapper.Suspend();
                    return;
                }
            }
        }

        void OnInputUserChange(InputUser user, InputUserChange change, InputDevice device)
        {
            // IO.1 Part B (S8-1, owner-ruled 2026-12-16): a hot-unplug never Suspended, because on
            // InputDeviceChange.Removed the Input System moves the device to the user's LOST list
            // and fires DeviceLost BEFORE OnDeviceChange sees Disconnected — by then OwnsDevice is
            // false and the Disconnected belt above finds no owner. DeviceLost is the real signal.
            // Matched by USER, not OwnsDevice: the device is mid-move off the user (S-B1).
            // Suspend keeps its own Dead/Suspended guards and logs its own line.
            if (change == InputUserChange.DeviceLost)
            {
                foreach (var wrapper in _wrappers)
                {
                    if (wrapper.User == user)
                    {
                        Debug.Log($"[PlayerRoster] {wrapper.PlayerId} lost device '{PlayerWrapper.DeriveDeviceId(device)}' (deviceId={device?.deviceId}) — suspending");
                        wrapper.Suspend();
                        return;
                    }
                }
                return;
            }
            if (change != InputUserChange.DeviceRegained) return;
            foreach (var wrapper in _wrappers)
            {
                if (wrapper.User == user)
                {
                    // 5.4 R6 sweep (owner-authorized, observability only): the Input System's own
                    // regain (a lost paired device returning) re-pairs WITHOUT RouteUnpairedActivity,
                    // so its "seated … (first-input / re-pair)" line never ran — the regain was silent.
                    Debug.Log($"[PlayerRoster] {wrapper.PlayerId} regained device '{PlayerWrapper.DeriveDeviceId(device)}' (deviceId={device?.deviceId}) — resuming");
                    wrapper.Resume();
                    return;
                }
            }
        }
    }
}
