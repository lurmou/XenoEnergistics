using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;

namespace XenoEnergistics.Network
{
    /// <summary>
    /// Shared per-submarine entity index collapsing multiple independent 15s/5s full <see cref="Item.ItemList"/>
    /// scans (reactors, fabricators, deconstructors, pumps, junction boxes, power containers, doors)
    /// into a single phase-staggered cache maintained on item removal.
    /// </summary>
    public static class SubmarineEntityIndex
    {
        public sealed class SubSnapshot
        {
            public double NextScanTime = double.NegativeInfinity;
            public readonly List<(Item Item, Reactor Reactor)> Reactors = new();
            public readonly List<Item> NonXeMachines = new();
            public readonly List<Item> Fabricators = new();
            public readonly List<Item> Deconstructors = new();
            public readonly List<PowerContainer> PowerContainers = new();
            public readonly List<Item> Doors = new();
        }

        private static readonly Dictionary<int, SubSnapshot> BySub = new();

        public static void Reset()
        {
            BySub.Clear();
        }

        public static SubSnapshot GetSnapshot(Submarine sub)
        {
            if (sub == null) { return new SubSnapshot(); }
            if (!BySub.TryGetValue(sub.ID, out var snap))
            {
                snap = new SubSnapshot();
                BySub[sub.ID] = snap;
            }

            double now = Timing.TotalTime;
            if (now >= snap.NextScanTime)
            {
                RebuildSnapshot(sub, snap);
                // Deterministic per-sub phase offset avoids frame spikes when multiple subs are loaded.
                double phase = XeTickCadence.ComputePhaseOffset(sub.ID, 17, 2.5);
                snap.NextScanTime = now + XeTickCadence.EntityIndexRefreshSeconds + phase;
            }
            else
            {
                PruneSnapshot(sub, snap);
            }
            return snap;
        }

        public static void OnItemRemoved(Item? item)
        {
            if (item == null || !XeSessionLifecycle.CanTouchWorldEntities || BySub.Count == 0) { return; }
            int subId = item.Submarine?.ID ?? 0;
            if (subId != 0)
            {
                if (BySub.TryGetValue(subId, out var snap))
                {
                    RemoveFromSnapshot(snap, item);
                }
                return;
            }

            foreach (var kv in BySub)
            {
                RemoveFromSnapshot(kv.Value, item);
            }
        }

        public static void InvalidateSubmarine(int subId)
        {
            if (subId != 0 && BySub.TryGetValue(subId, out var snap))
            {
                snap.NextScanTime = double.NegativeInfinity;
            }
        }

        private static void RebuildSnapshot(Submarine sub, SubSnapshot snap)
        {
            snap.Reactors.Clear();
            snap.NonXeMachines.Clear();
            snap.Fabricators.Clear();
            snap.Deconstructors.Clear();
            snap.PowerContainers.Clear();
            snap.Doors.Clear();

            var items = Item.ItemList; // xe-scan-ok: single shared SubmarineEntityIndex backing all per-sub queries
            if (items == null) { return; }

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(item) || item!.ParentInventory != null || item.Submarine != sub)
                {
                    continue;
                }

                if (item.GetComponent<Door>() != null)
                {
                    snap.Doors.Add(item);
                }

                var pc = item.GetComponent<PowerContainer>();
                if (pc != null)
                {
                    snap.PowerContainers.Add(pc);
                }

                var reactor = item.GetComponent<Reactor>();
                if (reactor != null)
                {
                    snap.Reactors.Add((item, reactor));
                }

                if (XeNodeRegistry.IsXeNodeItem(item))
                {
                    continue;
                }

                var fab = item.GetComponent<Fabricator>();
                if (fab != null && XeLinkerComponent.IsVanillaFabricator(item))
                {
                    snap.Fabricators.Add(item);
                }
                bool isDecon = XeLinkerComponent.IsVanillaDeconstructor(item);
                if (isDecon)
                {
                    snap.Deconstructors.Add(item);
                }

                var pump = item.GetComponent<Pump>();
                var junction = item.GetComponent<PowerTransfer>();
                if (reactor != null || pump != null || junction != null || fab != null || isDecon)
                {
                    snap.NonXeMachines.Add(item);
                }
            }
        }

        private static void PruneSnapshot(Submarine sub, SubSnapshot snap)
        {
            for (int i = snap.Reactors.Count - 1; i >= 0; i--)
            {
                var it = snap.Reactors[i].Item;
                if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub)
                {
                    snap.Reactors.RemoveAt(i);
                }
            }
            PruneItemList(sub, snap.NonXeMachines);
            PruneItemList(sub, snap.Fabricators);
            PruneItemList(sub, snap.Deconstructors);
            PruneItemList(sub, snap.Doors);
            for (int i = snap.PowerContainers.Count - 1; i >= 0; i--)
            {
                var it = snap.PowerContainers[i]?.Item;
                if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub)
                {
                    snap.PowerContainers.RemoveAt(i);
                }
            }
        }

        private static void PruneItemList(Submarine sub, List<Item> list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var it = list[i];
                if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub)
                {
                    list.RemoveAt(i);
                }
            }
        }

        private static void RemoveFromSnapshot(SubSnapshot snap, Item item)
        {
            for (int i = snap.Reactors.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(snap.Reactors[i].Item, item)) { snap.Reactors.RemoveAt(i); }
            }
            snap.NonXeMachines.Remove(item);
            snap.Fabricators.Remove(item);
            snap.Deconstructors.Remove(item);
            snap.Doors.Remove(item);
            for (int i = snap.PowerContainers.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(snap.PowerContainers[i]?.Item, item)) { snap.PowerContainers.RemoveAt(i); }
            }
        }
    }
}
