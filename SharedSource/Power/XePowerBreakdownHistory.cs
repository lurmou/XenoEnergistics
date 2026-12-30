using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Network;

namespace XenoEnergistics.Power
{
    public enum XeBreakdownConsumerKind : byte
    {
        WirelessCritical = 0,
        WirelessStandard = 1,
        WirelessLow = 2,
        DirectWired = 3,
        XeNode = 4
    }

    public readonly struct XeBreakdownConsumerEntry
    {
        public readonly ushort EntityId;
        public readonly float Watts;
        public readonly XeBreakdownConsumerKind Kind;

        public XeBreakdownConsumerEntry(ushort entityId, float watts, XeBreakdownConsumerKind kind)
        {
            EntityId = entityId;
            Watts = watts;
            Kind = kind;
        }
    }

    public readonly struct XePowerBreakdownSnapshot
    {
        public readonly XeSubPowerBalance Balance;
        public readonly float Tier0W;
        public readonly float Tier1W;
        public readonly float Tier2W;
        public readonly XeBreakdownConsumerEntry[] Consumers;

        public XePowerBreakdownSnapshot(
            in XeSubPowerBalance balance,
            float tier0W,
            float tier1W,
            float tier2W,
            XeBreakdownConsumerEntry[]? consumers)
        {
            Balance = balance;
            Tier0W = tier0W;
            Tier1W = tier1W;
            Tier2W = tier2W;
            Consumers = consumers ?? Array.Empty<XeBreakdownConsumerEntry>();
        }
    }

    /// <summary>
    /// Change-only deduplicated pool of numeric power breakdown snapshots (zero strings).
    /// Steady cruising reuses the prior SnapshotId with zero allocations; unreferenced
    /// snapshots evicted from the 90-second ring buffer are pruned immediately.
    /// </summary>
    public sealed class XePowerBreakdownPool
    {
        public const float ChangeDeadbandWatts = 5f;

        private readonly Dictionary<int, XePowerBreakdownSnapshot> _snapshots = new();
        private readonly HashSet<int> _liveIdsScratch = new();
        private readonly List<int> _removeIdsScratch = new();
        private int _nextId = 1;
        private int _lastId;

        public int Count => _snapshots.Count;

        public int Record(
            in XeSubPowerBalance balance,
            float tier0W,
            float tier1W,
            float tier2W,
            IReadOnlyList<XeBreakdownConsumerEntry>? consumers)
        {
            int consumerCount = consumers?.Count ?? 0;
            if (_lastId != 0 && _snapshots.TryGetValue(_lastId, out var prev) &&
                AreEquivalent(in prev, in balance, tier0W, tier1W, tier2W, consumers, consumerCount))
            {
                return _lastId;
            }

            XeBreakdownConsumerEntry[] copy;
            if (consumerCount == 0)
            {
                copy = Array.Empty<XeBreakdownConsumerEntry>();
            }
            else
            {
                copy = new XeBreakdownConsumerEntry[consumerCount];
                for (int i = 0; i < consumerCount; i++)
                {
                    copy[i] = consumers![i];
                }
            }

            int id = _nextId++;
            if (_nextId == int.MaxValue) { _nextId = 1; }
            _snapshots[id] = new XePowerBreakdownSnapshot(in balance, tier0W, tier1W, tier2W, copy);
            _lastId = id;
            return id;
        }

        public bool TryGet(int snapshotId, out XePowerBreakdownSnapshot snapshot)
        {
            if (snapshotId != 0 && _snapshots.TryGetValue(snapshotId, out snapshot))
            {
                return true;
            }
            snapshot = default;
            return false;
        }

        public void Prune(XePowerTrendSample[] ring, int count)
        {
            if (_snapshots.Count == 0) { return; }

            _liveIdsScratch.Clear();
            int len = Math.Min(ring.Length, count);
            for (int i = 0; i < len; i++)
            {
                int id = ring[i].BreakdownSnapshotId;
                if (id != 0) { _liveIdsScratch.Add(id); }
            }

            _removeIdsScratch.Clear();
            foreach (var key in _snapshots.Keys)
            {
                if (!_liveIdsScratch.Contains(key))
                {
                    _removeIdsScratch.Add(key);
                }
            }

            for (int i = 0; i < _removeIdsScratch.Count; i++)
            {
                int deadId = _removeIdsScratch[i];
                _snapshots.Remove(deadId);
                if (_lastId == deadId) { _lastId = 0; }
            }
        }

        public void Clear()
        {
            _snapshots.Clear();
            _liveIdsScratch.Clear();
            _removeIdsScratch.Clear();
            _nextId = 1;
            _lastId = 0;
        }

        private static bool Within(float a, float b) => MathF.Abs(a - b) <= ChangeDeadbandWatts;

