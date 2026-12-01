using System;
using System.Collections.Generic;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Deduplicated event-driven queue of dirty container IDs plus a low-frequency (0.5s) refresh set
    /// strictly for containers currently holding recharging/refilling items.
    /// Normal cabinets have zero polling overhead.
    /// </summary>
    public sealed class DirtyContainerQueue
    {
        public const float RechargeRefreshIntervalSeconds = 0.5f;

        private readonly HashSet<ushort> _pendingSet = new();
        private readonly Queue<ushort> _pendingQueue = new();
        private readonly HashSet<ushort> _rechargingContainers = new();
        private float _rechargeAccumulator;

        public int PendingCount => _pendingQueue.Count;
        public int RechargingCount => _rechargingContainers.Count;

        public bool Enqueue(ushort containerId)
        {
            if (containerId == 0) { return false; }
            if (!_pendingSet.Add(containerId)) { return false; }
            _pendingQueue.Enqueue(containerId);
            return true;
        }

        public bool Contains(ushort containerId) => _pendingSet.Contains(containerId);

        public void SetRecharging(ushort containerId, bool isRecharging)
        {
            if (containerId == 0) { return; }
            if (isRecharging)
            {
                _rechargingContainers.Add(containerId);
            }
            else
            {
                _rechargingContainers.Remove(containerId);
            }
        }

        public bool IsRecharging(ushort containerId) => _rechargingContainers.Contains(containerId);

        public void RemoveContainer(ushort containerId)
        {
            _rechargingContainers.Remove(containerId);
            // If pending, Drain will still skip or unmount cleanly.
        }

        /// <summary>
        /// Advances the 0.5s timer for recharging containers only. Does nothing if no recharging containers exist.
        /// </summary>
        public int TickRecharging(float deltaTime)
        {
            if (_rechargingContainers.Count == 0)
            {
                _rechargeAccumulator = 0f;
                return 0;
            }

            _rechargeAccumulator += Math.Max(0f, deltaTime);
            if (_rechargeAccumulator < RechargeRefreshIntervalSeconds)
            {
                return 0;
            }

            _rechargeAccumulator %= RechargeRefreshIntervalSeconds;
            int enqueued = 0;
            foreach (ushort id in _rechargingContainers)
            {
                if (Enqueue(id))
                {
                    enqueued++;
                }
            }
            return enqueued;
        }

        public void Drain(List<ushort> output)
        {
            if (output == null) { throw new ArgumentNullException(nameof(output)); }
            while (_pendingQueue.Count > 0)
            {
                output.Add(_pendingQueue.Dequeue());
            }
            _pendingSet.Clear();
        }

        public void Clear()
        {
            _pendingSet.Clear();
            _pendingQueue.Clear();
            _rechargingContainers.Clear();
            _rechargeAccumulator = 0f;
        }
    }

    /// <summary>
    /// AE2 NetworkStorage-style re-entrancy guard: defers mount/unmount/reconcile mutations
    /// into queuedOperations while mountsInUse > 0 and drains them once the outermost scope exits.
    /// </summary>
    public sealed class MountReentrancyGuard
    {
        private readonly Queue<Action> _queuedOperations = new();
        private int _mountsInUse;

        public int MountsInUse => _mountsInUse;
        public int QueuedCount => _queuedOperations.Count;

        public void Enter() => _mountsInUse++;

        public void Exit()
        {
            if (_mountsInUse <= 0)
            {
                _mountsInUse = 0;
                return;
            }

            _mountsInUse--;
            if (_mountsInUse == 0)
            {
                DrainQueued();
            }
        }

        public void RunOrQueue(Action operation)
        {
            if (operation == null) { throw new ArgumentNullException(nameof(operation)); }
            if (_mountsInUse > 0)
            {
                _queuedOperations.Enqueue(operation);
                return;
            }
            operation();
        }

        public void DrainQueued()
        {
            while (_mountsInUse == 0 && _queuedOperations.Count > 0)
            {
                _queuedOperations.Dequeue().Invoke();
            }
        }

        public void Clear()
        {
            _queuedOperations.Clear();
            _mountsInUse = 0;
        }
    }
}
