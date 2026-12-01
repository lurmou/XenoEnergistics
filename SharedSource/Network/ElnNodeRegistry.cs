using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;

namespace ELN.Network
{
    /// <summary>
    /// O(1) registry of live ELN hardware items (deployed and portable wireless terminals),
    /// eliminating per-frame scans over Barotrauma's full Item.ItemList.
    /// </summary>
    public static class ElnNodeRegistry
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

            if (item.GetComponent<ElnPowerHubComponent>() != null && PowerHubIds.Add(id))
            {
                PowerHubItems.Add(item);
            }

            if (item.GetComponent<ElnTerminalComponent>() != null && TerminalIds.Add(id))
            {
                TerminalItems.Add(item);
            }

            if (item.GetComponent<ElnDisplayPanelComponent>() != null && DisplayPanelIds.Add(id))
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
                if (IsElnNodeItem(item))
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

        public static bool IsElnNodeItem(Item? item)
        {
            if (item == null || item.Removed)
            {
                return false;
            }

            return item.GetComponent<ElnControllerComponent>() != null ||
                   item.GetComponent<ElnPowerHubComponent>() != null ||
                   item.GetComponent<ElnLevelEmitterComponent>() != null ||
                   item.GetComponent<ElnDisplayPanelComponent>() != null ||
                   item.GetComponent<ElnWirelessAccessPointComponent>() != null ||
                   item.GetComponent<ElnWirelessBridgeComponent>() != null ||
                   item.GetComponent<ElnStorageBusComponent>() != null ||
                   item.GetComponent<ElnTerminalComponent>() != null ||
                   item.GetComponent<ElnDriveComponent>() != null ||
                   item.GetComponent<ElnAutoAssemblerComponent>() != null ||
                   ElnLinkerComponent.IsStorageBus(item) ||
                   ElnLinkerComponent.IsDrive(item) ||
                   ElnLinkerComponent.IsAutoAssembler(item);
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
