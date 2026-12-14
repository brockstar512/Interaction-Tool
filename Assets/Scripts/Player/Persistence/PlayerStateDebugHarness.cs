using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using IT.Core.Combat;
using IT.Items;
using IT.Player.Control;
using IT.Player.Inventory;
using IT.Player.Status;
using System.Collections.Generic;

namespace IT.Player.Persistence
{
    // Story PB.1 Rung 5 — THROWAWAY verification harness (pre-ship removal list, alongside
    // SegmentRequestLogger + the debug keys). Drives the V1–V5/V8/V9/V-ord checks in PB1Test:
    // 8 = capture + JSON round-trip self-check, 9 = destroy → respawn → Restore(Transition),
    // 0 = same but Restore(Load). Keys read Keyboard.current directly (the P-key precedent)
    // so they respond while the wrapper is Suspended — required for V4/V5.
    //
    // Story PB.2 R3 extension (OQ-PB2-C/E — cure keys live HERE, not PlayerStatusManager,
    // so they sit behind the same in-flight guard as 8/9/0): 6 = antitoxin → Cure(poison),
    // 7 = water → Cure(on-fire); three ContextMenu probes (unknown-status inject,
    // indefinite rewrite, legacy-JSON parse); CAPTURED/RESTORED lines + FirstMismatch
    // walk activeStatuses. Zero new SerializeFields — R-06 pre-flight unchanged.
    //
    // Story PB.3 R3 extension: the harness also IMPLEMENTS IItemPrefabProvider (spec DD8) —
    // restore needs a key -> prefab lookup, and for v1 the throwaway harness is that source
    // (a production catalog implements the same interface later, PB.5+). It hands ITSELF to
    // Builder.Restore, replacing R2's optional-null default. Adds give-item probes (which
    // exercise the same PickUpItem path restore uses), an unknown-item corruption probe, a
    // PB.3-era legacy probe (items key ABSENT, not merely empty), item segments on the
    // CAPTURED/RESTORED lines, and a per-entry item walk in FirstMismatch so a lossy item
    // round-trip can never print ROUNDTRIP OK. FIRST new SerializeField since PB.1 — R-06
    // pre-flight extended to it (R1.1 required scope).
    //
    // The harness tracks its live wrapper reference. PB.4 RESOLVES the PB.1-era note that used to
    // live here: it now SUBSCRIBES to PlayerRoster.PlayerJoined (R3.1) so _tracked follows every
    // respawn — a SpawnManager death-respawn replaces the player WITHOUT going through the harness's
    // own 9/0, which would otherwise leave _tracked pointing at a destroyed object. (Through PB.1/2/3
    // this class was zero-query by design and PlayerRoster stayed zero-diff, V12c; PB.4 is the story
    // that adds deregister-on-destroy AND this subscription, so both surfaces change here.)
    public class PlayerStateDebugHarness : MonoBehaviour, IItemPrefabProvider
    {
        // Deliberately the harness's OWN prefab slot — PlayerRoster.PlayerPrefab is null on
        // the BootGuard/direct-play path (Rung 1 authoring plan).
        [SerializeField] GameObject _playerPrefab;
        [SerializeField] Transform _spawnPoint;

        // PB.3: the key -> prefab table backing IItemPrefabProvider. Keys are the DURABLE IDs
        // ItemStateRegistry resolves to ("candle", "key", "masterkey", ...) — they must match
        // the registry's resolver output exactly or restore warn+skips the entry.
        // Wire in the Inspector: CandleItem.prefab -> "candle", KeyItem.prefab -> "key",
        // MasterKeyItem.prefab -> "masterkey".
        [System.Serializable]
        public class ItemPrefabEntry
        {
            public string key;
            public GameObject prefab;
        }
        [SerializeField] List<ItemPrefabEntry> _itemPrefabs = new List<ItemPrefabEntry>();
        // V-ord hazard toggle (spec DD4): ON restores synchronously after Instantiate —
        // BEFORE the respawn's Start() — so Health.Start() clobbers the restore to max,
        // reproducing the bug the Restore-after-Start() contract exists to prevent. OFF
        // (normal) restores one frame later. Flip ON only for the V-ord probe.
        [SerializeField] bool _restoreSameFrame = false;

        // Story 5.4 R2 (OQ-10 ruled: Step 1 as its own rung — the folded-in PB.6 two-scene
        // round-trip). Scene NAME (Build Settings) the round-trip loads into; that scene must
        // hold a scene-placed P1 prefab (the fixture list in the R2 commit message).
        [SerializeField] string _roundTripTargetScene = "";

        PlayerWrapper _tracked;
        PlayerStateDTO _held;
        bool _hasCapture;
        bool _roundTripInFlight;   // R5.2 (review R-05): one round-trip at a time — re-entrant
                                   // presses corrupt the console evidence the harness exists to produce