        private static bool AreEquivalent(
            in XePowerBreakdownSnapshot prev,
            in XeSubPowerBalance bal,
            float tier0W,
            float tier1W,
            float tier2W,
            IReadOnlyList<XeBreakdownConsumerEntry>? consumers,
            int consumerCount)
        {
            ref readonly var pb = ref prev.Balance;
            if (pb.IsShorePower != bal.IsShorePower ||
                !Within(pb.SupplyW, bal.SupplyW) ||
                !Within(pb.VanillaBatteryW, bal.VanillaBatteryW) ||
                !Within(pb.DischargeW, bal.DischargeW) ||
                !Within(pb.ChargeW, bal.ChargeW) ||
                !Within(pb.WirelessW, bal.WirelessW) ||
                !Within(pb.OtherWiredLoadW, bal.OtherWiredLoadW) ||
                !Within(pb.CtrlW, bal.CtrlW) ||
                !Within(pb.DriveW, bal.DriveW) ||
                !Within(pb.MachW, bal.MachW) ||
                !Within(pb.DispW, bal.DispW) ||
                !Within(pb.AccessPanelW, bal.AccessPanelW) ||
                !Within(pb.BalanceW, bal.BalanceW) ||
                !Within(prev.Tier0W, tier0W) ||
                !Within(prev.Tier1W, tier1W) ||
                !Within(prev.Tier2W, tier2W))
            {
                return false;
            }

            var pc = prev.Consumers;
            if (pc.Length != consumerCount) { return false; }
            for (int i = 0; i < consumerCount; i++)
            {
                var c = consumers![i];
                if (pc[i].EntityId != c.EntityId || pc[i].Kind != c.Kind || !Within(pc[i].Watts, c.Watts))
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// SSOT active consumer enumerator shared by live BreakdownCard and 1Hz historical snapshots.
    /// Stores numeric IDs/watts/kinds only; display names and room labels are resolved live on draw.
    /// </summary>
    public static class XePowerBreakdownCollector
    {
        public static void Collect(
            int subId,
            List<XeBreakdownConsumerEntry> destination,
            List<(ushort EntityId, float Watts)> directWiredScratch)
        {
            destination.Clear();
            if (subId == 0) { return; }

            var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
            for (int i = 0; i < enrolled.Count; i++)
            {
                var e = enrolled[i];
                if (Entity.FindEntityByID(e.EntityId) is not Item dev || dev.Removed) { continue; }
                float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev);
                if (kw <= 0.5f) { continue; }
                var kind = e.Tier switch
                {
                    XePowerPriorityTier.Critical => XeBreakdownConsumerKind.WirelessCritical,
                    XePowerPriorityTier.Low => XeBreakdownConsumerKind.WirelessLow,
                    _ => XeBreakdownConsumerKind.WirelessStandard
                };
                destination.Add(new XeBreakdownConsumerEntry(e.EntityId, kw, kind));
            }

            if (Authority.IsClientOnly && XePowerTelemetrySync.TryGetSyncedSnapshot(subId, out var auth))
            {
                var entries = auth.DirectWiredEntries;
                if (entries != null)
                {
                    for (int i = 0; i < entries.Length; i++)
                    {
                        var entry = entries[i];
                        if (entry.Watts <= 0.5f) { continue; }
                        destination.Add(new XeBreakdownConsumerEntry(entry.EntityId, entry.Watts, XeBreakdownConsumerKind.DirectWired));
                    }
                }
            }
            else
            {
                XePowerTelemetry.CollectDirectWiredLoads(subId, directWiredScratch, XePowerTelemetry.MaxDirectWiredEntries);
                for (int i = 0; i < directWiredScratch.Count; i++)
                {
                    var entry = directWiredScratch[i];
                    if (entry.Watts <= 0.5f) { continue; }
                    destination.Add(new XeBreakdownConsumerEntry(entry.EntityId, entry.Watts, XeBreakdownConsumerKind.DirectWired));
                }
            }

            var allNodes = XeNodeRegistry.GetNodes();
            for (int i = 0; i < allNodes.Count; i++)
            {
                var node = allNodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId) { continue; }
                if (!XePowerTelemetry.IsFixedPoweredXeNode(node)) { continue; }
                float kw = XePowerTelemetry.GetActiveXeNodeWatts(node, out _, out _);
                if (kw <= 0.5f) { continue; }
                destination.Add(new XeBreakdownConsumerEntry(node.ID, kw, XeBreakdownConsumerKind.XeNode));
            }

            destination.Sort(static (a, b) =>
            {
                int kCmp = a.Kind.CompareTo(b.Kind);
                return kCmp != 0 ? kCmp : a.EntityId.CompareTo(b.EntityId);
            });
        }
    }
}
