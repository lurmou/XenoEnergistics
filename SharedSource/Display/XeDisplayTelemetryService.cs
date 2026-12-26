using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Network;

namespace XenoEnergistics.Display
{
    /// <summary>
    /// Tracks 30-sample circular item telemetry, machine status summaries, and submarine fault lists
    /// for XE modular wall displays, updating only monitored items and caching scans per submarine.
    /// </summary>
    public static class XeDisplayTelemetryService
    {
        public const int MaxHistorySamples = 30;
        private const float SampleIntervalSeconds = 2.0f;
        private const float FaultScanIntervalSeconds = 1.5f;
        private const double MachineIndexRefreshIntervalSeconds = 15.0;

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
            public List<XeDisplayFaultEntry> Faults = new();
        }

        private readonly struct CachedMachine
        {
            public readonly Item Item;
            public readonly Reactor? Reactor;
            public readonly Pump? Pump;
            public readonly PowerTransfer? Junction;

            public CachedMachine(Item item, Reactor? reactor, Pump? pump, PowerTransfer? junction)
            {
                Item = item;
                Reactor = reactor;
                Pump = pump;
                Junction = junction;
            }
        }

        private sealed class SubMachineIndex
        {
            public double LastScanTime = double.NegativeInfinity;
            public readonly List<CachedMachine> Machines = new();
            public readonly List<Item> Reactors = new();
        }

        private static readonly Dictionary<(ushort GridId, string ItemId, bool UsableOnly), ItemSeriesBuffer> SeriesBuffers = new();
        private static readonly Dictionary<int, FaultCacheEntry> FaultCacheBySub = new();
        private static readonly Dictionary<int, SubMachineIndex> MachineIndexBySub = new();
        private static readonly Dictionary<ushort, XeDisplayTelemetrySnapshot> ClientTelemetryCache = new();
        private static XeDisplayTelemetrySnapshot? _clientHudTelemetryCache;
        private static float _sampleAccum;

