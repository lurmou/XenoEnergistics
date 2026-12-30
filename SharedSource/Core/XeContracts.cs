using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.Core
{
    public enum XeNetworkStatus
    {
        Offline = 0,
        Online = 1,
        NoPower = 2,
        NoBandwidth = 3,
        OutOfRange = 4
    }

    public enum XeBusRole
    {
        Storage = 0,
        BufferIn = 1,
        PickupOut = 2
    }

    public enum XeAccessMode
    {
        ReadWrite = 0,
        ReadOnly = 1,
        WriteOnly = 2
    }

    public enum XeLinkFailReason
    {
        None = 0,
        InvalidEntity = 1,
        NotSameTeam = 2,
        OutpostProtected = 3,
        OutOfRange = 4,
        MaxTargetsReached = 5,
        NoItemContainer = 6,
        AlreadyLinked = 7,
        NotLinked = 8
    }

    public enum XeResultCode
    {
        Ok = 0,
        Unauthorized = 1,
        OutOfRange = 2,
        NetworkOffline = 3,
        NoPower = 4,
        NoBandwidth = 5,
        ContainerFull = 6,
        ItemNotFound = 7,
        NoMatchingBus = 8,
        AccessDenied = 9,
        InvalidTarget = 10,
        CharacterIncapacitated = 11,
        CellCannotStoreItem = 12,
        NoCompatibleMachine = 13,
        MissingIngredients = 14,
        QueueFull = 15,
        RecipeLocked = 16,
        NotDeconstructable = 17,
        OutOfWirelessRange = 18,
        PermissionDenied = 19,
        ItemNotEmpty = 20,
        RuleConflict = 21,
        RuleLimitReached = 22
    }

    public enum XeMachineKind
    {
        AutoAssembler = 0,
        VanillaFabricator = 1,
        VanillaDeconstructor = 2,
        AutoDeconstructor = 3
    }

    public enum XeCancelJobAction
    {
        CancelOne = 0,
        CancelAll = 1,
        EjectOutput = 2
    }

    public enum XeAutoRuleKind
    {
        MaintainStock = 0,
        AutoRefill = 1,
        AutoDeconstruct = 2
    }

    public enum XeAutoRuleAction
    {
        Upsert = 0,
        Remove = 1,
        ToggleEnabled = 2,
        SetAutoRefillEmpty = 3,
        SetAutoRefillThreshold = 4
    }

    public enum XeAutoRuleStatus
    {
        Satisfied = 0,
        Active = 1,
        MissingMaterials = 2,
        NoMachine = 3,
        Disabled = 4,
        Conflict = 5
    }

    public enum XeEmitterOutputMode
    {
        BelowThreshold = 0,
        AboveOrEqual = 1,
        ExactCount = 2
    }

    public enum XeJobKind
    {
        Craft = 0,
        Deconstruct = 1
    }

    public enum XeJobState
    {
        Queued = 0,
        Staging = 1,
        Running = 2,
        Collecting = 3,
        WaitingStorage = 4,
        WaitingPower = 5,
        Completed = 6,
        Cancelled = 7,
        Failed = 8
    }

    public sealed class XeMachinePullRequest
    {
        public IReadOnlyList<Identifier> AcceptedIdentifiers { get; init; } = Array.Empty<Identifier>();
        public int Amount { get; init; }
        public float MinCondition { get; init; }
        public float MaxCondition { get; init; } = 1f;
        public int? ExactQuality { get; init; }
        public string? ExactVariantKey { get; init; }
        public Identifier PreferredIdentifier { get; init; }
        public bool PreferLowestCondition { get; init; }
    }

    [NetworkSerialize]
    public struct XeItemKey : INetSerializableStruct, IEquatable<XeItemKey>
    {
        [NetworkSerialize]
        public Identifier Identifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public string VariantKey;

        public string NormalizedVariantKey => VariantKey ?? string.Empty;
        public bool HasVariant => !string.IsNullOrEmpty(VariantKey);

        public XeItemKey(Identifier identifier, int quality = 0, string? variantKey = null)
        {
            Identifier = identifier;
            Quality = quality;
            VariantKey = string.IsNullOrEmpty(variantKey) ? string.Empty : variantKey;
        }

        public bool Equals(XeItemKey other) =>
            Identifier == other.Identifier &&
            Quality == other.Quality &&
            string.Equals(NormalizedVariantKey, other.NormalizedVariantKey, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is XeItemKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Identifier, Quality, NormalizedVariantKey);

        public static bool operator ==(XeItemKey left, XeItemKey right) => left.Equals(right);

        public static bool operator !=(XeItemKey left, XeItemKey right) => !left.Equals(right);

        public override string ToString() => HasVariant ? $"{Identifier} (Q{Quality}, {VariantKey})" : $"{Identifier} (Q{Quality})";
    }

    public sealed class XeAggregatedEntry
    {
        public XeItemKey Key { get; }
        public int UsableCount { get; set; }
        public int DegradedCount { get; set; }
        public int MaxStackSize { get; set; }
        public Identifier VariantItemId { get; set; }
        public int AmmoCount { get; set; }
        public int AmmoCapacity { get; set; }
        public float AmmoFillPct { get; set; }
        public string PayloadSummary { get; set; }
        public bool IsAiLocked { get; set; }

        public int TotalCount => UsableCount + DegradedCount;
        public bool HasAmmoTelemetry => AmmoCapacity > 0 || AmmoFillPct >= 0f;

        public XeAggregatedEntry(
            XeItemKey key,
            int usableCount = 0,
            int degradedCount = 0,
            int maxStackSize = 1,
            Identifier variantItemId = default,
            int ammoCount = -1,
            int ammoCapacity = 0,
            float ammoFillPct = -1f,
            string? payloadSummary = null,
            bool isAiLocked = false)
        {
            Key = key;
            UsableCount = usableCount;
            DegradedCount = degradedCount;
            MaxStackSize = Math.Max(1, maxStackSize);
            VariantItemId = variantItemId;
            AmmoCount = ammoCount;
            AmmoCapacity = ammoCapacity;
            AmmoFillPct = ammoFillPct;
            PayloadSummary = payloadSummary ?? string.Empty;
            IsAiLocked = isAiLocked;
        }
    }

    public sealed class XeBusConfig
    {
        public int Priority { get; set; }
        public XeBusRole Role { get; set; } = XeBusRole.Storage;
        public XeAccessMode AccessMode { get; set; } = XeAccessMode.ReadWrite;
        public string AllowTags { get; set; } = string.Empty;
        public string DenyTags { get; set; } = string.Empty;
        public bool EvictEmptyItems { get; set; }
        public bool AutoCraftMissing { get; set; }
        public string StockQuota { get; set; } = string.Empty;
        public string KeepList { get; set; } = string.Empty;
        public bool InvertKeepList { get; set; }
        public bool AutoReclaimExcess { get; set; }
        public bool ReclaimUnlisted { get; set; }
        public bool RestockFromCellsOnly { get; set; }
        public bool AllowLockedAutomation { get; set; }

        public XeBusConfig Clone()
        {
            return new XeBusConfig
            {
                Priority = Priority,
                Role = Role,
                AccessMode = AccessMode,
                AllowTags = AllowTags ?? string.Empty,
                DenyTags = DenyTags ?? string.Empty,
                EvictEmptyItems = EvictEmptyItems,
                AutoCraftMissing = AutoCraftMissing,
                StockQuota = StockQuota ?? string.Empty,
                KeepList = KeepList ?? string.Empty,
                InvertKeepList = InvertKeepList,
                AutoReclaimExcess = AutoReclaimExcess,
                ReclaimUnlisted = ReclaimUnlisted,
                RestockFromCellsOnly = RestockFromCellsOnly,
                AllowLockedAutomation = AllowLockedAutomation
            };
        }

        public string ToSignature()
        {
            return $"{Priority}:{(int)Role}:{(int)AccessMode}:{EvictEmptyItems}:{AutoCraftMissing}:{InvertKeepList}:{AutoReclaimExcess}:{ReclaimUnlisted}:{RestockFromCellsOnly}:{AllowLockedAutomation}:{AllowTags ?? ""}|{DenyTags ?? ""}|{StockQuota ?? ""}|{KeepList ?? ""}";
        }
    }

    public sealed class XeDriveConfig
    {
        public int Priority { get; set; }
        public XeAccessMode AccessMode { get; set; } = XeAccessMode.ReadWrite;
        public string AllowTags { get; set; } = string.Empty;
        public string DenyTags { get; set; } = string.Empty;

        public XeDriveConfig Clone()
        {
            return new XeDriveConfig
            {
                Priority = Priority,
                AccessMode = AccessMode,
                AllowTags = AllowTags ?? string.Empty,
                DenyTags = DenyTags ?? string.Empty
            };
        }

        public string ToSignature()
        {
            return $"{Priority}:{(int)AccessMode}:{AllowTags ?? ""}|{DenyTags ?? ""}";
        }
    }

    public sealed class XeControllerConfig
    {
        public string StorageIdTags { get; set; } = string.Empty;
        public string AdminIdTags { get; set; } = string.Empty;
        public string CraftIdTags { get; set; } = string.Empty;
        public float RestartDelaySeconds { get; set; } = 5f;
        public bool AutoReturnDeconOutput { get; set; } = true;
        public int PowerGridAnchorId { get; set; }

        public XeControllerConfig Clone()
        {
            return new XeControllerConfig
            {
                StorageIdTags = StorageIdTags ?? string.Empty,
                AdminIdTags = AdminIdTags ?? string.Empty,
                CraftIdTags = CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(RestartDelaySeconds, 0f, 30f),
                AutoReturnDeconOutput = AutoReturnDeconOutput,
                PowerGridAnchorId = PowerGridAnchorId
            };
        }
    }

    public sealed class XeGridSnapshot
    {
        public ushort GridId { get; set; }
        public ushort ControllerId { get; set; }
        public CharacterTeamType TeamId { get; set; }
        public XeNetworkStatus Status { get; set; }
        public int BandwidthUsed { get; set; }
        public int BandwidthMax { get; set; }
        public int OnlineNodeCount { get; set; }
        public int LinkedCabinetCount { get; set; }
        public int UsedSlots { get; set; }
        public int TotalSlots { get; set; }
        public IReadOnlyList<ushort> NodeEntityIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineControllerIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineDriveIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineAssemblerIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineFabricatorIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineDeconstructorIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineWirelessApIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineWirelessBridgeIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlinePowerHubIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> LinkedContainerIds { get; set; } = Array.Empty<ushort>();
        public string StorageIdTags { get; set; } = string.Empty;
        public string AdminIdTags { get; set; } = string.Empty;
        public string CraftIdTags { get; set; } = string.Empty;
        public bool IsDebugGrid { get; set; }

        public bool IsOnline => Status == XeNetworkStatus.Online;
    }

    public readonly struct XeCommandResult
    {
        public bool Success { get; }
        public XeResultCode Code { get; }
        public int MovedCount { get; }
        public string MessageKey { get; }

        public XeCommandResult(bool success, XeResultCode code, int movedCount = 0, string messageKey = "")
        {
            Success = success;
            Code = code;
            MovedCount = movedCount;
            MessageKey = messageKey ?? string.Empty;
        }

        public static XeCommandResult Ok(int movedCount = 0, string messageKey = "")
            => new(true, XeResultCode.Ok, movedCount, messageKey);

        public static XeCommandResult Fail(XeResultCode code, string messageKey = "")
            => new(false, code, 0, messageKey);
    }

    public readonly struct XeStorageCapacity
    {
        public int UsedSlots { get; }
        public int TotalSlots { get; }
        public int LinkedCabinetCount { get; }
        public int UsedBytes { get; }
        public int TotalBytes { get; }
        public int MountedCellCount { get; }

        public XeStorageCapacity(
            int usedSlots,
            int totalSlots,
            int linkedCabinetCount,
            int usedBytes = 0,
            int totalBytes = 0,
            int mountedCellCount = 0)
        {
            UsedSlots = usedSlots;
            TotalSlots = totalSlots;
            LinkedCabinetCount = linkedCabinetCount;
            UsedBytes = usedBytes;
            TotalBytes = totalBytes;
            MountedCellCount = mountedCellCount;
        }
    }

    public interface INetworkService
    {
        event Action<ushort>? OnGridTopologyChanged;
        event Action<ushort, ushort, bool>? OnDynamicLinkChanged;
        event Action<ushort, int>? OnWirelessBridgeConfigSynced;
        event Action<ushort, string>? OnDisplayConfigSynced;
        event Action<ushort, int, float, float>? OnPowerHubModeSynced;
        event Action<ushort, XeControllerConfig>? OnControllerConfigSynced;

        void MarkTopologyDirty();
        void MarkNormalMachinesDirty();
        void MarkTopologyDirty(ushort entityId);
        void TickTopology(float deltaTime);
        void FlushTopologyIfDirty();

        XeGridSnapshot? GetGridForEntity(ushort entityId);
        XeGridSnapshot? GetGridById(ushort gridId);
        XeGridSnapshot? ResolveGridForTerminal(ushort terminalId, Character? actor = null);
        bool IsNodeOnline(ushort entityId);
        bool HasWirelessPower(ushort entityId);
        float GetWirelessPowerVoltage(ushort entityId);
        IReadOnlyList<XeGridSnapshot> GetAllGrids();

        bool HasStoragePermission(Character? actor, ushort gridId);
        bool HasAdminPermission(Character? actor, ushort gridId);
        bool HasCraftPermission(Character? actor, ushort gridId);
        XeCommandResult ExecuteUpdateControllerConfig(Character? actor, ushort controllerId, XeControllerConfig config);
        XeCommandResult ExecuteUpdateWirelessBridgeConfig(Character? actor, ushort bridgeId, int channel);
        XeCommandResult ExecuteUpdateDisplayConfig(Character? actor, ushort panelId, XenoEnergistics.Display.XeDisplayConfig config);
        XeCommandResult ExecuteToggleDisplaySwitch(Character? actor, ushort panelId, int channel, bool? explicitState);
        XeCommandResult ExecuteUpdatePowerHubMode(Character? actor, ushort hubId, XenoEnergistics.Power.XePowerHubMode mode, float reserveRatio = -1f, float chargeRateLimitRatio = -1f);

        bool TryLinkBusToContainer(ushort busId, ushort containerItemId, out XeLinkFailReason reason);
        bool TryUnlinkBusFromContainer(ushort busId, ushort containerItemId);
        bool CanLinkBusToContainer(ushort busId, ushort containerItemId, out XeLinkFailReason reason);
        XeCommandResult ExecuteBulkContainerLink(Character? actor, ushort terminalId, bool linkAll);

        IReadOnlyList<ushort> GetLinkedContainers(ushort busId);
        IReadOnlyList<ushort> GetBusesForContainer(ushort containerItemId);
        bool IsContainerManaged(ushort containerItemId);
        bool TryGetPrimaryHostForContainer(ushort containerItemId, out ushort hostId);
        bool IsFabricatorManaged(ushort fabricatorItemId);
        IReadOnlyList<(ushort BusId, ushort ContainerItemId)> GetAllActiveDynamicLinks();

        void ApplyRemoteLinkDelta(ushort busId, ushort containerItemId, bool isLinked);
        void ApplyRemoteFullLinkSync(IReadOnlyList<(ushort BusId, ushort ContainerItemId)> links);

        bool CanInteractWithEntity(Character? character, ushort entityId);
        bool CanInteractWithDisplayCluster(Character? actor, ushort masterId, ushort panelId);
        double AverageTickMicros { get; }

        void Reset();
    }

    public interface IStorageService
    {
        event Action<ulong, XeNetTerminalSnapshot>? OnTerminalSnapshotReady;
        event Action<ulong, XeNetTerminalDelta>? OnTerminalDeltaReady;
        event Action<ushort, XeBusConfig, IReadOnlyList<ushort>>? OnBusConfigSynced;
        event Action<ushort, XeDriveConfig>? OnDriveConfigSynced;

        void OnItemRemoved(Item item);
        void OnDriveBayInventoryChanged(ushort driveId);
        void FlushTick(float deltaTime);

        IReadOnlyList<XeAggregatedEntry> GetAggregatedEntries(ushort gridId);
        IReadOnlyList<XeAggregatedEntry> GetEmergencyColdStartEntries(ushort terminalId);
        XeStorageCapacity GetGridCapacity(ushort gridId);
        int GetGridInventoryVersion(ushort gridId);

        XeCommandResult ExecuteExtract(Character? actor, ushort terminalId, XeItemKey key, int count);
        XeCommandResult ExecuteDepositHeldItem(Character? actor, ushort terminalId);
        XeCommandResult ExecuteQuickDeposit(Character? actor, ushort terminalId);
        XeCommandResult ExecuteDepositItems(Character? actor, ushort terminalId, IReadOnlyList<ushort> itemIds);
        XeCommandResult ExecuteSortContainers(Character? actor, ushort terminalId);
        XeCommandResult ExecuteImportCabinetsToDrives(Character? actor, ushort terminalId);
        XeCommandResult ExecuteUnpackContainers(Character? actor, ushort terminalId, IReadOnlyList<ushort> containerItemIds);
        XeCommandResult ExecuteToggleAiLock(Character? actor, ushort terminalId, XeItemKey key);
        XeCommandResult ExecutePurgeMissingItem(Character? actor, ushort terminalId, XeItemKey key);
        bool IsKeyAiLocked(ushort gridId, XeItemKey key);
        int VacuumContainerIntoGrid(ushort gridId, Item sourceContainer, Character? actor, out int remainingCount, out XeResultCode lastFailCode);
        XeCommandResult ExecuteUpdateBusConfig(Character? actor, ushort busId, XeBusConfig config);
        XeCommandResult ExecuteAutoZoneBus(Character? actor, ushort busId);
        XeCommandResult ExecuteBulkAutoZone(Character? actor, ushort terminalId);
        XeCommandResult ExecuteRebalanceCabinet(Character? actor, ushort busId);
        XeCommandResult ExecuteUpdateDriveConfig(Character? actor, ushort driveId, XeDriveConfig config);
        XeCommandResult ExecutePullFabricatorIngredients(Character? actor, ushort fabricatorItemId, uint recipeHash, int cycles, bool autoStart = false);

        XeBusConfig? GetBusConfig(ushort busId);
        XeDriveConfig? GetDriveConfig(ushort driveId);
        IReadOnlyList<ushort> FindContainersHoldingItem(ushort gridId, XeItemKey key, int maxResults = 8);
        IReadOnlyList<ushort> FindDrivesHoldingItem(Submarine? submarine, Identifier itemIdentifier, Character? actor = null);
        void CollectVirtualCellItemIdentifiers(Submarine? submarine, HashSet<Identifier> outIdentifiers, Character? actor = null);
        bool TryFindVirtualMatchForAi(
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
            out bool isWireless);
        bool TryExtractVirtualForAi(
            ushort gridId,
            ushort terminalId,
            Character actor,
            XeItemKey key,
            float minCondition,
            bool requireNonEmpty,
            Action<Item?> onSpawned);
        IReadOnlyList<ushort> GetVirtualDebugContainers(ushort gridId);
        bool CanActorAccessBusViaTerminal(Character? actor, ushort busId);
        bool CanActorAccessDriveViaTerminal(Character? actor, ushort driveId);
        bool CanActorAccessEntityViaTerminal(Character? actor, ushort entityId);
        XeCommandResult ExecuteReturnDeconstructorOutput(Character? actor, ushort deconstructorId);
        XeCommandResult ExecuteReturnFabricatorInput(Character? actor, ushort fabricatorId);

        Dictionary<Identifier, int> GetUsableItemCountsByIdentifier(ushort gridId, bool excludeAiLocked = false);
        Dictionary<Identifier, int> GetTotalItemCountsByIdentifier(ushort gridId, bool excludeAiLocked = false);
        Dictionary<Identifier, int> GetPickupOutAutoCraftDeficits(ushort gridId);
        int CountItemsMatchingCondition(ushort gridId, Identifier identifier, float minCondition, float maxCondition, bool excludeAiLocked = false);
        Dictionary<(Identifier Id, int MinCondPermille, int MaxCondPermille), int> CountItemsMatchingConditionsBatch(
            ushort gridId,
            IReadOnlyList<(Identifier Id, float MinCondition, float MaxCondition, int MinCondPermille, int MaxCondPermille)> queries,
            IReadOnlyDictionary<Identifier, int> totalStock,
            bool excludeAiLocked = false);
        int GetSafeDeconstructableCount(ushort gridId, XeItemKey key);
        string? LastPullFailureReason { get; }
        bool LastPullFailedDueToLockedContainer { get; }
        bool TryPullItemsForMachine(
            ushort gridId,
            IReadOnlyList<XeMachinePullRequest> requests,
            Inventory targetInventory,
            out int immediateMoved,
            out int pendingVirtualSpawns,
            Func<bool>? isStillValid = null,
            Character? actor = null,
            bool respectAiLock = true);
        bool TryDepositMachineOutput(ushort gridId, Item item, out XeResultCode failCode);
        bool CanGridPotentiallyStoreItem(ushort gridId, Item item);
        bool CanGridPotentiallyStorePrefab(ushort gridId, ItemPrefab prefab);
        bool TryExtractOneForBenchmark(
            ushort gridId,
            XeItemKey key,
            Submarine? sub,
            Microsoft.Xna.Framework.Vector2 worldPos,
            out Item? extractedItem,
            out bool fromVault);

        void SetTerminalViewer(ulong clientKey, ushort terminalId, bool isViewing);
        void RemoveViewer(ulong clientKey);

        void Reset();
    }

    public interface IAutomationService
    {
        event Action<ushort, bool>? OnAssemblerActiveChanged;
        void FlushTick(float deltaTime);
        void OnItemRemoved(Item item);
        XeCommandResult ExecuteCraftOrder(Character? actor, ushort terminalId, uint recipeHash, Identifier targetId, int count, bool autoCraftSubItems);
        XeCommandResult ExecuteDeconstructOrder(Character? actor, ushort terminalId, XeItemKey key, int count);
        XeCommandResult ExecuteCancelJob(Character? actor, ushort terminalId, int jobId);
        XeCommandResult ExecuteCancelAllJobs(Character? actor, ushort terminalId);
        XeCommandResult ExecuteEjectJobOutput(Character? actor, ushort terminalId, int jobId);
        XeCommandResult ExecuteAutoRuleUpdate(Character? actor, XeNetAutoRuleUpdateRequest req);
        XeNetAutomationStateSync BuildAutomationState(ushort terminalId);
        IReadOnlySet<Identifier> GetGridSupportedFabricatorIds(ushort gridId);
        bool IsMachineBusyByAutomation(ushort machineId);
        int GetActiveJobCount(ushort gridId);
        IReadOnlyList<string> GetActiveJobBriefs(ushort gridId, int maxEntries = 5);
        IReadOnlyList<string> GetActiveJobDiagnostics(ushort gridId);
        void Reset();
    }

    /// <summary>
    /// Static service registry populated by XeRuntime during plugin initialization and cleared on Dispose.
    /// </summary>
    public static class XeServices
    {
        public static INetworkService? Network { get; internal set; }
        public static IStorageService? Storage { get; internal set; }
        public static IAutomationService? Automation { get; internal set; }

        internal static void Clear()
        {
            Network = null;
            Storage = null;
            Automation = null;
        }
    }

    /// <summary>
    /// Unified command bus used by UI and server/client transports.
    /// Executes locally in singleplayer / server authority; delegates to client transport hooks on MP clients.
    /// </summary>
    public static class XeCommandBus
    {
        public static Action<ushort, bool>? ClientSendTerminalInterest;
        public static Action<XeNetTerminalAction>? ClientSendTerminalAction;
        public static Action<XeNetBusConfigUpdate>? ClientSendBusConfigUpdate;
        public static Action<ushort, ushort>? ClientSendBusAutoZone;
        public static Action<ushort, ushort>? ClientSendBusRebalance;
        public static Action<ushort, ushort, bool, ushort>? ClientSendLinkAction;
        public static Action<ushort>? ClientSendGridDirectoryRequest;
        public static Action<ushort, XeItemKey>? ClientSendLocateItem;
        public static Action<XeNetDriveConfigUpdate>? ClientSendDriveConfigUpdate;
        public static Action<XeNetControllerConfigUpdate>? ClientSendControllerConfigUpdate;
        public static Action<XeNetWirelessBridgeConfigUpdate>? ClientSendWirelessBridgeConfigUpdate;
        public static Action<ushort, bool>? ClientSendAutomationStateRequest;
        public static Action<XeNetCraftOrderRequest>? ClientSendCraftOrder;
        public static Action<XeNetDeconstructOrderRequest>? ClientSendDeconstructOrder;
        public static Action<ushort, int, XeCancelJobAction>? ClientSendCancelJob;
        public static Action<XeNetAutoRuleUpdateRequest>? ClientSendAutoRuleUpdate;
        public static Action<XeNetFabricatorPullRequest>? ClientSendFabricatorPull;
        public static Action<XeNetDeconReturnOutputRequest>? ClientSendDeconReturnOutput;
        public static Action<XeNetFabReturnInputRequest>? ClientSendFabReturnInput;
        public static Action<XeNetDisplayConfigUpdate>? ClientSendDisplayConfigUpdate;
        public static Action<XeNetDisplaySwitchToggle>? ClientSendDisplaySwitchToggle;
        public static Action<XeNetVanillaDisplayBindUpdate>? ClientSendVanillaDisplayBindUpdate;
        public static Action<XeNetDisplayDirectoryRequest>? ClientSendDisplayDirectoryRequest;
        public static Action<XeNetPowerHubModeUpdate>? ClientSendPowerHubModeUpdate;
        public static Action<XeNetWirelessPowerEnrollUpdate>? ClientSendWirelessPowerEnrollUpdate;
        public static Action<XeNetPackFixtureRequest>? ClientSendPackFixture;
        public static Action<XeNetDeployFixtureRequest>? ClientSendDeployFixture;
        public static Action<XeNetHudTelemetrySubscribe>? ClientSendHudTelemetrySubscribe;
        public static Action<XeNetTerminalPresetUpdate>? ClientSendTerminalPresetUpdate;
        public static Action<XeNetFloorCollectorScanRequest>? ClientSendFloorCollectorScanRequest;
        public static Action<XeNetFloorCollectorCollectRequest>? ClientSendFloorCollectorCollectRequest;
        public static Action<XeNetDockTransferStatusRequest>? ClientSendDockTransferStatusRequest;
        public static Action<XeNetDockTransferExecuteRequest>? ClientSendDockTransferExecuteRequest;
        public static Action<Identifier>? ClientSendStoreDeliverToXeIntent;
        public static Action<bool>? ClientSendStoreVirtualStockRequest;
        public static Action<Identifier, bool>? ClientSendStatusMonitorSearchRequest;
        public static Action<XeNetApiExtractItemRequest>? ClientSendApiExtractRequest;

        public static event Action<ushort, XeCommandResult>? OnCommandFeedback;
        public static event Action<XeNetGridDirectorySync>? OnGridDirectoryReady;
        public static event Action<XeNetLocateResult>? OnLocateResult;
        public static event Action<XeNetAutomationStateSync>? OnAutomationStateReady;
        public static event Action<ushort, List<XenoEnergistics.Display.XeDisplayDirectoryEntry>>? OnDisplayDirectoryReady;
        public static event Action<ushort, string, string>? OnTerminalPresetSynced;
        public static event Action<XeNetFloorCollectorScanResult>? OnFloorCollectorScanReady;
        public static event Action<XeNetDockTransferStatus>? OnDockTransferStatusReady;
        public static event Action<XeNetStatusMonitorSearchResult>? OnStatusMonitorSearchReady;

        public static void NotifyStatusMonitorSearchReady(XeNetStatusMonitorSearchResult result)
        {
            OnStatusMonitorSearchReady?.Invoke(result);
        }

        public static void NotifyDockTransferStatusReady(XeNetDockTransferStatus status)
        {
            OnDockTransferStatusReady?.Invoke(status);
        }

        public static void RequestDockTransferStatus(ushort terminalId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
#if CLIENT
                actor ??= Character.Controlled;
#endif
                var res = XenoEnergistics.Network.XeDockTransferService.InspectDockStatus(terminalId, actor);
                NotifyDockTransferStatusReady(res);
            }
            else
            {
                ClientSendDockTransferStatusRequest?.Invoke(new XeNetDockTransferStatusRequest
                {
                    TerminalId = terminalId
                });
            }
        }

        public static void RequestDockTransferExecute(ushort terminalId, XeDockSyncMode mode, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
#if CLIENT
                actor ??= Character.Controlled;
#endif
                var res = XenoEnergistics.Network.XeDockTransferService.ExecuteDockSync(actor, terminalId, mode);
                NotifyFeedback(terminalId, res);
                RequestDockTransferStatus(terminalId, actor);
            }
            else
            {
                ClientSendDockTransferExecuteRequest?.Invoke(new XeNetDockTransferExecuteRequest
                {
                    TerminalId = terminalId,
                    Mode = (byte)mode
                });
            }
        }

        public static void NotifyFloorCollectorScanReady(XeNetFloorCollectorScanResult result)
        {
            OnFloorCollectorScanReady?.Invoke(result);
        }

        public static void RequestFloorCollectorScan(ushort terminalId, byte categoryMask, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
#if CLIENT
                actor ??= Character.Controlled;
#endif
                var res = XenoEnergistics.Storage.XeFloorCollectorService.ScanLooseItems(
                    terminalId,
                    actor,
                    (XenoEnergistics.Storage.XeFloorCollectorCategory)categoryMask);
                NotifyFloorCollectorScanReady(res);
            }
            else
            {
                ClientSendFloorCollectorScanRequest?.Invoke(new XeNetFloorCollectorScanRequest
                {
                    TerminalId = terminalId,
                    CategoryMask = categoryMask
                });
            }
        }

        public static void RequestFloorCollectorCollect(ushort terminalId, byte categoryMask, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
#if CLIENT
                actor ??= Character.Controlled;
#endif
                var res = XenoEnergistics.Storage.XeFloorCollectorService.ExecuteCollect(
                    actor,
                    terminalId,
                    (XenoEnergistics.Storage.XeFloorCollectorCategory)categoryMask);
                NotifyFeedback(terminalId, res);
                RequestFloorCollectorScan(terminalId, categoryMask, actor);
            }
            else
            {
                ClientSendFloorCollectorCollectRequest?.Invoke(new XeNetFloorCollectorCollectRequest
                {
                    TerminalId = terminalId,
                    CategoryMask = categoryMask
                });
            }
        }

        public static void NotifyTerminalPresetSynced(ushort terminalId, string defaultOpenFilter, string pinnedFilterIds)
        {
            OnTerminalPresetSynced?.Invoke(terminalId, defaultOpenFilter ?? string.Empty, pinnedFilterIds ?? string.Empty);
        }

        public static void RequestUpdateTerminalPreset(ushort terminalId, string defaultOpenFilter, string pinnedFilterIds, Character? actor = null, ushort sourceEntityId = 0)
        {
            string normFilter = Barotrauma.Items.Components.XeTerminalComponent.NormalizeDefaultOpenFilter(defaultOpenFilter);
            string normPinned = Barotrauma.Items.Components.XeTerminalComponent.NormalizePinnedFilterIds(pinnedFilterIds);
            if (Authority.IsServerAuthority)
            {
                ushort reachEntityId = sourceEntityId != 0 ? sourceEntityId : terminalId;
                if (actor != null)
                {
                    if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                    {
                        NotifyFeedback(reachEntityId, XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated"));
                        return;
                    }
                    if (XeServices.Network != null)
                    {
                        if (!XeServices.Network.CanInteractWithEntity(actor, reachEntityId))
                        {
                            NotifyFeedback(reachEntityId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized"));
                            return;
                        }
                        var pGrid = XeServices.Network.ResolveGridForTerminal(terminalId, actor);
                        if (sourceEntityId != 0)
                        {
                            var srcGrid = XeServices.Network.ResolveGridForTerminal(sourceEntityId, actor);
                            if (srcGrid == null || pGrid == null || srcGrid.GridId != pGrid.GridId)
                            {
                                NotifyFeedback(reachEntityId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized"));
                                return;
                            }
                        }
                        if (pGrid != null && !XeServices.Network.HasStoragePermission(actor, pGrid.GridId))
                        {
                            NotifyFeedback(reachEntityId, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                            return;
                        }
                    }
                }
                if (Entity.FindEntityByID(terminalId) is Item item &&
                    !item.Removed &&
                    item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is { } term)
                {
                    term.DefaultOpenFilter = normFilter;
                    term.PinnedFilterIds = normPinned;
                    NotifyTerminalPresetSynced(terminalId, normFilter, normPinned);
                }
            }
            else
            {
                ClientSendTerminalPresetUpdate?.Invoke(new XeNetTerminalPresetUpdate
                {
                    TerminalId = terminalId,
                    DefaultOpenFilter = normFilter,
                    PinnedFilterIds = normPinned,
                    SourceEntityId = sourceEntityId
                });
            }
        }

        public static void NotifyFeedback(ushort entityId, XeCommandResult result)
        {
            OnCommandFeedback?.Invoke(entityId, result);
        }

        public static void NotifyGridDirectory(XeNetGridDirectorySync directory)
        {
            OnGridDirectoryReady?.Invoke(directory);
        }

        public static void NotifyLocateResult(XeNetLocateResult result)
        {
            OnLocateResult?.Invoke(result);
        }

        public static void NotifyAutomationState(XeNetAutomationStateSync state)
        {
            OnAutomationStateReady?.Invoke(state);
        }

        public static void NotifyDisplayDirectory(ushort requestEntityId, List<XenoEnergistics.Display.XeDisplayDirectoryEntry> entries)
        {
            OnDisplayDirectoryReady?.Invoke(requestEntityId, entries);
        }

        public static void RequestUpdateDisplayConfig(ushort panelId, XenoEnergistics.Display.XeDisplayConfig config, Character? actor = null)
        {
            if (panelId == 0 || config == null) { return; }
            ushort masterId = XenoEnergistics.Display.XeDisplayClusterManager.ResolveMasterPanelId(panelId);
            string json = XenoEnergistics.Display.XeDisplayConfigCodec.Serialize(config);
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                var res = XeServices.Network.ExecuteUpdateDisplayConfig(actor, masterId, config);
                NotifyFeedback(masterId, res);
                if (panelId != masterId) { NotifyFeedback(panelId, res); }
            }
            else
            {
                ClientSendDisplayConfigUpdate?.Invoke(new XeNetDisplayConfigUpdate
                {
                    PanelId = masterId,
                    ConfigJson = json
                });
            }
        }

        public static void RequestToggleDisplaySwitch(ushort panelId, int channel, bool? explicitState = null, Character? actor = null)
        {
            if (panelId == 0) { return; }
            ushort masterId = XenoEnergistics.Display.XeDisplayClusterManager.ResolveMasterPanelId(panelId);
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                var res = XeServices.Network.ExecuteToggleDisplaySwitch(actor, masterId, channel, explicitState);
                NotifyFeedback(masterId, res);
            }
            else
            {
                ClientSendDisplaySwitchToggle?.Invoke(new XeNetDisplaySwitchToggle
                {
                    MasterPanelId = masterId,
                    Channel = channel == 2 ? 2 : 1,
                    HasExplicit = explicitState.HasValue,
                    ExplicitState = explicitState ?? false
                });
            }
        }

        public static void RequestVanillaDisplayBind(ushort displayItemId, bool unbind, XenoEnergistics.Display.XeVanillaDisplayBinding? binding, Character? actor = null)
        {
            if (displayItemId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                var res = XenoEnergistics.Display.XeVanillaDisplayService.ExecuteBindOrUnbind(actor, displayItemId, unbind, binding);
                NotifyFeedback(displayItemId, res);
            }
            else
            {
                ClientSendVanillaDisplayBindUpdate?.Invoke(new XeNetVanillaDisplayBindUpdate
                {
                    DisplayItemId = displayItemId,
                    Unbind = unbind,
                    BindingJson = binding != null ? XenoEnergistics.Display.XeVanillaDisplayCodec.SerializeBinding(binding) : string.Empty
                });
            }
        }

        public static void RequestHudTelemetrySubscribe(bool enabled, string watchedItemsCsv)
        {
            if (Authority.IsServerAuthority) { return; }
            ClientSendHudTelemetrySubscribe?.Invoke(new XeNetHudTelemetrySubscribe
            {
                Enabled = enabled,
                WatchedItemsCsv = watchedItemsCsv ?? string.Empty
            });
        }

        public static void RequestDisplayDirectory(ushort requestEntityId)
        {
            if (requestEntityId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                NotifyDisplayDirectory(requestEntityId, BuildDisplayDirectory(requestEntityId));
            }
            else
            {
                ClientSendDisplayDirectoryRequest?.Invoke(new XeNetDisplayDirectoryRequest
                {
                    RequestEntityId = requestEntityId
                });
            }
        }

        public static List<XenoEnergistics.Display.XeDisplayDirectoryEntry> BuildDisplayDirectory(ushort requestEntityId)
        {
            var entries = new List<XenoEnergistics.Display.XeDisplayDirectoryEntry>();
            var requestItem = Entity.FindEntityByID(requestEntityId) as Item;
            var sub = requestItem?.Submarine;

            var clusters = XenoEnergistics.Display.XeDisplayClusterManager.GetAllClusters();
            for (int i = 0; i < clusters.Count; i++)
            {
                var c = clusters[i];
                if (c.MasterEntityId == requestEntityId) { continue; }
                if (Entity.FindEntityByID(c.MasterEntityId) is not Item mItem || mItem.Removed) { continue; }
                if (sub != null && mItem.Submarine != sub) { continue; }
                var comp = mItem.GetComponent<Barotrauma.Items.Components.XeDisplayPanelComponent>();
                if (comp == null) { continue; }
                var cfg = comp.GetConfigSnapshot();
                string title = string.IsNullOrWhiteSpace(cfg.DisplayName) ? $"XE #{c.MasterEntityId}" : cfg.DisplayName;
                string room = mItem.CurrentHull?.DisplayName?.Value ?? string.Empty;
                entries.Add(new XenoEnergistics.Display.XeDisplayDirectoryEntry
                {
                    EntityId = c.MasterEntityId,
                    IsVanillaDisplay = false,
                    Label = string.IsNullOrEmpty(room) ? $"{title} ({c.TilesWide}x{c.TilesHigh})" : $"{title} [{room}] ({c.TilesWide}x{c.TilesHigh})",
                    Summary = $"{cfg.Widgets.Count} widgets",
                    PayloadJson = XenoEnergistics.Display.XeDisplayConfigCodec.Serialize(cfg)
                });
            }

            var vanilla = XenoEnergistics.Display.XeVanillaDisplayService.GetAllBindingsSnapshot();
            for (int i = 0; i < vanilla.Count; i++)
            {
                var b = vanilla[i];
                if (b.DisplayItemId == requestEntityId) { continue; }
                if (Entity.FindEntityByID(b.DisplayItemId) is not Item dItem || dItem.Removed) { continue; }
                if (sub != null && dItem.Submarine != sub) { continue; }
                string itemName = ItemPrefab.Prefabs.TryGet(new Identifier(b.TargetItemId), out var pref)
                    ? (pref.Name?.Value ?? b.TargetItemId)
                    : b.TargetItemId;
                string room = dItem.CurrentHull?.DisplayName?.Value ?? string.Empty;
                string prefix = string.IsNullOrEmpty(room) ? dItem.Name : $"{dItem.Name} [{room}]";
                entries.Add(new XenoEnergistics.Display.XeDisplayDirectoryEntry
                {
                    EntityId = b.DisplayItemId,
                    IsVanillaDisplay = true,
                    Label = $"{prefix} -> {itemName}",
                    Summary = itemName,
                    PayloadJson = XenoEnergistics.Display.XeVanillaDisplayCodec.SerializeBinding(b)
                });
            }

            return entries;
        }

        public static void RequestAutomationState(ushort terminalId, bool forceFull = false)
        {
            if (terminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation != null)
                {
                    NotifyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
                }
            }
            else
            {
                ClientSendAutomationStateRequest?.Invoke(terminalId, forceFull);
            }
        }

        public static void RequestCraftOrder(
            ushort terminalId,
            uint recipeHash,
            Identifier targetId,
            int count,
            bool autoCraftSubItems,
            Character? actor = null)
        {
            if (terminalId == 0 || recipeHash == 0 || count <= 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation == null) { return; }
                var res = XeServices.Automation.ExecuteCraftOrder(actor, terminalId, recipeHash, targetId, count, autoCraftSubItems);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendCraftOrder?.Invoke(new XeNetCraftOrderRequest
                {
                    TerminalId = terminalId,
                    RecipeHash = recipeHash,
                    TargetIdentifier = targetId,
                    Count = count,
                    AutoCraftSubItems = autoCraftSubItems
                });
            }
        }

        public static void RequestDeconstructOrder(ushort terminalId, XeItemKey key, int count, Character? actor = null)
        {
            if (terminalId == 0 || key.Identifier.IsEmpty || count <= 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation == null) { return; }
                var res = XeServices.Automation.ExecuteDeconstructOrder(actor, terminalId, key, count);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendDeconstructOrder?.Invoke(new XeNetDeconstructOrderRequest
                {
                    TerminalId = terminalId,
                    ItemIdentifier = key.Identifier,
                    Quality = key.Quality,
                    VariantKey = key.VariantKey ?? string.Empty,
                    Count = count
                });
            }
        }

        public static void RequestCancelJob(ushort terminalId, int jobId, Character? actor = null)
        {
            if (terminalId == 0 || jobId <= 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation == null) { return; }
                var res = XeServices.Automation.ExecuteCancelJob(actor, terminalId, jobId);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendCancelJob?.Invoke(terminalId, jobId, XeCancelJobAction.CancelOne);
            }
        }

        public static void RequestCancelAllJobs(ushort terminalId, Character? actor = null)
        {
            if (terminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation == null) { return; }
                var res = XeServices.Automation.ExecuteCancelAllJobs(actor, terminalId);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendCancelJob?.Invoke(terminalId, 0, XeCancelJobAction.CancelAll);
            }
        }

        public static void RequestEjectJobOutput(ushort terminalId, int jobId, Character? actor = null)
        {
            if (terminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation == null) { return; }
                var res = XeServices.Automation.ExecuteEjectJobOutput(actor, terminalId, jobId);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(XeServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendCancelJob?.Invoke(terminalId, jobId, XeCancelJobAction.EjectOutput);
            }
        }

        public static void RequestAutoRuleUpdate(XeNetAutoRuleUpdateRequest req, Character? actor = null)
        {
            if (req.TerminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Automation == null) { return; }
                var res = XeServices.Automation.ExecuteAutoRuleUpdate(actor, req);
                NotifyFeedback(req.TerminalId, res);
                NotifyAutomationState(XeServices.Automation.BuildAutomationState(req.TerminalId));
            }
            else
            {
                ClientSendAutoRuleUpdate?.Invoke(req);
            }
        }

        public static void RequestFabricatorPull(ushort fabricatorItemId, uint recipeHash, int cycles, Character? actor = null, bool autoStart = false)
        {
            if (fabricatorItemId == 0 || recipeHash == 0) { return; }
            int safeCycles = Math.Clamp(cycles, 1, 99);
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecutePullFabricatorIngredients(actor, fabricatorItemId, recipeHash, safeCycles, autoStart);
                NotifyFeedback(fabricatorItemId, res);
            }
            else
            {
                ClientSendFabricatorPull?.Invoke(new XeNetFabricatorPullRequest
                {
                    FabricatorId = fabricatorItemId,
                    RecipeHash = recipeHash,
                    Cycles = safeCycles,
                    AutoStart = autoStart
                });
            }
        }

        public static void SetTerminalViewing(ushort terminalId, bool isViewing)
        {
            if (Authority.IsServerAuthority)
            {
                XeServices.Storage?.SetTerminalViewer(Authority.LocalClientKey, terminalId, isViewing);
            }
            else
            {
                ClientSendTerminalInterest?.Invoke(terminalId, isViewing);
            }
        }

        public static void RequestExtract(ushort terminalId, XeItemKey key, int count, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteExtract(actor, terminalId, key, count);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.Extract,
                    ItemIdentifier = key.Identifier,
                    Quality = key.Quality,
                    VariantKey = key.NormalizedVariantKey,
                    Count = count,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestToggleAiLock(ushort terminalId, XeItemKey key, Character? actor = null)
        {
            if (terminalId == 0 || key.Identifier.IsEmpty) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteToggleAiLock(actor, terminalId, key);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.ToggleAiLock,
                    ItemIdentifier = key.Identifier,
                    Quality = key.Quality,
                    VariantKey = key.NormalizedVariantKey,
                    Count = 0,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestPurgeMissingItem(ushort terminalId, XeItemKey key, Character? actor = null)
        {
            if (terminalId == 0 || key.Identifier.IsEmpty) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecutePurgeMissingItem(actor, terminalId, key);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.PurgeMissingItem,
                    ItemIdentifier = key.Identifier,
                    Quality = key.Quality,
                    VariantKey = key.NormalizedVariantKey,
                    Count = 0,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestDepositHeldItem(ushort terminalId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteDepositHeldItem(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.DepositHeld,
                    ItemIdentifier = Identifier.Empty,
                    Quality = 0,
                    Count = 0,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestQuickDeposit(ushort terminalId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteQuickDeposit(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.QuickDeposit,
                    ItemIdentifier = Identifier.Empty,
                    Quality = 0,
                    Count = 0,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestDepositItems(ushort terminalId, ushort[] itemIds, Character? actor = null)
        {
            if (itemIds == null || itemIds.Length == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteDepositItems(actor, terminalId, itemIds);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.DepositItems,
                    ItemIdentifier = Identifier.Empty,
                    Quality = 0,
                    Count = itemIds.Length,
                    ItemIds = itemIds
                });
            }
        }

        public static void RequestSortContainers(ushort terminalId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteSortContainers(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.SortContainers,
                    ItemIdentifier = Identifier.Empty,
                    Quality = 0,
                    Count = 0,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestImportCabinetsToDrives(ushort terminalId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteImportCabinetsToDrives(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.ImportCabinetsToDrives,
                    ItemIdentifier = Identifier.Empty,
                    Quality = 0,
                    Count = 0,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestUnpackContainers(ushort terminalId, ushort[] containerItemIds, Character? actor = null)
        {
            if (containerItemIds == null || containerItemIds.Length == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteUnpackContainers(actor, terminalId, containerItemIds);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new XeNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = XeTerminalActionType.UnpackContainers,
                    ItemIdentifier = Identifier.Empty,
                    Quality = 0,
                    Count = containerItemIds.Length,
                    ItemIds = containerItemIds
                });
            }
        }

        public static void RequestGridDirectory(ushort terminalId)
        {
            if (terminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                NotifyGridDirectory(BuildGridDirectory(terminalId));
            }
            else
            {
                ClientSendGridDirectoryRequest?.Invoke(terminalId);
            }
        }

        public static void RequestLocateItem(ushort terminalId, XeItemKey key, string label)
        {
            if (terminalId == 0 || key.Identifier.IsEmpty) { return; }
            if (Authority.IsServerAuthority)
            {
                var net = XeServices.Network;
                var storage = XeServices.Storage;
                if (net == null || storage == null) { return; }
                var grid = net.ResolveGridForTerminal(terminalId);
                var targets = grid != null && grid.IsOnline
                    ? storage.FindContainersHoldingItem(grid.GridId, key)
                    : Array.Empty<ushort>();

                var arr = new ushort[targets.Count];
                for (int i = 0; i < targets.Count; i++) arr[i] = targets[i];

                NotifyLocateResult(new XeNetLocateResult
                {
                    TerminalId = terminalId,
                    TargetEntityIds = arr,
                    Label = label ?? string.Empty
                });
            }
            else
            {
                ClientSendLocateItem?.Invoke(terminalId, key);
            }
        }

        public static XeNetGridDirectorySync BuildGridDirectory(ushort terminalId)
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            var grid = net?.ResolveGridForTerminal(terminalId);
            if (grid == null || !grid.IsOnline)
            {
                return new XeNetGridDirectorySync
                {
                    TerminalId = terminalId,
                    GridId = grid?.GridId ?? 0,
                    IsDebugMode = (grid?.IsDebugGrid ?? false) || XeDebugMode.Enabled,
                    Controllers = Array.Empty<XeNetControllerDirectoryEntry>(),
                    Buses = Array.Empty<XeNetBusDirectoryEntry>(),
                    Drives = Array.Empty<XeNetDriveDirectoryEntry>(),
                    VirtualContainerIds = Array.Empty<ushort>(),
                    WirelessApIds = Array.Empty<ushort>(),
                    WirelessBridgeIds = Array.Empty<ushort>(),
                    WirelessBridges = Array.Empty<XeNetWirelessBridgeEntry>()
                };
            }

            var controllerList = new List<XeNetControllerDirectoryEntry>(grid.OnlineControllerIds.Count);
            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                ushort ctrlId = grid.OnlineControllerIds[i];
                var ctrlItem = Entity.FindEntityByID(ctrlId) as Item;
                var ctrlComp = ctrlItem != null && !ctrlItem.Removed
                    ? ctrlItem.GetComponent<Barotrauma.Items.Components.XeControllerComponent>()
                    : null;
                if (ctrlComp == null) { continue; }
                controllerList.Add(new XeNetControllerDirectoryEntry
                {
                    ControllerId = ctrlId,
                    MaxBandwidth = ctrlComp.EffectiveMaxBandwidth,
                    CoreTier = ctrlComp.EffectiveCoreTier,
                    MaxWirelessWatts = ctrlComp.EffectiveMaxWirelessWatts,
                    HasWirelessPowerModule = ctrlComp.HasWirelessPowerModule,
                    HasWirelessApModule = ctrlComp.HasWirelessApModule,
                    HasWirelessBridgeModule = ctrlComp.HasWirelessBridgeModule,
                    BridgeChannel = ctrlComp.BridgeChannel,
                    StorageIdTags = ctrlComp.StorageIdTags ?? string.Empty,
                    AdminIdTags = ctrlComp.AdminIdTags ?? string.Empty,
                    CraftIdTags = ctrlComp.CraftIdTags ?? string.Empty,
                    RestartDelaySeconds = ctrlComp.RestartDelaySeconds
                });
            }

            var apArr = new ushort[grid.OnlineWirelessApIds.Count];
            for (int i = 0; i < grid.OnlineWirelessApIds.Count; i++) apArr[i] = grid.OnlineWirelessApIds[i];

            var bridgeArr = new ushort[grid.OnlineWirelessBridgeIds.Count];
            var bridgeEntryList = new List<XeNetWirelessBridgeEntry>(grid.OnlineWirelessBridgeIds.Count);
            for (int i = 0; i < grid.OnlineWirelessBridgeIds.Count; i++)
            {
                ushort bId = grid.OnlineWirelessBridgeIds[i];
                bridgeArr[i] = bId;
                var bItem = Entity.FindEntityByID(bId) as Item;
                var bComp = bItem != null && !bItem.Removed
                    ? bItem.GetComponent<Barotrauma.Items.Components.XeControllerComponent>()
                    : null;
                bridgeEntryList.Add(new XeNetWirelessBridgeEntry
                {
                    BridgeId = bId,
                    Channel = bComp?.BridgeChannel ?? 1
                });
            }

            var busList = new List<XeNetBusDirectoryEntry>();
            var seenCabinets = new HashSet<ushort>();
            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                ushort hostId = grid.OnlineControllerIds[i];
                var hostItem = Entity.FindEntityByID(hostId) as Item;
                var hostCtrl = hostItem != null && !hostItem.Removed
                    ? hostItem.GetComponent<Barotrauma.Items.Components.XeControllerComponent>()
                    : null;
                if (hostCtrl == null) { continue; }

                var linked = net?.GetLinkedContainers(hostId);
                if (linked == null || linked.Count == 0) { continue; }

                for (int c = 0; c < linked.Count; c++)
                {
                    ushort cabId = linked[c];
                    var cabItem = Entity.FindEntityByID(cabId) as Item;
                    if (cabItem == null || cabItem.Removed ||
                        cabItem.GetComponent<Barotrauma.Items.Components.ItemContainer>() == null ||
                        Barotrauma.Items.Components.XeLinkerComponent.IsAutomationMachine(cabItem) ||
                        !seenCabinets.Add(cabId))
                    {
                        continue;
                    }

                    var cfg = hostCtrl.GetCabinetConfig(cabId);
                    var preview = BuildBusContentPreview(
                        cabItem,
                        out int usedSlots,
                        out int totalSlots,
                        out int extraTypes,
                        maxPreviewEntries: 32);
                    busList.Add(new XeNetBusDirectoryEntry
                    {
                        BusId = cabId,
                        Rule = XeNetBusRulePayload.FromConfig(cfg),
                        LinkedContainerIds = new[] { cabId },
                        UsedSlots = usedSlots,
                        TotalSlots = totalSlots,
                        ExtraItemTypeCount = extraTypes,
                        PreviewItems = XeNetLimits.ClampArray(preview, XeNetLimits.MaxSmallEntries)
                    });
                }
            }

            var driveList = new List<XeNetDriveDirectoryEntry>(grid.OnlineDriveIds.Count);
            for (int i = 0; i < grid.OnlineDriveIds.Count; i++)
            {
                ushort driveId = grid.OnlineDriveIds[i];
                var driveItem = Entity.FindEntityByID(driveId) as Item;
                var driveComp = driveItem != null && !driveItem.Removed
                    ? driveItem.GetComponent<Barotrauma.Items.Components.XeDriveComponent>()
                    : null;
                var dCfg = storage?.GetDriveConfig(driveId) ?? driveComp?.GetConfig() ?? new XeDriveConfig();
                var cellSummaries = new List<XeNetCellSummary>();
                if (driveComp != null)
                {
                    var cellItems = driveComp.GetPluggedCellItems();
                    for (int c = 0; c < cellItems.Count; c++)
                    {
                        var ci = cellItems[c];
                        var cellComp = ci.GetComponent<Barotrauma.Items.Components.XeStorageCellComponent>();
                        if (cellComp == null) { continue; }
                        cellSummaries.Add(new XeNetCellSummary
                        {
                            CellId = ci.ID,
                            PrefabId = ci.Prefab.Identifier,
                            UsedBytes = cellComp.Store.UsedBytes,
                            MaxBytes = cellComp.Store.MaxBytes,
                            UsedTypes = cellComp.Store.UsedTypes,
                            MaxTypes = cellComp.Store.MaxTypes,
                            StoredItemCount = cellComp.Store.StoredItemCount
                        });
                    }
                    var energyItems = driveComp.GetPluggedEnergyCellItems();
                    for (int c = 0; c < energyItems.Count; c++)
                    {
                        var ei = energyItems[c];
                        var eComp = ei.GetComponent<Barotrauma.Items.Components.XeEnergyCellComponent>();
                        if (eComp == null) { continue; }
                        cellSummaries.Add(new XeNetCellSummary
                        {
                            CellId = ei.ID,
                            PrefabId = ei.Prefab.Identifier,
                            UsedBytes = (int)MathF.Round(eComp.StoredWMin),
                            MaxBytes = 0,
                            UsedTypes = 0,
                            MaxTypes = (int)MathF.Round(eComp.CapacityWMin),
                            StoredItemCount = 0
                        });
                    }
                }

                driveList.Add(new XeNetDriveDirectoryEntry
                {
                    DriveId = driveId,
                    Priority = dCfg.Priority,
                    AccessMode = dCfg.AccessMode,
                    AllowTags = dCfg.AllowTags ?? string.Empty,
                    DenyTags = dCfg.DenyTags ?? string.Empty,
                    Cells = XeNetLimits.ClampArray(cellSummaries.ToArray(), XeNetLimits.MaxSmallEntries)
                });
            }

            var virtualCabs = storage?.GetVirtualDebugContainers(grid.GridId);
            ushort[] virtualArr;
            if (virtualCabs is ushort[] vDirect)
            {
                virtualArr = vDirect;
            }
            else if (virtualCabs != null && virtualCabs.Count > 0)
            {
                virtualArr = new ushort[virtualCabs.Count];
                for (int i = 0; i < virtualCabs.Count; i++) virtualArr[i] = virtualCabs[i];
            }
            else
            {
                virtualArr = Array.Empty<ushort>();
            }

            return new XeNetGridDirectorySync
            {
                TerminalId = terminalId,
                GridId = grid.GridId,
                IsDebugMode = grid.IsDebugGrid || XeDebugMode.Enabled,
                Controllers = XeNetLimits.ClampArray(controllerList.ToArray(), XeNetLimits.MaxSmallEntries),
                Buses = XeNetLimits.ClampArray(busList.ToArray(), XeNetLimits.MaxDirectoryEntries),
                Drives = XeNetLimits.ClampArray(driveList.ToArray(), XeNetLimits.MaxMediumEntries),
                VirtualContainerIds = XeNetLimits.ClampArray(virtualArr, XeNetLimits.MaxDirectoryEntries),
                WirelessApIds = XeNetLimits.ClampArray(apArr, XeNetLimits.MaxSmallEntries),
                WirelessBridgeIds = XeNetLimits.ClampArray(bridgeArr, XeNetLimits.MaxSmallEntries),
                WirelessBridges = XeNetLimits.ClampArray(bridgeEntryList.ToArray(), XeNetLimits.MaxSmallEntries)
            };
        }

        public static void RequestUpdateControllerConfig(ushort controllerId, XeControllerConfig config, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                var res = XeServices.Network.ExecuteUpdateControllerConfig(actor, controllerId, config);
                NotifyFeedback(controllerId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != controllerId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendControllerConfigUpdate?.Invoke(new XeNetControllerConfigUpdate
                {
                    ControllerId = controllerId,
                    StorageIdTags = config.StorageIdTags ?? string.Empty,
                    AdminIdTags = config.AdminIdTags ?? string.Empty,
                    CraftIdTags = config.CraftIdTags ?? string.Empty,
                    RestartDelaySeconds = Math.Clamp(config.RestartDelaySeconds, 0f, 30f),
                    AutoReturnDeconOutput = config.AutoReturnDeconOutput,
                    PowerGridAnchorId = config.PowerGridAnchorId,
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestDeconReturnOutput(ushort deconstructorId, Character? actor = null)
        {
            if (deconstructorId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
#if CLIENT
                actor ??= Character.Controlled;
#endif
                var res = XeServices.Storage.ExecuteReturnDeconstructorOutput(actor, deconstructorId);
                NotifyFeedback(deconstructorId, res);
            }
            else
            {
                ClientSendDeconReturnOutput?.Invoke(new XeNetDeconReturnOutputRequest
                {
                    DeconstructorId = deconstructorId
                });
            }
        }

        public static void RequestFabReturnInput(ushort fabricatorId, Character? actor = null)
        {
            if (fabricatorId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
#if CLIENT
                actor ??= Character.Controlled;
#endif
                var res = XeServices.Storage.ExecuteReturnFabricatorInput(actor, fabricatorId);
                NotifyFeedback(fabricatorId, res);
            }
            else
            {
                ClientSendFabReturnInput?.Invoke(new XeNetFabReturnInputRequest
                {
                    FabricatorId = fabricatorId
                });
            }
        }

        public static void RequestUpdatePowerHubMode(
            ushort hubId,
            XenoEnergistics.Power.XePowerHubMode mode,
            Character? actor = null,
            ushort sourceTerminalId = 0,
            float reserveRatio = -1f,
            float chargeRateLimitRatio = -1f)
        {
            if (hubId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                var res = XeServices.Network.ExecuteUpdatePowerHubMode(actor, hubId, mode, reserveRatio, chargeRateLimitRatio);
                NotifyFeedback(hubId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != hubId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendPowerHubModeUpdate?.Invoke(new XeNetPowerHubModeUpdate
                {
                    HubId = hubId,
                    Mode = (int)mode,
                    SourceTerminalId = sourceTerminalId,
                    ReserveRatio = reserveRatio,
                    ChargeRateLimitRatio = chargeRateLimitRatio
                });
            }
        }

        public static void RequestWirelessPowerAction(
            ushort sourceEntityId,
            ushort targetEntityId,
            XenoEnergistics.Power.XeWirelessPowerAction action,
            XenoEnergistics.Power.XePowerPriorityTier explicitTier = XenoEnergistics.Power.XePowerPriorityTier.Standard,
            Character? actor = null,
            ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                var res = XenoEnergistics.Power.XeWirelessPowerGridService.ExecuteAction(actor, sourceEntityId, targetEntityId, action, explicitTier);
                if (sourceEntityId != 0) { NotifyFeedback(sourceEntityId, res); }
                if (targetEntityId != 0 && targetEntityId != sourceEntityId) { NotifyFeedback(targetEntityId, res); }
                if (sourceTerminalId != 0 && sourceTerminalId != sourceEntityId && sourceTerminalId != targetEntityId) { NotifyFeedback(sourceTerminalId, res); }
            }
            else
            {
                ClientSendWirelessPowerEnrollUpdate?.Invoke(new XeNetWirelessPowerEnrollUpdate
                {
                    SourceEntityId = sourceEntityId,
                    TargetEntityId = targetEntityId,
                    Action = (byte)action,
                    ExplicitTier = (byte)explicitTier,
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestSetWirelessPowerProfile(
            ushort sourceEntityId,
            XenoEnergistics.Power.XePowerGridProfile profile,
            Character? actor = null,
            ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                var res = XenoEnergistics.Power.XeWirelessPowerGridService.ExecuteSetProfile(actor, sourceEntityId, profile);
                if (sourceEntityId != 0) { NotifyFeedback(sourceEntityId, res); }
                if (sourceTerminalId != 0 && sourceTerminalId != sourceEntityId) { NotifyFeedback(sourceTerminalId, res); }
            }
            else
            {
                ClientSendWirelessPowerEnrollUpdate?.Invoke(new XeNetWirelessPowerEnrollUpdate
                {
                    SourceEntityId = sourceEntityId,
                    TargetEntityId = 0,
                    Action = (byte)XenoEnergistics.Power.XeWirelessPowerAction.SetProfile,
                    ExplicitTier = (byte)profile,
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestPackFixture(ushort targetEntityId, Character? actor = null, bool vacuumToMe = false)
        {
            if (targetEntityId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                var res = XeFixtureRelocatorService.ExecutePackFixture(actor, targetEntityId, vacuumToMe);
                NotifyFeedback(targetEntityId, res);
            }
            else
            {
                ClientSendPackFixture?.Invoke(new XeNetPackFixtureRequest
                {
                    TargetEntityId = targetEntityId,
                    VacuumToMe = vacuumToMe
                });
            }
        }

        public static void RequestDeployFixture(ushort packedItemId, Microsoft.Xna.Framework.Vector2 worldPosition, bool flippedX, Character? actor = null)
        {
            if (packedItemId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                var res = XeFixtureRelocatorService.ExecuteDeployFixture(actor, packedItemId, worldPosition, flippedX);
                NotifyFeedback(packedItemId, res);
            }
            else
            {
                ClientSendDeployFixture?.Invoke(new XeNetDeployFixtureRequest
                {
                    PackedItemId = packedItemId,
                    WorldX = worldPosition.X,
                    WorldY = worldPosition.Y,
                    FlippedX = flippedX
                });
            }
        }

        public static void RequestUpdateWirelessBridgeConfig(ushort bridgeId, int channel, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                var res = XeServices.Network.ExecuteUpdateWirelessBridgeConfig(actor, bridgeId, channel);
                NotifyFeedback(bridgeId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != bridgeId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendWirelessBridgeConfigUpdate?.Invoke(new XeNetWirelessBridgeConfigUpdate
                {
                    BridgeId = bridgeId,
                    Channel = channel,
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestUpdateDriveConfig(ushort driveId, XeDriveConfig config, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteUpdateDriveConfig(actor, driveId, config);
                NotifyFeedback(driveId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != driveId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendDriveConfigUpdate?.Invoke(new XeNetDriveConfigUpdate
                {
                    DriveId = driveId,
                    Priority = config.Priority,
                    AccessMode = config.AccessMode,
                    AllowTags = config.AllowTags ?? string.Empty,
                    DenyTags = config.DenyTags ?? string.Empty,
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestUpdateBusConfig(ushort busId, XeBusConfig config, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteUpdateBusConfig(actor, busId, config);
                NotifyFeedback(busId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != busId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendBusConfigUpdate?.Invoke(new XeNetBusConfigUpdate
                {
                    BusId = busId,
                    Rule = XeNetBusRulePayload.FromConfig(config),
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestStoreDeliverToXeIntent(Identifier storeIdentifier)
        {
            if (storeIdentifier.IsEmpty) { return; }
            if (Authority.IsServerAuthority)
            {
                XeVanillaIntegrationBridge.ArmDeliverToXeIntent(0, storeIdentifier);
            }
            else
            {
                ClientSendStoreDeliverToXeIntent?.Invoke(storeIdentifier);
            }
        }

        public static void RequestRebalanceBus(ushort busId, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteRebalanceCabinet(actor, busId);
                NotifyFeedback(busId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != busId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendBusRebalance?.Invoke(busId, sourceTerminalId);
            }
        }

        public static void RequestAutoZoneBus(ushort busId, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteAutoZoneBus(actor, busId);
                NotifyFeedback(busId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != busId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendBusAutoZone?.Invoke(busId, sourceTerminalId);
            }
        }

        public static void RequestBulkAutoZone(ushort terminalId, Character? actor = null)
        {
            if (terminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Storage == null) { return; }
                var res = XeServices.Storage.ExecuteBulkAutoZone(actor, terminalId);
                NotifyFeedback(terminalId, res);
                NotifyGridDirectory(BuildGridDirectory(terminalId));
            }
            else
            {
                ClientSendBusAutoZone?.Invoke(0, terminalId);
            }
        }

        public static XeNetBusItemSummary[] BuildBusContentPreview(
            Item? cabItem,
            out int usedSlots,
            out int totalSlots,
            out int extraItemTypeCount,
            int maxPreviewEntries = 40)
        {
            usedSlots = 0;
            totalSlots = 0;
            extraItemTypeCount = 0;
            if (cabItem == null || cabItem.Removed)
            {
                return Array.Empty<XeNetBusItemSummary>();
            }

            var counts = new Dictionary<(Identifier PrefabId, byte Flags), int>();

            void AddCount(Identifier prefabId, byte flags, int amount)
            {
                if (prefabId.IsEmpty || amount <= 0) { return; }
                var key = (prefabId, flags);
                counts.TryGetValue(key, out int prev);
                counts[key] = prev + amount;
            }

            var ioSlots = new List<XenoEnergistics.Compat.XeExternalStorageSlot>();
            XenoEnergistics.Compat.XeExternalStorageRegistry.CollectSlots(cabItem, ioSlots);
            for (int i = 0; i < ioSlots.Count; i++)
            {
                var selfIo = ioSlots[i];
                if (selfIo.IsValid && selfIo.CurrentCount > 0 && selfIo.ItemPrefab != null)
                {
                    AddCount(selfIo.ItemPrefab.Identifier, XeNetBusItemFlags.IoOverflow, selfIo.CurrentCount);
                }
            }

            foreach (var ic in cabItem.GetComponents<Barotrauma.Items.Components.ItemContainer>())
            {
                var inv = ic?.Inventory;
                if (inv == null) { continue; }
                totalSlots += Math.Max(0, inv.Capacity);

                for (int s = 0; s < inv.Capacity; s++)
                {
                    bool slotOccupied = false;
                    var slotItems = new List<Item>();
                    foreach (var rawIt in inv.GetItemsAt(s))
                    {
                        if (rawIt != null && !rawIt.Removed)
                        {
                            slotItems.Add(rawIt);
                        }
                    }
                    for (int si = 0; si < slotItems.Count; si++)
                    {
                        var it = slotItems[si];
                        if (it == null || it.Removed) { continue; }
                        slotOccupied = true;

                        XenoEnergistics.Compat.XeExternalStorageRegistry.CollectSlots(it, ioSlots);
                        if (ioSlots.Count > 0)
                        {
                            for (int i = 0; i < ioSlots.Count; i++)
                            {
                                var nestedIo = ioSlots[i];
                                if (nestedIo.IsValid && nestedIo.CurrentCount > 0 && nestedIo.ItemPrefab != null)
                                {
                                    AddCount(nestedIo.ItemPrefab.Identifier, XeNetBusItemFlags.IoOverflow, nestedIo.CurrentCount);
                                }
                            }
                            continue;
                        }

                        if (it.Prefab == null || (it.Prefab.HideInMenus && string.IsNullOrWhiteSpace(it.Prefab.Name?.Value)))
                        {
                            continue;
                        }
                        bool degraded = it.MaxCondition > 0f && it.ConditionPercentage < 99f;
                        bool protectedItem = XenoEnergistics.Storage.XeVaultSerializer.HasRestrictedOriginOrStealingFlags(it) ||
                                             XeMissionBridge.IsProtectedMissionItem(it) ||
                                             XenoEnergistics.Compat.HomeAndHarborCompat.IsTrackedColonyResourceItem(it) ||
                                             it.HasTag(Tags.DontTakeItems);
                        byte outerFlags = (byte)((degraded ? XeNetBusItemFlags.Degraded : XeNetBusItemFlags.None) |
                                                 (protectedItem ? XeNetBusItemFlags.Protected : XeNetBusItemFlags.None));
                        AddCount(it.Prefab.Identifier, outerFlags, 1);

                        // Also preview 1-level nested items inside sub-containers (e.g. oxygen tank inside diving suit, tools inside toolbox).
                        // Skip internal hidden projectile/charge prefabs with no display name (e.g. plasmabolt inside modded ammo boxes).
                        foreach (var subIc in it.GetComponents<Barotrauma.Items.Components.ItemContainer>())
                        {
                            var subInv = subIc?.Inventory;
                            if (subInv == null) { continue; }
                            for (int ss = 0; ss < subInv.Capacity; ss++)
                            {
                                var innerItems = new List<Item>();
                                foreach (var rawInner in subInv.GetItemsAt(ss))
                                {
                                    if (rawInner != null && !rawInner.Removed)
                                    {
                                        innerItems.Add(rawInner);
                                    }
                                }
                                for (int ii = 0; ii < innerItems.Count; ii++)
                                {
                                    var inner = innerItems[ii];
                                    if (inner == null || inner.Removed || inner.Prefab == null) { continue; }
                                    if (inner.Prefab.HideInMenus && string.IsNullOrWhiteSpace(inner.Prefab.Name?.Value))
                                    {
                                        continue;
                                    }
                                    bool innerDegraded = inner.MaxCondition > 0f && inner.ConditionPercentage < 99f;
                                    bool innerProtected = XenoEnergistics.Storage.XeVaultSerializer.HasRestrictedOriginOrStealingFlags(inner) ||
                                                          XeMissionBridge.IsProtectedMissionItem(inner) ||
                                                          XenoEnergistics.Compat.HomeAndHarborCompat.IsTrackedColonyResourceItem(inner) ||
                                                          inner.HasTag(Tags.DontTakeItems);
                                    byte innerFlags = (byte)(XeNetBusItemFlags.Nested |
                                                             (innerDegraded ? XeNetBusItemFlags.Degraded : XeNetBusItemFlags.None) |
                                                             (innerProtected ? XeNetBusItemFlags.Protected : XeNetBusItemFlags.None));
                                    AddCount(inner.Prefab.Identifier, innerFlags, 1);
                                }
                            }
                        }
                    }

                    if (slotOccupied)
                    {
                        usedSlots++;
                    }
                }
            }

            if (counts.Count == 0)
            {
                return Array.Empty<XeNetBusItemSummary>();
            }

            var list = new List<XeNetBusItemSummary>(counts.Count);
            foreach (var kv in counts)
            {
                list.Add(new XeNetBusItemSummary
                {
                    PrefabId = kv.Key.PrefabId,
                    Count = kv.Value,
                    Flags = kv.Key.Flags
                });
            }

            static int RankFlags(byte flags)
            {
                if ((flags & XeNetBusItemFlags.IoOverflow) != 0) { return 0; }
                if ((flags & XeNetBusItemFlags.Nested) != 0) { return 2; }
                return 1;
            }

            list.Sort((a, b) =>
            {
                int rCmp = RankFlags(a.Flags).CompareTo(RankFlags(b.Flags));
                if (rCmp != 0) { return rCmp; }
                int cCmp = b.Count.CompareTo(a.Count);
                if (cCmp != 0) { return cCmp; }
                return string.Compare(a.PrefabId.Value, b.PrefabId.Value, StringComparison.OrdinalIgnoreCase);
            });

            int limit = Math.Max(1, maxPreviewEntries);
            if (list.Count <= limit)
            {
                return list.ToArray();
            }

            extraItemTypeCount = list.Count - limit;
            var trimmed = new XeNetBusItemSummary[limit];
            for (int i = 0; i < limit; i++)
            {
                trimmed[i] = list[i];
            }
            return trimmed;
        }

        public static void RequestBulkContainerLink(ushort terminalId, bool linkAll, Character? actor = null)
        {
            if (terminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                var res = XeServices.Network.ExecuteBulkContainerLink(actor, terminalId, linkAll);
                XeServices.Network.FlushTopologyIfDirty();
                NotifyFeedback(terminalId, res);
                NotifyGridDirectory(BuildGridDirectory(terminalId));
            }
            else
            {
                ClientSendLinkAction?.Invoke(terminalId, 0, linkAll, terminalId);
            }
        }

        public static void RequestLinkBus(ushort busId, ushort containerItemId, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                if (actor != null)
                {
                    if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                    {
                        NotifyFeedback(busId, XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated"));
                        return;
                    }
                    bool canReach = XeDebugMode.Enabled ||
                                    XeServices.Network.CanInteractWithEntity(actor, busId) ||
                                    XeServices.Network.CanInteractWithEntity(actor, containerItemId) ||
                                    (XeServices.Storage != null && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, busId));
                    if (!canReach)
                    {
                        NotifyFeedback(busId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized"));
                        return;
                    }
                }
                var busGrid = XeServices.Network.GetGridForEntity(busId);
                if (actor != null && busGrid != null && !XeServices.Network.HasAdminPermission(actor, busGrid.GridId))
                {
                    NotifyFeedback(busId, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                    return;
                }

                bool ok = XeServices.Network.TryLinkBusToContainer(busId, containerItemId, out var reason);
                NotifyFeedback(busId, ok
                    ? XeCommandResult.Ok(1, "xe.msg.linked")
                    : XeCommandResult.Fail(MapLinkReason(reason), $"xe.linkfail.{reason.ToString().ToLowerInvariant()}"));
            }
            else
            {
                ClientSendLinkAction?.Invoke(busId, containerItemId, true, sourceTerminalId);
            }
        }

        public static void RequestUnlinkBus(ushort busId, ushort containerItemId, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (XeServices.Network == null) { return; }
                if (actor != null)
                {
                    if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                    {
                        NotifyFeedback(busId, XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated"));
                        return;
                    }
                    bool canReach = XeDebugMode.Enabled ||
                                    XeServices.Network.CanInteractWithEntity(actor, busId) ||
                                    XeServices.Network.CanInteractWithEntity(actor, containerItemId) ||
                                    (XeServices.Storage != null && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, busId));
                    if (!canReach)
                    {
                        NotifyFeedback(busId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized"));
                        return;
                    }
                }
                var busGrid = XeServices.Network.GetGridForEntity(busId);
                if (actor != null && busGrid != null && !XeServices.Network.HasAdminPermission(actor, busGrid.GridId))
                {
                    NotifyFeedback(busId, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                    return;
                }

                bool ok = XeServices.Network.TryUnlinkBusFromContainer(busId, containerItemId);
                var res = ok
                    ? XeCommandResult.Ok(1, "xe.msg.unlinked")
                    : XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.linkfail.notlinked");
                NotifyFeedback(busId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != busId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendLinkAction?.Invoke(busId, containerItemId, false, sourceTerminalId);
            }
        }

        public static void ClearTransports()
        {
            ClientSendTerminalInterest = null;
            ClientSendTerminalAction = null;
            ClientSendBusConfigUpdate = null;
            ClientSendBusAutoZone = null;
            ClientSendBusRebalance = null;
            ClientSendLinkAction = null;
            ClientSendGridDirectoryRequest = null;
            ClientSendLocateItem = null;
            ClientSendDriveConfigUpdate = null;
            ClientSendControllerConfigUpdate = null;
            ClientSendWirelessBridgeConfigUpdate = null;
            ClientSendAutomationStateRequest = null;
            ClientSendCraftOrder = null;
            ClientSendDeconstructOrder = null;
            ClientSendCancelJob = null;
            ClientSendAutoRuleUpdate = null;
            ClientSendFabricatorPull = null;
            ClientSendDeconReturnOutput = null;
            ClientSendFabReturnInput = null;
            ClientSendDisplayConfigUpdate = null;
            ClientSendDisplaySwitchToggle = null;
            ClientSendVanillaDisplayBindUpdate = null;
            ClientSendDisplayDirectoryRequest = null;
            ClientSendPowerHubModeUpdate = null;
            ClientSendWirelessPowerEnrollUpdate = null;
            ClientSendPackFixture = null;
            ClientSendDeployFixture = null;
            ClientSendHudTelemetrySubscribe = null;
            ClientSendTerminalPresetUpdate = null;
            ClientSendFloorCollectorScanRequest = null;
            ClientSendFloorCollectorCollectRequest = null;
            ClientSendDockTransferStatusRequest = null;
            ClientSendDockTransferExecuteRequest = null;
            ClientSendStoreDeliverToXeIntent = null;
            ClientSendStoreVirtualStockRequest = null;
            ClientSendStatusMonitorSearchRequest = null;
            ClientSendApiExtractRequest = null;
            OnCommandFeedback = null;
            OnGridDirectoryReady = null;
            OnLocateResult = null;
            OnAutomationStateReady = null;
            OnDisplayDirectoryReady = null;
            OnTerminalPresetSynced = null;
            OnFloorCollectorScanReady = null;
            OnDockTransferStatusReady = null;
            OnStatusMonitorSearchReady = null;
        }

        private static XeResultCode MapLinkReason(XeLinkFailReason reason) => reason switch
        {
            XeLinkFailReason.NotSameTeam => XeResultCode.Unauthorized,
            XeLinkFailReason.OutpostProtected => XeResultCode.Unauthorized,
            XeLinkFailReason.OutOfRange => XeResultCode.OutOfRange,
            XeLinkFailReason.MaxTargetsReached => XeResultCode.ContainerFull,
            _ => XeResultCode.InvalidTarget
        };
    }
}
