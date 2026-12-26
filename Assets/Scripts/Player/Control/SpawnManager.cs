using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

namespace IT.Player.Control
{
    using IT.Player.Status;

    // Story PB.4 (DD2) — the lifecycle orchestrator for death-respawn. Hosted on SystemsRoot
    // (added in SystemsRoot.Create AFTER PlayerRoster; reached via SystemsRoot.Instance.Spawn),
    // so it exists in EVERY scene without Inspector wiring — which is what makes L9's join-race
    // environment automatic (both direct-play and Boot paths). Plain MonoBehaviour, NOT a
    // Singleton<T> (C-C: no new singleton; access goes through the existing SystemsRoot singleton).
    //
    // R2 = INERT SCAFFOLD: owns the SpawnMarker registry (self-registered, mirroring
    // SegmentBounds -> SegmentManager) and exposes the spawn point. The death signal, the 1s
    // respawn timer, the FRESH rebuild, the lives decrement-before-check, and the SETTER for the
    // slot/device respawn reservation (PlayerRoster.PendingSlot / PendingJoinDevice) all land at
    // R3 — nothing calls a respawn here yet, so the join race / slot-collision window does not
    // exist until R3.
    public class SpawnManager : MonoBehaviour
    {
        // One marker per scene in v1 (OQ-PB4-C). If a scene mis-authors two, the latest wins
        // (warned). A scene with none -> HasMarker false -> R3's respawn uses the death position.
        // Story 5.4 R4 (OQ-4 ruled): the single slot became a KEYED SET with "" as the
        // distinguished default. Every pre-5.4 marker has an empty id, so it lands on key ""
        // and reproduces the single-slot semantics exactly (same latest-wins warn, same
        // fallback) — HasMarker / SpawnPoint read ONLY the default (the respawn path is
        // unchanged). Named markers are arrival targets for LocationTransporter.
        readonly System.Collections.Generic.Dictionary<string, SpawnMarker> _markers = new();

        public bool HasMarker => _markers.ContainsKey("");

        // The respawn point: the registered DEFAULT marker's position, or the caller's fallback
        // (the death position) when none is registered (fail-alive, OQ-PB4-C).
        public Vector3 SpawnPoint(Vector3 fallback)
            => _markers.TryGetValue("", out var m) && m != null ? m.transform.position : fallback;

        // 5.4 R4: arrival resolution. A named id that is registered → its position. Otherwise
        // NOT found (the caller applies OQ-5(a): loud warn + the default marker).
        public bool TryGetNamed(string id, out Vector3 position)
        {
            position = default;
            if (string.IsNullOrEmpty(id) || !_markers.TryGetValue(id, out var m) || m == null) return false;
            position = m.transform.position;
            return true;
        }

        // Story 5.5 R3 (DD-2, OQ-2 ruled): the SPAWN GROUP of a registered marker — point 0 = the
        // marker itself, then its direct children in hierarchy order. A named id that is registered →
        // its group; otherwise NOT found (the caller applies OQ-5(a): loud warn + the default
        // marker's group). Respawn still reads point 0 only (SpawnPoint above is unchanged).
        public bool TryGetGroup(string id, out System.Collections.Generic.List<Vector3> points)
        {
            points = null;
            if (!_markers.TryGetValue(id ?? "", out var m) || m == null) return false;
            points = m.GroupPoints();
            return true;
        }

        // Self-registration surface (push, mirrors SegmentManager.Register / SegmentBounds).
        public void Register(SpawnMarker marker)
        {
            if (marker == null) return;
            var key = marker.Id;
            if (_markers.TryGetValue(key, out var existing) && existing != null && existing != marker)
                Debug.LogWarning(key.Length == 0
                    ? $"[SpawnManager] a second SpawnMarker registered ('{marker.name}') — v1 expects one per scene; the latest wins."
                    : $"[SpawnManager] a second SpawnMarker with id '{key}' registered ('{marker.name}') — ids are unique per scene; the latest wins.",
                    marker);
            _markers[key] = marker;
        }

