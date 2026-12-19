using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Automation;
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
    public sealed class XeStorageService : IStorageService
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

        private sealed class MountedContainer
        {
            public ushort ContainerId;
            public Item Item = null!;
            public ItemContainer Container = null!;
            public ushort GridId;
            public bool AccountedInTerminal;
            public bool HasPoweredHost;
            public bool HasConditionStorage;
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
            public Item? IoBoxItem { get; }
            public float ConditionPercentage { get; }
            public bool IsVaultRecord { get; }

            public ExtractSource(Item physicalItem)
            {
                PhysicalItem = physicalItem;
                VirtualCell = null;
                IoBoxItem = null;
                ConditionPercentage = 100f;
                IsVaultRecord = false;
            }

            public ExtractSource(MountedCell virtualCell, float conditionPercentage, bool isVaultRecord = false)
            {
                PhysicalItem = null;
                VirtualCell = virtualCell;
                IoBoxItem = null;
                ConditionPercentage = conditionPercentage;
                IsVaultRecord = isVaultRecord;
            }

            public ExtractSource(Item ioBoxItem, float conditionPercentage)
            {
                PhysicalItem = null;
                VirtualCell = null;
                IoBoxItem = ioBoxItem;
                ConditionPercentage = conditionPercentage;
                IsVaultRecord = false;
            }
        }

        private readonly struct InsertDestination
        {
            public MountedContainer? Physical { get; }
            public MountedCell? VirtualCell { get; }
            public Item? IoBoxItem { get; }
            public ushort ParentContainerId { get; }

            public InsertDestination(MountedContainer physical)
            {
                Physical = physical;
                VirtualCell = null;
                IoBoxItem = null;
                ParentContainerId = physical.ContainerId;
            }

            public InsertDestination(MountedCell virtualCell)
            {
                Physical = null;
                VirtualCell = virtualCell;
                IoBoxItem = null;
                ParentContainerId = 0;
            }

            public InsertDestination(Item ioBoxItem, ushort parentContainerId)
            {
                Physical = null;
                VirtualCell = null;
                IoBoxItem = ioBoxItem;
                ParentContainerId = parentContainerId;
            }
        }

        private readonly struct RestockSource
        {
            public Item? PhysicalItem { get; }
            public MountedCell? VirtualCell { get; }
            public XeItemKey VirtualKey { get; }
            public float ConditionPercentage { get; }

            public RestockSource(Item physicalItem)
            {
                PhysicalItem = physicalItem;
                VirtualCell = null;
                VirtualKey = default;
                ConditionPercentage = 100f;
            }

            public RestockSource(MountedCell virtualCell, XeItemKey virtualKey, float conditionPercentage)
            {
                PhysicalItem = null;
                VirtualCell = virtualCell;
                VirtualKey = virtualKey;
                ConditionPercentage = conditionPercentage;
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
        private readonly XePendingSpawnTracker _pendingActorSpawns = new();
        private readonly List<ushort> _dirtyDrainBuffer = new();
        private readonly Queue<MountOp> _queuedOperations = new();
        private readonly List<(ushort GridId, ushort CabinetId)> _cachedBufferInCabinets = new();
        private readonly List<(ushort GridId, ushort CabinetId)> _cachedPickupOutCabinets = new();
        private readonly HashSet<XeStorageCellComponent> _dirtyPayloadCells = new();
        private readonly List<XeStorageCellComponent> _payloadFlushBuffer = new();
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
            _interestTracker.Flush(
                deltaTime,
                ResolveGridForTerminal,
                _accounting,
                EmitSnapshot,
                EmitDelta);
        }

        public IReadOnlyList<XeAggregatedEntry> GetAggregatedEntries(ushort gridId)
        {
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

        public int CountPlayerSubVirtualStock(Identifier itemIdentifier)
        {
            if (itemIdentifier.IsEmpty) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int total = 0;
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (cellMc.Item == null || cellMc.Item.Removed) { continue; }
                    if (cellMc.Item.Submarine?.Info?.Type != SubmarineType.Player) { continue; }
                    total += cellMc.Cell.Store.CountTotalItemsForIdentifier(itemIdentifier);
                }
                return total;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int TryConsumeVirtualForMission(Identifier itemIdentifier, int requestedCount)
        {
            if (itemIdentifier.IsEmpty || requestedCount <= 0) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int remaining = requestedCount;
                var modifiedCells = new List<MountedCell>();
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (remaining <= 0) { break; }
                    if (cellMc.Item == null || cellMc.Item.Removed) { continue; }
                    if (cellMc.Item.Submarine?.Info?.Type != SubmarineType.Player) { continue; }

                    int took = cellMc.Cell.Store.TryConsumeForMission(itemIdentifier, remaining);
                    if (took > 0)
                    {
                        remaining -= took;
                        modifiedCells.Add(cellMc);
                    }
                }

                for (int i = 0; i < modifiedCells.Count; i++)
                {
                    var cellMc = modifiedCells[i];
                    MarkCellDirtyForSync(cellMc);
                    cellMc.Cell.SyncPayloadFromStore(force: true);
                }

                return requestedCount - remaining;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public void AccumulatePlayerSubVirtualOwnedCounts(Dictionary<Identifier, (int NonEmpty, int Total)> dest)
        {
            if (dest == null) { return; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (cellMc.Item == null || cellMc.Item.Removed) { continue; }
                    if (cellMc.Item.Submarine?.Info?.Type != SubmarineType.Player) { continue; }
                    cellMc.Cell.Store.AccumulateOwnedCounts(dest);
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public void CollectPlayerSubVirtualL1Counts(Dictionary<Identifier, int> dest, bool excludeAiLocked = true, bool usableOnly = true)
        {
            if (dest == null) { return; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (cellMc.Item == null || cellMc.Item.Removed) { continue; }
                    if (cellMc.Item.Submarine?.Info?.Type != SubmarineType.Player) { continue; }
                    ushort gid = cellMc.GridId;
                    cellMc.Cell.Store.CollectL1CountsByIdentifier(
                        dest,
                        excludeAiLocked ? k => !IsKeyAiLocked(gid, k) : null,
                        usableOnly);
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int CountPlayerSubVirtualL1Matching(Func<ItemPrefab, bool> prefabPredicate, bool excludeAiLocked = true, bool usableOnly = true)
        {
            if (prefabPredicate == null) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int total = 0;
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (cellMc.Item == null || cellMc.Item.Removed) { continue; }
                    if (cellMc.Item.Submarine?.Info?.Type != SubmarineType.Player) { continue; }
                    ushort gid = cellMc.GridId;
                    total += cellMc.Cell.Store.CountL1Matching(k =>
                    {
                        if (excludeAiLocked && IsKeyAiLocked(gid, k)) { return false; }
                        return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                    }, usableOnly);
                }
                return total;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int TryConsumePlayerSubVirtualL1Matching(Func<ItemPrefab, bool> prefabPredicate, int requestedCount, bool excludeAiLocked = true, bool usableOnly = true)
        {
            if (prefabPredicate == null || requestedCount <= 0) { return 0; }
            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                int remaining = requestedCount;
                var modifiedCells = new List<MountedCell>();
                foreach (var cellMc in _mountedCells.Values)
                {
                    if (remaining <= 0) { break; }
                    if (cellMc.Item == null || cellMc.Item.Removed) { continue; }
                    if (cellMc.Item.Submarine?.Info?.Type != SubmarineType.Player) { continue; }
                    ushort gid = cellMc.GridId;
                    int took = cellMc.Cell.Store.TryConsumeL1Matching(k =>
                    {
                        if (excludeAiLocked && IsKeyAiLocked(gid, k)) { return false; }
                        return ItemPrefab.Prefabs.TryGet(k.Identifier, out var pf) && pf != null && prefabPredicate(pf);
                    }, remaining, usableOnly);
                    if (took > 0)
                    {
                        remaining -= took;
                        modifiedCells.Add(cellMc);
                    }
                }

                for (int i = 0; i < modifiedCells.Count; i++)
                {
                    var cellMc = modifiedCells[i];
                    MarkCellDirtyForSync(cellMc);
                    cellMc.Cell.SyncPayloadFromStore(force: true);
                }

                return requestedCount - remaining;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private void MarkCellDirtyForSync(MountedCell mc)
        {
            mc.Cell.MarkPayloadDirty();
            _dirtyPayloadCells.Add(mc.Cell);
            if (mc.AccountedInTerminal)
            {
                UpdateAccountingForCell(mc);
            }
            BumpGridInventoryVersion(mc.GridId);
        }

        private void FlushDirtyCellPayloads()
        {
            if (_dirtyPayloadCells.Count == 0) { return; }

            _payloadFlushBuffer.Clear();
            foreach (var cell in _dirtyPayloadCells)
            {
                _payloadFlushBuffer.Add(cell);
            }
            _dirtyPayloadCells.Clear();

            for (int i = 0; i < _payloadFlushBuffer.Count; i++)
            {
                var cell = _payloadFlushBuffer[i];
                if (cell.Item != null && !cell.Item.Removed)
                {
                    cell.SyncPayloadFromStore(force: false);
                }
            }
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

                void CollectCabinetExtractCandidates(
                    Inventory inv,
                    ushort containerId,
                    ushort busId,
                    int busPriority)
                {
                    if (inv.Owner is Item ownerItem &&
                        XeConditionStorageBridge.TryInspect(ownerItem, out var selfIo) &&
                        selfIo.ItemPrefab != null &&
                        selfIo.Key == key &&
                        selfIo.CurrentItemCount > 0 &&
                        Entity.Spawner != null)
                    {
                        int overflowAdd = Math.Min(count, selfIo.CurrentItemCount);
                        for (int k = 0; k < overflowAdd; k++)
                        {
                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                new ExtractSource(ownerItem, selfIo.ConditionPercentage),
                                busPriority,
                                busId,
                                containerId,
                                slotIndex: -1,
                                itemId: ownerItem.ID,
                                conditionPercentage: selfIo.ConditionPercentage));
                        }
                    }

                    for (int slot = 0; slot < inv.Capacity; slot++)
                    {
                        foreach (var candidate in inv.GetItemsAt(slot))
                        {
                            if (candidate == null || candidate.Removed || candidate.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(candidate.ID)) { continue; }

                            if (XeConditionStorageBridge.TryInspect(candidate, out var nestedIo))
                            {
                                if (nestedIo.ItemPrefab != null && nestedIo.Key == key)
                                {
                                    if (nestedIo.CurrentItemCount > 0 && Entity.Spawner != null)
                                    {
                                        int overflowAdd = Math.Min(count, nestedIo.CurrentItemCount);
                                        for (int k = 0; k < overflowAdd; k++)
                                        {
                                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                                new ExtractSource(candidate, nestedIo.ConditionPercentage),
                                                busPriority,
                                                busId,
                                                containerId,
                                                slotIndex: -1,
                                                itemId: candidate.ID,
                                                conditionPercentage: nestedIo.ConditionPercentage));
                                        }
                                    }

                                    if (candidate.OwnInventory is { } ioInv &&
                                        nestedIo.SlotIndex >= 0 &&
                                        nestedIo.SlotIndex < ioInv.Capacity)
                                    {
                                        foreach (var inner in ioInv.GetItemsAt(nestedIo.SlotIndex))
                                        {
                                            if (inner == null || inner.Removed || inner.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(inner.ID)) { continue; }
                                            if (inner.Prefab.Identifier != key.Identifier || inner.Quality != key.Quality) { continue; }
                                            candidates.Add(new ExtractCandidate<ExtractSource>(
                                                new ExtractSource(inner),
                                                busPriority,
                                                busId,
                                                containerId,
                                                slotIndex: nestedIo.SlotIndex,
                                                itemId: inner.ID,
                                                conditionPercentage: GetSafeConditionPercentage(inner)));
                                        }
                                    }
                                }
                                continue;
                            }

                            if (XeVaultSerializer.IsExternalVirtualStorageItem(candidate)) { continue; }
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
                        bool isIo = src.IoBoxItem != null;
                        if (isIo != ioPass) { continue; }

                        if (src.IoBoxItem is { } ioBox)
                        {
                            if (virtualPrefab == null || Entity.Spawner == null) { break; }

                            if (!XeConditionStorageBridge.TryInspect(ioBox, out var liveIo) ||
                                liveIo.ItemPrefab == null ||
                                liveIo.Key != key ||
                                liveIo.CurrentItemCount <= 0)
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

                            if (XeConditionStorageBridge.TryConsumeOverflow(liveIo, 1) <= 0)
                            {
                                continue;
                            }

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
                                            if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                            {
                                                spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                            }
                                            XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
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
                                        XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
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

        private readonly struct SortableContainerEntry
        {
            public MountedContainer Mounted { get; }
            public XeBusConfig? Config { get; }
            public ushort BusId { get; }
            public int Priority { get; }

            public SortableContainerEntry(MountedContainer mounted, XeBusConfig? config, ushort busId, int priority)
            {
                Mounted = mounted;
                Config = config;
                BusId = busId;
                Priority = priority;
            }
        }

        private List<SortableContainerEntry> CollectSortableStorageContainers(
            ushort gridId,
            Character? actor,
            bool skipSuitLockers)
        {
            var byContainerId = new Dictionary<ushort, SortableContainerEntry>();

            var cabinetIds = _gridLinkedCabinets(gridId);
            if (cabinetIds != null)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    ushort containerId = cabinetIds[c];
                    if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.Storage ||
                        cfg.AccessMode != XeAccessMode.ReadWrite)
                    {
                        continue;
                    }

                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (mc.Container.Inventory == null) { continue; }
                    if (IsAnyRefillStation(mc.Item) || mc.Item.HasTag(DontTakeTag)) { continue; }
                    if (skipSuitLockers && IsDivingSuitLocker(mc.Item)) { continue; }
                    if (!XeDebugMode.Enabled && actor != null && !mc.Container.HasRequiredItems(actor, addMessage: false)) { continue; }
                    if (IsContainerSelectedByAnyCharacter(mc.Item)) { continue; }

                    if (!byContainerId.TryGetValue(containerId, out var existing) || cfg.Priority > existing.Priority)
                    {
                        byContainerId[containerId] = new SortableContainerEntry(mc, cfg, containerId, cfg.Priority);
                    }
                }
            }

            if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualIds))
            {
                for (int c = 0; c < virtualIds.Count; c++)
                {
                    ushort containerId = virtualIds[c];
                    if (byContainerId.ContainsKey(containerId)) { continue; }
                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (mc.Container.Inventory == null) { continue; }
                    if (IsAnyRefillStation(mc.Item) || mc.Item.HasTag(DontTakeTag)) { continue; }
                    if (skipSuitLockers && IsDivingSuitLocker(mc.Item)) { continue; }
                    if (!XeDebugMode.Enabled && actor != null && !mc.Container.HasRequiredItems(actor, addMessage: false)) { continue; }
                    if (IsContainerSelectedByAnyCharacter(mc.Item)) { continue; }

                    byContainerId[containerId] = new SortableContainerEntry(mc, config: null, busId: 0, priority: 0);
                }
            }

            var result = new List<SortableContainerEntry>(byContainerId.Values);
            result.Sort(static (a, b) => a.Mounted.ContainerId.CompareTo(b.Mounted.ContainerId));
            return result;
        }

        public XeCommandResult ExecuteSortContainers(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            var containers = CollectSortableStorageContainers(grid!.GridId, actor, skipSuitLockers: false);
            if (containers.Count <= 1)
            {
                return XeCommandResult.Ok(0, "xe.msg.alreadysorted");
            }

            const int maxSortMoves = 256;
            int moved = 0;

            EnterMountsScope();
            try
            {
                for (int s = 0; s < containers.Count && moved < maxSortMoves; s++)
                {
                    var src = containers[s];
                    var srcInv = src.Mounted.Container.Inventory;
                    if (srcInv == null || srcInv.IsEmpty()) { continue; }

                    var items = SnapshotInventoryItems(srcInv);
                    for (int i = 0; i < items.Count && moved < maxSortMoves; i++)
                    {
                        var item = items[i];
                        if (item.Removed || item.HasTag(DontTakeTag)) { continue; }

                        int currentTier = ComputeContainerPreferenceTier(src.Config, src.Mounted.Container, item);
                        int currentPriority = src.Priority;

                        var destCandidates = new List<(int Tier, int Priority, ushort ContainerId, MountedContainer DestMc)>();
                        for (int d = 0; d < containers.Count; d++)
                        {
                            var dst = containers[d];
                            if (dst.Mounted.ContainerId == src.Mounted.ContainerId) { continue; }
                            if (dst.Config != null && !CabinetMatchesItem(dst.Config, item)) { continue; }
                            if (!dst.Mounted.Container.CanBeContained(item)) { continue; }

                            int destTier = ComputeContainerPreferenceTier(dst.Config, dst.Mounted.Container, item);
                            int destPriority = dst.Priority;
                            bool strictlyBetter = destTier > currentTier ||
                                                  (destTier == currentTier && destPriority > currentPriority);
                            if (strictlyBetter)
                            {
                                destCandidates.Add((destTier, destPriority, dst.Mounted.ContainerId, dst.Mounted));
                            }
                        }

                        if (destCandidates.Count == 0) { continue; }

                        destCandidates.Sort(static (a, b) =>
                        {
                            int tierCmp = b.Tier.CompareTo(a.Tier);
                            if (tierCmp != 0) { return tierCmp; }
                            int prioCmp = b.Priority.CompareTo(a.Priority);
                            if (prioCmp != 0) { return prioCmp; }
                            return a.ContainerId.CompareTo(b.ContainerId);
                        });

                        for (int k = 0; k < destCandidates.Count; k++)
                        {
                            var destInv = destCandidates[k].DestMc.Container.Inventory;
                            if (destInv == null || ReferenceEquals(destInv, srcInv)) { continue; }

                            if (destInv.TryPutItem(item, actor, allowedSlots: null, createNetworkEvent: true))
                            {
                                SyncSourceInventoryInMp(srcInv, destInv);
                                moved++;
                                break;
                            }
                        }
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
                return XeCommandResult.Ok(moved, "xe.msg.sorted");
            }

            return XeCommandResult.Ok(0, "xe.msg.alreadysorted");
        }

        public XeCommandResult ExecuteImportCabinetsToDrives(Character? actor, ushort terminalId)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            var driveIds = _gridDrives(grid!.GridId);
            var writableDrives = new List<(ushort DriveId, XeDriveComponent Drive, List<ushort> CellIds)>();
            if (driveIds != null)
            {
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds) || cellIds.Count == 0) { continue; }
                    writableDrives.Add((driveId, drive, cellIds));
                }
            }

            if (writableDrives.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.NoMatchingBus, "xe.msg.nodrives");
            }

            var containers = CollectSortableStorageContainers(grid.GridId, actor, skipSuitLockers: true);
            if (containers.Count == 0)
            {
                return XeCommandResult.Ok(0, "xe.msg.nothingtoimport");
            }

            const int maxImportItems = 512;
            int moved = 0;
            bool sawFull = false;

            EnterMountsScope();
            try
            {
                for (int s = 0; s < containers.Count && moved < maxImportItems; s++)
                {
                    var src = containers[s];
                    var srcInv = src.Mounted.Container.Inventory;
                    if (srcInv == null || srcInv.IsEmpty()) { continue; }

                    var items = SnapshotInventoryItems(srcInv);
                    for (int i = 0; i < items.Count && moved < maxImportItems; i++)
                    {
                        var item = items[i];
                        if (item.Removed || item.IsInRemoveQueue || item.HasTag(DontTakeTag) || item.OrderedToBeIgnored || item.HasTag(Tags.IgnoredByAI) || _pendingVirtualRemoveIds.Contains(item.ID))
                        {
                            continue;
                        }
                        if (!CanStoreInAnyVirtualCell(item, out bool requiresVault, out int vaultSubCount)) { continue; }

                        var key = requiresVault
                            ? XeItemVariantHelper.BuildItemKey(item, out _)
                            : new XeItemKey(item.Prefab.Identifier, item.Quality);
                        var cellCandidates = new List<InsertBusSlotCandidate<InsertDestination>>();
                        bool sawMatchedDrive = CollectVirtualCellInsertCandidates(
                            writableDrives,
                            item,
                            key,
                            requiresVault,
                            vaultSubCount,
                            cellCandidates);

                        if (cellCandidates.Count == 0)
                        {
                            if (sawMatchedDrive) { sawFull = true; }
                            continue;
                        }

                        var ordered = SmartItemPicker.OrderInsertCandidates(cellCandidates);
                        for (int k = 0; k < ordered.Count; k++)
                        {
                            if (ordered[k].Container.VirtualCell is { } cellMc &&
                                TryInsertItemIntoVirtualCell(cellMc, item, key, requiresVault))
                            {
                                moved++;
                                break;
                            }
                        }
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
                return XeCommandResult.Ok(moved, sawFull ? "xe.msg.importedpartial" : "xe.msg.importedtodrives");
            }

            if (sawFull)
            {
                return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
            }

            return XeCommandResult.Ok(0, "xe.msg.nothingtoimport");
        }

        private static readonly Identifier CrateTag = new("crate");
        private static readonly Identifier CargoContainerTag = new("cargocontainer");

        public static bool IsSafeAutoUnpackCrateFlags(
            bool hasCrateOrCargoTag,
            bool hasDontTakeTag,
            bool isConditionStorage,
            bool isProtectedMissionItem,
            bool isHiddenSynthetic,
            bool isIgnoredByAi)
        {
            return hasCrateOrCargoTag &&
                   !hasDontTakeTag &&
                   !isConditionStorage &&
                   !isProtectedMissionItem &&
                   !isHiddenSynthetic &&
                   !isIgnoredByAi;
        }

        public static bool IsSafeAutoUnpackCrate(Item? item)
        {
            if (item == null || item.Removed || item.IsInRemoveQueue) { return false; }
            return IsSafeAutoUnpackCrateFlags(
                hasCrateOrCargoTag: item.HasTag(CrateTag) || item.HasTag(CargoContainerTag),
                hasDontTakeTag: item.HasTag(DontTakeTag),
                isConditionStorage: XeVaultSerializer.IsExternalVirtualStorageItem(item),
                isProtectedMissionItem: XeMissionBridge.IsProtectedMissionItem(item),
                isHiddenSynthetic: XeItemVariantHelper.IsHiddenSyntheticContainer(item),
                isIgnoredByAi: item.OrderedToBeIgnored || item.HasTag(Tags.IgnoredByAI));
        }

        public XeCommandResult ExecuteUnpackContainers(Character? actor, ushort terminalId, IReadOnlyList<ushort> containerItemIds)
        {
            EnsureNetworkBound();
            if (!ValidateTerminalInteraction(actor, terminalId, out _, out var grid, out var fail))
            {
                return fail;
            }

            if (containerItemIds == null || containerItemIds.Count == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            int limit = Math.Min(containerItemIds.Count, 32);
            var seen = new HashSet<ushort>(limit);
            int moved = 0;
            bool sawNonEmpty = false;
            XeResultCode lastFail = XeResultCode.ItemNotFound;

            EnterMountsScope();
            try
            {
                for (int i = 0; i < limit; i++)
                {
                    ushort containerItemId = containerItemIds[i];
                    if (containerItemId == 0 || containerItemId == terminalId || !seen.Add(containerItemId))
                    {
                        continue;
                    }

                    if (Entity.FindEntityByID(containerItemId) is not Item containerItem || containerItem.Removed || containerItem.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(containerItem.ID))
                    {
                        continue;
                    }

                    if (!IsActorAllowedToDepositItem(actor!, containerItem))
                    {
                        lastFail = XeResultCode.Unauthorized;
                        continue;
                    }

                    if (containerItem.OwnInventory is not { } own || own.IsEmpty() ||
                        XeItemVariantHelper.IsHiddenSyntheticContainer(containerItem))
                    {
                        continue;
                    }

                    sawNonEmpty = true;
                    var childItems = SnapshotInventoryItems(own);
                    for (int c = 0; c < childItems.Count; c++)
                    {
                        var child = childItems[c];
                        if (child.Removed || child.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(child.ID) || child.HasTag(DontTakeTag)) { continue; }

                        // Safe 2-level unpack for nested cargo crates (e.g. unitloaddevice -> metalcrate -> supplies).
                        if (IsSafeAutoUnpackCrate(child) && child.OwnInventory is { } nestedOwn && !nestedOwn.IsEmpty())
                        {
                            var nestedItems = SnapshotInventoryItems(nestedOwn);
                            for (int n = 0; n < nestedItems.Count; n++)
                            {
                                var inner = nestedItems[n];
                                if (inner.Removed || inner.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(inner.ID) || inner.HasTag(DontTakeTag)) { continue; }
                                if (TryInsertItemIntoGrid(grid!.GridId, inner, actor, excludeContainerId: terminalId, out var innerCode))
                                {
                                    moved++;
                                }
                                else
                                {
                                    lastFail = innerCode;
                                }
                            }
                            continue;
                        }

                        if (TryInsertItemIntoGrid(grid!.GridId, child, actor, excludeContainerId: terminalId, out var code))
                        {
                            moved++;
                        }
                        else
                        {
                            lastFail = code;
                        }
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
                return XeCommandResult.Ok(moved, "xe.msg.unpacked");
            }

            if (!sawNonEmpty)
            {
                return XeCommandResult.Ok(0, "xe.msg.nothingtounpack");
            }

            return FailFromCode(lastFail);
        }

        public XeCommandResult ExecutePullFabricatorIngredients(Character? actor, ushort fabricatorItemId, uint recipeHash, int cycles)
        {
            EnsureNetworkBound();
            if (!ValidateActorBase(actor, out var fail))
            {
                return fail;
            }

            if (recipeHash == 0 ||
                Entity.FindEntityByID(fabricatorItemId) is not Item fabItem ||
                fabItem.Removed ||
                fabItem.GetComponent<Fabricator>() is not { } fab ||
                fab.InputContainer?.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (!ValidateActorReachAndTeam(actor!, fabItem, out fail))
            {
                return fail;
            }

            var grid = ResolveOnlineGridForFabricator(fabItem);
            if (grid == null)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }

            if (!VanillaFabricatorAdapter.TryGetRecipe(fab, recipeHash, out var recipe) ||
                recipe == null ||
                recipe.RequiredItems.Length == 0)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var inputInv = fab.InputContainer.Inventory;
            int targetCycles = Math.Clamp(cycles, 1, 20);
            var pullRequests = BuildMissingFabricatorPullRequests(recipe, inputInv, targetCycles, out int totalMissing);
            if (totalMissing == 0)
            {
                return XeCommandResult.Ok(0, "xe.msg.fabready");
            }

            bool pulled = TryPullItemsForMachine(
                grid.GridId,
                pullRequests,
                inputInv,
                out int immediateMoved,
                out int pendingVirtualSpawns);

            if (!pulled && targetCycles > 1)
            {
                var oneCycleRequests = BuildMissingFabricatorPullRequests(recipe, inputInv, 1, out int oneMissing);
                if (oneMissing == 0)
                {
                    return XeCommandResult.Ok(0, "xe.msg.fabready");
                }

                pulled = TryPullItemsForMachine(
                    grid.GridId,
                    oneCycleRequests,
                    inputInv,
                    out immediateMoved,
                    out pendingVirtualSpawns);
            }

            if (pulled && immediateMoved + pendingVirtualSpawns > 0)
            {
                FlushDirtyContainers();
                return XeCommandResult.Ok(immediateMoved + pendingVirtualSpawns, "xe.msg.fabpulled");
            }

            return XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.msg.fabmissing");
        }

        private XeGridSnapshot? ResolveOnlineGridForFabricator(Item fabItem)
        {
            if (_boundNetwork == null || fabItem == null || fabItem.Removed) { return null; }

            var direct = _boundNetwork.GetGridForEntity(fabItem.ID);
            if (direct != null && direct.IsOnline)
            {
                return direct;
            }

            var grids = _boundNetwork.GetAllGrids();
            var fabSub = fabItem.Submarine;
            for (int i = 0; i < grids.Count; i++)
            {
                var g = grids[i];
                if (!g.IsOnline) { continue; }
                for (int f = 0; f < g.OnlineFabricatorIds.Count; f++)
                {
                    if (g.OnlineFabricatorIds[f] == fabItem.ID)
                    {
                        return g;
                    }
                }
            }

            if (fabSub == null) { return null; }

            for (int i = 0; i < grids.Count; i++)
            {
                var g = grids[i];
                if (!g.IsOnline) { continue; }
                if (g.ControllerId != 0 &&
                    Entity.FindEntityByID(g.ControllerId) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    fabSub.IsEntityFoundOnThisSub(ctrlItem, includingConnectedSubs: true))
                {
                    return g;
                }
            }

            return null;
        }

        private static List<XeMachinePullRequest> BuildMissingFabricatorPullRequests(
            FabricationRecipe recipe,
            Inventory inputInv,
            int cycles,
            out int totalMissing)
        {
            totalMissing = 0;
            var requests = new List<XeMachinePullRequest>(recipe.RequiredItems.Length);
            var consumedItemIds = new HashSet<ushort>();

            for (int i = 0; i < recipe.RequiredItems.Length; i++)
            {
                var req = recipe.RequiredItems[i];
                var accepted = new List<Identifier>();
                foreach (var p in req.ItemPrefabs)
                {
                    if (p != null && !p.Identifier.IsEmpty)
                    {
                        accepted.Add(p.Identifier);
                    }
                }
                if (accepted.Count == 0 && !req.DefaultItem.IsEmpty)
                {
                    accepted.Add(req.DefaultItem);
                }
                if (accepted.Count == 0 || req.Amount <= 0) { continue; }

                int needed = req.Amount * cycles;
                int existingCount = 0;
                bool checkCond = req.MinCondition > 0f || req.MaxCondition < 1f;
                float minPct = Math.Clamp(req.MinCondition * 100f, 0f, 100f);
                float maxPct = Math.Clamp(req.MaxCondition * 100f, 0f, 100f);

                foreach (var it in inputInv.AllItems)
                {
                    if (it == null || it.Removed || consumedItemIds.Contains(it.ID)) { continue; }
                    bool idMatch = false;
                    for (int a = 0; a < accepted.Count; a++)
                    {
                        if (it.Prefab.Identifier == accepted[a])
                        {
                            idMatch = true;
                            break;
                        }
                    }
                    if (!idMatch) { continue; }

                    if (checkCond)
                    {
                        float condPct = it.MaxCondition <= 0f ? 100f : it.ConditionPercentage;
                        if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct) { continue; }
                    }

                    consumedItemIds.Add(it.ID);
                    existingCount++;
                    if (existingCount >= needed) { break; }
                }

                int missing = Math.Max(0, needed - existingCount);
                if (missing > 0)
                {
                    totalMissing += missing;
                    requests.Add(new XeMachinePullRequest
                    {
                        AcceptedIdentifiers = accepted,
                        Amount = missing,
                        MinCondition = req.MinCondition,
                        MaxCondition = req.MaxCondition,
                        ExactQuality = null
                    });
                }
            }

            return requests;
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

        public XeCommandResult ExecuteUpdateDriveConfig(Character? actor, ushort driveId, XeDriveConfig config)
        {
            EnsureNetworkBound();
            if (config == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var driveItem = Entity.FindEntityByID(driveId) as Item;
            var drive = driveItem?.GetComponent<XeDriveComponent>();
            if (driveItem == null || driveItem.Removed || drive == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null)
            {
                if (!ValidateActorBase(actor, out var fail))
                {
                    return fail;
                }
                if (!ValidateActorReachAndTeam(actor, driveItem, out fail) &&
                    !CanActorAccessDriveViaTerminal(actor, driveId))
                {
                    return fail;
                }

                var driveGrid = _boundNetwork?.GetGridForEntity(driveId);
                if (driveGrid != null && !_boundNetwork!.HasAdminPermission(actor, driveGrid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            drive.ApplyConfig(config);
            ReconcileMountsSafe();
            FlushDirtyContainers();
            _interestTracker.MarkAllViewersNeedSnapshot();

            return XeCommandResult.Ok(0, "xe.msg.driveupdated");
        }

        public XeCommandResult ExecuteUpdateBusConfig(Character? actor, ushort busId, XeBusConfig config)
        {
            EnsureNetworkBound();
            if (config == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out _, out var fail))
            {
                return fail;
            }

            if (actor != null && _boundNetwork?.GetGridForEntity(hostCtrl!.Item.ID) is { } hostGrid && !_boundNetwork.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            hostCtrl!.SetCabinetConfig(busId, config);

            // AccessMode / Role changes can affect which containers are visible in terminal accounting.
            ReconcileMountsSafe();
            FlushDirtyContainers();

            OnBusConfigSynced?.Invoke(busId, hostCtrl.GetCabinetConfig(busId), new[] { busId });

            return XeCommandResult.Ok(0, "xe.msg.busupdated");
        }

        public XeCommandResult ExecuteAutoZoneBus(Character? actor, ushort busId)
        {
            EnsureNetworkBound();
            if (!ValidateCabinetRuleInteraction(actor, busId, out var hostCtrl, out var cabinetItem, out var fail))
            {
                return fail;
            }

            if (actor != null && _boundNetwork?.GetGridForEntity(hostCtrl!.Item.ID) is { } hostGrid && !_boundNetwork.HasAdminPermission(actor, hostGrid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }

            var container = cabinetItem?.GetComponent<ItemContainer>();
            if (container == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            string computed = AutoZoningService.ComputeAllowTags(new[] { container });
            var updatedCfg = hostCtrl!.GetCabinetConfig(busId);
            if (!string.IsNullOrEmpty(computed))
            {
                updatedCfg.AllowTags = computed;
                hostCtrl.SetCabinetConfig(busId, updatedCfg);
            }

            OnBusConfigSynced?.Invoke(busId, hostCtrl.GetCabinetConfig(busId), new[] { busId });
            return XeCommandResult.Ok(0, "xe.msg.autozoned");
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
            _pendingActorSpawns.Clear();
            _inTransferOp = false;
            _dirtyDrainBuffer.Clear();
            _queuedOperations.Clear();
            _cachedBufferInCabinets.Clear();
            _cachedPickupOutCabinets.Clear();
            _dirtyPayloadCells.Clear();
            _payloadFlushBuffer.Clear();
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
                                  cfg.EvictEmptyItems))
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
                        HasPoweredHost = container.Item.GetComponent<Powered>() != null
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
                    if (meta.Accounted)
                    {
                        UpdateAccountingForCell(mc);
                    }
                }
            }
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
                BumpGridInventoryVersion(mc.GridId);
            }
            _mountedCells.Remove(cellId);
            _pendingUnmountCellIds.Remove(cellId);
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

        private void FlushDirtyContainers()
        {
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

            if (XeConditionStorageBridge.TryInspect(mc.Item, out var selfIo))
            {
                hasIo = true;
                if (selfIo.CurrentItemCount > 0 && selfIo.ItemPrefab != null)
                {
                    items.Add(new ItemSnapshot(
                        selfIo.Key,
                        selfIo.ConditionPercentage,
                        Math.Max(1, selfIo.ItemPrefab.MaxStackSize),
                        count: selfIo.CurrentItemCount));
                }
            }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                bool slotOccupied = false;
                foreach (var it in inv.GetItemsAt(slot))
                {
                    if (it == null || it.Removed) { continue; }
                    slotOccupied = true;

                    if (XeConditionStorageBridge.TryInspect(it, out var nestedIo))
                    {
                        hasIo = true;
                        if (it.OwnInventory is { } ioInv &&
                            nestedIo.SlotIndex >= 0 &&
                            nestedIo.SlotIndex < ioInv.Capacity)
                        {
                            foreach (var inner in ioInv.GetItemsAt(nestedIo.SlotIndex))
                            {
                                if (inner == null || inner.Removed) { continue; }
                                int innerMaxStack = Math.Min(inner.Prefab.GetMaxStackSize(ioInv), nestedIo.MaxItemCount);
                                items.Add(new ItemSnapshot(
                                    new XeItemKey(inner.Prefab.Identifier, inner.Quality),
                                    GetSafeConditionPercentage(inner),
                                    Math.Max(1, innerMaxStack)));
                            }
                        }

                        if (nestedIo.CurrentItemCount > 0 && nestedIo.ItemPrefab != null)
                        {
                            items.Add(new ItemSnapshot(
                                nestedIo.Key,
                                nestedIo.ConditionPercentage,
                                Math.Max(1, nestedIo.ItemPrefab.MaxStackSize),
                                count: nestedIo.CurrentItemCount));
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

        private void ProcessBufferInTick()
        {
            if (_cachedBufferInCabinets.Count == 0) { return; }

            var bufferCabinets = new List<(int Priority, ushort CabinetId, ushort GridId, XeBusConfig Config)>(_cachedBufferInCabinets.Count);
            for (int i = 0; i < _cachedBufferInCabinets.Count; i++)
            {
                var (gridId, cabinetId) = _cachedBufferInCabinets[i];
                if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                    cfg.Role != XeBusRole.BufferIn ||
                    cfg.AccessMode == XeAccessMode.WriteOnly)
                {
                    continue;
                }
                bufferCabinets.Add((cfg.Priority, cabinetId, gridId, cfg));
            }

            if (bufferCabinets.Count == 0) { return; }

            bufferCabinets.Sort(static (a, b) =>
            {
                int prioCmp = b.Priority.CompareTo(a.Priority);
                return prioCmp != 0 ? prioCmp : a.CabinetId.CompareTo(b.CabinetId);
            });

            int stacksMoved = 0;
            EnterMountsScope();
            try
            {
                for (int b = 0; b < bufferCabinets.Count && stacksMoved < MaxBufferInStacksPerTick; b++)
                {
                    var (_, containerId, gridId, cfg) = bufferCabinets[b];
                    if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                    if (IsContainerSelectedByAnyCharacter(mc.Item)) { continue; }

                    var inv = mc.Container.Inventory;
                    if (inv == null || inv.IsEmpty()) { continue; }

                    for (int slot = 0; slot < inv.Capacity && stacksMoved < MaxBufferInStacksPerTick; slot++)
                    {
                        if (inv.IsSlotEmpty(slot)) { continue; }

                        var stackItems = new List<Item>();
                        foreach (var it in inv.GetItemsAt(slot))
                        {
                            if (it != null && !it.Removed && !it.IsInRemoveQueue && !it.OrderedToBeIgnored && !it.HasTag(Tags.IgnoredByAI) && !XeVaultSerializer.IsExternalVirtualStorageItem(it) && CabinetMatchesItem(cfg, it))
                            {
                                stackItems.Add(it);
                            }
                        }

                        if (stackItems.Count == 0) { continue; }

                        bool movedAnyFromStack = false;
                        for (int i = 0; i < stackItems.Count; i++)
                        {
                            var it = stackItems[i];
                            if (it.Removed) { continue; }

                            // If a BufferIn container holds a non-empty cargo crate (e.g. unitloaddevice -> metalcrate),
                            // unpack the crate contents directly into the network instead of storing the whole crate into L2 Vault.
                            if (IsSafeAutoUnpackCrate(it) && it.OwnInventory is { } crateInv && !crateInv.IsEmpty())
                            {
                                var crateChildren = SnapshotInventoryItems(crateInv);
                                for (int c = 0; c < crateChildren.Count; c++)
                                {
                                    var child = crateChildren[c];
                                    if (child.Removed || child.IsInRemoveQueue || child.OrderedToBeIgnored || child.HasTag(Tags.IgnoredByAI) || child.HasTag(DontTakeTag) || XeVaultSerializer.IsExternalVirtualStorageItem(child))
                                    {
                                        continue;
                                    }
                                    if (TryInsertItemIntoGrid(gridId, child, actor: null, excludeContainerId: containerId, out _))
                                    {
                                        movedAnyFromStack = true;
                                        stacksMoved++;
                                        if (stacksMoved >= MaxBufferInStacksPerTick) { break; }
                                    }
                                }
                                // Keep the crate itself in BufferIn while it still has items; once empty, leave it to avoid Vault bloat.
                                continue;
                            }

                            if (TryInsertItemIntoGrid(gridId, it, actor: null, excludeContainerId: containerId, out _))
                            {
                                movedAnyFromStack = true;
                            }
                        }

                        if (movedAnyFromStack && stacksMoved < MaxBufferInStacksPerTick)
                        {
                            stacksMoved++;
                        }
                    }
                }
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private void ProcessPickupOutTick()
        {
            if (_cachedPickupOutCabinets.Count == 0) { return; }

            var pickupCabinets = new List<(int Priority, ushort CabinetId, ushort GridId, XeBusConfig Config)>(_cachedPickupOutCabinets.Count);
            for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
            {
                var (gridId, cabinetId) = _cachedPickupOutCabinets[i];
                if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                    cfg.Role != XeBusRole.PickupOut ||
                    cfg.AccessMode == XeAccessMode.ReadOnly)
                {
                    continue;
                }
                bool hasAllow = !string.IsNullOrWhiteSpace(cfg.AllowTags);
                bool hasQuota = !string.IsNullOrWhiteSpace(cfg.StockQuota);
                if (!hasAllow && !hasQuota && !cfg.EvictEmptyItems) { continue; }
                pickupCabinets.Add((cfg.Priority, cabinetId, gridId, cfg));
            }

            if (pickupCabinets.Count == 0) { return; }

            pickupCabinets.Sort(static (a, b) =>
            {
                int prioCmp = b.Priority.CompareTo(a.Priority);
                return prioCmp != 0 ? prioCmp : a.CabinetId.CompareTo(b.CabinetId);
            });

            int moved = 0;
            var dirtyCells = new HashSet<MountedCell>();
            var destSlotTrackers = new Dictionary<ushort, (int FreeSlots, Dictionary<(Identifier Id, int Quality, int Cond10), int> StackSpace)>();

            EnterMountsScope();
            try
            {
                for (int b = 0; b < pickupCabinets.Count && moved < MaxPickupOutMovesPerTick; b++)
                {
                    var (_, destId, gridId, cfg) = pickupCabinets[b];
                    int curGridVer = GetGridInventoryVersion(gridId);
                    if (_pickupOutBackoff.TryGetValue(destId, out var backoff) &&
                        backoff.GridVersion == curGridVer &&
                        Timing.TotalTime < backoff.RetryAfter)
                    {
                        continue;
                    }

                    int busMovesBefore = moved;
                    if (_mountedContainers.TryGetValue(destId, out var destMc) &&
                        !destMc.Item.Removed &&
                        !IsContainerSelectedByAnyCharacter(destMc.Item) &&
                        destMc.Container.Inventory is { } destInv &&
                        (XeDebugMode.Enabled || destMc.Container.HasRequiredItems(null, addMessage: false)))
                    {
                        // Pass 1: evict 0% empty depletable items back to main storage before restocking
                        if (cfg.EvictEmptyItems && !destInv.IsEmpty())
                        {
                            var toEvict = new List<Item>();
                            foreach (var it in destInv.AllItems)
                            {
                                if (IsEmptyDepletableItem(it))
                                {
                                    toEvict.Add(it);
                                    if (toEvict.Count >= MaxPickupOutMovesPerTick - moved) { break; }
                                }
                            }
                            for (int e = 0; e < toEvict.Count && moved < MaxPickupOutMovesPerTick; e++)
                            {
                                if (TryInsertItemIntoGrid(gridId, toEvict[e], actor: null, excludeContainerId: destId, out _))
                                {
                                    moved++;
                                }
                            }
                        }

                        var parsedQuota = XeTagFilter.ParseStockQuota(cfg.StockQuota);
                        bool hasAllow = !string.IsNullOrWhiteSpace(cfg.AllowTags);
                        bool hasQuota = parsedQuota.Length > 0;

                        if (moved < MaxPickupOutMovesPerTick &&
                            !destInv.IsFull(takeStacksIntoAccount: true) &&
                            (hasAllow || hasQuota))
                        {
                            Dictionary<Identifier, int>? quotaDeficit = null;
                            if (hasQuota)
                            {
                                quotaDeficit = new Dictionary<Identifier, int>(parsedQuota.Length);
                                AccumulatePickupOutQuotaDeficits(destInv, parsedQuota, quotaDeficit);
                            }

                            if (quotaDeficit == null || quotaDeficit.Count > 0)
                            {
                                bool requireUsable = cfg.EvictEmptyItems || hasQuota;
                                var sourceCandidates = CollectRestockCandidates(gridId, cfg, destMc.Container, destId, quotaDeficit, requireUsable);
                                if (sourceCandidates.Count > 0)
                                {
                                    if (!destSlotTrackers.TryGetValue(destId, out var slotTracker))
                                    {
                                        slotTracker = (CountEmptySlots(destInv), new Dictionary<(Identifier, int, int), int>());
                                    }

                                    var ordered = SmartItemPicker.PickForExtract(sourceCandidates, MaxPickupOutMovesPerTick - moved);
                                    for (int i = 0; i < ordered.Count && moved < MaxPickupOutMovesPerTick; i++)
                                    {
                                        var src = ordered[i];
                                        if (src.PhysicalItem is { } srcItem)
                                        {
                                            if (srcItem.Removed) { continue; }
                                            var id = srcItem.Prefab.Identifier;
                                            if (quotaDeficit != null && (!quotaDeficit.TryGetValue(id, out int rem) || rem <= 0)) { continue; }
                                            var srcInv = srcItem.ParentInventory;
                                            if (destInv.TryPutItem(srcItem, user: null, allowedSlots: null, createNetworkEvent: true))
                                            {
                                                SyncSourceInventoryInMp(srcInv, destInv);
                                                slotTracker.FreeSlots = CountEmptySlots(destInv);
                                                moved++;
                                                if (quotaDeficit != null && quotaDeficit.TryGetValue(id, out int prev))
                                                {
                                                    quotaDeficit[id] = prev - 1;
                                                }
                                            }
                                        }
                                        else if (src.VirtualCell is { } cellMc)
                                        {
                                            var id = src.VirtualKey.Identifier;
                                            if (quotaDeficit != null && (!quotaDeficit.TryGetValue(id, out int rem) || rem <= 0)) { continue; }
                                            if (Entity.Spawner == null ||
                                                !ItemPrefab.Prefabs.TryGet(id, out var prefab) ||
                                                prefab == null)
                                            {
                                                continue;
                                            }

                                            float actualPct = src.ConditionPercentage;
                                            int cond10 = XeVirtualCellStore.QuantizeCondition(actualPct);
                                            float? spawnCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;
                                            if (destInv.HowManyCanBePut(prefab, spawnCond) <= 0) { continue; }

                                            int freeSlots = slotTracker.FreeSlots;
                                            if (!TryReserveTargetSlot(destInv, prefab, src.VirtualKey.Quality, cond10, ref freeSlots, slotTracker.StackSpace))
                                            {
                                                continue;
                                            }
                                            slotTracker.FreeSlots = freeSlots;

                                            if (!cellMc.Cell.Store.TryExtractBucket(src.VirtualKey, actualPct))
                                            {
                                                continue;
                                            }

                                            dirtyCells.Add(cellMc);
                                            moved++;
                                            if (quotaDeficit != null && quotaDeficit.TryGetValue(id, out int prev))
                                            {
                                                quotaDeficit[id] = prev - 1;
                                            }

                                            int quality = src.VirtualKey.Quality;
                                            Entity.Spawner.AddItemToSpawnQueue(
                                                prefab,
                                                destInv,
                                                condition: spawnCond,
                                                quality: quality,
                                                onSpawned: spawned =>
                                                {
                                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                                    {
                                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                                    }
                                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, destInv.Owner?.Submarine, null);
                                                },
                                                spawnIfInventoryFull: false);
                                        }
                                    }

                                    destSlotTrackers[destId] = slotTracker;
                                }
                            }
                        }
                    }

                    if (moved > busMovesBefore)
                    {
                        _pickupOutBackoff.Remove(destId);
                    }
                    else if (moved < MaxPickupOutMovesPerTick)
                    {
                        _pickupOutBackoff[destId] = (curGridVer, Timing.TotalTime + 4.0);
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
        }

        public Dictionary<Identifier, int> GetPickupOutAutoCraftDeficits(ushort gridId)
        {
            var result = new Dictionary<Identifier, int>();
            if (gridId == 0 || _cachedPickupOutCabinets.Count == 0) { return result; }

            EnterMountsScope();
            try
            {
                for (int i = 0; i < _cachedPickupOutCabinets.Count; i++)
                {
                    var (cabGridId, cabinetId) = _cachedPickupOutCabinets[i];
                    if (cabGridId != gridId) { continue; }
                    if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.PickupOut ||
                        cfg.AccessMode == XeAccessMode.ReadOnly ||
                        !cfg.AutoCraftMissing)
                    {
                        continue;
                    }

                    var quotas = XeTagFilter.ParseStockQuota(cfg.StockQuota);
                    if (quotas.Length == 0) { continue; }

                    if (!_mountedContainers.TryGetValue(cabinetId, out var destMc) || destMc.Item.Removed) { continue; }
                    var destInv = destMc.Container.Inventory;
                    if (destInv == null) { continue; }
                    if (!XeDebugMode.Enabled && !destMc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
                    AccumulatePickupOutQuotaDeficits(destInv, quotas, result);
                }
            }
            finally
            {
                ExitMountsScope();
            }

            return result;
        }

        private static void AccumulatePickupOutQuotaDeficits(
            Inventory destInv,
            IReadOnlyList<(Identifier Identifier, int TargetCount)> quotas,
            Dictionary<Identifier, int> destination)
        {
            if (quotas.Count == 0) { return; }

            var currentUsable = new Dictionary<Identifier, int>();
            foreach (var it in destInv.AllItems)
            {
                if (it == null || it.Removed || IsEmptyDepletableItem(it)) { continue; }
                var id = it.Prefab.Identifier;
                currentUsable.TryGetValue(id, out int cur);
                currentUsable[id] = cur + 1;
            }

            for (int q = 0; q < quotas.Count; q++)
            {
                var (qId, qTarget) = quotas[q];
                int cur = currentUsable.TryGetValue(qId, out int c) ? c : 0;
                if (qTarget > cur)
                {
                    destination.TryGetValue(qId, out int existing);
                    destination[qId] = existing + (qTarget - cur);
                }
            }
        }

        private static bool IsEmptyDepletableItem(Item? item)
        {
            return item != null && !item.Removed && item.MaxCondition > 0f && item.ConditionPercentage <= 0.01f;
        }

        private List<ExtractCandidate<RestockSource>> CollectRestockCandidates(
            ushort gridId,
            XeBusConfig pickupConfig,
            ItemContainer destContainer,
            ushort destContainerId,
            IReadOnlyDictionary<Identifier, int>? quotaDeficit,
            bool requireUsable)
        {
            var candidates = new List<ExtractCandidate<RestockSource>>();
            if (_gridLinkedCabinets(gridId) is List<ushort> cabinetIds)
            {
                for (int c = 0; c < cabinetIds.Count; c++)
                {
                    ushort srcContId = cabinetIds[c];
                    if (srcContId == destContainerId) { continue; }
                    if (!ResolveCabinetHostAndConfig(srcContId, out _, out var srcCfg) ||
                        srcCfg.Role != XeBusRole.Storage ||
                        srcCfg.AccessMode == XeAccessMode.WriteOnly)
                    {
                        continue;
                    }

                    if (!_mountedContainers.TryGetValue(srcContId, out var srcMc) || srcMc.Item.Removed) { continue; }
                    if (!XeDebugMode.Enabled && !srcMc.Container.HasRequiredItems(null, addMessage: false)) { continue; }

                    var srcInv = srcMc.Container.Inventory;
                    if (srcInv == null || srcInv.IsEmpty()) { continue; }

                    for (int slot = 0; slot < srcInv.Capacity; slot++)
                    {
                        foreach (var item in srcInv.GetItemsAt(slot))
                        {
                            if (item == null || item.Removed) { continue; }
                            if (requireUsable && IsEmptyDepletableItem(item)) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(item.Prefab.Identifier, out int need) || need <= 0)
                                : !CabinetMatchesItem(pickupConfig, item))
                            {
                                continue;
                            }
                            if (!destContainer.CanBeContained(item)) { continue; }
                            if (destContainer.Inventory.FindAllowedSlot(item) < 0) { continue; }

                            candidates.Add(new ExtractCandidate<RestockSource>(
                                new RestockSource(item),
                                srcCfg.Priority,
                                srcContId,
                                srcContId,
                                slot,
                                item.ID,
                                GetSafeConditionPercentage(item)));
                        }
                    }
                }
            }

            if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContIds))
            {
                for (int c = 0; c < virtualContIds.Count; c++)
                {
                    ushort srcContId = virtualContIds[c];
                    if (srcContId == destContainerId) { continue; }
                    if (!_mountedContainers.TryGetValue(srcContId, out var srcMc) || srcMc.Item.Removed) { continue; }

                    var srcInv = srcMc.Container.Inventory;
                    if (srcInv == null || srcInv.IsEmpty()) { continue; }

                    for (int slot = 0; slot < srcInv.Capacity; slot++)
                    {
                        foreach (var item in srcInv.GetItemsAt(slot))
                        {
                            if (item == null || item.Removed) { continue; }
                            if (requireUsable && IsEmptyDepletableItem(item)) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(item.Prefab.Identifier, out int need) || need <= 0)
                                : !CabinetMatchesItem(pickupConfig, item))
                            {
                                continue;
                            }
                            if (!destContainer.CanBeContained(item)) { continue; }
                            if (destContainer.Inventory.FindAllowedSlot(item) < 0) { continue; }

                            candidates.Add(new ExtractCandidate<RestockSource>(
                                new RestockSource(item),
                                busPriority: 0,
                                busId: 0,
                                srcContId,
                                slot,
                                item.ID,
                                GetSafeConditionPercentage(item)));
                        }
                    }
                }
            }

            if (_gridDrives(gridId) is List<ushort> driveIds)
            {
                var cellKeys = new List<XeItemKey>();
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                    for (int c = 0; c < cellIds.Count; c++)
                    {
                        ushort cellId = cellIds[c];
                        if (!_mountedCells.TryGetValue(cellId, out var cellMc) || cellMc.Item.Removed) { continue; }

                        cellMc.Cell.Store.CollectAllKeys(cellKeys);
                        for (int k = 0; k < cellKeys.Count; k++)
                        {
                            var key = cellKeys[k];
                            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) || prefab == null) { continue; }
                            if (quotaDeficit != null
                                ? (!quotaDeficit.TryGetValue(key.Identifier, out int need) || need <= 0)
                                : !CabinetMatchesPrefab(pickupConfig, prefab))
                            {
                                continue;
                            }

                            var buckets = cellMc.Cell.Store.PeekExtractOrder(key);
                            for (int bk = 0; bk < buckets.Count; bk++)
                            {
                                var (condPct, bucketCount) = buckets[bk];
                                if (requireUsable && prefab.Health > 0f && condPct <= 0.01f) { continue; }
                                float? checkCond = prefab.Health > 0f ? prefab.Health * (condPct / 100f) : null;
                                int canPut = destContainer.Inventory.HowManyCanBePut(prefab, checkCond);
                                if (canPut <= 0) { continue; }

                                int toAdd = Math.Min(MaxPickupOutMovesPerTick, bucketCount);
                                for (int t = 0; t < toAdd; t++)
                                {
                                    candidates.Add(new ExtractCandidate<RestockSource>(
                                        new RestockSource(cellMc, key, condPct),
                                        drive.Priority,
                                        driveId,
                                        cellId,
                                        slotIndex: 0,
                                        itemId: cellId,
                                        conditionPercentage: condPct));
                                }
                            }
                        }
                    }
                }
            }

            return candidates;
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

                    if (XeConditionStorageBridge.TryInspect(mc.Item, out var selfIo) &&
                        XeConditionStorageBridge.CanAcceptDeposit(selfIo, item))
                    {
                        candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                            new InsertDestination(mc.Item, containerId),
                            cfg.Priority,
                            containerId,
                            containerId,
                            preferenceTier: 9));
                    }
                    else if (mc.HasConditionStorage)
                    {
                        var inv = mc.Container.Inventory;
                        for (int slot = 0; slot < inv.Capacity; slot++)
                        {
                            foreach (var nested in inv.GetItemsAt(slot))
                            {
                                if (XeConditionStorageBridge.TryInspect(nested, out var nestedIo) &&
                                    XeConditionStorageBridge.CanAcceptDeposit(nestedIo, item))
                                {
                                    candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                        new InsertDestination(nested!, containerId),
                                        cfg.Priority,
                                        containerId,
                                        containerId,
                                        preferenceTier: 9));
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

                    if (XeConditionStorageBridge.TryInspect(mc.Item, out var selfIo) &&
                        XeConditionStorageBridge.CanAcceptDeposit(selfIo, item))
                    {
                        candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                            new InsertDestination(mc.Item, containerId),
                            priority: 0,
                            busId: 0,
                            containerId,
                            preferenceTier: 9));
                    }
                    else if (mc.HasConditionStorage)
                    {
                        var inv = mc.Container.Inventory;
                        for (int slot = 0; slot < inv.Capacity; slot++)
                        {
                            foreach (var nested in inv.GetItemsAt(slot))
                            {
                                if (XeConditionStorageBridge.TryInspect(nested, out var nestedIo) &&
                                    XeConditionStorageBridge.CanAcceptDeposit(nestedIo, item))
                                {
                                    candidates.Add(new InsertBusSlotCandidate<InsertDestination>(
                                        new InsertDestination(nested!, containerId),
                                        priority: 0,
                                        busId: 0,
                                        containerId,
                                        preferenceTier: 9));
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
                else if (dest.IoBoxItem is { } ioBox)
                {
                    var sourceInv = item.ParentInventory;
                    if (XeConditionStorageBridge.TryInspect(ioBox, out var liveIo) &&
                        XeConditionStorageBridge.TryDepositItem(liveIo, item))
                    {
                        if (dest.ParentContainerId != 0)
                        {
                            _dirtyQueue.Enqueue(dest.ParentContainerId);
                        }
                        SyncSourceInventoryInMp(sourceInv, ioBox.OwnInventory);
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

        private void ProcessRefillStationsTick()
        {
            if (_boundNetwork == null) { return; }

            var grids = _boundNetwork.GetAllGrids();
            if (grids.Count == 0) { return; }

            int moved = 0;
            var dirtyCells = new HashSet<MountedCell>();
            EnterMountsScope();
            try
            {
                for (int g = 0; g < grids.Count && moved < MaxRefillStationMovesPerTick; g++)
                {
                    var grid = grids[g];
                    if (!grid.IsOnline) { continue; }

                    var oxygenStations = new List<MountedContainer>();
                    var batteryStations = new List<MountedContainer>();
                    var seenStations = new HashSet<ushort>();

                    void ConsiderStation(ushort containerId)
                    {
                        if (!seenStations.Add(containerId)) { return; }
                        if (!_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { return; }
                        if (mc.Container.Inventory == null) { return; }
                        if (IsContainerSelectedByAnyCharacter(mc.Item)) { return; }
                        if (!IsStationPowered(mc.Item)) { return; }

                        if (IsOxygenRefillStation(mc.Item))
                        {
                            oxygenStations.Add(mc);
                        }
                        else if (IsBatteryRechargeStation(mc.Item))
                        {
                            batteryStations.Add(mc);
                        }
                    }

                    if (_gridLinkedCabinets(grid.GridId) is List<ushort> linkedCabinets)
                    {
                        for (int c = 0; c < linkedCabinets.Count; c++)
                        {
                            ushort cabinetId = linkedCabinets[c];
                            if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                                cfg.Role != XeBusRole.Storage ||
                                cfg.AccessMode == XeAccessMode.ReadOnly)
                            {
                                continue;
                            }
                            ConsiderStation(cabinetId);
                        }
                    }

                    if (_debugVirtualContainersByGrid.TryGetValue(grid.GridId, out var virtualContIds))
                    {
                        for (int c = 0; c < virtualContIds.Count; c++)
                        {
                            ConsiderStation(virtualContIds[c]);
                        }
                    }

                    if (oxygenStations.Count > 0 && moved < MaxRefillStationMovesPerTick)
                    {
                        CycleRefillStations(grid.GridId, oxygenStations, RefillableOxygenTag, isOxygenStation: true, dirtyCells, ref moved);
                    }
                    if (batteryStations.Count > 0 && moved < MaxRefillStationMovesPerTick)
                    {
                        CycleRefillStations(grid.GridId, batteryStations, MobileBatteryTag, isOxygenStation: false, dirtyCells, ref moved);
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
        }

        private bool GetGridAutoRefillEnabled(ushort gridId)
        {
            var grid = _boundNetwork?.GetGridById(gridId);
            if (grid != null && grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                return ctrl.AutoRefillEmpty;
            }
            return true;
        }

        private float GetGridRefillCutoffPct(ushort gridId)
        {
            var grid = _boundNetwork?.GetGridById(gridId);
            int pct = 99;
            if (grid != null && grid.ControllerId != 0 &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl)
            {
                pct = ctrl.AutoRefillThresholdPct;
            }
            return Math.Max(0.5f, Math.Clamp(pct, 0, 99));
        }

        private void CycleRefillStations(
            ushort gridId,
            List<MountedContainer> stations,
            Identifier itemTag,
            bool isOxygenStation,
            HashSet<MountedCell> dirtyCells,
            ref int moved)
        {
            if (!GetGridAutoRefillEnabled(gridId)) { return; }
            float refillCutoffPct = GetGridRefillCutoffPct(gridId);
            var waiting = new List<(float CondPct, Item? PhysicalItem, MountedCell? CellMc, XeItemKey VirtualKey)>();
            var seenItemIds = new HashSet<ushort>();

            void CollectFromContainer(ushort contId)
            {
                if (!_mountedContainers.TryGetValue(contId, out var mc) || mc.Item.Removed) { return; }
                bool samePoweredStation = (isOxygenStation ? IsOxygenRefillStation(mc.Item) : IsBatteryRechargeStation(mc.Item))
                                          && IsStationPowered(mc.Item);
                if (samePoweredStation) { return; }
                if (IsContainerSelectedByAnyCharacter(mc.Item)) { return; }

                var inv = mc.Container.Inventory;
                if (inv == null || inv.IsEmpty()) { return; }

                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    foreach (var it in inv.GetItemsAt(slot))
                    {
                        if (it == null || it.Removed || it.MaxCondition <= 0f || it.ConditionPercentage >= refillCutoffPct) { continue; }
                        if (!it.HasTag(itemTag)) { continue; }
                        if (!seenItemIds.Add(it.ID)) { continue; }
                        waiting.Add((it.ConditionPercentage, it, null, default));
                    }
                }
            }

            if (_gridLinkedCabinets(gridId) is List<ushort> linkedCabinets)
            {
                for (int c = 0; c < linkedCabinets.Count; c++)
                {
                    ushort cabinetId = linkedCabinets[c];
                    if (!ResolveCabinetHostAndConfig(cabinetId, out _, out var cfg) ||
                        cfg.Role != XeBusRole.Storage ||
                        cfg.AccessMode == XeAccessMode.WriteOnly)
                    {
                        continue;
                    }
                    CollectFromContainer(cabinetId);
                }
            }

            if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContIds))
            {
                for (int c = 0; c < virtualContIds.Count; c++)
                {
                    CollectFromContainer(virtualContIds[c]);
                }
            }

            if (_gridDrives(gridId) is List<ushort> driveIds)
            {
                var cellKeys = new List<XeItemKey>();
                for (int d = 0; d < driveIds.Count; d++)
                {
                    ushort driveId = driveIds[d];
                    var drive = FindDriveComponent(driveId);
                    if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                    if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                    for (int c = 0; c < cellIds.Count; c++)
                    {
                        ushort cellId = cellIds[c];
                        if (!_mountedCells.TryGetValue(cellId, out var cellMc) || cellMc.Item.Removed) { continue; }

                        cellMc.Cell.Store.CollectAllKeys(cellKeys);
                        for (int k = 0; k < cellKeys.Count; k++)
                        {
                            var key = cellKeys[k];
                            if (!ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) || prefab == null || prefab.Health <= 0f) { continue; }
                            if (!prefab.Tags.Contains(itemTag)) { continue; }

                            var buckets = cellMc.Cell.Store.PeekExtractOrder(key);
                            for (int bk = 0; bk < buckets.Count; bk++)
                            {
                                var (condPct, bucketCount) = buckets[bk];
                                if (condPct >= refillCutoffPct) { continue; }
                                int take = Math.Min(bucketCount, MaxRefillStationMovesPerTick);
                                for (int t = 0; t < take; t++)
                                {
                                    waiting.Add((condPct, null, cellMc, key));
                                }
                            }
                        }
                    }
                }
            }

            if (waiting.Count == 0) { return; }

            waiting.Sort(static (a, b) => a.CondPct.CompareTo(b.CondPct));
            int waitIdx = 0;

            for (int s = 0; s < stations.Count && waitIdx < waiting.Count && moved < MaxRefillStationMovesPerTick; s++)
            {
                var stationMc = stations[s];
                var destInv = stationMc.Container.Inventory;
                if (destInv == null) { continue; }

                // Evict one already-full item if the station is full and waiting items need charging/refilling
                if (destInv.IsFull(takeStacksIntoAccount: true))
                {
                    Item? fullItem = null;
                    foreach (var it in destInv.AllItems)
                    {
                        if (it != null && !it.Removed && it.MaxCondition > 0f && it.ConditionPercentage >= 99.9f)
                        {
                            fullItem = it;
                            break;
                        }
                    }

                    if (fullItem != null &&
                        TryInsertItemIntoGrid(gridId, fullItem, actor: null, excludeContainerId: stationMc.ContainerId, out _, excludeRefillStations: true))
                    {
                        moved++;
                        if (moved >= MaxRefillStationMovesPerTick) { break; }
                    }
                }

                if (destInv.IsFull(takeStacksIntoAccount: true)) { continue; }

                while (waitIdx < waiting.Count && moved < MaxRefillStationMovesPerTick && !destInv.IsFull(takeStacksIntoAccount: true))
                {
                    var cand = waiting[waitIdx++];
                    if (cand.PhysicalItem is { } srcItem)
                    {
                        if (srcItem.Removed) { continue; }
                        if (!stationMc.Container.CanBeContained(srcItem)) { continue; }
                        if (destInv.FindAllowedSlot(srcItem) < 0) { continue; }

                        var srcInv = srcItem.ParentInventory;
                        if (destInv.TryPutItem(srcItem, user: null, allowedSlots: null, createNetworkEvent: true))
                        {
                            SyncSourceInventoryInMp(srcInv, destInv);
                            moved++;
                        }
                    }
                    else if (cand.CellMc is { } cellMc)
                    {
                        if (Entity.Spawner == null ||
                            !ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) ||
                            prefab == null)
                        {
                            continue;
                        }

                        float actualPct = cand.CondPct;
                        float? spawnCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;
                        if (destInv.HowManyCanBePut(prefab, spawnCond) <= 0) { continue; }
                        if (CountEmptySlots(destInv) <= 0) { continue; }
                        if (!cellMc.Cell.Store.TryExtractBucket(cand.VirtualKey, actualPct)) { continue; }

                        dirtyCells.Add(cellMc);
                        moved++;

                        int quality = cand.VirtualKey.Quality;
                        Entity.Spawner.AddItemToSpawnQueue(
                            prefab,
                            destInv,
                            condition: spawnCond,
                            quality: quality,
                            onSpawned: spawned =>
                            {
                                if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                {
                                    spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                }
                            },
                            spawnIfInventoryFull: false);
                    }
                }
            }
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
            foreach (var item in inv.AllItems)
            {
                if (item != null && !item.Removed &&
                    item.Prefab.Identifier == key.Identifier &&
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

        public Dictionary<Identifier, int> GetUsableItemCountsByIdentifier(ushort gridId)
        {
            var counts = new Dictionary<Identifier, int>();
            if (gridId == 0) { return counts; }

            var entries = _accounting.GetAggregatedEntries(gridId);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.UsableCount <= 0 || entry.Key.Identifier.IsEmpty) { continue; }
                counts.TryGetValue(entry.Key.Identifier, out int existing);
                counts[entry.Key.Identifier] = existing + entry.UsableCount;
            }
            return counts;
        }

        public Dictionary<Identifier, int> GetTotalItemCountsByIdentifier(ushort gridId)
        {
            var counts = new Dictionary<Identifier, int>();
            if (gridId == 0) { return counts; }

            var entries = _accounting.GetAggregatedEntries(gridId);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.TotalCount <= 0 || entry.Key.Identifier.IsEmpty) { continue; }
                counts.TryGetValue(entry.Key.Identifier, out int existing);
                counts[entry.Key.Identifier] = existing + entry.TotalCount;
            }
            return counts;
        }

        public int CountItemsMatchingCondition(ushort gridId, Identifier identifier, float minCondition, float maxCondition)
        {
            if (gridId == 0 || identifier.IsEmpty) { return 0; }

            float minPct = Math.Clamp(minCondition * 100f, 0f, 100f);
            float maxPct = Math.Clamp(maxCondition * 100f, 0f, 100f);

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                var grid = _boundNetwork?.GetGridById(gridId);
                if (grid == null || !grid.IsOnline)
                {
                    return 0;
                }

                int total = 0;
                var countedPhysicalIds = new HashSet<ushort>();
                var linkedCabinets = _gridLinkedCabinets(gridId);
                if (linkedCabinets != null)
                {
                    for (int c = 0; c < linkedCabinets.Count; c++)
                    {
                        ushort containerId = linkedCabinets[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role == XeBusRole.BufferIn ||
                            cfg.AccessMode == XeAccessMode.WriteOnly)
                        {
                            continue;
                        }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        total += CountMatchingPhysicalItemsInInventory(inv, identifier, minPct, maxPct, countedPhysicalIds);
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers))
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        ushort containerId = virtualContainers[c];
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        total += CountMatchingPhysicalItemsInInventory(inv, identifier, minPct, maxPct, countedPhysicalIds);
                    }
                }

                var gridDrives = _gridDrives(gridId);
                if (gridDrives != null)
                {
                    var acceptedIds = new[] { identifier };
                    var matchedCellKeys = new List<XeItemKey>();
                    for (int d = 0; d < gridDrives.Count; d++)
                    {
                        ushort driveId = gridDrives[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            ushort cellId = cellIds[c];
                            if (!_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                            mc.Cell.Store.CollectMatchingKeys(acceptedIds, exactQuality: null, matchedCellKeys);
                            for (int k = 0; k < matchedCellKeys.Count; k++)
                            {
                                var buckets = mc.Cell.Store.PeekExtractOrder(matchedCellKeys[k]);
                                for (int bk = 0; bk < buckets.Count; bk++)
                                {
                                    var (condPct, bucketCount) = buckets[bk];
                                    if (condPct + 0.05f >= minPct && condPct - 0.05f <= maxPct)
                                    {
                                        total += bucketCount;
                                    }
                                }
                            }
                        }
                    }
                }

                return total;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> CountItemsMatchingConditionsBatch(
            ushort gridId,
            IReadOnlyList<(Identifier Id, float MinCondition, float MaxCondition, int MinCondPermille, int MaxCondPermille)> queries,
            IReadOnlyDictionary<Identifier, int> totalStock)
        {
            var result = new Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int>();
            if (gridId == 0 || queries == null || queries.Count == 0 || totalStock == null || totalStock.Count == 0)
            {
                return result;
            }

            Dictionary<Identifier, List<(float MinPct, float MaxPct, (Identifier Id, int MinP, int MaxP) Key)>>? queriesById = null;
            List<Identifier>? activeIds = null;
            for (int i = 0; i < queries.Count; i++)
            {
                var q = queries[i];
                if (q.Id.IsEmpty || !totalStock.TryGetValue(q.Id, out int stockCount) || stockCount <= 0)
                {
                    continue;
                }

                queriesById ??= new Dictionary<Identifier, List<(float, float, (Identifier, int, int))>>();
                if (!queriesById.TryGetValue(q.Id, out var qList))
                {
                    qList = new List<(float, float, (Identifier, int, int))>(1);
                    queriesById[q.Id] = qList;
                    activeIds ??= new List<Identifier>();
                    activeIds.Add(q.Id);
                }

                float minPct = Math.Clamp(q.MinCondition * 100f, 0f, 100f);
                float maxPct = Math.Clamp(q.MaxCondition * 100f, 0f, 100f);
                qList.Add((minPct, maxPct, (q.Id, q.MinCondPermille, q.MaxCondPermille)));
            }

            if (queriesById == null || activeIds == null || activeIds.Count == 0)
            {
                return result;
            }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                var grid = _boundNetwork?.GetGridById(gridId);
                if (grid == null || !grid.IsOnline)
                {
                    return result;
                }

                static void AccumulateBucket(
                    Dictionary<Identifier, List<(float MinPct, float MaxPct, (Identifier Id, int MinP, int MaxP) Key)>> byId,
                    Identifier id,
                    float condPct,
                    int addCount,
                    Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> outTotals)
                {
                    if (addCount <= 0 || !byId.TryGetValue(id, out var list))
                    {
                        return;
                    }

                    for (int i = 0; i < list.Count; i++)
                    {
                        var (minPct, maxPct, key) = list[i];
                        if (condPct + 0.05f >= minPct && condPct - 0.05f <= maxPct)
                        {
                            outTotals[key] = outTotals.TryGetValue(key, out int prev) ? prev + addCount : addCount;
                        }
                    }
                }

                static void ScanInventory(
                    Inventory inv,
                    Dictionary<Identifier, List<(float MinPct, float MaxPct, (Identifier Id, int MinP, int MaxP) Key)>> byId,
                    HashSet<ushort> countedIds,
                    Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> outTotals)
                {
                    if (inv.Owner is Item ownerItem &&
                        XeConditionStorageBridge.TryInspect(ownerItem, out var selfIo) &&
                        selfIo.ItemPrefab != null &&
                        selfIo.CurrentItemCount > 0)
                    {
                        AccumulateBucket(byId, selfIo.ItemPrefab.Identifier, selfIo.ConditionPercentage, selfIo.CurrentItemCount, outTotals);
                    }

                    for (int slot = 0; slot < inv.Capacity; slot++)
                    {
                        foreach (var item in inv.GetItemsAt(slot))
                        {
                            if (item == null || item.Removed) { continue; }

                            if (XeConditionStorageBridge.TryInspect(item, out var nestedIo))
                            {
                                if (nestedIo.ItemPrefab != null && byId.ContainsKey(nestedIo.ItemPrefab.Identifier))
                                {
                                    if (nestedIo.CurrentItemCount > 0)
                                    {
                                        AccumulateBucket(byId, nestedIo.ItemPrefab.Identifier, nestedIo.ConditionPercentage, nestedIo.CurrentItemCount, outTotals);
                                    }

                                    if (item.OwnInventory is { } ioInv &&
                                        nestedIo.SlotIndex >= 0 &&
                                        nestedIo.SlotIndex < ioInv.Capacity)
                                    {
                                        foreach (var inner in ioInv.GetItemsAt(nestedIo.SlotIndex))
                                        {
                                            if (inner == null || inner.Removed || !byId.ContainsKey(inner.Prefab.Identifier)) { continue; }
                                            if (!IsSafeForMachineConsumption(inner)) { continue; }
                                            if (countedIds.Add(inner.ID))
                                            {
                                                AccumulateBucket(byId, inner.Prefab.Identifier, GetSafeConditionPercentage(inner), 1, outTotals);
                                            }
                                        }
                                    }
                                }
                                continue;
                            }

                            if (!byId.ContainsKey(item.Prefab.Identifier) || !IsSafeForMachineConsumption(item)) { continue; }
                            if (countedIds.Add(item.ID))
                            {
                                AccumulateBucket(byId, item.Prefab.Identifier, GetSafeConditionPercentage(item), 1, outTotals);
                            }
                        }
                    }
                }

                var countedPhysicalIds = new HashSet<ushort>();
                var linkedCabinets = _gridLinkedCabinets(gridId);
                if (linkedCabinets != null)
                {
                    for (int c = 0; c < linkedCabinets.Count; c++)
                    {
                        ushort containerId = linkedCabinets[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role == XeBusRole.BufferIn ||
                            cfg.AccessMode == XeAccessMode.WriteOnly)
                        {
                            continue;
                        }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        ScanInventory(inv, queriesById, countedPhysicalIds, result);
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers))
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        ushort containerId = virtualContainers[c];
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        ScanInventory(inv, queriesById, countedPhysicalIds, result);
                    }
                }

                var gridDrives = _gridDrives(gridId);
                if (gridDrives != null)
                {
                    var matchedCellKeys = new List<XeItemKey>();
                    for (int d = 0; d < gridDrives.Count; d++)
                    {
                        ushort driveId = gridDrives[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            ushort cellId = cellIds[c];
                            if (!_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }

                            mc.Cell.Store.CollectMatchingKeys(activeIds, exactQuality: null, matchedCellKeys);
                            for (int k = 0; k < matchedCellKeys.Count; k++)
                            {
                                var key = matchedCellKeys[k];
                                var buckets = mc.Cell.Store.PeekExtractOrder(key);
                                for (int bk = 0; bk < buckets.Count; bk++)
                                {
                                    var (condPct, bucketCount) = buckets[bk];
                                    AccumulateBucket(queriesById, key.Identifier, condPct, bucketCount, result);
                                }
                            }
                        }
                    }
                }

                return result;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        private static int CountMatchingPhysicalItemsInInventory(
            Inventory inv,
            Identifier identifier,
            float minPct,
            float maxPct,
            HashSet<ushort> countedPhysicalIds)
        {
            int count = 0;
            if (inv.Owner is Item ownerItem &&
                XeConditionStorageBridge.TryInspect(ownerItem, out var selfIo) &&
                selfIo.ItemPrefab != null &&
                selfIo.ItemPrefab.Identifier == identifier &&
                selfIo.CurrentItemCount > 0 &&
                selfIo.ConditionPercentage + 0.05f >= minPct &&
                selfIo.ConditionPercentage - 0.05f <= maxPct)
            {
                count += selfIo.CurrentItemCount;
            }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                foreach (var item in inv.GetItemsAt(slot))
                {
                    if (item == null || item.Removed) { continue; }

                    if (XeConditionStorageBridge.TryInspect(item, out var nestedIo))
                    {
                        if (nestedIo.ItemPrefab != null && nestedIo.ItemPrefab.Identifier == identifier)
                        {
                            if (nestedIo.CurrentItemCount > 0 &&
                                nestedIo.ConditionPercentage + 0.05f >= minPct &&
                                nestedIo.ConditionPercentage - 0.05f <= maxPct)
                            {
                                count += nestedIo.CurrentItemCount;
                            }

                            if (item.OwnInventory is { } ioInv &&
                                nestedIo.SlotIndex >= 0 &&
                                nestedIo.SlotIndex < ioInv.Capacity)
                            {
                                foreach (var inner in ioInv.GetItemsAt(nestedIo.SlotIndex))
                                {
                                    if (inner == null || inner.Removed || inner.Prefab.Identifier != identifier) { continue; }
                                    if (!IsSafeForMachineConsumption(inner)) { continue; }
                                    float innerPct = GetSafeConditionPercentage(inner);
                                    if (innerPct + 0.05f < minPct || innerPct - 0.05f > maxPct) { continue; }
                                    if (countedPhysicalIds.Add(inner.ID))
                                    {
                                        count++;
                                    }
                                }
                            }
                        }
                        continue;
                    }

                    if (item.Prefab.Identifier != identifier) { continue; }
                    if (!IsSafeForMachineConsumption(item)) { continue; }

                    float condPct = GetSafeConditionPercentage(item);
                    if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct) { continue; }
                    if (countedPhysicalIds.Add(item.ID))
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        public int GetSafeDeconstructableCount(ushort gridId, XeItemKey key)
        {
            if (gridId == 0 || key.Identifier.IsEmpty) { return 0; }
            if (IsKeyAiLocked(gridId, key)) { return 0; }

            int total = 0;
            foreach (var mc in _mountedContainers.Values)
            {
                if (mc.GridId != gridId || !mc.AccountedInTerminal || mc.Item.Removed) { continue; }
                var inv = mc.Container.Inventory;
                if (inv == null || inv.IsEmpty()) { continue; }
                foreach (var it in inv.AllItems)
                {
                    if (it == null || it.Removed) { continue; }
                    if (it.Prefab.Identifier == key.Identifier &&
                        it.Quality == key.Quality &&
                        IsSafeForMachineConsumption(it))
                    {
                        total++;
                    }
                }
            }

            foreach (var cellMc in _mountedCells.Values)
            {
                if (cellMc.GridId != gridId || !cellMc.AccountedInTerminal || cellMc.Item.Removed) { continue; }
                total += cellMc.Cell.Store.PeekL1AvailableCount(key);
            }

            return total;
        }

        public string? LastPullFailureReason { get; private set; }

        public bool TryPullItemsForMachine(
            ushort gridId,
            IReadOnlyList<XeMachinePullRequest> requests,
            Inventory targetInventory,
            out int immediateMoved,
            out int pendingVirtualSpawns,
            Func<bool>? isStillValid = null)
        {
            immediateMoved = 0;
            pendingVirtualSpawns = 0;
            LastPullFailureReason = null;

            if (gridId == 0 || requests == null || requests.Count == 0 || targetInventory == null)
            {
                LastPullFailureReason = $"invalid args (gridId={gridId}, reqCount={requests?.Count ?? -1}, targetInvNull={targetInventory == null})";
                return false;
            }

            if (_inTransferOp)
            {
                LastPullFailureReason = "re-entrant storage transfer blocked";
                return false;
            }

            EnsureNetworkBound();
            _inTransferOp = true;
            EnterMountsScope();
            try
            {
                var grid = _boundNetwork?.GetGridById(gridId);
                if (grid == null || !grid.IsOnline)
                {
                    LastPullFailureReason = $"grid #{gridId} offline/missing (status={grid?.Status.ToString() ?? "null"})";
                    return false;
                }

                var reservedPhysicalIds = new HashSet<ushort>();
                var reservedIoCounts = new Dictionary<ushort, int>();
                var reservedVirtualBuckets = new Dictionary<(ushort CellId, XeItemKey Key, int Cond10), int>();
                var queuedSpawnCounts = new Dictionary<(Identifier Id, int Quality), int>();
                int simulatedFreeSlots = CountEmptySlots(targetInventory);
                var simulatedStackSpace = new Dictionary<(Identifier Id, int Quality, int Cond10), int>();
                var chosenPicks = new List<(ExtractSource Source, XeItemKey VirtualKey)>();
                var consumedMissionIds = XeMissionBridge.HasActiveMineralMissions ? new HashSet<Identifier>() : null;
                var matchedCellKeys = new List<XeItemKey>();
                var linkedCabinets = _gridLinkedCabinets(gridId);
                var gridDrives = _gridDrives(gridId);
                _debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers);

                for (int r = 0; r < requests.Count; r++)
                {
                    var req = requests[r];
                    if (req == null || req.Amount <= 0 || req.AcceptedIdentifiers.Count == 0)
                    {
                        continue;
                    }

                    float minPct = Math.Clamp(req.MinCondition * 100f, 0f, 100f);
                    float maxPct = Math.Clamp(req.MaxCondition * 100f, 0f, 100f);
                    var candidates = new List<ExtractCandidate<(ExtractSource Source, XeItemKey VirtualKey)>>();
                    int scannedBusConts = 0;
                    int scannedVirtConts = 0;
                    int scannedCells = 0;
                    int diagMatchedId = 0;
                    int diagRejectedUnsafe = 0;
                    int diagRejectedCond = 0;
                    float diagSampleRejectedCond = -1f;

                    if (linkedCabinets != null)
                    {
                        for (int c = 0; c < linkedCabinets.Count; c++)
                        {
                            ushort containerId = linkedCabinets[c];
                            if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                                cfg.Role == XeBusRole.BufferIn ||
                                cfg.AccessMode == XeAccessMode.WriteOnly)
                            {
                                continue;
                            }
                            if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                            if (!XeDebugMode.Enabled && !mc.Container.HasRequiredItems(null, addMessage: false)) { continue; }
                            var inv = mc.Container.Inventory;
                            if (inv == null) { continue; }
                            scannedBusConts++;

                            CollectPhysicalMachinePullCandidates(
                                inv, containerId, containerId, cfg.Priority,
                                req, minPct, maxPct, reservedPhysicalIds, reservedIoCounts, candidates,
                                ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                        }
                    }

                    if (virtualContainers != null)
                    {
                        for (int c = 0; c < virtualContainers.Count; c++)
                        {
                            ushort containerId = virtualContainers[c];
                            if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                            var inv = mc.Container.Inventory;
                            if (inv == null) { continue; }
                            scannedVirtConts++;

                            CollectPhysicalMachinePullCandidates(
                                inv, containerId, busId: 0, busPriority: 0,
                                req, minPct, maxPct, reservedPhysicalIds, reservedIoCounts, candidates,
                                ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                        }
                    }

                    if (gridDrives != null)
                    {
                        for (int d = 0; d < gridDrives.Count; d++)
                        {
                            ushort driveId = gridDrives[d];
                            var drive = FindDriveComponent(driveId);
                            if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                            if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                            for (int c = 0; c < cellIds.Count; c++)
                            {
                                ushort cellId = cellIds[c];
                                if (_pendingUnmountCellIds.Contains(cellId) || !_mountedCells.TryGetValue(cellId, out var mc) || mc.Item.Removed) { continue; }
                                scannedCells++;

                                mc.Cell.Store.CollectMatchingKeys(req.AcceptedIdentifiers, req.ExactQuality, matchedCellKeys);
                                for (int k = 0; k < matchedCellKeys.Count; k++)
                                {
                                    var key = matchedCellKeys[k];
                                    if (IsKeyAiLocked(gridId, key)) { continue; }
                                    var buckets = mc.Cell.Store.PeekExtractOrder(key);
                                    int remainingNeed = req.Amount;
                                    for (int bk = 0; bk < buckets.Count && remainingNeed > 0; bk++)
                                    {
                                        var (condPct, bucketCount) = buckets[bk];
                                        diagMatchedId += bucketCount;
                                        if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct)
                                        {
                                            diagRejectedCond += bucketCount;
                                            if (diagSampleRejectedCond < 0f) { diagSampleRejectedCond = condPct; }
                                            continue;
                                        }

                                        int cond10 = XeVirtualCellStore.QuantizeCondition(condPct);
                                        var bucketKey = (cellId, key, cond10);
                                        reservedVirtualBuckets.TryGetValue(bucketKey, out int reserved);
                                        int available = Math.Max(0, bucketCount - reserved);
                                        int take = Math.Min(remainingNeed, available);
                                        for (int t = 0; t < take; t++)
                                        {
                                            candidates.Add(new ExtractCandidate<(ExtractSource, XeItemKey)>(
                                                (new ExtractSource(mc, condPct), key),
                                                drive.Priority,
                                                driveId,
                                                cellId,
                                                slotIndex: 0,
                                                itemId: cellId,
                                                conditionPercentage: condPct));
                                        }
                                        remainingNeed -= take;
                                    }
                                }
                            }
                        }
                    }

                    var ordered = SmartItemPicker.OrderExtractCandidates(candidates);
                    int pulledForReq = 0;
                    int diagRejectedCanBePut = 0;
                    int diagRejectedHowMany = 0;
                    int diagRejectedReserve = 0;
                    for (int i = 0; i < ordered.Count && pulledForReq < req.Amount; i++)
                    {
                        var cand = ordered[i].Item;
                        if (cand.Source.PhysicalItem is { } phys)
                        {
                            if (phys.Removed || phys.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(phys.ID) || reservedPhysicalIds.Contains(phys.ID)) { continue; }
                            if (IsKeyAiLocked(gridId, XeItemVariantHelper.BuildItemKey(phys, out _))) { continue; }
                            if (!targetInventory.CanBePut(phys))
                            {
                                diagRejectedCanBePut++;
                                continue;
                            }
                            int cond10 = XeVirtualCellStore.QuantizeCondition(GetSafeConditionPercentage(phys));
                            if (!TryReserveTargetSlot(targetInventory, phys.Prefab, phys.Quality, cond10, ref simulatedFreeSlots, simulatedStackSpace))
                            {
                                diagRejectedReserve++;
                                continue;
                            }
                            reservedPhysicalIds.Add(phys.ID);
                            chosenPicks.Add(cand);
                            pulledForReq++;
                        }
                        else if (cand.Source.IoBoxItem is { } ioBox)
                        {
                            if (ioBox.Removed || ioBox.IsInRemoveQueue || IsKeyAiLocked(gridId, cand.VirtualKey)) { continue; }
                            if (!ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) || prefab == null) { continue; }
                            float? checkCond = prefab.Health > 0f ? prefab.Health * (cand.Source.ConditionPercentage / 100f) : null;
                            var spawnKey = (cand.VirtualKey.Identifier, cand.VirtualKey.Quality);
                            queuedSpawnCounts.TryGetValue(spawnKey, out int alreadyQueued);
                            if (targetInventory.HowManyCanBePut(prefab, checkCond) - alreadyQueued <= 0)
                            {
                                diagRejectedHowMany++;
                                continue;
                            }

                            int cond10 = XeVirtualCellStore.QuantizeCondition(cand.Source.ConditionPercentage);
                            if (!TryReserveTargetSlot(targetInventory, prefab, cand.VirtualKey.Quality, cond10, ref simulatedFreeSlots, simulatedStackSpace))
                            {
                                diagRejectedReserve++;
                                continue;
                            }

                            reservedIoCounts[ioBox.ID] = reservedIoCounts.TryGetValue(ioBox.ID, out int ioRes) ? ioRes + 1 : 1;
                            queuedSpawnCounts[spawnKey] = alreadyQueued + 1;
                            chosenPicks.Add(cand);
                            pulledForReq++;
                        }
                        else if (cand.Source.VirtualCell is { } cellMc)
                        {
                            if (!ItemPrefab.Prefabs.TryGet(cand.VirtualKey.Identifier, out var prefab) || prefab == null) { continue; }
                            float? checkCond = prefab.Health > 0f ? prefab.Health * (cand.Source.ConditionPercentage / 100f) : null;
                            var spawnKey = (cand.VirtualKey.Identifier, cand.VirtualKey.Quality);
                            queuedSpawnCounts.TryGetValue(spawnKey, out int alreadyQueued);
                            if (targetInventory.HowManyCanBePut(prefab, checkCond) - alreadyQueued <= 0)
                            {
                                diagRejectedHowMany++;
                                continue;
                            }

                            int cond10 = XeVirtualCellStore.QuantizeCondition(cand.Source.ConditionPercentage);
                            if (!TryReserveTargetSlot(targetInventory, prefab, cand.VirtualKey.Quality, cond10, ref simulatedFreeSlots, simulatedStackSpace))
                            {
                                diagRejectedReserve++;
                                continue;
                            }

                            var bucketKey = (cellMc.CellId, cand.VirtualKey, cond10);
                            reservedVirtualBuckets[bucketKey] = reservedVirtualBuckets.TryGetValue(bucketKey, out int resCnt) ? resCnt + 1 : 1;
                            queuedSpawnCounts[spawnKey] = alreadyQueued + 1;
                            chosenPicks.Add(cand);
                            pulledForReq++;
                        }
                    }

                    if (pulledForReq < req.Amount)
                    {
                        string reqId = req.AcceptedIdentifiers[0].Value;
                        int trueFree = CountEmptySlots(targetInventory);
                        string invInfo = targetInventory is ItemInventory ii && ii.Container != null
                            ? $"cap={targetInventory.Capacity},free={trueFree},locked={targetInventory.Locked},dropAcc={ii.Container.AllowAccessWhenDropped},bodyEn={ii.Container.Item?.body?.Enabled}"
                            : $"cap={targetInventory.Capacity},free={trueFree},locked={targetInventory.Locked}";
                        string sampleStr = diagSampleRejectedCond >= 0f ? $",sampleCond={diagSampleRejectedCond:0.#}%" : string.Empty;
                        LastPullFailureReason =
                            $"req[{r}]={reqId} need={req.Amount} got={pulledForReq} cond=[{minPct:0.#}%..{maxPct:0.#}%] | " +
                            $"scan(busC={scannedBusConts},virtC={scannedVirtConts},cells={scannedCells}) | " +
                            $"matched={diagMatchedId},unsafe={diagRejectedUnsafe},condFail={diagRejectedCond}{sampleStr},cands={ordered.Count} | " +
                            $"canBePutFail={diagRejectedCanBePut},howManyFail={diagRejectedHowMany},reserveFail={diagRejectedReserve} | target({invInfo})";
                        return false;
                    }
                }

                // Phase 2: All requests validated — execute real transfers atomically.
                // Drain ConditionStorage overflow BEFORE extracting physical items from slotIndex.
                var dirtyCells = new HashSet<MountedCell>();
                int tryPutFailed = 0;
                int virtualExtractFailed = 0;
                for (int pass = 0; pass < 2; pass++)
                {
                    bool ioPass = pass == 0;
                    for (int i = 0; i < chosenPicks.Count; i++)
                    {
                        var pick = chosenPicks[i];
                        bool isIo = pick.Source.IoBoxItem != null;
                        if (isIo != ioPass) { continue; }

                        if (pick.Source.IoBoxItem is { } ioBox)
                        {
                            if (Entity.Spawner == null ||
                                !ItemPrefab.Prefabs.TryGet(pick.VirtualKey.Identifier, out var prefab) ||
                                prefab == null)
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            if (!XeConditionStorageBridge.TryInspect(ioBox, out var liveIo) ||
                                liveIo.ItemPrefab == null ||
                                liveIo.Key != pick.VirtualKey ||
                                XeConditionStorageBridge.TryConsumeOverflow(liveIo, 1) <= 0)
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            _dirtyQueue.Enqueue(ioBox.ID);
                            if (ioBox.ParentInventory?.Owner is Item parentCabinet && !parentCabinet.Removed)
                            {
                                _dirtyQueue.Enqueue(parentCabinet.ID);
                            }

                            pendingVirtualSpawns++;
                            float actualPct = liveIo.ConditionPercentage;
                            float? spawnCond = liveIo.ConditionRaw;
                            int quality = pick.VirtualKey.Quality;

                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                targetInventory,
                                condition: spawnCond,
                                quality: quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    if (isStillValid != null && !isStillValid() && spawned != null && !spawned.Removed)
                                    {
                                        TryDepositMachineOutput(gridId, spawned, out _);
                                    }
                                },
                                spawnIfInventoryFull: true);
                        }
                        else if (pick.Source.PhysicalItem is { } itemToMove)
                        {
                            if (itemToMove.Removed) { continue; }
                            var sourceInv = itemToMove.ParentInventory;
                            if (targetInventory.TryPutItem(itemToMove, user: null, allowedSlots: null, createNetworkEvent: true))
                            {
                                SyncSourceInventoryInMp(sourceInv, targetInventory);
                                immediateMoved++;
                            }
                            else
                            {
                                tryPutFailed++;
                            }
                        }
                        else if (pick.Source.VirtualCell is { } cellMc)
                        {
                            if (Entity.Spawner == null ||
                                !ItemPrefab.Prefabs.TryGet(pick.VirtualKey.Identifier, out var prefab) ||
                                prefab == null)
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            if (!cellMc.Cell.Store.TryExtractBucket(pick.VirtualKey, pick.Source.ConditionPercentage))
                            {
                                virtualExtractFailed++;
                                continue;
                            }

                            consumedMissionIds?.Add(pick.VirtualKey.Identifier);

                            dirtyCells.Add(cellMc);
                            pendingVirtualSpawns++;

                            float actualPct = pick.Source.ConditionPercentage;
                            int quality = pick.VirtualKey.Quality;
                            float? spawnCond = prefab.Health > 0f ? prefab.Health * (actualPct / 100f) : null;

                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                targetInventory,
                                condition: spawnCond,
                                quality: quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    if (isStillValid != null && !isStillValid() && spawned != null && !spawned.Removed)
                                    {
                                        TryDepositMachineOutput(gridId, spawned, out _);
                                    }
                                },
                                spawnIfInventoryFull: true);
                        }
                    }
                }

                foreach (var dirtyCell in dirtyCells)
                {
                    MarkCellDirtyForSync(dirtyCell);
                }

                if (consumedMissionIds != null && consumedMissionIds.Count > 0)
                {
                    XeMissionBridge.NotifyVirtualItemsConsumedByMachine(consumedMissionIds);
                }

                if (immediateMoved + pendingVirtualSpawns <= 0)
                {
                    LastPullFailureReason = $"phase2 moved 0 items (picks={chosenPicks.Count}, tryPutFailed={tryPutFailed}, virtualExtractFailed={virtualExtractFailed}, locked={targetInventory.Locked})";
                    return false;
                }

                return true;
            }
            finally
            {
                _inTransferOp = false;
                ExitMountsScope();
            }
        }

        public bool TryDepositMachineOutput(ushort gridId, Item item, out XeResultCode failCode)
        {
            failCode = XeResultCode.InvalidTarget;
            if (gridId == 0 || item == null || item.Removed)
            {
                return false;
            }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                return TryInsertItemIntoGrid(gridId, item, actor: null, excludeContainerId: 0, out failCode);
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public bool CanGridPotentiallyStoreItem(ushort gridId, Item item)
        {
            if (gridId == 0 || item == null || item.Removed) { return false; }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                // 1. Check linked writable physical cabinets (ignoring current fullness!)
                var cabinetIds = _gridLinkedCabinets(gridId);
                if (cabinetIds != null)
                {
                    for (int c = 0; c < cabinetIds.Count; c++)
                    {
                        ushort containerId = cabinetIds[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role != XeBusRole.Storage ||
                            cfg.AccessMode == XeAccessMode.ReadOnly)
                        {
                            continue;
                        }
                        if (!CabinetMatchesItem(cfg, item)) { continue; }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (IsAnyRefillStation(mc.Item) || mc.Container.Inventory == null) { continue; }
                        if (mc.Container.CanBeContained(item))
                        {
                            return true;
                        }
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers) && virtualContainers.Count > 0)
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        if (_mountedContainers.TryGetValue(virtualContainers[c], out var mc) &&
                            !mc.Item.Removed &&
                            !IsAnyRefillStation(mc.Item) &&
                            mc.Container.Inventory != null &&
                            mc.Container.CanBeContained(item))
                        {
                            return true;
                        }
                    }
                }

                // 2. Check mounted writable virtual ME cells
                var driveIds = _gridDrives(gridId);
                if (driveIds != null && driveIds.Count > 0 &&
                    CanStoreInAnyVirtualCell(item, out bool requiresVault, out _))
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly || !drive.MatchesItem(item)) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }
                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            if (_mountedCells.TryGetValue(cellIds[c], out var cellMc) &&
                                !cellMc.Item.Removed &&
                                (requiresVault || !cellMc.Cell.IsArmoryCell))
                            {
                                return true;
                            }
                        }
                    }
                }

                return false;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public bool CanGridPotentiallyStorePrefab(ushort gridId, ItemPrefab prefab)
        {
            if (gridId == 0 || prefab == null) { return false; }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                var cabinetIds = _gridLinkedCabinets(gridId);
                if (cabinetIds != null)
                {
                    for (int c = 0; c < cabinetIds.Count; c++)
                    {
                        ushort containerId = cabinetIds[c];
                        if (!ResolveCabinetHostAndConfig(containerId, out _, out var cfg) ||
                            cfg.Role != XeBusRole.Storage ||
                            cfg.AccessMode == XeAccessMode.ReadOnly)
                        {
                            continue;
                        }
                        if (!CabinetMatchesPrefab(cfg, prefab)) { continue; }
                        if (_pendingUnmountContainerIds.Contains(containerId) || !_mountedContainers.TryGetValue(containerId, out var mc) || mc.Item.Removed) { continue; }
                        if (IsAnyRefillStation(mc.Item) || mc.Container.Inventory == null) { continue; }
                        if (mc.Container.CanBeContained(prefab))
                        {
                            return true;
                        }
                    }
                }

                if (_debugVirtualContainersByGrid.TryGetValue(gridId, out var virtualContainers) && virtualContainers.Count > 0)
                {
                    for (int c = 0; c < virtualContainers.Count; c++)
                    {
                        if (_mountedContainers.TryGetValue(virtualContainers[c], out var mc) &&
                            !mc.Item.Removed &&
                            !IsAnyRefillStation(mc.Item) &&
                            mc.Container.Inventory != null &&
                            mc.Container.CanBeContained(prefab))
                        {
                            return true;
                        }
                    }
                }

                bool prefabForbiddenInCell =
                    prefab.Tags.Contains(DontTakeTag) ||
                    prefab.Tags.Contains(CellTag) ||
                    prefab.Tags.Contains("xe_node".ToIdentifier()) ||
                    prefab.Tags.Contains("xe_energy_cell".ToIdentifier());

                if (!prefabForbiddenInCell)
                {
                    var driveIds = _gridDrives(gridId);
                    if (driveIds != null && driveIds.Count > 0)
                    {
                        for (int d = 0; d < driveIds.Count; d++)
                        {
                            ushort driveId = driveIds[d];
                            var drive = FindDriveComponent(driveId);
                            if (drive == null || drive.AccessMode == XeAccessMode.ReadOnly) { continue; }
                            if (!string.IsNullOrWhiteSpace(drive.AllowTags) || !string.IsNullOrWhiteSpace(drive.DenyTags))
                            {
                                if (!XeTagFilter.MatchesExpressions(
                                    prefab.Identifier.Value,
                                    prefab.Category.ToString(),
                                    prefab.Tags,
                                    drive.AllowTags,
                                    drive.DenyTags))
                                {
                                    continue;
                                }
                            }
                            if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }
                            for (int c = 0; c < cellIds.Count; c++)
                            {
                                if (_mountedCells.TryGetValue(cellIds[c], out var cellMc) &&
                                    !cellMc.Item.Removed &&
                                    !cellMc.Cell.IsArmoryCell)
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }

                return false;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public bool TryExtractOneForBenchmark(
            ushort gridId,
            XeItemKey key,
            Submarine? sub,
            Vector2 worldPos,
            out Item? extractedItem,
            out bool fromVault)
        {
            extractedItem = null;
            fromVault = false;
            if (gridId == 0 || key.Identifier.IsEmpty)
            {
                return false;
            }

            EnsureNetworkBound();
            EnterMountsScope();
            try
            {
                // 1. Virtual cells first (Vault L2, then Bulk L1)
                if (_gridDrives(gridId) is List<ushort> driveIds)
                {
                    for (int d = 0; d < driveIds.Count; d++)
                    {
                        ushort driveId = driveIds[d];
                        var drive = FindDriveComponent(driveId);
                        if (drive == null || drive.AccessMode == XeAccessMode.WriteOnly) { continue; }
                        if (!_driveToCells.TryGetValue(driveId, out var cellIds)) { continue; }

                        for (int c = 0; c < cellIds.Count; c++)
                        {
                            if (!_mountedCells.TryGetValue(cellIds[c], out var cellMc) || cellMc.Item.Removed) { continue; }
                            if (!cellMc.Cell.Store.HasKey(key)) { continue; }

                            if (cellMc.Cell.Store.TryExtractVault(key, out var vaultRecord))
                            {
                                var restored = XeVaultSerializer.Restore(vaultRecord, sub, worldPos);
                                if (restored != null && !restored.Removed)
                                {
                                    MarkCellDirtyForSync(cellMc);
                                    extractedItem = restored;
                                    fromVault = true;
                                    return true;
                                }
                                cellMc.Cell.Store.TryInsertVault(vaultRecord);
                            }

                            var buckets = cellMc.Cell.Store.PeekExtractOrder(key);
                            if (buckets.Count > 0 &&
                                ItemPrefab.Prefabs.TryGet(key.Identifier, out var prefab) &&
                                prefab != null &&
                                cellMc.Cell.Store.TryExtractBucket(key, buckets[0].ConditionPercentage))
                            {
                                Vector2 localPos = sub != null ? (worldPos - sub.Position) : worldPos;
                                var spawned = new Item(prefab, localPos, sub);
                                if (spawned.MaxCondition > 0f)
                                {
                                    spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (buckets[0].ConditionPercentage / 100f), 0f, spawned.MaxCondition);
                                }
                                spawned.Quality = key.Quality;
                                MarkCellDirtyForSync(cellMc);
                                extractedItem = spawned;
                                fromVault = false;
                                return true;
                            }
                        }
                    }
                }

                // 2. Linked physical cabinets fallback
                var cabIds = _gridLinkedCabinets(gridId);
                if (cabIds != null)
                {
                    for (int i = 0; i < cabIds.Count; i++)
                    {
                        if (!_mountedContainers.TryGetValue(cabIds[i], out var mc) || mc.Item.Removed) { continue; }
                        var inv = mc.Container.Inventory;
                        if (inv == null) { continue; }

                        Item? matched = null;
                        foreach (var candidate in inv.AllItems)
                        {
                            if (candidate == null || candidate.Removed) { continue; }
                            if (candidate.Prefab.Identifier == key.Identifier && candidate.Quality == key.Quality)
                            {
                                matched = candidate;
                                break;
                            }
                        }
                        if (matched != null)
                        {
                            inv.RemoveItem(matched);
                            SyncSourceInventoryInMp(inv, null);
                            _dirtyQueue.Enqueue(mc.ContainerId);
                            extractedItem = matched;
                            fromVault = XeVaultSerializer.RequiresVaultStorage(matched);
                            return true;
                        }
                    }
                }

                return false;
            }
            finally
            {
                ExitMountsScope();
            }
        }

        public int VacuumContainerIntoGrid(
            ushort gridId,
            Item sourceContainer,
            Character? actor,
            out int remainingCount,
            out XeResultCode lastFailCode)
        {
            remainingCount = 0;
            lastFailCode = XeResultCode.InvalidTarget;
            if (gridId == 0 || sourceContainer == null || sourceContainer.Removed)
            {
                return 0;
            }

            if (sourceContainer.OwnInventory is not { } own)
            {
                return 0;
            }

            if (own.IsEmpty())
            {
                return 0;
            }

            EnsureNetworkBound();
            int moved = 0;
            EnterMountsScope();
            try
            {
                var items = SnapshotInventoryItems(own);
                for (int i = 0; i < items.Count; i++)
                {
                    var child = items[i];
                    if (child == null || child.Removed || child.HasTag(DontTakeTag))
                    {
                        continue;
                    }

                    if (TryInsertItemIntoGrid(gridId, child, actor, excludeContainerId: sourceContainer.ID, out var code))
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
            }

            remainingCount = SnapshotInventoryItems(own).Count;
            if (remainingCount == 0)
            {
                lastFailCode = XeResultCode.Ok;
            }
            return moved;
        }

        /// <summary>
        /// Counts truly empty inventory slots directly via GetItemsAt(slot).
        /// Avoids Barotrauma's vanilla Inventory.EmptySlotCount bug (which evaluates !s.Empty()).
        /// </summary>
        public static int CountEmptySlots(Inventory? inv)
        {
            if (inv == null || inv.Capacity <= 0) { return 0; }
            int empty = 0;
            for (int s = 0; s < inv.Capacity; s++)
            {
                bool hasItem = false;
                foreach (var it in inv.GetItemsAt(s))
                {
                    if (it != null && !it.Removed)
                    {
                        hasItem = true;
                        break;
                    }
                }
                if (!hasItem) { empty++; }
            }
            return empty;
        }

        public static int CountUsedSlots(Inventory? inv)
        {
            if (inv == null || inv.Capacity <= 0) { return 0; }
            return Math.Max(0, inv.Capacity - CountEmptySlots(inv));
        }

        private static bool TryReserveTargetSlot(
            Inventory targetInventory,
            ItemPrefab prefab,
            int quality,
            int cond10,
            ref int freeSlots,
            Dictionary<(Identifier Id, int Quality, int Cond10), int> stackSpace)
        {
            int maxStack = Math.Max(1, prefab.GetMaxStackSize(targetInventory));
            var stackKey = (prefab.Identifier, quality, cond10);

            if (maxStack > 1)
            {
                if (stackSpace.TryGetValue(stackKey, out int rem) && rem > 0)
                {
                    stackSpace[stackKey] = rem - 1;
                    return true;
                }

                // Check if an existing partial stack in targetInventory already has space we haven't accounted for yet
                if (!stackSpace.ContainsKey(stackKey))
                {
                    int existingFree = 0;
                    for (int s = 0; s < targetInventory.Capacity; s++)
                    {
                        var itemsAtSlot = targetInventory.GetItemsAt(s);
                        bool hasMatch = false;
                        int slotCount = 0;
                        foreach (var it in itemsAtSlot)
                        {
                            if (it == null || it.Removed) { continue; }
                            slotCount++;
                            if (it.Prefab == prefab &&
                                it.Quality == quality &&
                                XeVirtualCellStore.QuantizeCondition(GetSafeConditionPercentage(it)) == cond10)
                            {
                                hasMatch = true;
                            }
                        }
                        if (hasMatch && slotCount < maxStack)
                        {
                            existingFree += maxStack - slotCount;
                        }
                    }

                    if (existingFree > 0)
                    {
                        stackSpace[stackKey] = existingFree - 1;
                        return true;
                    }
                }
            }

            if (freeSlots <= 0)
            {
                return false;
            }

            freeSlots--;
            if (maxStack > 1)
            {
                stackSpace[stackKey] = maxStack - 1;
            }
            return true;
        }

        private static void CollectPhysicalMachinePullCandidates(
            Inventory inv,
            ushort containerId,
            ushort busId,
            int busPriority,
            XeMachinePullRequest req,
            float minPct,
            float maxPct,
            HashSet<ushort> reservedPhysicalIds,
            Dictionary<ushort, int> reservedIoCounts,
            List<ExtractCandidate<(ExtractSource Source, XeItemKey VirtualKey)>> candidates,
            ref int diagMatchedId,
            ref int diagRejectedUnsafe,
            ref int diagRejectedCond,
            ref float diagSampleRejectedCond)
        {
            static bool MatchesRequestId(Identifier id, XeMachinePullRequest r)
            {
                for (int a = 0; a < r.AcceptedIdentifiers.Count; a++)
                {
                    if (id == r.AcceptedIdentifiers[a])
                    {
                        return true;
                    }
                }
                return false;
            }

            void TryCollectIoOverflow(
                in XeConditionStorageInfo ioInfo,
                ref int mId,
                ref int rejCond,
                ref float sampleCond)
            {
                if (!ioInfo.IsValid || ioInfo.ItemPrefab == null || ioInfo.CurrentItemCount <= 0 || Entity.Spawner == null)
                {
                    return;
                }
                if (req.ExactQuality.HasValue && ioInfo.Key.Quality != req.ExactQuality.Value) { return; }
                if (!MatchesRequestId(ioInfo.Key.Identifier, req)) { return; }

                reservedIoCounts.TryGetValue(ioInfo.IoItem.ID, out int alreadyReserved);
                int available = Math.Max(0, ioInfo.CurrentItemCount - alreadyReserved);
                if (available <= 0) { return; }

                mId += available;
                if (ioInfo.ConditionPercentage + 0.05f < minPct || ioInfo.ConditionPercentage - 0.05f > maxPct)
                {
                    rejCond += available;
                    if (sampleCond < 0f) { sampleCond = ioInfo.ConditionPercentage; }
                    return;
                }

                int take = Math.Min(req.Amount, available);
                for (int t = 0; t < take; t++)
                {
                    candidates.Add(new ExtractCandidate<(ExtractSource, XeItemKey)>(
                        (new ExtractSource(ioInfo.IoItem, ioInfo.ConditionPercentage), ioInfo.Key),
                        busPriority,
                        busId,
                        containerId,
                        slotIndex: -1,
                        itemId: ioInfo.IoItem.ID,
                        conditionPercentage: ioInfo.ConditionPercentage));
                }
            }

            void TryCollectPhysical(
                Item item,
                int slot,
                ref int mId,
                ref int rejUnsafe,
                ref int rejCond,
                ref float sampleCond)
            {
                if (item == null || item.Removed || item.IsInRemoveQueue || reservedPhysicalIds.Contains(item.ID)) { return; }
                if (req.ExactQuality.HasValue && item.Quality != req.ExactQuality.Value) { return; }
                if (!MatchesRequestId(item.Prefab.Identifier, req)) { return; }

                mId++;
                if (!IsSafeForMachineConsumption(item))
                {
                    rejUnsafe++;
                    return;
                }

                float condPct = GetSafeConditionPercentage(item);
                if (condPct + 0.05f < minPct || condPct - 0.05f > maxPct)
                {
                    rejCond++;
                    if (sampleCond < 0f) { sampleCond = condPct; }
                    return;
                }

                candidates.Add(new ExtractCandidate<(ExtractSource, XeItemKey)>(
                    (new ExtractSource(item), default),
                    busPriority,
                    busId,
                    containerId,
                    slot,
                    item.ID,
                    condPct));
            }

            if (inv.Owner is Item ownerItem && XeConditionStorageBridge.TryInspect(ownerItem, out var selfIo))
            {
                TryCollectIoOverflow(in selfIo, ref diagMatchedId, ref diagRejectedCond, ref diagSampleRejectedCond);
            }

            for (int slot = 0; slot < inv.Capacity; slot++)
            {
                foreach (var item in inv.GetItemsAt(slot))
                {
                    if (item == null || item.Removed) { continue; }

                    if (XeConditionStorageBridge.TryInspect(item, out var nestedIo))
                    {
                        TryCollectIoOverflow(in nestedIo, ref diagMatchedId, ref diagRejectedCond, ref diagSampleRejectedCond);
                        if (item.OwnInventory is { } ioInv &&
                            nestedIo.SlotIndex >= 0 &&
                            nestedIo.SlotIndex < ioInv.Capacity)
                        {
                            foreach (var inner in ioInv.GetItemsAt(nestedIo.SlotIndex))
                            {
                                TryCollectPhysical(inner, nestedIo.SlotIndex, ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                            }
                        }
                        continue;
                    }

                    if (XeVaultSerializer.IsExternalVirtualStorageItem(item)) { continue; }
                    TryCollectPhysical(item, slot, ref diagMatchedId, ref diagRejectedUnsafe, ref diagRejectedCond, ref diagSampleRejectedCond);
                }
            }
        }

        private static XeCommandResult FailFromCode(XeResultCode code) => code switch
        {
            XeResultCode.Unauthorized => XeCommandResult.Fail(code, "xe.result.unauthorized"),
            XeResultCode.OutOfRange => XeCommandResult.Fail(code, "xe.result.outofrange"),
            XeResultCode.NetworkOffline => XeCommandResult.Fail(code, "xe.result.networkoffline"),
            XeResultCode.NoPower => XeCommandResult.Fail(code, "xe.result.nopower"),
            XeResultCode.NoBandwidth => XeCommandResult.Fail(code, "xe.result.nobandwidth"),
            XeResultCode.ContainerFull => XeCommandResult.Fail(code, "xe.result.containerfull"),
            XeResultCode.ItemNotFound => XeCommandResult.Fail(code, "xe.result.itemnotfound"),
            XeResultCode.AccessDenied => XeCommandResult.Fail(code, "xe.result.accessdenied"),
            XeResultCode.CharacterIncapacitated => XeCommandResult.Fail(code, "xe.result.characterincapacitated"),
            XeResultCode.InvalidTarget => XeCommandResult.Fail(code, "xe.result.invalidtarget"),
            XeResultCode.CellCannotStoreItem => XeCommandResult.Fail(code, "xe.result.cellcannotstoreitem"),
            XeResultCode.NoCompatibleMachine => XeCommandResult.Fail(code, "xe.result.nocompatiblemachine"),
            XeResultCode.MissingIngredients => XeCommandResult.Fail(code, "xe.result.missingingredients"),
            XeResultCode.QueueFull => XeCommandResult.Fail(code, "xe.result.queuefull"),
            XeResultCode.RecipeLocked => XeCommandResult.Fail(code, "xe.result.recipelocked"),
            XeResultCode.NotDeconstructable => XeCommandResult.Fail(code, "xe.result.notdeconstructable"),
            XeResultCode.OutOfWirelessRange => XeCommandResult.Fail(code, "xe.result.outofwirelessrange"),
            XeResultCode.PermissionDenied => XeCommandResult.Fail(code, "xe.result.permissiondenied"),
            XeResultCode.ItemNotEmpty => XeCommandResult.Fail(code, "xe.result.itemnotempty"),
            _ => XeCommandResult.Fail(XeResultCode.NoMatchingBus, "xe.result.nomatchingbus")
        };

        public static bool IsEmergencySurvivalItem(ItemPrefab? prefab)
        {
            if (prefab?.Tags == null) { return false; }
            foreach (var tag in prefab.Tags)
            {
                if (tag == ReactorFuelTag ||
                    tag == MobileBatteryTag ||
                    tag == OxygenSourceTag ||
                    tag == WeldingFuelTag)
                {
                    return true;
                }
            }
            return false;
        }

        private void CollectColdStartNodes(
            Item terminalItem,
            XeGridSnapshot? grid,
            List<ushort> readableCabinetIds,
            List<(ushort DriveId, Barotrauma.Items.Components.XeDriveComponent Drive)> drives)
        {
            var seenCabinets = new HashSet<ushort>();
            var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine != terminalItem.Submarine)
                {
                    continue;
                }

                if (grid != null && _boundNetwork != null)
                {
                    var nodeGrid = _boundNetwork.GetGridForEntity(node.ID);
                    if (nodeGrid != null && nodeGrid.GridId != grid.GridId)
                    {
                        continue;
                    }
                }

                if (node.GetComponent<Barotrauma.Items.Components.XeControllerComponent>() is { } hostCtrl)
                {
                    var linked = _boundNetwork?.GetLinkedContainers(node.ID);
                    if (linked != null)
                    {
                        for (int c = 0; c < linked.Count; c++)
                        {
                            ushort cid = linked[c];
                            var cfg = hostCtrl.GetCabinetConfig(cid);
                            if (cfg.Role != XeBusRole.BufferIn &&
                                cfg.AccessMode != XeAccessMode.WriteOnly &&
                                seenCabinets.Add(cid))
                            {
                                readableCabinetIds.Add(cid);
                            }
                        }
                    }
                }

                if (node.GetComponent<Barotrauma.Items.Components.XeDriveComponent>() is { } drive)
                {
                    if (drive.AccessMode != XeAccessMode.WriteOnly)
                    {
                        drives.Add((node.ID, drive));
                    }
                }
            }
        }

        public IReadOnlyList<XeAggregatedEntry> GetEmergencyColdStartEntries(ushort terminalId)
        {
            EnsureNetworkBound();
            var terminalItem = Entity.FindEntityByID(terminalId) as Item;
            if (terminalItem == null || terminalItem.Removed || terminalItem.Submarine == null)
            {
                return Array.Empty<XeAggregatedEntry>();
            }
            if (terminalItem.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless == true)
            {
                return Array.Empty<XeAggregatedEntry>();
            }

            var grid = _boundNetwork?.GetGridForEntity(terminalId);
            var readableCabinets = new List<ushort>();
            var drives = new List<(ushort DriveId, Barotrauma.Items.Components.XeDriveComponent Drive)>();
            CollectColdStartNodes(terminalItem, grid, readableCabinets, drives);

            var aggregated = new Dictionary<XeItemKey, (int Usable, int Degraded, int MaxStack)>();
            var visitedContainers = new HashSet<ushort>();

            static void AddCount(
                Dictionary<XeItemKey, (int Usable, int Degraded, int MaxStack)> map,
                XeItemKey k,
                bool isUsable,
                int count,
                int maxStack)
            {
                if (count <= 0) { return; }
                map.TryGetValue(k, out var cur);
                int maxS = Math.Max(1, Math.Max(cur.MaxStack, maxStack));
                map[k] = isUsable
                    ? (cur.Usable + count, cur.Degraded, maxS)
                    : (cur.Usable, cur.Degraded + count, maxS);
            }

            for (int c = 0; c < readableCabinets.Count; c++)
            {
                ushort cid = readableCabinets[c];
                if (!visitedContainers.Add(cid)) { continue; }
                if (Entity.FindEntityByID(cid) is not Item cItem || cItem.Removed || XeLinkerComponent.IsAutomationMachine(cItem)) { continue; }
                if (cItem.HasTag(DontTakeTag)) { continue; }
                var inv = cItem.GetComponent<ItemContainer>()?.Inventory;
                if (inv == null) { continue; }

                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    foreach (var candidate in inv.GetItemsAt(slot))
                    {
                        if (candidate == null || candidate.Removed || !IsEmergencySurvivalItem(candidate.Prefab)) { continue; }
                        var key = XeItemVariantHelper.BuildItemKey(candidate, out _);
                        bool usable = GetSafeConditionPercentage(candidate) >= 10f;
                        AddCount(aggregated, key, usable, 1, candidate.Prefab.MaxStackSize);
                    }
                }
            }

            for (int d = 0; d < drives.Count; d++)
            {
                var cellItems = drives[d].Drive.GetPluggedCellItems();
                for (int c = 0; c < cellItems.Count; c++)
                {
                    var cellComp = cellItems[c]?.GetComponent<Barotrauma.Items.Components.XeStorageCellComponent>();
                    if (cellComp == null) { continue; }
                    var snaps = cellComp.Store.BuildItemSnapshots(static id =>
                        ItemPrefab.Prefabs.TryGet(id, out var pf) ? Math.Max(1, pf.MaxStackSize) : 1);
                    for (int s = 0; s < snaps.Count; s++)
                    {
                        var sn = snaps[s];
                        if (!ItemPrefab.Prefabs.TryGet(sn.Key.Identifier, out var pf) || !IsEmergencySurvivalItem(pf))
                        {
                            continue;
                        }
                        AddCount(aggregated, sn.Key, sn.ConditionPercentage >= 10f, sn.Count, sn.MaxStackSize);
                    }
                }
            }

            if (aggregated.Count == 0)
            {
                return Array.Empty<XeAggregatedEntry>();
            }

            var list = new List<XeAggregatedEntry>(aggregated.Count);
            foreach (var kv in aggregated)
            {
                list.Add(new XeAggregatedEntry(kv.Key, kv.Value.Usable, kv.Value.Degraded, kv.Value.MaxStack));
            }
            list.Sort(static (a, b) =>
            {
                int cntCmp = b.TotalCount.CompareTo(a.TotalCount);
                if (cntCmp != 0) { return cntCmp; }
                return string.Compare(a.Key.Identifier.Value, b.Key.Identifier.Value, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private XeCommandResult ExecuteEmergencyColdStartExtract(
            Character? actor,
            Item terminalItem,
            XeGridSnapshot? grid,
            XeItemKey key)
        {
            if (actor == null || actor.Inventory == null)
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }
            if (!ValidateActorReachAndTeam(actor, terminalItem, out var reachFail))
            {
                return reachFail;
            }
            if (key.Identifier.IsEmpty || !ItemPrefab.Prefabs.TryGet(key.Identifier, out ItemPrefab? prefab) || !IsEmergencySurvivalItem(prefab))
            {
                return XeCommandResult.Fail(XeResultCode.NoPower, "xe.result.nopower");
            }

            var readableCabinets = new List<ushort>();
            var drives = new List<(ushort DriveId, Barotrauma.Items.Components.XeDriveComponent Drive)>();
            CollectColdStartNodes(terminalItem, grid, readableCabinets, drives);

            bool sawLockedMatch = false;
            Item? bestPhysical = null;
            float bestCond = -1f;
            var visitedContainers = new HashSet<ushort>();

            for (int c = 0; c < readableCabinets.Count; c++)
            {
                ushort cid = readableCabinets[c];
                if (!visitedContainers.Add(cid)) { continue; }
                if (Entity.FindEntityByID(cid) is not Item cItem || cItem.Removed || XeLinkerComponent.IsAutomationMachine(cItem)) { continue; }
                if (cItem.HasTag(DontTakeTag)) { continue; }
                var mcCont = cItem.GetComponent<ItemContainer>();
                var inv = mcCont?.Inventory;
                if (mcCont == null || inv == null) { continue; }

                if (!XeDebugMode.Enabled && !mcCont.HasRequiredItems(actor, addMessage: false))
                {
                    if (ContainerContainsKey(inv, key)) { sawLockedMatch = true; }
                    continue;
                }

                for (int slot = 0; slot < inv.Capacity; slot++)
                {
                    foreach (var candidate in inv.GetItemsAt(slot))
                    {
                        if (candidate == null || candidate.Removed) { continue; }
                        if (candidate.Prefab.Identifier != key.Identifier || candidate.Quality != key.Quality) { continue; }
                        if (XeItemVariantHelper.BuildItemKey(candidate, out _) != key) { continue; }
                        float condPct = GetSafeConditionPercentage(candidate);
                        if (condPct > bestCond)
                        {
                            bestCond = condPct;
                            bestPhysical = candidate;
                        }
                    }
                }
            }

            if (bestPhysical != null && !bestPhysical.Removed)
            {
                var sourceInv = bestPhysical.ParentInventory;
                if (!TryPutIntoCharacterInventory(actor, bestPhysical))
                {
                    if (!AllowsAnySlot(bestPhysical))
                    {
                        DropItemAtActorFeet(bestPhysical, actor);
                        SyncSourceInventoryInMp(sourceInv, null);
                        return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
                    }
                    return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
                }
                SyncSourceInventoryInMp(sourceInv, actor.Inventory);
                return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
            }

            for (int d = 0; d < drives.Count; d++)
            {
                var cellItems = drives[d].Drive.GetPluggedCellItems();
                for (int c = 0; c < cellItems.Count; c++)
                {
                    var cellComp = cellItems[c]?.GetComponent<Barotrauma.Items.Components.XeStorageCellComponent>();
                    if (cellComp == null) { continue; }

                    var vaultOrder = cellComp.Store.PeekVaultExtractOrder(key);
                    if (vaultOrder.Count > 0 && cellComp.Store.TryExtractVault(key, out var vaultRecord))
                    {
                        var restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                        if (restored != null && !restored.Removed)
                        {
                            if (!TryPutIntoCharacterInventory(actor, restored))
                            {
                                if (!AllowsAnySlot(restored))
                                {
                                    DropItemAtActorFeet(restored, actor);
                                }
                                else
                                {
                                    cellComp.Store.TryInsertVault(vaultRecord);
                                    RemoveItemTree(restored);
                                    return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
                                }
                            }
                            XeMissionBridge.NotifyVirtualItemExtractedToWorld(restored, actor.Submarine, actor);
                            cellComp.MarkPayloadDirty();
                            cellComp.SyncPayloadFromStore(force: true);
                            _dirtyPayloadCells.Add(cellComp);
                            return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
                        }
                        cellComp.Store.TryInsertVault(vaultRecord);
                    }

                    var buckets = cellComp.Store.PeekExtractOrder(key);
                    if (buckets.Count > 0)
                    {
                        var extractedBuckets = new List<(float ConditionPercentage, int Count)>(1);
                        int extracted = cellComp.Store.Extract(key, 1, extractedBuckets);
                        if (extracted > 0 && extractedBuckets.Count > 0)
                        {
                            float actualPct = extractedBuckets[0].ConditionPercentage;
                            float? spawnCond = prefab!.Health > 0f
                                ? prefab.Health * (actualPct / 100f)
                                : null;
                            var (allowsAny, _) = GetPrefabSlotProfile(prefab);
                            if (allowsAny && actor.Inventory.HowManyCanBePut(prefab, spawnCond) <= 0)
                            {
                                cellComp.Store.TryInsert(key, actualPct, 1);
                                return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.result.containerfull");
                            }

                            cellComp.MarkPayloadDirty();
                            cellComp.SyncPayloadFromStore(force: true);
                            _dirtyPayloadCells.Add(cellComp);

                            Entity.Spawner.AddItemToSpawnQueue(
                                prefab,
                                actor.Inventory,
                                condition: spawnCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    if (spawned != null && !spawned.Removed && spawned.MaxCondition > 0f)
                                    {
                                        spawned.Condition = MathHelper.Clamp(spawned.MaxCondition * (actualPct / 100f), 0f, spawned.MaxCondition);
                                    }
                                    XeMissionBridge.NotifyVirtualItemExtractedToWorld(spawned, actor.Submarine, actor);
                                },
                                spawnIfInventoryFull: true);
                            return XeCommandResult.Ok(1, "xe.msg.coldstartextracted");
                        }
                    }
                }
            }

            return sawLockedMatch
                ? XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied")
                : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound");
        }
    }
}
