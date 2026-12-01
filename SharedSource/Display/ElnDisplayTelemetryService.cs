using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Automation;
using ELN.Core;
using ELN.Network;

namespace ELN.Display
{
    /// <summary>
    /// Tracks 30-sample circular item telemetry, machine status summaries, and submarine fault lists
    /// for ELN modular wall displays, updating only monitored items and caching scans per submarine.
    /// </summary>
    public static class ElnDisplayTelemetryService
    {
        public const int MaxHistorySamples = 30;
        private const float SampleIntervalSeconds = 2.0f;
        private const float FaultScanIntervalSeconds = 1.5f;

        private sealed class ItemSeriesBuffer
        {
            public readonly int[] Samples = new int[MaxHistorySamples];
            public int Count;
            public int Head;
            public int LastStock;
            public float LastThroughputPerMin;
            public bool HasPrevious;

            public void Push(int stock, float elapsedSeconds)
            {
                if (HasPrevious && elapsedSeconds > 0.1f)
                {
                    float deltaPerMin = (stock - LastStock) * (60f / elapsedSeconds);
                    LastThroughputPerMin = LastThroughputPerMin * 0.4f + deltaPerMin * 0.6f;
                }
                else
                {
                    LastThroughputPerMin = 0f;
                    HasPrevious = true;
                }

                LastStock = stock;
                Samples[Head] = stock;
                Head = (Head + 1) % MaxHistorySamples;
                if (Count < MaxHistorySamples) { Count++; }
            }

            public List<int> SnapshotOrdered()
            {
                var list = new List<int>(Count);
                int start = Count < MaxHistorySamples ? 0 : Head;
                for (int i = 0; i < Count; i++)
                {
                    list.Add(Samples[(start + i) % MaxHistorySamples]);
                }
                return list;
            }
        }

        private sealed class FaultCacheEntry
        {
            public double LastScanTime;
            public List<ElnDisplayFaultEntry> Faults = new();
        }

        private static readonly Dictionary<(ushort GridId, string ItemId, bool UsableOnly), ItemSeriesBuffer> SeriesBuffers = new();
        private static readonly Dictionary<int, FaultCacheEntry> FaultCacheBySub = new();
        private static readonly Dictionary<ushort, ElnDisplayTelemetrySnapshot> ClientTelemetryCache = new();
        private static float _sampleAccum;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public static string SerializeTelemetry(ElnDisplayTelemetrySnapshot snapshot)
        {
            return JsonSerializer.Serialize(snapshot, JsonOptions);
        }