        public void Unregister(SpawnMarker marker)
        {
            if (marker == null) return;
            if (_markers.TryGetValue(marker.Id, out var m) && m == marker) _markers.Remove(marker.Id);
        }

        // --- Story PB.4 R3 — death -> FRESH respawn ---

        // Seconds a dead player waits before respawning (DD8, C-B: hardcoded v1; the LocationConfig
        // extraction hook is PB.5).
        const float RespawnDelaySeconds = 1f;

        // The player prefab for a FRESH respawn. INJECTED by whoever wires the boot path (arch D1):
        // GameBootstrap sets it alongside roster.PlayerPrefab (production); the throwaway harness sets
        // it from its own _playerPrefab (test). SpawnManager never knows the harness exists — this is
        // the IItemPrefabProvider-style injection from PB.3, not coupling (OQ-PB4-F / R3-Q4). Null ->
        // respawn warns and aborts.
        public GameObject PlayerPrefab { get; set; }

        // Called by PlayerStatusManager on death (both HealthDepleted and the K debug converge there).
        public void RequestRespawn(PlayerWrapper wrapper)
        {
            if (wrapper == null) { Debug.LogWarning("[SpawnManager] RequestRespawn(null) — ignored"); return; }

            // Capture identity + the DECREMENTED remaining-respawns count while the dying wrapper is
            // still valid. Decrement BEFORE the check (DD6 B-guard). Under OQ-PB4-B (ruled 2026-07-24)
            // "lives" = REMAINING RESPAWNS: newLives >= 0 respawns (0 = last life, a legal live X0 state);
            // only a death AT 0 (newLives < 0) is game over. Decrement-first also keeps a negative out of
            // the respawn's RestoreLives — the game-over branch below diverts it before RestoreLives(0..).
            var psm = wrapper.GetComponent<PlayerStatusManager>();
            int oldLives = psm != null ? psm.playerStatus.CurrentLives : 0;
            int newLives = oldLives - 1;
            string slot = wrapper.PlayerId;

            // R3.1 observability (mirrors the R2.5-3 roster joined/left logs): log the decrement BEFORE
            // the spawn so the sweep's L1 reads the DD6 B-guard ordering (decrement-then-check) off the
            // console. Captured slot here is correct — the fresh wrapper does not exist yet.
            Debug.Log($"[SpawnManager] {slot} died — lives {oldLives} → {newLives}");

            if (newLives < 0)
            {
                // Died at 0 remaining respawns → game over (OQ-PB4-B lives semantics). The wrapper is
                // DONE — deregister it (leaving it registered forever is the stale-entry bug reborn) but
                // do NOT respawn. Game-over PRESENTATION stays OQ-PB4-B (deferred, post-v1); the player
                // stays dead (PlayerDeathState).
                Debug.Log($"[SpawnManager] {slot} out of lives — game over (presentation: 4.6.1 session screen below; per-player = the reservation)");
                // PB.4.5 R3 (§7.3 Option A): reserve BEFORE Deregister so the slot is never
                // observable as free — a joiner racing this frame must not inherit it.
                PlayerRoster.TryGetInstance()?.ReserveSlotGameOver(slot);
                PlayerRoster.TryGetInstance()?.Deregister(wrapper);

                // QA #41 (owner-ruled 2026-12-24, OQ-1/OQ-5): after the death animation the setting
                // decides — keep the body (fade to 40%, stays) or remove it (fade out, destroyed).
                // No PlayerDeathPresentation: nothing here, the body stays as before #41 (OQ-4; the
                // death state already logged the error).
                var deathFx = wrapper.GetComponent<IT.Player.Status.PlayerDeathPresentation>();
                if (deathFx != null)
                {
                    bool keep = IT.Boot.SystemsRoot.Instance?.Config?.KeepBodyWhenOutOfLives ?? false;
                    deathFx.SetEnding(keep ? IT.Player.Status.PlayerDeathPresentation.Ending.Kept
                                           : IT.Player.Status.PlayerDeathPresentation.Ending.Removed);
                    StartCoroutine(SettleBodyAfterDeath(deathFx, slot, keep));
                }

                // 4.6.1 R4 (DD5, DQ-8 ruled): SESSION game-over = ALL slots out — after
                // this Deregister, zero registered wrappers means nobody is left (a
                // Suspended player is still registered, so an unplugged pad does NOT
                // trigger this). The lifecycle owner sends the screen (the epic's
                // premise); null-soft: no Screen module -> named log, state stands
                // (the pre-4.6 behavior).
                if ((PlayerRoster.TryGetInstance()?.Wrappers.Count ?? 0) == 0)
                {
                    var screen = IT.Boot.SystemsRoot.Instance?.Presentation != null
                        ? IT.Boot.SystemsRoot.Instance.Presentation.Screen : null;
                    if (screen == null)
                    {
                        Debug.Log("[SpawnManager] session game over — no Screen module in this scene; state stands.");
                    }
                    else
                    {
                        Debug.Log("[SpawnManager] session game over — all slots out; game-over screen requested.");
                        screen.Enqueue(new IT.Presentation.PromptRequest
                        {
                            Title = "GAME OVER",
                            Body = "All players are out of lives.",
                            Priority = IT.Presentation.PromptPriority.GameOver,
                            PadNavigable = true,   // IO.1 Part F
                            Options = new (string, System.Action)[]
                            {
                                ("Continue", () =>
                                {
                                    // OQ-B(1) + OQ-C(1): mercy + reload THROUGH BOOT —
                                    // the entire verified boot branch re-runs; no
                                    // in-session load path exists in v1.
                                    IT.Boot.SessionInfo.RequestMercyRefill();
                                    UnityEngine.SceneManagement.SceneManager.LoadScene(0);
                                }),
                                ("Quit to Title", () =>
                                {
                                    if (Application.CanStreamedLevelBeLoaded("Title"))
                                        UnityEngine.SceneManagement.SceneManager.LoadScene("Title");
                                    else
                                        Debug.LogWarning("[SpawnManager] Title scene missing from Build Settings — run Tools > '4.6.1 R4: Generate Title scene' once, then retry.");
                                }),
                            },
                        });
                    }
                }
                return;
            }

            // Dead wrapper stays REGISTERED + PAIRED through the delay (R3-Q2): shrinks DD9's join-race
            // window to the swap frame instead of the whole 1s.
            Debug.Log($"[SpawnManager] {slot} respawning in {RespawnDelaySeconds}s");
            // QA #41 (OQ-2): with lives left the setting does not apply; the respawn replaces the body,
            // so the animation always fades fully out.
            wrapper.GetComponent<IT.Player.Status.PlayerDeathPresentation>()
                ?.SetEnding(IT.Player.Status.PlayerDeathPresentation.Ending.Removed);
            // Story 5.5 R4: keep a handle so a transition can TAKE the pending respawn (OQ-5).
            var device = wrapper.PairedDevice;
            var co = StartCoroutine(RespawnAfterDelay(wrapper, slot, newLives, device, wrapper.transform.position));
            _pending[wrapper] = new PendingRespawn { slot = slot, lives = newLives, device = device, routine = co };
        }

