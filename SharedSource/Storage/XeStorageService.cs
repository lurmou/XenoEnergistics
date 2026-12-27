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
        private static readonly Identifier GloopRechargerTag = new("gloopcontainerrecharger");
        private static readonly Identifier RefillableOxygenTag = new("refillableoxygensource");
        private static readonly Identifier MobileBatteryTag = new("mobilebattery");
        private static readonly Identifier RechargeableGloopTag = new("rechargeablegloop");
        private static readonly Identifier ReactorFuelTag = new("reactorfuel");
        private static readonly Identifier OxygenSourceTag = new("oxygensource");
        private static readonly Identifier WeldingFuelTag = new("weldingfuel");
        private static readonly Identifier TerminalCompName = new("Terminal");
        private static readonly Identifier ItemLabelCompName = new("ItemLabel");
        private static readonly Identifier CustomInterfaceCompName = new("CustomInterface");
        private static readonly Identifier GeneticMaterialCompName = new("GeneticMaterial");
        private static readonly Identifier MemoryCompName = new("MemoryComponent");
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
        private static readonly Identifier DontTakeTag = XeTags.DontTakeItems;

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
            public bool IsVault { get; }

            public RestockSource(Item physicalItem)
            {
                PhysicalItem = physicalItem;
                VirtualCell = null;
                ExternalSlot = default;
                HasExternalSlot = false;
                SourceContainerId = 0;
                VirtualKey = default;
                ConditionPercentage = 100f;
                IsVault = false;
            }

            public RestockSource(MountedCell virtualCell, XeItemKey virtualKey, float conditionPercentage, bool isVault = false)
            {
                PhysicalItem = null;
                VirtualCell = virtualCell;
                ExternalSlot = default;
                HasExternalSlot = false;
                SourceContainerId = 0;
                VirtualKey = virtualKey;
                ConditionPercentage = conditionPercentage;
                IsVault = isVault;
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
                IsVault = false;
            }
        }

        private readonly Stack<HashSet<int>> _intSetPool = new();

        public static Func<ulong, ushort, ushort, bool>? ServerValidateViewer;

        private HashSet<int> RentIntSet()
        {
            if (_intSetPool.Count > 0)
            {
                var set = _intSetPool.Pop();
                set.Clear();
                return set;
            }
            return new HashSet<int>();
        }

        private void ReturnIntSet(HashSet<int> set)
        {
            set.Clear();
            if (_intSetPool.Count < 16)
            {
                _intSetPool.Push(set);
            }
        }

        public static void ClearStaticCaches()
        {
            lock (PrefabVirtualCellCache)
            {
                PrefabVirtualCellCache.Clear();
            }
        }

        public const int MaxExtractBatch = 128;

        private readonly DirtyContainerQueue _dirtyQueue = new();
        private readonly ContainerAccounting _accounting = new();
        private readonly TerminalInterestTracker _interestTracker = new();

        private readonly Dictionary<ushort, MountedContainer> _mountedContainers = new();
        private readonly Dictionary<ushort, ushort> _cabinetToHost = new();
        private readonly Dictionary<ushort, ushort> _cabinetToGrid = new();
        private readonly Dictionary<ushort, List<ushort>> _gridToLinkedCabinets = new();
        private readonly Dictionary<ushort, List<ushort>> _debugVirtualContainersByGrid = new();
        private readonly Dictionary<ushort, ushort> _driveToGrid = new();
        private readonly Dictionary<ushort, List<ushort>> _gridToDrives = new();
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
        public event Action<ushort, XeDriveConfig>? OnDriveConfigSynced;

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
                        continue;
                    }
                    UnmountCellInternal(cellId);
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
                EmitDelta,
                ServerValidateViewer);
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
                    using var allSnap = XeInventorySnapshot.SnapshotAll(inv);
                    for (int ai = 0; ai < allSnap.Count; ai++)
                    {
                        var it = allSnap[ai];
                        if (it.Removed || it.IsInRemoveQueue) { continue; }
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

        public int PurgeAllMissingPrefabsOnPlayerSub(Submarine? anchorSub = null)
        {
            EnsureNetworkBound();
            int purged = 0;
            var dirtyCells = new HashSet<MountedCell>();
            var touchedGrids = new HashSet<ushort>();
            var seenCellIds = new HashSet<ushort>();
            Submarine? rootSub = anchorSub ?? Submarine.MainSub;
            CharacterTeamType team = rootSub?.TeamID ?? CharacterTeamType.None;
            var allowedSubs = rootSub != null ? new HashSet<Submarine>(rootSub.GetConnectedSubs()) : null;

            EnterMountsScope();
            try
            {
                foreach (var mc in _mountedCells.Values)
                {
                    if (mc.Item == null || mc.Item.Removed) { continue; }
                    if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(mc.Item.Submarine, team)) { continue; }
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
                    if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(it.Submarine, team)) { continue; }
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
            count = Math.Min(count, MaxExtractBatch);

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
            bool placedAnyInBackpack = false;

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
                        using var slotItems = XeInventorySnapshot.SnapshotSlot(inv, slot);
                        for (int ci = 0; ci < slotItems.Count; ci++)
                        {
                            var candidate = slotItems[ci];
                            if (candidate.Removed || candidate.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(candidate.ID)) { continue; }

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
                                        using var innerItems = XeInventorySnapshot.SnapshotSlot(ioInv, nestedIo.PhysicalSlotIndex);
                                        for (int ii = 0; ii < innerItems.Count; ii++)
                                        {
                                            var inner = innerItems[ii];
                                            if (inner.Removed || inner.IsInRemoveQueue || _pendingVirtualRemoveIds.Contains(inner.ID)) { continue; }
                                            if (inner.Prefab.Identifier != key.Identifier || inner.Quality != key.Quality) { continue; }
                                            if (XeItemVariantHelper.BuildItemKey(inner, out _) != key) { continue; }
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

                            if (!XeExternalStorageRegistry.CanTransferPhysicallyInTerminal(candidate)) { continue; }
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
                            Identifier spawnedPrefabId = virtualPrefab.Identifier;
                            double nowTime = Timing.TotalTime;
                            Inventory spawnTargetInv = actor.Inventory;
                            ushort pendingOwnerId = actor.ID;
                            bool spawnedToBackpack = false;
                            if (allowsAny)
                            {
                                if (!ResolveExtractTargetInventory(actor, virtualPrefab, checkCond, nowTime, out var resolvedInv, out pendingOwnerId, out spawnedToBackpack, key.Quality) || resolvedInv == null)
                                {
                                    sawFullActorInventory = true;
                                    stopActorFull = true;
                                    break;
                                }
                                spawnTargetInv = resolvedInv;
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
                                Vector2 spawnPos = actor.Submarine != null ? actor.Position : actor.WorldPosition;
                                Entity.Spawner.AddItemToSpawnQueue(
                                    virtualPrefab,
                                    spawnPos,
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

                            if (!allowsAny && CountCharacterInventoryPrefabCapacity(actor.Inventory, virtualPrefab, spawnCond, key.Quality) <= 0)
                            {
                                droppedAnyToFloor = true;
                            }

                            if (spawnedToBackpack) { placedAnyInBackpack = true; }
                            _pendingActorSpawns.Reserve(pendingOwnerId, spawnedPrefabId, 1, nowTime);
                            Entity.Spawner.AddItemToSpawnQueue(
                                virtualPrefab,
                                spawnTargetInv,
                                condition: spawnCond,
                                quality: key.Quality,
                                onSpawned: spawned =>
                                {
                                    _pendingActorSpawns.Release(pendingOwnerId, spawnedPrefabId, 1);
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

                            if (!TryPutIntoCharacterInventory(actor, itemToMove, out bool placedInBag))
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

                            if (placedInBag) { placedAnyInBackpack = true; }
                            SyncSourceInventoryInMp(sourceInv, itemToMove.ParentInventory ?? actor.Inventory);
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
                                    double nowVault = Timing.TotalTime;
                                    int pendingVaultMain = _pendingActorSpawns.GetReserved(actor.ID, virtualPrefab.Identifier, nowVault);
                                    if (!CanActorHoldAnyMore(actor, virtualPrefab, checkCond, pendingVaultMain, _pendingActorSpawns, nowVault, key.Quality))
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

                                Item? restored = null;
                                try
                                {
                                    restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                                }
                                catch (System.IO.InvalidDataException ex)
                                {
                                    XeLog.InvalidData("Vault extract restore", ex);
                                    restored = null;
                                }
                                if (restored == null || restored.Removed)
                                {
                                    if (!cellMc.Cell.Store.TryInsertVault(vaultRecord))
                                    {
                                        XeLog.Error($"Vault rollback failed after restore error (cell={cellMc.CellId}, key={vaultRecord.Key.Identifier}).");
                                    }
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

                                if (!TryPutIntoCharacterInventory(actor, restored, out bool restoredInBag))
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

                                    if (!cellMc.Cell.Store.TryInsertVault(vaultRecord))
                                    {
                                        XeLog.Error($"Vault rollback failed after actor inventory full (cell={cellMc.CellId}, key={vaultRecord.Key.Identifier}).");
                                    }
                                    RemoveItemTree(restored);
                                    sawFullActorInventory = true;
                                    stopActorFull = true;
                                    break;
                                }

                                if (restoredInBag) { placedAnyInBackpack = true; }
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
                                Identifier spawnedPrefabId = virtualPrefab.Identifier;
                                double nowTime = Timing.TotalTime;
                                Inventory spawnTargetInv = actor.Inventory;
                                ushort pendingOwnerId = actor.ID;
                                bool spawnedToBackpack = false;
                                if (allowsAny)
                                {
                                    if (!ResolveExtractTargetInventory(actor, virtualPrefab, checkCond, nowTime, out var resolvedInv, out pendingOwnerId, out spawnedToBackpack, key.Quality) || resolvedInv == null)
                                    {
                                        sawFullActorInventory = true;
                                        stopActorFull = true;
                                        break;
                                    }
                                    spawnTargetInv = resolvedInv;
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
                                    Vector2 spawnPos = actor.Submarine != null ? actor.Position : actor.WorldPosition;
                                    Entity.Spawner.AddItemToSpawnQueue(
                                        virtualPrefab,
                                        spawnPos,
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

                                if (!allowsAny && CountCharacterInventoryPrefabCapacity(actor.Inventory, virtualPrefab, spawnCond, key.Quality) <= 0)
                                {
                                    droppedAnyToFloor = true;
                                }

                                if (spawnedToBackpack) { placedAnyInBackpack = true; }
                                _pendingActorSpawns.Reserve(pendingOwnerId, spawnedPrefabId, 1, nowTime);
                                Entity.Spawner.AddItemToSpawnQueue(
                                    virtualPrefab,
                                    spawnTargetInv,
                                    condition: spawnCond,
                                    quality: key.Quality,
                                    onSpawned: spawned =>
                                    {
                                        _pendingActorSpawns.Release(pendingOwnerId, spawnedPrefabId, 1);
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
                string msgKey = droppedAnyToFloor
                    ? "xe.msg.extractedfloor"
                    : (placedAnyInBackpack ? "xe.msg.extractedbackpack" : "xe.msg.extracted");
                return XeCommandResult.Ok(moved, msgKey);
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
                    if (ItemTreeContainsEntityId(h, terminalId))
                    {
                        lastFailCode = XeResultCode.InvalidTarget;
                        continue;
                    }
                    if (!IsActorAllowedToDepositItem(actor!, h))
                    {
                        lastFailCode = XeResultCode.Unauthorized;
                        continue;
                    }
                    if (TryInsertItemIntoGrid(grid!.GridId, h, actor, excludeContainerId: terminalId, out var code))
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
                    using var charSlotSnap = XeInventorySnapshot.SnapshotSlot(charInv, i);
                    for (int si = 0; si < charSlotSnap.Count; si++)
                    {
                        var it = charSlotSnap[si];
                        if (it.Removed || IsProtectedQuickDepositItem(it)) { continue; }
                        candidateItems.Add(it);
                    }
                }

                for (int i = 0; i < candidateItems.Count; i++)
                {
                    var it = candidateItems[i];
                    if (it.Removed) { continue; }
                    if (ItemTreeContainsEntityId(it, terminalId))
                    {
                        lastFail = XeResultCode.InvalidTarget;
                        continue;
                    }
                    if (!IsActorAllowedToDepositItem(actor!, it))
                    {
                        lastFail = XeResultCode.Unauthorized;
                        continue;
                    }
                    if (TryInsertItemIntoGrid(grid!.GridId, it, actor, excludeContainerId: terminalId, out var code))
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
            => ExecuteDepositItemsCore(actor, terminalId, itemIds, excludeAllowCleanupCrates: false);

        /// <summary>
        /// Deposit path used by AI cleanup: never routes cleaned items back into portable
        /// <c>allowcleanup</c> crates (e.g. mediccrate / metalcrate), preventing crate &lt;-&gt; terminal loops.
        /// </summary>
        public XeCommandResult ExecuteCleanupDepositItems(Character? actor, ushort terminalId, IReadOnlyList<ushort> itemIds)
            => ExecuteDepositItemsCore(actor, terminalId, itemIds, excludeAllowCleanupCrates: true);

        private XeCommandResult ExecuteDepositItemsCore(
            Character? actor,
            ushort terminalId,
            IReadOnlyList<ushort> itemIds,
            bool excludeAllowCleanupCrates)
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
                    if (ItemTreeContainsEntityId(item, terminalId))
                    {
                        lastFail = XeResultCode.InvalidTarget;
                        continue;
                    }
                    if (!IsActorAllowedToDepositItem(actor!, item))
                    {
                        lastFail = XeResultCode.Unauthorized;
                        continue;
                    }

                    if (TryInsertItemIntoGrid(grid!.GridId, item, actor, excludeContainerId: terminalId, out var code, excludeAllowCleanupCrates: excludeAllowCleanupCrates))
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

        public IReadOnlyList<ushort> FindDrivesHoldingItem(Submarine? submarine, Identifier itemIdentifier, Character? actor = null)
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
                if (actor != null && !XeDebugMode.Enabled && !_boundNetwork.HasStoragePermission(actor, grid.GridId)) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(cellMc.Item, includingConnectedSubs: true, allowDifferentType: true)) { continue; }

                matchedKeys.Clear();
                cellMc.Cell.Store.CollectMatchingKeys(idFilter, exactQuality: null, matchedKeys);
                if (matchedKeys.Count > 0 && seenDrives.Add(cellMc.DriveId))
                {
                    drives.Add(cellMc.DriveId);
                }
            }

            return drives;
        }

        public void CollectVirtualCellItemIdentifiers(Submarine? submarine, HashSet<Identifier> outIdentifiers, Character? actor = null)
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
                if (actor != null && !XeDebugMode.Enabled && !_boundNetwork.HasStoragePermission(actor, grid.GridId)) { continue; }
                if (!submarine.IsEntityFoundOnThisSub(cellMc.Item, includingConnectedSubs: true, allowDifferentType: true)) { continue; }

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
                if (!submarine.IsEntityFoundOnThisSub(it, includingConnectedSubs: true, allowDifferentType: true)) { continue; }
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
            if (terminalId != 0 && _boundNetwork.GetGridForEntity(terminalId)?.GridId != gridId)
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

                            if (!mc.Cell.Store.TryExtractVaultMatching(
                                    key,
                                    r => MatchesConditionFilter(prefab, r.ConditionPercentage, r.SubItemCount, minCondition, requireNonEmpty),
                                    out var vaultRecord,
                                    skipIgnoredByAi: true))
                            {
                                break;
                            }

                            Item? restored = null;
                            try
                            {
                                restored = XeVaultSerializer.Restore(vaultRecord, actor.Submarine, actor.WorldPosition);
                            }
                            catch (System.IO.InvalidDataException ex)
                            {
                                XeLog.InvalidData("Vault AI extract restore", ex);
                                restored = null;
                            }
                            if (restored == null || restored.Removed)
                            {
                                if (!mc.Cell.Store.TryInsertVault(vaultRecord))
                                {
                                    XeLog.Error($"Vault AI rollback failed after restore error (cell={mc.CellId}, key={vaultRecord.Key.Identifier}).");
                                }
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

                if (allowVariants)
                {
                    var cur = prefab;
                    for (int depth = 0; depth < 8 && !cur.VariantOf.IsEmpty; depth++)
                    {
                        if (target == cur.VariantOf)
                        {
                            return true;
                        }
                        if (!ItemPrefab.Prefabs.TryGet(cur.VariantOf, out var parent) || parent == null || ReferenceEquals(parent, cur))
                        {
                            break;
                        }
                        cur = parent;
                    }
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
                if (inv == null) { continue; }
                if (inv.IsEmpty() && !XeExternalStorageRegistry.HasActiveExternalSlots(mc.Item)) { continue; }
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
    }
}
