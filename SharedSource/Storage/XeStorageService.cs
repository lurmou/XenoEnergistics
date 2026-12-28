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
        public const float MaxFallbackInteractDistance = Network.SubmarineBoundaryGuard.MaxInteractionDistance;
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

            // 2b. Start manual Fabricator pulls awaiting async ME-disk spawns
            ProcessPendingManualFabricatorStarts();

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
                ProcessDeconstructorAutoReturnTick();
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
                (selectedTerm.GetComponent<XeTerminalComponent>() != null ||
                 XeLinkerComponent.IsVanillaFabricator(selectedTerm) ||
                 XeLinkerComponent.IsVanillaDeconstructor(selectedTerm)) &&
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