        // --- Story 5.5 R4 (OQ-5 ruled 2026-12-16): a Dead player mid-timer is a playing character ---
        // A transition that carries players carries the Dead too: it TAKES the pending respawn (the
        // timer stops) and completes it at the player's point in the ARRIVAL's spawn group — for
        // Transport and Scene alike — instead of at the default marker. The death has already cost
        // the life: RequestRespawn decremented BEFORE starting the timer, and the taken count is
        // that decremented value, restored on the respawned player.
        struct PendingRespawn
        {
            public string slot;
            public int lives;
            public InputDevice device;
            public Coroutine routine;
        }
        readonly System.Collections.Generic.Dictionary<PlayerWrapper, PendingRespawn> _pending = new();

        /// <summary>True when this Dead wrapper has a respawn timer running.</summary>
        public bool HasPendingRespawn(PlayerWrapper wrapper) => wrapper != null && _pending.ContainsKey(wrapper);

        /// <summary>
        /// Stop a Dead wrapper's respawn timer and hand back what it captured: the decremented lives
        /// and the device to thread. False when no respawn is pending for it.
        /// </summary>
        public bool TryTakePendingRespawn(PlayerWrapper wrapper, out int lives, out InputDevice device)
        {
            lives = 0;
            device = null;
            if (wrapper == null || !_pending.TryGetValue(wrapper, out var p)) return false;
            if (p.routine != null) StopCoroutine(p.routine);
            _pending.Remove(wrapper);
            lives = p.lives;
            device = p.device;
            Debug.Log($"[SpawnManager] {p.slot} pending respawn taken (lives {lives}) — completes at the arrival");
            return true;
        }