        void Awake()
        {
            // R5.2 (review R-06): validate the required Inspector wiring BEFORE anything can
            // destroy the player — a mis-wired slot must log-and-refuse, never brick the session.
            if (_playerPrefab == null)
            {
                Debug.LogError("[PB1Harness] _playerPrefab is unassigned on PlayerStateDebugHarness — " +
                    "drag Assets/Prefabs/Player/Player.prefab into the Inspector slot. Harness disabled.", this);
                enabled = false; return;
            }
            if (_playerPrefab.GetComponent<PlayerWrapper>() == null)
            {
                Debug.LogError("[PB1Harness] _playerPrefab has no PlayerWrapper component — wrong asset in the slot " +
                    "(expected Assets/Prefabs/Player/Player.prefab). Harness disabled.", this);
                enabled = false; return;
            }
            // TS.1 R2 (DD4, owner-ruled 2026-12-14): an unassigned _spawnPoint no longer disables
            // the harness — round-trips fall back to the SpawnManager's DEFAULT marker, resolved
            // lazily at use (SpawnMarker registers in Start, after this Awake). Loud, once, here.
            if (_spawnPoint == null)
                Debug.LogWarning("[PB1Harness] _spawnPoint is unassigned — round-trips will use the SpawnManager " +
                    "DEFAULT marker (resolved at use; refused if the scene has none). Harness stays enabled.", this);

            // PB.3 R-06 pre-flight, extended to the FIRST new SerializeField since PB.1.
            // A mis-wired table must log-and-explain, never silently produce a restore where
            // every item vanishes — that would read as a PB.3 failure instead of a wiring gap.
            ValidateItemPrefabTable();

            // PB.4 (R3-Q4): inject THIS harness's player prefab into the SpawnManager so death-respawn
            // works in direct-play PB1Test (roster.PlayerPrefab is null without Boot.unity). SpawnManager
            // never learns the harness exists — provider injection, not coupling (mirrors PB.3 DD8).
            var spawn = IT.Boot.SystemsRoot.Instance?.Spawn;
            if (spawn != null) spawn.PlayerPrefab = _playerPrefab;

            Debug.Log("=== PB1 Harness Keys ===\n" +
                "8 — Capture (+ JSON round-trip self-check)\n" +
                "9 — Destroy → Respawn → Restore(Transition)\n" +
                "0 — Destroy → Respawn → Restore(Load)\n" +
                "6 — Cure poison (antitoxin)   [PB.2]\n" +
                "7 — Cure on-fire (water)      [PB.2]\n" +
                "ContextMenu — Corrupt held DTO: health = 999 / 0, lives = 0,\n" +
                "              add unknown status / make first status indefinite / legacy-JSON probe\n" +
                "ContextMenu — [PB.3] Give item: candle / key / masterkey,\n" +
                "              add unknown item, PB.3 legacy-JSON probe (items key absent)\n" +
                "========================");
        }

        // PB.3 R-06: the table is optional at compile time but required for any item restore,
        // so surface exactly what is wrong rather than failing silently at sweep time.
        void ValidateItemPrefabTable()
        {
            if (_itemPrefabs == null || _itemPrefabs.Count == 0)
            {
                Debug.LogWarning("[PB1Harness] _itemPrefabs table UNWIRED — item restore will skip every entry. " +
                    "Wire it in the Inspector: CandleItem.prefab → \"candle\", KeyItem.prefab → \"key\", " +
                    "MasterKeyItem.prefab → \"masterkey\". (Item-free checks still run.)", this);
                return;
            }

            var seen = new HashSet<string>();
            for (int i = 0; i < _itemPrefabs.Count; i++)
            {
                var e = _itemPrefabs[i];
                if (e == null || string.IsNullOrWhiteSpace(e.key))
                { Debug.LogError($"[PB1Harness] _itemPrefabs[{i}] has no key — entry unusable.", this); continue; }
                if (!seen.Add(e.key))
                    Debug.LogError($"[PB1Harness] _itemPrefabs duplicate key '{e.key}' — first match wins, later entries dead.", this);
                if (e.prefab == null)
                { Debug.LogError($"[PB1Harness] _itemPrefabs['{e.key}'] has no prefab assigned.", this); continue; }
                if (e.prefab.GetComponent<IItem>() == null)
                    Debug.LogError($"[PB1Harness] _itemPrefabs['{e.key}'] prefab '{e.prefab.name}' has no IItem component — " +
                        "restore will warn+skip it.", this);
            }
        }

        // IItemPrefabProvider (spec DD8). Null on a miss: ItemStateRegistry warns and skips
        // that entry while the rest of the restore proceeds (fail-alive).
        public GameObject GetPrefabForKey(string key)
        {
            if (_itemPrefabs == null) return null;
            for (int i = 0; i < _itemPrefabs.Count; i++)
                if (_itemPrefabs[i] != null && _itemPrefabs[i].key == key) return _itemPrefabs[i].prefab;
            return null;
        }

