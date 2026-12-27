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
        private static readonly List<Item> ControllerItems = new();
        private static readonly HashSet<ushort> ControllerIds = new();
        private static readonly List<Item> TerminalItems = new();
        private static readonly HashSet<ushort> TerminalIds = new();
        private static readonly List<Item> DisplayPanelItems = new();
        private static readonly HashSet<ushort> DisplayPanelIds = new();
        private static readonly Dictionary<ushort, (XeControllerComponent? Controller, Powered? Powered)> NodeComponentsById = new();
        private static readonly Dictionary<ushort, XeDisplayPanelComponent?> DisplayPanelCompById = new();

        private static volatile bool _seededFromItemList;

        public static bool IsDisplayPanel(ushort itemId) => itemId != 0 && DisplayPanelIds.Contains(itemId);

        public static XeDisplayPanelComponent? GetCachedDisplayPanel(Item? item)
        {
            if (item == null || item.Removed)
            {
                return null;
            }

            if (item.ID != 0 && DisplayPanelCompById.TryGetValue(item.ID, out var cached))
            {
                return cached;
            }

            return item.GetComponent<XeDisplayPanelComponent>();
        }

        public static void GetCachedPowerComponents(Item item, out XeControllerComponent? controller, out Powered? powered)
        {
            if (item == null || item.Removed)
            {
                controller = null;
                powered = null;
                return;
            }

            if (item.ID != 0 && NodeComponentsById.TryGetValue(item.ID, out var cached))
            {
                controller = cached.Controller;
                powered = cached.Powered;
                return;
            }

            controller = item.GetComponent<XeControllerComponent>();
            powered = item.GetComponent<Powered>();
        }

        public static void Register(Item? item)
        {
            if (!XenoEnergistics.Core.XeRuntime.IsMainThread)
            {
                _seededFromItemList = false;
                return;
            }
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

            var controllerComp = item.GetComponent<XeControllerComponent>();
            var poweredComp = item.GetComponent<Powered>();
            NodeComponentsById[id] = (controllerComp, poweredComp);

            if (controllerComp != null && ControllerIds.Add(id))
            {
                ControllerItems.Add(item);
            }

            if (item.GetComponent<XeTerminalComponent>() != null && TerminalIds.Add(id))
            {
                TerminalItems.Add(item);
            }

            var displayPanelComp = item.GetComponent<XeDisplayPanelComponent>();
            if (displayPanelComp != null)
            {
                DisplayPanelCompById[id] = displayPanelComp;
                if (DisplayPanelIds.Add(id))
                {
                    DisplayPanelItems.Add(item);
                }
            }
        }

        public static void Unregister(ushort itemId)
        {
            if (!XenoEnergistics.Core.XeRuntime.IsMainThread)
            {
                _seededFromItemList = false;
                return;
            }
            if (itemId == 0 || !NodesById.Remove(itemId, out var removed))
            {
                return;
            }

            NodeComponentsById.Remove(itemId);
            DisplayPanelCompById.Remove(itemId);

            RemoveFromList(NodeList, itemId, removed);
            if (ControllerIds.Remove(itemId))
            {
                RemoveFromList(ControllerItems, itemId, removed);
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
            if (_seededFromItemList || Item.ItemList == null || !XenoEnergistics.Core.XeRuntime.IsMainThread)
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

        public static void ForceReseed()
        {
            if (!XenoEnergistics.Core.XeRuntime.IsMainThread || Item.ItemList == null)
            {
                _seededFromItemList = false;
                return;
            }
            // Clear stale/reused entity IDs before re-seeding from live Item.ItemList.
            Clear();
            EnsureSeeded();
        }

        public static IReadOnlyList<Item> GetNodes()
        {
            EnsureSeeded();
            PruneList(NodeList);
            return NodeList;
        }

        public static IReadOnlyList<Item> GetControllers()
        {
            EnsureSeeded();
            PruneList(ControllerItems);
            return ControllerItems;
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
            ControllerItems.Clear();
            ControllerIds.Clear();
            TerminalItems.Clear();
            TerminalIds.Clear();
            DisplayPanelItems.Clear();
            DisplayPanelIds.Clear();
            NodeComponentsById.Clear();
            DisplayPanelCompById.Clear();
            _seededFromItemList = false;
        }

        public static bool IsXeNodeItem(Item? item)
        {
            if (item == null || item.Removed)
            {
                return false;
            }

            return item.GetComponent<XeControllerComponent>() != null ||
                   item.GetComponent<XeDisplayPanelComponent>() != null ||
                   item.GetComponent<XeTerminalComponent>() != null ||
                   item.GetComponent<XeDriveComponent>() != null ||
                   item.GetComponent<XeAutoAssemblerComponent>() != null ||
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