        /// <summary>
        /// Complete a TAKEN respawn now, at <paramref name="position"/> (the arrival group point, or a
        /// catch-up spot): the same swap the timer runs. Returns the fresh wrapper, or null on abort.
        /// </summary>
        public PlayerWrapper CompleteRespawnAt(PlayerWrapper old, int lives, InputDevice device, Vector3 position)
        {
            if (old == null) return null;
            string slot = old.PlayerId;
            if (PlayerPrefab == null)
            {
                Debug.LogWarning($"[SpawnManager] respawn aborted for {slot} — no PlayerPrefab wired " +
                    "(GameBootstrap or the harness must set SpawnManager.PlayerPrefab).");
                return null;
            }
            return SwapToFresh(old, slot, lives, device, position);
        }

        // QA #41: the longest a respawn or a body removal waits for the death animation (game time).
        const float DeathAnimationCapSeconds = 5f;

        // QA #41 (OQ-1/OQ-5): an out-of-lives body, after its death animation: removed (destroyed;
        // its OnDestroy → Deregister is the idempotent no-op, R2.5) or kept (left faded in the scene,
        // still in PlayerDeathState; Story 7.1's revive may use it). If the body's scene unloads first,
        // it simply ends.
        IEnumerator SettleBodyAfterDeath(IT.Player.Status.PlayerDeathPresentation deathFx, string slot, bool keep)
        {
            float waited = 0f;
            while (deathFx != null && !deathFx.Finished && waited < DeathAnimationCapSeconds)
            {
                waited += Time.deltaTime;
                yield return null;
            }
            if (deathFx == null) yield break;   // scene unloaded with the body
            if (!deathFx.Finished)
                Debug.LogWarning($"[SpawnManager] {slot}: death animation not finished after {DeathAnimationCapSeconds}s — settling the body anyway");
            if (keep)
            {
                Debug.Log($"[PlayerDeath] {slot} body kept (keepBodyWhenOutOfLives)");
            }
            else
            {
                Debug.Log($"[PlayerDeath] {slot} body removed (out of lives)");
                Destroy(deathFx.gameObject);
            }
        }