        void Start()
        {
            // Initial tracked player = the scene-placed P1. After the first 9/0 cycle the
            // tracked ref is the Instantiate return, never a Find or a roster read.
            _tracked = FindFirstObjectByType<PlayerWrapper>();
            if (_tracked == null)
                Debug.LogWarning("[PB1Harness] No scene-placed PlayerWrapper found — 8/9/0 inert until one exists");

            // PB.4 R3.1: a SpawnManager death-respawn replaces the player behind the harness's back
            // (the harness only re-tracks on its own 9/0). Follow every join so _tracked never goes
            // stale after a death. Throwaway scaffolding, so a roster subscription is fine here.
            var roster = PlayerRoster.TryGetInstance();
            if (roster != null) roster.PlayerJoined += OnPlayerJoined;

            // PB.4.5 R3 (ruling iv — PB1Test drop-in design question, option b): the harness
            // donates its OWN prefab slot so drop-in works in harness scenes without GameBootstrap
            // wiring, and donates itself as the rejoin restore provider (items need the PB.3
            // table). In Start, after every Awake, so the roster exists on both boot paths.
            // NAMED CONDITION (owner doc note): PB1Test drop-in is conditional on the harness
            // being present — harness-less PB1Test fails drop-in BY DESIGN (roster.PlayerPrefab
            // stays null on the direct-play path). Never overrides production wiring.
            if (roster != null)
            {
                if (roster.PlayerPrefab == null) roster.PlayerPrefab = _playerPrefab;
                if (roster.RestoreProvider == null) roster.RestoreProvider = this;
            }
        }

        // PB.4.5 R3 (V3.2/V3.3a): in-scene leave+rejoin probe, the PB.1 9/0-coroutine pattern.
        // Simulates the deferred leave (deregister + release + destroy), then synthesizes the
        // rejoin press through the roster's REAL routing next frame — reclaim, restore, reject
        // all exercise exactly the code a physical pad press would.
        [ContextMenu("PB.4.5: Leave + rejoin tracked player (in-scene)")]
        void LeaveRejoinTracked()
        {
            if (_tracked == null) { Debug.LogWarning("[PB1Harness] Leave+rejoin: no tracked player"); return; }
            if (_roundTripInFlight) { Debug.LogWarning("[PB1Harness] Leave+rejoin: round-trip already in flight"); return; }
            StartCoroutine(LeaveRejoin());
        }

        System.Collections.IEnumerator LeaveRejoin()
        {
            _roundTripInFlight = true;
            var roster = PlayerRoster.TryGetInstance();
            var device = _tracked.PairedDevice;
            var slot = _tracked.PlayerId;
            if (roster == null || device == null)
            {
                Debug.LogWarning("[PB1Harness] Leave+rejoin: no roster or no paired device — aborting");
                _roundTripInFlight = false; yield break;
            }

            Debug.Log($"[PB1Harness] leave+rejoin: {slot} leaving (device '{_tracked.DeviceId}')");
            roster.Deregister(_tracked);       // captures held DTO (R3) BEFORE the device releases
            _tracked.ReleaseDevice();          // mirror the SpawnManager order: free device pre-destroy
            Destroy(_tracked.gameObject);      // OnDestroy's Deregister double-fire is idempotent

            yield return null;                 // let Destroy finalize; next frame = clean rejoin

            Debug.Log($"[PB1Harness] leave+rejoin: synthesizing rejoin press for device '{device.name}'");
            roster.SimulateUnpairedPress(device);   // expect: slot reclaimed + state restored
            _roundTripInFlight = false;
        }

        // PB.4 R3.1 re-track hook. REFERENCE ONLY — this fires from the new wrapper's Awake, INSIDE
        // SpawnManager's Instantiate, BEFORE RestoreLives and before the wrapper's own Start(). The
        // wrapper is mid-construction here: never read health/lives/state off it in this handler.
        void OnPlayerJoined(PlayerWrapper wrapper) => _tracked = wrapper;

        void OnDestroy()
        {
            var roster = PlayerRoster.TryGetInstance();
            if (roster != null) roster.PlayerJoined -= OnPlayerJoined;
        }

