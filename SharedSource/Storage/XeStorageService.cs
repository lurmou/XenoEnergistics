using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Automation;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Storage
{
    /// <summary>
    /// Authoritative event-driven storage engine implementing AE2 NetworkStorage semantics,
    /// 100% real Item conservation, priority/2-pass routing, deposit tray absorption,
    /// BUFFER_IN auto-sort, PICKUP_OUT restocking, and throttled terminal delta pushes.
    /// </summary>
    public sealed partial class XeStorageService : IStorageService
    {
        public const int MaxBufferInStacksPerTick = 2;
        public const int MaxPickupOutMovesPerTick = 2;
        public const int MaxRefillStationMovesPerTick = 2;
        public const float MaxFallbackInteractDistance = 300f;
        private const float AutomationBusIntervalSeconds = 0.25f;
        private const float RefillStationIntervalSeconds = 1.0f;
        private const float CellPayloadFlushIntervalSeconds = 1.0f;

        private static readonly Identifier StorageChangedListenerId = new("XE_Storage_ContainerChanged");
        private static readonly Identifier IdCardTag = new("idcard");
        private static readonly Identifier XeLinkerTag = new("xe_linker");
        private static readonly Identifier WirelessTerminalTag = new("xe_wireless_terminal");
        private static readonly Identifier OxygenTankRefillerTag = new("oxygentankrefiller");
        private static readonly Identifier BatteryRechargerTag = new("batterycellrecharger");
        private static readonly Identifier ChargingDockTag = new("chargingdock");
        private static readonly Identifier RefillableOxygenTag = new("refillableoxygensource");
        private static readonly Identifier MobileBatteryTag = new("mobilebattery");
        private static readonly Identifier ReactorFuelTag = new("reactorfuel");
        private static readonly Identifier OxygenSourceTag = new("oxygensource");
        private static readonly Identifier WeldingFuelTag = new("weldingfuel");
        private static readonly Identifier TerminalCompName = new("Terminal");
        private static readonly Identifier ItemLabelCompName = new("ItemLabel");
        private static readonly Identifier CustomInterfaceCompName = new("CustomInterface");
        private static readonly Identifier GeneticMaterialCompName = new("GeneticMaterial");
        private static readonly Identifier MemoryCompName = new("MemoryComponent");
        private static readonly Dictionary<Identifier, (bool AllowsAny, bool IsDivingSuit)> PrefabSlotProfileCache = new();
        private static readonly Dictionary<Identifier, bool> PrefabVirtualCellCache = new();
        private static readonly HashSet<string> BlockedVirtualCellComponentNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "XeStorageCellComponent", "XeStorageCell",
            "XeEnergyCellComponent", "XeEnergyCell",
            "XeDriveComponent", "XeDrive",
            "XeControllerComponent", "XeController",
            "XeAutoAssemblerComponent", "XeAutoAssembler",
            "XeTerminalComponent", "XeTerminal",
            "XeDisplayPanelComponent", "XeDisplayPanel",
            "IdCard",
            "PowerContainer",
            "Terminal",
            "ItemLabel",
            "CustomInterface",
            "GeneticMaterial",
            "MemoryComponent",
            "ConditionStorage",
            "SlotStackManager"
        };
        private static readonly System.Reflection.PropertyInfo? MemoryValueProp =
            typeof(ItemComponent).Assembly.GetType("Barotrauma.Items.Components.MemoryComponent")
                ?.GetProperty("Value", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        private enum MountOpKind
        {
            ReconcileAll,
            UnmountContainer
        }

        private readonly struct MountOp
        {
            public MountOpKind Kind { get; }
            public ushort ContainerId { get; }

            public MountOp(MountOpKind kind, ushort containerId = 0)
            {
                Kind = kind;
                ContainerId = containerId;
            }
        }

        private static readonly Identifier CellTag = new("xe_storage_cell");
        private static readonly Identifier ArtifactTag = new("alienartifact");
        private static readonly Identifier GeneticTag = new("geneticmaterial");
        private static readonly Identifier DontTakeTag = new("donttakeitems");
        private static readonly Identifier IoBoxTag = new("io_box");
        private static readonly Identifier ItemStorageBoxTag = new("item_storage_box");

        private sealed class MountedContainer
        {
            public ushort ContainerId;
            public Item Item = null!;
            public ItemContainer Container = null!;
            public ushort GridId;
            public bool AccountedInTerminal;
            public bool HasPoweredHost;
            public bool HasConditionStorage;
            public int LastTagsVersion;
            public string LastVanillaDerivedTags = string.Empty;
        }

        private sealed class MountedCell
        {
            public ushort CellId;
            public ushort DriveId;
            public ushort GridId;
            public Item Item = null!;
            public XeStorageCellComponent Cell = null!;
            public XeDriveComponent Drive = null!;
            public bool AccountedInTerminal;
        }

        private readonly struct ExtractSource
        {
            public Item? PhysicalItem { get; }
            public MountedCell? VirtualCell { get; }
            public XeExternalStorageSlot ExternalSlot { get; }
            public bool HasExternalSlot { get; }
            public float ConditionPercentage { get; }
            public bool IsVaultRecord { get; }

            public ExtractSource(Item physicalItem)
            {
                PhysicalItem = physicalItem;
                VirtualCell = null;
                ExternalSlot = default;
                HasExternalSlot = false;
                ConditionPercentage = 100f;
                IsVaultRecord = false;
            }

            public ExtractSource(MountedCell virtualCell, float conditionPercentage, bool isVaultRecord = false)
            {
                PhysicalItem = null;
                VirtualCell = virtualCell;
                ExternalSlot = default;
                HasExternalSlot = false;
                ConditionPercentage = conditionPercentage;
                IsVaultRecord = isVaultRecord;
            }

            public ExtractSource(in XeExternalStorageSlot externalSlot)
            {
                PhysicalItem = null;
                VirtualCell = null;
                ExternalSlot = externalSlot;
                HasExternalSlot = externalSlot.IsValid;
                ConditionPercentage = externalSlot.ConditionPercentage;
                IsVaultRecord = false;
            }
        }

        private readonly struct InsertDestination
        {
            public MountedContainer? Physical { get; }
            public MountedCell? VirtualCell { get; }
            public XeExternalStorageSlot ExternalSlot { get; }
            public bool HasExternalSlot { get; }
            public ushort ParentContainerId { get; }

            public InsertDestination(MountedContainer physical)
            {
                Physical = physical;
                VirtualCell = null;
                ExternalSlot = default;
                HasExternalSlot = false;
                ParentContainerId = physical.ContainerId;
            }

            public InsertDestination(MountedCell virtualCell)
            {
                Physical = null;
                VirtualCell = virtualCell;
                ExternalSlot = default;
                HasExternalSlot = false;
                ParentContainerId = 0;
            }

            public InsertDestination(in XeExternalStorageSlot externalSlot, ushort parentContainerId)
            {
                Physical = null;
                VirtualCell = null;
                ExternalSlot = externalSlot;
                HasExternalSlot = externalSlot.IsValid;
                ParentContainerId = parentContainerId;
            }
        }

        private readonly struct RestockSource
        {
            public Item? PhysicalItem { get; }
            public MountedCell? VirtualCell { get; }
            public XeExternalStorageSlot ExternalSlot { get; }
            public bool HasExternalSlot { get; }
            public ushort SourceContainerId { get; }
            public XeItemKey VirtualKey { get; }
            public float ConditionPercentage { get; }

            public RestockSource(Item physicalItem)
            {
                PhysicalItem = physicalItem;
                VirtualCell = null;
                ExternalSlot = default;
                HasExternalSlot = false;
                SourceContainerId = 0;
                VirtualKey = default;
                ConditionPercentage = 100f;
            }

            public RestockSource(MountedCell virtualCell, XeItemKey virtualKey, float conditionPercentage)
            {
                PhysicalItem = null;
                VirtualCell = virtualCell;
                ExternalSlot = default;
                HasExternalSlot = false;
                SourceContainerId = 0;
                VirtualKey = virtualKey;
                ConditionPercentage = conditionPercentage;
            }

            public RestockSource(in XeExternalStorageSlot externalSlot, ushort sourceContainerId)
            {
                PhysicalItem = null;
                VirtualCell = null;
                ExternalSlot = externalSlot;
                HasExternalSlot = externalSlot.IsValid;
                SourceContainerId = sourceContainerId;
                VirtualKey = externalSlot.Key;
                ConditionPercentage = externalSlot.ConditionPercentage;
            }
        }

        private readonly DirtyContainerQueue _dirtyQueue = new();
        private readonly ContainerAccounting _accounting = new();
        private readonly TerminalInterestTracker _interestTracker = new();

        private readonly Dictionary<ushort, MountedContainer> _mountedContainers = new();
        private readonly Dictionary<ushort, ushort> _cabinetToHost = new();
        private readonly Dictionary<ushort, ushort> _cabinetToGrid = new();
        private readonly Dictionary<ushort, List<ushort>> _gridToLinkedCabinets = new();
        private readonly Dictionary<ushort, List<ushort>> _debugVirtualContainersByGrid = new();
        private readonly Dictionary<ushort, ushort> _driveToGrid = new();
        private readonly Dictionary<ushort, List<ushort>> _driveToCells = new();
        private readonly Dictionary<ushort, MountedCell> _mountedCells = new();
        private readonly HashSet<ushort> _pendingVirtualRemoveIds = new();
        private readonly HashSet<ushort> _pendingUnmountContainerIds = new();
        private readonly HashSet<ushort> _pendingUnmountCellIds = new();
        private readonly HashSet<ushort> _migratedArmoryCellIds = new();
        private readonly XePendingSpawnTracker _pendingActorSpawns = new();
        private readonly List<ushort> _dirtyDrainBuffer = new();
        private readonly Queue<MountOp> _queuedOperations = new();
        private readonly List<(ushort GridId, ushort CabinetId)> _cachedBufferInCabinets = new();
        private readonly List<(ushort GridId, ushort CabinetId)> _cachedPickupOutCabinets = new();
        private readonly HashSet<XeStorageCellComponent> _dirtyPayloadCells = new();
        private readonly List<XeStorageCellComponent> _payloadFlushBuffer = new();
        private readonly HashSet<ushort> _dirtyAccountingCellIds = new();
        private readonly List<ushort> _dirtyCellDrainBuffer = new(16);
        private readonly Dictionary<ushort, int> _gridInventoryVersions = new();
        private readonly Dictionary<ushort, (int GridVersion, double RetryAfter)> _pickupOutBackoff = new();
        private readonly HashSet<Inventory> _deferredMpSyncInventories = new();
        private readonly List<Inventory> _deferredMpSyncFlushBuffer = new();

        public int MountedContainerCount => _mountedContainers.Count;
        public int MountedCellCount => _mountedCells.Count;

        private INetworkService? _boundNetwork;
        private int _mountsInUse;
        private bool _inTransferOp;
        private bool _reconcileQueued;
        private float _automationBusAccum;
        private float _refillStationAccum;
        private float _cellPayloadFlushAccum;

        public event Action<ulong, XeNetTerminalSnapshot>? OnTerminalSnapshotReady;
        public event Action<ulong, XeNetTerminalDelta>? OnTerminalDeltaReady;
        public event Action<ushort, XeBusConfig, IReadOnlyList<ushort>>? OnBusConfigSynced;

        public XeStorageService()
        {
            EnsureNetworkBound();
        }

        public void EnsureNetworkBound()
        {
            var net = XeServices.Network;
            if (net == null || ReferenceEquals(_boundNetwork, net)) { return; }

            if (_boundNetwork != null)
            {
                _boundNetwork.OnGridTopologyChanged -= HandleGridTopologyChanged;
                _boundNetwork.OnDynamicLinkChanged -= HandleDynamicLinkChanged;
            }

            _boundNetwork = net;
            _boundNetwork.OnGridTopologyChanged += HandleGridTopologyChanged;
            _boundNetwork.OnDynamicLinkChanged += HandleDynamicLinkChanged;

            if (_boundNetwork.GetAllGrids().Count > 0)
            {
                ReconcileMountsSafe();
            }
        }

        public void OnItemRemoved(Item item)
        {
            if (item == null || item.ID == 0) { return; }
            ushort id = item.ID;

            if (_mountedContainers.ContainsKey(id))
            {
                if (_mountsInUse > 0)
                {
                    _pendingUnmountContainerIds.Add(id);
                    _queuedOperations.Enqueue(new MountOp(MountOpKind.UnmountContainer, id));
                }
                else
                {
                    UnmountContainerInternal(id);
                }
            }
            else
            {
                _dirtyQueue.RemoveContainer(id);
            }

            if (_mountedCells.TryGetValue(id, out var removedCell))
            {
                if (removedCell.Cell.Item != null && !removedCell.Cell.Item.Removed)
                {
                    removedCell.Cell.SyncPayloadFromStore(force: true);
                }
                if (_mountsInUse > 0)
                {
                    _pendingUnmountCellIds.Add(id);
                    _reconcileQueued = true;
                }
                else
                {
                    UnmountCellInternal(id);
                }
            }

            // If a linked cabinet, host controller, or drive was removed, mark topology dirty so network/storage reconcile cleanly.
            if (_cabinetToGrid.ContainsKey(id) || _driveToGrid.ContainsKey(id) || _mountedCells.ContainsKey(id) || item.GetComponent<XeControllerComponent>() != null)
            {
                _boundNetwork?.MarkTopologyDirty(id);
            }
            _pendingVirtualRemoveIds.Remove(id);
        }

        /// <summary>
        /// AE2 AppEngCellInventory pattern: immediately persist &amp; unmount any storage cell that was removed
        /// from a drive bay (or when the drive itself is dismantled), closing any stale-payload or late-access window.
        /// </summary>
        public void OnDriveBayInventoryChanged(ushort driveId)
        {
            if (driveId == 0 || !_driveToCells.TryGetValue(driveId, out var mountedIds) || mountedIds.Count == 0)
            {
                return;
            }

            var driveItem = Entity.FindEntityByID(driveId) as Item;
            var driveComp = driveItem != null && !driveItem.Removed ? driveItem.GetComponent<XeDriveComponent>() : null;
            HashSet<ushort>? liveCellIds = null;
            if (driveComp != null)
            {
                var plugged = driveComp.GetPluggedCellItems();
                if (plugged.Count > 0)
                {
                    liveCellIds = new HashSet<ushort>(plugged.Count);
                    for (int i = 0; i < plugged.Count; i++)
                    {
                        liveCellIds.Add(plugged[i].ID);
                    }
                }
            }

            for (int i = mountedIds.Count - 1; i >= 0; i--)
            {
                ushort cellId = mountedIds[i];
                if (liveCellIds != null && liveCellIds.Contains(cellId))
                {
                    continue;
                }

                if (_mountedCells.TryGetValue(cellId, out var mc))
                {
                    if (mc.Cell.Item != null && !mc.Cell.Item.Removed)
                    {
                        mc.Cell.SyncPayloadFromStore(force: true);
                    }
                    if (_mountsInUse > 0)
                    {
                        _pendingUnmountCellIds.Add(cellId);
                        _reconcileQueued = true;
                    }
                    else
                    {
                        UnmountCellInternal(cellId);
                    }
                }
                mountedIds.RemoveAt(i);
            }
        }

        public void FlushTick(float deltaTime)
        {
            if (!Authority.IsServerAuthority) { return; }

            EnsureNetworkBound();

            if (_mountsInUse == 0 && (_reconcileQueued || _queuedOperations.Count > 0))
            {
                ProcessQueuedMountOperations();
            }

            // 1. Optional 0.5s refresh strictly for containers holding recharging/refilling items
            _dirtyQueue.TickRecharging(deltaTime);

            // 2. Drain dirty containers and apply O(k) delta updates
            FlushDirtyContainers();

            // 3. Automated bus ticks (BUFFER_IN sort & PICKUP_OUT restock, throttled to 4Hz)
            _automationBusAccum += Math.Max(0f, deltaTime);
            if (_automationBusAccum >= AutomationBusIntervalSeconds)
            {
                _automationBusAccum = 0f;
                SyncChangedVanillaContainerTags();
                if (_cachedBufferInCabinets.Count > 0)
                {
                    ProcessBufferInTick();
                }
                if (_cachedPickupOutCabinets.Count > 0)
                {
                    ProcessPickupOutTick();
                }
                FlushDirtyContainers();
            }

            // 3b. Auto-route & cycle depletable oxygen tanks / batteries through powered vanilla refillers/chargers
            _refillStationAccum += Math.Max(0f, deltaTime);
            if (_refillStationAccum >= RefillStationIntervalSeconds)
            {
                _refillStationAccum = 0f;
                ProcessRefillStationsTick();
                FlushDirtyContainers();
            }

            // 3c. Batch-persist dirty ME cell payloads
            _cellPayloadFlushAccum += Math.Max(0f, deltaTime);
            if (_cellPayloadFlushAccum >= CellPayloadFlushIntervalSeconds)
            {
                _cellPayloadFlushAccum = 0f;
                FlushDirtyCellPayloads();
            }

            // 4. Throttled ~100ms DeltaUpdate push to viewing clients
            FlushDirtyCellAccounting();
            _interestTracker.Flush(
                deltaTime,
                ResolveGridForTerminal,
                _accounting,
                EmitSnapshot,
                EmitDelta);
        }

        public IReadOnlyList<XeAggregatedEntry> GetAggregatedEntries(ushort gridId)
        {
            if (_dirtyAccountingCellIds.Count > 0)
            {
                FlushDirtyCellAccounting();
            }
            var list = _accounting.GetAggregatedEntries(gridId);
            if (gridId == 0 || list.Count == 0) { return list; }
            for (int i = 0; i < list.Count; i++)
            {
                list[i].IsAiLocked = IsKeyAiLocked(gridId, list[i].Key);
            }
            return list;
        }

        public bool IsKeyAiLocked(ushort gridId, XeItemKey key)
        {
            if (gridId == 0 || key.Identifier.IsEmpty || _boundNetwork == null) { return false; }
            var grid = _boundNetwork.GetGridById(gridId);
            if (grid == null || grid.OnlineControllerIds.Count == 0) { return false; }

            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineControllerIds[i]) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl &&
                    ctrl.IsKeyAiLocked(key))
                {
                    return true;
                }
            }
            return false;
        }

        public XeCommandResult ExecuteToggleAiLock(Character? actor, ushort terminalId, XeItemKey key)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }
            if (key.Identifier.IsEmpty || grid == null || grid.OnlineControllerIds.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            bool nowLocked = !IsKeyAiLocked(grid.GridId, key);
            bool anyApplied = false;
            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineControllerIds[i]) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
                {
                    ctrl.SetKeyAiLocked(key, nowLocked);
                    anyApplied = true;
                }
            }

            if (!anyApplied)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            // Mirror lock state onto matching physical items in linked cabinets so vanilla AIObjectiveGetItem
            // respects OrderedToBeIgnored immediately even for physical wall cabinets.
            if (_gridLinkedCabinets(grid.GridId) is List<ushort> cabinetIds)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    if (!_mountedContainers.TryGetValue(cabinetIds[c], out var mc) || mc.Item.Removed) { continue; }
                    var inv = mc.Container.Inventory;
                    if (inv == null) { continue; }
                    foreach (var it in inv.AllItems)
                    {
                        if (it == null || it.Removed || it.IsInRemoveQueue) { continue; }
                        if (it.Prefab.Identifier == key.Identifier &&
                            it.Quality == key.Quality &&
                            XeItemVariantHelper.BuildItemKey(it, out _) == key)
                        {
                            it.OrderedToBeIgnored = nowLocked;
                        }
                    }
                }
            }

            BumpGridInventoryVersion(grid.GridId);
            _interestTracker.MarkAllViewersNeedSnapshot();
            return XeCommandResult.Ok(1, nowLocked ? "xe.msg.ailocked" : "xe.msg.aiunlocked");
        }

        public XeCommandResult ExecutePurgeMissingItem(Character? actor, ushort terminalId, XeItemKey key)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }
            if (key.Identifier.IsEmpty || grid == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }
            if (actor != null && _boundNetwork != null && !_boundNetwork.HasAdminPermission(actor, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }
            if (ItemPrefab.Prefabs.ContainsKey(key.Identifier))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int purged = 0;
            var dirtyCells = new HashSet<MountedCell>();
            EnterMountsScope();
            try
            {
                if (_gridDrives(grid.GridId) is List<ushort> driveIds)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        if (!_driveToCells.TryGetValue(driveIds[d], out var cellIds)) { continue; }
                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            if (!_mountedCells.TryGetValue(cellIds[c], out var mc) || mc.Item.Removed) { continue; }
                            int removed = mc.Cell.Store.TryPurgeKey(key);
                            if (removed > 0)
                            {
                                purged += removed;
                                dirtyCells.Add(mc);
                            }
                        }
                    }
                }

                foreach (var dirtyCell in dirtyCells)
                {
                    MarkCellDirtyForSync(dirtyCell);
                }
            }
            finally
            {
                ExitMountsScope();
            }

            if (purged > 0)
            {
                FlushDirtyContainers();
                BumpGridInventoryVersion(grid.GridId);
                _interestTracker.MarkAllViewersNeedSnapshot();
            }
            return XeCommandResult.Ok(purged, "xe.msg.purgedmissing");
        }

        public int PurgeAllMissingPrefabsOnPlayerSub()
        {
            EnsureNetworkBound();
            int purged = 0;
            var dirtyCells = new HashSet<MountedCell>();
            var touchedGrids = new HashSet<ushort>();
            var seenCellIds = new HashSet<ushort>();
            var allowedSubs = Submarine.MainSub != null ? new HashSet<Submarine>(Submarine.MainSub.GetConnectedSubs()) : null;

            EnterMountsScope();
            try
            {
                foreach (var mc in _mountedCells.Values)
                {
                    if (mc.Item == null || mc.Item.Removed) { continue; }
                    if (mc.Item.Submarine?.Info?.Type != SubmarineType.Player) { continue; }
                    if (allowedSubs != null && !allowedSubs.Contains(mc.Item.Submarine)) { continue; }
                    seenCellIds.Add(mc.CellId);

                    int removed = mc.Cell.Store.PurgeMissingPrefabs(id => ItemPrefab.Prefabs.ContainsKey(id));
                    if (removed > 0)
                    {
                        purged += removed;
                        dirtyCells.Add(mc);
                        if (mc.GridId != 0) { touchedGrids.Add(mc.GridId); }
                    }
                }

                foreach (var dirtyCell in dirtyCells)
                {
                    MarkCellDirtyForSync(dirtyCell);
                }
            }
            finally
            {
                ExitMountsScope();
            }

            if (Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var it = Item.ItemList[i];
                    if (it == null || it.Removed || seenCellIds.Contains(it.ID)) { continue; }
                    if (it.Submarine?.Info?.Type != SubmarineType.Player) { continue; }
                    if (allowedSubs != null && !allowedSubs.Contains(it.Submarine)) { continue; }
                    if (it.GetComponent<XeStorageCellComponent>() is not { } cellComp) { continue; }
                    int removed = cellComp.Store.PurgeMissingPrefabs(id => ItemPrefab.Prefabs.ContainsKey(id));
                    if (removed > 0)
                    {
                        purged += removed;
                        cellComp.MarkPayloadDirty();
                        _dirtyPayloadCells.Add(cellComp);
                    }
                }
            }

            if (purged > 0)
            {
                FlushDirtyContainers();
                foreach (ushort gid in touchedGrids)
                {
                    BumpGridInventoryVersion(gid);
                }
                _interestTracker.MarkAllViewersNeedSnapshot();
            }
            return purged;
        }

        public XeStorageCapacity GetGridCapacity(ushort gridId)
        {
            return _accounting.GetGridCapacity(gridId);
        }

        public int GetGridInventoryVersion(ushort gridId)
        {
            if (gridId == 0) { return 0; }
            return _gridInventoryVersions.TryGetValue(gridId, out int ver) ? ver : 1;
        }

        public int VirtualStorageEpoch { get; private set; }

        private void BumpGridInventoryVersion(ushort gridId)
        {
            VirtualStorageEpoch++;
            if (gridId == 0) { return; }
            _gridInventoryVersions[gridId] = GetGridInventoryVersion(gridId) + 1;
        }

        public XeBusConfig? GetBusConfig(ushort busId)
        {
            return ResolveCabinetHostAndConfig(busId, out _, out var cfg) ? cfg : null;
        }

        public void SetTerminalViewer(ulong clientKey, ushort terminalId, bool isViewing)
        {
            EnsureNetworkBound();
            _interestTracker.SetViewer(clientKey, terminalId, isViewing);

            if (isViewing && terminalId != 0)
            {
                if (XeDebugMode.Enabled && _boundNetwork != null)
                {
                    _boundNetwork.FlushTopologyIfDirty();
                    ReconcileMountsSafe();
                }
                else if (_mountedContainers.Count == 0 && _mountedCells.Count == 0 && _boundNetwork != null)
                {
                    ReconcileMountsSafe();
                }

                var grid = ResolveGridForTerminal(terminalId);
                _interestTracker.PushImmediateSnapshot(clientKey, grid, _accounting, EmitSnapshot);
            }
        }

        public void RemoveViewer(ulong clientKey)
        {
            _interestTracker.RemoveViewer(clientKey);
        }

        public XeCommandResult ExecuteExtract(Character? actor, ushort terminalId, XeItemKey key, int count)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out var terminalItem, out var grid, out var fail))
            {
                if (terminalItem != null &&
                    !terminalItem.Removed &&
                    terminalItem.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless != true &&
                    (fail.Code == XeResultCode.NoPower || fail.Code == XeResultCode.NetworkOffline))
                {
                    return ExecuteEmergencyColdStartExtract(actor, terminalItem, grid, key);
                }
                return fail;
            }

            if (count <= 0 || key.Identifier.IsEmpty)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            if (_inTransferOp)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int moved = 0;
            bool sawLockedMatch = false;
            bool sawFullActorInventory = false;
            bool droppedAnyToFloor = false;

            _inTransferOp = true;
            EnterMountsScope();
            try
            {
                var candidates = new List<ExtractCandidate<ExtractSource>>();

                var extSlotsBuf = new List<XeExternalStorageSlot>();
                var seenNestedPhysicalSlots = new HashSet<int>();

                void CollectCabinetExtractCandidates(
                    Inventory inv,
                    ushort containerId,
                    ushort busId,
                    int busPriority)
                {
                    if (inv.Owner is Item ownerItem && Entity.Spawner != null)
                    {
                        XeExternalStorageRegistry.CollectSlots(ownerItem, extSlotsBuf);
                        for (int s = 0; s < extSlotsBuf.Count; s++)
                        {
                            var selfIo = extSlotsBuf[s];
                            if (selfIo.ItemPrefab == null || selfIo.Key != key || selfIo.CurrentCount <= 0) { continue; }
                            int overflowAdd = Math.Min(count, selfIo.CurrentCount);
                            for (int k = 0; k < overflowAdd; k++)
                            {
                                candidates.Add(new ExtractCandidate<ExtractSource>(
                                    new ExtractSource(in selfIo),
                                    busPriority,
                                    busId,
                                    containerId,
                                    slotIndex: -1,
                                    itemId: ownerItem.ID,
                                    conditionPercentage: selfIo.ConditionPercentage));
                            }
                        }
                    }

                    for (int slot = 0; slot < inv.Capacity; slot++)
                    {
                        foreach (var candidate in inv.GetItemsAt(slot))
                        {
                            if (candidate == null || candidate.Removed || candidate.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(candidate.ID)) { continue; }

                            XeExternalStorageRegistry.CollectSlots(candidate, extSlotsBuf);
                            if (extSlotsBuf.Count > 0)
                            {
                                seenNestedPhysicalSlots.Clear();
                                for (int s = 0; s < extSlotsBuf.Count; s++)
                                {
                                    var nestedIo = extSlotsBuf[s];
                                    if (nestedIo.ItemPrefab == null || nestedIo.Key != key) { continue; }
                                    if (nestedIo.CurrentCount > 0 && Entity.Spawner != null)
                                    {
                                        int overflowAdd = Math.Min(count, nestedIo.CurrentCount);
                                        for (int k = 0; k < overflowAdd; k++)
                                        {
                                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                                new ExtractSource(in nestedIo),
                                                busPriority,
                                                busId,
                                                containerId,
                                                slotIndex: -1,
                                                itemId: candidate.ID,
                                                conditionPercentage: nestedIo.ConditionPercentage));
                                        }
                                    }

                                    if (candidate.OwnInventory is { } ioInv &&
                                        nestedIo.PhysicalSlotIndex >= 0 &&
                                        nestedIo.PhysicalSlotIndex < ioInv.Capacity &&
                                        seenNestedPhysicalSlots.Add(nestedIo.PhysicalSlotIndex))
                                    {
                                        foreach (var inner in ioInv.GetItemsAt(nestedIo.PhysicalSlotIndex))
                                        {
                                            if (inner == null || inner.Removed || inner.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(inner.ID)) { continue; }
                                            if (inner.Prefab.Identifier != key.Identifier || inner.Quality != key.Quality) { continue; }
                                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                                new ExtractSource(inner),
                                                busPriority,
                                                busId,
                                                containerId,
                                                slotIndex: nestedIo.PhysicalSlotIndex,
                                                itemId: inner.ID,
                                                conditionPercentage: GetSafeConditionPercentage(inner)));
                                        }
                                    }
                                }
                                continue;
                            }

                            if (XeExternalStorageRegistry.IsExternalStorageItem(candidate)) { continue; }
                            if (candidate.Prefab.Identifier != key.Identifier || candidate.Quality != key.Quality) { continue; }
                            if (XeItemVariantHelper.BuildItemKey(candidate, out _) != key) { continue; }

                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                new ExtractSource(candidate),
                                busPriority,
                                busId,
                                containerId,
                                slot,
                                candidate.ID,
                                GetSafeConditionPercentage(candidate)));
                        }
                    }
                }

                if (_gridLinkedCabinets(grid!.GridId) is List<ushort> cabinetIds)
                {
                    for (int c = 0; c < cabinetIds.Count; c++)
                    {
                        ushort cabinetId = cabinetIds[c];
                        if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                            cfg.Role == XeBusRole.BufferIn ||
                            cfg.AccessMode == XeAccessMode.WriteOnly)
                        {
                            continue;
                        }

                        if (_pendingUnmountContainerIds.Contains(cabinetId) || !_mountedContainers.TryGetValue(cabinetId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(actor, addMessage: false))
                        {
                            if (ContainerContainsKey(inv, key))
                            {
                                sawLockedMatch = true;
                            }
                            continue;
                        }

                        CollectCabinetExtractCandidates(inv, cabinetId, cabinetId, cfg.Priority);
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(grid!.GridId, out var virtualContainers))
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        ushort containerId = virtualContainers[c];
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        CollectCabinetExtractCandidates(inv, containerId, busId: 0, busPriority: 0);
                    }
                }

                if (_gridDrives(grid!.GridId) is List<ushort> driveIds)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            ushort cellId = cellIds[c];
                            if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }
                            var buckets = mc.Cell.Store.PeekExtractOrder(key);
                            var vaultItems = mc.Cell.Store.PeekVaultExtractOrder(key);
                            if (buckets.Count == 0 && vaultItems.Count == 0) { continue; }

                            int addedFromCell = 0;
                            for (int bk = 0; bk < buckets.Count && addedFromCell < count; bk++)
                            {
                                var (condPct, bucketCount) = buckets[bk];
                                int toAdd = Math.Min(count - addedFromCell, bucketCount);
                                for (int k = 0; k < toAdd; k++)
                                {
                                    candidates.Add(new ExtractCandidate<ExtractSource>(
                                        new ExtractSource(mc, condPct, isVaultRecord: false),
                                        drive.Priority,
                                        driveId,
                                        cellId,
                                        slotIndex: 0,
                                        itemId: cellId,
                                        conditionPercentage: condPct));
                                    addedFromCell++;
                                }
                            }

                            for (int vk = 0; vk < vaultItems.Count && addedFromCell < count; vk++)
                            {
                                var (condPct, _) = vaultItems[vk];
                                candidates.Add(new ExtractCandidate<ExtractSource>(
                                    new ExtractSource(mc, condPct, isVaultRecord: true),
                                    drive.Priority,
                                    driveId,
                                    cellId,
                                    slotIndex: 0,
                                    itemId: cellId,
                                    conditionPercentage: condPct));
                                addedFromCell++;
                            }
                        }
                    }
                }

                if (candidates.Count == 0)
                {
                    return sawLockedMatch
                        ? XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied")
                        : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
                }

                var picked = SmartItemPicker.PickForExtract(candidates, count);
                ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? virtualPrefab);
                var dirtyCells = new HashSet<MountedCell>();
                var extractedBuckets = new List<(float ConditionPercentage, int Count)>(2);
                int queuedVirtualSpawns = 0;

                // Pass 1: Drain ConditionStorage overflow BEFORE extracting physical items from slotIndex
                // so Item IO Framework's OnRemoveItemDone hook never respawns overflow duplicates.
                bool stopActorFull = false;
                for (int pass = 0; pass < 2 && !stopActorFull; pass++)
                {
                    bool ioPass = pass == 0;
                    for (int i = 0; i < picked.Count; i++)
                    {
                        var src = picked[i];
                        bool isIo = src.HasExternalSlot;
                        if (isIo != ioPass) { continue; }

                        if (src.HasExternalSlot)
                        {
                            if (virtualPrefab == null || Entity.Spawner == null) { break; }

                            if (!XeExternalStorageRegistry.TryRefreshSlot(src.ExternalSlot, out var liveIo) ||
                                liveIo.ItemPrefab == null ||
                                liveIo.Key != key ||
                                liveIo.CurrentCount <= 0)
                            {
                                continue;
                            }

                            var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(virtualPrefab);
                            float? checkCond = liveIo.ConditionRaw;
                            ushort actorId = actor.ID;
                            Identifier spawnedPrefabId = virtualPrefab.Identifier;
                            double nowTime = Timing.TotalTime;
                            if (allowsAny)
                            {
                                int canPutCount = actor.Inventory.HowManyCanBePut(virtualPrefab, checkCond);
                                int alreadyPending = _pendingActorSpawns.GetReserved(actorId, spawnedPrefabId, nowTime);
                                if (canPutCount - alreadyPending <= 0)
                                {
                                    sawFullActorInventory = true;
                                    stopActorFull = true;
                                    break;
                                }
                            }

                            if (XeExternalStorageRegistry.TryConsume(liveIo, 1) <= 0)
                            {
                                continue;
                            }

                            var ioBox = liveIo.HostItem;
                            _dirtyQueue.Enqueue(ioBox.ID);
                            if (ioBox.ParentInventory?.Owner is Item parentCabinet && !parentCabinet.Removed)
                            {
                                _dirtyQueue.Enqueue(parentCabinet.ID);
                            }

                            float actualPct = liveIo.ConditionPercentage;
                            float? spawnCond = liveIo.ConditionRaw;
                            queuedVirtualSpawns++;
                            moved++;

                            if (isDivingSuit)
                            {
                                droppedAnyToFloor = true;
                                Entity.Spawner.AddItemToSpawnQueue(
                                    virtualPrefab,
                                    actor.WorldPosition,
                                    actor.Submarine,
                                    condition: spawnCond,
                                    quality: key.Quality,
                                    onSpawned: spawned =>
                                    {
                                        if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                        {
                                            spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                        }
                                    });
                                stopActorFull = true;
                                break;
                            }

                            if (!allowsAny && !actor.Inventory.CanProbablyBePut(virtualPrefab, spawnCond, key.Quality))
                            {
                                droppedAnyToFloor = true;
                            }

                            _pendingActorSpawns.Reserve(actorId, spawnedPrefabId, 1, nowTime);
                            Entity.Spawner.AddItemToSpawnQueue(
                                virtualPrefab,
                                actor.Inventory,
                                condition: spawnCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    _pendingActorSpawns.Release(actorId, spawnedPrefabId, 1);
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                },
                                spawnIfInventoryFull: true);

                            if (!allowsAny)
                            {
                                stopActorFull = true;
                                break;
                            }
                            continue;
                        }

                        if (src.PhysicalItem != null)
                        {
                            var itemToMove = src.PhysicalItem;
                            if (itemToMove.Removed) { continue; }

                            var sourceInv = itemToMove.ParentInventory;
                            if (IsDivingSuitItem(itemToMove))
                            {
                                DropItemAtActorFeet(itemToMove, actor);
                                SyncSourceInventoryInMp(sourceInv, null);
                                moved++;
                                droppedAnyToFloor = true;
                                stopActorFull = true;
                                break;
                            }

                            if (!TryPutIntoCharacterInventory(actor, itemToMove))
                            {
                                if (!AllowsAnySlot(itemToMove))
                                {
                                    DropItemAtActorFeet(itemToMove, actor);
                                    SyncSourceInventoryInMp(sourceInv, null);
                                    moved++;
                                    droppedAnyToFloor = true;
                                    stopActorFull = true;
                                    break;
                                }

                                sawFullActorInventory = true;
                                stopActorFull = true;
                                break;
                            }

                            SyncSourceInventoryInMp(sourceInv, actor.Inventory);
                            moved++;
                        }
                        else if (src.VirtualCell is { } cellMc)
                        {
                            if (src.IsVaultRecord)
                            {
                                if (virtualPrefab == null) { break; }

                                var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(virtualPrefab);
                                if (allowsAny)
                                {
                                    float? checkCond = virtualPrefab.Health > 0f
                                        ? virtualPrefab.Health * (src.ConditionPercentage / 100f)
                                        : null;
                                    int canPutCount = actor.Inventory.HowManyCanBePut(virtualPrefab, checkCond);
                                    if (canPutCount - queuedVirtualSpawns <= 0)
                                    {
                                        sawFullActorInventory = true;
                                        stopActorFull = true;
                                        break;
                                    }
                                }

                                if (!cellMc.Cell.Store.TryExtractVault(key, out var vaultRecord))
                                {
                                    continue;
                                }

                                var restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                                if (restored == null || restored.Removed)
                                {
                                    cellMc.Cell.Store.TryInsertVault(vaultRecord);
                                    continue;
                                }

                                if (isDivingSuit || IsDivingSuitItem(restored))
                                {
                                    DropItemAtActorFeet(restored, actor);
                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                                    dirtyCells.Add(cellMc);
                                    moved++;
                                    droppedAnyToFloor = true;
                                    stopActorFull = true;
                                    break;
                                }

                                if (!TryPutIntoCharacterInventory(actor, restored))
                                {
                                    if (!AllowsAnySlot(restored))
                                    {
                                        DropItemAtActorFeet(restored, actor);
                                        XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                                        dirtyCells.Add(cellMc);
                                        moved++;
                                        droppedAnyToFloor = true;
                                        stopActorFull = true;
                                        break;
                                    }

                                    cellMc.Cell.Store.TryInsertVault(vaultRecord);
                                    RemoveItemTree(restored);
                                    sawFullActorInventory = true;
                                    stopActorFull = true;
                                    break;
                                }

                                XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                                dirtyCells.Add(cellMc);
                                queuedVirtualSpawns++;
                                moved++;
                            }
                            else
                            {
                                if (virtualPrefab == null || Entity.Spawner == null)
                                {
                                    break;
                                }

                                var (allowsAny, isDivingSuit) = GetPrefabSlotProfile(virtualPrefab);
                                float? checkCond = virtualPrefab.Health > 0f
                                    ? virtualPrefab.Health * (src.ConditionPercentage / 100f)
                                    : null;
                                ushort actorId = actor.ID;
                                Identifier spawnedPrefabId = virtualPrefab.Identifier;
                                double nowTime = Timing.TotalTime;
                                if (allowsAny)
                                {
                                    int canPutCount = actor.Inventory.HowManyCanBePut(virtualPrefab, checkCond);
                                    int alreadyPending = _pendingActorSpawns.GetReserved(actorId, spawnedPrefabId, nowTime);
                                    if (canPutCount - alreadyPending <= 0)
                                    {
                                        sawFullActorInventory = true;
                                        stopActorFull = true;
                                        break;
                                    }
                                }

                                if (cellMc.Cell.Store.Extract(key, 1, extractedBuckets) <= 0 || extractedBuckets.Count == 0)
                                {
                                    continue;
                                }

                                float actualPct = extractedBuckets[0].ConditionPercentage;
                                float? spawnCond = virtualPrefab.Health > 0f
                                    ? virtualPrefab.Health * (actualPct / 100f)
                                    : null;

                                dirtyCells.Add(cellMc);
                                queuedVirtualSpawns++;
                                moved++;

                                if (isDivingSuit)
                                {
                                    droppedAnyToFloor = true;
                                    Entity.Spawner.AddItemToSpawnQueue(
                                        virtualPrefab,
                                        actor.WorldPosition,
                                        actor.Submarine,
                                        condition: spawnCond,
                                        quality: key.Quality,
                                        onSpawned: spawned =>
                                        {
                                            if (spawned == null || spawned.Removed) { return; }
                                            if (spawned.MaxCondition > 0f)
                                            {
                                                spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                            }
                                            if (actor != null && !actor.Removed)
                                            {
                                                XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                            }
                                        });
                                    stopActorFull = true;
                                    break;
                                }

                                if (!allowsAny && !actor.Inventory.CanProbablyBePut(virtualPrefab, spawnCond, key.Quality))
                                {
                                    droppedAnyToFloor = true;
                                }

                                _pendingActorSpawns.Reserve(actorId, spawnedPrefabId, 1, nowTime);
                                Entity.Spawner.AddItemToSpawnQueue(
                                    virtualPrefab,
                                    actor.Inventory,
                                    condition: spawnCond,
                                    quality: key.Quality,
                                    onSpawned: spawned =>
                                    {
                                        _pendingActorSpawns.Release(actorId, spawnedPrefabId, 1);
                                        if (spawned == null || spawned.Removed) { return; }
                                        if (spawned.MaxCondition > 0f)
                                        {
                                            spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                        }
                                        if (actor != null && !actor.Removed)
                                        {
                                            XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                        }
                                    },
                                    spawnIfInventoryFull: true);

                                if (!allowsAny)
                                {
                                    stopActorFull = true;
                                    break;
                                }
                            }
                        }
                    }
                }

                foreach (var dirtyCell in dirtyCells)
                {
                    MarkCellDirtyForSync(dirtyCell);
                }
            }
            finally
            {
                _inTransferOp = false;
                ExitMountsScope();
            }

            if (moved > 0)
            {
                FlushDirtyContainers();
                return XeCommandResult.Ok(moved, droppedAnyToFloor ? "xe.msg.extractedfloor" : "xe.msg.extracted");
            }

            if (sawFullActorInventory)
            {
                return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
            }

            return sawLockedMatch
                ? XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied")
                : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
        }

        public XeCommandResult ExecuteDepositHeldItem(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            if (actor?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            var heldItems = new List<Item>(2);
            void CollectHeld(Item? candidate)
            {
                if (candidate == null || candidate.Removed || candidate.GetComponent<XeTerminalComponent>() != null)
                {
                    return;
                }
                for (int i = 0; i < heldItems.Count; i++)
                {
                    if (ReferenceEquals(heldItems[i], candidate) || heldItems[i].ID == candidate.ID)
                    {
                        return;
                    }
                }
                heldItems.Add(candidate);
            }

            CollectHeld(actor.Inventory.GetItemInLimbSlot(InvSlotType.RightHand));
            CollectHeld(actor.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand));
            if (actor.HeldItems != null)
            {
                foreach (Item extraHeld in actor.HeldItems)
                {
                    CollectHeld(extraHeld);
                }
            }

            if (heldItems.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
            }

            int moved = 0;
            XeResultCode lastFailCode = XeResultCode.ContainerFull;
            EnterMountsScope();
            try
            {
                for (int i = 0; i < heldItems.Count; i++)
                {
                    Item h = heldItems[i];
                    if (h.Removed) { continue; }
                    if (TryInsertItemIntoGrid(grid!.GridId, h, actor, excludeContainerId: 0, out var code))
                    {
                        moved++;
                    }
                    else
                    {
                        lastFailCode = code;
                    }
                }
            }
            finally
            {
                ExitMountsScope();
            }

            if (moved > 0)
            {
                FlushDirtyContainers();
                return XeCommandResult.Ok(moved, "xe.msg.deposited");
            }

            return FailFromCode(lastFailCode);
        }

        public XeCommandResult ExecuteQuickDeposit(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out var terminalItem, out var grid, out var fail))
            {
                return fail;
            }

            if (actor?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            int moved = 0;
            XeResultCode lastFail = XeResultCode.ItemNotFound;

            EnterMountsScope();
            try
            {
                // Deposit items from character's generic InvSlotType.Any slots (preserving worn gear, hands, ID card, XE linker)
                var charInv = actor.Inventory;
                var candidateItems = new List<Item>();
                for (int i = 0; i < charInv.Capacity; i++)
                {
                    if (charInv.SlotTypes[i] != InvSlotType.Any) { continue; }
                    foreach (var it in charInv.GetItemsAt(i))
                    {
                        if (it == null || it.Removed || IsProtectedQuickDepositItem(it)) { continue; }
                        candidateItems.Add(it);
                    }
                }

                for (int i = 0; i < candidateItems.Count; i++)
                {
                    var it = candidateItems[i];
                    if (it.Removed) { continue; }
                    if (TryInsertItemIntoGrid(grid!.GridId, it, actor, excludeContainerId: 0, out var code))
                    {
                        moved++;
                    }
                    else
                    {
                        lastFail = code;
                    }
                }
            }
            finally
            {
                ExitMountsScope();
            }

            if (moved > 0)
            {
                FlushDirtyContainers();
                return XeCommandResult.Ok(moved, "xe.msg.deposited");
            }

            return FailFromCode(lastFail);
        }

        public XeCommandResult ExecuteDepositItems(Character? actor, ushort terminalId, IReadOnlyList<ushort> itemIds)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            if (itemIds == null || itemIds.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int limit = Math.Min(itemIds.Count, 64);
            var seen = new HashSet<ushort>(limit);
            int moved = 0;
            XeResultCode lastFail = XeResultCode.ItemNotFound;

            EnterMountsScope();
            try
            {
                for (int i = 0; i < limit; i++)
                {
                    ushort itemId = itemIds[i];
                    if (itemId == 0 || itemId == terminalId || !seen.Add(itemId))
                    {
                        if (itemId == terminalId)
                        {
                            lastFail = XeResultCode.InvalidTarget;
                        }
                        continue;
                    }
                    if (Entity.FindEntityByID(itemId) is not Item item || item.Removed || item.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(item.ID)) { continue; }
                    if (!IsActorAllowedToDepositItem(actor!, item))
                    {
                        lastFail = XeResultCode.Unauthorized;
                        continue;
                    }

                    if (TryInsertItemIntoGrid(grid!.GridId, item, actor, excludeContainerId: terminalId, out var code))
                    {
                        moved++;
                    }
                    else
                    {
                        lastFail = code;
                    }
                }
            }
            finally
            {
                ExitMountsScope();
            }

            if (moved > 0)
            {
                FlushDirtyContainers();
                return XeCommandResult.Ok(moved, "xe.msg.deposited");
            }

            return FailFromCode(lastFail);
        }

        public IReadOnlyList<ushort> FindDrivesHoldingItem(Submarine? submarine, Identifier itemIdentifier)
        {
            if (submarine == null || itemIdentifier.IsEmpty || _boundNetwork == null || _mountedCells.Count == 0)
            {
                return Array.Empty<ushort>();
            }

            var drives = new List<ushort>();
            var seenDrives = new HashSet<ushort>();
            var idFilter = new[] { itemIdentifier };
            var matchedKeys = new List<XeItemKey>();

            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.Item.Removed || !cellMc.AccountedInTerminal) { continue; }
                if (seenDrives.Contains(cellMc.DriveId)) { continue; }

                var grid = _boundNetwork.GetGridById(cellMc.GridId);
                if (grid == null || !grid.IsOnline) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(cellMc.Item, includingConnectedSubs: true)) { continue; }

                matchedKeys.Clear();
                cellMc.Cell.Store.CollectMatchingKeys(idFilter, exactQuality: null, matchedKeys);
                if (matchedKeys.Count > 0 && seenDrives.Add(cellMc.DriveId))
                {
                    drives.Add(cellMc.DriveId);
                }
            }

            return drives;
        }

        public void CollectVirtualCellItemIdentifiers(Submarine? submarine, HashSet<Identifier> outIdentifiers)
        {
            if (submarine == null || outIdentifiers == null || _boundNetwork == null || _mountedCells.Count == 0)
            {
                return;
            }

            var keys = new List<XeItemKey>();
            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.Item.Removed || !cellMc.AccountedInTerminal) { continue; }
                var grid = _boundNetwork.GetGridById(cellMc.GridId);
                if (grid == null || !grid.IsOnline) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(cellMc.Item, includingConnectedSubs: true)) { continue; }

                keys.Clear();
                cellMc.Cell.Store.CollectAllKeys(keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    if (!keys[i].Identifier.IsEmpty)
                    {
                        outIdentifiers.Add(keys[i].Identifier);
                    }
                }
            }
        }

        public bool TryFindVirtualMatchForAi(
            Submarine submarine,
            Character actor,
            IReadOnlyCollection<Identifier> identifiersOrTags,
            IReadOnlyCollection<Identifier>? ignoredIdentifiersOrTags,
            bool allowVariants,
            float minCondition,
            bool requireNonEmpty,
            IReadOnlySet<XeItemKey>? rejectedKeys,
            IReadOnlySet<ushort>? unreachableTerminalIds,
            out ushort gridId,
            out XeItemKey matchedKey,
            out Item? targetTerminal,
            out bool isWireless)
        {
            gridId = 0;
            matchedKey = default;
            targetTerminal = null;
            isWireless = false;

            if (!Authority.IsServerAuthority ||
                _boundNetwork == null ||
                submarine == null ||
                actor == null ||
                actor.Removed ||
                actor.IsDead ||
                identifiersOrTags == null ||
                identifiersOrTags.Count == 0)
            {
                return false;
            }

            // Collect candidate terminals by grid ID (prefer carried wireless if online on a grid, otherwise closest reachable wall terminal)
            var gridCandidates = new Dictionary<ushort, (Item Terminal, bool Wireless, float DistSq)>();

            if (actor.Inventory != null)
            {
                var wireless = actor.Inventory.FindItem(
                    it => it != null &&
                          !it.Removed &&
                          it.GetComponent<XeTerminalComponent>() is { IsWireless: true } &&
                          _boundNetwork.ResolveGridForTerminal(it.ID, actor) is { IsOnline: true },
                    recursive: true);
                if (wireless != null)
                {
                    var wGrid = _boundNetwork.ResolveGridForTerminal(wireless.ID, actor);
                    if (wGrid != null && wGrid.IsOnline && _boundNetwork.HasStoragePermission(actor, wGrid.GridId))
                    {
                        gridCandidates[wGrid.GridId] = (wireless, true, 0f);
                    }
                }
            }

            Vector2 actorPos = actor.WorldPosition;
            var terminalItems = XenoEnergistics.Network.XeNodeRegistry.GetTerminals();
            for (int i = 0; i < terminalItems.Count; i++)
            {
                var it = terminalItems[i];
                if (it == null || it.Removed || it.ParentInventory != null) { continue; }
                if (unreachableTerminalIds != null && unreachableTerminalIds.Contains(it.ID)) { continue; }

                var term = it.GetComponent<XeTerminalComponent>();
                if (term == null || term.IsWireless) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(it, includingConnectedSubs: true)) { continue; }
                if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, it.Submarine)) { continue; }
                if (!it.HasAccess(actor)) { continue; }

                var grid = _boundNetwork.ResolveGridForTerminal(it.ID);
                if (grid == null || !grid.IsOnline) { continue; }
                if (!_boundNetwork.HasStoragePermission(actor, grid.GridId)) { continue; }

                if (gridCandidates.TryGetValue(grid.GridId, out var existing) && existing.Wireless)
                {
                    continue;
                }

                float dSq = Vector2.DistanceSquared(actorPos, it.WorldPosition);
                if (!gridCandidates.TryGetValue(grid.GridId, out var prev) || dSq < prev.DistSq)
                {
                    gridCandidates[grid.GridId] = (it, false, dSq);
                }
            }

            if (gridCandidates.Count == 0)
            {
                return false;
            }

            float bestScore = float.MinValue;
            var keysBuffer = new List<XeItemKey>(16);

            foreach (var kvp in gridCandidates)
            {
                ushort candGridId = kvp.Key;
                var (candTerminal, candWireless, candDistSq) = kvp.Value;
                if (_gridDrives(candGridId) is not List<ushort> driveIds || driveIds.Count == 0)
                {
                    continue;
                }

                float candDist = MathF.Sqrt(Math.Max(0f, candDistSq));

                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                    for (int c = 0; c < cellIds.Count; c++)
                    {
                        ushort cellId = cellIds[c];
                        if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                        mc.Cell.Store.CollectAllKeys(keysBuffer);
                        for (int k = 0; k < keysBuffer.Count; k++)
                        {
                            var key = keysBuffer[k];
                            if (rejectedKeys != null && rejectedKeys.Contains(key)) { continue; }
                            if (IsKeyAiLocked(candGridId, key)) { continue; }
                            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? prefab) || prefab == null) { continue; }
                            if (!PrefabMatchesAiFilter(prefab, identifiersOrTags, ignoredIdentifiersOrTags, allowVariants)) { continue; }

                            float bestPct = FindBestQualifyingConditionPct(mc.Cell.Store, key, prefab, minCondition, requireNonEmpty);
                            if (bestPct < 0f) { continue; }

                            float condRatio = Math.Clamp(bestPct / 100f, 0.05f, 1f);
                            float botPrio = Math.Max(0.1f, prefab.BotPriority);
                            float score = botPrio * condRatio / (1f + candDist * 0.0005f);
                            if (candWireless)
                            {
                                score *= 1.15f;
                            }

                            if (score > bestScore)
                            {
                                bestScore = score;
                                gridId = candGridId;
                                matchedKey = key;
                                targetTerminal = candTerminal;
                                isWireless = candWireless;
                            }
                        }
                    }
                }
            }

            return targetTerminal != null && gridId != 0 && !matchedKey.Identifier.IsEmpty;
        }

        public bool TryExtractVirtualForAi(
            ushort gridId,
            ushort terminalId,
            Character actor,
            XeItemKey key,
            float minCondition,
            bool requireNonEmpty,
            Action<Item?> onSpawned)
        {
            if (!Authority.IsServerAuthority ||
                _boundNetwork == null ||
                gridId == 0 ||
                actor == null ||
                actor.Removed ||
                actor.IsDead ||
                Entity.Spawner == null ||
                key.Identifier.IsEmpty ||
                onSpawned == null)
            {
                return false;
            }

            var grid = _boundNetwork.GetGridById(gridId);
            if (grid == null || !grid.IsOnline)
            {
                return false;
            }
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor) || !_boundNetwork.HasStoragePermission(actor, gridId))
            {
                return false;
            }

            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? prefab) || prefab == null)
            {
                return false;
            }

            if (_gridDrives(gridId) is not List<ushort> driveIds || driveIds.Count == 0)
            {
                return false;
            }

            if (_inTransferOp || IsKeyAiLocked(gridId, key))
            {
                return false;
            }

            Item? syncRestoredForCallback = null;
            bool dispatched = false;
            _inTransferOp = true;
            EnterMountsScope();
            try
            {
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                    for (int c = 0; c < cellIds.Count; c++)
                    {
                        ushort cellId = cellIds[c];
                        if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                        var vaultItems = mc.Cell.Store.PeekVaultExtractOrder(key, skipIgnoredByAi: true);
                        for (int v = 0; v < vaultItems.Count; v++)
                        {
                            var (vPct, subCount) = vaultItems[v];
                            if (!MatchesConditionFilter(prefab, vPct, subCount, minCondition, requireNonEmpty)) { continue; }

                            if (!mc.Cell.Store.TryExtractVault(key, out var vaultRecord, skipIgnoredByAi: true)) { break; }

                            if (!MatchesConditionFilter(prefab, vaultRecord.ConditionPercentage, vaultRecord.SubItemCount, minCondition, requireNonEmpty))
                            {
                                mc.Cell.Store.TryInsertVault(vaultRecord);
                                break;
                            }

                            var restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                            if (restored == null || restored.Removed)
                            {
                                mc.Cell.Store.TryInsertVault(vaultRecord);
                                continue;
                            }

                            // Place inside actor inventory when possible so AIObjectiveGetItem completes cleanly;
                            // otherwise leave spawned on floor at actor.WorldPosition for TakeItem swap/equip.
                            TryPutIntoCharacterInventory(actor, restored);
                            XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);

                            MarkCellDirtyForSync(mc);
                            FlushDirtyContainers();
                            syncRestoredForCallback = restored;
                            dispatched = true;
                            break;
                        }

                        if (dispatched) { break; }

                        var buckets = mc.Cell.Store.PeekExtractOrder(key);
                        for (int b = 0; b < buckets.Count; b++)
                        {
                            var (bPct, bCount) = buckets[b];
                            if (bCount <= 0) { continue; }
                            if (!MatchesConditionFilter(prefab, bPct, subItemCount: 0, minCondition, requireNonEmpty)) { continue; }

                            if (!mc.Cell.Store.TryExtractBucket(key, bPct)) { continue; }

                            MarkCellDirtyForSync(mc);
                            FlushDirtyContainers();

                            float capturedPct = bPct;
                            float? spawnCond = prefab.Health > 0f
                                ? prefab.Health * (capturedPct / 100f)
                                : null;

                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                actor.Inventory,
                                condition: spawnCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (capturedPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                    onSpawned(spawned);
                                },
                                spawnIfInventoryFull: true);

                            dispatched = true;
                            break;
                        }

                        if (dispatched) { break; }
                    }

                    if (dispatched) { break; }
                }
            }
            finally
            {
                _inTransferOp = false;
                ExitMountsScope();
            }

            if (syncRestoredForCallback != null)
            {
                onSpawned(syncRestoredForCallback);
            }

            return dispatched;
        }

        private static bool PrefabMatchesAiFilter(
            ItemPrefab prefab,
            IReadOnlyCollection<Identifier> identifiersOrTags,
            IReadOnlyCollection<Identifier>? ignoredIdentifiersOrTags,
            bool allowVariants)
        {
            if (ignoredIdentifiersOrTags != null && ignoredIdentifiersOrTags.Count > 0)
            {
                if (ContainsIdentifierOrTag(prefab, ignoredIdentifiersOrTags, allowVariants: false))
                {
                    return false;
                }
            }

            return ContainsIdentifierOrTag(prefab, identifiersOrTags, allowVariants);
        }

        private static bool ContainsIdentifierOrTag(
            ItemPrefab prefab,
            IReadOnlyCollection<Identifier> targets,
            bool allowVariants)
        {
            foreach (var target in targets)
            {
                if (target == prefab.Identifier || prefab.Tags.Contains(target))
                {
                    return true;
                }

                if (allowVariants && !prefab.VariantOf.IsEmpty && target == prefab.VariantOf)
                {
                    return true;
                }
            }

            return false;
        }

        private static float FindBestQualifyingConditionPct(
            XeVirtualCellStore store,
            XeItemKey key,
            ItemPrefab prefab,
            float minCondition,
            bool requireNonEmpty)
        {
            float bestPct = -1f;

            var buckets = store.PeekExtractOrder(key);
            for (int i = 0; i < buckets.Count; i++)
            {
                var (pct, count) = buckets[i];
                if (count > 0 && MatchesConditionFilter(prefab, pct, 0, minCondition, requireNonEmpty) && pct > bestPct)
                {
                    bestPct = pct;
                }
            }

            var vaults = store.PeekVaultExtractOrder(key, skipIgnoredByAi: true);
            for (int i = 0; i < vaults.Count; i++)
            {
                var (pct, subCount) = vaults[i];
                if (MatchesConditionFilter(prefab, pct, subCount, minCondition, requireNonEmpty) && pct > bestPct)
                {
                    bestPct = pct;
                }
            }

            return bestPct;
        }

        private static bool MatchesConditionFilter(
            ItemPrefab prefab,
            float conditionPct,
            int subItemCount,
            float minCondition,
            bool requireNonEmpty)
        {
            if (prefab.Health > 0f && prefab.Health * (conditionPct / 100f) + 0.01f < minCondition)
            {
                return false;
            }

            if (requireNonEmpty && conditionPct <= 0.1f && subItemCount <= 0)
            {
                return false;
            }

            return true;
        }

        public IReadOnlyList<ushort> FindContainersHoldingItem(ushort gridId, XeItemKey key, int maxResults = 8)
        {
            if (gridId == 0 || key.Identifier.IsEmpty || maxResults <= 0)
            {
                return Array.Empty<ushort>();
            }

            var matches = new List<ushort>();
            foreach (var mc in _mountedContainers.Values)
            {
                if (mc.GridId != gridId || !mc.AccountedInTerminal || mc.Item.Removed) { continue; }
                var inv = mc.Container.Inventory;
                if (inv == null || inv.IsEmpty()) { continue; }
                if (ContainerContainsKey(inv, key))
                {
                    matches.Add(mc.ContainerId);
                }
            }

            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.GridId != gridId || !cellMc.AccountedInTerminal || cellMc.Item.Removed) { continue; }
                if (cellMc.Cell.Store.HasKey(key) && !matches.Contains(cellMc.DriveId))
                {
                    matches.Add(cellMc.DriveId);
                }
            }

            matches.Sort();
            if (matches.Count > maxResults)
            {
                matches.RemoveRange(maxResults, matches.Count - maxResults);
            }
            return matches;
        }

        public IReadOnlyList<ushort> GetVirtualDebugContainers(ushort gridId)
        {
            return _debugVirtualContainersByGrid.TryGetValue(gridId, out var list)
                ? list.ToArray()
                : Array.Empty<ushort>();
        }

        public bool CanActorAccessBusViaTerminal(Character? actor, ushort busId)
        {
            return CanActorAccessGridEntityViaTerminal(actor, busId);
        }

        public XeDriveConfig? GetDriveConfig(ushort driveId)
        {
            return FindDriveComponent(driveId)?.GetConfig();
        }

        public bool CanActorAccessDriveViaTerminal(Character? actor, ushort driveId)
        {
            return CanActorAccessGridEntityViaTerminal(actor, driveId);
        }

        public bool CanActorAccessEntityViaTerminal(Character? actor, ushort entityId)
        {
            return CanActorAccessGridEntityViaTerminal(actor, entityId);
        }

        private bool CanActorAccessGridEntityViaTerminal(Character? actor, ushort targetEntityId)
        {
            if (!ValidateActorBase(actor, out _) || targetEntityId == 0 || _boundNetwork == null)
            {
                return false;
            }

            XeGridSnapshot? terminalGrid = null;
            if (actor!.SelectedItem is Item selectedTerm &&
                !selectedTerm.Removed &&
                selectedTerm.GetComponent<XeTerminalComponent>() != null &&
                (XeDebugMode.Enabled || _boundNetwork.CanInteractWithEntity(actor, selectedTerm.ID)))
            {
                terminalGrid = _boundNetwork.ResolveGridForTerminal(selectedTerm.ID, actor);
            }

            if (terminalGrid == null || !terminalGrid.IsOnline)
            {
                foreach (var held in actor.HeldItems)
                {
                    if (held == null || held.Removed) { continue; }
                    if (held.GetComponent<XeTerminalComponent>()?.IsWireless == true)
                    {
                        var wirelessGrid = _boundNetwork.ResolveGridForTerminal(held.ID, actor);
                        if (wirelessGrid != null && wirelessGrid.IsOnline)
                        {
                            terminalGrid = wirelessGrid;
                            break;
                        }
                    }
                }
            }

            // Also support [V] hotkey wireless terminals carried inside inventory/toolbelt/backpack (matches SubmarineBoundaryGuard.CanInteract).
            if ((terminalGrid == null || !terminalGrid.IsOnline) && actor.Inventory != null)
            {
                var ownedWireless = actor.Inventory.FindAllItems(
                    static it => it != null && !it.Removed && it.GetComponent<XeTerminalComponent>()?.IsWireless == true,
                    recursive: true);
                for (int i = 0; i < ownedWireless.Count; i++)
                {
                    var wt = ownedWireless[i];
                    var wirelessGrid = _boundNetwork.ResolveGridForTerminal(wt.ID, actor);
                    if (wirelessGrid != null && wirelessGrid.IsOnline)
                    {
                        terminalGrid = wirelessGrid;
                        break;
                    }
                }
            }

            if (terminalGrid == null || !terminalGrid.IsOnline)
            {
                return false;
            }

            var targetGrid = _boundNetwork.GetGridForEntity(targetEntityId);
            if (targetGrid != null && terminalGrid.GridId == targetGrid.GridId)
            {
                return true;
            }

            // Linked vanilla cabinets are not XE graph nodes in _gridByEntityId; resolve via their linked host controller(s).
            if (ResolveCabinetHostAndConfig(targetEntityId, out var hostCtrl, out _) && hostCtrl?.Item != null)
            {
                var hostGrid = _boundNetwork.GetGridForEntity(hostCtrl.Item.ID);
                if (hostGrid != null && terminalGrid.GridId == hostGrid.GridId)
                {
                    return true;
                }
            }

            var linkedBuses = _boundNetwork.GetBusesForContainer(targetEntityId);
            if (linkedBuses != null)
            {
                for (int i = 0; i < linkedBuses.Count; i++)
                {
                    var busGrid = _boundNetwork.GetGridForEntity(linkedBuses[i]);
                    if (busGrid != null && terminalGrid.GridId == busGrid.GridId)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public void Reset()
        {
            FlushDirtyCellPayloads();

            if (_boundNetwork != null)
            {
                _boundNetwork.OnGridTopologyChanged -= HandleGridTopologyChanged;
                _boundNetwork.OnDynamicLinkChanged -= HandleDynamicLinkChanged;
                _boundNetwork = null;
            }

            foreach (var mc in _mountedContainers.Values)
            {
                mc.Container?.OnContainedItemsChanged.TryDeregister(StorageChangedListenerId);
            }

            _mountedContainers.Clear();
            _cabinetToHost.Clear();
            _cabinetToGrid.Clear();
            _gridToLinkedCabinets.Clear();
            _debugVirtualContainersByGrid.Clear();
            _driveToGrid.Clear();
            _driveToCells.Clear();
            _mountedCells.Clear();
            VirtualStorageEpoch++;
            _pendingVirtualRemoveIds.Clear();
            _pendingUnmountContainerIds.Clear();
            _pendingUnmountCellIds.Clear();
            _migratedArmoryCellIds.Clear();
            _pendingActorSpawns.Clear();
            _inTransferOp = false;
            _dirtyDrainBuffer.Clear();
            _queuedOperations.Clear();
            _cachedBufferInCabinets.Clear();
            _cachedPickupOutCabinets.Clear();
            _dirtyPayloadCells.Clear();
            _payloadFlushBuffer.Clear();
            _dirtyAccountingCellIds.Clear();
            _dirtyCellDrainBuffer.Clear();
            _gridInventoryVersions.Clear();
            _pickupOutBackoff.Clear();
            _dirtyQueue.Clear();
            _accounting.Clear();
            _interestTracker.Clear();
            _deferredMpSyncInventories.Clear();
            _deferredMpSyncFlushBuffer.Clear();
            _mountsInUse = 0;
            _reconcileQueued = false;
            _automationBusAccum = 0f;
            _refillStationAccum = 0f;
            _cellPayloadFlushAccum = 0f;
        }

        private void HandleGridTopologyChanged(ushort gridId)
        {
            ReconcileMountsSafe();
            _interestTracker.MarkAllViewersNeedSnapshot();
        }

        private void HandleDynamicLinkChanged(ushort busId, ushort containerItemId, bool isLinked)
        {
            ReconcileMountsSafe();
            _interestTracker.MarkAllViewersNeedSnapshot();
        }

        private void ReconcileMountsSafe()
        {
            if (_mountsInUse > 0)
            {
                _reconcileQueued = true;
                return;
            }
            ReconcileMountsInternal();
        }

        private void ProcessQueuedMountOperations()
        {
            while (_queuedOperations.Count > 0)
            {
                var op = _queuedOperations.Dequeue();
                switch (op.Kind)
                {
                    case MountOpKind.UnmountContainer:
                        UnmountContainerInternal(op.ContainerId);
                        break;
                    case MountOpKind.ReconcileAll:
                        _reconcileQueued = true;
                        break;
                }
            }

            if (_reconcileQueued)
            {
                _reconcileQueued = false;
                ReconcileMountsInternal();
            }
        }

        private void EnterMountsScope()
        {
            _mountsInUse++;
        }

        private void ExitMountsScope()
        {
            _mountsInUse--;
            if (_mountsInUse == 0)
            {
                FlushDeferredMpInventorySyncs();
                if (_reconcileQueued || _queuedOperations.Count > 0)
                {
                    ProcessQueuedMountOperations();
                    FlushDeferredMpInventorySyncs();
                }
            }
        }

        private void ReconcileMountsInternal()
        {
            if (_boundNetwork == null) { return; }

            var desiredCabinetToHost = new Dictionary<ushort, ushort>();
            var desiredCabinetToGrid = new Dictionary<ushort, ushort>();
            var desiredGridCabinets = new Dictionary<ushort, List<ushort>>();
            var desiredContainerGrid = new Dictionary<ushort, ushort>();
            var desiredDebugVirtualContainers = new Dictionary<ushort, List<ushort>>();
            var desiredDriveToGrid = new Dictionary<ushort, ushort>();
            var desiredDriveCells = new Dictionary<ushort, List<ushort>>();
            var desiredCellMeta = new Dictionary<ushort, (ushort DriveId, ushort GridId, Item Item, XeStorageCellComponent Cell, XeDriveComponent Drive, bool Accounted)>();
            var desiredAccounted = new HashSet<ushort>();
            var desiredBufferInCabinets = new List<(ushort GridId, ushort CabinetId)>();
            var desiredPickupOutCabinets = new List<(ushort GridId, ushort CabinetId)>();

            var grids = _boundNetwork.GetAllGrids();
            for (int g = 0; g < grids.Count; g++)
            {
                var grid = grids[g];
                if (!grid.IsOnline) { continue; }

                var gridCabinets = new List<ushort>();
                for (int h = 0; h < grid.OnlineControllerIds.Count; h++)
                {
                    ushort hostId = grid.OnlineControllerIds[h];
                    var hostItem = Entity.FindEntityByID(hostId) as Item;
                    var hostCtrl = hostItem != null && !hostItem.Removed
                        ? hostItem.GetComponent<XeControllerComponent>()
                        : null;
                    if (hostCtrl == null) { continue; }

                    var linked = _boundNetwork.GetLinkedContainers(hostId);
                    if (linked.Count == 0) { continue; }

                    for (int c = 0; c < linked.Count; c++)
                    {
                        ushort containerId = linked[c];
                        if (desiredCabinetToHost.ContainsKey(containerId)) { continue; }
                        var container = FindItemContainer(containerId);
                        if (container == null || container.Item.Removed || XeLinkerComponent.IsAutomationMachine(container.Item)) { continue; }

                        var cfg = hostCtrl.GetCabinetConfig(containerId);
                        desiredCabinetToHost[containerId] = hostId;
                        desiredCabinetToGrid[containerId] = grid.GridId;
                        gridCabinets.Add(containerId);
                        desiredContainerGrid[containerId] = grid.GridId;

                        if (cfg.Role == XeBusRole.BufferIn && cfg.AccessMode != XeAccessMode.WriteOnly)
                        {
                            desiredBufferInCabinets.Add((grid.GridId, containerId));
                        }
                        else if (cfg.Role == XeBusRole.PickupOut &&
                                 cfg.AccessMode != XeAccessMode.ReadOnly &&
                                 (!string.IsNullOrWhiteSpace(cfg.AllowTags) ||
                                  !string.IsNullOrWhiteSpace(cfg.StockQuota) ||
                                  (cfg.AutoReclaimExcess && cfg.ReclaimUnlisted)))
                        {
                            desiredPickupOutCabinets.Add((grid.GridId, containerId));
                        }

                        if (cfg.Role != XeBusRole.BufferIn && cfg.AccessMode != XeAccessMode.WriteOnly)
                        {
                            desiredAccounted.Add(containerId);
                        }
                    }
                }

                if (gridCabinets.Count > 0)
                {
                    gridCabinets.Sort();
                    desiredGridCabinets[grid.GridId] = gridCabinets;
                }

                for (int d = 0; d < grid.OnlineDriveIds.Count; d++)
                {
                    ushort driveId = grid.OnlineDriveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null) { continue; }

                    desiredDriveToGrid[driveId] = grid.GridId;
                    var cellItems = drive.GetPluggedCellItems();
                    if (cellItems.Count == 0) { continue; }

                    var cellIds = new List<ushort>(cellItems.Count);
                    bool shouldAccount = drive.AccessMode != XeAccessMode.WriteOnly;
                    for (int c = 0; c < cellItems.Count; c++)
                    {
                        var ci = cellItems[c];
                        var cellComp = ci.GetComponent<XeStorageCellComponent>();
                        if (cellComp == null || ci.Removed) { continue; }

                        cellIds.Add(ci.ID);
                        desiredCellMeta[ci.ID] = (driveId, grid.GridId, ci, cellComp, drive, shouldAccount);
                    }

                    if (cellIds.Count > 0)
                    {
                        desiredDriveCells[driveId] = cellIds;
                    }
                }

                if (grid.IsDebugGrid && grid.LinkedContainerIds.Count > 0)
                {
                    var virtualList = new List<ushort>(grid.LinkedContainerIds.Count);
                    for (int c = 0; c < grid.LinkedContainerIds.Count; c++)
                    {
                        ushort containerId = grid.LinkedContainerIds[c];
                        if (desiredContainerGrid.ContainsKey(containerId)) { continue; }

                        var container = FindItemContainer(containerId);
                        if (container == null || container.Item.Removed || XeLinkerComponent.IsAutomationMachine(container.Item)) { continue; }

                        desiredContainerGrid[containerId] = grid.GridId;
                        desiredAccounted.Add(containerId);
                        virtualList.Add(containerId);
                    }

                    if (virtualList.Count > 0)
                    {
                        desiredDebugVirtualContainers[grid.GridId] = virtualList;
                    }
                }
            }

            // Unmount physical containers no longer linked to any online Host
            var toUnmount = new List<ushort>();
            foreach (ushort existingId in _mountedContainers.Keys)
            {
                if (!desiredContainerGrid.ContainsKey(existingId))
                {
                    toUnmount.Add(existingId);
                }
            }
            for (int i = 0; i < toUnmount.Count; i++)
            {
                UnmountContainerInternal(toUnmount[i]);
            }

            // Unmount virtual cells no longer inserted into any online drive
            var cellsToUnmount = new List<ushort>();
            foreach (ushort existingCellId in _mountedCells.Keys)
            {
                if (!desiredCellMeta.ContainsKey(existingCellId))
                {
                    cellsToUnmount.Add(existingCellId);
                }
            }
            for (int i = 0; i < cellsToUnmount.Count; i++)
            {
                UnmountCellInternal(cellsToUnmount[i]);
            }

            // Replace routing tables
            _cabinetToHost.Clear();
            foreach (var kvp in desiredCabinetToHost) { _cabinetToHost[kvp.Key] = kvp.Value; }

            _cabinetToGrid.Clear();
            foreach (var kvp in desiredCabinetToGrid) { _cabinetToGrid[kvp.Key] = kvp.Value; }

            _gridToLinkedCabinets.Clear();
            foreach (var kvp in desiredGridCabinets) { _gridToLinkedCabinets[kvp.Key] = kvp.Value; }

            _debugVirtualContainersByGrid.Clear();
            foreach (var kvp in desiredDebugVirtualContainers) { _debugVirtualContainersByGrid[kvp.Key] = kvp.Value; }

            _driveToGrid.Clear();
            foreach (var kvp in desiredDriveToGrid) { _driveToGrid[kvp.Key] = kvp.Value; }

            _driveToCells.Clear();
            foreach (var kvp in desiredDriveCells) { _driveToCells[kvp.Key] = kvp.Value; }

            _cachedBufferInCabinets.Clear();
            _cachedBufferInCabinets.AddRange(desiredBufferInCabinets);

            _cachedPickupOutCabinets.Clear();
            _cachedPickupOutCabinets.AddRange(desiredPickupOutCabinets);

            // Mount new containers & update accounting visibility / grid assignment
            foreach (var kvp in desiredContainerGrid)
            {
                ushort containerId = kvp.Key;
                ushort newGridId = kvp.Value;
                bool shouldAccount = desiredAccounted.Contains(containerId);

                if (_mountedContainers.TryGetValue(containerId, out var mc))
                {
                    bool wasAccounted = mc.AccountedInTerminal;
                    ushort oldGridId = mc.GridId;
                    mc.GridId = newGridId;
                    mc.AccountedInTerminal = shouldAccount;

                    if (wasAccounted && !shouldAccount)
                    {
                        _accounting.UnmountContainer(containerId);
                        BumpGridInventoryVersion(oldGridId);
                    }
                    else if (!wasAccounted && shouldAccount)
                    {
                        UpdateAccountingForContainer(mc);
                        BumpGridInventoryVersion(newGridId);
                    }
                    else if (shouldAccount && oldGridId != newGridId)
                    {
                        _accounting.ReassignContainerGrid(containerId, newGridId);
                        BumpGridInventoryVersion(oldGridId);
                        BumpGridInventoryVersion(newGridId);
                    }
                }
                else
                {
                    var container = FindItemContainer(containerId);
                    if (container == null || container.Item.Removed) { continue; }

                    mc = new MountedContainer
                    {
                        ContainerId = containerId,
                        Item = container.Item,
                        Container = container,
                        GridId = newGridId,
                        AccountedInTerminal = shouldAccount,
                        HasPoweredHost = container.Item.GetComponent<Powered>() != null,
                        LastTagsVersion = container.Item.TagsVersion,
                        LastVanillaDerivedTags = AutoZoningService.ComputeTagsFromVanillaContainerTags(container)
                    };
                    _mountedContainers[containerId] = mc;
                    container.OnContainedItemsChanged.RegisterOverwriteExisting(StorageChangedListenerId, OnMountedContainerChanged);

                    if (shouldAccount)
                    {
                        UpdateAccountingForContainer(mc);
                        BumpGridInventoryVersion(newGridId);
                    }
                    UpdateRechargingFlag(mc);
                }
            }

            foreach (var kvp in desiredCellMeta)
            {
                ushort cellId = kvp.Key;
                var meta = kvp.Value;
                if (_mountedCells.TryGetValue(cellId, out var existingCell))
                {
                    bool wasAccounted = existingCell.AccountedInTerminal;
                    ushort oldGridId = existingCell.GridId;
                    existingCell.DriveId = meta.DriveId;
                    existingCell.GridId = meta.GridId;
                    existingCell.Drive = meta.Drive;
                    existingCell.AccountedInTerminal = meta.Accounted;

                    if (wasAccounted && !meta.Accounted)
                    {
                        _accounting.UnmountContainer(cellId);
                    }
                    else if (!wasAccounted && meta.Accounted)
                    {
                        UpdateAccountingForCell(existingCell);
                    }
                    else if (meta.Accounted && oldGridId != meta.GridId)
                    {
                        _accounting.ReassignContainerGrid(cellId, meta.GridId);
                    }
                }
                else
                {
                    var mc = new MountedCell
                    {
                        CellId = cellId,
                        DriveId = meta.DriveId,
                        GridId = meta.GridId,
                        Item = meta.Item,
                        Cell = meta.Cell,
                        Drive = meta.Drive,
                        AccountedInTerminal = meta.Accounted
                    };
                    _mountedCells[cellId] = mc;
                    if (!meta.Cell.IsArmoryCell)
                    {
                        _migratedArmoryCellIds.Clear();
                    }
                    if (meta.Accounted)
                    {
                        UpdateAccountingForCell(mc);
                    }
                }
            }

            if (Authority.IsServerAuthority)
            {
                MigrateMisclassifiedArmoryItemsToStandardCells();
            }
        }

        private void MigrateMisclassifiedArmoryItemsToStandardCells()
        {
            if (_mountedCells.Count < 2) { return; }

            string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
            var armoryCells = new List<MountedCell>();
            foreach (var mc in _mountedCells.Values)
            {
                if (mc.Item == null || mc.Item.Removed) { continue; }
                if (mc.Cell.IsArmoryCell && mc.Cell.Store.VaultItemCount > 0 && !_migratedArmoryCellIds.Contains(mc.CellId))
                {
                    armoryCells.Add(mc);
                }
            }
            if (armoryCells.Count == 0) { return; }

            var modifiedStdCells = new HashSet<MountedCell>();
            for (int a = 0; a < armoryCells.Count; a++)
            {
                var src = armoryCells[a];
                var stdCells = new List<MountedCell>();
                foreach (var other in _mountedCells.Values)
                {
                    if (other.Item == null || other.Item.Removed) { continue; }
                    if (other.GridId == src.GridId && !other.Cell.IsArmoryCell && other.Drive != null && other.Drive.AccessMode != XeAccessMode.ReadOnly)
                    {
                        stdCells.Add(other);
                    }
                }
                if (stdCells.Count == 0)
                {
                    continue;
                }

                stdCells.Sort(static (x, y) =>
                {
                    int p = y.Drive.Priority.CompareTo(x.Drive.Priority);
                    return p != 0 ? p : x.CellId.CompareTo(y.CellId);
                });

                int moved = src.Cell.Store.ExtractMigratableVaultRecords(currentLevelSeed, rec => TryPlaceMigratedL1(stdCells, rec, modifiedStdCells));
                if (moved > 0)
                {
                    MarkCellDirtyForSync(src);
                    src.Cell.SyncPayloadFromStore(force: true);
                }
                _migratedArmoryCellIds.Add(src.CellId);
            }

            foreach (var std in modifiedStdCells)
            {
                MarkCellDirtyForSync(std);
                std.Cell.SyncPayloadFromStore(force: true);
            }
        }

        private static bool TryPlaceMigratedL1(
            List<MountedCell> stdCells,
            XeVaultRecord rec,
            HashSet<MountedCell> modifiedStdCells)
        {
            var l1Key = new XeItemKey(rec.Key.Identifier, rec.Key.Quality);
            bool hasPrefab = ItemPrefab.Prefabs.TryGet(rec.Key.Identifier, out var prefab) && prefab != null;
            string catStr = hasPrefab ? prefab!.Category.ToString() : string.Empty;
            var tags = hasPrefab ? prefab!.Tags : null;

            for (int i = 0; i < stdCells.Count; i++)
            {
                var target = stdCells[i];
                if (hasPrefab && !XeTagFilter.MatchesExpressions(prefab!.Identifier.Value, catStr, tags, target.Drive.AllowTags, target.Drive.DenyTags))
                {
                    continue;
                }
                if (!target.Cell.Store.CanInsert(l1Key, 1))
                {
                    continue;
                }
                if (target.Cell.Store.TryInsert(l1Key, rec.ConditionPercentage, 1))
                {
                    modifiedStdCells.Add(target);
                    return true;
                }
            }
            return false;
        }

        private void UnmountCellInternal(ushort cellId)
        {
            if (_mountedCells.TryGetValue(cellId, out var mc))
            {
                if (mc.Cell.Item != null && !mc.Cell.Item.Removed)
                {
                    mc.Cell.SyncPayloadFromStore(force: false);
                }
                _dirtyPayloadCells.Remove(mc.Cell);
                _dirtyAccountingCellIds.Remove(cellId);
                BumpGridInventoryVersion(mc.GridId);
            }
            _mountedCells.Remove(cellId);
            _pendingUnmountCellIds.Remove(cellId);
            _migratedArmoryCellIds.Remove(cellId);
            _accounting.UnmountContainer(cellId);
        }

        private void UpdateAccountingForCell(MountedCell mc)
        {
            var items = mc.Cell.Store.BuildItemSnapshots(static id =>
                ItemPrefab.Prefabs.TryGet(id, out var prefab) ? Math.Max(1, prefab.MaxStackSize) : 1);

            _accounting.UpdateContainer(new ContainerSnapshot(
                mc.CellId,
                mc.GridId,
                usedSlots: 0,
                totalSlots: 0,
                items: items,
                isVirtualCell: true,
                usedBytes: mc.Cell.Store.UsedBytes,
                totalBytes: mc.Cell.Store.MaxBytes));
        }

        private void UnmountContainerInternal(ushort containerId)
        {
            if (_mountedContainers.TryGetValue(containerId, out var mc))
            {
                mc.Container?.OnContainedItemsChanged.TryDeregister(StorageChangedListenerId);
                BumpGridInventoryVersion(mc.GridId);
                _mountedContainers.Remove(containerId);
            }

            _cabinetToHost.Remove(containerId);
            _cabinetToGrid.Remove(containerId);
            _pendingUnmountContainerIds.Remove(containerId);
            _dirtyQueue.RemoveContainer(containerId);
            _accounting.UnmountContainer(containerId);
        }

        private void OnMountedContainerChanged(ItemContainer container)
        {
            if (!Authority.IsServerAuthority) { return; }
            if (container?.Item == null || container.Item.Removed) { return; }
            ushort id = container.Item.ID;
            if (_mountedContainers.ContainsKey(id))
            {
                _dirtyQueue.Enqueue(id);
            }
        }

        private void SyncChangedVanillaContainerTags()
        {
            foreach (var mc in _mountedContainers.Values)
            {
                if (mc.Item == null || mc.Item.Removed) { continue; }
                int ver = mc.Item.TagsVersion;
                if (ver == mc.LastTagsVersion) { continue; }
                mc.LastTagsVersion = ver;

                if (!ResolveCabinetHostAndConfig(mc.ContainerId, out var hostCtrl, out var cfg) || hostCtrl == null) { continue; }
                string syncedTags = AutoZoningService.ComputeTagsFromVanillaContainerTags(mc.Container);
                if (string.Equals(syncedTags, mc.LastVanillaDerivedTags, StringComparison.Ordinal)) { continue; }
                mc.LastVanillaDerivedTags = syncedTags;
                if (!string.Equals(cfg.AllowTags, syncedTags, StringComparison.Ordinal))
                {
                    cfg.AllowTags = syncedTags;
                    hostCtrl.SetCabinetConfig(mc.ContainerId, cfg);
                    OnBusConfigSynced?.Invoke(mc.ContainerId, hostCtrl.GetCabinetConfig(mc.ContainerId), new[] { mc.ContainerId });
                }
            }
        }

        private void FlushDirtyCellAccounting()
        {
            if (_dirtyAccountingCellIds.Count == 0) { return; }

            _dirtyCellDrainBuffer.Clear();
            foreach (ushort cellId in _dirtyAccountingCellIds)
            {
                _dirtyCellDrainBuffer.Add(cellId);
            }
            _dirtyAccountingCellIds.Clear();

            for (int i = 0; i < _dirtyCellDrainBuffer.Count; i++)
            {
                ushort cellId = _dirtyCellDrainBuffer[i];
                if (_mountedCells.TryGetValue(cellId, out var mc) &&
                    mc.AccountedInTerminal &&
                    mc.Cell.Item != null &&
                    !mc.Cell.Item.Removed)
                {
                    UpdateAccountingForCell(mc);
                }
            }
        }

        private void FlushDirtyContainers()
        {
            FlushDirtyCellAccounting();
            if (_dirtyQueue.PendingCount == 0) { return; }

            _dirtyDrainBuffer.Clear();
            _dirtyQueue.Drain(_dirtyDrainBuffer);

            for (int i = 0; i < _dirtyDrainBuffer.Count; i++)
            {
                ushort containerId = _dirtyDrainBuffer[i];
                if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed)
                {
                    UnmountContainerInternal(containerId);
                    continue;
                }

                if (mc.AccountedInTerminal)
                {
                    UpdateAccountingForContainer(mc);
                }
                BumpGridInventoryVersion(mc.GridId);
                UpdateRechargingFlag(mc);
            }
        }

        private void UpdateAccountingForContainer(MountedContainer mc)
        {
            var inv = mc.Container.Inventory;
            if (inv == null)
            {
                _accounting.UpdateContainer(new ContainerSnapshot(mc.ContainerId, mc.GridId, 0, 0, Array.Empty<ItemSnapshot>()));
                return;
            }

            int usedSlots = 0;
            bool hasIo = false;
            var items = new List<ItemSnapshot>();

            var extSlotsBuf = new List<XeExternalStorageSlot>();
            XeExternalStorageRegistry.CollectSlots(mc.Item, extSlotsBuf);
            if (extSlotsBuf.Count > 0 || XeExternalStorageRegistry.IsExternalStorageItem(mc.Item))
            {
                hasIo = true;
                for (int s = 0; s < extSlotsBuf.Count; s++)
                {
                    var selfIo = extSlotsBuf[s];
                    if (selfIo.CurrentCount > 0 && selfIo.ItemPrefab != null)
                    {
                        items.Add(new ItemSnapshot(
                            selfIo.Key,
                            selfIo.ConditionPercentage,
                            Math.Max(1, selfIo.ItemPrefab.MaxStackSize),
                            count: selfIo.CurrentCount));
                    }
                }
            }

            var seenInnerSlots = new HashSet<int>();
            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                bool slotOccupied = false;
                foreach (var it in inv.GetItemsAt(slot))
                {
                    if (it == null || it.Removed) { continue; }
                    slotOccupied = true;

                    XeExternalStorageRegistry.CollectSlots(it, extSlotsBuf);
                    if (extSlotsBuf.Count > 0)
                    {
                        hasIo = true;
                        seenInnerSlots.Clear();
                        for (int s = 0; s < extSlotsBuf.Count; s++)
                        {
                            var nestedIo = extSlotsBuf[s];
                            if (it.OwnInventory is { } ioInv &&
                                nestedIo.PhysicalSlotIndex >= 0 &&
                                nestedIo.PhysicalSlotIndex < ioInv.Capacity &&
                                seenInnerSlots.Add(nestedIo.PhysicalSlotIndex))
                            {
                                foreach (var inner in ioInv.GetItemsAt(nestedIo.PhysicalSlotIndex))
                                {
                                    if (inner == null || inner.Removed) { continue; }
                                    int innerMaxStack = Math.Min(inner.Prefab.GetMaxStackSize(ioInv), nestedIo.MaxCount);
                                    items.Add(new ItemSnapshot(
                                        new XeItemKey(inner.Prefab.Identifier, inner.Quality),
                                        GetSafeConditionPercentage(inner),
                                        Math.Max(1, innerMaxStack)));
                                }
                            }

                            if (nestedIo.CurrentCount > 0 && nestedIo.ItemPrefab != null)
                            {
                                items.Add(new ItemSnapshot(
                                    nestedIo.Key,
                                    nestedIo.ConditionPercentage,
                                    Math.Max(1, nestedIo.ItemPrefab.MaxStackSize),
                                    count: nestedIo.CurrentCount));
                            }
                        }
                        continue;
                    }

                    int maxStack = Math.Min(it.Prefab.GetMaxStackSize(inv), mc.Container.GetMaxStackSize(slot));
                    var itemKey = XeItemVariantHelper.BuildItemKey(it, out var variantInfo);
                    items.Add(new ItemSnapshot(
                        itemKey,
                        GetSafeConditionPercentage(it),
                        Math.Max(1, maxStack),
                        count: 1,
                        variantItemId: variantInfo.VariantItemId,
                        ammoCount: variantInfo.AmmoCount,
                        ammoCapacity: variantInfo.AmmoCapacity,
                        ammoFillPct: variantInfo.AmmoFillPct,
                        payloadSummary: variantInfo.PayloadSummary));
                }
                if (slotOccupied)
                {
                    usedSlots++;
                }
            }

            mc.HasConditionStorage = hasIo;

            _accounting.UpdateContainer(new ContainerSnapshot(
                mc.ContainerId,
                mc.GridId,
                usedSlots,
                inv.Capacity,
                items));
        }

        private void UpdateRechargingFlag(MountedContainer mc)
        {
            if (mc.HasConditionStorage)
            {
                _dirtyQueue.SetRecharging(mc.ContainerId, true);
                return;
            }

            bool hasRecharging = false;
            var inv = mc.Container.Inventory;
            if (inv != null && (mc.HasPoweredHost || mc.Container.IsActive))
            {
                foreach (var it in inv.AllItems)
                {
                    if (it == null || it.Removed) { continue; }
                    if (it.Condition < it.MaxCondition)
                    {
                        hasRecharging = true;
                        break;
                    }
                    var pc = it.GetComponent<PowerContainer>();
                    if (pc != null && pc.Charge < pc.Capacity)
                    {
                        hasRecharging = true;
                        break;
                    }
                }
            }

            _dirtyQueue.SetRecharging(mc.ContainerId, hasRecharging);
        }

        private bool TryInsertItemIntoGrid(
            ushort gridId,
            Item item,
            Character? actor,
            ushort excludeContainerId,
            out XeResultCode failCode,
            bool excludeRefillStations = false)
        {
            failCode = XeResultCode.NoMatchingBus;
            if (_inTransferOp || item == null || item.Removed || item.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(item.ID))
            {
                failCode = XeResultCode.InvalidTarget;
                return false;
            }

            _inTransferOp = true;
            try
            {
                return TryInsertItemIntoGridCore(gridId, item, actor, excludeContainerId, out failCode, excludeRefillStations);
            }
            finally
            {
                _inTransferOp = false;
            }
        }

        private bool TryInsertItemIntoGridCore(
            ushort gridId,
            Item item,
            Character? actor,
            ushort excludeContainerId,
            out XeResultCode failCode,
            bool excludeRefillStations = false)
        {
            failCode = XeResultCode.NoMatchingBus;

            var cabinetIds = _gridLinkedCabinets(gridId);
            var driveIds = _gridDrives(gridId);
            bool hasVirtual = _debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers) && virtualContainers.Count > 0;
            if ((cabinetIds == null || cabinetIds.Count == 0) &&
                (driveIds == null || driveIds.Count == 0) &&
                !hasVirtual)
            {
                return false;
            }

            var candidates = new List<InsertBusSlotCandidate<InsertDestination>>();
            bool sawMatchingBus = false;
            bool sawAccessDenied = false;
            bool sawCellRejectedItem = false;

            if (cabinetIds != null)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    ushort containerId = cabinetIds[c];
                    if (containerId == excludeContainerId) { continue; }
                    if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.Storage ||
                        cfg.AccessMode == XeAccessMode.ReadOnly)
                    {
                        continue;
                    }

                    if (!CabinetMatchesItem(cfg, item)) { continue; }
                    sawMatchingBus = true;

                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (excludeRefillStations && IsAnyRefillStation(mc.Item)) { continue; }
                    if (mc.Container.Inventory == null) { continue; }

                    if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(actor, addMessage: false))
                    {
                        sawAccessDenied = true;
                        continue;
                    }

                    var insertExtSlots = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, insertExtSlots);
                    bool addedSelfIo = false;
                    for (int s = 0; s < insertExtSlots.Count; s++)
                    {
                        var selfIo = insertExtSlots[s];
                        if (XeExternalStorageRegistry.CanAcceptDeposit(selfIo, item))
                        {
                            candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                new InsertDestination(in selfIo, containerId),
                                cfg.Priority,
                                containerId,
                                containerId,
                                preferenceTier: 9));
                            addedSelfIo = true;
                        }
                    }
                    if (!addedSelfIo && mc.HasConditionStorage)
                    {
                        var inv = mc.Container.Inventory;
                        for (int slot = 0; slot < inv.Capacity; slot++)
                        {
                            foreach (var nested in inv.GetItemsAt(slot))
                            {
                                XeExternalStorageRegistry.CollectSlots(nested, insertExtSlots);
                                for (int s = 0; s < insertExtSlots.Count; s++)
                                {
                                    var nestedIo = insertExtSlots[s];
                                    if (XeExternalStorageRegistry.CanAcceptDeposit(nestedIo, item))
                                    {
                                        candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                            new InsertDestination(in nestedIo, containerId),
                                            cfg.Priority,
                                            containerId,
                                            containerId,
                                            preferenceTier: 9));
                                    }
                                }
                            }
                        }
                    }

                    if (!mc.Container.CanBeContained(item)) { continue; }

                    int preferenceTier = ComputeContainerPreferenceTier(cfg, mc.Container, item);
                    candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                        new InsertDestination(mc),
                        cfg.Priority,
                        containerId,
                        containerId,
                        preferenceTier));
                }
            }

            if (hasVirtual && virtualContainers != null)
            {
                sawMatchingBus = true;
                for (int c = 0; c < virtualContainers.Count; c++)
                {
                    ushort containerId = virtualContainers[c];
                    if (containerId == excludeContainerId) { continue; }
                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (excludeRefillStations && IsAnyRefillStation(mc.Item)) { continue; }
                    if (mc.Container.Inventory == null) { continue; }

                    var insertExtSlotsV = new List<XeExternalStorageSlot>();
                    XeExternalStorageRegistry.CollectSlots(mc.Item, insertExtSlotsV);
                    bool addedSelfIoV = false;
                    for (int s = 0; s < insertExtSlotsV.Count; s++)
                    {
                        var selfIo = insertExtSlotsV[s];
                        if (XeExternalStorageRegistry.CanAcceptDeposit(selfIo, item))
                        {
                            candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                new InsertDestination(in selfIo, containerId),
                                priority: 0,
                                busId: 0,
                                containerId,
                                preferenceTier: 9));
                            addedSelfIoV = true;
                        }
                    }
                    if (!addedSelfIoV && mc.HasConditionStorage)
                    {
                        var inv = mc.Container.Inventory;
                        for (int slot = 0; slot < inv.Capacity; slot++)
                        {
                            foreach (var nested in inv.GetItemsAt(slot))
                            {
                                XeExternalStorageRegistry.CollectSlots(nested, insertExtSlotsV);
                                for (int s = 0; s < insertExtSlotsV.Count; s++)
                                {
                                    var nestedIo = insertExtSlotsV[s];
                                    if (XeExternalStorageRegistry.CanAcceptDeposit(nestedIo, item))
                                    {
                                        candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                            new InsertDestination(in nestedIo, containerId),
                                            priority: 0,
                                            busId: 0,
                                            containerId,
                                            preferenceTier: 9));
                                    }
                                }
                            }
                        }
                    }

                    if (!mc.Container.CanBeContained(item)) { continue; }

                    int preferenceTier = ComputeContainerPreferenceTier(config: null, mc.Container, item);
                    candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                        new InsertDestination(mc),
                        priority: 0,
                        busId: 0,
                        containerId,
                        preferenceTier));
                }
            }

            bool requiresVault = false;
            int vaultSubCount = 0;
            if (driveIds != null && driveIds.Count > 0)
            {
                bool canStoreInCell = CanStoreInAnyVirtualCell(item, out requiresVault, out vaultSubCount);
                var key = requiresVault
                    ? XeItemVariantHelper.BuildItemKey(item, out _)
                    : new XeItemKey(item.Prefab.Identifier, item.Quality);
                if (!canStoreInCell)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        var drive = FindDriveComponent(driveIds[d]);
                        if (drive != null && drive.AccessMode != XeAccessMode.ReadOnly && drive.MatchesItem(item))
                        {
                            sawCellRejectedItem = true;
                            break;
                        }
                    }
                }
                else
                {
                    var writableDrives = new List<(ushort DriveId, XeDriveComponent Drive, List<ushort> CellIds)>(driveIds.Count);
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }
                        writableDrives.Add((driveId, drive, cellIds));
                    }

                    if (CollectVirtualCellInsertCandidates(writableDrives, item, key, requiresVault, vaultSubCount, candidates))
                    {
                        sawMatchingBus = true;
                    }
                }
            }

            if (candidates.Count == 0)
            {
                if (sawAccessDenied) { failCode = XeResultCode.AccessDenied; }
                else if (sawMatchingBus) { failCode = XeResultCode.ContainerFull; }
                else if (sawCellRejectedItem) { failCode = XeResultCode.CellCannotStoreItem; }
                else { failCode = XeResultCode.NoMatchingBus; }
                return false;
            }

            var ordered = SmartItemPicker.OrderInsertCandidates(candidates);
            for (int i = 0; i < ordered.Count; i++)
            {
                var dest = ordered[i].Container;
                if (dest.Physical is { } mc)
                {
                    var destInv = mc.Container.Inventory;
                    if (destInv == null) { continue; }

                    var sourceInv = item.ParentInventory;
                    if (ReferenceEquals(sourceInv, destInv)) { continue; }

                    if (destInv.TryPutItem(item, actor, allowedSlots: null, createNetworkEvent: true))
                    {
                        if (IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(item, out _)))
                        {
                            item.OrderedToBeIgnored = true;
                        }
                        SyncSourceInventoryInMp(sourceInv, destInv);
                        failCode = XeResultCode.Ok;
                        return true;
                    }
                }
                else if (dest.VirtualCell is { } cellMc)
                {
                    var key = requiresVault
                        ? XeItemVariantHelper.BuildItemKey(item, out _)
                        : new XeItemKey(item.Prefab.Identifier, item.Quality);
                    if (TryInsertItemIntoVirtualCell(cellMc, item, key, requiresVault))
                    {
                        failCode = XeResultCode.Ok;
                        return true;
                    }
                }
                else if (dest.HasExternalSlot)
                {
                    var sourceInv = item.ParentInventory;
                    if (XeExternalStorageRegistry.TryRefreshSlot(dest.ExternalSlot, out var liveIo) &&
                        XeExternalStorageRegistry.TryDeposit(liveIo, item))
                    {
                        if (dest.ParentContainerId != 0)
                        {
                            _dirtyQueue.Enqueue(dest.ParentContainerId);
                        }
                        SyncSourceInventoryInMp(sourceInv, liveIo.HostItem?.OwnInventory);
                        failCode = XeResultCode.Ok;
                        return true;
                    }
                }
            }

            failCode = sawAccessDenied
                ? XeResultCode.AccessDenied
                : (sawCellRejectedItem && !sawMatchingBus ? XeResultCode.CellCannotStoreItem : XeResultCode.ContainerFull);
            return false;
        }

        private static bool CanStoreInAnyVirtualCell(Item? item, out bool requiresVault, out int vaultSubCount)
        {
            requiresVault = XeVaultSerializer.RequiresVaultStorage(item);
            if (requiresVault)
            {
                return XeVaultSerializer.CanStoreInVault(item, out vaultSubCount);
            }

            vaultSubCount = 0;
            return CanStoreInVirtualCell(item);
        }

        private bool CollectVirtualCellInsertCandidates(
            List<(ushort DriveId, XeDriveComponent Drive, List<ushort> CellIds)> writableDrives,
            Item item,
            XeItemKey key,
            bool requiresVault,
            int vaultSubCount,
            List<InsertBusSlotCandidate<InsertDestination>> outCandidates)
        {
            bool sawMatchedDrive = false;
            for (int d = 0; d < writableDrives.Count; d++)
            {
                var (driveId, drive, cellIds) = writableDrives[d];
                if (!drive.MatchesItem(item)) { continue; }
                sawMatchedDrive = true;

                for (int c = 0; c < cellIds.Count; c++)
                {
                    ushort cellId = cellIds[c];
                    if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                    int preferenceTier;
                    if (requiresVault)
                    {
                        if (!mc.Cell.Store.CanInsertVault(key, vaultSubCount)) { continue; }
                        preferenceTier = mc.Cell.IsArmoryCell
                            ? (drive.HasExplicitAllowTags ? 9 : 7)
                            : (drive.HasExplicitAllowTags ? 8 : (mc.Cell.Store.HasKey(key) ? 6 : 5));
                    }
                    else
                    {
                        if (mc.Cell.IsArmoryCell) { continue; }
                        if (!mc.Cell.Store.CanInsert(key, 1)) { continue; }
                        preferenceTier = drive.HasExplicitAllowTags
                            ? 8
                            : (mc.Cell.Store.HasKey(key) ? 6 : 5);
                    }

                    outCandidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                        new InsertDestination(mc),
                        drive.Priority,
                        driveId,
                        cellId,
                        preferenceTier));
                }
            }
            return sawMatchedDrive;
        }

        private bool TryInsertItemIntoVirtualCell(MountedCell cellMc, Item item, XeItemKey key, bool requiresVault)
        {
            if (requiresVault)
            {
                var record = XeVaultSerializer.Capture(item);
                if (!cellMc.Cell.Store.TryInsertVault(record))
                {
                    return false;
                }
            }
            else
            {
                if (!cellMc.Cell.Store.TryInsert(key, GetSafeConditionPercentage(item), 1))
                {
                    return false;
                }
            }

            if (XeMissionBridge.HasActiveMineralMissions)
            {
                var missionSubItems = new List<Item>();
                XeVaultSerializer.CollectSubItemsPostOrder(item, missionSubItems);
                XeMissionBridge.NotifyItemTreeDepositedToVirtualCell(cellMc.Item.Submarine, item, missionSubItems);
            }

            MarkCellDirtyForSync(cellMc);
            RemoveItemTree(item);
            return true;
        }

        private void RemoveItemTree(Item rootItem)
        {
            var subItems = new List<Item>();
            XeVaultSerializer.CollectSubItemsPostOrder(rootItem, subItems);

            for (int i = 0; i < subItems.Count; i++)
            {
                RemoveSingleItemCleanly(subItems[i]);
            }
            RemoveSingleItemCleanly(rootItem);
        }

        private void RemoveSingleItemCleanly(Item target)
        {
            if (target == null || target.Removed) { return; }

            ushort itemId = target.ID;
            _pendingVirtualRemoveIds.Add(itemId);
            // Close 1-tick world pickup dupe window before Entity.Spawner removes the entity at frame end
            target.NonInteractable = true;
            if (target.body != null)
            {
                target.body.Enabled = false;
            }

            var sourceInv = target.ParentInventory;
            sourceInv?.RemoveItem(target);
            SyncSourceInventoryInMp(sourceInv, null);

            // If we are inside GameSession.EndRound(), Entity.Spawner.ProcessAll() has already completed;
            // remove synchronously so the entity can never linger on the submarine during SaveGame.
            if (Entity.Spawner != null && GameMain.GameSession?.RoundEnding != true)
            {
                Entity.Spawner.AddItemToRemoveQueue(target, _ => _pendingVirtualRemoveIds.Remove(itemId));
            }
            else
            {
                target.Remove();
                _pendingVirtualRemoveIds.Remove(itemId);
            }
        }

        public static bool CanStorePrefabInVirtualCell(ItemPrefab? prefab)
        {
            if (prefab == null || prefab.Identifier.IsEmpty) { return false; }
            if (PrefabVirtualCellCache.TryGetValue(prefab.Identifier, out bool cached))
            {
                return cached;
            }

            bool allowed = true;
            var tags = prefab.Tags;
            if (tags.Contains(CellTag) ||
                tags.Contains(ArtifactTag) ||
                tags.Contains(GeneticTag) ||
                tags.Contains(DontTakeTag) ||
                tags.Contains(IdCardTag) ||
                tags.Contains(IoBoxTag) ||
                tags.Contains(ItemStorageBoxTag) ||
                XeVaultSerializer.IsExternalVirtualStorageSignature(false, System.Linq.Enumerable.Select(tags, static t => t.Value)))
            {
                allowed = false;
            }
            else if (prefab.ConfigElement != null)
            {
                foreach (var elem in prefab.ConfigElement.Elements())
                {
                    if (BlockedVirtualCellComponentNames.Contains(elem.Name.LocalName))
                    {
                        allowed = false;
                        break;
                    }
                }
            }

            PrefabVirtualCellCache[prefab.Identifier] = allowed;
            return allowed;
        }

        public static bool CanStoreInVirtualCell(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (XeMissionBridge.IsProtectedMissionItem(item)) { return false; }
            if (item.GetComponent<XeStorageCellComponent>() != null ||
                item.GetComponent<XeEnergyCellComponent>() != null ||
                item.HasTag(CellTag)) { return false; }
            if (item.HasTag(ArtifactTag) || item.HasTag(GeneticTag) || item.HasTag(DontTakeTag)) { return false; }
            if (item.OwnInventory is { } own && !own.IsEmpty()) { return false; }
            if (item.GetComponent<IdCard>() != null || item.HasTag(IdCardTag)) { return false; }
            if (item.GetComponent<PowerContainer>() != null) { return false; }
            if (item.GetComponent<XeDriveComponent>() != null ||
                item.GetComponent<XeControllerComponent>() != null ||
                item.GetComponent<XeAutoAssemblerComponent>() != null ||
                item.GetComponent<XeTerminalComponent>() != null ||
                item.GetComponent<XeDisplayPanelComponent>() != null)
            {
                return false;
            }
            if (item.GetComponentByName(TerminalCompName) != null ||
                item.GetComponentByName(ItemLabelCompName) != null ||
                item.GetComponentByName(CustomInterfaceCompName) != null ||
                item.GetComponentByName(GeneticMaterialCompName) != null)
            {
                return false;
            }
            if (item.GetComponentByName(MemoryCompName) is { } memComp &&
                MemoryValueProp?.GetValue(memComp) is string memVal &&
                !string.IsNullOrEmpty(memVal))
            {
                return false;
            }
            if (XeVaultSerializer.IsExternalVirtualStorageItem(item))
            {
                return false;
            }
            return true;
        }

        public static bool IsSafeForMachineConsumption(Item? item)
        {
            if (item == null || item.Removed || item.IsInRemoveQueue) { return false; }
            if (XeMissionBridge.IsProtectedMissionItem(item)) { return false; }
            if (item.OrderedToBeIgnored || item.HasTag(Tags.IgnoredByAI))
            {
                return false;
            }
            if (item.GetComponent<XePackedFixtureComponent>() != null)
            {
                return false;
            }
            if (item.GetComponent<XeStorageCellComponent>() is { } cell && !cell.IsCellEmpty)
            {
                return false;
            }
            if (item.OwnInventory is { } own && !own.IsEmpty() && !XeItemVariantHelper.IsHiddenSyntheticContainer(item))
            {
                return false;
            }
            return true;
        }

        private List<ushort>? _gridDrives(ushort gridId)
        {
            if (gridId == 0 || _driveToGrid.Count == 0) { return null; }
            var list = new List<ushort>();
            foreach (var kvp in _driveToGrid)
            {
                if (kvp.Value == gridId)
                {
                    list.Add(kvp.Key);
                }
            }
            return list;
        }

        private static bool IsOxygenRefillStation(Item? item)
        {
            return item != null && !item.Removed && item.HasTag(OxygenTankRefillerTag);
        }

        private static bool IsBatteryRechargeStation(Item? item)
        {
            return item != null && !item.Removed && (item.HasTag(BatteryRechargerTag) || item.HasTag(ChargingDockTag));
        }

        private static bool IsAnyRefillStation(Item? item)
        {
            return IsOxygenRefillStation(item) || IsBatteryRechargeStation(item);
        }

        private static bool IsStationPowered(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.GetComponent<Powered>() is not { HasPower: false };
        }

        private static bool NeedsRefillOrRecharge(Item? item, out bool isOxygen, out bool isBattery)
        {
            isOxygen = false;
            isBattery = false;
            if (item == null || item.Removed || item.MaxCondition <= 0f || item.ConditionPercentage >= 99.0f)
            {
                return false;
            }
            isOxygen = item.HasTag(RefillableOxygenTag);
            isBattery = !isOxygen && item.HasTag(MobileBatteryTag);
            return isOxygen || isBattery;
        }

        private static readonly HashSet<string> SpecializedContainerTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "medcontainer",
            "medcabinet",
            "medcab",
            "medfabcab",
            "toxcontainer",
            "toxcabinet",
            "toxcab",
            "railgunammocontainer",
            "railgunshellrack",
            "ammoboxcontainer",
            "coilgunammoshelf",
            "oxygentankshelf",
            "divingsuitlocker",
            "divinggear",
            "divingcab",
            "divingsuitcontainer",
            "engcab",
            "reactorcab",
            "weaponholder",
            "gunrack",
            "armcab",
            "secarmcab",
            "mineralcab",
            "plantcontainer",
            "fishcontainer",
            "foodcontainer",
            "outpostarmcab",
            "outpostengcab",
            "outpostmedcab",
            "outpostmedcompartment",
            "outpostsecarmcab",
            "outpostdivingcab",
            "outpostreactorcab",
            "outpostmineralcab"
        };

        private static bool IsSpecializedContainer(ItemContainer container)
        {
            if (container?.Item == null || container.Item.Removed) { return false; }

            if (container.ContainableItemIdentifiers != null)
            {
                foreach (var id in container.ContainableItemIdentifiers)
                {
                    if (!id.IsEmpty)
                    {
                        return true;
                    }
                }
            }

            if (SpecializedContainerTags.Contains(container.Item.Prefab.Identifier.Value))
            {
                return true;
            }

            foreach (var tag in container.Item.GetTags())
            {
                if (!tag.IsEmpty && SpecializedContainerTags.Contains(tag.Value))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsDivingSuitLocker(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            string id = item.Prefab.Identifier.Value;
            if (id.IndexOf("divingsuit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.Equals("divinggear", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (var tag in item.GetTags())
            {
                if (tag.IsEmpty) { continue; }
                string t = tag.Value;
                if (t.Equals("divingsuitlocker", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("divinggear", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("divingsuit", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("divingsuitcontainer", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static int ComputeContainerPreferenceTier(XeBusConfig? config, ItemContainer container, Item item)
        {
            // Tier 10: Degraded O2/battery matching a powered refill/recharge station
            if (NeedsRefillOrRecharge(item, out bool isOxy, out bool isBat))
            {
                bool matchingStation = (isOxy && IsOxygenRefillStation(container.Item)) ||
                                       (isBat && IsBatteryRechargeStation(container.Item));
                if (matchingStation && IsStationPowered(container.Item))
                {
                    return 10;
                }
            }

            // Tier 8: Linked cabinet with explicit user-defined AllowTags
            if (config != null && !string.IsNullOrWhiteSpace(config.AllowTags))
            {
                return 8;
            }

            // Tier 4 & 3: Vanilla PreferredContainers & ShouldBeContained restrictions (supports edited container tags!)
            bool primaryVanilla = item.Prefab.IsContainerPreferred(item, container, out bool isPrefDefined, out bool isSecondary);
            bool explicitRestriction = container.ShouldBeContained(item, out bool hasRestrictions) && hasRestrictions;

            if ((primaryVanilla && isPrefDefined && !isSecondary) || explicitRestriction)
            {
                return 4;
            }

            if (primaryVanilla && isPrefDefined && isSecondary)
            {
                return 3;
            }

            // Tier 2 & 1: Generic / unspecialized cabinets (stack same-item first, avoid polluting wrong specialized cabinets)
            if (!IsSpecializedContainer(container))
            {
                return container.ContainsItemsWithSameIdentifier(item) ? 2 : 1;
            }

            // Tier 0: Specialized cabinet of an unrelated category (strictly overflow fallback)
            return 0;
        }

        private List<ushort>? _gridLinkedCabinets(ushort gridId)
        {
            if (gridId == 0) { return null; }
            return _gridToLinkedCabinets.TryGetValue(gridId, out var list) ? list : null;
        }

        private XeGridSnapshot? ResolveGridForTerminal(ushort terminalId)
        {
            if (terminalId == 0 || _boundNetwork == null) { return null; }
            return _boundNetwork.ResolveGridForTerminal(terminalId);
        }

        private bool ValidateTerminalInteraction(
            Character? actor,
            ushort terminalId,
            out Item? terminalItem,
            out XeGridSnapshot? grid,
            out XeCommandResult failResult)
        {
            terminalItem = null;
            grid = null;

            if (!ValidateActorBase(actor, out failResult))
            {
                return false;
            }

            terminalItem = Entity.FindEntityByID(terminalId) as Item;
            var termComp = terminalItem?.GetComponent<XeTerminalComponent>();
            if (terminalItem == null || terminalItem.Removed || termComp == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                return false;
            }

            if (termComp.IsWireless)
            {
                if (!XeDebugMode.Enabled && !ReferenceEquals(terminalItem.GetRootInventoryOwner(), actor))
                {
                    failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    return false;
                }

                grid = _boundNetwork?.ResolveGridForTerminal(terminalId, actor);
                if (grid == null && XeDebugMode.Enabled && _boundNetwork != null)
                {
                    _boundNetwork.MarkTopologyDirty();
                    _boundNetwork.FlushTopologyIfDirty();
                    ReconcileMountsSafe();
                    grid = _boundNetwork.ResolveGridForTerminal(terminalId, actor);
                }

                if (grid == null)
                {
                    failResult = XeCommandResult.Fail(XeResultCode.OutOfWirelessRange, "xe.result.outofwirelessrange");
                    return false;
                }

                if (!grid.IsOnline)
                {
                    failResult = FailFromNetworkStatus(grid.Status);
                    return false;
                }

                if (!XeDebugMode.Enabled &&
                    grid.TeamId != CharacterTeamType.None &&
                    actor!.TeamID != grid.TeamId)
                {
                    failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    return false;
                }

                if (!XeDebugMode.Enabled && _boundNetwork != null && !_boundNetwork.HasStoragePermission(actor, grid.GridId))
                {
                    failResult = XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied");
                    return false;
                }

                failResult = default;
                return true;
            }

            if (!ValidateActorReachAndTeam(actor!, terminalItem, out failResult))
            {
                return false;
            }

            grid = ResolveGridForTerminal(terminalId);
            if ((grid == null || !grid.IsOnline) && XeDebugMode.Enabled && _boundNetwork != null)
            {
                _boundNetwork.MarkTopologyDirty();
                _boundNetwork.FlushTopologyIfDirty();
                ReconcileMountsSafe();
                grid = ResolveGridForTerminal(terminalId);
            }
            if (grid == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
                return false;
            }

            if (!grid.IsOnline)
            {
                failResult = FailFromNetworkStatus(grid.Status);
                return false;
            }

            if (!XeDebugMode.Enabled && _boundNetwork != null && !_boundNetwork.HasStoragePermission(actor, grid.GridId))
            {
                failResult = XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied");
                return false;
            }

            failResult = default;
            return true;
        }

        private bool ValidateCabinetRuleInteraction(
            Character? actor,
            ushort cabinetId,
            out XeControllerComponent? hostCtrl,
            out Item? cabinetItem,
            out XeCommandResult failResult)
        {
            hostCtrl = null;
            cabinetItem = Entity.FindEntityByID(cabinetId) as Item;
            if (cabinetItem == null || cabinetItem.Removed || cabinetItem.GetComponent<ItemContainer>() == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                return false;
            }

            if (!ResolveCabinetHostAndConfig(cabinetId, out hostCtrl, out _) || hostCtrl == null)
            {
                failResult = XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
                return false;
            }

            if (actor != null)
            {
                if (!ValidateActorBase(actor, out failResult))
                {
                    return false;
                }
                if (!ValidateActorReachAndTeam(actor, cabinetItem, out failResult) &&
                    !ValidateActorReachAndTeam(actor, hostCtrl.Item, out _) &&
                    !CanActorAccessEntityViaTerminal(actor, hostCtrl.Item.ID) &&
                    !CanActorAccessEntityViaTerminal(actor, cabinetId))
                {
                    return false;
                }
            }

            failResult = default;
            return true;
        }

        private static bool ValidateActorBase(Character? actor, out XeCommandResult failResult)
        {
            if (actor == null || actor.Removed || actor.IsDead || actor.IsUnconscious || actor.IsIncapacitated)
            {
                failResult = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                return false;
            }

            if (actor.IsHandcuffed || actor.LockHands || !actor.CanInteract || actor.IsPrisoner || actor.IsEscorted)
            {
                failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                return false;
            }

            failResult = default;
            return true;
        }

        private bool ValidateActorReachAndTeam(Character actor, Item targetItem, out XeCommandResult failResult)
        {
            if (XeDebugMode.Enabled)
            {
                failResult = default;
                return true;
            }

            if (_boundNetwork != null && !_boundNetwork.CanInteractWithEntity(actor, targetItem.ID))
            {
                failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                return false;
            }

            if (targetItem.Submarine != null &&
                !XePermissionGuard.IsSameTeamForSubmarineAccess(
                    actor.TeamID,
                    targetItem.Submarine.TeamID,
                    targetItem.Submarine.Info?.IsOutpost == true))
            {
                failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                return false;
            }

            bool isSelected = actor.SelectedItem == targetItem || actor.SelectedSecondaryItem == targetItem;
            float dist = Vector2.Distance(actor.WorldPosition, targetItem.WorldPosition);
            if (dist > MaxFallbackInteractDistance && !isSelected)
            {
                failResult = XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                return false;
            }

            if (!isSelected && !actor.CanInteractWith(targetItem, checkLinked: false))
            {
                failResult = XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                return false;
            }

            failResult = default;
            return true;
        }

        private static bool TryPutIntoCharacterInventory(Character actor, Item item)
        {
            var inv = actor.Inventory;
            if (inv == null || item == null || item.Removed) { return false; }

            if (inv.TryPutItem(item, actor, allowedSlots: CharacterInventory.AnySlot, createNetworkEvent: true))
            {
                return true;
            }

            if (HasAnyAllowedSlot(item))
            {
                return inv.TryPutItem(item, actor, allowedSlots: item.AllowedSlots, createNetworkEvent: true);
            }

            return false;
        }

        private static bool AllowsAnySlot(Item item)
        {
            if (item?.AllowedSlots == null) { return false; }
            foreach (var slot in item.AllowedSlots)
            {
                if (slot.HasFlag(InvSlotType.Any))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasAnyAllowedSlot(Item item)
        {
            if (item?.AllowedSlots == null) { return false; }
            foreach (var _ in item.AllowedSlots)
            {
                return true;
            }
            return false;
        }

        private static (bool AllowsAny, bool IsDivingSuit) GetPrefabSlotProfile(ItemPrefab prefab)
        {
            if (prefab == null) { return (true, false); }
            if (PrefabSlotProfileCache.TryGetValue(prefab.Identifier, out var cached))
            {
                return cached;
            }

            bool allowsAny = false;
            bool hasOuterClothes = false;

            if (prefab.ConfigElement != null)
            {
                foreach (var elem in prefab.ConfigElement.Elements())
                {
                    string slotsStr = elem.GetAttributeString("slots", string.Empty);
                    if (string.IsNullOrWhiteSpace(slotsStr)) { continue; }

                    var parts = slotsStr.Split(new[] { ',', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length; i++)
                    {
                        if (string.Equals(parts[i], "Any", StringComparison.OrdinalIgnoreCase))
                        {
                            allowsAny = true;
                        }
                        else if (string.Equals(parts[i], "OuterClothes", StringComparison.OrdinalIgnoreCase))
                        {
                            hasOuterClothes = true;
                        }
                    }
                }
            }

            bool isDivingSuit = hasOuterClothes &&
                !allowsAny &&
                (prefab.Tags.Contains("deepdiving") ||
                 prefab.Tags.Contains("heavydivinggear") ||
                 prefab.Tags.Contains("exosuit") ||
                 prefab.Tags.Contains("diving"));

            var profile = (allowsAny, isDivingSuit);
            PrefabSlotProfileCache[prefab.Identifier] = profile;
            return profile;
        }

        private static bool IsDivingSuitItem(Item item)
        {
            if (item == null || item.Removed || item.Prefab == null) { return false; }
            return GetPrefabSlotProfile(item.Prefab).IsDivingSuit;
        }

        private static void DropItemAtActorFeet(Item item, Character actor)
        {
            if (item == null || item.Removed || actor == null) { return; }
            item.Drop(actor, createNetworkEvent: true, setTransform: true);
            item.SetTransform(actor.SimPosition, 0f, findNewHull: true, setPrevTransform: true, forceSubmarine: actor.Submarine);
        }

        private void SyncSourceInventoryInMp(Inventory? sourceInv, Inventory? destInv)
        {
            if (!Authority.IsMultiplayer || sourceInv == null || ReferenceEquals(sourceInv, destInv))
            {
                return;
            }
            if (_mountsInUse > 0)
            {
                _deferredMpSyncInventories.Add(sourceInv);
                return;
            }
            sourceInv.CreateNetworkEvent();
        }

        private void FlushDeferredMpInventorySyncs()
        {
            if (_deferredMpSyncInventories.Count == 0)
            {
                return;
            }

            _deferredMpSyncFlushBuffer.Clear();
            foreach (var inv in _deferredMpSyncInventories)
            {
                _deferredMpSyncFlushBuffer.Add(inv);
            }
            _deferredMpSyncInventories.Clear();

            for (int i = 0; i < _deferredMpSyncFlushBuffer.Count; i++)
            {
                var inv = _deferredMpSyncFlushBuffer[i];
                if (inv == null) { continue; }
                if (inv.Owner is Item ownerItem && ownerItem.Removed) { continue; }
                if (inv.Owner is Character ownerChar && ownerChar.Removed) { continue; }
                inv.CreateNetworkEvent();
            }
            _deferredMpSyncFlushBuffer.Clear();
        }

        private static bool IsContainerSelectedByAnyCharacter(Item containerItem)
        {
            foreach (var c in Character.CharacterList)
            {
                if (c == null || c.Removed || c.IsDead) { continue; }
                if (c.SelectedItem == containerItem || c.SelectedSecondaryItem == containerItem)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsProtectedQuickDepositItem(Item item)
        {
            return item.GetComponent<IdCard>() != null ||
                   item.GetComponent<XeLinkerComponent>() != null ||
                   item.GetComponent<XeStorageCellComponent>() != null ||
                   item.GetComponent<XeTerminalComponent>() != null ||
                   item.HasTag(IdCardTag) ||
                   item.HasTag(XeLinkerTag) ||
                   item.HasTag(CellTag) ||
                   item.HasTag(WirelessTerminalTag) ||
                   XeVaultSerializer.IsExternalVirtualStorageItem(item);
        }

        private static bool IsActorAllowedToDepositItem(Character actor, Item item)
        {
            if (XeDebugMode.Enabled)
            {
                return true;
            }

            var inv = item.ParentInventory;
            for (int depth = 0; depth < 8 && inv != null; depth++)
            {
                if (ReferenceEquals(inv.Owner, actor))
                {
                    return true;
                }
                if (actor.SelectedSecondaryItem != null && ReferenceEquals(inv.Owner, actor.SelectedSecondaryItem))
                {
                    return true;
                }
                if (inv.Owner is Item ownerItem)
                {
                    inv = ownerItem.ParentInventory;
                }
                else
                {
                    break;
                }
            }

            return Vector2.DistanceSquared(actor.WorldPosition, item.WorldPosition) <=
                   MaxFallbackInteractDistance * MaxFallbackInteractDistance;
        }

        private static bool ContainerContainsKey(Inventory inv, XeItemKey key)
        {
            var extSlots = new List<XeExternalStorageSlot>();
            if (inv.Owner is Item ownerItem)
            {
                XeExternalStorageRegistry.CollectSlots(ownerItem, extSlots);
                for (int s = 0; s < extSlots.Count; s++)
                {
                    var slot = extSlots[s];
                    if (slot.CurrentCount > 0 && slot.ItemPrefab != null && slot.Key == key)
                    {
                        return true;
                    }
                }
            }

            foreach (var item in inv.AllItems)
            {
                if (item == null || item.Removed) { continue; }
                XeExternalStorageRegistry.CollectSlots(item, extSlots);
                if (extSlots.Count > 0)
                {
                    for (int s = 0; s < extSlots.Count; s++)
                    {
                        var slot = extSlots[s];
                        if (slot.CurrentCount > 0 && slot.ItemPrefab != null && slot.Key == key)
                        {
                            return true;
                        }
                        if (item.OwnInventory is { } ioInv &&
                            slot.PhysicalSlotIndex >= 0 &&
                            slot.PhysicalSlotIndex < ioInv.Capacity)
                        {
                            foreach (var inner in ioInv.GetItemsAt(slot.PhysicalSlotIndex))
                            {
                                if (inner != null && !inner.Removed &&
                                    inner.Prefab.Identifier == key.Identifier &&
                                    inner.Quality == key.Quality &&
                                    XeItemVariantHelper.BuildItemKey(inner, out _) == key)
                                {
                                    return true;
                                }
                            }
                        }
                    }
                    continue;
                }

                if (item.Prefab.Identifier == key.Identifier &&
                    item.Quality == key.Quality &&
                    XeItemVariantHelper.BuildItemKey(item, out _) == key)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<Item> SnapshotInventoryItems(Inventory inv)
        {
            var list = new List<Item>();
            foreach (var item in inv.AllItems)
            {
                if (item != null && !item.Removed)
                {
                    list.Add(item);
                }
            }
            return list;
        }

        private static float GetSafeConditionPercentage(Item item)
        {
            return item.MaxCondition <= 0f ? 100f : item.ConditionPercentage;
        }

        private static bool CabinetMatchesItem(XeBusConfig config, Item candidate)
        {
            if (candidate == null || candidate.Removed || candidate.Prefab == null) { return false; }
            if (string.IsNullOrWhiteSpace(config.AllowTags) && string.IsNullOrWhiteSpace(config.DenyTags))
            {
                return true;
            }

            return XeTagFilter.MatchesExpressions(
                candidate.Prefab.Identifier.Value,
                candidate.Prefab.Category.ToString(),
                candidate.GetTags(),
                config.AllowTags,
                config.DenyTags);
        }

        private static bool CabinetMatchesPrefab(XeBusConfig config, ItemPrefab prefab)
        {
            if (prefab == null) { return false; }
            if (string.IsNullOrWhiteSpace(config.AllowTags) && string.IsNullOrWhiteSpace(config.DenyTags))
            {
                return true;
            }

            return XeTagFilter.MatchesExpressions(
                prefab.Identifier.Value,
                prefab.Category.ToString(),
                prefab.Tags,
                config.AllowTags,
                config.DenyTags);
        }

        private bool ResolveCabinetHostAndConfig(
            ushort cabinetId,
            out XeControllerComponent? hostCtrl,
            out XeBusConfig config)
        {
            hostCtrl = null;
            config = new XeBusConfig();
            if (cabinetId == 0) { return false; }

            ushort hostId = 0;
            if (!_cabinetToHost.TryGetValue(cabinetId, out hostId) || hostId == 0)
            {
                var hosts = _boundNetwork?.GetBusesForContainer(cabinetId);
                if (hosts != null && hosts.Count > 0)
                {
                    hostId = hosts[0];
                }
            }

            if (hostId == 0 || Entity.FindEntityByID(hostId) is not Item hostItem || hostItem.Removed)
            {
                return false;
            }

            hostCtrl = hostItem.GetComponent<XeControllerComponent>();
            if (hostCtrl == null)
            {
                return false;
            }

            config = hostCtrl.GetCabinetConfig(cabinetId);
            return true;
        }

        private static XeDriveComponent? FindDriveComponent(ushort driveId)
        {
            return Entity.FindEntityByID(driveId) is Item item && !item.Removed
                ? item.GetComponent<XeDriveComponent>()
                : null;
        }

        private static ItemContainer? FindItemContainer(ushort containerItemId)
        {
            return Entity.FindEntityByID(containerItemId) is Item item && !item.Removed
                ? item.GetComponent<ItemContainer>()
                : null;
        }

        private void EmitSnapshot(ulong clientKey, XeNetTerminalSnapshot snapshot)
        {
            OnTerminalSnapshotReady?.Invoke(clientKey, snapshot);
        }

        private void EmitDelta(ulong clientKey, XeNetTerminalDelta delta)
        {
            OnTerminalDeltaReady?.Invoke(clientKey, delta);
        }

        private static XeCommandResult FailFromNetworkStatus(XeNetworkStatus status) => status switch
        {
            XeNetworkStatus.NoPower => XeCommandResult.Fail(XeResultCode.NoPower, "xe.result.nopower"),
            XeNetworkStatus.NoBandwidth => XeCommandResult.Fail(XeResultCode.NoBandwidth, "xe.result.nobandwidth"),
            XeNetworkStatus.OutOfRange => XeCommandResult.Fail(XeResultCode.OutOfWirelessRange, "xe.result.outofwirelessrange"),
            _ => XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline")
        };

    }
}
