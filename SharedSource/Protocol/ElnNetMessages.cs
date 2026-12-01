using System;
using Barotrauma;
using ELN.Core;

namespace ELN.Protocol
{
    public enum ElnNetHeader
    {
        TerminalInterest = 1,
        TerminalAction = 2,
        BusConfigUpdate = 3,
        BusAutoZone = 4,
        LinkAction = 5,
        GridDirectoryRequest = 6,
        LocateItemRequest = 7,
        DriveConfigUpdate = 8,
        AutomationStateRequest = 9,

        TerminalSnapshot = 10,
        TerminalDelta = 11,
        CommandFeedback = 12,
        BusConfigSync = 13,
        LinkDelta = 14,
        LinkFullSync = 15,
        GridStatusSync = 16,
        GridDirectorySync = 17,
        LocateResult = 18,
        CraftOrderRequest = 19,
        DeconstructOrderRequest = 20,
        CancelJobRequest = 21,
        AutomationStateSync = 22,
        ControllerConfigUpdate = 23,
        WirelessBridgeConfigUpdate = 24,
        WirelessBridgeConfigSync = 25,
        AssemblerStateSync = 26,
        AutoRuleUpdateRequest = 27,
        LevelEmitterConfigUpdate = 28,
        LevelEmitterConfigSync = 29,
        FabricatorPullRequest = 30,
        DisplayConfigUpdate = 31,
        DisplayConfigSync = 32,
        DisplayTelemetrySync = 33,
        DisplaySwitchToggle = 34,
        VanillaDisplayBindUpdate = 35,
        VanillaDisplayBindSync = 36,
        DisplayDirectoryRequest = 37,
        DisplayDirectorySync = 38,
        PowerHubModeUpdate = 39,
        PowerHubModeSync = 40,
        WirelessPowerEnrollUpdate = 41,
        WirelessPowerStateSync = 42,
        PackFixtureRequest = 43,
        DeployFixtureRequest = 44
    }

    public enum ElnTerminalActionType
    {
        Extract = 0,
        DepositHeld = 1,
        QuickDeposit = 2,
        DepositItems = 3,
        SortContainers = 4,
        ImportCabinetsToDrives = 5,
        UnpackContainers = 6
    }

