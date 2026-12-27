using System;

namespace IT.Core.Config
{
    // Plain [Serializable] mirror of game-settings.json (minimal v1 schema; Story 2.2 extends it
    // with input options etc.). Field names MUST match the JSON keys exactly — JsonUtility is
    // case-sensitive and ignores unknown/missing keys (missing → these defaults).
    [Serializable]
    public class GameSettings
    {
        public string gameType = "Topdown";
        public int maxPlayers = 4;
        public int defaultLivesCount = GameConfig.FallbackDefaultLives;   // PB.1: global lives seed; LevelConfig per-scenario override lands in PB.5
        public bool backpackEnabled = false;
        public bool itemsUpgradable = false;
        public bool saveEnabled = false;
        public bool craftingEnabled = false;
        public bool dialogueEnabled = false;
        // SAVE.4 (owner re-ruling 2026-08-19, kickoff REOPENING block): how many save
        // slots the game supports (1-5). Missing/invalid falls back to 1 (validated
        // in GameConfig, Story-2.3 pattern).
        public int saveSlotLimit = GameConfig.FallbackSaveSlotLimit;

        // Story 5.5 (OQ-3 / OQ-4 ruled 2026-12-16): multi-player edge policy tuning, editable without a
        // recompile (C-B, ARCHITECTURE §12: global tuning → this file). Starting values; invalid → the
        // GameConfig fallbacks (Story 2.3 pattern).
        public float trailSampleSpacing = GameConfig.FallbackTrailSampleSpacing;          // world units between leader-trail samples
        public int trailLength = GameConfig.FallbackTrailLength;                          // samples kept per player
        public float catchUpSpacing = GameConfig.FallbackCatchUpSpacing;                  // min distance from the leader / other placed players
        public float slideCatchUpTimeoutSeconds = GameConfig.FallbackSlideCatchUpTimeout; // Slide catch-up deferral bound
        public float maxPlayerSeparation = GameConfig.NoSeparationCap;                    // optional cap on the separation box (the view less 1 each side); 0 = no cap

        // SV-1 (owner-ruled 2026-12-19, OQ-1): the content prefab's Resources-relative name (C-B:
        // an identity is a plain string id). A consuming project points this at its own prefab.
        public string contentPrefab = GameConfig.FallbackContentPrefab;

        // QA #41 (owner-ruled 2026-12-24, OQ-1): after the death animation of a player who is OUT OF
        // LIVES, true leaves the body in the scene (faded to 40%), false removes it. A death with lives
        // left ignores this: the respawn always replaces the body (OQ-2).
        public bool keepBodyWhenOutOfLives = false;

        // Epic 6 Story 6.4 (PRD OQ-3, owner-ruled OQ-16 2026-12-24): the pixel grid the camera snaps to.
        // 64 = the player art. Art at other PPUs does not sit on this grid (content debt, not Epic 6).
        public int pixelsPerUnit = GameConfig.FallbackPixelsPerUnit;

        // Multiplayer rules MP-1 (owner-ruled 2026-12-24): "Shared" (default) or "Player1".
        public string multiplayerPriority = "Shared";
    }
}
