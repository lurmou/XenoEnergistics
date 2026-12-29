using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using HarmonyLib;

namespace XenoEnergistics.Power
{
    public enum XePowerPriorityTier : byte
    {
        Critical = 0,
        Standard = 1,
        Low = 2
    }

    public enum XePowerGridProfile : byte
    {
        Normal = 0,
        SilentRunning = 1,
        Combat = 2,
        EmergencyBattery = 3
    }

    public enum XeWirelessPowerAction : byte
    {
        ToggleDevice = 0,
        EnrollRoom = 1,
        EnrollSubmarine = 2,
        UnenrollAll = 3,
        CycleTier = 4,
        UnenrollDevice = 5,
        SetProfile = 6,
        EnrollDevice = 7
    }

    public sealed class XeWirelessPowerEntry
    {
        public ushort EntityId { get; set; }
        public XePowerPriorityTier Tier { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PrefabId { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SubName { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? LocalX { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? LocalY { get; set; }
    }

    public readonly struct XeSubPowerGridSnapshot
    {
        public int SubmarineId { get; init; }
        public int EnrolledCount { get; init; }
        public int UnwiredEnrolledCount { get; init; }
        public float TotalDemandWatts { get; init; }
        public float Tier0DemandWatts { get; init; }
        public float Tier1DemandWatts { get; init; }
        public float Tier2DemandWatts { get; init; }
        public float Tier0Voltage { get; init; }
        public float Tier1Voltage { get; init; }
        public float Tier2Voltage { get; init; }
        public bool IsShedding { get; init; }
        public XePowerGridProfile ActiveProfile { get; init; }
        public float Ema5sDemandWatts { get; init; }
        public float Ema30sDemandWatts { get; init; }
        public float WirelessCapacityWatts { get; init; }
        public float UnwiredXeWatts { get; init; }
        public float AppliedChargeWatts { get; init; }
        public float AppliedDischargeWatts { get; init; }
        public bool HasSyncedHubDispatch { get; init; }
    }

    /// <summary>
    /// Stage D1: Zero-override XE Wireless Ship Power Distribution & Priority Load-Shedding.
    /// Allows players to enroll vanilla ship Powered consumers (engines, pumps, fabricators, lights, supercapacitors)
    /// into XE wireless distribution via XeLinker / Network Manager, shedding Low -> Standard -> Critical on deficit
    /// and persisting enrollments per submarine controller across rounds/saves.
    /// </summary>
    public static class XeWirelessPowerGridService
    {
        private static readonly Identifier DontTakeTag = XeTags.DontTakeItems;
        private static readonly Identifier HiddenTag = XeTags.Hidden;
        private static readonly Identifier SupercapacitorTag = new("supercapacitor");
        private static readonly Identifier OxygenGeneratorComp = new("OxygenGenerator");
        private static readonly Identifier SonarComp = new("Sonar");
        private static readonly Identifier MiniMapComp = new("MiniMap");
        private static readonly Identifier MedicalFabricatorComp = new("MedicalFabricator");
        private static readonly Identifier ResearchStationComp = new("ResearchStation");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        private sealed class CachedConsumer
        {
            public ushort EntityId;
            public Item Item = null!;
            public int SubmarineId;
            public XePowerPriorityTier BaseTier;
            public bool IsCombatPriority;
            public bool IsCoupledHubBattery;
            public Powered[] PoweredComps = Array.Empty<Powered>();
            public Connection?[] PowerInConns = Array.Empty<Connection?>();
        }

        private sealed class SubDemandAcc
        {
            public int Enrolled;
            public int Unwired;
            public float T0;
            public float T1;
            public float T2;

            public void Reset()
            {
                Enrolled = 0;
                Unwired = 0;
                T0 = 0f;
                T1 = 0f;
                T2 = 0f;
            }
        }

        private const float CachePeriodicRefreshSeconds = 15.0f;

        private static AccessTools.FieldRef<Powered, Connection>? _powerInRef;
        private static bool _powerInRefResolved;

        private static readonly Dictionary<ushort, XePowerPriorityTier> EnrolledDevices = new();
        private static readonly Dictionary<int, XePowerGridProfile> ProfilesBySub = new();
        private static readonly Dictionary<int, XeSubPowerGridSnapshot> SnapshotsBySub = new();
        private static readonly Dictionary<int, (float Ema5s, float Ema30s, bool Seeded)> EmaBySub = new();
        private static readonly Dictionary<int, (float V0, float V1, float V2, bool Shed, byte Profile, float Ema5s, float SyncAccum, float XeW, float ChgW, float DisW, float TotW)> LastSyncedBySub = new();
        private static readonly List<CachedConsumer> CachedConsumers = new();
        private static readonly Dictionary<int, SubDemandAcc> DemandBySubBuffer = new();
        private static readonly List<int> ActiveSubIdsBuffer = new();
        private static readonly List<ushort> PruneBuffer = new();
        private static readonly List<XeControllerComponent> SubHubsBuffer = new();
        private static readonly List<Powered> TempPoweredList = new();
        private static readonly List<Connection?> TempConnList = new();
        private static readonly Dictionary<int, bool> LastSubHasWiredHub = new();
        private static bool _rebuildingGridsForUnplug;
        private static readonly HashSet<int> HydratedSubIds = new();
        private static bool _cacheDirty = true;
        private static float _cacheRefreshAccum;

        public static event Action<int, bool>? OnPowerGridStateSynced;

        public static float UpdateEma(float current, float sample, float deltaTimeSeconds, float tauSeconds, bool seeded) =>
            XeMath.UpdateEma(current, sample, deltaTimeSeconds, tauSeconds, seeded);

        public static XePowerPriorityTier ResolveEffectiveTier(
            XePowerPriorityTier baseTier,
            bool isCombatPriority,
            XePowerGridProfile profile)
        {
            if (profile == XePowerGridProfile.Combat && isCombatPriority)
            {
                return XePowerPriorityTier.Critical;
            }
            return baseTier;
        }

        public static (float V0, float V1, float V2, bool IsShedding) AllocateTierVoltages(
            float availableWatts,
            float hubBaseVoltage,
            float tier0Watts,
            float tier1Watts,
            float tier2Watts,
            XePowerGridProfile profile = XePowerGridProfile.Normal)
        {
            bool allowT1 = profile != XePowerGridProfile.EmergencyBattery;
            bool allowT2 = profile == XePowerGridProfile.Normal;

            float t0 = Math.Max(0f, tier0Watts);
            float t1 = allowT1 ? Math.Max(0f, tier1Watts) : 0f;
            float t2 = allowT2 ? Math.Max(0f, tier2Watts) : 0f;
            float allowedTotal = t0 + t1 + t2;

            if (hubBaseVoltage <= 0.01f)
            {
                return (0f, 0f, 0f, allowedTotal > 0.1f);
            }

            float regV = Math.Clamp(hubBaseVoltage, 0f, 1.05f);
            float v1Cap = allowT1 ? regV : 0f;
            float v2Cap = allowT2 ? regV : 0f;

            if (allowedTotal <= 0.1f || availableWatts >= allowedTotal - 0.5f)
            {
                return (regV, v1Cap, v2Cap, false);
            }

            float rem = Math.Max(0f, availableWatts);
            float v0 = t0 <= 0.1f ? regV : Math.Clamp(rem / t0, 0f, regV);
            rem = Math.Max(0f, rem - t0);

            float v1 = !allowT1 ? 0f : (t1 <= 0.1f ? (rem > 0.1f ? regV : 0f) : Math.Clamp(rem / t1, 0f, regV));
            rem = Math.Max(0f, rem - t1);

            float v2 = !allowT2 ? 0f : (t2 <= 0.1f ? (rem > 0.1f ? regV : 0f) : Math.Clamp(rem / t2, 0f, regV));

            return (v0, v1, v2, true);
        }

        public static string SerializeEntries(IReadOnlyList<XeWirelessPowerEntry> entries)
        {
            return JsonSerializer.Serialize(entries, JsonOptions);
        }

        public const int MaxSerializedLength = 32 * 1024;

        public static string RemapSerializedEntries(string? json, Func<int, ushort> remapId)
        {
            if (string.IsNullOrWhiteSpace(json) || remapId == null)
            {
                return string.Empty;
            }
            if (!TryDeserializeEntries(json, out var parsed))
            {
                // Preserve corrupt or oversized raw blob read-only rather than wiping on save
                return json;
            }
            if (parsed.Count == 0)
            {
                return string.Empty;
            }
            var seen = new HashSet<ushort>();
            var remapped = new List<XeWirelessPowerEntry>(parsed.Count);
            for (int i = 0; i < parsed.Count; i++)
            {
                var e = parsed[i];
                if (e == null || !Enum.IsDefined(typeof(XePowerPriorityTier), e.Tier))
                {
                    continue;
                }
                ushort mapped = e.EntityId != 0 ? remapId(e.EntityId) : (ushort)0;
                if (mapped != 0 && seen.Add(mapped))
                {
                    remapped.Add(new XeWirelessPowerEntry
                    {
                        EntityId = mapped,
                        Tier = e.Tier,
                        PrefabId = string.IsNullOrWhiteSpace(e.PrefabId) ? null : e.PrefabId.Trim(),
                        SubName = string.IsNullOrWhiteSpace(e.SubName) ? null : e.SubName.Trim(),
                        LocalX = e.LocalX.HasValue && float.IsFinite(e.LocalX.Value) ? e.LocalX : null,
                        LocalY = e.LocalY.HasValue && float.IsFinite(e.LocalY.Value) ? e.LocalY : null
                    });
                }
                else if (mapped == 0 && !string.IsNullOrWhiteSpace(e.PrefabId))
                {
                    remapped.Add(new XeWirelessPowerEntry
                    {
                        EntityId = 0,
                        Tier = e.Tier,
                        PrefabId = e.PrefabId.Trim(),
                        SubName = string.IsNullOrWhiteSpace(e.SubName) ? null : e.SubName.Trim(),
                        LocalX = e.LocalX.HasValue && float.IsFinite(e.LocalX.Value) ? e.LocalX : null,
                        LocalY = e.LocalY.HasValue && float.IsFinite(e.LocalY.Value) ? e.LocalY : null
                    });
                }
            }
            return remapped.Count == 0 ? string.Empty : SerializeEntries(remapped);
        }

        public static bool TryDeserializeEntries(string? json, out List<XeWirelessPowerEntry> entries)
        {
            return XePersistentJson.TryDeserializeArray(
                json,
                MaxSerializedLength,
                out entries,
                validateAndNormalize: e =>
                {
                    if (!Enum.IsDefined(typeof(XePowerPriorityTier), e.Tier)) { return false; }
                    if (e.LocalX.HasValue && !float.IsFinite(e.LocalX.Value)) { e.LocalX = null; }
                    if (e.LocalY.HasValue && !float.IsFinite(e.LocalY.Value)) { e.LocalY = null; }
                    return e.EntityId != 0 || !string.IsNullOrWhiteSpace(e.PrefabId);
                },
                options: JsonOptions);
        }

        public static List<XeWirelessPowerEntry> DeserializeEntries(string? json)
        {
            TryDeserializeEntries(json, out var result);
            return result;
        }

        internal static Connection? GetPowerIn(Powered p)
        {
            if (!_powerInRefResolved)
            {
                _powerInRefResolved = true;
                try
                {
                    _powerInRef = AccessTools.FieldRefAccess<Powered, Connection>("powerIn");
                }
                catch
                {
                    _powerInRef = null;
                }
            }
            return _powerInRef != null ? _powerInRef(p) : null;
        }

        public static bool IsSupercapacitorIdentity(string? prefabId, bool hasSupercapacitorTag)
        {
            if (hasSupercapacitorTag)
            {
                return true;
            }
            return !string.IsNullOrEmpty(prefabId) &&
                   prefabId.IndexOf("supercapacitor", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsEligiblePowerContainer(bool isSupercapacitor) => isSupercapacitor;

        private static bool IsGridBatteryItem(Item? item)
        {
            if (item == null || item.GetComponent<PowerContainer>() == null)
            {
                return false;
            }
            bool isSupercap = IsSupercapacitorIdentity(item.Prefab?.Identifier.Value, item.HasTag(SupercapacitorTag));
            return !IsEligiblePowerContainer(isSupercap);
        }

        public static bool IsEligibleConsumer(Item? item)
        {
            if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(item) || item!.ParentInventory != null || item.Submarine == null)
            {
                return false;
            }
            if (item.HasTag(HiddenTag))
            {
                return false;
            }
            if (XeNodeRegistry.IsXeNodeItem(item))
            {
                return false;
            }
            if (item.GetComponent<Reactor>() != null ||
                item.GetComponent<PowerTransfer>() != null ||
                item.GetComponent<Turret>() != null)
            {
                return false;
            }
            if (IsGridBatteryItem(item))
            {
                return false;
            }

            foreach (var comp in item.Components)
            {
                if (comp is Powered p && comp is not Reactor && comp is not PowerTransfer)
                {
                    var powerIn = GetPowerIn(p);
                    if (powerIn == null || powerIn.IsOutput)
                    {
                        continue;
                    }

                    bool hasRealLoadOrStorage =
                        p.PowerConsumption > 0.01f ||
                        p.MinVoltage > 0.01f ||
                        p is PowerContainer ||
                        p is Engine ||
                        p is Pump ||
                        p is Steering ||
                        p is Fabricator ||
                        p is Deconstructor;

                    if (hasRealLoadOrStorage)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static XePowerPriorityTier ClassifyDefaultTier(Item item)
        {
            if (item.GetComponent<Engine>() != null ||
                item.GetComponent<Pump>() != null ||
                item.GetComponentByName(OxygenGeneratorComp) != null ||
                item.GetComponent<Steering>() != null ||
                item.GetComponentByName(SonarComp) != null ||
                item.GetComponentByName(MiniMapComp) != null ||
                item.GetComponent<PowerContainer>() != null ||
                item.GetComponent<DockingPort>() != null)
            {
                return XePowerPriorityTier.Critical;
            }

            bool hasLight = item.GetComponent<LightComponent>() != null;
            bool isIndustrial = item.GetComponent<Fabricator>() != null ||
                                item.GetComponent<Deconstructor>() != null ||
                                item.GetComponentByName(MedicalFabricatorComp) != null ||
                                item.GetComponentByName(ResearchStationComp) != null;

            if (hasLight && !isIndustrial)
            {
                return XePowerPriorityTier.Low;
            }

            return XePowerPriorityTier.Standard;
        }

        private static bool HasAnyControllerOnSub(int subId)
        {
            if (subId == 0) { return false; }
            var controllers = XeNodeRegistry.GetControllers();
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                if (c != null && !c.Removed && c.ParentInventory == null && c.Submarine?.ID == subId &&
                    c.GetComponent<XeControllerComponent>() is { } comp &&
                    comp.IsHealthy &&
                    comp.IsWirelessPowerUnlocked)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool HasWiredPowerInputLink(XeControllerComponent? comp)
        {
            if (comp == null || !comp.IsHealthy || !comp.HasWiredPowerInput)
            {
                return false;
            }

            var conn = comp.PowerInConn;
            return conn != null && (conn.Grid != null || (conn.Recipients != null && conn.Recipients.Count > 0));
        }

        public static bool HasAnyWiredPowerInputControllerOnSub(int subId)
        {
            if (subId == 0) { return false; }
            var controllers = XeNodeRegistry.GetControllers();
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                if (c != null && !c.Removed && c.ParentInventory == null && c.Submarine?.ID == subId &&
                    c.GetComponent<XeControllerComponent>() is { } comp &&
                    comp.IsWirelessPowerUnlocked &&
                    HasWiredPowerInputLink(comp))
                {
                    return true;
                }
            }
            return false;
        }

        public static int CountWiredPowerInputControllersOnSub(int subId) =>
            CountActiveWiredControllersOnGrid(subId, null);

        public static int CountActiveWiredControllersOnGrid(int subId, GridInfo? targetGrid)
        {
            if (subId == 0) { return 0; }
            int count = 0;
            var controllers = XeNodeRegistry.GetControllers();
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                if (c != null && !c.Removed && c.ParentInventory == null && c.Submarine?.ID == subId &&
                    c.GetComponent<XeControllerComponent>() is { } comp &&
                    HasWiredPowerInputLink(comp) &&
                    (targetGrid == null || comp.PowerInConn?.Grid?.ID == targetGrid.ID))
                {
                    count++;
                }
            }
            return count;
        }

        private static readonly HashSet<int> HubGridIdsBuffer = new();
        private static readonly HashSet<int> ReachVisitedGridIds = new();

        /// <summary>
        /// Checks whether a live consumer GridInfo shares a grid (or traces upstream through PowerTransfer relays)
        /// with any healthy wireless-power-unlocked XE controller's power GridInfo on the same submarine.
        /// Prevents ripping live load off a Reactor grid when the XE controller is wired to an isolated/dead/self-looped sub-grid.
        /// </summary>
        private static bool IsGridReachableFromAnyWiredHub(GridInfo? consumerGrid, int subId)
        {
            if (consumerGrid == null || consumerGrid.Power <= 10f)
            {
                return true;
            }

            HubGridIdsBuffer.Clear();
            var controllers = XeNodeRegistry.GetControllers();
            for (int i = 0; i < controllers.Count; i++)
            {
                var c = controllers[i];
                if (c != null && !c.Removed && c.ParentInventory == null && c.Submarine?.ID == subId &&
                    c.GetComponent<XeControllerComponent>() is { } comp &&
                    comp.IsWirelessPowerUnlocked &&
                    HasWiredPowerInputLink(comp) &&
                    comp.PowerInConn?.Grid != null)
                {
                    HubGridIdsBuffer.Add(comp.PowerInConn.Grid.ID);
                }
            }

            if (HubGridIdsBuffer.Count == 0)
            {
                return false;
            }

            ReachVisitedGridIds.Clear();
            return IsGridReachableUpstreamRecursive(consumerGrid, 0);
        }

        private static bool IsGridReachableUpstreamRecursive(GridInfo grid, int depth)
        {
            if (grid == null || !ReachVisitedGridIds.Add(grid.ID))
            {
                return false;
            }
            if (HubGridIdsBuffer.Contains(grid.ID))
            {
                return true;
            }
            if (depth >= 6 || grid.Connections == null)
            {
                return false;
            }

            for (int i = 0; i < grid.Connections.Count; i++)
            {
                var conn = grid.Connections[i];
                if (conn == null || !conn.IsPower || !conn.IsOutput || conn.Item == null || conn.Item.Removed)
                {
                    continue;
                }
                for (int c = 0; c < conn.Item.Components.Count; c++)
                {
                    if (conn.Item.Components[c] is PowerTransfer pt)
                    {
                        var upGrid = GetPowerIn(pt)?.Grid;
                        if (upGrid != null && !ReferenceEquals(upGrid, grid) && IsGridReachableUpstreamRecursive(upGrid, depth + 1))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool IsItemConnectedToAnyWiredHub(Item? item, int subId)
        {
            if (item == null || item.Removed) { return true; }
            for (int i = 0; i < item.Components.Count; i++)
            {
                if (item.Components[i] is Powered p && p is not Reactor && p is not PowerTransfer)
                {
                    var conn = GetPowerIn(p);
                    if (conn?.Grid != null && conn.Grid.Power > 10f && !IsGridReachableFromAnyWiredHub(conn.Grid, subId))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool HasLiveWiredGridPower(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            for (int i = 0; i < item.Components.Count; i++)
            {
                if (item.Components[i] is Powered p && p is not Reactor && p is not PowerTransfer)
                {
                    var conn = GetPowerIn(p);
                    if (conn?.Grid != null && conn.Grid.Power > 10f)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static bool ShouldIsolatePowerIn(Connection? conn)
        {
            if (conn == null || !conn.IsPower || conn.IsOutput || EnrolledDevices.Count == 0)
            {
                return false;
            }
            var item = conn.Item;
            if (item == null || item.Removed || item.ParentInventory != null || item.Submarine == null)
            {
                return false;
            }
            if (!EnrolledDevices.ContainsKey(item.ID))
            {
                return false;
            }
            if (item.GetComponent<PowerContainer>() != null)
            {
                if (IsGridBatteryItem(item) || IsCoupledToAnySubHub(item) || IsPowerContainerFeedingAnySubHub(item))
                {
                    return false;
                }
            }
            int subId = item.Submarine.ID;
            if (!HasAnyWiredPowerInputControllerOnSub(subId))
            {
                return false;
            }
            if (conn.Grid != null && conn.Grid.Power > 10f && !IsGridReachableFromAnyWiredHub(conn.Grid, subId))
            {
                return false;
            }
            return true;
        }

        private static bool _topologySyncPending;
        private static readonly HashSet<int> _pendingSyncSubIds = new();

        private static void SyncSubmarineWirelessLoadImmediate(int subId)
        {
            if (subId == 0) { return; }
            ApplyShipWirelessLoadToSubmarineHubs(subId, ComputeSubmarineUnwiredDemandWatts(subId, out _), trustSyncedSource: false);
        }

        public static void SyncClientHubWirelessLoad(int subId, float syncedTotalDemandWatts, float unwiredXeW = -1f, float chgW = -1f, float disW = -1f)
        {
            if (subId == 0 || !Authority.IsClientOnly) { return; }
            XeNodeRegistry.EnsureSeeded();
            ApplyShipWirelessLoadToSubmarineHubs(subId, Math.Max(0f, syncedTotalDemandWatts), true, unwiredXeW, chgW, disW);
        }

        private static void ApplyShipWirelessLoadToSubmarineHubs(int subId, float shipWirelessWatts, bool trustSyncedSource, float unwiredXeW = -1f, float chgW = -1f, float disW = -1f)
        {
            var hubs = XeNodeRegistry.GetControllers();
            int wiredShipCount = 0;
            int fallbackShipCount = 0;
            bool hasSubEnergyPool = XeEnergyPoolService.GetSnapshot(subId).StoredWMin > 0.05f;
            SubHubsBuffer.Clear();
            for (int i = 0; i < hubs.Count; i++)
            {
                var hItem = hubs[i];
                if (hItem == null || hItem.Removed || hItem.ParentInventory != null || hItem.Submarine?.ID != subId) { continue; }
                var h = hItem.GetComponent<XeControllerComponent>();
                if (h == null || !h.IsHealthy) { continue; }
                h.EnsureModulesFresh();
                SubHubsBuffer.Add(h);
                if (!trustSyncedSource && !h.IsWirelessPowerUnlocked) { continue; }
                if (HasWiredPowerInputLink(h)) { wiredShipCount++; }
                else if (trustSyncedSource || h.ResolveCoupledPowerContainer() != null || hasSubEnergyPool) { fallbackShipCount++; }
            }
            bool preferWired = wiredShipCount > 0;
            int activeDivider = Math.Max(1, preferWired ? wiredShipCount : fallbackShipCount);
            for (int i = 0; i < SubHubsBuffer.Count; i++)
            {
                var h = SubHubsBuffer[i];
                bool wired = !preferWired || HasWiredPowerInputLink(h);
                h.SyncWirelessLoadImmediate(wired ? shipWirelessWatts : 0f, activeDivider, trustSyncedSource, wired ? unwiredXeW : -1f, wired ? chgW : 0f, wired ? disW : 0f);
            }
        }

        public static void StripIsolatedOrphanGrids()
        {
            bool changed = _topologySyncPending;
            _topologySyncPending = false;
            if (EnrolledDevices.Count == 0)
            {
                if (changed)
                {
                    foreach (int sid in _pendingSyncSubIds)
                    {
                        if (Authority.IsServerAuthority) { SyncSubmarineWirelessLoadImmediate(sid); }
                        else if (Authority.IsClientOnly) { SyncClientHubWirelessLoad(sid, 0f); }
                    }
                    _pendingSyncSubIds.Clear();
                }
                return;
            }
            if (_cacheDirty)
            {
                EnsureConsumerCacheFresh(0f);
            }

            // Frame-0 hot-unplug protection: if a player yanks the host terminal's single power wire live
            // under Reactor load, immediately reconnect physically wired enrolled consumers back to their
            // Junction Boxes BEFORE Powered.UpdatePower computes voltage (eliminates 18V load-drop spikes!).
            if (!_rebuildingGridsForUnplug && CachedConsumers.Count > 0)
            {
                bool anyLostWiredHub = false;
                for (int i = 0; i < CachedConsumers.Count; i++)
                {
                    int sid = CachedConsumers[i].SubmarineId;
                    if (sid == 0) { continue; }
                    bool hasWiredNow = HasAnyWiredPowerInputControllerOnSub(sid);
                    bool hadWiredBefore = LastSubHasWiredHub.TryGetValue(sid, out bool prev) && prev;
                    LastSubHasWiredHub[sid] = hasWiredNow;
                    if (hadWiredBefore && !hasWiredNow)
                    {
                        MarkSubmarineEnrolledConnectionsDirty(sid);
                        anyLostWiredHub = true;
                    }
                }
                if (anyLostWiredHub)
                {
                    _rebuildingGridsForUnplug = true;
                    try
                    {
                        Powered.UpdateGrids(useCache: true);
                    }
                    finally
                    {
                        _rebuildingGridsForUnplug = false;
                    }
                    return;
                }
            }

            for (int i = 0; i < CachedConsumers.Count; i++)
            {
                var c = CachedConsumers[i];
                for (int j = 0; j < c.PowerInConns.Length; j++)
                {
                    var conn = c.PowerInConns[j];
                    if (conn != null && conn.Grid != null && ShouldIsolatePowerIn(conn))
                    {
                        var grid = conn.Grid;
                        if (grid.Connections.Count <= 1)
                        {
                            Powered.Grids.Remove(grid.ID);
                        }
                        else
                        {
                            grid.RemoveConnection(conn);
                        }
                        conn.Grid = null;
                        changed = true;
                        if (c.SubmarineId != 0)
                        {
                            _pendingSyncSubIds.Add(c.SubmarineId);
                        }
                    }
                }
            }

            // Immediately sync hub WirelessLoadWatts BEFORE Powered.UpdatePower reads GetCurrentPowerConsumption
            // (without evaluating unsolved GridInfo.Voltage == 0f!). Eliminates 1-frame 4V+ spikes on EnrollSubmarine.
            if (changed)
            {
                foreach (int sid in _pendingSyncSubIds)
                {
                    if (Authority.IsServerAuthority) { SyncSubmarineWirelessLoadImmediate(sid); }
                    else if (Authority.IsClientOnly)
                    {
                        var sSnap = GetSnapshot(sid);
                        SyncClientHubWirelessLoad(sid, sSnap.TotalDemandWatts, sSnap.HasSyncedHubDispatch ? sSnap.UnwiredXeWatts : -1f, sSnap.HasSyncedHubDispatch ? sSnap.AppliedChargeWatts : -1f, sSnap.HasSyncedHubDispatch ? sSnap.AppliedDischargeWatts : -1f);
                    }
                }
                _pendingSyncSubIds.Clear();
            }
        }

        public static void MarkItemPowerConnectionsDirty(Item? item)
        {
            if (item == null || item.Removed) { return; }
            foreach (var comp in item.Components)
            {
                if (comp is Powered p && comp is not Reactor && comp is not PowerTransfer)
                {
                    var conn = GetPowerIn(p);
                    if (conn != null)
                    {
                        Powered.ChangedConnections.Add(conn);
                        var recipients = conn.Recipients;
                        for (int i = 0; i < recipients.Count; i++)
                        {
                            if (recipients[i] != null)
                            {
                                Powered.ChangedConnections.Add(recipients[i]);
                            }
                        }
                    }
                }
            }
        }

        public static void MarkSubmarineEnrolledConnectionsDirty(int subId)
        {
            if (subId == 0 || EnrolledDevices.Count == 0) { return; }
            _cacheDirty = true;
            _topologySyncPending = true;
            _pendingSyncSubIds.Add(subId);
            foreach (var kv in EnrolledDevices)
            {
                if (Entity.FindEntityByID(kv.Key) is Item item && !item.Removed && item.Submarine?.ID == subId)
                {
                    MarkItemPowerConnectionsDirty(item);
                }
            }
        }

        public static bool IsEnrolled(ushort entityId, out XePowerPriorityTier tier)
        {
            return EnrolledDevices.TryGetValue(entityId, out tier);
        }

        public static List<XeWirelessPowerEntry> GetEnrolledForSubmarine(int submarineId)
        {
            var result = new List<XeWirelessPowerEntry>();
            if (submarineId == 0) { return result; }
            foreach (var kv in EnrolledDevices)
            {
                if (Entity.FindEntityByID(kv.Key) is Item it && !it.Removed && it.Submarine?.ID == submarineId)
                {
                    result.Add(new XeWirelessPowerEntry
                    {
                        EntityId = kv.Key,
                        Tier = kv.Value,
                        PrefabId = it.Prefab?.Identifier.Value,
                        SubName = it.Submarine?.Info?.Name,
                        LocalX = it.Position.X,
                        LocalY = it.Position.Y
                    });
                }
            }
            result.Sort(static (a, b) =>
            {
                int tierCmp = a.Tier.CompareTo(b.Tier);
                return tierCmp != 0 ? tierCmp : a.EntityId.CompareTo(b.EntityId);
            });
            return result;
        }

        public static XePowerGridProfile GetProfile(int submarineId)
        {
            if (submarineId == 0) { return XePowerGridProfile.Normal; }
            return ProfilesBySub.TryGetValue(submarineId, out var profile) ? profile : XePowerGridProfile.Normal;
        }

        public static XeSubPowerGridSnapshot GetSnapshot(int submarineId)
        {
            if (submarineId == 0) { return default; }
            if (SnapshotsBySub.TryGetValue(submarineId, out var snap))
            {
                return snap;
            }
            return new XeSubPowerGridSnapshot
            {
                SubmarineId = submarineId,
                ActiveProfile = GetProfile(submarineId)
            };
        }

        public static bool HasUnwiredSupply(Item? item)
        {
            if (item == null || item.Removed || !EnrolledDevices.ContainsKey(item.ID))
            {
                return false;
            }
            foreach (var comp in item.Components)
            {
                if (comp is Powered p && comp is not Reactor && comp is not PowerTransfer)
                {
                    var conn = GetPowerIn(p);
                    if (conn == null || conn.Grid == null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static float GetItemInstantWatts(Item? item)
        {
            if (item == null || item.Removed) { return 0f; }
            float sum = 0f;
            foreach (var comp in item.Components)
            {
                if (comp is Powered p && comp is not Reactor && comp is not PowerTransfer)
                {
                    var conn = GetPowerIn(p);
                    if (conn == null || conn.Grid == null)
                    {
                        sum += Math.Max(0f, p.CurrPowerConsumption);
                    }
                }
            }
            return sum;
        }

        private static void EnsureConsumerCacheFresh(float deltaTime)
        {
            _cacheRefreshAccum += Math.Max(0f, deltaTime);
            if (!_cacheDirty && _cacheRefreshAccum < CachePeriodicRefreshSeconds)
            {
                return;
            }

            _cacheDirty = false;
            _cacheRefreshAccum = 0f;
            CachedConsumers.Clear();
            PruneBuffer.Clear();
            bool allowPrune = !XeRuntime.IsItemRemovalBlocked();

            foreach (var kv in EnrolledDevices)
            {
                var found = Entity.FindEntityByID(kv.Key) as Item;
                if (found == null)
                {
                    // Transient miss during loading / PVS / transition: skip caching without deleting saved enrollment.
                    continue;
                }
                if (found.Removed)
                {
                    if (allowPrune)
                    {
                        PruneBuffer.Add(kv.Key);
                    }
                    continue;
                }
                var item = found;
                if (item.ParentInventory != null || item.Submarine == null || !IsEligibleConsumer(item))
                {
                    // Keep enrollment intact across transient states (relocation, reflection miss, dock transition).
                    continue;
                }

                TempPoweredList.Clear();
                TempConnList.Clear();
                bool hasTurret = false;
                bool hasPowerContainer = false;
                for (int c = 0; c < item.Components.Count; c++)
                {
                    var comp = item.Components[c];
                    if (comp is Turret)
                    {
                        hasTurret = true;
                    }
                    else if (comp is PowerContainer)
                    {
                        hasPowerContainer = true;
                    }

                    if (comp is Powered p && p is not Reactor && p is not PowerTransfer)
                    {
                        TempPoweredList.Add(p);
                        TempConnList.Add(GetPowerIn(p));
                    }
                }

                if (TempPoweredList.Count == 0)
                {
                    continue;
                }

                bool isCombat = hasTurret || hasPowerContainer;
                bool isCoupled = hasPowerContainer && IsCoupledToAnySubHub(item);

                CachedConsumers.Add(new CachedConsumer
                {
                    EntityId = kv.Key,
                    Item = item,
                    SubmarineId = item.Submarine.ID,
                    BaseTier = kv.Value,
                    IsCombatPriority = isCombat,
                    IsCoupledHubBattery = isCoupled,
                    PoweredComps = TempPoweredList.ToArray(),
                    PowerInConns = TempConnList.ToArray()
                });
            }

            for (int i = 0; i < PruneBuffer.Count; i++)
            {
                ushort oldId = PruneBuffer[i];
                EnrolledDevices.Remove(oldId);
                if (Entity.FindEntityByID(oldId) is Item oldItem)
                {
                    MarkItemPowerConnectionsDirty(oldItem);
                }
            }
        }

        public static float ComputeSubmarineUnwiredDemandWatts(int submarineId, out int unwiredCount)
        {
            unwiredCount = 0;
            if (submarineId == 0 || EnrolledDevices.Count == 0) { return 0f; }

            EnsureConsumerCacheFresh(0f);
            var profile = GetProfile(submarineId);
            float totalWatts = 0f;

            for (int i = 0; i < CachedConsumers.Count; i++)
            {
                var c = CachedConsumers[i];
                if (c.SubmarineId != submarineId || c.Item.Removed || c.Item.ParentInventory != null || c.Item.ConditionPercentage <= 0.01f)
                {
                    continue;
                }

                var effTier = ResolveEffectiveTier(c.BaseTier, c.IsCombatPriority, profile);
                if ((profile == XePowerGridProfile.SilentRunning && effTier == XePowerPriorityTier.Low) ||
                    (profile == XePowerGridProfile.EmergencyBattery && effTier != XePowerPriorityTier.Critical))
                {
                    continue;
                }

                bool hasUnwiredComp = false;
                for (int j = 0; j < c.PoweredComps.Length; j++)
                {
                    var p = c.PoweredComps[j];
                    var conn = c.PowerInConns[j];
                    if (conn == null || conn.Grid == null)
                    {
                        hasUnwiredComp = true;
                        totalWatts += Math.Max(0f, p.CurrPowerConsumption);
                    }
                }
                if (hasUnwiredComp)
                {
                    unwiredCount++;
                }
            }
            return totalWatts;
        }

        public static void ApplyPostUpdatePower(float deltaTime)
        {
            if (EnrolledDevices.Count == 0)
            {
                return;
            }

            float dt = Math.Max(0f, deltaTime);
            EnsureConsumerCacheFresh(dt);

            if (Authority.IsServerAuthority)
            {
                EvaluateServerPowerAllocation(dt);
            }

            for (int i = 0; i < CachedConsumers.Count; i++)
            {
                var c = CachedConsumers[i];
                var item = c.Item;
                if (item.Removed || item.ParentInventory != null || item.Submarine == null || item.ConditionPercentage <= 0.01f)
                {
                    continue;
                }

                var snap = GetSnapshot(item.Submarine.ID);
                var effTier = ResolveEffectiveTier(c.BaseTier, c.IsCombatPriority, snap.ActiveProfile);
                float targetVoltage = effTier switch
                {
                    XePowerPriorityTier.Critical => snap.Tier0Voltage,
                    XePowerPriorityTier.Standard => snap.Tier1Voltage,
                    _ => snap.Tier2Voltage
                };

                for (int j = 0; j < c.PoweredComps.Length; j++)
                {
                    var p = c.PoweredComps[j];
                    if (c.IsCoupledHubBattery && p is PowerContainer) { continue; }

                    var conn = c.PowerInConns[j];
                    if (conn != null && conn.Grid != null)
                    {
                        continue; // Physical wire stays authoritative if still connected
                    }

                    if (p is PowerContainer pc)
                    {
                        p.Voltage = targetVoltage;
                        if (targetVoltage > 0.01f && pc.CurrPowerConsumption > 0.01f)
                        {
                            pc.Charge += pc.CurrPowerConsumption * targetVoltage / 60f * (1f / 60f) * pc.Efficiency;
                        }
                    }
                    else
                    {
                        p.Voltage = targetVoltage;
                        if (conn != null)
                        {
                            p.GridResolved(conn);
                        }
                    }
                }
            }
        }

        private static bool IsCoupledToAnySubHub(Item powerContainerItem)
        {
            int subId = powerContainerItem.Submarine?.ID ?? 0;
            if (subId == 0) { return false; }
            var hubs = XeNodeRegistry.GetControllers();
            for (int i = 0; i < hubs.Count; i++)
            {
                var h = hubs[i];
                if (h == null || h.Removed || h.Submarine?.ID != subId) { continue; }
                var hc = h.GetComponent<XeControllerComponent>();
                if (hc != null && hc.CoupledContainerId == powerContainerItem.ID)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsPowerContainerFeedingAnySubHub(Item powerContainerItem)
        {
            int subId = powerContainerItem.Submarine?.ID ?? 0;
            if (subId == 0 || powerContainerItem.Connections == null) { return false; }

            var hubs = XeNodeRegistry.GetControllers();
            for (int c = 0; c < powerContainerItem.Connections.Count; c++)
            {
                var outConn = powerContainerItem.Connections[c];
                if (outConn == null || !outConn.IsPower || !outConn.IsOutput || outConn.Grid == null) { continue; }
                int outGridId = outConn.Grid.ID;

                for (int i = 0; i < hubs.Count; i++)
                {
                    var h = hubs[i];
                    if (h == null || h.Removed || h.Submarine?.ID != subId) { continue; }
                    var hc = h.GetComponent<XeControllerComponent>();
                    if (hc == null || !hc.IsHealthy) { continue; }
                    if (hc.PowerInConn?.Grid?.ID == outGridId)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void EvaluateServerPowerAllocation(float deltaTime)
        {
            ActiveSubIdsBuffer.Clear();
            foreach (var acc in DemandBySubBuffer.Values)
            {
                acc.Reset();
            }

            for (int i = 0; i < CachedConsumers.Count; i++)
            {
                var c = CachedConsumers[i];
                var item = c.Item;
                if (item.Removed || item.ParentInventory != null || item.Submarine == null)
                {
                    _cacheDirty = true;
                    continue;
                }

                int subId = item.Submarine.ID;
                c.SubmarineId = subId;
                if (!DemandBySubBuffer.TryGetValue(subId, out var acc))
                {
                    acc = new SubDemandAcc();
                    DemandBySubBuffer[subId] = acc;
                }
                if (acc.Enrolled == 0)
                {
                    ActiveSubIdsBuffer.Add(subId);
                }
                acc.Enrolled++;

                if (item.ConditionPercentage > 0.01f)
                {
                    bool unwired = false;
                    float w = 0f;
                    for (int j = 0; j < c.PoweredComps.Length; j++)
                    {
                        var conn = c.PowerInConns[j];
                        if (conn == null || conn.Grid == null)
                        {
                            unwired = true;
                            w += Math.Max(0f, c.PoweredComps[j].CurrPowerConsumption);
                        }
                    }

                    if (unwired)
                    {
                        acc.Unwired++;
                        var effTier = ResolveEffectiveTier(c.BaseTier, c.IsCombatPriority, GetProfile(subId));
                        switch (effTier)
                        {
                            case XePowerPriorityTier.Critical: acc.T0 += w; break;
                            case XePowerPriorityTier.Standard: acc.T1 += w; break;
                            default: acc.T2 += w; break;
                        }
                    }
                }
            }

            var hubs = XeNodeRegistry.GetControllers();
            for (int s = 0; s < ActiveSubIdsBuffer.Count; s++)
            {
                int subId = ActiveSubIdsBuffer[s];
                var d = DemandBySubBuffer[subId];
                var profile = GetProfile(subId);

                SubHubsBuffer.Clear();
                float bestBaseVoltage = 0f;
                bool anyGridWire = false;
                float nonWireSuppliedWatts = 0f;
                float totalWirelessCapacityW = 0f;

                for (int i = 0; i < hubs.Count; i++)
                {
                    var hubItem = hubs[i];
                    if (hubItem == null || hubItem.Removed || hubItem.ParentInventory != null || hubItem.Submarine?.ID != subId)
                    {
                        continue;
                    }
                    var hc = hubItem.GetComponent<XeControllerComponent>();
                    if (hc == null || !hc.IsHealthy || !hc.IsSupplyingWirelessPower || !hc.IsSupplyingShipWireless)
                    {
                        continue;
                    }
                    SubHubsBuffer.Add(hc);
                    totalWirelessCapacityW += Math.Max(0f, hc.EffectiveMaxWirelessWatts);
                    if (hc.EffectiveWirelessVoltage > bestBaseVoltage)
                    {
                        bestBaseVoltage = hc.EffectiveWirelessVoltage;
                    }
                    if (hc.ActiveSource == XePowerHubSource.GridWire)
                    {
                        anyGridWire = true;
                    }
                    else
                    {
                        nonWireSuppliedWatts += hc.ShipWirelessLoadWatts;
                    }
                }

                float allowedDemand = d.T0
                    + (profile != XePowerGridProfile.EmergencyBattery ? d.T1 : 0f)
                    + (profile == XePowerGridProfile.Normal ? d.T2 : 0f);
                float totalDemand = allowedDemand;

                EmaBySub.TryGetValue(subId, out var ema);
                float ema5s = UpdateEma(ema.Ema5s, totalDemand, deltaTime, 5.0f, ema.Seeded);
                float ema30s = UpdateEma(ema.Ema30s, totalDemand, deltaTime, 30.0f, ema.Seeded);
                EmaBySub[subId] = (ema5s, ema30s, true);

                float availableWatts;
                if (SubHubsBuffer.Count == 0 || bestBaseVoltage <= 0.01f)
                {
                    availableWatts = 0f;
                }
                else if (anyGridWire)
                {
                    availableWatts = bestBaseVoltage >= 0.85f ? totalDemand + 1f : totalDemand * bestBaseVoltage;
                }
                else
                {
                    float poolMaxW = XeEnergyPoolService.GetSnapshot(subId).MaxTransferWatts;
                    availableWatts = poolMaxW > 0.5f
                        ? Math.Min(Math.Max(nonWireSuppliedWatts, totalDemand), poolMaxW) * Math.Clamp(bestBaseVoltage, 0f, 1f)
                        : nonWireSuppliedWatts;
                }

                if (totalWirelessCapacityW > 0.5f)
                {
                    availableWatts = Math.Min(availableWatts, totalWirelessCapacityW);
                }

                var (v0, v1, v2, shedding) = AllocateTierVoltages(availableWatts, bestBaseVoltage, d.T0, d.T1, d.T2, profile);
                XePowerTelemetry.SumSubmarineWiredHubDispatch(subId, out float hubXeW, out float hubChgW, out float hubDisW);
                SnapshotsBySub[subId] = new XeSubPowerGridSnapshot
                {
                    SubmarineId = subId, EnrolledCount = d.Enrolled, UnwiredEnrolledCount = d.Unwired,
                    TotalDemandWatts = totalDemand, Tier0DemandWatts = d.T0, Tier1DemandWatts = d.T1, Tier2DemandWatts = d.T2,
                    Tier0Voltage = v0, Tier1Voltage = v1, Tier2Voltage = v2, IsShedding = shedding, ActiveProfile = profile,
                    Ema5sDemandWatts = ema5s, Ema30sDemandWatts = ema30s, WirelessCapacityWatts = totalWirelessCapacityW,
                    UnwiredXeWatts = hubXeW, AppliedChargeWatts = hubChgW, AppliedDischargeWatts = hubDisW
                };
                LastSyncedBySub.TryGetValue(subId, out var prev);
                prev.SyncAccum += deltaTime;
                bool bigDelta = Math.Abs(prev.V0 - v0) > 0.03f || Math.Abs(prev.V1 - v1) > 0.03f || Math.Abs(prev.V2 - v2) > 0.03f ||
                    prev.Shed != shedding || prev.Profile != (byte)profile || Math.Abs(prev.Ema5s - ema5s) > 250f ||
                    Math.Abs(prev.TotW - totalDemand) > 25f || Math.Abs(prev.XeW - hubXeW) > 10f ||
                    Math.Abs(prev.ChgW - hubChgW) > 20f || (prev.ChgW > 0.5f) != (hubChgW > 0.5f) ||
                    Math.Abs(prev.DisW - hubDisW) > 20f || (prev.DisW > 0.5f) != (hubDisW > 0.5f);
                if (bigDelta && prev.SyncAccum >= 0.25f)
                {
                    LastSyncedBySub[subId] = (v0, v1, v2, shedding, (byte)profile, ema5s, 0f, hubXeW, hubChgW, hubDisW, totalDemand);
                    OnPowerGridStateSynced?.Invoke(subId, false);
                }
                else
                {
                    LastSyncedBySub[subId] = (prev.V0, prev.V1, prev.V2, prev.Shed, prev.Profile, prev.Ema5s, prev.SyncAccum, prev.XeW, prev.ChgW, prev.DisW, prev.TotW);
                }
            }
        }

        public static XeCommandResult ExecuteAction(
            Character? actor,
            ushort sourceEntityId,
            ushort targetEntityId,
            XeWirelessPowerAction action,
            XePowerPriorityTier explicitTier = XePowerPriorityTier.Standard)
        {
            if (actor != null && !XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }
            if (!Enum.IsDefined(typeof(XeWirelessPowerAction), action) ||
                !Enum.IsDefined(typeof(XePowerPriorityTier), explicitTier))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            Submarine? sub = ResolveActionSubmarine(sourceEntityId, targetEntityId, actor);
            if (sub == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null && !XeDebugMode.Enabled)
            {
                if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, actor.TeamID) ||
                    !XePermissionGuard.IsSameTeamForSubmarineAccess(actor, sub))
                {
                    return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam");
                }

                if (XeServices.Network != null)
                {
                    bool viaTerminal = XeServices.Storage != null &&
                                       ((sourceEntityId != 0 && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, sourceEntityId)) ||
                                        (targetEntityId != 0 && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, targetEntityId)));
                    bool canReach = viaTerminal ||
                                    (sourceEntityId != 0 && XeServices.Network.CanInteractWithEntity(actor, sourceEntityId)) ||
                                    (targetEntityId != 0 && XeServices.Network.CanInteractWithEntity(actor, targetEntityId));
                    if (!canReach)
                    {
                        return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    }

                    var grid = ResolveAdminCheckGrid(sourceEntityId, sub, actor);
                    if (grid != null && !XeServices.Network.HasAdminPermission(actor, grid.GridId))
                    {
                        return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                    }
                }
            }

            int changedCount = 0;
            string msgKey = "xe.wpower.msg.enrolled";

            switch (action)
            {
                case XeWirelessPowerAction.ToggleDevice:
                {
                    if (Entity.FindEntityByID(targetEntityId) is not Item targetItem || targetItem.Removed || targetItem.Submarine != sub || !IsEligibleConsumer(targetItem))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }
                    if (EnrolledDevices.ContainsKey(targetEntityId))
                    {
                        EnrolledDevices.Remove(targetEntityId);
                        msgKey = "xe.wpower.msg.unenrolled";
                    }
                    else
                    {
                        if (!HasAnyControllerOnSub(sub.ID))
                        {
                            return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needwirelesspowercard");
                        }
                        if (HasLiveWiredGridPower(targetItem) && (!HasAnyWiredPowerInputControllerOnSub(sub.ID) || !IsItemConnectedToAnyWiredHub(targetItem, sub.ID)))
                        {
                            return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needpowerinwire");
                        }
                        EnrolledDevices[targetEntityId] = ClassifyDefaultTier(targetItem);
                        msgKey = "xe.wpower.msg.enrolled";
                    }
                    MarkItemPowerConnectionsDirty(targetItem);
                    changedCount = 1;
                    break;
                }
                case XeWirelessPowerAction.UnenrollDevice:
                {
                    if (Entity.FindEntityByID(targetEntityId) is not Item targetItem || targetItem.Removed || targetItem.Submarine != sub)
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }
                    if (!EnrolledDevices.Remove(targetEntityId))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.linkfail.notlinked");
                    }
                    MarkItemPowerConnectionsDirty(targetItem);
                    changedCount = 1;
                    msgKey = "xe.wpower.msg.unenrolled";
                    break;
                }
                case XeWirelessPowerAction.EnrollDevice:
                {
                    if (Entity.FindEntityByID(targetEntityId) is not Item targetItem || targetItem.Removed || targetItem.Submarine != sub || !IsEligibleConsumer(targetItem))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }
                    if (!HasAnyControllerOnSub(sub.ID))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needwirelesspowercard");
                    }
                    if (HasLiveWiredGridPower(targetItem) && (!HasAnyWiredPowerInputControllerOnSub(sub.ID) || !IsItemConnectedToAnyWiredHub(targetItem, sub.ID)))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needpowerinwire");
                    }
                    var desiredTier = Enum.IsDefined(typeof(XePowerPriorityTier), explicitTier)
                        ? explicitTier
                        : ClassifyDefaultTier(targetItem);
                    EnrolledDevices[targetEntityId] = desiredTier;
                    MarkItemPowerConnectionsDirty(targetItem);
                    changedCount = 1;
                    msgKey = "xe.wpower.msg.enrolled";
                    break;
                }
                case XeWirelessPowerAction.CycleTier:
                {
                    if (Entity.FindEntityByID(targetEntityId) is not Item targetItem || targetItem.Removed || targetItem.Submarine != sub)
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }
                    if (!EnrolledDevices.TryGetValue(targetEntityId, out var curTier))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.linkfail.notlinked");
                    }
                    var nextTier = Enum.IsDefined(typeof(XePowerPriorityTier), explicitTier) && explicitTier != curTier
                        ? explicitTier
                        : (XePowerPriorityTier)(((int)curTier + 1) % 3);
                    EnrolledDevices[targetEntityId] = nextTier;
                    changedCount = 1;
                    msgKey = "xe.wpower.msg.tierupdated";
                    break;
                }
                case XeWirelessPowerAction.EnrollRoom:
                {
                    if (!HasAnyControllerOnSub(sub.ID))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needwirelesspowercard");
                    }
                    if (!HasAnyWiredPowerInputControllerOnSub(sub.ID))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needpowerinwire");
                    }
                    var targetItem = Entity.FindEntityByID(targetEntityId) as Item;
                    var hull = targetItem?.CurrentHull;
                    if (targetItem == null || targetItem.Removed || targetItem.Submarine != sub || hull == null || hull.Submarine != sub || Item.ItemList == null)
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                    }
                    int skippedForeignGrid = 0;
                    int matchingLiveCount = 0;
                    var newlyEnrolled = new List<ushort>();
                    for (int i = 0; i < Item.ItemList.Count; i++)
                    {
                        var it = Item.ItemList[i];
                        if (it != null && it.CurrentHull == hull && IsEligibleConsumer(it))
                        {
                            bool live = HasLiveWiredGridPower(it);
                            if (live && !IsItemConnectedToAnyWiredHub(it, sub.ID))
                            {
                                skippedForeignGrid++;
                                continue;
                            }
                            if (live) { matchingLiveCount++; }
                            if (EnrolledDevices.TryAdd(it.ID, ClassifyDefaultTier(it)))
                            {
                                newlyEnrolled.Add(it.ID);
                                changedCount++;
                            }
                        }
                    }
                    if (skippedForeignGrid > 0 && matchingLiveCount == 0)
                    {
                        for (int i = 0; i < newlyEnrolled.Count; i++)
                        {
                            EnrolledDevices.Remove(newlyEnrolled[i]);
                        }
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needpowerinwire");
                    }
                    for (int i = 0; i < newlyEnrolled.Count; i++)
                    {
                        if (Entity.FindEntityByID(newlyEnrolled[i]) is Item addedItem)
                        {
                            MarkItemPowerConnectionsDirty(addedItem);
                        }
                    }
                    msgKey = "xe.wpower.msg.roomenrolled";
                    break;
                }
                case XeWirelessPowerAction.EnrollSubmarine:
                {
                    if (!HasAnyControllerOnSub(sub.ID))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needwirelesspowercard");
                    }
                    if (!HasAnyWiredPowerInputControllerOnSub(sub.ID))
                    {
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needpowerinwire");
                    }
                    int skippedForeignGrid = 0;
                    int matchingLiveCount = 0;
                    var newlyEnrolled = new List<ushort>();
                    if (Item.ItemList != null)
                    {
                        for (int i = 0; i < Item.ItemList.Count; i++)
                        {
                            var it = Item.ItemList[i];
                            if (it != null && it.Submarine == sub && IsEligibleConsumer(it))
                            {
                                bool live = HasLiveWiredGridPower(it);
                                if (live && !IsItemConnectedToAnyWiredHub(it, sub.ID))
                                {
                                    skippedForeignGrid++;
                                    continue;
                                }
                                if (live) { matchingLiveCount++; }
                                if (EnrolledDevices.TryAdd(it.ID, ClassifyDefaultTier(it)))
                                {
                                    newlyEnrolled.Add(it.ID);
                                    changedCount++;
                                }
                            }
                        }
                    }
                    if (skippedForeignGrid > 0 && matchingLiveCount == 0)
                    {
                        for (int i = 0; i < newlyEnrolled.Count; i++)
                        {
                            EnrolledDevices.Remove(newlyEnrolled[i]);
                        }
                        return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.msg.needpowerinwire");
                    }
                    for (int i = 0; i < newlyEnrolled.Count; i++)
                    {
                        if (Entity.FindEntityByID(newlyEnrolled[i]) is Item addedItem)
                        {
                            MarkItemPowerConnectionsDirty(addedItem);
                        }
                    }
                    msgKey = changedCount > 0 ? "xe.wpower.msg.subenrolled" : "xe.wpower.msg.noneenrolled";
                    break;
                }
                case XeWirelessPowerAction.UnenrollAll:
                {
                    PruneBuffer.Clear();
                    foreach (var kv in EnrolledDevices)
                    {
                        if (Entity.FindEntityByID(kv.Key) is Item it && it.Submarine == sub)
                        {
                            PruneBuffer.Add(kv.Key);
                        }
                    }
                    for (int i = 0; i < PruneBuffer.Count; i++)
                    {
                        ushort rid = PruneBuffer[i];
                        EnrolledDevices.Remove(rid);
                        if (Entity.FindEntityByID(rid) is Item rItem)
                        {
                            MarkItemPowerConnectionsDirty(rItem);
                        }
                        changedCount++;
                    }
                    SnapshotsBySub.Remove(sub.ID);
                    EmaBySub.Remove(sub.ID);
                    LastSyncedBySub.Remove(sub.ID);
                    msgKey = "xe.wpower.msg.cleared";
                    break;
                }
            }

            _cacheDirty = true;
            _topologySyncPending = true;
            _pendingSyncSubIds.Add(sub.ID);
            EnsureConsumerCacheFresh(0f);
            StripIsolatedOrphanGrids();
            PersistSubmarineEnrollments(sub);
            XeServices.Network?.MarkTopologyDirty(sourceEntityId);
            if (Authority.IsServerAuthority)
            {
                SyncSubmarineWirelessLoadImmediate(sub.ID);
                EvaluateServerPowerAllocation(0f);
            }
            OnPowerGridStateSynced?.Invoke(sub.ID, true);
            return XeCommandResult.Ok(changedCount, msgKey);
        }

        private static Submarine? ResolveActionSubmarine(ushort sourceEntityId, ushort targetEntityId, Character? actor)
        {
            if (sourceEntityId != 0 && Entity.FindEntityByID(sourceEntityId) is Item src && !src.Removed)
            {
                if (src.GetComponent<XeTerminalComponent>() != null &&
                    XeServices.Network?.ResolveGridForTerminal(sourceEntityId, actor) is { ControllerId: > 0 } termGrid &&
                    Entity.FindEntityByID(termGrid.ControllerId) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    ctrlItem.Submarine != null)
                {
                    return ctrlItem.Submarine;
                }
                if (src.Submarine != null)
                {
                    return src.Submarine;
                }
            }
            if (targetEntityId != 0 && Entity.FindEntityByID(targetEntityId) is Item tgt && !tgt.Removed && tgt.Submarine != null)
            {
                return tgt.Submarine;
            }
            return actor?.Submarine;
        }

        public static XeCommandResult ExecuteSetProfile(Character? actor, ushort sourceEntityId, XePowerGridProfile profile)
        {
            if (actor != null && !XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }
            if (!Enum.IsDefined(typeof(XePowerGridProfile), profile))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            Submarine? sub = ResolveActionSubmarine(sourceEntityId, 0, actor);
            if (sub == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null && !XeDebugMode.Enabled)
            {
                if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, actor.TeamID) ||
                    !XePermissionGuard.IsSameTeamForSubmarineAccess(actor, sub))
                {
                    return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam");
                }
                if (XeServices.Network != null)
                {
                    bool viaTerminal = sourceEntityId != 0 &&
                                       XeServices.Storage != null &&
                                       XeServices.Storage.CanActorAccessEntityViaTerminal(actor, sourceEntityId);
                    bool viaPanel = XeServices.Network is XeNetworkService ns && ns.CanActorAccessSubmarineViaDisplayPanel(actor, sub);
                    if (!viaTerminal && !viaPanel && (sourceEntityId == 0 || !XeServices.Network.CanInteractWithEntity(actor, sourceEntityId)))
                    {
                        return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    }
                    var grid = ResolveAdminCheckGrid(sourceEntityId, sub, actor);
                    if (grid != null && !XeServices.Network.HasAdminPermission(actor, grid.GridId))
                    {
                        return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                    }
                }
            }

            ProfilesBySub[sub.ID] = profile;
            _cacheDirty = true;
            _topologySyncPending = true;
            _pendingSyncSubIds.Add(sub.ID);
            EnsureConsumerCacheFresh(0f);
            StripIsolatedOrphanGrids();
            PersistSubmarineEnrollments(sub);
            XeServices.Network?.MarkTopologyDirty(sourceEntityId);
            if (Authority.IsServerAuthority)
            {
                SyncSubmarineWirelessLoadImmediate(sub.ID);
                EvaluateServerPowerAllocation(0f);
            }
            OnPowerGridStateSynced?.Invoke(sub.ID, false);
            return XeCommandResult.Ok(1, "xe.wpower.msg.profileupdated");
        }

        private static XeGridSnapshot? ResolveAdminCheckGrid(ushort sourceEntityId, Submarine sub, Character? actor)
        {
            if (XeServices.Network == null) { return null; }
            if (sourceEntityId != 0)
            {
                var viaTerm = XeServices.Network.ResolveGridForTerminal(sourceEntityId, actor);
                if (viaTerm != null) { return viaTerm; }
                var direct = XeServices.Network.GetGridForEntity(sourceEntityId);
                if (direct != null) { return direct; }
            }

            var allGrids = XeServices.Network.GetAllGrids();
            XeGridSnapshot? fallback = null;
            for (int i = 0; i < allGrids.Count; i++)
            {
                var g = allGrids[i];
                if (g.ControllerId != 0 && Entity.FindEntityByID(g.ControllerId) is Item ctrlItem && ctrlItem.Submarine == sub)
                {
                    if (g.IsOnline) { return g; }
                    fallback ??= g;
                }
            }
            return fallback;
        }

        public static void ApplySyncedState(
            int submarineId,
            string? entriesJson,
            float v0,
            float v1,
            float v2,
            bool isShedding,
            float totalDemandWatts,
            float tier0DemandWatts,
            float tier1DemandWatts,
            float tier2DemandWatts,
            XePowerGridProfile activeProfile = XePowerGridProfile.Normal,
            float ema5sDemandWatts = 0f,
            float ema30sDemandWatts = 0f,
            float wirelessCapacityWatts = 0f,
            bool includeEntries = true,
            float unwiredXeWatts = 0f,
            float appliedChargeWatts = 0f,
            float appliedDischargeWatts = 0f)
        {
            if (submarineId == 0) { return; }

            int enrolledCount;
            if (includeEntries)
            {
                List<XeWirelessPowerEntry>? list = null;
                if (!string.IsNullOrWhiteSpace(entriesJson) && !TryDeserializeEntries(entriesJson, out list))
                {
                    // Preserve existing enrollments on corrupt/oversized sync JSON instead of wiping them.
                    enrolledCount = SnapshotsBySub.TryGetValue(submarineId, out var keepSnap)
                        ? keepSnap.EnrolledCount
                        : GetEnrolledForSubmarine(submarineId).Count;
                }
                else
                {
                    list ??= new List<XeWirelessPowerEntry>();
                    PruneBuffer.Clear();
                    foreach (var kv in EnrolledDevices)
                    {
                        if (Entity.FindEntityByID(kv.Key) is not Item it || it.Removed || it.Submarine?.ID == submarineId)
                        {
                            PruneBuffer.Add(kv.Key);
                        }
                    }
                    for (int i = 0; i < PruneBuffer.Count; i++)
                    {
                        ushort oldId = PruneBuffer[i];
                        EnrolledDevices.Remove(oldId);
                        if (Entity.FindEntityByID(oldId) is Item oldItem)
                        {
                            MarkItemPowerConnectionsDirty(oldItem);
                        }
                    }

                    enrolledCount = 0;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var e = list[i];
                        if (e != null && e.EntityId != 0 && Enum.IsDefined(typeof(XePowerPriorityTier), e.Tier))
                        {
                            if (Entity.FindEntityByID(e.EntityId) is Item devItem && !IsEligibleConsumer(devItem))
                            {
                                continue;
                            }
                            EnrolledDevices[e.EntityId] = e.Tier;
                            enrolledCount++;
                        }
                    }

                    _cacheDirty = true;
                    MarkSubmarineEnrolledConnectionsDirty(submarineId);
                }
            }
            else
            {
                enrolledCount = SnapshotsBySub.TryGetValue(submarineId, out var prevSnap)
                    ? prevSnap.EnrolledCount
                    : GetEnrolledForSubmarine(submarineId).Count;
            }

            ProfilesBySub[submarineId] = activeProfile;
            SnapshotsBySub[submarineId] = new XeSubPowerGridSnapshot
            {
                SubmarineId = submarineId, EnrolledCount = enrolledCount, UnwiredEnrolledCount = enrolledCount,
                TotalDemandWatts = totalDemandWatts, Tier0DemandWatts = tier0DemandWatts, Tier1DemandWatts = tier1DemandWatts, Tier2DemandWatts = tier2DemandWatts,
                Tier0Voltage = v0, Tier1Voltage = v1, Tier2Voltage = v2, IsShedding = isShedding, ActiveProfile = activeProfile,
                Ema5sDemandWatts = ema5sDemandWatts, Ema30sDemandWatts = ema30sDemandWatts, WirelessCapacityWatts = wirelessCapacityWatts,
                UnwiredXeWatts = unwiredXeWatts, AppliedChargeWatts = appliedChargeWatts, AppliedDischargeWatts = appliedDischargeWatts, HasSyncedHubDispatch = true
            };
            SyncClientHubWirelessLoad(submarineId, totalDemandWatts, unwiredXeWatts, appliedChargeWatts, appliedDischargeWatts);
        }

        public static void HydrateFromControllers()
        {
            if (!XeSessionLifecycle.CanCommitCacheFresh) { return; }
            XeNodeRegistry.EnsureSeeded();
            var nodes = XeNodeRegistry.GetNodes();
            HashSet<Submarine>? reboundSubs = null;
            Dictionary<int, (Item Item, XeControllerComponent Ctrl)>? primaryBySub = null;
            HashSet<int>? newlyHydratedSubs = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                var ctrl = item?.GetComponent<XeControllerComponent>();
                if (ctrl == null || item?.Submarine == null) { continue; }
                int subId = item.Submarine.ID;
                if (HydratedSubIds.Contains(subId)) { continue; }

                primaryBySub ??= new Dictionary<int, (Item, XeControllerComponent)>();
                if (!primaryBySub.TryGetValue(subId, out var curPrimary) || item.ID < curPrimary.Item.ID)
                {
                    primaryBySub[subId] = (item, ctrl);
                }

                newlyHydratedSubs ??= new HashSet<int>();
                newlyHydratedSubs.Add(subId);

                if (string.IsNullOrWhiteSpace(ctrl.WirelessPowerDevicesBlob))
                {
                    continue;
                }

                if (!TryDeserializeEntries(ctrl.WirelessPowerDevicesBlob, out var list))
                {
                    // Preserve corrupt/oversized raw blob read-only rather than wiping on save
                    continue;
                }
                bool anyRebound = false;
                for (int j = 0; j < list.Count; j++)
                {
                    var e = list[j];
                    if (e == null || !Enum.IsDefined(typeof(XePowerPriorityTier), e.Tier)) { continue; }
                    if (e.EntityId != 0)
                    {
                        bool subNameMismatch = XeControllerBlobStore.HasSubNameMismatch(e.SubName, item.Submarine);
                        if (!subNameMismatch &&
                            Entity.FindEntityByID(e.EntityId) is Item devItem &&
                            !devItem.Removed &&
                            devItem.Submarine == item.Submarine &&
                            IsEligibleConsumer(devItem) &&
                            (string.IsNullOrWhiteSpace(e.PrefabId) ||
                             string.Equals(devItem.Prefab?.Identifier.Value, e.PrefabId, StringComparison.OrdinalIgnoreCase)))
                        {
                            EnrolledDevices[e.EntityId] = e.Tier;
                        }
                        else if (!subNameMismatch &&
                                 XeEntityAnchor.TryFromNullable(e.PrefabId, e.SubName, e.LocalX, e.LocalY, out var fallbackAnchor) &&
                                 item.Submarine != null)
                        {
                            Item? matched = fallbackAnchor.ResolveBestMatch(
                                item.Submarine,
                                cand => cand.Submarine == item.Submarine && !EnrolledDevices.ContainsKey(cand.ID) && IsEligibleConsumer(cand),
                                alsoFromConnectedSubs: false,
                                requireSubNameMatch: true);
                            if (matched != null)
                            {
                                EnrolledDevices[matched.ID] = e.Tier;
                                anyRebound = true;
                            }
                        }
                    }
                    else if (XeEntityAnchor.TryFromNullable(e.PrefabId, e.SubName, e.LocalX, e.LocalY, out var anchor) && item.Submarine != null)
                    {
                        Item? matched = anchor.ResolveBestMatch(
                            item.Submarine,
                            cand => cand.Submarine == item.Submarine && !EnrolledDevices.ContainsKey(cand.ID) && IsEligibleConsumer(cand),
                            alsoFromConnectedSubs: false,
                            requireSubNameMatch: true);
                        if (matched != null)
                        {
                            EnrolledDevices[matched.ID] = e.Tier;
                            anyRebound = true;
                        }
                    }
                }
                if (anyRebound && Authority.IsServerAuthority && item.Submarine != null)
                {
                    reboundSubs ??= new HashSet<Submarine>();
                    reboundSubs.Add(item.Submarine);
                }
                MarkSubmarineEnrolledConnectionsDirty(subId);
            }

            if (primaryBySub != null)
            {
                foreach (var kv in primaryBySub)
                {
                    int profileVal = kv.Value.Ctrl.WirelessPowerProfile;
                    if (Enum.IsDefined(typeof(XePowerGridProfile), (byte)profileVal))
                    {
                        ProfilesBySub[kv.Key] = (XePowerGridProfile)profileVal;
                    }
                }
            }
            if (newlyHydratedSubs != null)
            {
                foreach (int subId in newlyHydratedSubs)
                {
                    HydratedSubIds.Add(subId);
                }
            }

            if (reboundSubs != null && Authority.IsServerAuthority)
            {
                foreach (var sub in reboundSubs)
                {
                    PersistSubmarineEnrollments(sub);
                }
            }

            if (newlyHydratedSubs != null)
            {
                _cacheDirty = true;
                EnsureConsumerCacheFresh(0f);
                StripIsolatedOrphanGrids();
            }
        }

        public static void PersistSubmarineEnrollments(Submarine? sub)
        {
            if (sub == null || !XeSessionLifecycle.CanMutatePersistentState) { return; }
            if (!HydratedSubIds.Contains(sub.ID))
            {
                HydrateFromControllers();
                if (!HydratedSubIds.Contains(sub.ID))
                {
                    if (!XeControllerBlobStore.TrySelectControllers(sub, out _, out _)) { return; }
                    HydratedSubIds.Add(sub.ID);
                }
            }
            var entries = GetEnrolledForSubmarine(sub.ID);
            string newBlob = entries.Count == 0 ? string.Empty : SerializeEntries(entries);
            int profile = (int)GetProfile(sub.ID);
            XeControllerBlobStore.TryPersistBlob(
                sub,
                isEmptyPayload: entries.Count == 0,
                newBlob: newBlob,
                getter: static c => c.WirelessPowerDevicesBlob,
                setter: static (c, val) => c.WirelessPowerDevicesBlob = val,
                canParseExisting: static raw => TryDeserializeEntries(raw, out _),
                onPrimaryWritten: c => c.WirelessPowerProfile = profile);
        }

        public static void OnItemRemoved(Item? item)
        {
            if (item == null || item.ID == 0 || XeRuntime.IsItemRemovalBlocked()) { return; }
            if (EnrolledDevices.Remove(item.ID))
            {
                _cacheDirty = true;
                if (item.Submarine != null)
                {
                    int subId = item.Submarine.ID;
                    if (GetEnrolledForSubmarine(subId).Count == 0)
                    {
                        SnapshotsBySub.Remove(subId);
                        EmaBySub.Remove(subId);
                        LastSyncedBySub.Remove(subId);
                    }
                    _topologySyncPending = true;
                    _pendingSyncSubIds.Add(subId);
                    if (Authority.IsServerAuthority)
                    {
                        SyncSubmarineWirelessLoadImmediate(subId);
                        PersistSubmarineEnrollments(item.Submarine);
                        OnPowerGridStateSynced?.Invoke(subId, true);
                    }
                }
            }
        }

        public static void Reset()
        {
            EnrolledDevices.Clear();
            ProfilesBySub.Clear();
            SnapshotsBySub.Clear();
            EmaBySub.Clear();
            LastSyncedBySub.Clear();
            CachedConsumers.Clear();
            DemandBySubBuffer.Clear();
            ActiveSubIdsBuffer.Clear();
            PruneBuffer.Clear();
            SubHubsBuffer.Clear();
            TempPoweredList.Clear();
            TempConnList.Clear();
            LastSubHasWiredHub.Clear();
            _rebuildingGridsForUnplug = false;
            HydratedSubIds.Clear();
            _cacheDirty = true;
            _cacheRefreshAccum = 0f;
            _topologySyncPending = false;
            _pendingSyncSubIds.Clear();
        }
    }
}