        private static SubMachineIndex GetOrBuildMachineIndex(Submarine sub)
        {
            double now = Timing.TotalTime;
            if (!MachineIndexBySub.TryGetValue(sub.ID, out var index))
            {
                index = new SubMachineIndex();
                MachineIndexBySub[sub.ID] = index;
            }

            if ((now - index.LastScanTime) >= MachineIndexRefreshIntervalSeconds)
            {
                index.Machines.Clear();
                index.Reactors.Clear();
                if (Item.ItemList != null)
                {
                    for (int i = 0; i < Item.ItemList.Count; i++)
                    {
                        var item = Item.ItemList[i];
                        if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(item) || item!.ParentInventory != null || item.Submarine != sub)
                        {
                            continue;
                        }

                        var reactor = item.GetComponent<Reactor>();
                        if (reactor != null)
                        {
                            index.Reactors.Add(item);
                        }

                        // XE nodes are tracked in O(1) via XeNodeRegistry and appended separately in ScanSubmarineFaults.
                        if (XeNodeRegistry.IsXeNodeItem(item))
                        {
                            continue;
                        }

                        var pump = item.GetComponent<Pump>();
                        var junction = item.GetComponent<PowerTransfer>();
                        var fabricator = item.GetComponent<Fabricator>();
                        bool isDeconstructor = Barotrauma.Items.Components.XeLinkerComponent.IsVanillaDeconstructor(item);

                        if (reactor == null && pump == null && junction == null && fabricator == null && !isDeconstructor)
                        {
                            continue;
                        }

                        index.Machines.Add(new CachedMachine(item, reactor, pump, junction));
                    }
                }
                index.LastScanTime = now;
            }
            else
            {
                for (int i = index.Machines.Count - 1; i >= 0; i--)
                {
                    var it = index.Machines[i].Item;
                    if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub)
                    {
                        index.Machines.RemoveAt(i);
                    }
                }
                for (int i = index.Reactors.Count - 1; i >= 0; i--)
                {
                    var it = index.Reactors[i];
                    if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub)
                    {
                        index.Reactors.RemoveAt(i);
                    }
                }
            }

            return index;
        }

        public static void OnItemRemoved(Item? item)
        {
            if (item == null || !XeRuntime.IsMainThread || Submarine.Unloading || GameMain.GameSession?.RoundEnding == true || MachineIndexBySub.Count == 0)
            {
                return;
            }

            int subId = item.Submarine?.ID ?? 0;
            if (subId != 0)
            {
                if (MachineIndexBySub.TryGetValue(subId, out var index))
                {
                    RemoveItemFromIndex(index, item);
                }
                return;
            }

            foreach (var kv in MachineIndexBySub)
            {
                RemoveItemFromIndex(kv.Value, item);
            }
        }

        private static void RemoveItemFromIndex(SubMachineIndex index, Item item)
        {
            for (int i = index.Machines.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(index.Machines[i].Item, item) || index.Machines[i].Item.ID == item.ID)
                {
                    index.Machines.RemoveAt(i);
                }
            }
            for (int i = index.Reactors.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(index.Reactors[i], item) || index.Reactors[i].ID == item.ID)
                {
                    index.Reactors.RemoveAt(i);
                }
            }
        }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public static string SerializeTelemetry(XeDisplayTelemetrySnapshot snapshot)
        {
            return JsonSerializer.Serialize(snapshot, JsonOptions);
        }

        public const int MaxTelemetryJsonLength = 64 * 1024;

        public static XeDisplayTelemetrySnapshot? DeserializeTelemetry(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxTelemetryJsonLength) { return null; }
            try
            {
                return JsonSerializer.Deserialize<XeDisplayTelemetrySnapshot>(json, JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public static void ApplyClientTelemetry(XeDisplayTelemetrySnapshot? snapshot)
        {
            if (snapshot == null) { return; }
            if (snapshot.MasterPanelId == 0)
            {
                _clientHudTelemetryCache = snapshot;
                return;
            }
            if (ClientTelemetryCache.Count >= 128 && !ClientTelemetryCache.ContainsKey(snapshot.MasterPanelId))
            {
                ClientTelemetryCache.Clear();
            }
            ClientTelemetryCache[snapshot.MasterPanelId] = snapshot;
        }

        public static XeDisplayTelemetrySnapshot? GetCachedTelemetry(ushort masterPanelId)
        {
            return ClientTelemetryCache.TryGetValue(masterPanelId, out var snap) ? snap : null;
        }

        public static XeDisplayTelemetrySnapshot? GetCachedHudTelemetry() => _clientHudTelemetryCache;

        public static XeGridSnapshot? ResolveGridForSubmarine(Submarine? sub)
        {
            if (sub == null) { return null; }
            var net = XeServices.Network;
            if (net == null) { return null; }
            var allGrids = net.GetAllGrids();
            XeGridSnapshot? fallback = null;
            for (int i = 0; i < allGrids.Count; i++)
            {
                var g = allGrids[i];
                if (g.TeamId != CharacterTeamType.None && sub.TeamID != CharacterTeamType.None && !Character.IsOnFriendlyTeam(sub.TeamID, g.TeamId))
                {
                    continue;
                }
                if (g.ControllerId != 0 && Entity.FindEntityByID(g.ControllerId) is Item ctrl && ctrl.Submarine == sub)
                {
                    if (g.IsOnline) { return g; }
                    fallback ??= g;
                }
            }
            return fallback;
        }

        public static XeDisplayTelemetrySnapshot BuildSnapshotForSubmarine(Submarine? sub, IReadOnlyCollection<string>? watchedItemIds = null)
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            var auto = XeServices.Automation;
            var grid = ResolveGridForSubmarine(sub);

            bool online = grid != null && grid.IsOnline;
            var cap = (online && storage != null) ? storage.GetGridCapacity(grid!.GridId) : default;
            int activeJobs = (online && auto != null) ? auto.GetActiveJobCount(grid!.GridId) : 0;

            var snap = new XeDisplayTelemetrySnapshot
            {
                MasterPanelId = 0,
                GridId = grid?.GridId ?? 0,
                GridOnline = online,
                UsedSlots = cap.UsedSlots,
                TotalSlots = cap.TotalSlots,
                VirtualUsedBytes = cap.UsedBytes,
                VirtualMaxBytes = cap.TotalBytes,
                BandwidthUsed = grid?.BandwidthUsed ?? 0,
                BandwidthMax = grid?.BandwidthMax ?? 0,
                ActiveCraftJobs = activeJobs,
                AvgTickMicros = Math.Round(net?.AverageTickMicros ?? 0.0, 1)
            };

            if (online && auto != null && activeJobs > 0)
            {
                var briefs = auto.GetActiveJobBriefs(grid!.GridId, 5);
                for (int i = 0; i < briefs.Count; i++)
                {
                    snap.CraftSummaries.Add(briefs[i]);
                }
            }

            int subId = sub?.ID ?? 0;
            if (subId != 0)
            {
                var energySnap = XenoEnergistics.Power.XeEnergyPoolService.GetSnapshot(subId);
                snap.EnergyStoredWMin = MathF.Round(energySnap.StoredWMin, 1);
                snap.EnergyCapacityWMin = MathF.Round(energySnap.CapacityWMin, 1);
                snap.EnergyNetFlowWatts = MathF.Round(Math.Abs(energySnap.EmaNetFlowWatts) > 0.5f ? energySnap.EmaNetFlowWatts : energySnap.NetFlowWatts, 1);
                snap.EnergyEtaSeconds = float.IsFinite(energySnap.EtaSeconds) ? MathF.Round(energySnap.EtaSeconds) : 0f;
                snap.EnergyCellCount = energySnap.MountedEnergyCellCount;
                snap.PowerHubMode = (int)energySnap.Mode;
                snap.EnergyReserveRatio = energySnap.ReserveRatio;
                snap.EnergyChargeLimitRatio = energySnap.ChargeRateLimitRatio;

                var wpSnap = XenoEnergistics.Power.XeWirelessPowerGridService.GetSnapshot(subId);
                snap.WirelessDeviceCount = wpSnap.EnrolledCount;
                snap.WirelessDemandWatts = MathF.Round(wpSnap.TotalDemandWatts, 1);
                snap.WirelessEma5sWatts = MathF.Round(wpSnap.Ema5sDemandWatts, 1);
                snap.WirelessEma30sWatts = MathF.Round(wpSnap.Ema30sDemandWatts, 1);
                snap.WirelessProfile = (int)wpSnap.ActiveProfile;
                snap.WirelessShedding = wpSnap.IsShedding;
            }

            if (watchedItemIds != null && watchedItemIds.Count > 0)
            {
                Dictionary<Identifier, int>? usableCounts = (online && storage != null) ? storage.GetUsableItemCountsByIdentifier(grid!.GridId) : null;
                Dictionary<Identifier, int>? totalCounts = (online && storage != null) ? storage.GetTotalItemCountsByIdentifier(grid!.GridId) : null;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string rawId in watchedItemIds)
                {
                    if (string.IsNullOrWhiteSpace(rawId)) { continue; }
                    string id = rawId.Trim();
                    if (!seen.Add(id)) { continue; }
                    var ident = new Identifier(id);
                    int usableCount = 0;
                    int totalCount = 0;
                    usableCounts?.TryGetValue(ident, out usableCount);
                    totalCounts?.TryGetValue(ident, out totalCount);
                    snap.Items.Add(new XeDisplayItemTelemetry
                    {
                        ItemId = id,
                        UsableCount = usableCount,
                        TotalCount = totalCount
                    });
                }
            }

            snap.Faults = ScanSubmarineFaults(sub, 6);
            return snap;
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
            if (!Authority.IsServerAuthority || !XeRuntime.IsActiveGameplayContext()) { return; }

            _sampleAccum += Math.Max(0f, deltaTime);
            if (_sampleAccum < SampleIntervalSeconds)
            {
                return;
            }

            float elapsed = _sampleAccum;
            _sampleAccum = 0f;

            var clusters = XeDisplayClusterManager.GetAllClusters();
            if (clusters.Count == 0) { return; }

            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null || storage == null) { return; }

            var monitored = new HashSet<(ushort GridId, string ItemId, bool UsableOnly)>();
            for (int c = 0; c < clusters.Count; c++)
            {
                var cluster = clusters[c];
                if (Entity.FindEntityByID(cluster.MasterEntityId) is not Item masterItem || masterItem.Removed)
                {
                    continue;
                }
                var comp = masterItem.GetComponent<XeDisplayPanelComponent>();
                if (comp == null) { continue; }
                var grid = ResolveGridForPanel(masterItem);
                if (grid == null || !grid.IsOnline) { continue; }

                var cfg = comp.CachedConfig;
                for (int w = 0; w < cfg.Widgets.Count; w++)
                {
                    var widget = cfg.Widgets[w];
                    if (widget.Type == XeDisplayWidgetType.StockChart && !string.IsNullOrWhiteSpace(widget.TargetItemId))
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

        public static XeGridSnapshot? ResolveGridForPanel(Item panelItem)
        {
            if (panelItem == null || panelItem.Removed) { return null; }
            var net = XeServices.Network;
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

        public static List<XeDisplayFaultEntry> ScanSubmarineFaults(Submarine? sub, int maxEntries = 8)
        {
            if (sub == null || Submarine.Unloading)
            {
                return new List<XeDisplayFaultEntry>();
            }

            double now = Timing.TotalTime;
            if (FaultCacheBySub.TryGetValue(sub.ID, out var cache) && (now - cache.LastScanTime) < FaultScanIntervalSeconds)
            {
                return cache.Faults;
            }

            var faults = new List<XeDisplayFaultEntry>();
            var index = GetOrBuildMachineIndex(sub);

            static void TryAddFault(
                List<XeDisplayFaultEntry> targetList,
                Item item,
                Reactor? reactor,
                Pump? pump,
                PowerTransfer? junction)
            {
                float cond = item.ConditionPercentage;
                string? reasonKey = null;
                bool isCritical = false;

                if (cond < 30f)
                {
                    reasonKey = "xe.display.fault.criticaldamage";
                    isCritical = true;
                }
                else if (reactor != null && reactor.TemperatureCritical)
                {
                    reasonKey = "xe.display.fault.overheat";
                    isCritical = true;
                }
                else if (junction != null && junction.Overload)
                {
                    reasonKey = "xe.display.fault.overload";
                    isCritical = true;
                }
                else if (reactor != null && !reactor.PowerOn)
                {
                    reasonKey = "xe.display.fault.reactoroff";
                    isCritical = true;
                }
                else if (cond < 80f)
                {
                    reasonKey = "xe.display.fault.damaged";
                }
                else if (pump != null && !pump.HasPower && pump.IsActive)
                {
                    reasonKey = "xe.display.fault.nopower";
                }

                if (reasonKey == null) { return; }

                targetList.Add(new XeDisplayFaultEntry
                {
                    EntityId = item.ID,
                    Name = item.Name ?? item.Prefab.Identifier.Value,
                    RoomName = item.CurrentHull?.DisplayName?.Value ?? string.Empty,
                    ReasonKey = reasonKey,
                    ConditionPct = cond,
                    IsCritical = isCritical
                });
            }

            for (int i = 0; i < index.Machines.Count; i++)
            {
                var m = index.Machines[i];
                TryAddFault(faults, m.Item, m.Reactor, m.Pump, m.Junction);
            }

            var xeNodes = XeNodeRegistry.GetNodes();
            for (int i = 0; i < xeNodes.Count; i++)
            {
                var xeItem = xeNodes[i];
                if (xeItem == null || xeItem.Removed || xeItem.ParentInventory != null || xeItem.Submarine != sub)
                {
                    continue;
                }
                TryAddFault(faults, xeItem, reactor: null, pump: null, junction: null);
            }

            var wpFaultSnap = XenoEnergistics.Power.XeWirelessPowerGridService.GetSnapshot(sub.ID);
            if (wpFaultSnap.IsShedding)
            {
                faults.Add(new XeDisplayFaultEntry
                {
                    EntityId = 0,
                    Name = "XE Grid",
                    RoomName = $"{wpFaultSnap.TotalDemandWatts / 1000f:0.0}kW",
                    ReasonKey = "xe.display.fault.powershedding",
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

        public static XeDisplayMachineSummary GetMachineSummary(Submarine? sub, ushort targetMachineId)
        {
            Item? target = targetMachineId != 0 ? Entity.FindEntityByID(targetMachineId) as Item : null;
            if ((target == null || target.Removed) && sub != null)
            {
                var reactors = GetOrBuildMachineIndex(sub).Reactors;
                if (reactors.Count > 0)
                {
                    target = reactors[0];
                }
            }

            if (target == null || target.Removed)
            {
                return new XeDisplayMachineSummary
                {
                    EntityId = targetMachineId,
                    Name = "-",
                    StatusKey = "xe.display.machine.missing",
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
                    ? "xe.display.machine.overheat"
                    : (!reactor.PowerOn ? "xe.display.machine.stopped" : "xe.display.machine.running");
                float outRatio = reactor.MaxPowerOutput > 1f
                    ? Math.Clamp(reactor.TurbineOutput / 100f, 0f, 1f)
                    : 0f;
                return new XeDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = MathF.Round(outRatio, 2),
                    Detail = $"{reactor.Temperature * 100f:0}°C | {reactor.Load:0}/{reactor.MaxPowerOutput:0}kW",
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
                    ? "xe.display.machine.nopower"
                    : (busy ? "xe.display.machine.running" : "xe.display.machine.idle");
                return new XeDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = MathF.Round(prog, 2),
                    Detail = string.IsNullOrEmpty(activeName) ? $"{cond:0}%" : activeName,
                    IsHealthy = fab.HasPower && cond >= 50f
                };
            }

            if (Barotrauma.Items.Components.XeLinkerComponent.IsVanillaDeconstructor(target) &&
                target.GetComponent<Deconstructor>() is { } decon)
            {
                string statusKey = !decon.HasPower
                    ? "xe.display.machine.nopower"
                    : (decon.IsActive ? "xe.display.machine.running" : "xe.display.machine.idle");
                return new XeDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = decon.IsActive ? XeAutomationService.GetDeconstructorProgress(decon) : 0f,
                    Detail = $"{cond:0}%",
                    IsHealthy = decon.HasPower && cond >= 50f
                };
            }

            if (target.GetComponent<Pump>() is { } pump)
            {
                string statusKey = !pump.HasPower
                    ? "xe.display.machine.nopower"
                    : (pump.IsActive ? "xe.display.machine.running" : "xe.display.machine.idle");
                return new XeDisplayMachineSummary
                {
                    EntityId = target.ID,
                    Name = name,
                    StatusKey = statusKey,
                    Progress = MathF.Round(Math.Clamp(Math.Abs(pump.FlowPercentage) / 100f, 0f, 1f), 2),
                    Detail = $"{pump.FlowPercentage:0}%",
                    IsHealthy = pump.HasPower && cond >= 50f
                };
            }

            return new XeDisplayMachineSummary
            {
                EntityId = target.ID,
                Name = name,
                StatusKey = cond < 50f ? "xe.display.machine.damaged" : "xe.display.machine.running",
                Progress = MathF.Round(Math.Clamp(cond / 100f, 0f, 1f), 2),
                Detail = $"{cond:0}%",
                IsHealthy = cond >= 50f
            };
        }

        public static XeDisplayTelemetrySnapshot BuildSnapshotForMasterPanel(Item masterItem)
        {
            var cfg = masterItem.GetComponent<XeDisplayPanelComponent>()?.CachedConfig ?? new XeDisplayConfig();
            var grid = ResolveGridForPanel(masterItem);
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            var auto = XeServices.Automation;

            bool online = grid != null && grid.IsOnline;
            var cap = (online && storage != null) ? storage.GetGridCapacity(grid!.GridId) : default;

            var snap = new XeDisplayTelemetrySnapshot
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
                AvgTickMicros = Math.Round(net?.AverageTickMicros ?? 0.0, 1)
            };

            int subId = masterItem.Submarine?.ID ?? 0;
            var energySnap = XenoEnergistics.Power.XeEnergyPoolService.GetSnapshot(subId);
            snap.EnergyStoredWMin = MathF.Round(energySnap.StoredWMin, 1);
            snap.EnergyCapacityWMin = MathF.Round(energySnap.CapacityWMin, 1);
            snap.EnergyNetFlowWatts = MathF.Round(Math.Abs(energySnap.EmaNetFlowWatts) > 0.5f ? energySnap.EmaNetFlowWatts : energySnap.NetFlowWatts, 1);
            snap.EnergyEtaSeconds = float.IsFinite(energySnap.EtaSeconds) ? MathF.Round(energySnap.EtaSeconds) : 0f;
            snap.EnergyCellCount = energySnap.MountedEnergyCellCount;
            snap.PowerHubMode = (int)energySnap.Mode;
            snap.EnergyReserveRatio = energySnap.ReserveRatio;
            snap.EnergyChargeLimitRatio = energySnap.ChargeRateLimitRatio;

            var wpSnap = XenoEnergistics.Power.XeWirelessPowerGridService.GetSnapshot(subId);
            snap.WirelessDeviceCount = wpSnap.EnrolledCount;
            snap.WirelessDemandWatts = MathF.Round(wpSnap.TotalDemandWatts, 1);
            snap.WirelessEma5sWatts = MathF.Round(wpSnap.Ema5sDemandWatts, 1);
            snap.WirelessEma30sWatts = MathF.Round(wpSnap.Ema30sDemandWatts, 1);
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
                if (w.Type == XeDisplayWidgetType.ItemStock ||
                    w.Type == XeDisplayWidgetType.StockChart ||
                    (w.Type == XeDisplayWidgetType.ProgressBar && w.ProgressMode == XeProgressMode.ItemTarget))
                {
                    string itemId = (w.TargetItemId ?? string.Empty).Trim();
                    if (itemId.Length == 0) { continue; }
                    if (!itemRequirements.TryGetValue(itemId, out var req))
                    {
                        req = (w.Type == XeDisplayWidgetType.StockChart, w.OnlyCountUsable);
                    }
                    else if (w.Type == XeDisplayWidgetType.StockChart && !req.NeedChart)
                    {
                        req = (true, w.OnlyCountUsable);
                    }
                    itemRequirements[itemId] = req;
                }
                else if (w.Type == XeDisplayWidgetType.MachineStatus)
                {
                    if (seenMachines.Add(w.TargetMachineId))
                    {
                        snap.Machines.Add(GetMachineSummary(masterItem.Submarine, w.TargetMachineId));
                    }
                }
                else if (w.Type == XeDisplayWidgetType.FaultList)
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

                snap.Items.Add(new XeDisplayItemTelemetry
                {
                    ItemId = itemId,
                    UsableCount = usableCount,
                    TotalCount = totalCount,
                    ThroughputPerMin = MathF.Round(tpm, 1),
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
            MachineIndexBySub.Clear();
            ClientTelemetryCache.Clear();
            _clientHudTelemetryCache = null;
            _sampleAccum = 0f;
        }
    }
}
