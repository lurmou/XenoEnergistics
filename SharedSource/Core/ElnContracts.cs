using System;
using System.Collections.Generic;
using Barotrauma;
using ELN.Protocol;

namespace ELN.Core
{
    public enum ElnNetworkStatus
    {
        Offline = 0,
        Online = 1,
        NoPower = 2,
        NoBandwidth = 3,
        OutOfRange = 4
    }

    public enum ElnBusRole
    {
        Storage = 0,
        BufferIn = 1,
        PickupOut = 2
    }

    public enum ElnAccessMode
    {
        ReadWrite = 0,
        ReadOnly = 1,
        WriteOnly = 2
    }

    public enum ElnLinkFailReason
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

    public enum ElnResultCode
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

    public enum ElnMachineKind
    {
        AutoAssembler = 0,
        VanillaFabricator = 1,
        VanillaDeconstructor = 2
    }

    public enum ElnAutoRuleKind
    {
        MaintainStock = 0,
        AutoRefill = 1,
        AutoDeconstruct = 2
    }

    public enum ElnAutoRuleAction
    {
        Upsert = 0,
        Remove = 1,
        ToggleEnabled = 2,
        SetAutoRefillEmpty = 3
    }

    public enum ElnAutoRuleStatus
    {
        Satisfied = 0,
        Active = 1,
        MissingMaterials = 2,
        NoMachine = 3,
        Disabled = 4,
        Conflict = 5
    }

    public enum ElnEmitterOutputMode
    {
        BelowThreshold = 0,
        AboveOrEqual = 1,
        ExactCount = 2
    }

    public enum ElnJobKind
    {
        Craft = 0,
        Deconstruct = 1
    }

    public enum ElnJobState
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

    public sealed class ElnMachinePullRequest
    {
        public IReadOnlyList<Identifier> AcceptedIdentifiers { get; init; } = Array.Empty<Identifier>();
        public int Amount { get; init; }
        public float MinCondition { get; init; }
        public float MaxCondition { get; init; } = 1f;
        public int? ExactQuality { get; init; }
    }

    [NetworkSerialize]
    public struct ElnItemKey : INetSerializableStruct, IEquatable<ElnItemKey>
    {
        [NetworkSerialize]
        public Identifier Identifier;

        [NetworkSerialize]
        public int Quality;

        public ElnItemKey(Identifier identifier, int quality = 0)
        {
            Identifier = identifier;
            Quality = quality;
        }

        public bool Equals(ElnItemKey other) => Identifier == other.Identifier && Quality == other.Quality;

        public override bool Equals(object? obj) => obj is ElnItemKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Identifier, Quality);

        public static bool operator ==(ElnItemKey left, ElnItemKey right) => left.Equals(right);

        public static bool operator !=(ElnItemKey left, ElnItemKey right) => !left.Equals(right);