        void Update()
        {
            // R5.2 (review R-05, subsumes deferred R-17): while a round-trip is mid-flight,
            // ALL harness keys are ignored — a second 9/0 would restore a pre-Start() instance
            // (false-pass evidence), and an 8 would overwrite the held DTO with the fresh spawn.
            // PB.2 R3: 6/7 join the guard (OQ-PB2-C required scope) — a cure firing mid-flight
            // would mutate _active during destroy/respawn, the exact phantom-PASS class R-05 closed.
            if (_roundTripInFlight)
            {
                if (Keyboard.current.digit8Key.wasPressedThisFrame ||
                    Keyboard.current.digit9Key.wasPressedThisFrame ||
                    Keyboard.current.digit0Key.wasPressedThisFrame ||
                    Keyboard.current.digit6Key.wasPressedThisFrame ||
                    Keyboard.current.digit7Key.wasPressedThisFrame)
                    Debug.Log("[PB1Harness] round-trip in flight — key ignored");
                return;
            }
            if (Keyboard.current.digit8Key.wasPressedThisFrame) Capture();
            if (Keyboard.current.digit9Key.wasPressedThisFrame) StartCoroutine(RoundTrip(RestoreMode.Transition));
            if (Keyboard.current.digit0Key.wasPressedThisFrame) StartCoroutine(RoundTrip(RestoreMode.Load));
            if (Keyboard.current.digit6Key.wasPressedThisFrame) Cure(typeof(PoisonEffect), "poison", SourceKey);
            if (Keyboard.current.digit7Key.wasPressedThisFrame) Cure(typeof(OnFireEffect), "onfire", SourceKey);
        }

        void Capture()
        {
            if (_tracked == null) { Debug.LogWarning("[PB1Harness] Capture: no tracked player"); return; }
            _held = PlayerStateBuilder.Capture(_tracked);
            _hasCapture = true;

            var max = _tracked.GetComponent<Health>().Max;
            Debug.Log($"[PB1Harness] CAPTURED — health {_held.currentHealth}/{max}, lives {_held.lives}, " +
                      $"state {_held.wrapperState}, items {DescribeItems(_held.items)} slot {_held.currentItemIndex}, " +
                      $"statuses {DescribeStatuses(_held.activeStatuses)}, id '{_held.playerId}'/'{_held.deviceId}'");

            // V1 self-check: the DTO is honest JSON — serialize → deserialize → field-equal.
            var json = JsonUtility.ToJson(_held);
            Debug.Log($"[PB1Harness] JSON: {json}");
            var back = JsonUtility.FromJson<PlayerStateDTO>(json);
            var mismatch = FirstMismatch(_held, back);
            Debug.Log(mismatch == null ? "[PB1Harness] ROUNDTRIP OK"
                                       : $"[PB1Harness] ROUNDTRIP FAIL {mismatch}");
        }

        // TS.1 R2 (DD4): the round-trip spawn position — the Inspector slot if wired, else the
        // SpawnManager's registered DEFAULT marker. False = neither (caller refuses BEFORE any
        // destroy, so a missing fixture can never brick the session — the R-06 posture).
        bool TryResolveSpawn(out Vector3 position)
        {
            position = default;
            if (_spawnPoint != null) { position = _spawnPoint.position; return true; }
            var spawn = IT.Boot.SystemsRoot.Instance?.Spawn;
            if (spawn == null || !spawn.HasMarker) return false;
            position = spawn.SpawnPoint(Vector3.zero);
            Debug.Log($"[PB1Harness] spawn fallback: SpawnManager default marker at {(Vector2)position}");
            return true;
        }

        IEnumerator RoundTrip(RestoreMode mode)
        {
            if (!_hasCapture) { Debug.LogWarning("[PB1Harness] Round-trip: no held DTO — press 8 first"); yield break; }
            if (_roundTripInFlight) { Debug.Log("[PB1Harness] round-trip in flight — request ignored"); yield break; }   // TS.1 R2: belt for every caller
            if (!TryResolveSpawn(out var spawnPos))
            {
                Debug.LogError("[PB1Harness] Round-trip refused: _spawnPoint is unassigned and the scene has no default SpawnMarker (nothing destroyed).");
                yield break;
            }
            _roundTripInFlight = true;   // set AFTER the no-capture early-out; cleared in finally
            try
            {
                if (_tracked != null)
                {
                    // PB.4 (DD10 / L7): thread the captured identity across the round-trip — deregister
                    // the old wrapper and reserve its slot BEFORE Instantiate, so the fresh wrapper
                    // RECLAIMS the same playerId instead of allocating a new one (the R2 oscillation).
                    // Deregister-first (not the deferred OnDestroy) so the reclaim sees the slot free.
                    PlayerRoster.TryGetInstance()?.Deregister(_tracked);
                    PlayerRoster.PendingSlot = _held.playerId;
                    Destroy(_tracked.gameObject);
                }

                var go = Instantiate(_playerPrefab, spawnPos, Quaternion.identity);
                _tracked = go.GetComponent<PlayerWrapper>();

                if (!_restoreSameFrame)
                    yield return null;   // one frame — after the respawn's Start() (the DD4 contract)
                // PB.3: the harness IS the IItemPrefabProvider (DD8) — restore resolves item
                // prefabs through GetPrefabForKey above.
                PlayerStateBuilder.Restore(_held, _tracked, mode, this);

                var health = _tracked.GetComponent<Health>();
                var lives = _tracked.GetComponent<PlayerStatusManager>().playerStatus.CurrentLives;
                // statuses/items = LIVE post-replay counts (not the DTO counts — unknown entries
                // skip), so the line reports what actually landed on the rebuilt player.
                var statuses = _tracked.GetComponent<StatusController>().Active.Count;
                var inv = _tracked.GetComponentInChildren<PlayerInventory>();
                var itemCount = inv?.Items?.Count ?? 0;
                var slot = inv != null ? inv.CurrentIndex : -1;
                Debug.Log($"[PB1Harness] RESTORED ({mode}) — health {health.Current}, lives {lives}, " +
                          $"state {_tracked.State}, statuses {statuses}, items {itemCount}, slot {slot}");
            }
            finally
            {
                _roundTripInFlight = false;   // guard can never stick, even if a restore throws mid-flight
            }
        }

