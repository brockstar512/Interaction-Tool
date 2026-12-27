using UnityEngine;

namespace IT.Core.Config
{
    // Immutable runtime accessor over the parsed settings (C-B: plain C#, not a ScriptableObject).
    public class GameConfig
    {
        public GameType GameType { get; }
        public int MaxPlayers { get; }
        public int DefaultLivesCount { get; }
        public bool BackpackEnabled { get; }
        public bool ItemsUpgradable { get; }
        public bool SaveEnabled { get; }
        public bool CraftingEnabled { get; }
        public bool DialogueEnabled { get; }

        // Single source for the lives fallback (review R-13): the GameSettings field default,
        // the invalid-value fallback below, and PlayerStatusManager's defensive seed all read
        // this — the three literals can no longer diverge. (MaxPlayers' 4 has the same two-site
        // shape — left as-is per the R-13 lives-only scope; quality-audit #15 covers the config
        // bounds audit.)
        public const int FallbackDefaultLives = 3;

        // 4.6.3 (OQ-C ruled: consolidate — audit #28 closes there): the MaxPlayers
        // fallback the header note above deferred ("left as-is per the R-13
        // lives-only scope") — now the ONE fallback site; PlayerRoster's and
        // HUDManager's `?? 4` literals both read this.
        public const int FallbackMaxPlayers = 4;

        // SAVE.4 (DD1, R-13 one-source shape): save-slot cap. Valid range 1-5 (owner
        // re-ruling 2026-08-19); invalid/missing falls back HERE, not to a literal.
        public const int FallbackSaveSlotLimit = 1;
        public int SaveSlotLimit { get; }

        // Story 5.5 (OQ-3 / OQ-4): multi-player edge policy tuning. Fallbacks are the ruled starting values.
        public const float FallbackTrailSampleSpacing = 0.5f;
        public const int   FallbackTrailLength = 8;
        public const float FallbackCatchUpSpacing = 0.75f;
        public const float FallbackSlideCatchUpTimeout = 0.5f;
        // Owner ruling 2026-12-26: the separation box is the camera view less 1 each side; this is only an
        // optional cap on it. 0 = no cap (the default); a negative value warns and means no cap.
        public const float NoSeparationCap = 0f;
        public const float FallbackMaxPlayerSeparation = NoSeparationCap;
        public float TrailSampleSpacing { get; }
        public int   TrailLength { get; }
        public float CatchUpSpacing { get; }
        public float SlideCatchUpTimeoutSeconds { get; }
        public float MaxPlayerSeparation { get; }

        // SV-1 (OQ-1 addition): the GameContent prefab's name under any Resources folder.
        public const string FallbackContentPrefab = "GameContent";
        public string ContentPrefab { get; }

        // QA #41 (OQ-1): keep an out-of-lives player's body after its death animation.
        public bool KeepBodyWhenOutOfLives { get; }

        // Epic 6 Story 6.4 (OQ-16): pixels per world unit for camera snapping. Invalid → this fallback.
        public const int FallbackPixelsPerUnit = 64;
        public int PixelsPerUnit { get; }

        // Multiplayer rules MP-1: Shared (default) or Player1; unknown → Shared, warned.
        public MultiplayerPriority MultiplayerPriority { get; }

