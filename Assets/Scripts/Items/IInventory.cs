
using System;
using UnityEngine;

namespace IT.Items
{
    public interface IInventory
    {
        public event Action<Sprite> ItemSwitch;
        public IItem GetItem();

        // Quality audit #46: false = the pickup was refused (the holder keeps its item), so the
        // caller (PickupHolder.Interact → PlayerEquipState) does not play the pickup animation.
        public bool PickUpItem(IItemHolder holder);
        public void PickUpItem(IItem item);
    
        public void SwitchItem();

        public void DisposeOfCurrentItem();

        public Sprite GetCurrentSprite();
    }
}