        // V8 setup without JSON hand-editing mid-session (Rung 1 authoring plan).
        [ContextMenu("Corrupt held DTO: health = 999")]
        void CorruptHealthHigh() { _held.currentHealth = 999; Debug.Log("[PB1Harness] held DTO corrupted: health = 999"); }

        [ContextMenu("Corrupt held DTO: health = 0")]
        void CorruptHealthZero() { _held.currentHealth = 0; Debug.Log("[PB1Harness] held DTO corrupted: health = 0"); }

        // R5.2: probes the lives fail-alive floor (review R-01). PB.4 R4.1: the floor moved 1 → 0 under
        // OQ-PB4-B (X0 is now a legal last-life value), so 0 no longer trips it — this probe sets -1, the
        // smallest value that still exercises the clamp. Expect
        // "[PlayerStatus] RestoreLives clamped -1 → 0 (fail-alive floor)" on the next 9/0.
        [ContextMenu("Corrupt held DTO: lives = -1")]
        void CorruptLivesNegative() { _held.lives = -1; Debug.Log("[PB1Harness] held DTO corrupted: lives = -1"); }

        // PB.4 R5.1 (L6 sweep observability): DIRECT roster readout — count + ids. The [PlayerRoster]
        // joined/left logs let the sweep INFER no-stale-entry from symmetry; this catches the case
        // symmetry can't (a lingering entry with no matching left) with an explicit count. Throwaway
        // (pre-ship removal with the harness). Manual join — no System.Linq dependency.
        [ContextMenu("Log roster (L6): count + ids")]
        void LogRosterCount()
        {
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) { Debug.LogWarning("[PB1Harness] roster: no PlayerRoster instance"); return; }
            var w = roster.Wrappers;
            var ids = new System.Text.StringBuilder();
            for (int i = 0; i < w.Count; i++)
            {
                if (i > 0) ids.Append(", ");
                ids.Append(w[i] != null ? w[i].PlayerId : "<null>");
            }
            Debug.Log($"[PB1Harness] roster: {w.Count} wrapper(s) [{ids}]");
        }

        // --- PB.2 R3: cure keys + status probes ---

        // 6/7 handler. Targets by StackKey (typeof — Apply's refresh match rule), NOT the
        // registry string; the label is only for the echo. A false return is informational,
        // not an error (owner ruling at R3 approval): the R5 sweep must distinguish
        // "key didn't register" from "key registered, no target" (V8's quiet no-op).
        // TS.1 R2 (DD7, owner-ruled OQ-5(a)): provenance by explicit source — the SaveService
        // reason precedent ("debug-key" / "debug-menu"). Closes the D-2a/D-2b identical-line gap.
        const string SourceKey = "debug-key";
        const string SourceMenu = "debug-menu";

        void Cure(System.Type effectType, string label, string source)
        {
            if (_tracked == null) { Debug.LogWarning($"[PB1Harness] Cure: no tracked player (source: {source})"); return; }
            var cured = _tracked.GetComponent<StatusController>().Cure(effectType);
            Debug.Log(cured ? $"[PB1Harness] CURED {label} (source: {source})"
                            : $"[PB1Harness] Cure {label}: not active — no-op (source: {source})");
        }

        // V9 setup: an entry the registry can't construct — expect warn+skip on the next
        // 9/0 while health/lives/known statuses restore intact.
        [ContextMenu("Corrupt held DTO: add unknown status 'phantom-status'")]
        void CorruptAddUnknownStatus()
        {
            _held.activeStatuses ??= new List<StatusStateDTO>();
            _held.activeStatuses.Add(new StatusStateDTO { statusType = "phantom-status", elapsed = 1f, instanceState = "{}" });
            Debug.Log("[PB1Harness] held DTO corrupted: unknown status 'phantom-status' appended");
        }

