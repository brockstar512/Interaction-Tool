using System.Collections.Generic;
using UnityEngine;
using IT.Items;
using IT.Player.Control;

namespace IT.Boot
{
    // SV-1 (owner-ruled 2026-12-19): THE one production source of the player prefab and the item
    // prefabs, on the Boot path and on direct play alike. Replaces the PB1 debug harness (which was the
    // only IItemPrefabProvider, with a table per scene: defects SV-1, SV-3, SV-4) and GameBootstrap's
    // playerPrefab field.
    //
    // A component on a PREFAB, not a ScriptableObject (C-B, ARCHITECTURE §12: per-prefab serialized
    // fields on the component that owns them; keys stay plain strings). Loaded by BootInit with
    // Resources.Load under the name in game-settings.json "contentPrefab" (default "GameContent"), so a
    // consuming project points at its own prefab without a code change. The ASSET is used as-is: its
    // serialized fields are read without instantiating it, and it lives as long as the session.
    public class GameContent : MonoBehaviour, IItemPrefabProvider
    {
        [Tooltip("Instantiated for P2+ joins, death respawns and Scene-edge rebuilds.")]
        [SerializeField] GameObject _playerPrefab;

        [System.Serializable]
        public class ItemPrefabEntry
        {
            [Tooltip("Durable item key, exactly as ItemStateRegistry resolves it (\"candle\", \"key\", …).")]
            public string key;
            public GameObject prefab;
        }
        [SerializeField] List<ItemPrefabEntry> _itemPrefabs = new List<ItemPrefabEntry>();

        public GameObject PlayerPrefab => _playerPrefab;
        public int ItemKeyCount => _itemPrefabs != null ? _itemPrefabs.Count : 0;

        // IItemPrefabProvider (PB.3 DD8). Null on a miss: the registry keeps the entry (SV-1 Part B).
        public GameObject GetPrefabForKey(string key)
        {
            if (_itemPrefabs == null || string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < _itemPrefabs.Count; i++)
            {
                var e = _itemPrefabs[i];
                if (e != null && e.key == key) return e.prefab;
            }
            return null;
        }

        // SV-1 A-4 (OQ-3): the boot-time content check. LogError per known key with no usable prefab,
        // per prefab with no IItem, per prefab that saves under a different key; a warning per table key
        // the registry does not know. Returns the number of errors.
        public int Validate()
        {
            int errors = 0;
            if (_playerPrefab == null)
            { Debug.LogError($"[GameContent] '{name}': no player prefab — P2+ join, respawn and Scene-edge rebuilds will fail."); errors++; }
            else if (_playerPrefab.GetComponent<PlayerWrapper>() == null)
            { Debug.LogError($"[GameContent] '{name}': player prefab '{_playerPrefab.name}' has no PlayerWrapper."); errors++; }

            foreach (var key in ItemStateRegistry.KnownKeys)
            {
                var prefab = GetPrefabForKey(key);
                if (prefab == null)
                { Debug.LogError($"[GameContent] '{name}': no prefab for item key '{key}' — a saved '{key}' cannot be loaded (it is kept in the save)."); errors++; continue; }
                var item = prefab.GetComponent<IItem>();
                if (item == null)
                { Debug.LogError($"[GameContent] '{name}': prefab '{prefab.name}' for key '{key}' has no IItem component."); errors++; continue; }
                if (!ItemStateRegistry.TryResolveKey(item, out var resolved) || resolved != key)
                { Debug.LogError($"[GameContent] '{name}': prefab '{prefab.name}' is listed as '{key}' but saves as '{resolved ?? "(unregistered)"}'."); errors++; }
            }

            var known = new HashSet<string>(ItemStateRegistry.KnownKeys);
            var seen = new HashSet<string>();
            if (_itemPrefabs != null)
                foreach (var e in _itemPrefabs)
                {
                    if (e == null || string.IsNullOrEmpty(e.key)) { Debug.LogWarning($"[GameContent] '{name}': a table entry has no key."); continue; }
                    if (!seen.Add(e.key)) Debug.LogWarning($"[GameContent] '{name}': duplicate key '{e.key}' — the first entry wins.");
                    if (!known.Contains(e.key)) Debug.LogWarning($"[GameContent] '{name}': key '{e.key}' is not one ItemStateRegistry saves — unused.");
                }

            if (errors == 0)
                Debug.Log($"[GameContent] check passed — {ItemStateRegistry.KnownKeys.Count} of {ItemStateRegistry.KnownKeys.Count} item keys, player prefab set");
            return errors;
        }

        // SV-1 A-3: load once per session (BootInit, both boot paths) and wire the three readers.
        // Not found → LogError; the game runs without a provider, and every saved item is kept
        // through the next save (SV-1 Part B), so nothing is lost.
        internal static void LoadAndWire(SystemsRoot root)
        {
            var path = root.Config.ContentPrefab;
            var content = Resources.Load<GameContent>(path);
            if (content == null)
            {
                Debug.LogError($"[GameContent] no GameContent prefab at Resources/'{path}' (game-settings.json \"contentPrefab\") — " +
                               "no player prefab and no item prefabs this session; saved items are kept, not loaded.");
                return;
            }
            var roster = PlayerRoster.TryGetInstance();
            if (roster != null)
            {
                roster.PlayerPrefab = content.PlayerPrefab;
                roster.RestoreProvider = content;
            }
            if (root.Spawn != null) root.Spawn.PlayerPrefab = content.PlayerPrefab;
            Debug.Log($"[GameContent] '{path}' loaded — {content.ItemKeyCount} item key(s), player prefab {(content.PlayerPrefab != null ? "set" : "MISSING")}");
            content.Validate();
        }
    }
}
