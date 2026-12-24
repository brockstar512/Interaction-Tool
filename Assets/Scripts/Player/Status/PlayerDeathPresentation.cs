using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using IT.Effects.Flash;
using IT.Player.Control;

namespace IT.Player.Status
{
    // QA #41 (owner-ruled 2026-12-24, plan qa41-death-animation-plan.md §7): the death animation step,
    // with ONE defined "finished" moment. Placeholder look (OQ-5): blink, then fade. The ending is set by
    // whoever decides it (SpawnManager), before the blink ends:
    //   Removed — fade fully out by the finished moment (every death with lives left, and an
    //             out-of-lives death with keepBodyWhenOutOfLives false), so the body never pops out of
    //             sight part-faded;
    //   Kept    — fade to 40% and stay there (out of lives, keepBodyWhenOutOfLives true).
    // If nobody has set it when the blink ends, it fades fully out (the common case) and says so.
    //
    // Game time (Time.deltaTime): it freezes under the pause and under a transition cover, like the
    // 1 s respawn timer. When real art arrives, only this component changes (an Animator clip, its end
    // as the finished moment); the rest of the code sees Begin / SetEnding / Finished / Completed.
    //
    // Lives on the player prefab ROOT, beside PlayerWrapper (OQ-4: the owner adds it in the Inspector).
    // Missing component = one LogError per death in PlayerDeathState, and death behaves as before #41.
    public class PlayerDeathPresentation : MonoBehaviour
    {
        public enum Ending { Unset, Removed, Kept }

        public const float KeptAlpha = 0.4f;
        const float BlinkShare = 0.5f;        // first half blinks, second half fades
        const float BlinkInterval = 0.08f;    // seconds per on/off step

        [Tooltip("Length of the whole placeholder death animation (blink, then fade), in seconds of game time.")]
        [SerializeField] float _seconds = 0.8f;

        [Tooltip("The sprites the placeholder blinks and fades. Filled on Add Component from the children " +
                 "named 'Visual Root' (the body), 'Shadow' and 'Item Origin' (the held item). 'Item Detection' " +
                 "(the overlap-check helper) is deliberately not included.")]
        [SerializeField] List<SpriteRenderer> _renderers = new List<SpriteRenderer>();

        static readonly string[] DefaultRendererNames = { "Visual Root", "Shadow", "Item Origin" };

        public bool Playing { get; private set; }
        public bool Finished { get; private set; }
        public Ending CurrentEnding { get; private set; } = Ending.Unset;

        /// <summary>Raised once, at the finished moment.</summary>
        public event Action<PlayerDeathPresentation> Completed;

        string Id
        {
            get
            {
                var w = GetComponent<PlayerWrapper>();
                return w != null && !string.IsNullOrEmpty(w.PlayerId) ? w.PlayerId : name;
            }
        }

        // Runs when the component is added in the Inspector (and on the Reset menu item).
        void Reset() => FillDefaultRenderers();

        void FillDefaultRenderers()
        {
            _renderers.Clear();
            foreach (var sr in GetComponentsInChildren<SpriteRenderer>(true))
                if (Array.IndexOf(DefaultRendererNames, sr.gameObject.name) >= 0)
                    _renderers.Add(sr);
        }

        /// <summary>Start the death animation. Called by PlayerDeathState.EnterState. Idempotent.</summary>
        public void Begin()
        {
            if (Playing || Finished) return;
            _renderers.RemoveAll(r => r == null);
            if (_renderers.Count == 0)
            {
                FillDefaultRenderers();
                Debug.LogWarning($"[PlayerDeath] {Id}: no sprite renderers listed — using the children named " +
                                 $"{string.Join(", ", DefaultRendererNames)} ({_renderers.Count} found).", this);
            }
            // The hurt flash drives the body's alpha too (DOTween); stop it so the two never fight
            // (the K debug death does not stop it, PlayerStatusManager.cs:79-80).
            GetComponentInChildren<IFlashable>()?.StopFlash();
            Playing = true;
            Debug.Log($"[PlayerDeath] {Id} death animation started (placeholder, {_seconds:0.##}s)");
            StartCoroutine(Run());
        }

        /// <summary>Set how the animation ends. SpawnManager calls this in the frame of the death.</summary>
        public void SetEnding(Ending ending)
        {
            if (ending == Ending.Unset || Finished) return;
            CurrentEnding = ending;
        }

        IEnumerator Run()
        {
            float total = Mathf.Max(0.05f, _seconds);
            float blinkEnd = total * BlinkShare;

            float t = 0f, nextToggle = BlinkInterval;
            bool visible = true;
            while (t < blinkEnd)
            {
                t += Time.deltaTime;
                if (t >= nextToggle)
                {
                    visible = !visible;
                    SetAlpha(visible ? 1f : 0f);
                    nextToggle += BlinkInterval;
                }
                yield return null;
            }
            SetAlpha(1f);

            if (CurrentEnding == Ending.Unset)
            {
                CurrentEnding = Ending.Removed;
                Debug.Log($"[PlayerDeath] {Id}: no ending set by the end of the blink — fading fully out (default)");
            }
            float target = CurrentEnding == Ending.Kept ? KeptAlpha : 0f;

            float fade = total - blinkEnd, f = 0f;
            while (f < fade)
            {
                f += Time.deltaTime;
                SetAlpha(Mathf.Lerp(1f, target, f / fade));
                yield return null;
            }
            SetAlpha(target);

            Playing = false;
            Finished = true;
            Debug.Log($"[PlayerDeath] {Id} death animation finished " +
                      (CurrentEnding == Ending.Kept ? "(faded to 40%; the body stays)" : "(faded out)"));
            Completed?.Invoke(this);
        }

        void SetAlpha(float a)
        {
            for (int i = 0; i < _renderers.Count; i++)
            {
                var sr = _renderers[i];
                if (sr == null) continue;
                var c = sr.color;
                c.a = a;
                sr.color = c;
            }
        }
    }
}
