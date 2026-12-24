using System.Collections;
using System.Collections.Generic;
using UnityEngine;

//the hud will manage the screens
namespace IT.Player.StateMachine.States
{
    // Minimal safe death state (Story 1.4 / refactor WS3.5): stops the player and throws nowhere.
    // Full death presentation (animation, HUD, respawn) is later feature work; 0-HP entry is Story 4.2.
    public class PlayerDeathState : PlayerStateBase
    {
        public override void EnterState(PlayerStateMachine stateManager)
        {
            // Stop residual motion; input is already gated (UseItem/Interact only fire from idle).
            if (stateManager.rb != null) stateManager.rb.linearVelocity = Vector2.zero;
            Debug.Log("[PlayerDeathState] entered");

            // QA #41 (owner-ruled 2026-12-24): start the death animation. The component sits on the
            // player prefab root beside PlayerWrapper (OQ-4: added by the owner in the Inspector).
            // Missing: one clear error per death, and death behaves as before #41 (no animation,
            // respawn on the 1 s timer, an out-of-lives body stays): SpawnManager checks the same
            // component and keeps its old path when it is absent.
            var presentation = stateManager.GetComponent<IT.Player.Status.PlayerDeathPresentation>();
            if (presentation != null)
            {
                presentation.Begin();
            }
            else
            {
                var w = stateManager.GetComponent<IT.Player.Control.PlayerWrapper>();
                Debug.LogError($"[PlayerDeath] {(w != null ? w.PlayerId : stateManager.name)}: no PlayerDeathPresentation " +
                               "on the player — no death animation; death behaves as before (respawn on the 1 s timer, " +
                               "an out-of-lives body stays). Fix: open Assets/Prefabs/Player/Player.prefab, select the root " +
                               "'Player', Add Component > Player Death Presentation, then File > Save Project.", stateManager);
            }
        }

        public override void UpdateState(PlayerStateMachine stateManager) { }

        public override void FixedUpdateState(PlayerStateMachine stateManager) { }   // no Move → player stays put

        public override void ExitState(PlayerStateMachine stateManager) { }

        public override void Action(PlayerStateMachine stateManager) { }
    }
}
