using System;
using System.Collections.Generic;
using Barotrauma;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Tracks in-flight asynchronous Entity.Spawner item spawns per character so high-latency
    /// same-tick spam clicks cannot bypass inventory-full checks before the previous spawn lands.
    /// Includes a short safety TTL so reservations automatically expire if an actor dies or a round ends.
    /// </summary>
    public sealed class XePendingSpawnTracker
    {
        public const double DefaultTtlSeconds = 2.0;

        private readonly Dictionary<(ushort ActorId, Identifier PrefabId), (int Count, double ExpiresAt)> _entries = new();

        public int GetReserved(ushort actorId, Identifier prefabId, double now)
        {
            if (actorId == 0 || prefabId.IsEmpty) { return 0; }
            var key = (actorId, prefabId);
            if (!_entries.TryGetValue(key, out var entry)) { return 0; }
            if (now >= entry.ExpiresAt || entry.Count <= 0)
            {
                _entries.Remove(key);
                return 0;
            }
            return entry.Count;
        }

        public int GetTotalReservedForActor(ushort actorId, double now)
        {
            if (actorId == 0 || _entries.Count == 0) { return 0; }
            int total = 0;
            List<(ushort, Identifier)>? expired = null;
            foreach (var kv in _entries)
            {
                if (now >= kv.Value.ExpiresAt || kv.Value.Count <= 0)
                {
                    (expired ??= new List<(ushort, Identifier)>()).Add(kv.Key);
                    continue;
                }
                if (kv.Key.ActorId == actorId)
                {
                    total += kv.Value.Count;
                }
            }
            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++)
                {
                    _entries.Remove(expired[i]);
                }
            }
            return total;
        }

        public void Reserve(ushort actorId, Identifier prefabId, int count, double now, double ttlSeconds = DefaultTtlSeconds)
        {
            if (actorId == 0 || prefabId.IsEmpty || count <= 0) { return; }
            var key = (actorId, prefabId);
            int current = GetReserved(actorId, prefabId, now);
            _entries[key] = (current + count, now + Math.Max(0.1, ttlSeconds));
        }

        public void Release(ushort actorId, Identifier prefabId, int count)
        {
            if (actorId == 0 || prefabId.IsEmpty || count <= 0) { return; }
            var key = (actorId, prefabId);
            if (!_entries.TryGetValue(key, out var entry)) { return; }
            int next = entry.Count - count;
            if (next <= 0)
            {
                _entries.Remove(key);
            }
            else
            {
                _entries[key] = (next, entry.ExpiresAt);
            }
        }

        public void Clear()
        {
            _entries.Clear();
        }
    }
}
