using System;
using System.Collections.Generic;
using XenoEnergistics.Core;

namespace XenoEnergistics.Network
{
    /// <summary>
    /// Tracks dynamic bus-to-container links, enforces max targets and distance,
    /// and maintains deterministic bidirectional lookup indices.
    /// </summary>
    public sealed class DynamicLinkJournal
    {
        public const float DefaultMaxLinkDistance = 6000f;
        public const int DefaultMaxTargetsPerBus = 128;

        private readonly Dictionary<ushort, List<ushort>> _busToContainers = new();
        private readonly Dictionary<ushort, List<ushort>> _containerToBuses = new();

        public float MaxLinkDistance { get; }
        public int MaxTargetsPerBus { get; }

        public DynamicLinkJournal(
            float maxLinkDistance = DefaultMaxLinkDistance,
            int maxTargetsPerBus = DefaultMaxTargetsPerBus)
        {
            MaxLinkDistance = maxLinkDistance > 0f ? maxLinkDistance : DefaultMaxLinkDistance;
            MaxTargetsPerBus = maxTargetsPerBus > 0 ? maxTargetsPerBus : DefaultMaxTargetsPerBus;
        }

        public bool IsLinked(ushort busId, ushort containerItemId)
        {
            return _busToContainers.TryGetValue(busId, out var list) && list.Contains(containerItemId);
        }

        public bool CanAddLink(
            ushort busId,
            ushort containerItemId,
            float distance,
            bool boundaryValid,
            XeLinkFailReason boundaryFailReason,
            out XeLinkFailReason reason,
            bool ignoreLimits = false)
        {
            if (busId == 0 || containerItemId == 0 || busId == containerItemId)
            {
                reason = XeLinkFailReason.InvalidEntity;
                return false;
            }

            if (!boundaryValid)
            {
                reason = boundaryFailReason == XeLinkFailReason.None
                    ? XeLinkFailReason.NotSameTeam
                    : boundaryFailReason;
                return false;
            }

            if (!ignoreLimits && distance > MaxLinkDistance)
            {
                reason = XeLinkFailReason.OutOfRange;
                return false;
            }

            if (_busToContainers.TryGetValue(busId, out var list))
            {
                if (list.Contains(containerItemId))
                {
                    reason = XeLinkFailReason.AlreadyLinked;
                    return false;
                }

                if (!ignoreLimits && list.Count >= MaxTargetsPerBus)
                {
                    reason = XeLinkFailReason.MaxTargetsReached;
                    return false;
                }
            }

            reason = XeLinkFailReason.None;
            return true;
        }

        public bool TryAddLink(
            ushort busId,
            ushort containerItemId,
            out XeLinkFailReason reason,
            bool ignoreLimits = false)
        {
            if (busId == 0 || containerItemId == 0 || busId == containerItemId)
            {
                reason = XeLinkFailReason.InvalidEntity;
                return false;
            }

            if (!_busToContainers.TryGetValue(busId, out var targets))
            {
                targets = new List<ushort>(MaxTargetsPerBus);
                _busToContainers[busId] = targets;
            }

            if (targets.Contains(containerItemId))
            {
                reason = XeLinkFailReason.AlreadyLinked;
                return false;
            }

            if (!ignoreLimits && targets.Count >= MaxTargetsPerBus)
            {
                reason = XeLinkFailReason.MaxTargetsReached;
                return false;
            }

            targets.Add(containerItemId);
            targets.Sort();

            if (!_containerToBuses.TryGetValue(containerItemId, out var buses))
            {
                buses = new List<ushort>(2);
                _containerToBuses[containerItemId] = buses;
            }
            if (!buses.Contains(busId))
            {
                buses.Add(busId);
                buses.Sort();
            }

            reason = XeLinkFailReason.None;
            return true;
        }

        public bool TryRemoveLink(ushort busId, ushort containerItemId)
        {
            bool removed = false;
            if (_busToContainers.TryGetValue(busId, out var targets))
            {
                removed = targets.Remove(containerItemId);
                if (targets.Count == 0)
                {
                    _busToContainers.Remove(busId);
                }
            }

            if (_containerToBuses.TryGetValue(containerItemId, out var buses))
            {
                buses.Remove(busId);
                if (buses.Count == 0)
                {
                    _containerToBuses.Remove(containerItemId);
                }
            }

            return removed;
        }

        public List<(ushort BusId, ushort ContainerItemId)> RemoveEntity(ushort entityId)
        {
            var removed = new List<(ushort BusId, ushort ContainerItemId)>();
            if (entityId == 0) { return removed; }

            if (_busToContainers.TryGetValue(entityId, out var targets))
            {
                foreach (var containerId in targets.ToArray())
                {
                    if (TryRemoveLink(entityId, containerId))
                    {
                        removed.Add((entityId, containerId));
                    }
                }
            }

            if (_containerToBuses.TryGetValue(entityId, out var buses))
            {
                foreach (var busId in buses.ToArray())
                {
                    if (TryRemoveLink(busId, entityId))
                    {
                        removed.Add((busId, entityId));
                    }
                }
            }

            return removed;
        }

        public IReadOnlyList<ushort> GetLinkedContainers(ushort busId)
        {
            return _busToContainers.TryGetValue(busId, out var list)
                ? list.ToArray()
                : Array.Empty<ushort>();
        }

        public IReadOnlyList<ushort> GetBusesForContainer(ushort containerItemId)
        {
            return _containerToBuses.TryGetValue(containerItemId, out var list)
                ? list.ToArray()
                : Array.Empty<ushort>();
        }

        public bool HasContainerLink(ushort containerItemId)
        {
            return _containerToBuses.TryGetValue(containerItemId, out var list) && list.Count > 0;
        }

        public bool TryGetPrimaryBusForContainer(ushort containerItemId, out ushort busId)
        {
            if (_containerToBuses.TryGetValue(containerItemId, out var list) && list.Count > 0)
            {
                busId = list[0];
                return true;
            }
            busId = 0;
            return false;
        }

        public IReadOnlyList<(ushort BusId, ushort ContainerItemId)> GetAllLinks()
        {
            if (_busToContainers.Count == 0) { return Array.Empty<(ushort, ushort)>(); }

            var busIds = new List<ushort>(_busToContainers.Keys);
            busIds.Sort();

            var result = new List<(ushort BusId, ushort ContainerItemId)>();
            foreach (var busId in busIds)
            {
                var targets = _busToContainers[busId];
                for (int i = 0; i < targets.Count; i++)
                {
                    result.Add((busId, targets[i]));
                }
            }
            return result;
        }

        public void ReplaceAllLinks(IEnumerable<(ushort BusId, ushort ContainerItemId)> links)
        {
            Clear();
            if (links == null) { return; }
            foreach (var (busId, containerId) in links)
            {
                TryAddLink(busId, containerId, out _);
            }
        }

        public void Clear()
        {
            _busToContainers.Clear();
            _containerToBuses.Clear();
        }
    }
}
