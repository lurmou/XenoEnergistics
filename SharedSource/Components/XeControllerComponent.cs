using System;
using System.Collections.Generic;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Storage;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    public enum XePowerHubSource
    {
        None = 0,
        GridWire = 1,
        EnergyPool = 2,
        PowerContainer = 3
    }

    /// <summary>
    /// All-in-One XE Logistics &amp; Energy Core Host Controller:
    /// - Provides data network bandwidth capacity along xe_data wire graphs (scales with slotted Core Chip)
    /// - Single-port bidirectional grid tie (&lt;input name="power" maxwires="1" /&gt;, paired with sibling XePowerBusEmitterComponent)
    ///   for Energy Matrix peak shaving, blackout backup, and terminal-controlled charge/discharge policies without acting as a junction box
    /// - Supplies wireless power to unwired XE nodes and (with Wireless Power Card) enrolled ship consumers
    /// - Hosts slotted Wireless AP &amp; Wireless Bridge expansion modules
    /// - Supports 1-slot emergency UPS battery (any mobilebattery) + staggered heavy-node recovery (0..30s)
    /// - Persists ID card / crew permissions, automation rules, vanilla display bindings, wireless power enrollments,
    ///   and per-cabinet routing rules.
    /// </summary>
    public sealed class XeControllerComponent : Powered
    {
        private const float PhysicsTickStep = 1f / 60f;
        private static readonly Identifier MobileBatteryTag = XeTags.MobileBattery;
        private static readonly Identifier BatteryCellId = new("batterycell");
        private static readonly Identifier FulguriumBatteryCellId = new("fulguriumbatterycell");
        private static readonly Identifier HostBayChangedListenerId = new("XE_Controller_BayChanged");

        private float _recoveryElapsed;
        private bool _wasMainPowered = true;
        private float _desiredChargeWatts;
        private float _appliedChargeWatts;
        private float _appliedDischargeWatts;
        private float _dischargeCooldownSeconds;
        private float _internalWirelessAssistWatts;
        private XeGridPowerBreakdown _lastGridBreakdown;
        private bool _lastHealthyForWireless = true;
        private bool _lastWiredForWireless;
        private int _bridgeChannel = 1;
        private string _cabinetRulesBlob = string.Empty;
        private Dictionary<ushort, XeBusConfig>? _cabinetRules;
        private Dictionary<ushort, XeCabinetRuleAnchor>? _cabinetAnchors;
        private List<XeCabinetRuleEntry>? _pendingExternalRules;
        private string _aiLockedKeysBlob = string.Empty;
        private HashSet<XeItemKey>? _aiLockedKeys;
        private int _installedCoreTier = 1;
        private bool _hasWirelessPowerModule;
        private bool _hasWirelessApModule;
        private bool _hasWirelessBridgeModule;
        private bool _hasFloorCollectorModule;
        private PowerContainer? _cachedAutoCoupledPc;
        private double _lastAutoCoupleScanTime = double.NegativeInfinity;
        private ItemContainer? _cachedHostBayContainer;
        private volatile bool _modulesDirty = true;
        private double _lastModuleRefreshTime = double.NegativeInfinity;

        [Serialize(16, IsPropertySaveable.Yes, description: "Maximum number of XE nodes supported by this controller.", alwaysUseInstanceValues: true), Editable(1, 256)]
        public int MaxBandwidth { get; set; } = 16;

        [Serialize(3000f, IsPropertySaveable.Yes, description: "Maximum wireless ship-power wattage supported by this controller tier.", alwaysUseInstanceValues: true), Editable(500f, 100000f)]
        public float MaxWirelessWatts { get; set; } = 3000f;

        [Serialize(140f, IsPropertySaveable.No, description: "Automatic coupling radius in pixels to nearby Supercapacitors or Batteries.")]
        public float AutoCoupleRadius { get; set; } = 140f;

        [Serialize(0.15f, IsPropertySaveable.Yes, description: "Minimum charge fraction reserved on Energy Cells (PeakShave) or coupled Supercapacitor/Battery.", alwaysUseInstanceValues: true)]
        public float ReserveRatio { get; set; } = 0.15f;

        [Serialize(1.0f, IsPropertySaveable.Yes, description: "Max charge rate fraction (0.00-1.00, 0.00 = grid charging paused) of Energy Cell transfer limit when charging from ship grid.", alwaysUseInstanceValues: true)]
        public float ChargeRateLimitRatio { get; set; } = 1.0f;

        public bool AllowGridCharge => ChargeRateLimitRatio > 0.001f;

        [Serialize(0, IsPropertySaveable.Yes, description: "Explicitly linked PowerContainer entity ID (0 = auto-couple nearest within AutoCoupleRadius).", alwaysUseInstanceValues: true)]
        public int LinkedPowerContainerId { get; set; }

        [Serialize(XePowerHubMode.PeakShave, IsPropertySaveable.Yes, description: "Energy cell dispatch mode: XeOnly (0), PeakShave (1), FullEmergency (2).", alwaysUseInstanceValues: true), Editable]
        public XePowerHubMode HubMode { get; set; } = XePowerHubMode.PeakShave;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated ID card or crew permission tokens allowed to access XE terminal storage (empty = all crew).", alwaysUseInstanceValues: true), Editable]
        public string StorageIdTags { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated ID card or crew permission tokens allowed to edit XE settings (empty = all crew).", alwaysUseInstanceValues: true), Editable]
        public string AdminIdTags { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Comma-separated ID card or crew permission tokens allowed to queue XE craft orders (empty = all crew).", alwaysUseInstanceValues: true), Editable]
        public string CraftIdTags { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized XE automated stock-maintenance, refill, and deconstruction rules.", alwaysUseInstanceValues: true)]
        public string AutoRulesBlob { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized XE wireless bindings for vanilla textdisplay/numberdisplay items.", alwaysUseInstanceValues: true)]
        public string VanillaDisplayBindingsBlob { get; set; } = string.Empty;

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized XE wireless ship power device enrollments.", alwaysUseInstanceValues: true)]
        public string WirelessPowerDevicesBlob { get; set; } = string.Empty;

        [Serialize(0, IsPropertySaveable.Yes, description: "Active XE wireless power distribution profile (0=Normal, 1=SilentRunning, 2=Combat, 3=EmergencyBattery).", alwaysUseInstanceValues: true)]
        public int WirelessPowerProfile { get; set; } = 0;

        [Serialize(true, IsPropertySaveable.Yes, description: "Automatically refill any depletable item below the configured threshold in the grid.", alwaysUseInstanceValues: true)]
        public bool AutoRefillEmpty { get; set; } = true;

        [Serialize(true, IsPropertySaveable.Yes, description: "Automatically return manual deconstructor outputs to the online XE network.", alwaysUseInstanceValues: true)]
        public bool AutoReturnDeconOutput { get; set; } = true;

        [Serialize(99, IsPropertySaveable.Yes, description: "Condition percentage threshold (0-99) below which auto-refill/recharge triggers (fabricator recycle recipes remain capped by vanilla maxcondition).", alwaysUseInstanceValues: true), Editable(0, 99)]
        public int AutoRefillThresholdPct
        {
            get => _autoRefillThresholdPct;
            set => _autoRefillThresholdPct = Math.Clamp(value, 0, 99);
        }
        private int _autoRefillThresholdPct = 99;

        [Serialize(5f, IsPropertySaveable.Yes, description: "Delay (0-30s) before heavy XE nodes resume after power loss recovery (core stays 0s).", alwaysUseInstanceValues: true), Editable(0f, 30f)]
        public float RestartDelaySeconds { get; set; } = 5f;

        [Serialize(1, IsPropertySaveable.Yes, description: "Wireless bridge channel (1-99) when Wireless Bridge module is installed.", alwaysUseInstanceValues: true), Editable(1, 99)]
        public int BridgeChannel
        {
            get => _bridgeChannel;
            set
            {
                int clamped = Math.Clamp(value, 1, 99);
                if (_bridgeChannel != clamped)
                {
                    _bridgeChannel = clamped;
                    if (Authority.IsServerAuthority && item != null && !item.Removed && _hasWirelessBridgeModule)
                    {
                        XeServices.Network?.MarkTopologyDirty(item.ID);
                    }
                }
            }
        }

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized per-cabinet XE routing rules.", alwaysUseInstanceValues: true)]
        public string CabinetRulesBlob
        {
            get => _cabinetRulesBlob;
            set
            {
                string normalized = value ?? string.Empty;
                if (!string.Equals(_cabinetRulesBlob, normalized, StringComparison.Ordinal))
                {
                    _cabinetRulesBlob = normalized;
                    _cabinetRules = null;
                    _cabinetAnchors = null;
                    _pendingExternalRules = null;
                    _preserveCorruptCabinetRulesRaw = false;
                }
            }
        }

        [Serialize("", IsPropertySaveable.Yes, description: "Serialized item keys locked from AI bot requisition and automated crafting/deconstruction.", alwaysUseInstanceValues: true)]
        public string AiLockedKeysBlob
        {
            get => _aiLockedKeysBlob;
            set
            {
                string normalized = value ?? string.Empty;
                if (!string.Equals(_aiLockedKeysBlob, normalized, StringComparison.Ordinal))
                {
                    _aiLockedKeysBlob = normalized;
                    _aiLockedKeys = null;
                }
            }
        }

        public static HashSet<XeItemKey> ParseAiLockedKeysBlob(string? blob)
        {
            var result = new HashSet<XeItemKey>();
            if (string.IsNullOrWhiteSpace(blob)) { return result; }
            var entries = blob.Split(';', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < entries.Length; i++)
            {
                var parts = entries[i].Split('|');
                if (parts.Length < 2) { continue; }
                try
                {
                    string idRaw = Uri.UnescapeDataString(parts[0]).Trim();
                    if (string.IsNullOrEmpty(idRaw)) { continue; }
                    if (!int.TryParse(parts[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int q))
                    {
                        continue;
                    }
                    string variant = parts.Length >= 3 ? Uri.UnescapeDataString(parts[2]) : string.Empty;
                    result.Add(new XeItemKey(idRaw.ToIdentifier(), q, variant));
                }
                catch (UriFormatException)
                {
                    continue;
                }
            }
            return result;
        }

        public static string SerializeAiLockedKeysBlob(IEnumerable<XeItemKey>? keys)
        {
            if (keys == null) { return string.Empty; }
            var sorted = new List<XeItemKey>();
            foreach (var k in keys)
            {
                if (!k.Identifier.IsEmpty)
                {
                    sorted.Add(k);
                }
            }
            if (sorted.Count == 0) { return string.Empty; }
            sorted.Sort(static (a, b) =>
            {
                int idCmp = string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.Ordinal);
                if (idCmp != 0) { return idCmp; }
                int qCmp = a.Quality.CompareTo(b.Quality);
                if (qCmp != 0) { return qCmp; }
                return string.Compare(a.NormalizedVariantKey, b.NormalizedVariantKey, StringComparison.Ordinal);
            });
            var sb = new System.Text.StringBuilder(sorted.Count * 24);
            for (int i = 0; i < sorted.Count; i++)
            {
                if (i > 0) { sb.Append(';'); }
                var k = sorted[i];
                sb.Append(Uri.EscapeDataString(k.Identifier.Value))
                  .Append('|')
                  .Append(k.Quality.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(k.NormalizedVariantKey))
                {
                    sb.Append('|').Append(Uri.EscapeDataString(k.NormalizedVariantKey));
                }
            }
            return sb.ToString();
        }

        private HashSet<XeItemKey> EnsureAiLockedKeys()
        {
            return _aiLockedKeys ??= ParseAiLockedKeysBlob(_aiLockedKeysBlob);
        }

        public bool IsKeyAiLocked(XeItemKey key)
        {
            if (key.Identifier.IsEmpty) { return false; }
            return EnsureAiLockedKeys().Contains(key);
        }

        public void SetKeyAiLocked(XeItemKey key, bool locked)
        {
            if (key.Identifier.IsEmpty) { return; }
            var set = EnsureAiLockedKeys();
            bool changed = locked ? set.Add(key) : set.Remove(key);
            if (changed)
            {
                _aiLockedKeysBlob = SerializeAiLockedKeysBlob(set);
            }
        }

        public bool ToggleKeyAiLocked(XeItemKey key)
        {
            if (key.Identifier.IsEmpty) { return false; }
            var set = EnsureAiLockedKeys();
            bool nowLocked;
            if (set.Contains(key))
            {
                set.Remove(key);
                nowLocked = false;
            }
            else
            {
                set.Add(key);
                nowLocked = true;
            }
            _aiLockedKeysBlob = SerializeAiLockedKeysBlob(set);
            return nowLocked;
        }

        protected override PowerPriority Priority => PowerPriority.Battery;

        public int EffectiveCoreTier => _installedCoreTier;
        public int EffectiveMaxBandwidth => ComputeEffectiveTierSpecs(_installedCoreTier, MaxBandwidth, MaxWirelessWatts).MaxBandwidth;
        public float EffectiveMaxWirelessWatts => ComputeEffectiveTierSpecs(_installedCoreTier, MaxBandwidth, MaxWirelessWatts).MaxWirelessWatts;
        public bool HasWirelessPowerModule => _hasWirelessPowerModule;
        public bool HasWirelessApModule => _hasWirelessApModule;
        public bool HasWirelessBridgeModule => _hasWirelessBridgeModule;
        public bool HasFloorCollectorModule => _hasFloorCollectorModule;
        public float WirelessApRange => _hasWirelessApModule ? 2500f : 0f;
        public float WirelessBridgeRange => _hasWirelessBridgeModule ? 3000f : 0f;
        public bool IsWirelessPowerUnlocked => _hasWirelessPowerModule || XeDebugMode.Enabled;

        public bool IsOnEmergencyUps { get; private set; }
        public bool CanRunHeavyNodes { get; private set; } = true;
        public XePowerHubSource ActiveSource { get; private set; }
        public float WirelessLoadWatts { get; private set; }
        public float ShipWirelessLoadWatts { get; private set; }
        public bool IsSupplyingShipWireless { get; private set; }
        public int SuppliedNodeCount { get; private set; }
        public ushort CoupledContainerId { get; private set; }
        public float CoupledChargeRatio { get; private set; }
        public float EffectiveWirelessVoltage { get; private set; }

        public Connection? PowerInConn => powerIn;
        public float DesiredChargeWatts => _desiredChargeWatts;
        public float AppliedChargeWatts => _appliedChargeWatts;
        public float AppliedDischargeWatts => _appliedDischargeWatts;
        public float InternalWirelessAssistWatts => _internalWirelessAssistWatts;
        public XeGridPowerBreakdown LastGridBreakdown => _lastGridBreakdown;

        public override bool HasPower => base.HasPower;
        public override bool DisallowSellingItemsFromContainer => true;

        public bool IsHealthy =>
            item != null &&
            !item.Removed &&
            item.ParentInventory == null &&
            item.ConditionPercentage >= XeGridBuilder.MinConditionPercentage;

        public bool IsSupplyingWirelessPower => IsHealthy && ActiveSource != XePowerHubSource.None;
        public bool HasWiredPowerInput => powerIn?.Wires != null && powerIn.Wires.Count > 0;
        public Connection? PowerBusConn => powerIn;
        public bool HasPowerBusWire => HasWiredPowerInput;

        public XeControllerComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            item?.AddTag(Tags.DontSellItems);
            item?.AddTag(Tags.DontTakeItems);
            IsActive = true;
        }

        public static (int MaxBandwidth, float MaxWirelessWatts) ComputeEffectiveTierSpecs(
            int coreTier,
            int baseBandwidth,
            float baseWirelessWatts)
        {
            int safeBaseBw = Math.Max(1, baseBandwidth);
            float safeBaseW = Math.Max(500f, baseWirelessWatts);
            return coreTier switch
            {
                >= 3 => (Math.Max(safeBaseBw, 64), Math.Max(safeBaseW, 18000f)),
                2 => (Math.Max(safeBaseBw, 32), Math.Max(safeBaseW, 8000f)),
                _ => (safeBaseBw, safeBaseW)
            };
        }

        public static float ComputeChargeDrainKwMin(float watts, float deltaTimeSeconds)
        {
            return (Math.Max(0f, watts) / 1000f) * (Math.Max(0f, deltaTimeSeconds) / 60f);
        }

        public static bool CanDrawFromPowerContainer(float currentCharge, float capacity, float reserveRatio)
        {
            if (capacity <= 0.0001f) { return false; }
            float safeReserve = Math.Clamp(reserveRatio, 0f, 0.95f);
            return (currentCharge / capacity) > safeReserve;
        }

        public static float ComputeBrownoutAssistWatts(float totalLoadWatts, float gridVoltage, float maxTransferWatts)
        {
            if (gridVoltage >= 0.85f || totalLoadWatts <= 0.1f || maxTransferWatts <= 0.1f)
            {
                return 0f;
            }
            float clampedV = Math.Clamp(gridVoltage, 0f, 1f);
            float deficit = totalLoadWatts * (1.0f - clampedV);
            return Math.Min(deficit, maxTransferWatts);
        }

        public static float ComputeRemainingAfterDrain(float currentCharge, float capacity, float reserveRatio, float drainKwMin)
        {
            float safeCapacity = Math.Max(0f, capacity);
            float floorCharge = safeCapacity * Math.Clamp(reserveRatio, 0f, 0.95f);
            float remaining = Math.Max(0f, currentCharge) - Math.Max(0f, drainKwMin);
            return Math.Max(floorCharge, remaining);
        }

        public override void Load(ContentXElement componentElement, bool usePrefabValues, IdRemap idRemap, bool isItemSwap)
        {
            base.Load(componentElement, usePrefabValues, idRemap, isItemSwap);
            _cabinetRules = null;
            _cabinetAnchors = null;
            _pendingExternalRules = null;
            if (isItemSwap || idRemap == null || ReferenceEquals(idRemap, IdRemap.DiscardId))
            {
                return;
            }
            if (LinkedPowerContainerId > 0 && LinkedPowerContainerId <= ushort.MaxValue)
            {
                LinkedPowerContainerId = idRemap.GetOffsetId(LinkedPowerContainerId);
            }
            if (!string.IsNullOrWhiteSpace(WirelessPowerDevicesBlob))
            {
                WirelessPowerDevicesBlob = XeWirelessPowerGridService.RemapSerializedEntries(
                    WirelessPowerDevicesBlob,
                    id => idRemap.GetOffsetId(id));
            }
            if (!string.IsNullOrWhiteSpace(VanillaDisplayBindingsBlob))
            {
                VanillaDisplayBindingsBlob = XenoEnergistics.Display.XeVanillaDisplayCodec.RemapSerializedBindings(
                    VanillaDisplayBindingsBlob,
                    id => idRemap.GetOffsetId(id));
            }
            if (!string.IsNullOrWhiteSpace(_cabinetRulesBlob))
            {
                if (XeCabinetRuleCodec.TryDeserializeEntries(_cabinetRulesBlob, out _))
                {
                    _preserveCorruptCabinetRulesRaw = false;
                    _cabinetRulesBlob = XeCabinetRuleCodec.RemapSerializedRulesWithAnchors(
                        _cabinetRulesBlob,
                        id => idRemap.GetOffsetId(id),
                        out var remappedRules,
                        out var remappedAnchors,
                        out var pendingExternal);
                    _cabinetRules = remappedRules;
                    _cabinetAnchors = remappedAnchors;
                    _pendingExternalRules = pendingExternal;
                }
                else
                {
                    _preserveCorruptCabinetRulesRaw = true;
                    _cabinetRules = new Dictionary<ushort, XeBusConfig>();
                    _cabinetAnchors = new Dictionary<ushort, XeCabinetRuleAnchor>();
                    _pendingExternalRules = new List<XeCabinetRuleEntry>();
                }
            }
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            item?.AddTag(Tags.DontSellItems);
            item?.AddTag(Tags.DontTakeItems);
            XeNodeRegistry.Register(item);
            IsActive = true;
            currPowerConsumption = PowerConsumption;
            _cachedHostBayContainer = item?.GetComponent<ItemContainer>();
            _cachedHostBayContainer?.OnContainedItemsChanged.RegisterOverwriteExisting(HostBayChangedListenerId, OnHostBayChanged);
            _modulesDirty = true;
            RefreshInstalledModules();
            if (item?.Submarine != null)
            {
                XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
            }
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public override void OnMapLoaded()
        {
            base.OnMapLoaded();
            XeNodeRegistry.Register(item);
            IsActive = true;
            if (_cachedHostBayContainer == null)
            {
                _cachedHostBayContainer = item?.GetComponent<ItemContainer>();
            }
            _cachedHostBayContainer?.OnContainedItemsChanged.RegisterOverwriteExisting(HostBayChangedListenerId, OnHostBayChanged);
            RefreshInstalledModules();
            if (item?.Submarine != null)
            {
                XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
            }
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        protected override void RemoveComponentSpecific()
        {
            int subId = item?.Submarine?.ID ?? 0;
            (_cachedHostBayContainer ?? item?.GetComponent<ItemContainer>())?.OnContainedItemsChanged.TryDeregister(HostBayChangedListenerId);
            _cachedHostBayContainer = null;
            _cachedAutoCoupledPc = null;
            _lastAutoCoupleScanTime = double.NegativeInfinity;
            _modulesDirty = true;
            if (item != null)
            {
                XeNodeRegistry.Unregister(item.ID);
            }
            if (subId != 0)
            {
                XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(subId);
                if (Authority.IsServerAuthority &&
                    !XeRuntime.IsItemRemovalBlocked() &&
                    item?.Submarine != null &&
                    !item.Submarine.Removed)
                {
                    XenoEnergistics.Display.XeVanillaDisplayService.PersistSubmarineBindings(item.Submarine);
                    XeWirelessPowerGridService.PersistSubmarineEnrollments(item.Submarine);
                }
            }
            ActiveSource = XePowerHubSource.None;
            IsSupplyingShipWireless = false;
            WirelessLoadWatts = 0f;
            ShipWirelessLoadWatts = 0f;
            SuppliedNodeCount = 0;
            EffectiveWirelessVoltage = 0f;
            _desiredChargeWatts = 0f;
            _appliedChargeWatts = 0f;
            _appliedDischargeWatts = 0f;
            _dischargeCooldownSeconds = 0f;
            _internalWirelessAssistWatts = 0f;
            _lastGridBreakdown = default;
            if (Authority.IsServerAuthority && item != null)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            base.RemoveComponentSpecific();
        }

        public void EnsureModulesFresh()
        {
            if (_modulesDirty || (Timing.TotalTime - _lastModuleRefreshTime) >= XeTickCadence.ModuleFallbackRefreshSeconds)
            {
                RefreshInstalledModules();
            }
        }

        public void RefreshInstalledModules()
        {
            if (!XeRuntime.IsMainThread)
            {
                _modulesDirty = true;
                return;
            }
            int tier = 1;
            bool wp = false;
            bool ap = false;
            bool bridge = false;
            bool floorCollector = false;

            _cachedHostBayContainer ??= item?.GetComponent<ItemContainer>();
            var inv = _cachedHostBayContainer?.Inventory;
            if (inv != null)
            {
                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    using var slotSnap = XeInventorySnapshot.SnapshotSlot(inv, slot);
                    for (int idx = 0; idx < slotSnap.Count; idx++)
                    {
                        var it = slotSnap[idx];
                        if (it == null || it.Removed) { continue; }
                        Identifier id = it.Prefab.Identifier;
                        if (XeModuleCatalog.TryGet(id, out var modDesc))
                        {
                            switch (modDesc.Role)
                            {
                                case XeModuleRole.CoreTier:
                                    tier = Math.Max(tier, modDesc.CoreTier);
                                    break;
                                case XeModuleRole.WirelessPower:
                                    wp = true;
                                    break;
                                case XeModuleRole.WirelessAp:
                                    ap = true;
                                    break;
                                case XeModuleRole.WirelessBridge:
                                    bridge = true;
                                    break;
                                case XeModuleRole.FloorCollector:
                                    floorCollector = true;
                                    break;
                            }
                        }
                    }
                }
            }

            _installedCoreTier = tier;
            _hasWirelessPowerModule = wp;
            _hasWirelessApModule = ap;
            _hasWirelessBridgeModule = bridge;
            _hasFloorCollectorModule = floorCollector;
            _modulesDirty = false;
            _lastModuleRefreshTime = Timing.TotalTime;
        }

        private void OnHostBayChanged(ItemContainer container)
        {
            _modulesDirty = true;
            if (!XeRuntime.IsMainThread)
            {
                XeServices.Network?.MarkTopologyDirty();
                return;
            }
            RefreshInstalledModules();
            if (item?.Submarine != null)
            {
                XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
            }
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        private bool _preserveCorruptCabinetRulesRaw;

        private Dictionary<ushort, XeBusConfig> EnsureCabinetRules()
        {
            if (_cabinetRules != null && _cabinetAnchors != null && _pendingExternalRules != null)
            {
                return _cabinetRules;
            }

            var rules = new Dictionary<ushort, XeBusConfig>();
            var anchors = new Dictionary<ushort, XeCabinetRuleAnchor>();
            var pending = new List<XeCabinetRuleEntry>();
            if (!XeCabinetRuleCodec.TryDeserializeEntries(_cabinetRulesBlob, out var entries))
            {
                _preserveCorruptCabinetRulesRaw = true;
                _cabinetRules = rules;
                _cabinetAnchors = anchors;
                _pendingExternalRules = pending;
                return rules;
            }
            _preserveCorruptCabinetRulesRaw = false;
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.Config == null || XeCabinetRuleCodec.IsDefaultConfig(entry.Config)) { continue; }
                if (entry.CabinetId != 0)
                {
                    rules[entry.CabinetId] = entry.Config.Clone();
                    if (!string.IsNullOrWhiteSpace(entry.PrefabId))
                    {
                        anchors[entry.CabinetId] = new XeCabinetRuleAnchor(
                            entry.PrefabId,
                            entry.SubName ?? string.Empty,
                            entry.LocalX ?? 0f,
                            entry.LocalY ?? 0f);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(entry.PrefabId))
                {
                    pending.Add(new XeCabinetRuleEntry
                    {
                        CabinetId = 0,
                        Config = entry.Config.Clone(),
                        PrefabId = entry.PrefabId,
                        SubName = string.IsNullOrWhiteSpace(entry.SubName) ? null : entry.SubName,
                        LocalX = entry.LocalX,
                        LocalY = entry.LocalY
                    });
                }
            }

            _cabinetRules = rules;
            _cabinetAnchors = anchors;
            _pendingExternalRules = pending;
            return rules;
        }

        public bool HasPendingExternalRules
        {
            get
            {
                EnsureCabinetRules();
                return _pendingExternalRules != null && _pendingExternalRules.Count > 0;
            }
        }

        public IReadOnlyCollection<ushort> GetConfiguredCabinetIds()
        {
            return EnsureCabinetRules().Keys;
        }

        public bool MatchesSavedAnchorOrLegacy(ushort cabinetId, Item? targetItem)
        {
            if (cabinetId == 0 || targetItem == null || targetItem.Removed || targetItem.Prefab == null)
            {
                return false;
            }
            EnsureCabinetRules();
            if (_cabinetAnchors == null ||
                !_cabinetAnchors.TryGetValue(cabinetId, out var anchor) ||
                string.IsNullOrWhiteSpace(anchor.PrefabId))
            {
                return true;
            }

            if (!string.Equals(anchor.PrefabId, targetItem.Prefab.Identifier.Value, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            Vector2 pos = targetItem.Position;
            float dy = pos.Y - anchor.LocalY;
            float dx1 = pos.X - anchor.LocalX;
            float dx2 = pos.X + anchor.LocalX;
            float dSq = MathF.Min(dx1 * dx1 + dy * dy, dx2 * dx2 + dy * dy);
            return dSq <= 16f * 16f;
        }

        public override XElement Save(XElement parentElement)
        {
            RefreshLiveAnchorsBeforeSave();
            return base.Save(parentElement);
        }

        private void RefreshLiveAnchorsBeforeSave()
        {
            if (_cabinetRules != null && _cabinetRules.Count > 0 && !_preserveCorruptCabinetRulesRaw)
            {
                bool anyChanged = false;
                _cabinetAnchors ??= new Dictionary<ushort, XeCabinetRuleAnchor>();
                foreach (ushort cabId in _cabinetRules.Keys)
                {
                    if (Entity.FindEntityByID(cabId) is not Item cab || cab.Removed || cab.Prefab == null)
                    {
                        continue;
                    }
                    var fresh = XeEntityAnchor.Capture(cab);
                    if (!fresh.IsValid) { continue; }
                    var freshAnchor = new XeCabinetRuleAnchor(fresh.PrefabId, fresh.SubName, fresh.LocalX, fresh.LocalY);
                    if (!_cabinetAnchors.TryGetValue(cabId, out var prev) ||
                        !string.Equals(prev.PrefabId, freshAnchor.PrefabId, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(prev.SubName, freshAnchor.SubName, StringComparison.OrdinalIgnoreCase) ||
                        MathF.Abs(prev.LocalX - freshAnchor.LocalX) > 0.5f ||
                        MathF.Abs(prev.LocalY - freshAnchor.LocalY) > 0.5f)
                    {
                        _cabinetAnchors[cabId] = freshAnchor;
                        anyChanged = true;
                    }
                }
                if (anyChanged)
                {
                    _cabinetRulesBlob = XeCabinetRuleCodec.SerializeWithAnchors(_cabinetRules, _cabinetAnchors, _pendingExternalRules);
                }
            }

            if (Authority.IsServerAuthority &&
                XeSessionLifecycle.CanMutatePersistentState &&
                item?.Submarine != null &&
                !item.Submarine.Removed)
            {
                XenoEnergistics.Display.XeVanillaDisplayService.PersistSubmarineBindings(item.Submarine);
                XeWirelessPowerGridService.PersistSubmarineEnrollments(item.Submarine);
            }
        }

        private int FindMatchingPendingExternalRuleIndex(Item? containerItem, bool allowCrossSubNameFallback = false)
        {
            if (containerItem == null || containerItem.Removed || containerItem.Prefab == null) { return -1; }
            EnsureCabinetRules();
            if (_pendingExternalRules == null || _pendingExternalRules.Count == 0)
            {
                return -1;
            }

            string prefabId = containerItem.Prefab.Identifier.Value;
            string subName = containerItem.Submarine?.Info?.Name ?? string.Empty;
            Vector2 pos = containerItem.Position;

            int matchIdx = -1;
            float bestDistSq = 16f * 16f;
            int fallbackMatches = 0;
            int fallbackIdx = -1;
            float fallbackBestDistSq = 16f * 16f;
            for (int i = 0; i < _pendingExternalRules.Count; i++)
            {
                var p = _pendingExternalRules[i];
                if (p?.Config == null || string.IsNullOrWhiteSpace(p.PrefabId)) { continue; }
                if (!string.Equals(p.PrefabId, prefabId, StringComparison.OrdinalIgnoreCase)) { continue; }
                if (!p.LocalX.HasValue || !p.LocalY.HasValue) { continue; }

                float dy = pos.Y - p.LocalY.Value;
                float dx1 = pos.X - p.LocalX.Value;
                float dx2 = pos.X + p.LocalX.Value;
                float dSq = MathF.Min(dx1 * dx1 + dy * dy, dx2 * dx2 + dy * dy);
                if (dSq > 16f * 16f) { continue; }

                bool hasPendingSub = !string.IsNullOrWhiteSpace(p.SubName);
                bool hasCandSub = !string.IsNullOrWhiteSpace(subName);
                bool subMatches = (!hasPendingSub && !hasCandSub) ||
                                  (hasPendingSub && hasCandSub && string.Equals(p.SubName, subName, StringComparison.OrdinalIgnoreCase)) ||
                                  (!hasPendingSub && allowCrossSubNameFallback);
                if (subMatches)
                {
                    if (dSq <= bestDistSq)
                    {
                        bestDistSq = dSq;
                        matchIdx = i;
                    }
                }
                else if (allowCrossSubNameFallback)
                {
                    fallbackMatches++;
                    if (dSq <= fallbackBestDistSq)
                    {
                        fallbackBestDistSq = dSq;
                        fallbackIdx = i;
                    }
                }
            }
            if (matchIdx < 0 && allowCrossSubNameFallback && fallbackMatches == 1)
            {
                matchIdx = fallbackIdx;
            }
            return matchIdx;
        }

        public bool RemovePendingExternalRuleForItem(Item? containerItem)
        {
            if (containerItem == null) { return false; }
            var rules = EnsureCabinetRules();
            if (_preserveCorruptCabinetRulesRaw) { return false; }
            int matchIdx = FindMatchingPendingExternalRuleIndex(containerItem, allowCrossSubNameFallback: true);
            if (matchIdx < 0) { return false; }
            _pendingExternalRules!.RemoveAt(matchIdx);
            _cabinetRulesBlob = XeCabinetRuleCodec.SerializeWithAnchors(rules, _cabinetAnchors, _pendingExternalRules);
            return true;
        }

        public bool TryClaimPendingExternalRule(Item? containerItem, bool allowCrossSubNameFallback = false)
        {
            if (containerItem == null || containerItem.Removed || containerItem.Prefab == null) { return false; }
            var rules = EnsureCabinetRules();
            if (_pendingExternalRules == null || _pendingExternalRules.Count == 0 || rules.ContainsKey(containerItem.ID))
            {
                return false;
            }

            int matchIdx = FindMatchingPendingExternalRuleIndex(containerItem, allowCrossSubNameFallback);
            if (matchIdx < 0) { return false; }

            string prefabId = containerItem.Prefab.Identifier.Value;
            string subName = containerItem.Submarine?.Info?.Name ?? string.Empty;
            Vector2 pos = containerItem.Position;

            var matched = _pendingExternalRules[matchIdx];
            _pendingExternalRules.RemoveAt(matchIdx);
            rules[containerItem.ID] = matched.Config.Clone();
            _cabinetAnchors![containerItem.ID] = new XeCabinetRuleAnchor(prefabId, subName, pos.X, pos.Y);
            if (_preserveCorruptCabinetRulesRaw)
            {
                // Preserve unreadable raw blob read-only instead of silently overwriting it on an unrelated edit.
                return true;
            }
            _cabinetRulesBlob = XeCabinetRuleCodec.SerializeWithAnchors(rules, _cabinetAnchors, _pendingExternalRules);
            return true;
        }

        public bool HasCabinetConfig(ushort cabinetId)
        {
            return cabinetId != 0 && EnsureCabinetRules().ContainsKey(cabinetId);
        }

        public XeBusConfig GetCabinetConfig(ushort cabinetId)
        {
            if (cabinetId != 0 && EnsureCabinetRules().TryGetValue(cabinetId, out var cfg) && cfg != null)
            {
                return cfg.Clone();
            }
            return new XeBusConfig();
        }

        public void SetCabinetConfig(ushort cabinetId, XeBusConfig config)
        {
            if (cabinetId == 0 || config == null) { return; }
            var rules = EnsureCabinetRules();
            if (XeCabinetRuleCodec.IsDefaultConfig(config))
            {
                rules.Remove(cabinetId);
                _cabinetAnchors?.Remove(cabinetId);
            }
            else
            {
                var safe = config.Clone();
                if (!Enum.IsDefined(typeof(XeBusRole), safe.Role)) { safe.Role = XeBusRole.Storage; }
                if (!Enum.IsDefined(typeof(XeAccessMode), safe.AccessMode)) { safe.AccessMode = XeAccessMode.ReadWrite; }
                safe.Priority = Math.Clamp(safe.Priority, -999, 999);
                safe.AllowTags = ClampRuleString(safe.AllowTags);
                safe.DenyTags = ClampRuleString(safe.DenyTags);
                safe.StockQuota = ClampRuleString(safe.StockQuota);
                safe.KeepList = ClampRuleString(safe.KeepList);
                rules[cabinetId] = safe;

                if (Entity.FindEntityByID(cabinetId) is Item cab && !cab.Removed && cab.Prefab != null)
                {
                    var captured = XeEntityAnchor.Capture(cab);
                    if (captured.IsValid)
                    {
                        _cabinetAnchors![cabinetId] = new XeCabinetRuleAnchor(
                            captured.PrefabId,
                            captured.SubName,
                            captured.LocalX,
                            captured.LocalY);
                    }
                }
                // Preserve existing anchor when entity is currently unloaded/not found
            }
            if (_preserveCorruptCabinetRulesRaw)
            {
                // Preserve unreadable raw blob read-only instead of silently overwriting it on an unrelated edit.
                return;
            }
            _cabinetRulesBlob = XeCabinetRuleCodec.SerializeWithAnchors(rules, _cabinetAnchors, _pendingExternalRules);
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        private static string ClampRuleString(string? value)
        {
            const int MaxRuleStringLength = 512;
            if (string.IsNullOrEmpty(value)) { return string.Empty; }
            return value.Length <= MaxRuleStringLength ? value : value.Substring(0, MaxRuleStringLength);
        }

        public bool RemoveCabinetConfig(ushort cabinetId)
        {
            if (cabinetId == 0) { return false; }
            var rules = EnsureCabinetRules();
            if (_preserveCorruptCabinetRulesRaw) { return false; }
            bool removedRule = rules.Remove(cabinetId);
            bool removedAnchor = _cabinetAnchors?.Remove(cabinetId) ?? false;
            bool removedPending = false;
            if (_pendingExternalRules != null && _pendingExternalRules.Count > 0 &&
                Entity.FindEntityByID(cabinetId) is Item targetItem)
            {
                int idx = FindMatchingPendingExternalRuleIndex(targetItem);
                if (idx >= 0)
                {
                    _pendingExternalRules.RemoveAt(idx);
                    removedPending = true;
                }
            }
            if (!removedRule && !removedAnchor && !removedPending) { return false; }
            _cabinetRulesBlob = XeCabinetRuleCodec.SerializeWithAnchors(rules, _cabinetAnchors, _pendingExternalRules);
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
            return true;
        }

        public void PruneCabinetConfigs(IReadOnlyCollection<ushort>? validCabinetIds)
        {
            var rules = EnsureCabinetRules();
            if (rules.Count == 0) { return; }

            var validSet = validCabinetIds as HashSet<ushort>;
            if (validSet == null && validCabinetIds != null)
            {
                validSet = new HashSet<ushort>(validCabinetIds);
            }

            List<ushort>? toRemove = null;
            foreach (var cabId in rules.Keys)
            {
                if (validSet == null || !validSet.Contains(cabId))
                {
                    toRemove ??= new List<ushort>();
                    toRemove.Add(cabId);
                }
            }
            if (toRemove == null || toRemove.Count == 0) { return; }
            for (int i = 0; i < toRemove.Count; i++)
            {
                rules.Remove(toRemove[i]);
                _cabinetAnchors?.Remove(toRemove[i]);
            }
            _cabinetRulesBlob = XeCabinetRuleCodec.SerializeWithAnchors(rules, _cabinetAnchors, _pendingExternalRules);
        }

        public float GetExternalGridInputWatts()
        {
            var grid = powerIn?.Grid;
            if (grid == null)
            {
                return 0f;
            }
            if (_lastGridBreakdown.UpstreamGeneratorWatts > 0.01f || _lastGridBreakdown.VanillaBatteryOutputWatts > 0.01f)
            {
                return _lastGridBreakdown.UpstreamGeneratorWatts;
            }
            return XeGridPowerAnalyzer.AnalyzeGrid(grid).UpstreamGeneratorWatts;
        }

        public override float GetCurrentPowerConsumption(Connection? connection = null)
        {
            if (!IsHealthy || item?.Submarine == null)
            {
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            if (connection != powerIn || !HasWiredPowerInput)
            {
                if (!HasWiredPowerInput)
                {
                    _desiredChargeWatts = 0f;
                    _appliedChargeWatts = 0f;
                    _appliedDischargeWatts = 0f;
                }
                return 0f;
            }

            // On single-port <input name="power" maxwires="1" />, XeControllerComponent ALWAYS reports
            // positive load (self + wireless + smooth charging). Reverse discharge at Battery priority
            // is registered concurrently by sibling XePowerBusEmitterComponent on the same wire.
            currPowerConsumption = PowerConsumption + Math.Max(0f, WirelessLoadWatts);
            if (_desiredChargeWatts > 0.5f)
            {
                _appliedChargeWatts = _desiredChargeWatts;
                currPowerConsumption += _desiredChargeWatts;
            }
            else
            {
                _appliedChargeWatts = 0f;
            }

            item.GetComponent<Repairable>()?.AdjustPowerConsumption(ref currPowerConsumption);
            return currPowerConsumption;
        }

        public override PowerRange MinMaxPowerOut(Connection conn, float load = 0f)
        {
            // Reverse discharge is emitted exclusively by companion XePowerBusEmitterComponent
            // so load and Battery-priority discharge coexist cleanly on the single power wire.
            return PowerRange.Zero;
        }

        public override float GetConnectionPowerOut(Connection conn, float power, PowerRange minMaxPower, float load)
        {
            return 0f;
        }

        internal bool ShouldRegisterPowerBusEmitter()
        {
            if (!IsHealthy || item?.Submarine == null || !HasWiredPowerInput || HubMode == XePowerHubMode.XeOnly)
            {
                _appliedDischargeWatts = 0f;
                return false;
            }

            var snap = XeEnergyPoolService.GetSnapshot(item.Submarine.ID);
            if (snap.CapacityWMin <= 0.01f)
            {
                _appliedDischargeWatts = 0f;
                return false;
            }

            return true;
        }

        internal PowerRange ComputeEmitterMinMaxPowerOut(Connection conn, float load = 0f)
        {
            if (!IsHealthy || conn != powerIn || !HasWiredPowerInput || item?.Submarine == null || HubMode == XePowerHubMode.XeOnly)
            {
                return PowerRange.Zero;
            }

            var snap = XeEnergyPoolService.GetSnapshot(item.Submarine.ID);
            float maxOut = XeEnergyPoolService.ComputeEffectiveDischargeMaxWatts(
                snap.StoredWMin,
                snap.CapacityWMin,
                ReserveRatio,
                snap.MaxTransferWatts,
                HubMode,
                PhysicsTickStep);
            return maxOut > 0.5f ? new PowerRange(0f, maxOut) : PowerRange.Zero;
        }

        internal float ComputeEmitterPowerOut(Connection conn, float power, PowerRange minMaxPower, float load)
        {
            if (!IsHealthy || conn != powerIn || !HasWiredPowerInput || item?.Submarine == null || minMaxPower.Max <= 0.01f || HubMode == XePowerHubMode.XeOnly)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            // Only discharge when higher-priority sources (Reactor/Relays) fail to cover real non-charging ship load.
            // This prevents self-supplying our own charging ramp while still guaranteeing 0ms blackout takeover
            // if a live reactor cuts out abruptly mid-charge (energy stays strictly conserved via effectiveChargeW - effectiveDischargeW).
            float nonChargeLoad = Math.Max(0f, load - _appliedChargeWatts);
            if (nonChargeLoad <= 0.1f || power >= nonChargeLoad * XeEnergyPoolService.DeficitDischargeRatio - 0.1f)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            float maxOut = ComputeEmitterMinMaxPowerOut(conn, load).Max;
            if (maxOut <= 0.01f)
            {
                _appliedDischargeWatts = 0f;
                return 0f;
            }

            float exported = MathHelper.Clamp((load - power) / minMaxPower.Max, 0f, 1f) * maxOut;
            _appliedDischargeWatts = exported;
            return exported;
        }

        public override void GridResolved(Connection conn)
        {
            if (!IsHealthy || item?.Submarine == null || conn != powerIn || !HasWiredPowerInput || conn?.Grid == null)
            {
                return;
            }

            int subId = item.Submarine.ID;
            var grid = conn.Grid;
            _lastGridBreakdown = XeGridPowerAnalyzer.AnalyzeGrid(grid);

            var snap = XeEnergyPoolService.GetSnapshot(subId);
            if (snap.CapacityWMin <= 0.01f)
            {
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
                _dischargeCooldownSeconds = 0f;
                _internalWirelessAssistWatts = 0f;
                return;
            }

            if (HubMode == XePowerHubMode.XeOnly)
            {
                _appliedDischargeWatts = 0f;
            }

            if (Authority.IsServerAuthority)
            {
                // Strict energy conservation: cap effective charge efficiency at 1.0V (no free energy on overvoltage spikes)
                // and subtract every watt emitted onto the grid by sibling XePowerBusEmitterComponent.
                float effectiveChargeW = (_appliedChargeWatts > 0.5f && grid.Voltage >= MinVoltage)
                    ? _appliedChargeWatts * Math.Clamp(grid.Voltage, 0.5f, 1.0f)
                    : 0f;
                float effectiveDischargeW = _appliedDischargeWatts > 0.5f ? _appliedDischargeWatts : 0f;
                float netGridFlowW = effectiveChargeW - effectiveDischargeW;
                if (Math.Abs(netGridFlowW) > 0.5f)
                {
                    XeEnergyPoolService.ApplyEnergyDeltaWatts(subId, netGridFlowW, PhysicsTickStep);
                }
            }

            bool isDischarging = _appliedDischargeWatts > 0.5f;
            if (isDischarging)
            {
                _dischargeCooldownSeconds = XeEnergyPoolService.DischargeToChargeCooldownSeconds;
            }
            else if (_dischargeCooldownSeconds > 0f)
            {
                _dischargeCooldownSeconds = Math.Max(0f, _dischargeCooldownSeconds - PhysicsTickStep);
            }

            float rawChargePower = Math.Max(0f, grid.Power - _appliedDischargeWatts);
            float rawChargeLoad = Math.Max(0f, grid.Load - _appliedChargeWatts);
            int wiredHubShareDiv = Math.Max(1, XeWirelessPowerGridService.CountWiredPowerInputControllersOnSub(subId));
            float chargeLimitWatts = (snap.MaxChargeWatts / wiredHubShareDiv) * Math.Clamp(ChargeRateLimitRatio, 0.0f, 1.0f);

            _desiredChargeWatts = XeEnergyPoolService.ComputeSmoothChargeWatts(
                _desiredChargeWatts,
                grid.Voltage,
                rawChargePower,
                rawChargeLoad,
                _lastGridBreakdown.UpstreamGeneratorWatts,
                _lastGridBreakdown.VanillaBatteryOutputWatts,
                snap.StoredWMin,
                snap.CapacityWMin,
                chargeLimitWatts,
                isDischarging: isDischarging,
                dischargeCooldownSeconds: _dischargeCooldownSeconds,
                tickSeconds: PhysicsTickStep);

            if (Authority.IsServerAuthority &&
                _appliedChargeWatts <= 0.5f &&
                _appliedDischargeWatts <= 0.5f &&
                _desiredChargeWatts <= 0.5f)
            {
                XeEnergyPoolService.ClearNetFlow(subId);
            }
        }

        public PowerContainer? ResolveCoupledPowerContainer()
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return null;
            }

            if (LinkedPowerContainerId > 0 && LinkedPowerContainerId <= ushort.MaxValue)
            {
                var explicitItem = Entity.FindEntityByID((ushort)LinkedPowerContainerId) as Item;
                var explicitPc = TryAsValidContainer(explicitItem);
                if (explicitPc != null)
                {
                    return explicitPc;
                }
            }

            if (item.linkedTo != null && item.linkedTo.Count > 0)
            {
                for (int i = 0; i < item.linkedTo.Count; i++)
                {
                    var linkedPc = TryAsValidContainer(item.linkedTo[i] as Item);
                    if (linkedPc != null)
                    {
                        return linkedPc;
                    }
                }
            }

            if (AutoCoupleRadius <= 1f)
            {
                return null;
            }

            float maxDistSq = AutoCoupleRadius * AutoCoupleRadius;
            double now = Timing.TotalTime;
            if ((now - _lastAutoCoupleScanTime) < XeTickCadence.PowerContainerAutoCoupleSeconds)
            {
                if (_cachedAutoCoupledPc != null)
                {
                    var cachedItem = _cachedAutoCoupledPc.Item;
                    if (TryAsValidContainer(cachedItem) != null &&
                        Vector2.DistanceSquared(item.WorldPosition, cachedItem!.WorldPosition) <= maxDistSq)
                    {
                        return _cachedAutoCoupledPc;
                    }
                    _cachedAutoCoupledPc = null;
                }
                else
                {
                    return null;
                }
            }

            var hostSub = item.Submarine;
            if (hostSub == null)
            {
                return null;
            }

            float bestDistSq = maxDistSq;
            PowerContainer? best = null;
            var hostPos = item.WorldPosition;
            var containers = SubmarineEntityIndex.GetSnapshot(hostSub).PowerContainers;
            for (int i = 0; i < containers.Count; i++)
            {
                var pcCand = containers[i];
                var candidate = pcCand?.Item;
                if (candidate == null || candidate.Removed || candidate.ParentInventory != null || candidate.Submarine != hostSub)
                {
                    continue;
                }

                float distSq = Vector2.DistanceSquared(hostPos, candidate.WorldPosition);
                if (distSq > bestDistSq)
                {
                    continue;
                }

                var pc = TryAsValidContainer(candidate);
                if (pc == null) { continue; }

                bestDistSq = distSq;
                best = pc;
            }

            _cachedAutoCoupledPc = best;
            _lastAutoCoupleScanTime = now;
            return best;
        }

        public void SetExplicitCoupledContainer(ushort containerId)
        {
            LinkedPowerContainerId = containerId;
            _cachedAutoCoupledPc = null;
            _lastAutoCoupleScanTime = double.NegativeInfinity;
            if (item == null || item.Removed) { return; }

            if (item.linkedTo != null)
            {
                for (int i = item.linkedTo.Count - 1; i >= 0; i--)
                {
                    if (item.linkedTo[i] is Item oldTarget && oldTarget.GetComponent<PowerContainer>() != null)
                    {
                        item.RemoveLinked(oldTarget);
                    }
                }
            }

            if (containerId != 0 &&
                Entity.FindEntityByID(containerId) is Item newTarget &&
                !newTarget.Removed &&
                newTarget.GetComponent<PowerContainer>() != null &&
                item.linkedTo != null &&
                !item.linkedTo.Contains(newTarget))
            {
                item.linkedTo.Add(newTarget);
            }
            if (item.Submarine != null)
            {
                XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
            }
        }

        /// <summary>
        /// Synchronously updates WirelessLoadWatts right after Powered.UpdateGrids rebuilds grids
        /// (before Powered.UpdatePower evaluates GetCurrentPowerConsumption) without touching ActiveSource
        /// on newly created unsolved GridInfo instances (where Voltage is transiently 0.0V).
        /// Prevents 1-frame 4V+ overvoltage spikes on EnrollSubmarine and 2x load brownouts on UnenrollAll.
        /// </summary>
        public void SyncWirelessLoadImmediate(float shipWirelessWatts, int activeHubCount)
        {
            if (!IsHealthy) { return; }
            EnsureModulesFresh();
            int div = Math.Max(1, activeHubCount);
            float shipShareW = IsWirelessPowerUnlocked ? Math.Max(0f, shipWirelessWatts) / div : 0f;
            float xeOnlyW = Math.Max(0f, WirelessLoadWatts - ShipWirelessLoadWatts);
            ShipWirelessLoadWatts = shipShareW;
            WirelessLoadWatts = xeOnlyW + shipShareW;
        }

        public void UpdateWirelessSupply(
            float deltaTime,
            float unwiredXeWatts,
            int unwiredXeNodeCount,
            float shipWirelessWatts,
            int shipConsumerCount,
            int activeHubCount)
        {
            if (!IsHealthy)
            {
                if (_lastHealthyForWireless && item?.Submarine != null)
                {
                    _lastHealthyForWireless = false;
                    XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
                }
                ActiveSource = XePowerHubSource.None;
                IsSupplyingShipWireless = false;
                WirelessLoadWatts = 0f;
                ShipWirelessLoadWatts = 0f;
                SuppliedNodeCount = 0;
                CoupledContainerId = 0;
                CoupledChargeRatio = 0f;
                EffectiveWirelessVoltage = 0f;
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
                _internalWirelessAssistWatts = 0f;
                return;
            }

            if (!_lastHealthyForWireless)
            {
                _lastHealthyForWireless = true;
                if (item?.Submarine != null)
                {
                    XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
                }
            }

            bool wiredNow = HasWiredPowerInput;
            if (wiredNow != _lastWiredForWireless)
            {
                _lastWiredForWireless = wiredNow;
                if (item?.Submarine != null)
                {
                    XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
                }
            }

            if (!wiredNow)
            {
                _desiredChargeWatts = 0f;
                _appliedChargeWatts = 0f;
                _appliedDischargeWatts = 0f;
            }

            EnsureModulesFresh();
            int div = Math.Max(1, activeHubCount);
            float xeShareW = Math.Max(0f, unwiredXeWatts) / div;
            bool wirelessPowerUnlocked = IsWirelessPowerUnlocked;
            float shipShareW = wirelessPowerUnlocked ? Math.Max(0f, shipWirelessWatts) / div : 0f;
            int effectiveShipConsumers = wirelessPowerUnlocked ? shipConsumerCount : 0;

            var pc = ResolveCoupledPowerContainer();
            CoupledContainerId = pc?.Item?.ID ?? 0;
            CoupledChargeRatio = pc != null && pc.Capacity > 0.0001f
                ? Math.Clamp(pc.Charge / pc.Capacity, 0f, 1f)
                : 0f;

            bool wireOnline = HasWiredPowerInput && base.HasPower;

            // Priority 1: Wired grid power via single power port (companion XePowerBusEmitterComponent
            // natively handles Battery-priority grid brownout assist & blackout discharge on the same wire).
            if (wireOnline)
            {
                _internalWirelessAssistWatts = 0f;
                float effectiveV = Math.Clamp(Voltage, 0.5f, 2.0f);
                float totalWirelessDemandW = xeShareW + shipShareW;

                ActiveSource = XePowerHubSource.GridWire;
                IsSupplyingShipWireless = wirelessPowerUnlocked;
                WirelessLoadWatts = totalWirelessDemandW;
                ShipWirelessLoadWatts = shipShareW;
                SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount + effectiveShipConsumers);
                EffectiveWirelessVoltage = effectiveV;
                TouchRepairableIfLoaded();
                return;
            }

            _internalWirelessAssistWatts = 0f;

            // Priority 2: XE Energy Cells in Drives on the same submarine (strictly obey HubMode & ReserveRatio for ship wireless)
            if (item?.Submarine != null)
            {
                int subId = item.Submarine.ID;
                var poolSnap = XeEnergyPoolService.GetSnapshot(subId);
                float selfAndXeWatts = Math.Max(0f, PowerConsumption) + xeShareW;

                if (wirelessPowerUnlocked &&
                    shipShareW > 0.01f &&
                    XeEnergyPoolService.CanSupplyShipWirelessFromPool(poolSnap.StoredWMin, poolSnap.CapacityWMin, HubMode, ReserveRatio))
                {
                    float floor = XeEnergyPoolService.ComputeAllowedEmergencyFloorWMin(poolSnap.CapacityWMin, HubMode, ReserveRatio, forShipWireless: true);
                    if (XeEnergyPoolService.TryDrawWattsAboveFloor(subId, selfAndXeWatts + shipShareW, deltaTime, floor))
                    {
                        ActiveSource = XePowerHubSource.EnergyPool;
                        IsSupplyingShipWireless = true;
                        WirelessLoadWatts = xeShareW + shipShareW;
                        ShipWirelessLoadWatts = shipShareW;
                        SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount + effectiveShipConsumers);
                        EffectiveWirelessVoltage = 1.0f;
                        TouchRepairableIfLoaded();
                        return;
                    }
                }

                // XE-only survival draw (applies in XeOnly mode, when PeakShave hits ReserveRatio floor, or when no ship wireless load)
                if (XeEnergyPoolService.TryDrawWattsAboveFloor(subId, selfAndXeWatts, deltaTime, 0f))
                {
                    ActiveSource = XePowerHubSource.EnergyPool;
                    IsSupplyingShipWireless = false;
                    WirelessLoadWatts = xeShareW;
                    ShipWirelessLoadWatts = 0f;
                    SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount);
                    EffectiveWirelessVoltage = 1.0f;
                    TouchRepairableIfLoaded();
                    return;
                }
            }

            // Priority 3: Coupled vanilla Supercapacitor or Battery (zero-wire or UPS backup)
            if (pc != null && CanDrawFromPowerContainer(pc.Charge, pc.Capacity, ReserveRatio))
            {
                bool allowShip = wirelessPowerUnlocked && HubMode != XePowerHubMode.XeOnly;
                float drawW = Math.Max(0f, PowerConsumption) + xeShareW + (allowShip ? shipShareW : 0f);
                float drain = ComputeChargeDrainKwMin(drawW, deltaTime);
                if (drain > 0f)
                {
                    pc.Charge = ComputeRemainingAfterDrain(pc.Charge, pc.Capacity, ReserveRatio, drain);
                    CoupledChargeRatio = pc.Capacity > 0.0001f
                        ? Math.Clamp(pc.Charge / pc.Capacity, 0f, 1f)
                        : 0f;
                }

                ActiveSource = XePowerHubSource.PowerContainer;
                IsSupplyingShipWireless = allowShip;
                WirelessLoadWatts = xeShareW + (allowShip ? shipShareW : 0f);
                ShipWirelessLoadWatts = allowShip ? shipShareW : 0f;
                SuppliedNodeCount = Math.Max(0, unwiredXeNodeCount + (allowShip ? effectiveShipConsumers : 0));
                EffectiveWirelessVoltage = 1.0f;
                TouchRepairableIfLoaded();
                return;
            }

            ActiveSource = XePowerHubSource.None;
            IsSupplyingShipWireless = false;
            WirelessLoadWatts = 0f;
            ShipWirelessLoadWatts = 0f;
            SuppliedNodeCount = 0;
            EffectiveWirelessVoltage = 0f;
        }

        public XeControllerConfig GetConfig()
        {
            return new XeControllerConfig
            {
                StorageIdTags = StorageIdTags ?? string.Empty,
                AdminIdTags = AdminIdTags ?? string.Empty,
                CraftIdTags = CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(RestartDelaySeconds, 0f, 30f),
                AutoReturnDeconOutput = AutoReturnDeconOutput
            };
        }

        public void ApplyConfig(XeControllerConfig config)
        {
            StorageIdTags = config?.StorageIdTags?.Trim() ?? string.Empty;
            AdminIdTags = config?.AdminIdTags?.Trim() ?? string.Empty;
            CraftIdTags = config?.CraftIdTags?.Trim() ?? string.Empty;
            if (config != null)
            {
                RestartDelaySeconds = Math.Clamp(config.RestartDelaySeconds, 0f, 30f);
                AutoReturnDeconOutput = config.AutoReturnDeconOutput;
            }
            if (Authority.IsServerAuthority && item != null && !item.Removed)
            {
                XeServices.Network?.MarkTopologyDirty(item.ID);
            }
        }

        public bool TickEmergencyUps(float deltaTime, bool hasGridOrHubPower)
        {
            if (item == null || item.Removed || item.ParentInventory != null || deltaTime < 0f)
            {
                IsOnEmergencyUps = false;
                CanRunHeavyNodes = false;
                return false;
            }

            float dt = Math.Max(0f, deltaTime);
            Item? upsBattery = FindEmergencyBattery();

            if (hasGridOrHubPower)
            {
                IsOnEmergencyUps = false;
                if (upsBattery != null && upsBattery.Condition < upsBattery.MaxCondition)
                {
                    float rechargeRate = 2.5f * (upsBattery.MaxCondition / 100f);
                    upsBattery.Condition = Math.Min(upsBattery.MaxCondition, upsBattery.Condition + rechargeRate * dt);
                }

                if (!_wasMainPowered)
                {
                    _recoveryElapsed = 0f;
                }
                else
                {
                    _recoveryElapsed += dt;
                }
                _wasMainPowered = true;

                float delay = Math.Clamp(RestartDelaySeconds, 0f, 30f);
                CanRunHeavyNodes = _recoveryElapsed >= delay;
                return true;
            }

            _wasMainPowered = false;
            _recoveryElapsed = 0f;
            CanRunHeavyNodes = false;

            // Core-only UPS preservation: drain inserted mobilebattery gently (~2.7 min on 100% battery)
            if (upsBattery != null && upsBattery.Condition > 0.05f)
            {
                upsBattery.Condition = Math.Max(0f, upsBattery.Condition - 0.6f * dt);
                IsOnEmergencyUps = upsBattery.Condition > 0.05f;
                return IsOnEmergencyUps;
            }

            // Secondary UPS backup from XE drive Energy Cells on same submarine
            if (item.Submarine != null && XeEnergyPoolService.TryDrawEmergencyWatts(item.Submarine.ID, PowerConsumption, dt))
            {
                IsOnEmergencyUps = true;
                return true;
            }

            IsOnEmergencyUps = false;
            return false;
        }

        private Item? FindEmergencyBattery()
        {
            var inv = item?.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return null; }
            for (int i = 0; i < inv.Capacity; i++)
            {
                using var slotSnap = XeInventorySnapshot.SnapshotSlot(inv, i);
                for (int idx = 0; idx < slotSnap.Count; idx++)
                {
                    var it = slotSnap[idx];
                    if (it != null && !it.Removed && !it.IsInRemoveQueue &&
                        (it.HasTag(MobileBatteryTag) ||
                         XeLinkerComponent.MatchesPrefabOrVariant(it.Prefab, BatteryCellId) ||
                         XeLinkerComponent.MatchesPrefabOrVariant(it.Prefab, FulguriumBatteryCellId)))
                    {
                        return it;
                    }
                }
            }
            return null;
        }

        private PowerContainer? TryAsValidContainer(Item? candidate)
        {
            if (candidate == null || candidate.Removed || candidate.ParentInventory != null)
            {
                return null;
            }

            if (item == null || !ReferenceEquals(candidate.Submarine, item.Submarine))
            {
                return null;
            }

            return candidate.GetComponent<PowerContainer>();
        }

        private void TouchRepairableIfLoaded()
        {
            if (SuppliedNodeCount <= 0 || item == null) { return; }
            var repairable = item.GetComponent<Repairable>();
            if (repairable != null)
            {
                repairable.LastActiveTime = (float)Timing.TotalTime + 10f;
            }
        }
    }
}