        // V-ind setup: flip the FIRST captured status's blob to indefinite=true. Deliberately
        // rides the DTO restore path (no test-only construction API): a PASS proves the flag
        // round-trips AND the mechanism works. String replace is type-agnostic and safe here —
        // JsonUtility's output shape is stable and every registered blob carries the field.
        [ContextMenu("Corrupt held DTO: make first status indefinite")]
        void CorruptMakeFirstStatusIndefinite()
        {
            if (_held.activeStatuses == null || _held.activeStatuses.Count == 0)
            { Debug.LogWarning("[PB1Harness] no captured status to make indefinite — press 8 mid-status first"); return; }
            var entry = _held.activeStatuses[0];
            var rewritten = entry.instanceState.Replace("\"indefinite\":false", "\"indefinite\":true");
            if (rewritten == entry.instanceState)
            { Debug.LogWarning($"[PB1Harness] indefinite rewrite changed nothing — blob: {entry.instanceState}"); return; }
            entry.instanceState = rewritten;
            _held.activeStatuses[0] = entry;   // struct — write back
            Debug.Log($"[PB1Harness] held DTO: first status ({entry.statusType}) rewritten indefinite=true");
        }

        // V1b: a PB.1-era capture (no activeStatuses key) must deserialize null-safe —
        // JsonUtility ignores-missing leaves the list null; registry Restore treats null
        // as nothing-to-replay. Deterministic, no eyeballing.
        [ContextMenu("Legacy-JSON probe (PB.1-era DTO, no activeStatuses)")]
        void LegacyJsonProbe()
        {
            const string legacy = "{\"playerId\":\"\",\"deviceId\":\"\",\"wrapperState\":0," +
                "\"currentHealth\":7,\"lives\":3,\"items\":[],\"currentItemIndex\":0}";
            var dto = JsonUtility.FromJson<PlayerStateDTO>(legacy);
            Debug.Log($"[PB1Harness] LEGACY OK — health {dto.currentHealth}, lives {dto.lives}, " +
                      $"activeStatuses {(dto.activeStatuses == null ? "null (restore no-ops)" : dto.activeStatuses.Count.ToString())}");
        }

        // --- PB.3 R3: give-item + item probes ---

        // Give-item runs through Instantiate -> PickUpItem, the SAME path ItemStateRegistry
        // uses on restore, so a sweep that can pick items up is also exercising the restore
        // plumbing. Guarded: unlike the DTO-corrupt probes (which touch only _held), this
        // mutates the LIVE player — a mid-flight call would corrupt round-trip evidence, the
        // phantom-PASS class R-05 closed.
        void GiveItem(string key)
        {
            if (_roundTripInFlight) { Debug.Log("[PB1Harness] round-trip in flight — give-item ignored"); return; }
            if (_tracked == null) { Debug.LogWarning("[PB1Harness] Give item: no tracked player"); return; }

            var prefab = GetPrefabForKey(key);
            if (prefab == null)
            { Debug.LogWarning($"[PB1Harness] Give item: no prefab wired for key '{key}' — check _itemPrefabs."); return; }

            var inv = _tracked.GetComponentInChildren<PlayerInventory>();
            if (inv == null) { Debug.LogWarning("[PB1Harness] Give item: player has no PlayerInventory"); return; }

            var item = Instantiate(prefab).GetComponent<IItem>();
            if (item == null)
            { Debug.LogWarning($"[PB1Harness] Give item: prefab for '{key}' has no IItem component"); return; }

            inv.PickUpItem(item);
            Debug.Log($"[PB1Harness] GAVE item '{key}' — inventory now {inv.Items.Count}, slot {inv.CurrentIndex}");
        }

        [ContextMenu("Give item: candle")]    void GiveCandle()    => GiveItem("candle");
        [ContextMenu("Give item: key")]       void GiveKey()       => GiveItem("key");
        [ContextMenu("Give item: masterkey")] void GiveMasterKey() => GiveItem("masterkey");

        // V-safe setup: an item key the provider can't resolve — expect warn+skip on the next
        // 9/0 while health/lives/statuses and the KNOWN items restore intact.
        [ContextMenu("Corrupt held DTO: add unknown item 'ghostitem'")]
        void CorruptAddUnknownItem()
        {
            _held.items ??= new List<ItemStateDTO>();
            _held.items.Add(new ItemStateDTO { itemType = "ghostitem", instanceState = "" });
            Debug.Log("[PB1Harness] held DTO corrupted: unknown item 'ghostitem' appended");
        }

