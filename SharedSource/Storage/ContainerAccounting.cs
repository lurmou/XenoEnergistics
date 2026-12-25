using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    public readonly struct ItemSnapshot
    {
        public XeItemKey Key { get; }
        public float ConditionPercentage { get; }
        public int MaxStackSize { get; }
        public int Count { get; }
        public Identifier VariantItemId { get; }
        public int AmmoCount { get; }
        public int AmmoCapacity { get; }
        public float AmmoFillPct { get; }
        public string PayloadSummary { get; }

        public ItemSnapshot(
            XeItemKey key,
            float conditionPercentage,
            int maxStackSize,
            int count = 1,
            Identifier variantItemId = default,
            int ammoCount = -1,
            int ammoCapacity = 0,
            float ammoFillPct = -1f,
            string? payloadSummary = null)
        {
            Key = key;
            ConditionPercentage = conditionPercentage;
            MaxStackSize = Math.Max(1, maxStackSize);
            Count = Math.Max(1, count);
            VariantItemId = variantItemId;
            AmmoCount = ammoCount;
            AmmoCapacity = ammoCapacity;
            AmmoFillPct = ammoFillPct;
            PayloadSummary = payloadSummary ?? string.Empty;
        }

        public bool IsUsable => ConditionPercentage >= ContainerAccounting.DegradedConditionThreshold;
    }

    public sealed class ContainerSnapshot
    {
        public ushort ContainerId { get; }
        public ushort GridId { get; }
        public int UsedSlots { get; }
        public int TotalSlots { get; }
        public bool IsVirtualCell { get; }
        public int UsedBytes { get; }
        public int TotalBytes { get; }
        public IReadOnlyList<ItemSnapshot> Items { get; }

        public ContainerSnapshot(
            ushort containerId,
            ushort gridId,
            int usedSlots,
            int totalSlots,
            IReadOnlyList<ItemSnapshot> items,
            bool isVirtualCell = false,
            int usedBytes = 0,
            int totalBytes = 0)
        {
            ContainerId = containerId;
            GridId = gridId;
            UsedSlots = Math.Max(0, usedSlots);
            TotalSlots = Math.Max(0, totalSlots);
            Items = items ?? Array.Empty<ItemSnapshot>();
            IsVirtualCell = isVirtualCell;
            UsedBytes = Math.Max(0, usedBytes);
            TotalBytes = Math.Max(0, totalBytes);
        }
    }

    public readonly struct GridDeltaResult
    {
        public IReadOnlyList<XeAggregatedEntry> Upserted { get; }
        public IReadOnlyList<XeItemKey> Removed { get; }
        public ulong Revision { get; }

        public GridDeltaResult(IReadOnlyList<XeAggregatedEntry> upserted, IReadOnlyList<XeItemKey> removed, ulong revision)
        {
            Upserted = upserted;
            Removed = removed;
            Revision = revision;
        }
    }

    /// <summary>
    /// Maintains O(k) per-dirty-container incremental aggregation across grids,
    /// tracking usable vs degraded counts per (Identifier, Quality) and per-revision deltas.
    /// </summary>
    public sealed class ContainerAccounting
    {
        public const float DegradedConditionThreshold = 20f;

        private struct KeyContribution
        {
            public int Usable;
            public int Degraded;
            public int MaxStackSize;
            public Identifier VariantItemId;
            public int AmmoCount;
            public int AmmoCapacity;
            public float AmmoFillPct;
            public string? PayloadSummary;
            public bool HasTelemetry;
        }

        private sealed class ContainerState
        {
            public ushort ContainerId;
            public ushort GridId;
            public int UsedSlots;
            public int TotalSlots;
            public bool IsVirtualCell;
            public int UsedBytes;
            public int TotalBytes;
            public readonly Dictionary<XeItemKey, KeyContribution> Counts = new();
        }

        private sealed class GridState
        {
            public int UsedSlots;
            public int TotalSlots;
            public int ContainerCount;
            public int UsedBytes;
            public int TotalBytes;
            public int CellCount;
            public ulong Revision;
            public readonly Dictionary<XeItemKey, XeAggregatedEntry> Entries = new();
            public readonly Dictionary<XeItemKey, ulong> KeyRevisions = new();
            public readonly Dictionary<XeItemKey, ulong> RemovedRevisions = new();
        }

        private readonly Dictionary<ushort, ContainerState> _containers = new();
        private readonly Dictionary<ushort, GridState> _grids = new();
        private readonly Dictionary<XeItemKey, KeyContribution> _scratchNewCounts = new();

        public int MountedContainerCount => _containers.Count;

        public void UpdateContainer(ContainerSnapshot snapshot)
        {
            if (snapshot == null) { throw new ArgumentNullException(nameof(snapshot)); }

            if (_containers.TryGetValue(snapshot.ContainerId, out var existing))
            {
                SubtractContainerFromGrid(existing);
            }
            else
            {
                existing = new ContainerState { ContainerId = snapshot.ContainerId };
                _containers[snapshot.ContainerId] = existing;
            }

            existing.GridId = snapshot.GridId;
            existing.UsedSlots = snapshot.UsedSlots;
            existing.TotalSlots = snapshot.TotalSlots;
            existing.IsVirtualCell = snapshot.IsVirtualCell;
            existing.UsedBytes = snapshot.UsedBytes;
            existing.TotalBytes = snapshot.TotalBytes;
            existing.Counts.Clear();

            for (int i = 0; i < snapshot.Items.Count; i++)
            {
                var item = snapshot.Items[i];
                existing.Counts.TryGetValue(item.Key, out var contrib);
                if (item.IsUsable)
                {
                    contrib.Usable += item.Count;
                }
                else
                {
                    contrib.Degraded += item.Count;
                }
                if (item.MaxStackSize > contrib.MaxStackSize)
                {
                    contrib.MaxStackSize = item.MaxStackSize;
                }
                if (item.AmmoCapacity > 0 || item.AmmoFillPct >= 0f || !item.VariantItemId.IsEmpty || !string.IsNullOrEmpty(item.PayloadSummary))
                {
                    if (!contrib.HasTelemetry ||
                        item.AmmoFillPct > contrib.AmmoFillPct ||
                        (MathF.Abs(item.AmmoFillPct - contrib.AmmoFillPct) < 0.001f && item.AmmoCount > contrib.AmmoCount))
                    {
                        contrib.HasTelemetry = true;
                        contrib.VariantItemId = item.VariantItemId;
                        contrib.AmmoCount = item.AmmoCount;
                        contrib.AmmoCapacity = item.AmmoCapacity;
                        contrib.AmmoFillPct = item.AmmoFillPct;
                        contrib.PayloadSummary = item.PayloadSummary;
                    }
                }
                existing.Counts[item.Key] = contrib;
            }

            AddContainerToGrid(existing);
        }

        public bool UnmountContainer(ushort containerId)
        {
            if (!_containers.TryGetValue(containerId, out var state))
            {
                return false;
            }

            SubtractContainerFromGrid(state);
            _containers.Remove(containerId);
            return true;
        }

        /// <summary>
        /// Updates only the grid association of a mounted container without rescanning its items.
        /// </summary>
        public void ReassignContainerGrid(ushort containerId, ushort newGridId)
        {
            if (!_containers.TryGetValue(containerId, out var state) || state.GridId == newGridId)
            {
                return;
            }

            SubtractContainerFromGrid(state);
            state.GridId = newGridId;
            AddContainerToGrid(state);
        }

        public bool ContainsContainer(ushort containerId) => _containers.ContainsKey(containerId);

        public ushort GetContainerGrid(ushort containerId)
            => _containers.TryGetValue(containerId, out var state) ? state.GridId : (ushort)0;

        public ulong GetGridRevision(ushort gridId)
            => _grids.TryGetValue(gridId, out var grid) ? grid.Revision : 0UL;

        public XeStorageCapacity GetGridCapacity(ushort gridId)
        {
            if (!_grids.TryGetValue(gridId, out var grid))
            {
                return new XeStorageCapacity(0, 0, 0, 0, 0, 0);
            }
            return new XeStorageCapacity(
                grid.UsedSlots,
                grid.TotalSlots,
                grid.ContainerCount,
                grid.UsedBytes,
                grid.TotalBytes,
                grid.CellCount);
        }

        public IReadOnlyList<XeAggregatedEntry> GetAggregatedEntries(ushort gridId)
        {
            if (!_grids.TryGetValue(gridId, out var grid) || grid.Entries.Count == 0)
            {
                return Array.Empty<XeAggregatedEntry>();
            }

            var list = new List<XeAggregatedEntry>(grid.Entries.Count);
            foreach (var entry in grid.Entries.Values)
            {
                list.Add(new XeAggregatedEntry(
                    entry.Key,
                    entry.UsableCount,
                    entry.DegradedCount,
                    entry.MaxStackSize,
                    entry.VariantItemId,
                    entry.AmmoCount,
                    entry.AmmoCapacity,
                    entry.AmmoFillPct,
                    entry.PayloadSummary));
            }
            return list;
        }

        public GridDeltaResult CollectDeltaSince(ushort gridId, ulong sinceRevision)
        {
            if (!_grids.TryGetValue(gridId, out var grid) || grid.Revision <= sinceRevision)
            {
                return new GridDeltaResult(Array.Empty<XeAggregatedEntry>(), Array.Empty<XeItemKey>(), grid?.Revision ?? 0UL);
            }

            var upserted = new List<XeAggregatedEntry>();
            foreach (var kvp in grid.KeyRevisions)
            {
                if (kvp.Value > sinceRevision && grid.Entries.TryGetValue(kvp.Key, out var entry))
                {
                    upserted.Add(new XeAggregatedEntry(
                        entry.Key,
                        entry.UsableCount,
                        entry.DegradedCount,
                        entry.MaxStackSize,
                        entry.VariantItemId,
                        entry.AmmoCount,
                        entry.AmmoCapacity,
                        entry.AmmoFillPct,
                        entry.PayloadSummary));
                }
            }

            var removed = new List<XeItemKey>();
            foreach (var kvp in grid.RemovedRevisions)
            {
                if (kvp.Value > sinceRevision && !grid.Entries.ContainsKey(kvp.Key))
                {
                    removed.Add(kvp.Key);
                }
            }

            return new GridDeltaResult(upserted, removed, grid.Revision);
        }

        public void Clear()
        {
            _containers.Clear();
            _grids.Clear();
            _scratchNewCounts.Clear();
        }

        private GridState GetOrCreateGrid(ushort gridId)
        {
            if (!_grids.TryGetValue(gridId, out var grid))
            {
                grid = new GridState();
                _grids[gridId] = grid;
            }
            return grid;
        }

        private void AddContainerToGrid(ContainerState state)
        {
            if (state.GridId == 0) { return; }

            var grid = GetOrCreateGrid(state.GridId);
            if (state.IsVirtualCell)
            {
                grid.UsedBytes += state.UsedBytes;
                grid.TotalBytes += state.TotalBytes;
                grid.CellCount++;
            }
            else
            {
                grid.UsedSlots += state.UsedSlots;
                grid.TotalSlots += state.TotalSlots;
                grid.ContainerCount++;
            }

            if (state.Counts.Count == 0) { return; }

            grid.Revision++;
            foreach (var kvp in state.Counts)
            {
                var key = kvp.Key;
                var delta = kvp.Value;
                if (delta.Usable == 0 && delta.Degraded == 0) { continue; }

                if (!grid.Entries.TryGetValue(key, out var entry))
                {
                    entry = new XeAggregatedEntry(
                        key,
                        delta.Usable,
                        delta.Degraded,
                        delta.MaxStackSize,
                        delta.HasTelemetry ? delta.VariantItemId : Identifier.Empty,
                        delta.HasTelemetry ? delta.AmmoCount : -1,
                        delta.HasTelemetry ? delta.AmmoCapacity : 0,
                        delta.HasTelemetry ? delta.AmmoFillPct : -1f,
                        delta.HasTelemetry ? delta.PayloadSummary : string.Empty);
                    grid.Entries[key] = entry;
                }
                else
                {
                    entry.UsableCount += delta.Usable;
                    entry.DegradedCount += delta.Degraded;
                    if (delta.MaxStackSize > entry.MaxStackSize)
                    {
                        entry.MaxStackSize = delta.MaxStackSize;
                    }
                    if (delta.HasTelemetry)
                    {
                        if (!entry.HasAmmoTelemetry ||
                            delta.AmmoFillPct > entry.AmmoFillPct ||
                            (MathF.Abs(delta.AmmoFillPct - entry.AmmoFillPct) < 0.001f && delta.AmmoCount > entry.AmmoCount))
                        {
                            entry.VariantItemId = delta.VariantItemId;
                            entry.AmmoCount = delta.AmmoCount;
                            entry.AmmoCapacity = delta.AmmoCapacity;
                            entry.AmmoFillPct = delta.AmmoFillPct;
                            entry.PayloadSummary = delta.PayloadSummary ?? string.Empty;
                        }
                    }
                }

                grid.RemovedRevisions.Remove(key);
                grid.KeyRevisions[key] = grid.Revision;
            }
        }

        private void SubtractContainerFromGrid(ContainerState state)
        {
            if (state.GridId == 0 || !_grids.TryGetValue(state.GridId, out var grid))
            {
                return;
            }

            if (state.IsVirtualCell)
            {
                grid.UsedBytes = Math.Max(0, grid.UsedBytes - state.UsedBytes);
                grid.TotalBytes = Math.Max(0, grid.TotalBytes - state.TotalBytes);
                grid.CellCount = Math.Max(0, grid.CellCount - 1);
            }
            else
            {
                grid.UsedSlots = Math.Max(0, grid.UsedSlots - state.UsedSlots);
                grid.TotalSlots = Math.Max(0, grid.TotalSlots - state.TotalSlots);
                grid.ContainerCount = Math.Max(0, grid.ContainerCount - 1);
            }

            if (state.Counts.Count == 0) { return; }

            grid.Revision++;
            foreach (var kvp in state.Counts)
            {
                var key = kvp.Key;
                var delta = kvp.Value;
                if (!grid.Entries.TryGetValue(key, out var entry)) { continue; }

                entry.UsableCount = Math.Max(0, entry.UsableCount - delta.Usable);
                entry.DegradedCount = Math.Max(0, entry.DegradedCount - delta.Degraded);

                if (entry.TotalCount <= 0)
                {
                    grid.Entries.Remove(key);
                    grid.KeyRevisions.Remove(key);
                    grid.RemovedRevisions[key] = grid.Revision;
                }
                else
                {
                    if (key.HasVariant && delta.HasTelemetry)
                    {
                        RefreshVariantTelemetryForKey(state.GridId, state.ContainerId, key, entry);
                    }
                    grid.KeyRevisions[key] = grid.Revision;
                }
            }

            PruneOldRemovals(grid);
        }

        private void RefreshVariantTelemetryForKey(ushort gridId, ushort excludedContainerId, XeItemKey key, XeAggregatedEntry entry)
        {
            bool found = false;
            Identifier bestId = Identifier.Empty;
            int bestCount = -1;
            int bestCap = 0;
            float bestFill = -1f;
            string bestPayload = string.Empty;

            foreach (var c in _containers.Values)
            {
                if (c.GridId != gridId || c.ContainerId == excludedContainerId) { continue; }
                if (!c.Counts.TryGetValue(key, out var contrib) || !contrib.HasTelemetry) { continue; }
                if (!found ||
                    contrib.AmmoFillPct > bestFill ||
                    (MathF.Abs(contrib.AmmoFillPct - bestFill) < 0.001f && contrib.AmmoCount > bestCount))
                {
                    found = true;
                    bestId = contrib.VariantItemId;
                    bestCount = contrib.AmmoCount;
                    bestCap = contrib.AmmoCapacity;
                    bestFill = contrib.AmmoFillPct;
                    bestPayload = contrib.PayloadSummary ?? string.Empty;
                }
            }

            if (found)
            {
                entry.VariantItemId = bestId;
                entry.AmmoCount = bestCount;
                entry.AmmoCapacity = bestCap;
                entry.AmmoFillPct = bestFill;
                entry.PayloadSummary = bestPayload;
            }
        }

        private static void PruneOldRemovals(GridState grid)
        {
            if (grid.RemovedRevisions.Count <= 256) { return; }

            ulong cutoff = grid.Revision > 128 ? grid.Revision - 128 : 0;
            if (cutoff == 0) { return; }

            var toRemove = new List<XeItemKey>();
            foreach (var kvp in grid.RemovedRevisions)
            {
                if (kvp.Value <= cutoff)
                {
                    toRemove.Add(kvp.Key);
                }
            }
            for (int i = 0; i < toRemove.Count; i++)
            {
                grid.RemovedRevisions.Remove(toRemove[i]);
            }
        }
    }
}