        public static ElnDisplayTelemetrySnapshot? DeserializeTelemetry(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) { return null; }
            try
            {
                return JsonSerializer.Deserialize<ElnDisplayTelemetrySnapshot>(json, JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public static void ApplyClientTelemetry(ElnDisplayTelemetrySnapshot? snapshot)
        {
            if (snapshot == null || snapshot.MasterPanelId == 0) { return; }
            ClientTelemetryCache[snapshot.MasterPanelId] = snapshot;
        }

        public static ElnDisplayTelemetrySnapshot? GetCachedTelemetry(ushort masterPanelId)
        {
            return ClientTelemetryCache.TryGetValue(masterPanelId, out var snap) ? snap : null;
        }

        public static void RecordSample(ushort gridId, string itemId, bool usableOnly, int stock, float elapsedSeconds)
        {
            if (gridId == 0 || string.IsNullOrWhiteSpace(itemId)) { return; }
            var key = (gridId, itemId.Trim(), usableOnly);
            if (!SeriesBuffers.TryGetValue(key, out var buf))
            {
                buf = new ItemSeriesBuffer();
                SeriesBuffers[key] = buf;
            }
            buf.Push(Math.Max(0, stock), elapsedSeconds);
        }

        public static IReadOnlyList<int> GetHistory(ushort gridId, string itemId, bool usableOnly, out float throughputPerMin)
        {
            if (gridId != 0 && !string.IsNullOrWhiteSpace(itemId) &&
                SeriesBuffers.TryGetValue((gridId, itemId.Trim(), usableOnly), out var buf))
            {
                throughputPerMin = buf.LastThroughputPerMin;
                return buf.SnapshotOrdered();
            }
            throughputPerMin = 0f;
            return Array.Empty<int>();
        }

        public static void Tick(float deltaTime)
        {
            if (!Authority.IsServerAuthority) { return; }

            _sampleAccum += Math.Max(0f, deltaTime);
            if (_sampleAccum < SampleIntervalSeconds)
            {
                return;
            }

            float elapsed = _sampleAccum;
            _sampleAccum = 0f;

            var clusters = ElnDisplayClusterManager.GetAllClusters();
            if (clusters.Count == 0) { return; }

            var net = ElnServices.Network;
            var storage = ElnServices.Storage;
            if (net == null || storage == null) { return; }

            var monitored = new HashSet<(ushort GridId, string ItemId, bool UsableOnly)>();
            for (int c = 0; c < clusters.Count; c++)
            {
                var cluster = clusters[c];
                if (Entity.FindEntityByID(cluster.MasterEntityId) is not Item masterItem || masterItem.Removed)
                {
                    continue;
                }
                var comp = masterItem.GetComponent<ElnDisplayPanelComponent>();
                if (comp == null) { continue; }
                var grid = ResolveGridForPanel(masterItem);
                if (grid == null || !grid.IsOnline) { continue; }

                var cfg = comp.CachedConfig;
                for (int w = 0; w < cfg.Widgets.Count; w++)
                {
                    var widget = cfg.Widgets[w];
                    if (widget.Type == ElnDisplayWidgetType.StockChart && !string.IsNullOrWhiteSpace(widget.TargetItemId))
                    {
                        monitored.Add((grid.GridId, widget.TargetItemId.Trim(), widget.OnlyCountUsable));
                    }
                }
            }

            if (monitored.Count == 0) { return; }

            var countsCache = new Dictionary<(ushort GridId, bool UsableOnly), Dictionary<Identifier, int>>();
            foreach (var entry in monitored)
            {
                var cKey = (entry.GridId, entry.UsableOnly);
                if (!countsCache.TryGetValue(cKey, out var counts))
                {
                    counts = entry.UsableOnly
                        ? storage.GetUsableItemCountsByIdentifier(entry.GridId)
                        : storage.GetTotalItemCountsByIdentifier(entry.GridId);
                    countsCache[cKey] = counts;
                }

                counts.TryGetValue(new Identifier(entry.ItemId), out int val);
                RecordSample(entry.GridId, entry.ItemId, entry.UsableOnly, val, elapsed);
            }
        }

        public static ElnGridSnapshot? ResolveGridForPanel(Item panelItem)
        {
            if (panelItem == null || panelItem.Removed) { return null; }
            var net = ElnServices.Network;
            if (net == null) { return null; }

            var wired = net.GetGridForEntity(panelItem.ID);
            if (wired != null && wired.IsOnline)
            {
                return wired;
            }

            var sub = panelItem.Submarine;
            var allGrids = net.GetAllGrids();
            for (int i = 0; i < allGrids.Count; i++)
            {
                var g = allGrids[i];
                if (!g.IsOnline) { continue; }
                if (sub != null && g.TeamId != CharacterTeamType.None && sub.TeamID != CharacterTeamType.None && !Character.IsOnFriendlyTeam(sub.TeamID, g.TeamId))
                {
                    continue;
                }
                if (sub != null && g.ControllerId != 0 && Entity.FindEntityByID(g.ControllerId) is Item ctrl && ctrl.Submarine == sub)
                {
                    return g;
                }
            }
            return wired;
        }

        public static List<ElnDisplayFaultEntry> ScanSubmarineFaults(Submarine? sub, int maxEntries = 8)
        {
            if (sub == null || Item.ItemList == null)
            {
                return new List<ElnDisplayFaultEntry>();
            }

            double now = Timing.TotalTime;
            if (FaultCacheBySub.TryGetValue(sub.ID, out var cache) && (now - cache.LastScanTime) < FaultScanIntervalSeconds)
            {
                return cache.Faults;
            }

            var faults = new List<ElnDisplayFaultEntry>();
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var item = Item.ItemList[i];
                if (item == null || item.Removed || item.ParentInventory != null || item.Submarine != sub)
                {
                    continue;
                }

                float cond = item.ConditionPercentage;
                var reactor = item.GetComponent<Reactor>();
                var pump = item.GetComponent<Pump>();
                var junction = item.GetComponent<PowerTransfer>();
                var fabricator = item.GetComponent<Fabricator>();
                var deconstructor = item.GetComponent<Deconstructor>();
                bool isEln = ElnNodeRegistry.IsElnNodeItem(item);

                if (reactor == null && pump == null && junction == null && fabricator == null && deconstructor == null && !isEln)
                {
                    continue;
                }

                string? reasonKey = null;
                bool isCritical = false;

                if (cond < 30f)
                {
                    reasonKey = "eln.display.fault.criticaldamage";
                    isCritical = true;
                }
                else if (reactor != null && reactor.TemperatureCritical)
                {
                    reasonKey = "eln.display.fault.overheat";
                    isCritical = true;
                }
                else if (junction != null && junction.Overload)
                {
                    reasonKey = "eln.display.fault.overload";
                    isCritical = true;
                }
                else if (reactor != null && !reactor.PowerOn)
                {
                    reasonKey = "eln.display.fault.reactoroff";
                    isCritical = true;
                }
                else if (cond < 80f)
                {
                    reasonKey = "eln.display.fault.damaged";
                }
                else if (pump != null && !pump.HasPower && pump.IsActive)
                {
                    reasonKey = "eln.display.fault.nopower";
                }

                if (reasonKey == null) { continue; }

                faults.Add(new ElnDisplayFaultEntry
                {
                    EntityId = item.ID,
                    Name = item.Name ?? item.Prefab.Identifier.Value,
                    RoomName = item.CurrentHull?.DisplayName?.Value ?? string.Empty,
                    ReasonKey = reasonKey,
                    ConditionPct = cond,
                    IsCritical = isCritical
                });
            }

            var wpFaultSnap = ELN.Power.ElnWirelessPowerGridService.GetSnapshot(sub.ID);
            if (wpFaultSnap.IsShedding)
            {
                faults.Add(new ElnDisplayFaultEntry
                {
                    EntityId = 0,
                    Name = "ELN Grid",
                    RoomName = $"{wpFaultSnap.TotalDemandWatts / 1000f:0.0}kW",
                    ReasonKey = "eln.display.fault.powershedding",
                    ConditionPct = 0f,
                    IsCritical = true
                });
            }

            faults.Sort(static (a, b) =>
            {
                int critCmp = b.IsCritical.CompareTo(a.IsCritical);
                if (critCmp != 0) { return critCmp; }
                return a.ConditionPct.CompareTo(b.ConditionPct);
            });

            if (faults.Count > maxEntries)
            {
                faults.RemoveRange(maxEntries, faults.Count - maxEntries);
            }

            FaultCacheBySub[sub.ID] = new FaultCacheEntry
            {
                LastScanTime = now,
                Faults = faults
            };
            return faults;
        }

        public static ElnDisplayMachineSummary GetMachineSummary(Submarine? sub, ushort targetMachineId)
        {
            Item? target = targetMachineId != 0 ? Entity.FindEntityByID(targetMachineId) as Item : null;
            if ((target == null || target.Removed) && sub != null && Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var cand = Item.ItemList[i];
                    if (cand != null && !cand.Removed && cand.Submarine == sub && cand.GetComponent<Reactor>() != null)
                    {
                        target = cand;
                        break;
                    }
                }
            }

            if (target == null || target.Removed)
            {
                return new ElnDisplayMachineSummary
                {
                    EntityId = targetMachineId,
                    Name = "-",
                    StatusKey = "eln.display.machine.missing",
                    Progress = 0f,
                    Detail = string.Empty,
                    IsHealthy = false
                };
            }

            string name = target.Name ?? target.Prefab.Identifier.Value;
            float cond = target.ConditionPercentage;

            if (target.GetComponent<Reactor>() is { } reactor)
            {
                string statusKey = reactor.TemperatureCritical
                    ? "eln.display.machine.overheat"
                    : (!reactor.PowerOn ? "eln.display.machine.stopped" : "eln.display.machine.running");
                float outRatio = reactor.MaxPowerOutput > 1f
                    ? Math.Clamp(reactor.TurbineOutput / 100f, 0f, 1f)
                    : 0f;
                return new ElnDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = outRatio,
                    Detail = $"{reactor.Temperature:0}°C | {reactor.Load:0}/{reactor.MaxPowerOutput:0}kW",
                    IsHealthy = reactor.PowerOn && !reactor.TemperatureCritical && cond >= 50f
                };
            }