        public override string ToString() => $"{Identifier} (Q{Quality})";
    }

    public sealed class ElnAggregatedEntry
    {
        public ElnItemKey Key { get; }
        public int UsableCount { get; set; }
        public int DegradedCount { get; set; }
        public int MaxStackSize { get; set; }

        public int TotalCount => UsableCount + DegradedCount;

        public ElnAggregatedEntry(ElnItemKey key, int usableCount = 0, int degradedCount = 0, int maxStackSize = 1)
        {
            Key = key;
            UsableCount = usableCount;
            DegradedCount = degradedCount;
            MaxStackSize = Math.Max(1, maxStackSize);
        }
    }

    public sealed class ElnBusConfig
    {
        public int Priority { get; set; }
        public ElnBusRole Role { get; set; } = ElnBusRole.Storage;
        public ElnAccessMode AccessMode { get; set; } = ElnAccessMode.ReadWrite;
        public string AllowTags { get; set; } = string.Empty;
        public string DenyTags { get; set; } = string.Empty;
        public bool EvictEmptyItems { get; set; }
        public bool AutoCraftMissing { get; set; }
        public string StockQuota { get; set; } = string.Empty;

        public ElnBusConfig Clone()
        {
            return new ElnBusConfig
            {
                Priority = Priority,
                Role = Role,
                AccessMode = AccessMode,
                AllowTags = AllowTags ?? string.Empty,
                DenyTags = DenyTags ?? string.Empty,
                EvictEmptyItems = EvictEmptyItems,
                AutoCraftMissing = AutoCraftMissing,
                StockQuota = StockQuota ?? string.Empty
            };
        }
    }

    public sealed class ElnLevelEmitterConfig
    {
        public string TargetItemId { get; set; } = string.Empty;
        public int Threshold { get; set; } = 4;
        public ElnEmitterOutputMode OutputMode { get; set; } = ElnEmitterOutputMode.BelowThreshold;
        public bool OnlyCountUsable { get; set; } = true;

        public ElnLevelEmitterConfig Clone()
        {
            return new ElnLevelEmitterConfig
            {
                TargetItemId = TargetItemId ?? string.Empty,
                Threshold = Math.Clamp(Threshold, 0, 9999),
                OutputMode = OutputMode,
                OnlyCountUsable = OnlyCountUsable
            };
        }
    }

    public sealed class ElnDriveConfig
    {
        public int Priority { get; set; }
        public ElnAccessMode AccessMode { get; set; } = ElnAccessMode.ReadWrite;
        public string AllowTags { get; set; } = string.Empty;
        public string DenyTags { get; set; } = string.Empty;

        public ElnDriveConfig Clone()
        {
            return new ElnDriveConfig
            {
                Priority = Priority,
                AccessMode = AccessMode,
                AllowTags = AllowTags ?? string.Empty,
                DenyTags = DenyTags ?? string.Empty
            };
        }
    }

    public sealed class ElnControllerConfig
    {
        public string AdminIdTags { get; set; } = string.Empty;
        public string CraftIdTags { get; set; } = string.Empty;
        public float RestartDelaySeconds { get; set; } = 5f;

        public ElnControllerConfig Clone()
        {
            return new ElnControllerConfig
            {
                AdminIdTags = AdminIdTags ?? string.Empty,
                CraftIdTags = CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(RestartDelaySeconds, 0f, 30f)
            };
        }
    }

    public sealed class ElnGridSnapshot
    {
        public ushort GridId { get; set; }
        public ushort ControllerId { get; set; }
        public CharacterTeamType TeamId { get; set; }
        public ElnNetworkStatus Status { get; set; }
        public int BandwidthUsed { get; set; }
        public int BandwidthMax { get; set; }
        public int OnlineNodeCount { get; set; }
        public int LinkedCabinetCount { get; set; }
        public int UsedSlots { get; set; }
        public int TotalSlots { get; set; }
        public IReadOnlyList<ushort> NodeEntityIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineControllerIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineBusIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineDriveIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineAssemblerIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineFabricatorIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineDeconstructorIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineWirelessApIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlineWirelessBridgeIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> OnlinePowerHubIds { get; set; } = Array.Empty<ushort>();
        public IReadOnlyList<ushort> LinkedContainerIds { get; set; } = Array.Empty<ushort>();
        public string AdminIdTags { get; set; } = string.Empty;
        public string CraftIdTags { get; set; } = string.Empty;
        public bool IsDebugGrid { get; set; }

        public bool IsOnline => Status == ElnNetworkStatus.Online;
    }

    public readonly struct ElnCommandResult
    {
        public bool Success { get; }
        public ElnResultCode Code { get; }
        public int MovedCount { get; }
        public string MessageKey { get; }

        public ElnCommandResult(bool success, ElnResultCode code, int movedCount = 0, string messageKey = "")
        {
            Success = success;
            Code = code;
            MovedCount = movedCount;
            MessageKey = messageKey ?? string.Empty;
        }

        public static ElnCommandResult Ok(int movedCount = 0, string messageKey = "")
            => new(true, ElnResultCode.Ok, movedCount, messageKey);

        public static ElnCommandResult Fail(ElnResultCode code, string messageKey = "")
            => new(false, code, 0, messageKey);
    }

    public readonly struct ElnStorageCapacity
    {
        public int UsedSlots { get; }
        public int TotalSlots { get; }
        public int LinkedCabinetCount { get; }
        public int UsedBytes { get; }
        public int TotalBytes { get; }
        public int MountedCellCount { get; }

        public ElnStorageCapacity(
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
        event Action<ushort, ElnLevelEmitterConfig>? OnLevelEmitterConfigSynced;
        event Action<ushort, string>? OnDisplayConfigSynced;
        event Action<ushort, int, float, float>? OnPowerHubModeSynced;

        void MarkTopologyDirty();
        void MarkTopologyDirty(ushort entityId);
        void TickTopology(float deltaTime);
        void FlushTopologyIfDirty();

        ElnGridSnapshot? GetGridForEntity(ushort entityId);
        ElnGridSnapshot? GetGridById(ushort gridId);
        ElnGridSnapshot? ResolveGridForTerminal(ushort terminalId, Character? actor = null);
        bool IsNodeOnline(ushort entityId);
        bool HasWirelessPower(ushort entityId);
        float GetWirelessPowerVoltage(ushort entityId);
        IReadOnlyList<ElnGridSnapshot> GetAllGrids();

        bool HasAdminPermission(Character? actor, ushort gridId);
        bool HasCraftPermission(Character? actor, ushort gridId);
        ElnCommandResult ExecuteUpdateControllerConfig(Character? actor, ushort controllerId, ElnControllerConfig config);
        ElnCommandResult ExecuteUpdateWirelessBridgeConfig(Character? actor, ushort bridgeId, int channel);
        ElnCommandResult ExecuteUpdateLevelEmitterConfig(Character? actor, ushort emitterId, ElnLevelEmitterConfig config);
        ElnCommandResult ExecuteUpdateDisplayConfig(Character? actor, ushort panelId, ELN.Display.ElnDisplayConfig config);
        ElnCommandResult ExecuteToggleDisplaySwitch(Character? actor, ushort panelId, int channel, bool? explicitState);
        ElnCommandResult ExecuteUpdatePowerHubMode(Character? actor, ushort hubId, ELN.Power.ElnPowerHubMode mode, float reserveRatio = -1f, float chargeRateLimitRatio = -1f);

        bool TryLinkBusToContainer(ushort busId, ushort containerItemId, out ElnLinkFailReason reason);
        bool TryUnlinkBusFromContainer(ushort busId, ushort containerItemId);
        bool CanLinkBusToContainer(ushort busId, ushort containerItemId, out ElnLinkFailReason reason);

        IReadOnlyList<ushort> GetLinkedContainers(ushort busId);
        IReadOnlyList<ushort> GetBusesForContainer(ushort containerItemId);
        IReadOnlyList<(ushort BusId, ushort ContainerItemId)> GetAllActiveDynamicLinks();

        void ApplyRemoteLinkDelta(ushort busId, ushort containerItemId, bool isLinked);
        void ApplyRemoteFullLinkSync(IReadOnlyList<(ushort BusId, ushort ContainerItemId)> links);

        bool CanInteractWithEntity(Character? character, ushort entityId);
        double AverageTickMicros { get; }

        void Reset();
    }

    public interface IStorageService
    {
        event Action<ulong, ElnNetTerminalSnapshot>? OnTerminalSnapshotReady;
        event Action<ulong, ElnNetTerminalDelta>? OnTerminalDeltaReady;
        event Action<ushort, ElnBusConfig, IReadOnlyList<ushort>>? OnBusConfigSynced;

        void OnItemRemoved(Item item);
        void FlushTick(float deltaTime);

        IReadOnlyList<ElnAggregatedEntry> GetAggregatedEntries(ushort gridId);
        IReadOnlyList<ElnAggregatedEntry> GetEmergencyColdStartEntries(ushort terminalId);
        ElnStorageCapacity GetGridCapacity(ushort gridId);
        int GetGridInventoryVersion(ushort gridId);

        ElnCommandResult ExecuteExtract(Character? actor, ushort terminalId, ElnItemKey key, int count);
        ElnCommandResult ExecuteDepositHeldItem(Character? actor, ushort terminalId);
        ElnCommandResult ExecuteQuickDeposit(Character? actor, ushort terminalId);
        ElnCommandResult ExecuteDepositItems(Character? actor, ushort terminalId, IReadOnlyList<ushort> itemIds);
        ElnCommandResult ExecuteSortContainers(Character? actor, ushort terminalId);
        ElnCommandResult ExecuteImportCabinetsToDrives(Character? actor, ushort terminalId);
        ElnCommandResult ExecuteUnpackContainers(Character? actor, ushort terminalId, IReadOnlyList<ushort> containerItemIds);
        int VacuumContainerIntoGrid(ushort gridId, Item sourceContainer, Character? actor, out int remainingCount, out ElnResultCode lastFailCode);
        ElnCommandResult ExecuteUpdateBusConfig(Character? actor, ushort busId, ElnBusConfig config);
        ElnCommandResult ExecuteAutoZoneBus(Character? actor, ushort busId);
        ElnCommandResult ExecuteUpdateDriveConfig(Character? actor, ushort driveId, ElnDriveConfig config);
        ElnCommandResult ExecutePullFabricatorIngredients(Character? actor, ushort fabricatorItemId, uint recipeHash, int cycles);

        ElnBusConfig? GetBusConfig(ushort busId);
        ElnDriveConfig? GetDriveConfig(ushort driveId);
        IReadOnlyList<ushort> FindContainersHoldingItem(ushort gridId, ElnItemKey key, int maxResults = 8);
        IReadOnlyList<ushort> FindDrivesHoldingItem(Submarine? submarine, Identifier itemIdentifier);
        void CollectVirtualCellItemIdentifiers(Submarine? submarine, HashSet<Identifier> outIdentifiers);
        bool TryFindVirtualMatchForAi(
            Submarine submarine,
            Character actor,
            IReadOnlyCollection<Identifier> identifiersOrTags,
            IReadOnlyCollection<Identifier>? ignoredIdentifiersOrTags,
            bool allowVariants,
            float minCondition,
            bool requireNonEmpty,
            IReadOnlySet<ElnItemKey>? rejectedKeys,
            IReadOnlySet<ushort>? unreachableTerminalIds,
            out ushort gridId,
            out ElnItemKey matchedKey,
            out Item? targetTerminal,
            out bool isWireless);
        bool TryExtractVirtualForAi(
            ushort gridId,
            ushort terminalId,
            Character actor,
            ElnItemKey key,
            float minCondition,
            bool requireNonEmpty,
            Action<Item?> onSpawned);
        IReadOnlyList<ushort> GetVirtualDebugContainers(ushort gridId);
        bool CanActorAccessBusViaTerminal(Character? actor, ushort busId);
        bool CanActorAccessDriveViaTerminal(Character? actor, ushort driveId);
        bool CanActorAccessEntityViaTerminal(Character? actor, ushort entityId);

        Dictionary<Identifier, int> GetUsableItemCountsByIdentifier(ushort gridId);
        Dictionary<Identifier, int> GetTotalItemCountsByIdentifier(ushort gridId);
        Dictionary<Identifier, int> GetPickupOutAutoCraftDeficits(ushort gridId);
        int CountItemsMatchingCondition(ushort gridId, Identifier identifier, float minCondition, float maxCondition);
        int GetSafeDeconstructableCount(ushort gridId, ElnItemKey key);
        string? LastPullFailureReason { get; }
        bool TryPullItemsForMachine(
            ushort gridId,
            IReadOnlyList<ElnMachinePullRequest> requests,
            Inventory targetInventory,
            out int immediateMoved,
            out int pendingVirtualSpawns,
            Func<bool>? isStillValid = null);
        bool TryDepositMachineOutput(ushort gridId, Item item, out ElnResultCode failCode);

        void SetTerminalViewer(ulong clientKey, ushort terminalId, bool isViewing);
        void RemoveViewer(ulong clientKey);

        void Reset();
    }

    public interface IAutomationService
    {
        event Action<ushort, bool>? OnAssemblerActiveChanged;
        void FlushTick(float deltaTime);
        void OnItemRemoved(Item item);
        ElnCommandResult ExecuteCraftOrder(Character? actor, ushort terminalId, uint recipeHash, Identifier targetId, int count, bool autoCraftSubItems);
        ElnCommandResult ExecuteDeconstructOrder(Character? actor, ushort terminalId, ElnItemKey key, int count);
        ElnCommandResult ExecuteCancelJob(Character? actor, ushort terminalId, int jobId);
        ElnCommandResult ExecuteAutoRuleUpdate(Character? actor, ElnNetAutoRuleUpdateRequest req);
        ElnNetAutomationStateSync BuildAutomationState(ushort terminalId);
        IReadOnlySet<Identifier> GetGridSupportedFabricatorIds(ushort gridId);
        int GetActiveJobCount(ushort gridId);
        IReadOnlyList<string> GetActiveJobDiagnostics(ushort gridId);
        void Reset();
    }

    /// <summary>
    /// Static service registry populated by ElnRuntime during plugin initialization and cleared on Dispose.
    /// </summary>
    public static class ElnServices
    {
        public static INetworkService? Network { get; set; }
        public static IStorageService? Storage { get; set; }
        public static IAutomationService? Automation { get; set; }

        public static void Clear()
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
    public static class ElnCommandBus
    {
        public static Action<ushort, bool>? ClientSendTerminalInterest;
        public static Action<ElnNetTerminalAction>? ClientSendTerminalAction;
        public static Action<ElnNetBusConfigUpdate>? ClientSendBusConfigUpdate;
        public static Action<ushort, ushort>? ClientSendBusAutoZone;
        public static Action<ushort, ushort, bool>? ClientSendLinkAction;
        public static Action<ushort>? ClientSendGridDirectoryRequest;
        public static Action<ushort, ElnItemKey>? ClientSendLocateItem;
        public static Action<ElnNetDriveConfigUpdate>? ClientSendDriveConfigUpdate;
        public static Action<ElnNetControllerConfigUpdate>? ClientSendControllerConfigUpdate;
        public static Action<ElnNetWirelessBridgeConfigUpdate>? ClientSendWirelessBridgeConfigUpdate;
        public static Action<ushort>? ClientSendAutomationStateRequest;
        public static Action<ElnNetCraftOrderRequest>? ClientSendCraftOrder;
        public static Action<ElnNetDeconstructOrderRequest>? ClientSendDeconstructOrder;
        public static Action<ushort, int>? ClientSendCancelJob;
        public static Action<ElnNetAutoRuleUpdateRequest>? ClientSendAutoRuleUpdate;
        public static Action<ElnNetLevelEmitterConfigUpdate>? ClientSendLevelEmitterConfigUpdate;
        public static Action<ElnNetFabricatorPullRequest>? ClientSendFabricatorPull;
        public static Action<ElnNetDisplayConfigUpdate>? ClientSendDisplayConfigUpdate;
        public static Action<ElnNetDisplaySwitchToggle>? ClientSendDisplaySwitchToggle;
        public static Action<ElnNetVanillaDisplayBindUpdate>? ClientSendVanillaDisplayBindUpdate;
        public static Action<ElnNetDisplayDirectoryRequest>? ClientSendDisplayDirectoryRequest;
        public static Action<ElnNetPowerHubModeUpdate>? ClientSendPowerHubModeUpdate;
        public static Action<ElnNetWirelessPowerEnrollUpdate>? ClientSendWirelessPowerEnrollUpdate;
        public static Action<ElnNetPackFixtureRequest>? ClientSendPackFixture;
        public static Action<ElnNetDeployFixtureRequest>? ClientSendDeployFixture;

        public static event Action<ushort, ElnCommandResult>? OnCommandFeedback;
        public static event Action<ElnNetGridDirectorySync>? OnGridDirectoryReady;
        public static event Action<ElnNetLocateResult>? OnLocateResult;
        public static event Action<ElnNetAutomationStateSync>? OnAutomationStateReady;
        public static event Action<ushort, List<ELN.Display.ElnDisplayDirectoryEntry>>? OnDisplayDirectoryReady;

        public static void NotifyFeedback(ushort entityId, ElnCommandResult result)
        {
            OnCommandFeedback?.Invoke(entityId, result);
        }

        public static void NotifyGridDirectory(ElnNetGridDirectorySync directory)
        {
            OnGridDirectoryReady?.Invoke(directory);
        }

        public static void NotifyLocateResult(ElnNetLocateResult result)
        {
            OnLocateResult?.Invoke(result);
        }

        public static void NotifyAutomationState(ElnNetAutomationStateSync state)
        {
            OnAutomationStateReady?.Invoke(state);
        }

        public static void NotifyDisplayDirectory(ushort requestEntityId, List<ELN.Display.ElnDisplayDirectoryEntry> entries)
        {
            OnDisplayDirectoryReady?.Invoke(requestEntityId, entries);
        }

        public static void RequestUpdateDisplayConfig(ushort panelId, ELN.Display.ElnDisplayConfig config, Character? actor = null)
        {
            if (panelId == 0 || config == null) { return; }
            ushort masterId = ELN.Display.ElnDisplayClusterManager.ResolveMasterPanelId(panelId);
            string json = ELN.Display.ElnDisplayConfigCodec.Serialize(config);
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Network == null) { return; }
                var res = ElnServices.Network.ExecuteUpdateDisplayConfig(actor, masterId, config);
                NotifyFeedback(masterId, res);
                if (panelId != masterId) { NotifyFeedback(panelId, res); }
            }
            else
            {
                ClientSendDisplayConfigUpdate?.Invoke(new ElnNetDisplayConfigUpdate
                {
                    PanelId = masterId,
                    ConfigJson = json
                });
            }
        }

        public static void RequestToggleDisplaySwitch(ushort panelId, int channel, bool? explicitState = null, Character? actor = null)
        {
            if (panelId == 0) { return; }
            ushort masterId = ELN.Display.ElnDisplayClusterManager.ResolveMasterPanelId(panelId);
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Network == null) { return; }
                var res = ElnServices.Network.ExecuteToggleDisplaySwitch(actor, masterId, channel, explicitState);
                NotifyFeedback(masterId, res);
            }
            else
            {
                ClientSendDisplaySwitchToggle?.Invoke(new ElnNetDisplaySwitchToggle
                {
                    MasterPanelId = masterId,
                    Channel = channel == 2 ? 2 : 1,
                    HasExplicit = explicitState.HasValue,
                    ExplicitState = explicitState ?? false
                });
            }
        }

        public static void RequestVanillaDisplayBind(ushort displayItemId, bool unbind, ELN.Display.ElnVanillaDisplayBinding? binding, Character? actor = null)
        {
            if (displayItemId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                var res = ELN.Display.ElnVanillaDisplayService.ExecuteBindOrUnbind(actor, displayItemId, unbind, binding);
                NotifyFeedback(displayItemId, res);
            }
            else
            {
                ClientSendVanillaDisplayBindUpdate?.Invoke(new ElnNetVanillaDisplayBindUpdate
                {
                    DisplayItemId = displayItemId,
                    Unbind = unbind,
                    BindingJson = binding != null ? ELN.Display.ElnVanillaDisplayCodec.SerializeBinding(binding) : string.Empty
                });
            }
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
                ClientSendDisplayDirectoryRequest?.Invoke(new ElnNetDisplayDirectoryRequest
                {
                    RequestEntityId = requestEntityId
                });
            }
        }

        public static List<ELN.Display.ElnDisplayDirectoryEntry> BuildDisplayDirectory(ushort requestEntityId)
        {
            var entries = new List<ELN.Display.ElnDisplayDirectoryEntry>();
            var requestItem = Entity.FindEntityByID(requestEntityId) as Item;
            var sub = requestItem?.Submarine;

            var clusters = ELN.Display.ElnDisplayClusterManager.GetAllClusters();
            for (int i = 0; i < clusters.Count; i++)
            {
                var c = clusters[i];
                if (c.MasterEntityId == requestEntityId) { continue; }
                if (Entity.FindEntityByID(c.MasterEntityId) is not Item mItem || mItem.Removed) { continue; }
                if (sub != null && mItem.Submarine != sub) { continue; }
                var comp = mItem.GetComponent<Barotrauma.Items.Components.ElnDisplayPanelComponent>();
                if (comp == null) { continue; }
                var cfg = comp.GetConfigSnapshot();
                string title = string.IsNullOrWhiteSpace(cfg.DisplayName) ? $"ELN #{c.MasterEntityId}" : cfg.DisplayName;
                string room = mItem.CurrentHull?.DisplayName?.Value ?? string.Empty;
                entries.Add(new ELN.Display.ElnDisplayDirectoryEntry
                {
                    EntityId = c.MasterEntityId,
                    IsVanillaDisplay = false,
                    Label = string.IsNullOrEmpty(room) ? $"{title} ({c.TilesWide}x{c.TilesHigh})" : $"{title} [{room}] ({c.TilesWide}x{c.TilesHigh})",
                    Summary = $"{cfg.Widgets.Count} widgets",
                    PayloadJson = ELN.Display.ElnDisplayConfigCodec.Serialize(cfg)
                });
            }

            var vanilla = ELN.Display.ElnVanillaDisplayService.GetAllBindingsSnapshot();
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
                entries.Add(new ELN.Display.ElnDisplayDirectoryEntry
                {
                    EntityId = b.DisplayItemId,
                    IsVanillaDisplay = true,
                    Label = $"{prefix} -> {itemName}",
                    Summary = itemName,
                    PayloadJson = ELN.Display.ElnVanillaDisplayCodec.SerializeBinding(b)
                });
            }

            return entries;
        }

        public static void RequestAutomationState(ushort terminalId)
        {
            if (terminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Automation != null)
                {
                    NotifyAutomationState(ElnServices.Automation.BuildAutomationState(terminalId));
                }
            }
            else
            {
                ClientSendAutomationStateRequest?.Invoke(terminalId);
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
                if (ElnServices.Automation == null) { return; }
                var res = ElnServices.Automation.ExecuteCraftOrder(actor, terminalId, recipeHash, targetId, count, autoCraftSubItems);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(ElnServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendCraftOrder?.Invoke(new ElnNetCraftOrderRequest
                {
                    TerminalId = terminalId,
                    RecipeHash = recipeHash,
                    TargetIdentifier = targetId,
                    Count = count,
                    AutoCraftSubItems = autoCraftSubItems
                });
            }
        }

        public static void RequestDeconstructOrder(ushort terminalId, ElnItemKey key, int count, Character? actor = null)
        {
            if (terminalId == 0 || key.Identifier.IsEmpty || count <= 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Automation == null) { return; }
                var res = ElnServices.Automation.ExecuteDeconstructOrder(actor, terminalId, key, count);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(ElnServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendDeconstructOrder?.Invoke(new ElnNetDeconstructOrderRequest
                {
                    TerminalId = terminalId,
                    ItemIdentifier = key.Identifier,
                    Quality = key.Quality,
                    Count = count
                });
            }
        }

        public static void RequestCancelJob(ushort terminalId, int jobId, Character? actor = null)
        {
            if (terminalId == 0 || jobId <= 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Automation == null) { return; }
                var res = ElnServices.Automation.ExecuteCancelJob(actor, terminalId, jobId);
                NotifyFeedback(terminalId, res);
                NotifyAutomationState(ElnServices.Automation.BuildAutomationState(terminalId));
            }
            else
            {
                ClientSendCancelJob?.Invoke(terminalId, jobId);
            }
        }

        public static void RequestAutoRuleUpdate(ElnNetAutoRuleUpdateRequest req, Character? actor = null)
        {
            if (req.TerminalId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Automation == null) { return; }
                var res = ElnServices.Automation.ExecuteAutoRuleUpdate(actor, req);
                NotifyFeedback(req.TerminalId, res);
                NotifyAutomationState(ElnServices.Automation.BuildAutomationState(req.TerminalId));
            }
            else
            {
                ClientSendAutoRuleUpdate?.Invoke(req);
            }
        }

        public static void RequestFabricatorPull(ushort fabricatorItemId, uint recipeHash, int cycles, Character? actor = null)
        {
            if (fabricatorItemId == 0 || recipeHash == 0) { return; }
            int safeCycles = Math.Clamp(cycles, 1, 20);
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecutePullFabricatorIngredients(actor, fabricatorItemId, recipeHash, safeCycles);
                NotifyFeedback(fabricatorItemId, res);
            }
            else
            {
                ClientSendFabricatorPull?.Invoke(new ElnNetFabricatorPullRequest
                {
                    FabricatorId = fabricatorItemId,
                    RecipeHash = recipeHash,
                    Cycles = safeCycles
                });
            }
        }

        public static void RequestUpdateLevelEmitterConfig(ushort emitterId, ElnLevelEmitterConfig config, Character? actor = null)
        {
            if (emitterId == 0 || config == null) { return; }
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Network == null) { return; }
                var res = ElnServices.Network.ExecuteUpdateLevelEmitterConfig(actor, emitterId, config);
                NotifyFeedback(emitterId, res);
            }
            else
            {
                ClientSendLevelEmitterConfigUpdate?.Invoke(new ElnNetLevelEmitterConfigUpdate
                {
                    EmitterId = emitterId,
                    TargetItemId = config.TargetItemId ?? string.Empty,
                    Threshold = Math.Clamp(config.Threshold, 0, 9999),
                    OutputMode = config.OutputMode,
                    OnlyCountUsable = config.OnlyCountUsable
                });
            }
        }

        public static void SetTerminalViewing(ushort terminalId, bool isViewing)
        {
            if (Authority.IsServerAuthority)
            {
                ElnServices.Storage?.SetTerminalViewer(Authority.LocalClientKey, terminalId, isViewing);
            }
            else
            {
                ClientSendTerminalInterest?.Invoke(terminalId, isViewing);
            }
        }

        public static void RequestExtract(ushort terminalId, ElnItemKey key, int count, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteExtract(actor, terminalId, key, count);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new ElnNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = ElnTerminalActionType.Extract,
                    ItemIdentifier = key.Identifier,
                    Quality = key.Quality,
                    Count = count,
                    ItemIds = Array.Empty<ushort>()
                });
            }
        }

        public static void RequestDepositHeldItem(ushort terminalId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteDepositHeldItem(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new ElnNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = ElnTerminalActionType.DepositHeld,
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
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteQuickDeposit(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new ElnNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = ElnTerminalActionType.QuickDeposit,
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
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteDepositItems(actor, terminalId, itemIds);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new ElnNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = ElnTerminalActionType.DepositItems,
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
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteSortContainers(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new ElnNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = ElnTerminalActionType.SortContainers,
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
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteImportCabinetsToDrives(actor, terminalId);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new ElnNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = ElnTerminalActionType.ImportCabinetsToDrives,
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
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteUnpackContainers(actor, terminalId, containerItemIds);
                NotifyFeedback(terminalId, res);
            }
            else
            {
                ClientSendTerminalAction?.Invoke(new ElnNetTerminalAction
                {
                    TerminalId = terminalId,
                    ActionType = ElnTerminalActionType.UnpackContainers,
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

        public static void RequestLocateItem(ushort terminalId, ElnItemKey key, string label)
        {
            if (terminalId == 0 || key.Identifier.IsEmpty) { return; }
            if (Authority.IsServerAuthority)
            {
                var net = ElnServices.Network;
                var storage = ElnServices.Storage;
                if (net == null || storage == null) { return; }
                var grid = net.ResolveGridForTerminal(terminalId);
                var targets = grid != null && grid.IsOnline
                    ? storage.FindContainersHoldingItem(grid.GridId, key)
                    : Array.Empty<ushort>();

                var arr = new ushort[targets.Count];
                for (int i = 0; i < targets.Count; i++) arr[i] = targets[i];

                NotifyLocateResult(new ElnNetLocateResult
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

        public static ElnNetGridDirectorySync BuildGridDirectory(ushort terminalId)
        {
            var net = ElnServices.Network;
            var storage = ElnServices.Storage;
            var grid = net?.ResolveGridForTerminal(terminalId);
            if (grid == null || !grid.IsOnline)
            {
                return new ElnNetGridDirectorySync
                {
                    TerminalId = terminalId,
                    GridId = grid?.GridId ?? 0,
                    IsDebugMode = (grid?.IsDebugGrid ?? false) || ElnDebugMode.Enabled,
                    Controllers = Array.Empty<ElnNetControllerDirectoryEntry>(),
                    Buses = Array.Empty<ElnNetBusDirectoryEntry>(),
                    Drives = Array.Empty<ElnNetDriveDirectoryEntry>(),
                    VirtualContainerIds = Array.Empty<ushort>(),
                    WirelessApIds = Array.Empty<ushort>(),
                    WirelessBridgeIds = Array.Empty<ushort>(),
                    WirelessBridges = Array.Empty<ElnNetWirelessBridgeEntry>()
                };
            }

            var controllerList = new List<ElnNetControllerDirectoryEntry>(grid.OnlineControllerIds.Count);
            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                ushort ctrlId = grid.OnlineControllerIds[i];
                var ctrlItem = Entity.FindEntityByID(ctrlId) as Item;
                var ctrlComp = ctrlItem != null && !ctrlItem.Removed
                    ? ctrlItem.GetComponent<Barotrauma.Items.Components.ElnControllerComponent>()
                    : null;
                if (ctrlComp == null) { continue; }
                controllerList.Add(new ElnNetControllerDirectoryEntry
                {
                    ControllerId = ctrlId,
                    MaxBandwidth = ctrlComp.MaxBandwidth,
                    AdminIdTags = ctrlComp.AdminIdTags ?? string.Empty,
                    CraftIdTags = ctrlComp.CraftIdTags ?? string.Empty,
                    RestartDelaySeconds = ctrlComp.RestartDelaySeconds
                });
            }

            var apArr = new ushort[grid.OnlineWirelessApIds.Count];
            for (int i = 0; i < grid.OnlineWirelessApIds.Count; i++) apArr[i] = grid.OnlineWirelessApIds[i];

            var bridgeArr = new ushort[grid.OnlineWirelessBridgeIds.Count];
            var bridgeEntryList = new List<ElnNetWirelessBridgeEntry>(grid.OnlineWirelessBridgeIds.Count);
            for (int i = 0; i < grid.OnlineWirelessBridgeIds.Count; i++)
            {
                ushort bId = grid.OnlineWirelessBridgeIds[i];
                bridgeArr[i] = bId;
                var bItem = Entity.FindEntityByID(bId) as Item;
                var bComp = bItem != null && !bItem.Removed
                    ? bItem.GetComponent<Barotrauma.Items.Components.ElnWirelessBridgeComponent>()
                    : null;
                bridgeEntryList.Add(new ElnNetWirelessBridgeEntry
                {
                    BridgeId = bId,
                    Channel = bComp?.Channel ?? 1
                });
            }

            var busList = new List<ElnNetBusDirectoryEntry>(grid.OnlineBusIds.Count);
            for (int i = 0; i < grid.OnlineBusIds.Count; i++)
            {
                ushort busId = grid.OnlineBusIds[i];
                var cfg = storage?.GetBusConfig(busId) ?? new ElnBusConfig();
                var linked = net?.GetLinkedContainers(busId);
                ushort[] linkedArr;
                if (linked is ushort[] direct)
                {
                    linkedArr = direct;
                }
                else if (linked != null && linked.Count > 0)
                {
                    linkedArr = new ushort[linked.Count];
                    for (int j = 0; j < linked.Count; j++) linkedArr[j] = linked[j];
                }
                else
                {
                    linkedArr = Array.Empty<ushort>();
                }

                busList.Add(new ElnNetBusDirectoryEntry
                {
                    BusId = busId,
                    Priority = cfg.Priority,
                    Role = cfg.Role,
                    AccessMode = cfg.AccessMode,
                    AllowTags = cfg.AllowTags ?? string.Empty,
                    DenyTags = cfg.DenyTags ?? string.Empty,
                    EvictEmptyItems = cfg.EvictEmptyItems,
                    AutoCraftMissing = cfg.AutoCraftMissing,
                    StockQuota = cfg.StockQuota ?? string.Empty,
                    LinkedContainerIds = linkedArr
                });
            }

            var driveList = new List<ElnNetDriveDirectoryEntry>(grid.OnlineDriveIds.Count);
            for (int i = 0; i < grid.OnlineDriveIds.Count; i++)
            {
                ushort driveId = grid.OnlineDriveIds[i];
                var driveItem = Entity.FindEntityByID(driveId) as Item;
                var driveComp = driveItem != null && !driveItem.Removed
                    ? driveItem.GetComponent<Barotrauma.Items.Components.ElnDriveComponent>()
                    : null;
                var dCfg = storage?.GetDriveConfig(driveId) ?? driveComp?.GetConfig() ?? new ElnDriveConfig();
                var cellSummaries = new List<ElnNetCellSummary>();
                if (driveComp != null)
                {
                    var cellItems = driveComp.GetPluggedCellItems();
                    for (int c = 0; c < cellItems.Count; c++)
                    {
                        var ci = cellItems[c];
                        var cellComp = ci.GetComponent<Barotrauma.Items.Components.ElnStorageCellComponent>();
                        if (cellComp == null) { continue; }
                        cellSummaries.Add(new ElnNetCellSummary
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
                }

                driveList.Add(new ElnNetDriveDirectoryEntry
                {
                    DriveId = driveId,
                    Priority = dCfg.Priority,
                    AccessMode = dCfg.AccessMode,
                    AllowTags = dCfg.AllowTags ?? string.Empty,
                    DenyTags = dCfg.DenyTags ?? string.Empty,
                    Cells = cellSummaries.ToArray()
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

            return new ElnNetGridDirectorySync
            {
                TerminalId = terminalId,
                GridId = grid.GridId,
                IsDebugMode = grid.IsDebugGrid || ElnDebugMode.Enabled,
                Controllers = controllerList.ToArray(),
                Buses = busList.ToArray(),
                Drives = driveList.ToArray(),
                VirtualContainerIds = virtualArr,
                WirelessApIds = apArr,
                WirelessBridgeIds = bridgeArr,
                WirelessBridges = bridgeEntryList.ToArray()
            };
        }

        public static void RequestUpdateControllerConfig(ushort controllerId, ElnControllerConfig config, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Network == null) { return; }
                var res = ElnServices.Network.ExecuteUpdateControllerConfig(actor, controllerId, config);
                NotifyFeedback(controllerId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != controllerId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendControllerConfigUpdate?.Invoke(new ElnNetControllerConfigUpdate
                {
                    ControllerId = controllerId,
                    AdminIdTags = config.AdminIdTags ?? string.Empty,
                    CraftIdTags = config.CraftIdTags ?? string.Empty,
                    RestartDelaySeconds = Math.Clamp(config.RestartDelaySeconds, 0f, 30f),
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestUpdatePowerHubMode(
            ushort hubId,
            ELN.Power.ElnPowerHubMode mode,
            Character? actor = null,
            ushort sourceTerminalId = 0,
            float reserveRatio = -1f,
            float chargeRateLimitRatio = -1f)
        {
            if (hubId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Network == null) { return; }
                var res = ElnServices.Network.ExecuteUpdatePowerHubMode(actor, hubId, mode, reserveRatio, chargeRateLimitRatio);
                NotifyFeedback(hubId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != hubId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendPowerHubModeUpdate?.Invoke(new ElnNetPowerHubModeUpdate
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
            ELN.Power.ElnWirelessPowerAction action,
            ELN.Power.ElnPowerPriorityTier explicitTier = ELN.Power.ElnPowerPriorityTier.Standard,
            Character? actor = null,
            ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                var res = ELN.Power.ElnWirelessPowerGridService.ExecuteAction(actor, sourceEntityId, targetEntityId, action, explicitTier);
                if (sourceEntityId != 0) { NotifyFeedback(sourceEntityId, res); }
                if (targetEntityId != 0 && targetEntityId != sourceEntityId) { NotifyFeedback(targetEntityId, res); }
                if (sourceTerminalId != 0 && sourceTerminalId != sourceEntityId && sourceTerminalId != targetEntityId) { NotifyFeedback(sourceTerminalId, res); }
            }
            else
            {
                ClientSendWirelessPowerEnrollUpdate?.Invoke(new ElnNetWirelessPowerEnrollUpdate
                {
                    SourceEntityId = sourceEntityId,
                    TargetEntityId = targetEntityId,
                    Action = (byte)action,
                    ExplicitTier = (byte)explicitTier
                });
            }
        }

        public static void RequestSetWirelessPowerProfile(
            ushort sourceEntityId,
            ELN.Power.ElnPowerGridProfile profile,
            Character? actor = null,
            ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                var res = ELN.Power.ElnWirelessPowerGridService.ExecuteSetProfile(actor, sourceEntityId, profile);
                if (sourceEntityId != 0) { NotifyFeedback(sourceEntityId, res); }
                if (sourceTerminalId != 0 && sourceTerminalId != sourceEntityId) { NotifyFeedback(sourceTerminalId, res); }
            }
            else
            {
                ClientSendWirelessPowerEnrollUpdate?.Invoke(new ElnNetWirelessPowerEnrollUpdate
                {
                    SourceEntityId = sourceEntityId,
                    TargetEntityId = 0,
                    Action = (byte)ELN.Power.ElnWirelessPowerAction.SetProfile,
                    ExplicitTier = (byte)profile
                });
            }
        }

        public static void RequestPackFixture(ushort targetEntityId, Character? actor = null, bool vacuumToMe = false)
        {
            if (targetEntityId == 0) { return; }
            if (Authority.IsServerAuthority)
            {
                var res = ElnFixtureRelocatorService.ExecutePackFixture(actor, targetEntityId, vacuumToMe);
                NotifyFeedback(targetEntityId, res);
            }
            else
            {
                ClientSendPackFixture?.Invoke(new ElnNetPackFixtureRequest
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
                var res = ElnFixtureRelocatorService.ExecuteDeployFixture(actor, packedItemId, worldPosition, flippedX);
                NotifyFeedback(packedItemId, res);
            }
            else
            {
                ClientSendDeployFixture?.Invoke(new ElnNetDeployFixtureRequest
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
                if (ElnServices.Network == null) { return; }
                var res = ElnServices.Network.ExecuteUpdateWirelessBridgeConfig(actor, bridgeId, channel);
                NotifyFeedback(bridgeId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != bridgeId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendWirelessBridgeConfigUpdate?.Invoke(new ElnNetWirelessBridgeConfigUpdate
                {
                    BridgeId = bridgeId,
                    Channel = channel,
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestUpdateDriveConfig(ushort driveId, ElnDriveConfig config, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteUpdateDriveConfig(actor, driveId, config);
                NotifyFeedback(driveId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != driveId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendDriveConfigUpdate?.Invoke(new ElnNetDriveConfigUpdate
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

        public static void RequestUpdateBusConfig(ushort busId, ElnBusConfig config, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteUpdateBusConfig(actor, busId, config);
                NotifyFeedback(busId, res);
                if (sourceTerminalId != 0 && sourceTerminalId != busId)
                {
                    NotifyFeedback(sourceTerminalId, res);
                }
            }
            else
            {
                ClientSendBusConfigUpdate?.Invoke(new ElnNetBusConfigUpdate
                {
                    BusId = busId,
                    Priority = config.Priority,
                    Role = config.Role,
                    AccessMode = config.AccessMode,
                    AllowTags = config.AllowTags ?? string.Empty,
                    DenyTags = config.DenyTags ?? string.Empty,
                    EvictEmptyItems = config.EvictEmptyItems,
                    AutoCraftMissing = config.AutoCraftMissing,
                    StockQuota = config.StockQuota ?? string.Empty,
                    SourceTerminalId = sourceTerminalId
                });
            }
        }

        public static void RequestAutoZoneBus(ushort busId, Character? actor = null, ushort sourceTerminalId = 0)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Storage == null) { return; }
                var res = ElnServices.Storage.ExecuteAutoZoneBus(actor, busId);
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

        public static void RequestLinkBus(ushort busId, ushort containerItemId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Network == null) { return; }
                var busGrid = ElnServices.Network.GetGridForEntity(busId);
                if (actor != null && busGrid != null && !ElnServices.Network.HasAdminPermission(actor, busGrid.GridId))
                {
                    NotifyFeedback(busId, ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied"));
                    return;
                }

                bool ok = ElnServices.Network.TryLinkBusToContainer(busId, containerItemId, out var reason);
                NotifyFeedback(busId, ok
                    ? ElnCommandResult.Ok(1, "eln.msg.linked")
                    : ElnCommandResult.Fail(MapLinkReason(reason), $"eln.linkfail.{reason.ToString().ToLowerInvariant()}"));
            }
            else
            {
                ClientSendLinkAction?.Invoke(busId, containerItemId, true);
            }
        }

        public static void RequestUnlinkBus(ushort busId, ushort containerItemId, Character? actor = null)
        {
            if (Authority.IsServerAuthority)
            {
                if (ElnServices.Network == null) { return; }
                var busGrid = ElnServices.Network.GetGridForEntity(busId);
                if (actor != null && busGrid != null && !ElnServices.Network.HasAdminPermission(actor, busGrid.GridId))
                {
                    NotifyFeedback(busId, ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied"));
                    return;
                }

                bool ok = ElnServices.Network.TryUnlinkBusFromContainer(busId, containerItemId);
                NotifyFeedback(busId, ok
                    ? ElnCommandResult.Ok(1, "eln.msg.unlinked")
                    : ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.linkfail.notlinked"));
            }
            else
            {
                ClientSendLinkAction?.Invoke(busId, containerItemId, false);
            }
        }

        public static void ClearTransports()
        {
            ClientSendTerminalInterest = null;
            ClientSendTerminalAction = null;
            ClientSendBusConfigUpdate = null;
            ClientSendBusAutoZone = null;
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
            ClientSendLevelEmitterConfigUpdate = null;
            ClientSendFabricatorPull = null;
            ClientSendDisplayConfigUpdate = null;
            ClientSendDisplaySwitchToggle = null;
            ClientSendVanillaDisplayBindUpdate = null;
            ClientSendDisplayDirectoryRequest = null;
            ClientSendPowerHubModeUpdate = null;
            ClientSendWirelessPowerEnrollUpdate = null;
            ClientSendPackFixture = null;
            ClientSendDeployFixture = null;
            OnCommandFeedback = null;
            OnGridDirectoryReady = null;
            OnLocateResult = null;
            OnAutomationStateReady = null;
            OnDisplayDirectoryReady = null;
        }

        private static ElnResultCode MapLinkReason(ElnLinkFailReason reason) => reason switch
        {
            ElnLinkFailReason.NotSameTeam => ElnResultCode.Unauthorized,
            ElnLinkFailReason.OutpostProtected => ElnResultCode.Unauthorized,
            ElnLinkFailReason.OutOfRange => ElnResultCode.OutOfRange,
            ElnLinkFailReason.MaxTargetsReached => ElnResultCode.ContainerFull,
            _ => ElnResultCode.InvalidTarget
        };
    }
}
