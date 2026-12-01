using System;
using System.Collections.Generic;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    public readonly struct ExtractCandidate<TItem>
    {
        public TItem Item { get; }
        public int BusPriority { get; }
        public ushort BusId { get; }
        public ushort ContainerId { get; }
        public int SlotIndex { get; }
        public ushort ItemId { get; }
        public float ConditionPercentage { get; }

        public ExtractCandidate(
            TItem item,
            int busPriority,
            ushort busId,
            ushort containerId,
            int slotIndex,
            ushort itemId,
            float conditionPercentage)
        {
            Item = item;
            BusPriority = busPriority;
            BusId = busId;
            ContainerId = containerId;
            SlotIndex = slotIndex;
            ItemId = itemId;
            ConditionPercentage = conditionPercentage;
        }

        public bool IsUsable => ConditionPercentage >= ContainerAccounting.DegradedConditionThreshold;
    }

    public readonly struct InsertBusSlotCandidate<TContainer>
    {
        public TContainer Container { get; }
        public int Priority { get; }
        public ushort BusId { get; }
        public ushort ContainerId { get; }
        public int PreferenceTier { get; }
        public bool IsPreferredStorage => PreferenceTier > 0;

        public InsertBusSlotCandidate(
            TContainer container,
            int priority,
            ushort busId,
            ushort containerId,
            bool isPreferredStorage)
            : this(container, priority, busId, containerId, isPreferredStorage ? 1 : 0)
        {
        }

        public InsertBusSlotCandidate(
            TContainer container,
            int priority,
            ushort busId,
            ushort containerId,
            int preferenceTier)
        {
            Container = container;
            Priority = priority;
            BusId = busId;
            ContainerId = containerId;
            PreferenceTier = preferenceTier;
        }
    }

    /// <summary>
    /// Deterministic AE2-compliant item & bus ordering helpers:
    /// - Extract: usable items preferred over degraded; low-priority buses first; higher condition preferred within tier.
    /// - Insert: high-priority buses first; 2-pass within the same priority (Pass 1: preferred storage, Pass 2: general slot).
    /// </summary>
    public static class SmartItemPicker
    {
        public static List<ExtractCandidate<TItem>> OrderExtractCandidates<TItem>(IEnumerable<ExtractCandidate<TItem>> candidates)
        {
            var list = new List<ExtractCandidate<TItem>>(candidates);
            list.Sort(static (a, b) =>
            {
                // Usable items before degraded items on normal extract
                int usableCmp = b.IsUsable.CompareTo(a.IsUsable);
                if (usableCmp != 0) { return usableCmp; }

                // AE2 semantics: Extract uses low-priority first
                int prioCmp = a.BusPriority.CompareTo(b.BusPriority);
                if (prioCmp != 0) { return prioCmp; }

                // SmartItemPicker: prefer highest condition first
                int condCmp = b.ConditionPercentage.CompareTo(a.ConditionPercentage);
                if (condCmp != 0) { return condCmp; }

                // Deterministic tie-breakers
                int busCmp = a.BusId.CompareTo(b.BusId);
                if (busCmp != 0) { return busCmp; }

                int contCmp = a.ContainerId.CompareTo(b.ContainerId);
                if (contCmp != 0) { return contCmp; }

                int slotCmp = a.SlotIndex.CompareTo(b.SlotIndex);
                if (slotCmp != 0) { return slotCmp; }

                return a.ItemId.CompareTo(b.ItemId);
            });
            return list;
        }

        public static List<TItem> PickForExtract<TItem>(IEnumerable<ExtractCandidate<TItem>> candidates, int maxCount)
        {
            if (maxCount <= 0) { return new List<TItem>(); }
            var ordered = OrderExtractCandidates(candidates);
            int take = Math.Min(maxCount, ordered.Count);
            var result = new List<TItem>(take);
            for (int i = 0; i < take; i++)
            {
                result.Add(ordered[i].Item);
            }
            return result;
        }

        /// <summary>
        /// Orders insert candidates according to AE2 semantics:
        /// Highest bus priority first; within the same priority tier, Pass 1 (IsPreferredStorage == true)
        /// precedes Pass 2 (IsPreferredStorage == false).
        /// </summary>
        public static List<InsertBusSlotCandidate<TContainer>> OrderInsertCandidates<TContainer>(
            IEnumerable<InsertBusSlotCandidate<TContainer>> candidates)
        {
            var list = new List<InsertBusSlotCandidate<TContainer>>(candidates);
            list.Sort(static (a, b) =>
            {
                // High priority first
                int prioCmp = b.Priority.CompareTo(a.Priority);
                if (prioCmp != 0) { return prioCmp; }

                // Multi-tier preference within same priority (higher tier wins)
                int prefCmp = b.PreferenceTier.CompareTo(a.PreferenceTier);
                if (prefCmp != 0) { return prefCmp; }

                // Deterministic tie-breakers
                int busCmp = a.BusId.CompareTo(b.BusId);
                if (busCmp != 0) { return busCmp; }

                return a.ContainerId.CompareTo(b.ContainerId);
            });
            return list;
        }
    }
}
