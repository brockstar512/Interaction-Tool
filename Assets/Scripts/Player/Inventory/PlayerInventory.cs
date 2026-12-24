using System;
using System.Collections.Generic;
using UnityEngine;

namespace IT.Player.Inventory
{
    using IT.Items;
    using IT.Player.Persistence;   // SV-1 Part B: ItemStateDTO for the carried entries

    public class PlayerInventory : MonoBehaviour, IInventory
    {
        private int _currentIndex = 0;
        private List<IItem> inventory;
        private const int inventoryLimit = 2;
        public event Action<Sprite> ItemSwitch;
        private ItemDropper _itemDropper;

        public void Awake()
        {
           _currentIndex = 0;
           _itemDropper = GetComponent<ItemDropper>();
           inventory = new List<IItem>();
        }


        public IItem GetItem()
        {
            if (inventory.Count == 0) return null;
            _currentIndex = Mathf.Clamp(_currentIndex, 0, inventory.Count - 1);
            return inventory[_currentIndex];
        }

        // --- Story PB.3 persistence surface. Read-only enumeration in SLOT ORDER for
        // ItemStateRegistry.Capture; the backing list stays private (mirrors PB.2's
        // StatusController.Active). Nothing else in the game reads these. ---

        public IReadOnlyList<IItem> Items => inventory;

        // --- SV-1 Part B (owner rule 2026-12-19: a failed item restore must never be saved as an
        // empty or shorter inventory). Saved entries a restore could NOT rebuild (no provider,
        // unknown key, prefab without IItem) are kept here EXACTLY as loaded — data only, never
        // instantiated — and ItemStateRegistry.Capture writes them back after the live items, so every
        // save, Scene-edge transition and rejoin hold carries them until a load can rebuild them.
        // They OCCUPY inventory slots (B-5): live + carried <= inventoryLimit. ---
        internal readonly List<ItemStateDTO> Unrestored = new List<ItemStateDTO>();
        public int CarriedCount => Unrestored.Count;
        int SlotsUsed => inventory.Count + Unrestored.Count;

        // B-5 / OQ-R1-4 (owner condition: the player is told why, and it is logged loudly). True =
        // every slot holds a carried entry, so there is no live item to swap out: the pickup is
        // refused rather than displacing (= losing) a carried entry.
        bool RefuseBecauseAllSlotsCarried()
        {
            if (SlotsUsed < inventoryLimit || inventory.Count > 0) return false;
            Debug.LogWarning($"[PlayerInventory] pickup refused — all {inventoryLimit} slots hold items that could not be loaded " +
                             $"({string.Join(", ", Unrestored.ConvertAll(e => e.itemType))}); they are kept for the next save.");
            var screen = IT.Boot.SystemsRoot.Instance != null && IT.Boot.SystemsRoot.Instance.Presentation != null
                ? IT.Boot.SystemsRoot.Instance.Presentation.Screen : null;
            screen?.Enqueue(new IT.Presentation.PromptRequest
            {
                Title = "",
                Body = "Your hands are full: items that could not be loaded are being kept for you.",
                AutoDismissSeconds = 2.5f,
                Options = new (string, Action)[] { ("OK", () => { }) },
                DedupeKey = "pickup-refused:carried",                       // the clean-up rung's S8-3 rule
                StillValid = () => this != null && inventory.Count == 0 && SlotsUsed >= inventoryLimit,   // S8-5
            });
            return true;
        }

        // The held slot — captured into PlayerStateDTO.currentItemIndex. This is INVENTORY
        // state, deliberately independent of PlayerRoster (identity/lifecycle is PB.4).
        public int CurrentIndex => _currentIndex;

        // Restore the held slot after the items themselves are back. Clamped, because a
        // save may name a slot this inventory no longer has (fail-alive).
        public void RestoreCurrentIndex(int index)
        {
            _currentIndex = inventory.Count == 0 ? 0 : Mathf.Clamp(index, 0, inventory.Count - 1);
            ItemSwitch?.Invoke(GetCurrentSprite());
        }
   
        // Quality audit #46: returns false when refused, so no pickup animation plays.
        public bool PickUpItem(IItemHolder holder)
        {
            if (RefuseBecauseAllSlotsCarried()) return false;   // SV-1 B-5: the holder stays where it is
            //pickable calls this when the state manager interacts with it
            //item switch updates the sprite in the HUD
            ItemSwitch?.Invoke(holder.Sprite);
            //this gets a reference to the item
            var pickup = holder.item;
            //make this a parent of the item object now
            pickup.TakeChild(transform);
            if (SlotsUsed >= inventoryLimit)   // SV-1 B-5: carried entries occupy slots; swap a LIVE item, never a carried one
            {
                var displaced = inventory[_currentIndex] as ItemBase;
                inventory.RemoveAt(_currentIndex);
                holder.Swap(displaced);
                inventory.Insert(_currentIndex, pickup);
                return true;
            }

            inventory.Add(pickup);
            _currentIndex = inventory.IndexOf(pickup);
            holder.PickedUp();
            return true;
        }
    
        public void SwitchItem()
        {
            if (inventory.Count <= 0)
                return;
            if(_currentIndex + 1 >= inventory.Count)
            {
                _currentIndex = 0;
            }
            else
            {
                _currentIndex++;
            }

            ItemSwitch?.Invoke(inventory[_currentIndex].Sprite);

        }

        public Sprite GetCurrentSprite()
        {
            if (inventory.Count == 0) return null;
            return inventory[_currentIndex].Sprite;
        }
        public void DisposeOfCurrentItem()
        {
            inventory.RemoveAt(_currentIndex);
            if (_currentIndex >= inventory.Count && _currentIndex > 0)
                _currentIndex--;
            Sprite newSprite = inventory.Count == 0 ? null : inventory[_currentIndex].Sprite;
            ItemSwitch?.Invoke(newSprite);
        }
    
        public void PickUpItem(IItem item)
        {
            // SV-1 B-5: an already-spawned item (chest, restore, harness give) that cannot be taken is
            // put on the ground beside the player, as a displaced item would be.
            if (RefuseBecauseAllSlotsCarried())
            {
                _itemDropper?.Drop(item as ItemBase, transform.position);
                return;
            }
            item.TakeChild(transform);
            ItemSwitch?.Invoke(item.Sprite);

            if (SlotsUsed >= inventoryLimit)   // SV-1 B-5: carried entries occupy slots
            {
                ItemBase displaced = inventory[_currentIndex] as ItemBase;
                inventory[_currentIndex] = item;
                _itemDropper?.Drop(displaced, transform.position);
                return;
            }

            inventory.Add(item);
            _currentIndex = inventory.IndexOf(item);
        }
    
    }
}
