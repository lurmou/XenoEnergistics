using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;

namespace XenoEnergistics.Network
{
    /// <summary>
    /// O(1) registry of live XE hardware items (deployed and portable wireless terminals),
    /// eliminating per-frame scans over Barotrauma's full Item.ItemList.
    /// </summary>
    public static class XeNodeRegistry
    {
        private static readonly Dictionary<ushort, Item> NodesById = new();
        private static readonly List<Item> NodeList = new();
        private static readonly List<Item> PowerHubItems = new();
        private static readonly HashSet<ushort> PowerHubIds = new();
        private static readonly List<Item> TerminalItems = new();
        private static readonly HashSet<ushort> TerminalIds = new();
        private static readonly List<Item> DisplayPanelItems = new();
        private static readonly HashSet<ushort> DisplayPanelIds = new();

        private static bool _seededFromItemList;

        public static void Register(Item? item)
        {
            if (item == null || item.Removed || item.ID == 0)
            {
                return;
            }

            ushort id = item.ID;
            if (!NodesById.TryGetValue(id, out var existing) || !ReferenceEquals(existing, item))
            {
                if (existing != null)
                {
                    Unregister(id);
                }

                NodesById[id] = item;
                NodeList.Add(item);
            }

            if (item.GetComponent<XePowerHubComponent>() != null && PowerHubIds.Add(id))
            {
                PowerHubItems.Add(item);
            }

            if (item.GetComponent<XeTerminalComponent>() != null && TerminalIds.Add(id))
            {
                TerminalItems.Add(item);
            }

            if (item.GetComponent<XeDisplayPanelComponent>() != null && DisplayPanelIds.Add(id))
            {
                DisplayPanelItems.Add(item);
            }
        }

        public static void Unregister(ushort itemId)
        {
            if (itemId == 0 || !NodesById.Remove(itemId, out var removed))
            {
                return;
            }

            RemoveFromList(NodeList, itemId, removed);
            if (PowerHubIds.Remove(itemId))
            {
                RemoveFromList(PowerHubItems, itemId, removed);
            }
            if (TerminalIds.Remove(itemId))
            {
                RemoveFromList(TerminalItems, itemId, removed);
            }
            if (DisplayPanelIds.Remove(itemId))
            {
                RemoveFromList(DisplayPanelItems, itemId, removed);
            }
        }

        public static void EnsureSeeded()
        {
            if (_seededFromItemList || Item.ItemList == null)
            {
                return;
            }

            _seededFromItemList = true;
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var item = Item.ItemList[i];
                if (IsXeNodeItem(item))
                {
                    Register(item);
                }
            }
        }

        public static IReadOnlyList<Item> GetNodes()
        {
            EnsureSeeded();
            PruneList(NodeList);
            return NodeList;
        }

        public static IReadOnlyList<Item> GetPowerHubs()
        {
            EnsureSeeded();
            PruneList(PowerHubItems);
            return PowerHubItems;
        }

        public static IReadOnlyList<Item> GetTerminals()
        {
            EnsureSeeded();
            PruneList(TerminalItems);
            return TerminalItems;
        }

        public static IReadOnlyList<Item> GetDisplayPanels()
        {
            EnsureSeeded();
            PruneList(DisplayPanelItems);
            return DisplayPanelItems;
        }

        public static void Clear()
        {
            NodesById.Clear();
            NodeList.Clear();
            PowerHubItems.Clear();
            PowerHubIds.Clear();
            TerminalItems.Clear();
            TerminalIds.Clear();
            DisplayPanelItems.Clear();
            DisplayPanelIds.Clear();
            _seededFromItemList = false;
        }

        public static bool IsXeNodeItem(Item? item)
        {
            if (item == null || item.Removed)
            {
                return false;
            }

            return item.GetComponent<XeControllerComponent>() != null ||
                   item.GetComponent<XePowerHubComponent>() != null ||
                   item.GetComponent<XeLevelEmitterComponent>() != null ||
                   item.GetComponent<XeDisplayPanelComponent>() != null ||
                   item.GetComponent<XeWirelessAccessPointComponent>() != null ||
                   item.GetComponent<XeWirelessBridgeComponent>() != null ||
                   item.GetComponent<XeStorageBusComponent>() != null ||
                   item.GetComponent<XeTerminalComponent>() != null ||
                   item.GetComponent<XeDriveComponent>() != null ||
                   item.GetComponent<XeAutoAssemblerComponent>() != null ||
                   XeLinkerComponent.IsStorageBus(item) ||
                   XeLinkerComponent.IsDrive(item) ||
                   XeLinkerComponent.IsAutoAssembler(item);
        }

        private static void PruneList(List<Item> list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var it = list[i];
                if (it == null || it.Removed)
                {
                    if (it != null && it.ID != 0)
                    {
                        Unregister(it.ID);
                    }
                    else
                    {
                        list.RemoveAt(i);
                    }
                }
            }
        }

        private static void RemoveFromList(List<Item> list, ushort itemId, Item target)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var it = list[i];
                if (ReferenceEquals(it, target) || it == null || it.Removed || it.ID == itemId)
                {
                    int last = list.Count - 1;
                    list[i] = list[last];
                    list.RemoveAt(last);
                    return;
                }
            }
        }
    }
}