        IEnumerator RespawnAfterDelay(PlayerWrapper old, string slot, int lives, InputDevice device, Vector3 deathPos)
        {
            yield return new WaitForSeconds(RespawnDelaySeconds);

            // QA #41 (accepted shape): the respawn waits for the death animation's finished moment when
            // it runs longer than the 1 s timer (never with the 0.8 s default). The pending entry stays
            // until the swap, so a transition can still TAKE the respawn meanwhile (5.5 R4; it cuts the
            // animation short). Capped so a broken animation cannot block a respawn.
            var deathFx = old != null ? old.GetComponent<IT.Player.Status.PlayerDeathPresentation>() : null;
            if (deathFx != null && !deathFx.Finished)
            {
                float waited = 0f;
                while (old != null && deathFx != null && !deathFx.Finished && waited < DeathAnimationCapSeconds)
                {
                    waited += Time.deltaTime;
                    yield return null;
                }
                if (old != null && deathFx != null && !deathFx.Finished)
                    Debug.LogWarning($"[SpawnManager] {slot}: death animation not finished after {DeathAnimationCapSeconds}s — respawning anyway");
            }
            _pending.Remove(old);   // 5.5 R4: the timer ran out; nothing left for a transition to take

            // Robust to the captured wrapper dying externally mid-window (scene unload during the 1s):
            // abort rather than NRE (R3-Q2 req2). SpawnManager lives on SystemsRoot (DontDestroyOnLoad),
            // so the coroutine host itself is stable across scene loads.
            if (old == null)
            {
                Debug.LogWarning($"[SpawnManager] respawn aborted for {slot} — wrapper destroyed mid-window (scene unload?)");
                yield break;
            }
            if (PlayerPrefab == null)
            {
                Debug.LogWarning($"[SpawnManager] respawn aborted for {slot} — no PlayerPrefab wired " +
                    "(GameBootstrap or the harness must set SpawnManager.PlayerPrefab).");
                yield break;
            }

            // Ruling D (2026-12-25; built 2026-12-26 ahead of Story 7.1): the spot is chosen exactly as
            // before, then checked against every living player's separation box; outside it, the player
            // goes beside the nearest living player on that player's trail. Solo / inside = unchanged.
            Vector3 pos = SpawnPoint(deathPos);
            var policy = IT.Boot.SystemsRoot.Instance?.EdgePolicy;
            if (policy != null && policy.TryRespawnFallback(old, deathPos, pos, out var safe, out var note))
            {
                Debug.Log(note);
                pos = new Vector3(safe.x, safe.y, pos.z);
            }

            SwapToFresh(old, slot, lives, device, pos);
        }

        // Story 5.5 R4: the swap below was the tail of RespawnAfterDelay, MOVED here unchanged so a
        // transition can run it at the arrival point (CompleteRespawnAt). The timer path passes
        // SpawnPoint(deathPos), exactly the position it used before.
        PlayerWrapper SwapToFresh(PlayerWrapper old, string slot, int lives, InputDevice device, Vector3 pos)
        {
            // Atomic swap (R2.5-1 order): deregister old + release its device BEFORE Instantiate, so the
            // reclaim of the slot AND the re-pair of the device both see them free (the deferred
            // OnDestroy would run too late). Then thread identity (PendingSlot) + device continuity
            // (PendingJoinDevice) per DD10/DD6, destroy old, spawn FRESH, restore the decremented lives.
            var roster = PlayerRoster.TryGetInstance();
            roster?.Deregister(old);          // OnDestroy fires Deregister again -> idempotent no-op (R2.5)
            old.ReleaseDevice();              // free the device now, not at the deferred OnDestroy

            PlayerRoster.PendingSlot = slot;
            PlayerRoster.PendingJoinDevice = device;

            Destroy(old.gameObject);
            var go = Instantiate(PlayerPrefab, pos, Quaternion.identity);   // FRESH (DD1) — prefab defaults, not a DTO restore

            // The fresh Awake re-seeded lives to full from config; overwrite with the decremented count.
            // (lives >= 1 here — the 0 case diverted to game-over above, so RestoreLives's floor never bites.)
            var freshPsm = go.GetComponent<PlayerStatusManager>();
            if (freshPsm != null) freshPsm.playerStatus.RestoreLives(lives);

            // R3.1: log the NEW wrapper's ACTUAL PlayerId (observed state, not the captured intent) — a
            // reclaim misfire (R2.5-1 slot-collision class) then surfaces as "P1 died... P2 respawned"
            // instead of being masked by echoing the requested slot. Falls back to the captured slot
            // only if the prefab somehow lacks a PlayerWrapper (already validated upstream).
            var freshWrapper = go.GetComponent<PlayerWrapper>();
            Debug.Log($"[SpawnManager] {(freshWrapper != null ? freshWrapper.PlayerId : slot)} " +
                $"respawned at {pos} (marker={HasMarker}, lives {lives})");
            return freshWrapper;
        }
    }
}