        // V-legacy for PB.3: the items key is ABSENT entirely (not merely empty — the PB.2-era
        // probe above already ships "items":[]). JsonUtility ignores-missing leaves the list
        // null, and ItemStateRegistry.Restore treats null as nothing-to-rebuild.
        [ContextMenu("PB.3 legacy-JSON probe (items key absent)")]
        void LegacyJsonProbeNoItems()
        {
            const string legacy = "{\"playerId\":\"\",\"deviceId\":\"\",\"wrapperState\":0," +
                "\"currentHealth\":7,\"lives\":3}";
            var dto = JsonUtility.FromJson<PlayerStateDTO>(legacy);
            Debug.Log($"[PB1Harness] LEGACY(no-items) OK — health {dto.currentHealth}, lives {dto.lives}, " +
                      $"items {(dto.items == null ? "null (restore no-ops)" : dto.items.Count.ToString())}, " +
                      $"currentItemIndex {dto.currentItemIndex}");
        }

        // CAPTURED-line segment: key + whether a blob rode along ("candle(blob), masterkey").
        // Blob CONTENTS are readable from the full-JSON line, same split as statuses.
        static string DescribeItems(List<ItemStateDTO> list)
        {
            if (list == null || list.Count == 0) return "0";
            var parts = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
                parts[i] = string.IsNullOrEmpty(list[i].instanceState)
                    ? list[i].itemType
                    : $"{list[i].itemType}(blob)";
            return $"{list.Count} [{string.Join(", ", parts)}]";
        }

        // CAPTURED-line segment: envelope facts only ("poison@2.0s"); authored duration
        // (hence remaining) lives in each blob and is readable from the full-JSON line.
        static string DescribeStatuses(List<StatusStateDTO> list)
        {
            if (list == null || list.Count == 0) return "0";
            var parts = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
                parts[i] = $"{list[i].statusType}@{list[i].elapsed:0.0}s";
            return $"{list.Count} [{string.Join(", ", parts)}]";
        }

        static string FirstMismatch(in PlayerStateDTO a, in PlayerStateDTO b)
        {
            if (a.playerId != b.playerId) return "playerId";
            if (a.deviceId != b.deviceId) return "deviceId";
            if (a.wrapperState != b.wrapperState) return "wrapperState";
            if (a.currentHealth != b.currentHealth) return "currentHealth";
            if (a.lives != b.lives) return "lives";
            if ((a.items?.Count ?? 0) != (b.items?.Count ?? 0)) return "items.Count";
            if (a.currentItemIndex != b.currentItemIndex) return "currentItemIndex";
            // PB.3 R3: walk BOTH item fields per entry. The count-only check above shipped in
            // PB.1 when items was inert; now that the list carries real payload, a lossy blob
            // (a dropped candle fuel value, a key that came back as the wrong variant) would
            // otherwise slip through and print ROUNDTRIP OK.
            var ai = a.items; var bi = b.items;
            for (int i = 0; i < (ai?.Count ?? 0); i++)
            {
                if (ai[i].itemType != bi[i].itemType) return $"items[{i}].itemType";
                if (ai[i].instanceState != bi[i].instanceState) return $"items[{i}].instanceState";
            }
            // PB.2 R3: the V1 self-check covers the new schema — count, then all four
            // fields per entry (envelope + blob), so a lossy status round-trip can never
            // print ROUNDTRIP OK.
            var ac = a.activeStatuses; var bc = b.activeStatuses;
            if ((ac?.Count ?? 0) != (bc?.Count ?? 0)) return "activeStatuses.Count";
            for (int i = 0; i < (ac?.Count ?? 0); i++)
            {
                if (ac[i].statusType != bc[i].statusType) return $"activeStatuses[{i}].statusType";
                if (ac[i].elapsed != bc[i].elapsed) return $"activeStatuses[{i}].elapsed";
                if (ac[i].tickAccumulator != bc[i].tickAccumulator) return $"activeStatuses[{i}].tickAccumulator";
                if (ac[i].instanceState != bc[i].instanceState) return $"activeStatuses[{i}].instanceState";
            }
            return null;
        }