            if (target.GetComponent<Fabricator>() is { } fab)
            {
                bool busy = VanillaFabricatorAdapter.IsBusy(fab);
                float prog = VanillaFabricatorAdapter.GetProgress(fab);
                Identifier activeId = VanillaFabricatorAdapter.GetActiveTargetIdentifier(fab);
                string activeName = !activeId.IsEmpty && ItemPrefab.Prefabs.TryGet(activeId, out var prefab)
                    ? (prefab.Name?.Value ?? activeId.Value)
                    : string.Empty;
                string statusKey = !fab.HasPower
                    ? "eln.display.machine.nopower"
                    : (busy ? "eln.display.machine.running" : "eln.display.machine.idle");
                return new ElnDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = prog,
                    Detail = string.IsNullOrEmpty(activeName) ? $"{cond:0}%" : activeName,
                    IsHealthy = fab.HasPower && cond >= 50f
                };
            }

            if (target.GetComponent<Deconstructor>() is { } decon)
            {
                string statusKey = !decon.HasPower
                    ? "eln.display.machine.nopower"
                    : (decon.IsActive ? "eln.display.machine.running" : "eln.display.machine.idle");
                return new ElnDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = decon.IsActive ? 0.5f : 0f,
                    Detail = $"{cond:0}%",
                    IsHealthy = decon.HasPower && cond >= 50f
                };
            }

            if (target.GetComponent<Pump>() is { } pump)
            {
                string statusKey = !pump.HasPower
                    ? "eln.display.machine.nopower"
                    : (pump.IsActive ? "eln.display.machine.running" : "eln.display.machine.idle");
                return new ElnDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = Math.Clamp(Math.Abs(pump.FlowPercentage) / 100f, 0f, 1f),
                    Detail = $"{pump.FlowPercentage:0}%",
                    IsHealthy = pump.HasPower && cond >= 50f
                };
            }

            return new ElnDisplayMachineSummary
            {
                EntityId = target.ID,
                Name = name,
                StatusKey = cond < 50f ? "eln.display.machine.damaged" : "eln.display.machine.running",
                Progress = Math.Clamp(cond / 100f, 0f, 1f),
                Detail = $"{cond:0}%",
                IsHealthy = cond >= 50f
            };
        }

        public static ElnDisplayTelemetrySnapshot BuildSnapshotForMasterPanel(Item masterItem)
        {
            var cfg = masterItem.GetComponent<ElnDisplayPanelComponent>()?.CachedConfig ?? new ElnDisplayConfig();
            var grid = ResolveGridForPanel(masterItem);
            var net = ElnServices.Network;
            var storage = ElnServices.Storage;
            var auto = ElnServices.Automation;

            bool online = grid != null && grid.IsOnline;
            var cap = (online && storage != null) ? storage.GetGridCapacity(grid!.GridId) : default;

            var snap = new ElnDisplayTelemetrySnapshot
            {
                MasterPanelId = masterItem.ID,
                GridId = grid?.GridId ?? 0,
                GridOnline = online,
                UsedSlots = cap.UsedSlots,
                TotalSlots = cap.TotalSlots,
                VirtualUsedBytes = cap.UsedBytes,
                VirtualMaxBytes = cap.TotalBytes,
                BandwidthUsed = grid?.BandwidthUsed ?? 0,
                BandwidthMax = grid?.BandwidthMax ?? 0,
                ActiveCraftJobs = (online && auto != null) ? auto.GetActiveJobCount(grid!.GridId) : 0,
                AvgTickMicros = net?.AverageTickMicros ?? 0.0
            };

            int subId = masterItem.Submarine?.ID ?? 0;
            var energySnap = ELN.Power.ElnEnergyPoolService.GetSnapshot(subId);
            snap.EnergyStoredWMin = energySnap.StoredWMin;
            snap.EnergyCapacityWMin = energySnap.CapacityWMin;
            snap.EnergyNetFlowWatts = Math.Abs(energySnap.EmaNetFlowWatts) > 0.5f ? energySnap.EmaNetFlowWatts : energySnap.NetFlowWatts;
            snap.EnergyEtaSeconds = energySnap.EtaSeconds;
            snap.EnergyCellCount = energySnap.MountedEnergyCellCount;
            snap.PowerHubMode = (int)energySnap.Mode;
            snap.EnergyReserveRatio = energySnap.ReserveRatio;
            snap.EnergyChargeLimitRatio = energySnap.ChargeRateLimitRatio;

            var wpSnap = ELN.Power.ElnWirelessPowerGridService.GetSnapshot(subId);
            snap.WirelessDeviceCount = wpSnap.EnrolledCount;
            snap.WirelessDemandWatts = wpSnap.TotalDemandWatts;
            snap.WirelessEma5sWatts = wpSnap.Ema5sDemandWatts;
            snap.WirelessEma30sWatts = wpSnap.Ema30sDemandWatts;
            snap.WirelessProfile = (int)wpSnap.ActiveProfile;
            snap.WirelessShedding = wpSnap.IsShedding;

            Dictionary<Identifier, int>? usableCounts = null;
            Dictionary<Identifier, int>? totalCounts = null;
            var itemRequirements = new Dictionary<string, (bool NeedChart, bool ChartUsableOnly)>(StringComparer.OrdinalIgnoreCase);
            var seenMachines = new HashSet<ushort>();
            bool needsFaults = false;

            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                var w = cfg.Widgets[i];
                if (w.Type == ElnDisplayWidgetType.ItemStock ||
                    w.Type == ElnDisplayWidgetType.StockChart ||
                    (w.Type == ElnDisplayWidgetType.ProgressBar && w.ProgressMode == ElnProgressMode.ItemTarget))
                {
                    string itemId = (w.TargetItemId ?? string.Empty).Trim();
                    if (itemId.Length == 0) { continue; }
                    if (!itemRequirements.TryGetValue(itemId, out var req))
                    {
                        req = (w.Type == ElnDisplayWidgetType.StockChart, w.OnlyCountUsable);
                    }
                    else if (w.Type == ElnDisplayWidgetType.StockChart && !req.NeedChart)
                    {
                        req = (true, w.OnlyCountUsable);
                    }
                    itemRequirements[itemId] = req;
                }
                else if (w.Type == ElnDisplayWidgetType.MachineStatus)
                {
                    if (seenMachines.Add(w.TargetMachineId))
                    {
                        snap.Machines.Add(GetMachineSummary(masterItem.Submarine, w.TargetMachineId));
                    }
                }
                else if (w.Type == ElnDisplayWidgetType.FaultList)
                {
                    needsFaults = true;
                }
            }

            foreach (var kv in itemRequirements)
            {
                string itemId = kv.Key;
                var ident = new Identifier(itemId);
                int usableCount = 0;
                int totalCount = 0;
                if (online && storage != null)
                {
                    usableCounts ??= storage.GetUsableItemCountsByIdentifier(grid!.GridId);
                    totalCounts ??= storage.GetTotalItemCountsByIdentifier(grid!.GridId);
                    usableCounts.TryGetValue(ident, out usableCount);
                    totalCounts.TryGetValue(ident, out totalCount);
                }

                float tpm = 0f;
                List<int> histList;
                if (kv.Value.NeedChart && online)
                {
                    var hist = GetHistory(grid!.GridId, itemId, kv.Value.ChartUsableOnly, out tpm);
                    histList = hist.Count > 0 ? new List<int>(hist) : new List<int>();
                }
                else
                {
                    histList = new List<int>();
                }

                snap.Items.Add(new ElnDisplayItemTelemetry
                {
                    ItemId = itemId,
                    UsableCount = usableCount,
                    TotalCount = totalCount,
                    ThroughputPerMin = tpm,
                    History = histList
                });
            }

            if (needsFaults)
            {
                snap.Faults = ScanSubmarineFaults(masterItem.Submarine, 8);
            }

            return snap;
        }

        public static void Reset()
        {
            SeriesBuffers.Clear();
            FaultCacheBySub.Clear();
            ClientTelemetryCache.Clear();
            _sampleAccum = 0f;
        }
    }
}
