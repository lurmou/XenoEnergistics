#if CLIENT
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Bridges Barotrauma's native Inventory drag-and-drop directly into the XE Terminal viewport
    /// so dragged items deposit on mouse release without dropping on the floor.
    /// </summary>
    public static class XeDragDropBridge
    {
        private static ushort activeTerminalId;
        private static Rectangle activeDropRect;
        private static double validUntilTime;

        private static Rectangle activeGhostRect;
        private static System.Action<Identifier>? activeGhostCallback;
        private static double ghostValidUntilTime;

        public static bool IsDraggingValidItem =>
            Inventory.DraggingItems != null && Inventory.DraggingItems.Count > 0;

        public static bool DraggingHasNonEmptyContainer
        {
            get
            {
                var dragging = Inventory.DraggingItems;
                if (dragging == null || dragging.Count == 0) { return false; }
                for (int i = 0; i < dragging.Count; i++)
                {
                    var item = dragging[i];
                    if (item != null && !item.Removed && item.OwnInventory is { } own && !own.IsEmpty())
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        public static bool IsMouseOnRightDropHalf()
        {
            return activeDropRect.Width > 0 &&
                   PlayerInput.MousePosition.X >= activeDropRect.X + activeDropRect.Width / 2;
        }

        public static int DraggingCount => Inventory.DraggingItems?.Count ?? 0;

        public static void SetActiveDropZone(ushort terminalId, Rectangle screenRect)
        {
            if (terminalId == 0 || screenRect.Width <= 0 || screenRect.Height <= 0)
            {
                return;
            }
            activeTerminalId = terminalId;
            activeDropRect = screenRect;
            validUntilTime = Timing.TotalTime + 0.15;
        }

        public static void SetActiveGhostDropZone(Rectangle screenRect, System.Action<Identifier> onItemMarked)
        {
            if (screenRect.Width <= 0 || screenRect.Height <= 0 || onItemMarked == null)
            {
                return;
            }
            activeGhostRect = screenRect;
            activeGhostCallback = onItemMarked;
            ghostValidUntilTime = Timing.TotalTime + 0.15;
        }

        public static bool IsMouseOverActiveGhostZone()
        {
            return activeGhostCallback != null &&
                   Timing.TotalTime <= ghostValidUntilTime &&
                   activeGhostRect.Contains(PlayerInput.MousePosition);
        }

        public static bool IsMouseOverActiveDropZone()
        {
            return activeTerminalId != 0 &&
                   Timing.TotalTime <= validUntilTime &&
                   activeDropRect.Contains(PlayerInput.MousePosition);
        }

        public static bool TryConsumeInventoryDrop()
        {
            if (!IsDraggingValidItem || PlayerInput.PrimaryMouseButtonHeld())
            {
                return false;
            }

            if (IsMouseOverActiveGhostZone())
            {
                var ghostDragging = Inventory.DraggingItems;
                Item? first = ghostDragging != null && ghostDragging.Count > 0 ? ghostDragging[0] : null;
                if (first != null && !first.Removed && !first.Prefab.Identifier.IsEmpty)
                {
                    var cb = activeGhostCallback;
                    Identifier id = first.Prefab.Identifier;
                    Inventory.DraggingItems!.Clear();
                    Inventory.DraggingSlot = null;
                    Inventory.DraggingInventory = null;
                    cb?.Invoke(id);
                    return true;
                }
                return false;
            }

            if (!IsMouseOverActiveDropZone())
            {
                return false;
            }

            var dragging = Inventory.DraggingItems;
            if (dragging == null || dragging.Count == 0)
            {
                return false;
            }

            var seen = new HashSet<ushort>(dragging.Count);
            var ids = new List<ushort>(dragging.Count);
            for (int i = 0; i < dragging.Count; i++)
            {
                var item = dragging[i];
                if (item != null && !item.Removed && item.ID != 0 && item.ID != activeTerminalId && seen.Add(item.ID))
                {
                    ids.Add(item.ID);
                }
            }

            if (ids.Count == 0)
            {
                return false;
            }

            bool unpackRight = DraggingHasNonEmptyContainer && IsMouseOnRightDropHalf();

            Inventory.DraggingItems.Clear();
            Inventory.DraggingSlot = null;
            Inventory.DraggingInventory = null;

            if (unpackRight)
            {
                XeCommandBus.RequestUnpackContainers(activeTerminalId, ids.ToArray(), Character.Controlled);
            }
            else
            {
                XeCommandBus.RequestDepositItems(activeTerminalId, ids.ToArray(), Character.Controlled);
            }
            return true;
        }

        public static void Clear()
        {
            activeTerminalId = 0;
            activeDropRect = Rectangle.Empty;
            validUntilTime = 0;
            activeGhostRect = Rectangle.Empty;
            activeGhostCallback = null;
            ghostValidUntilTime = 0;
        }
    }
}
#endif