    [NetworkSerialize]
    public struct ElnNetTerminalInterest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public bool IsViewing;
    }

    [NetworkSerialize]
    public struct ElnNetTerminalAction : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ElnTerminalActionType ActionType;

        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public int Count;

        [NetworkSerialize]
        public ushort[] ItemIds;
    }

    [NetworkSerialize]
    public struct ElnNetBusConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public ElnBusRole Role;

        [NetworkSerialize]
        public ElnAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;

        [NetworkSerialize]
        public bool EvictEmptyItems;

        [NetworkSerialize]
        public bool AutoCraftMissing;

        [NetworkSerialize]
        public string StockQuota;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct ElnNetBusAutoZone : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct ElnNetLinkAction : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort ContainerItemId;

        [NetworkSerialize]
        public bool IsLink;
    }

    [NetworkSerialize]
    public struct ElnNetItemEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier Identifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public int UsableCount;

        [NetworkSerialize]
        public int DegradedCount;

        [NetworkSerialize]
        public int MaxStackSize;
    }

    [NetworkSerialize]
    public struct ElnNetGridHeader : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort GridId;

        [NetworkSerialize]
        public ElnNetworkStatus Status;

        [NetworkSerialize]
        public int BandwidthUsed;

        [NetworkSerialize]
        public int BandwidthMax;

        [NetworkSerialize]
        public int LinkedCabinetCount;

        [NetworkSerialize]
        public int UsedSlots;

        [NetworkSerialize]
        public int TotalSlots;

        [NetworkSerialize]
        public int MountedCellCount;

        [NetworkSerialize]
        public int UsedBytes;

        [NetworkSerialize]
        public int TotalBytes;

        [NetworkSerialize]
        public bool IsDebugMode;

        [NetworkSerialize]
        public bool IsWireless;

        [NetworkSerialize]
        public bool IsEmergencyColdStart;
    }

    [NetworkSerialize]
    public struct ElnNetTerminalSnapshot : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ElnNetGridHeader Header;

        [NetworkSerialize]
        public ElnNetItemEntry[] Entries;
    }

    [NetworkSerialize]
    public struct ElnNetTerminalDelta : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ElnNetGridHeader Header;

        [NetworkSerialize]
        public ElnNetItemEntry[] Upserted;

        [NetworkSerialize]
        public ElnItemKey[] Removed;
    }

    [NetworkSerialize]
    public struct ElnNetCommandFeedback : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EntityId;

        [NetworkSerialize]
        public bool Success;

        [NetworkSerialize]
        public ElnResultCode Code;

        [NetworkSerialize]
        public int MovedCount;

        [NetworkSerialize]
        public string MessageKey;
    }

    [NetworkSerialize]
    public struct ElnNetBusConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public ElnBusRole Role;

        [NetworkSerialize]
        public ElnAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;

        [NetworkSerialize]
        public bool EvictEmptyItems;

        [NetworkSerialize]
        public bool AutoCraftMissing;

        [NetworkSerialize]
        public string StockQuota;

        [NetworkSerialize]
        public ushort[] LinkedContainerIds;
    }

    [NetworkSerialize]
    public struct ElnNetLinkEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort ContainerItemId;
    }

    [NetworkSerialize]
    public struct ElnLinkDeltaPacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort ContainerItemId;

        [NetworkSerialize]
        public bool IsLinked;
    }

    [NetworkSerialize]
    public struct ElnLinkFullSyncPacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public ElnNetLinkEntry[] ActiveLinks;
    }

    [NetworkSerialize]
    public struct ElnNetGridStatusSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ElnNetGridHeader Header;
    }

    [NetworkSerialize]
    public struct ElnNetGridDirectoryRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;
    }

    [NetworkSerialize]
    public struct ElnNetLocateItemRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Quality;
    }

    [NetworkSerialize]
    public struct ElnNetBusDirectoryEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public ElnBusRole Role;

        [NetworkSerialize]
        public ElnAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;

        [NetworkSerialize]
        public bool EvictEmptyItems;

        [NetworkSerialize]
        public bool AutoCraftMissing;

        [NetworkSerialize]
        public string StockQuota;

        [NetworkSerialize]
        public ushort[] LinkedContainerIds;
    }

    [NetworkSerialize]
    public struct ElnNetDriveConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DriveId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public ElnAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct ElnNetCellSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort CellId;

        [NetworkSerialize]
        public Identifier PrefabId;

        [NetworkSerialize]
        public int UsedBytes;

        [NetworkSerialize]
        public int MaxBytes;

        [NetworkSerialize]
        public int UsedTypes;

        [NetworkSerialize]
        public int MaxTypes;

        [NetworkSerialize]
        public int StoredItemCount;
    }

    [NetworkSerialize]
    public struct ElnNetDriveDirectoryEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DriveId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public ElnAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;

        [NetworkSerialize]
        public ElnNetCellSummary[] Cells;
    }

    [NetworkSerialize]
    public struct ElnNetControllerDirectoryEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ControllerId;

        [NetworkSerialize]
        public int MaxBandwidth;

        [NetworkSerialize]
        public string AdminIdTags;

        [NetworkSerialize]
        public string CraftIdTags;

        [NetworkSerialize]
        public float RestartDelaySeconds;
    }

    [NetworkSerialize]
    public struct ElnNetControllerConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ControllerId;

        [NetworkSerialize]
        public string AdminIdTags;

        [NetworkSerialize]
        public string CraftIdTags;

        [NetworkSerialize]
        public float RestartDelaySeconds;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct ElnNetWirelessBridgeEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BridgeId;

        [NetworkSerialize]
        public int Channel;
    }

    [NetworkSerialize]
    public struct ElnNetWirelessBridgeConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BridgeId;

        [NetworkSerialize]
        public int Channel;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct ElnNetWirelessBridgeConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BridgeId;

        [NetworkSerialize]
        public int Channel;
    }

    [NetworkSerialize]
    public struct ElnNetAssemblerStateSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EntityId;

        [NetworkSerialize]
        public bool IsActive;
    }

    [NetworkSerialize]
    public struct ElnNetGridDirectorySync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ushort GridId;

        [NetworkSerialize]
        public bool IsDebugMode;

        [NetworkSerialize]
        public ElnNetControllerDirectoryEntry[] Controllers;

        [NetworkSerialize]
        public ElnNetBusDirectoryEntry[] Buses;

        [NetworkSerialize]
        public ElnNetDriveDirectoryEntry[] Drives;

        [NetworkSerialize]
        public ushort[] VirtualContainerIds;

        [NetworkSerialize]
        public ushort[] WirelessApIds;

        [NetworkSerialize]
        public ushort[] WirelessBridgeIds;

        [NetworkSerialize]
        public ElnNetWirelessBridgeEntry[] WirelessBridges;
    }

    [NetworkSerialize]
    public struct ElnNetLocateResult : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ushort[] TargetEntityIds;

        [NetworkSerialize]
        public string Label;
    }

    [NetworkSerialize]
    public struct ElnNetAutomationStateRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;
    }

    [NetworkSerialize]
    public struct ElnNetCraftOrderRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public uint RecipeHash;

        [NetworkSerialize]
        public Identifier TargetIdentifier;

        [NetworkSerialize]
        public int Count;

        [NetworkSerialize]
        public bool AutoCraftSubItems;
    }

    [NetworkSerialize]
    public struct ElnNetDeconstructOrderRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public int Count;
    }

    [NetworkSerialize]
    public struct ElnNetCancelJobRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public int JobId;
    }

    [NetworkSerialize]
    public struct ElnNetMachineSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EntityId;

        [NetworkSerialize]
        public Identifier PrefabId;

        [NetworkSerialize]
        public ElnMachineKind Kind;

        [NetworkSerialize]
        public bool HasPower;

        [NetworkSerialize]
        public bool IsBusy;

        [NetworkSerialize]
        public int ActiveJobId;

        [NetworkSerialize]
        public float Progress;

        [NetworkSerialize]
        public Identifier ActiveTargetId;

        [NetworkSerialize]
        public string SupportedFabricators;
    }

    [NetworkSerialize]
    public struct ElnNetJobSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public int JobId;

        [NetworkSerialize]
        public ElnJobKind Kind;

        [NetworkSerialize]
        public ElnJobState State;

        [NetworkSerialize]
        public Identifier TargetIdentifier;

        [NetworkSerialize]
        public int TargetQuality;

        [NetworkSerialize]
        public int CompletedCycles;

        [NetworkSerialize]
        public int TotalCycles;

        [NetworkSerialize]
        public ushort AssignedMachineId;

        [NetworkSerialize]
        public float Progress;

        [NetworkSerialize]
        public int ActiveWorkerCount;

        [NetworkSerialize]
        public bool IsAutoRule;

        [NetworkSerialize]
        public string StatusKey;
    }

    [NetworkSerialize]
    public struct ElnNetConditionStockEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier Identifier;

        [NetworkSerialize]
        public int MinCondPermille;

        [NetworkSerialize]
        public int MaxCondPermille;

        [NetworkSerialize]
        public int Count;
    }

    [NetworkSerialize]
    public struct ElnNetAutoRuleUpdateRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ElnAutoRuleAction Action;

        [NetworkSerialize]
        public int RuleId;

        [NetworkSerialize]
        public ElnAutoRuleKind Kind;

        [NetworkSerialize]
        public Identifier TargetIdentifier;

        [NetworkSerialize]
        public uint RecipeHash;

        [NetworkSerialize]
        public int TargetCount;

        [NetworkSerialize]
        public int TriggerBelow;

        [NetworkSerialize]
        public bool Enabled;
    }

    [NetworkSerialize]
    public struct ElnNetAutoRuleEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public int RuleId;

        [NetworkSerialize]
        public ElnAutoRuleKind Kind;

        [NetworkSerialize]
        public Identifier TargetIdentifier;

        [NetworkSerialize]
        public uint RecipeHash;

        [NetworkSerialize]
        public int TargetCount;

        [NetworkSerialize]
        public int TriggerBelow;

        [NetworkSerialize]
        public bool Enabled;

        [NetworkSerialize]
        public int CurrentCount;

        [NetworkSerialize]
        public int InFlightCount;

        [NetworkSerialize]
        public ElnAutoRuleStatus Status;
    }

    [NetworkSerialize]
    public struct ElnNetMissingMaterialSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier Identifier;

        [NetworkSerialize]
        public int MissingCount;
    }

    [NetworkSerialize]
    public struct ElnNetLevelEmitterConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EmitterId;

        [NetworkSerialize]
        public string TargetItemId;

        [NetworkSerialize]
        public int Threshold;

        [NetworkSerialize]
        public ElnEmitterOutputMode OutputMode;

        [NetworkSerialize]
        public bool OnlyCountUsable;
    }

    [NetworkSerialize]
    public struct ElnNetLevelEmitterConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EmitterId;

        [NetworkSerialize]
        public string TargetItemId;

        [NetworkSerialize]
        public int Threshold;

        [NetworkSerialize]
        public ElnEmitterOutputMode OutputMode;

        [NetworkSerialize]
        public bool OnlyCountUsable;
    }

    [NetworkSerialize]
    public struct ElnNetAutomationStateSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ushort GridId;

        [NetworkSerialize]
        public ElnNetMachineSummary[] Machines;

        [NetworkSerialize]
        public ElnNetJobSummary[] Jobs;

        [NetworkSerialize]
        public ElnNetConditionStockEntry[] ConditionStocks;

        [NetworkSerialize]
        public ElnNetAutoRuleEntry[] AutoRules;

        [NetworkSerialize]
        public ElnNetMissingMaterialSummary[] DeficitSummary;

        [NetworkSerialize]
        public bool AutoRefillEmptyEnabled;
    }

    [NetworkSerialize]
    public struct ElnNetFabricatorPullRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort FabricatorId;

        [NetworkSerialize]
        public uint RecipeHash;

        [NetworkSerialize]
        public int Cycles;
    }

    [NetworkSerialize]
    public struct ElnNetDisplayConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort PanelId;

        [NetworkSerialize]
        public string ConfigJson;
    }

    [NetworkSerialize]
    public struct ElnNetDisplayConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort PanelId;

        [NetworkSerialize]
        public string ConfigJson;
    }

    [NetworkSerialize]
    public struct ElnNetDisplayTelemetrySync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort MasterPanelId;

        [NetworkSerialize]
        public string TelemetryJson;
    }

    [NetworkSerialize]
    public struct ElnNetDisplaySwitchToggle : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort MasterPanelId;

        [NetworkSerialize]
        public int Channel;

        [NetworkSerialize]
        public bool HasExplicit;

        [NetworkSerialize]
        public bool ExplicitState;
    }

    [NetworkSerialize]
    public struct ElnNetVanillaDisplayBindUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DisplayItemId;

        [NetworkSerialize]
        public bool Unbind;

        [NetworkSerialize]
        public string BindingJson;
    }

    [NetworkSerialize]
    public struct ElnNetVanillaDisplayBindSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DisplayItemId;

        [NetworkSerialize]
        public bool Bound;

        [NetworkSerialize]
        public string BindingJson;
    }

    [NetworkSerialize]
    public struct ElnNetDisplayDirectoryRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort RequestEntityId;
    }

    [NetworkSerialize]
    public struct ElnNetDisplayDirectorySync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort RequestEntityId;

        [NetworkSerialize]
        public string DirectoryJson;
    }

    [NetworkSerialize]
    public struct ElnNetPowerHubModeUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort HubId;

        [NetworkSerialize]
        public int Mode;

        [NetworkSerialize]
        public ushort SourceTerminalId;

        [NetworkSerialize]
        public float ReserveRatio;

        [NetworkSerialize]
        public float ChargeRateLimitRatio;
    }

    [NetworkSerialize]
    public struct ElnNetPowerHubModeSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort HubId;

        [NetworkSerialize]
        public int Mode;

        [NetworkSerialize]
        public float ReserveRatio;

        [NetworkSerialize]
        public float ChargeRateLimitRatio;
    }

    [NetworkSerialize]
    public struct ElnNetWirelessPowerEnrollUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort SourceEntityId;

        [NetworkSerialize]
        public ushort TargetEntityId;

        [NetworkSerialize]
        public byte Action;

        [NetworkSerialize]
        public byte ExplicitTier;
    }

    [NetworkSerialize]
    public struct ElnNetWirelessPowerStateSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public int SubmarineId;

        [NetworkSerialize]
        public string EntriesJson;

        [NetworkSerialize]
        public float Tier0Voltage;

        [NetworkSerialize]
        public float Tier1Voltage;

        [NetworkSerialize]
        public float Tier2Voltage;

        [NetworkSerialize]
        public bool IsShedding;

        [NetworkSerialize]
        public float TotalDemandWatts;

        [NetworkSerialize]
        public float Tier0DemandWatts;

        [NetworkSerialize]
        public float Tier1DemandWatts;

        [NetworkSerialize]
        public float Tier2DemandWatts;

        [NetworkSerialize]
        public byte ActiveProfile;

        [NetworkSerialize]
        public float Ema5sDemandWatts;

        [NetworkSerialize]
        public float Ema30sDemandWatts;
    }

    [NetworkSerialize]
    public struct ElnNetPackFixtureRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TargetEntityId;

        [NetworkSerialize]
        public bool VacuumToMe;
    }

    [NetworkSerialize]
    public struct ElnNetDeployFixtureRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort PackedItemId;

        [NetworkSerialize]
        public float WorldX;

        [NetworkSerialize]
        public float WorldY;

        [NetworkSerialize]
        public bool FlippedX;
    }
}