        // Story 5.4 R2 (Step 1 / PB.6): snapshot → SAVE to disk → READ BACK from disk (parse +
        // the SAVE.2 validation pass) → carry → LOAD the target scene → the destination's
        // scene-placed P1 restores through the ONE Location-entry call site (Transition kind,
        // its carry arm). The DTO that crosses is the DISK copy, not the in-memory capture —
        // that is what makes it the save→load round-trip, not a memory shuttle. Throwaway;
        // retires with the harness. NOTE: writes the ACTIVE save slot (same as the S key).
        // R2 posture: the arriving P1 waits device-less (press to seat) — R3's device thread
        // removes that.
        [ContextMenu("5.4 Step 1: two-scene save → load → restore round-trip")]
        void TwoSceneRoundTrip()
        {
            if (_roundTripInFlight) { Debug.LogWarning("[PB1Harness] 5.4 Step 1: round-trip already in flight"); return; }
            if (_tracked == null || _tracked.PlayerId != "P1") { Debug.LogWarning("[PB1Harness] 5.4 Step 1: needs a tracked P1"); return; }
            if (string.IsNullOrEmpty(_roundTripTargetScene) || !Application.CanStreamedLevelBeLoaded(_roundTripTargetScene))
            {
                Debug.LogWarning($"[PB1Harness] 5.4 Step 1: target scene '{_roundTripTargetScene}' is not set or not in Build Settings — aborting (nothing saved).");
                return;
            }
            if (!SaveService.SaveNow("harness-5.4-step1"))
            {
                Debug.LogWarning("[PB1Harness] 5.4 Step 1: save failed — aborting before load.");
                return;
            }
            int slot = IT.Boot.SessionInfo.ActiveSlot;
            if (IT.Core.Save.SaveFile.ReadText(slot, out var json, out var reason) != IT.Core.Save.SaveFile.ReadOutcome.Read
                || !PlayerStateBuilder.ParseSaveGame(json, out var save))
            {
                Debug.LogWarning($"[PB1Harness] 5.4 Step 1: read-back of slot {slot} failed ({reason ?? "unparseable"}) — aborting before load.");
                return;
            }
            int corrupt = PlayerStateBuilder.ValidateSaveGame(ref save);
            var dto = save.primaryPlayer;
            Debug.Log($"[PB1Harness] 5.4 Step 1: saved + re-read slot {slot} from disk (corrupt fields {corrupt}) — " +
                      $"health {dto.currentHealth}, lives {dto.lives}, state {dto.wrapperState}, items {DescribeItems(dto.items)} " +
                      $"slot {dto.currentItemIndex}, statuses {DescribeStatuses(dto.activeStatuses)} → loading '{_roundTripTargetScene}'");
            LocationEntryCarry.Stash("P1", dto, _roundTripTargetScene);
            // 5.4 R3 parity with LocationTransporter's LOAD step: free the P1 slot + device
            // BEFORE the load, so the arriving scene-placed P1 allocates "P1" (its carry key)
            // regardless of whether Unity runs the new scene's Awake before the old OnDestroy.
            PlayerRoster.TryGetInstance()?.Deregister(_tracked);
            _tracked.ReleaseDevice();
            UnityEngine.SceneManagement.SceneManager.LoadScene(_roundTripTargetScene);
        }

        // SAVE.4 (R1 V3.5): the slot-2 probe vehicle — the picker is 4.6.1's; this
        // retires with the harness. Toggles between slots 1 and 2 (clamp warns if
        // saveSlotLimit is 1 — that warn is itself the SA-2 evidence).
        [ContextMenu("SAVE.4: toggle ActiveSlot 1<->2")]
        void ToggleActiveSlot()
        {
            IT.Boot.SessionInfo.ActiveSlot = IT.Boot.SessionInfo.ActiveSlot == 1 ? 2 : 1;
            Debug.Log($"[SaveLoad] harness: ActiveSlot now {IT.Boot.SessionInfo.ActiveSlot}");
        }

        // Debug-menu story R2 (DD2 ruled: the harness stays the OWNER) — menu
        // front-end entry points, mirroring the digit-key handlers VERBATIM (same
        // calls → same logs, the D-2 parity evidence). Internal: only the
        // DebugMenu calls these; they retire with the harness.
        // TS.1 R2 (closes quality-audit #35 / R0 G7): the menu entries honor the SAME in-flight
        // guard as the digit keys (Update's R-05 block) — no capture/cure/round-trip mid-flight.
        bool MenuBlockedInFlight()
        {
            if (!_roundTripInFlight) return false;
            Debug.Log("[PB1Harness] round-trip in flight — menu action ignored");
            return true;
        }
        internal void MenuCapture() { if (!MenuBlockedInFlight()) Capture(); }
        internal void MenuRoundTripTransition() { if (!MenuBlockedInFlight()) StartCoroutine(RoundTrip(RestoreMode.Transition)); }
        internal void MenuRoundTripLoad() { if (!MenuBlockedInFlight()) StartCoroutine(RoundTrip(RestoreMode.Load)); }
        internal void MenuCurePoison() { if (!MenuBlockedInFlight()) Cure(typeof(PoisonEffect), "poison", SourceMenu); }
        internal void MenuCureOnFire() { if (!MenuBlockedInFlight()) Cure(typeof(OnFireEffect), "onfire", SourceMenu); }
        internal void MenuToggleActiveSlot() => ToggleActiveSlot();

        // Makes the spawn marker visible in the Scene view without needing a sprite.
        void OnDrawGizmos()
        {
            if (_spawnPoint == null) return;
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(_spawnPoint.position, 0.4f);
        }
    }
}