        public GameConfig(GameSettings s)
        {
            GameType        = ParseGameType(s.gameType);

            if (s.maxPlayers <= 0)
            {
                Debug.LogWarning($"[GameConfig] Field 'maxPlayers': value {s.maxPlayers} is invalid (must be > 0) — defaulting to 4.");
                MaxPlayers = 4;
            }
            else
            {
                MaxPlayers = s.maxPlayers;
            }

            if (s.defaultLivesCount <= 0)
            {
                Debug.LogWarning($"[GameConfig] Field 'defaultLivesCount': value {s.defaultLivesCount} is invalid (must be > 0) — defaulting to {FallbackDefaultLives}.");
                DefaultLivesCount = FallbackDefaultLives;
            }
            else
            {
                DefaultLivesCount = s.defaultLivesCount;
            }

            if (s.saveSlotLimit < 1 || s.saveSlotLimit > 5)
            {
                Debug.LogWarning($"[GameConfig] Field 'saveSlotLimit': value {s.saveSlotLimit} is invalid (must be 1-5) — defaulting to {FallbackSaveSlotLimit}.");
                SaveSlotLimit = FallbackSaveSlotLimit;
            }
            else
            {
                SaveSlotLimit = s.saveSlotLimit;
            }

            TrailSampleSpacing         = PositiveOr(s.trailSampleSpacing, FallbackTrailSampleSpacing, "trailSampleSpacing");
            TrailLength                = s.trailLength >= 1 ? s.trailLength : WarnFallback(s.trailLength, FallbackTrailLength, "trailLength");
            CatchUpSpacing             = PositiveOr(s.catchUpSpacing, FallbackCatchUpSpacing, "catchUpSpacing");
            SlideCatchUpTimeoutSeconds = PositiveOr(s.slideCatchUpTimeoutSeconds, FallbackSlideCatchUpTimeout, "slideCatchUpTimeoutSeconds");
            MaxPlayerSeparation        = SeparationCap(s.maxPlayerSeparation);

            if (string.IsNullOrWhiteSpace(s.contentPrefab))
            {
                Debug.LogWarning($"[GameConfig] Field 'contentPrefab': value '{s.contentPrefab}' is invalid (must name a prefab under Resources) — defaulting to '{FallbackContentPrefab}'.");
                ContentPrefab = FallbackContentPrefab;
            }
            else
            {
                ContentPrefab = s.contentPrefab.Trim();
            }

            BackpackEnabled = s.backpackEnabled;
            ItemsUpgradable = s.itemsUpgradable;
            SaveEnabled     = s.saveEnabled;
            CraftingEnabled = s.craftingEnabled;
            DialogueEnabled = s.dialogueEnabled;
            KeepBodyWhenOutOfLives = s.keepBodyWhenOutOfLives;
            PixelsPerUnit = s.pixelsPerUnit >= 1 ? s.pixelsPerUnit : WarnFallback(s.pixelsPerUnit, FallbackPixelsPerUnit, "pixelsPerUnit");
            MultiplayerPriority = ParsePriority(s.multiplayerPriority);
        }

        static MultiplayerPriority ParsePriority(string raw)
        {
            if (!string.IsNullOrWhiteSpace(raw) && System.Enum.TryParse(raw.Trim(), ignoreCase: true, out MultiplayerPriority p)
                && System.Enum.IsDefined(typeof(MultiplayerPriority), p))
                return p;
            Debug.LogWarning($"[GameConfig] Field 'multiplayerPriority': unrecognised value '{raw}' — defaulting to Shared.");
            return MultiplayerPriority.Shared;
        }

        // 0 = no cap (valid, silent); above 0 = the cap; anything else warns and means no cap.
        static float SeparationCap(float value)
        {
            if (value == 0f) return NoSeparationCap;
            if (value > 0f && !float.IsNaN(value) && !float.IsInfinity(value)) return value;
            Debug.LogWarning($"[GameConfig] Field 'maxPlayerSeparation': value {value} is invalid (must be 0 for no cap, or > 0) — defaulting to 0 (no cap).");
            return NoSeparationCap;
        }

        // Story 5.5: the Story 2.3 invalid-value pattern for the edge-policy tuning keys.
        static float PositiveOr(float value, float fallback, string field)
        {
            if (value > 0f && !float.IsNaN(value) && !float.IsInfinity(value)) return value;
            Debug.LogWarning($"[GameConfig] Field '{field}': value {value} is invalid (must be > 0) — defaulting to {fallback}.");
            return fallback;
        }

        static int WarnFallback(int value, int fallback, string field)
        {
            Debug.LogWarning($"[GameConfig] Field '{field}': value {value} is invalid (must be >= 1) — defaulting to {fallback}.");
            return fallback;
        }

        // Hardcoded fallback (Topdown / 4 / all flags false) — used when the JSON is missing/unreadable.
        public static GameConfig Default => new GameConfig(new GameSettings());

        static GameType ParseGameType(string raw)
        {
            if (System.Enum.TryParse(raw, ignoreCase: true, out GameType g)) return g;
            Debug.LogWarning($"[GameConfig] Field 'gameType': unrecognised value '{raw}' — defaulting to Topdown.");
            return GameType.Topdown;
        }
    }
}
