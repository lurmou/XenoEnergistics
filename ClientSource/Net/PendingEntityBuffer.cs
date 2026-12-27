#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;

namespace XenoEnergistics.Net
{
    /// <summary>
    /// Bounded TTL buffer for entity-scoped server sync packets that may arrive before
    /// Barotrauma's vanilla SpawnEntity message finishes creating the item on a MP client.
    /// Reusable by any component via <see cref="TryTake"/> in <c>OnItemLoaded()</c>.
    /// </summary>
    public sealed class PendingEntityBuffer<T>
    {
        private readonly Dictionary<ushort, (T Packet, double ExpiresAt)> _entries = new();
        private readonly List<ushort> _staleBuffer = new();
        private readonly int _maxEntries;
        private readonly double _ttlSeconds;

        public int Count => _entries.Count;

        public PendingEntityBuffer(int maxEntries = 128, double ttlSeconds = 15.0)
        {
            _maxEntries = Math.Max(1, maxEntries);
            _ttlSeconds = Math.Max(0.5, ttlSeconds);
        }

        public void Store(ushort entityId, T packet, double nowSeconds)
        {
            if (entityId == 0) { return; }
            if (_entries.Count >= _maxEntries && !_entries.ContainsKey(entityId))
            {
                _staleBuffer.Clear();
                foreach (var kv in _entries)
                {
                    if (kv.Value.ExpiresAt < nowSeconds)
                    {
                        _staleBuffer.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleBuffer.Count; i++)
                {
                    _entries.Remove(_staleBuffer[i]);
                }
                _staleBuffer.Clear();
            }

            if (_entries.Count < _maxEntries || _entries.ContainsKey(entityId))
            {
                _entries[entityId] = (packet, nowSeconds + _ttlSeconds);
            }
        }

        public bool TryTake(ushort entityId, double nowSeconds, out T packet)
        {
            if (entityId != 0 && _entries.TryGetValue(entityId, out var entry))
            {
                _entries.Remove(entityId);
                if (entry.ExpiresAt >= nowSeconds)
                {
                    packet = entry.Packet;
                    return true;
                }
            }
            packet = default!;
            return false;
        }

        public void FlushReady(double nowSeconds, Func<ushort, T, bool> tryApply, Action<ushort, T>? onExpired = null)
        {
            if (_entries.Count == 0 || tryApply == null) { return; }
            _staleBuffer.Clear();
            foreach (var kv in _entries)
            {
                if (kv.Value.ExpiresAt < nowSeconds)
                {
                    onExpired?.Invoke(kv.Key, kv.Value.Packet);
                    _staleBuffer.Add(kv.Key);
                }
                else if (tryApply(kv.Key, kv.Value.Packet))
                {
                    _staleBuffer.Add(kv.Key);
                }
            }
            for (int i = 0; i < _staleBuffer.Count; i++)
            {
                _entries.Remove(_staleBuffer[i]);
            }
            _staleBuffer.Clear();
        }

        public void Clear()
        {
            _entries.Clear();
            _staleBuffer.Clear();
        }
    }
}
#endif
