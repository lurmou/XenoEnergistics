using System;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Protocol
{
    public enum XeNetHeader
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
        DeployFixtureRequest = 44,
        HudTelemetrySubscribe = 45,
        PackedFixtureSync = 46,
        TerminalPresetUpdate = 47,
        TerminalPresetSync = 48,
        BusRebalance = 49,
        StoreDeliverToXeIntent = 50,
        StoreDeliverToXeResult = 51,
        FloorCollectorScanRequest = 52,
        FloorCollectorScanResult = 53,
        FloorCollectorCollectRequest = 54,
        DockTransferStatusRequest = 55,
        DockTransferStatusResult = 56,
        DockTransferExecuteRequest = 57,
        ControllerConfigSync = 58,
        CellSellProtectSync = 59,
        StoreVirtualStockRequest = 60,
        StoreVirtualStockSync = 61,
        VanillaDisplayVisualSync = 62,
        StatusMonitorSearchRequest = 63,
        StatusMonitorSearchResult = 64,
        ProtocolVersionSync = 65,
        DriveConfigSync = 66,
        VanillaLinkSync = 67,
        ApiExtractItemRequest = 68,
        DeconReturnOutputRequest = 69,
        FabReturnInputRequest = 70,
        PowerTelemetrySync = 71
    }

    public static class XeNetLimits
    {
        public const int MaxTerminalActionItemIds = 128;
        public const int MaxTerminalEntries = 4096;
        public const int MaxDirectoryEntries = 512;
        public const int MaxMediumEntries = 256;
        public const int MaxSmallEntries = 128;

        public static T[] ClampArray<T>(T[]? source, int maxLen)
        {
            if (source == null || source.Length == 0 || maxLen <= 0)
            {
                return Array.Empty<T>();
            }
            if (source.Length <= maxLen)
            {
                return source;
            }
            var trimmed = new T[maxLen];
            Array.Copy(source, trimmed, maxLen);
            return trimmed;
        }
    }

    public static class XeNetProtocol
    {
        public static readonly uint SchemaVersion = ComputeSchemaVersion();

        public static uint ComputeSchemaVersion()
        {
            const uint FnvOffset = 2166136261u;
            const uint FnvPrime = 16777619u;
            uint hash = FnvOffset;

            static uint MixString(uint h, string? s)
            {
                if (!string.IsNullOrEmpty(s))
                {
                    for (int c = 0; c < s.Length; c++)
                    {
                        h ^= s[c];
                        h *= FnvPrime;
                    }
                }
                h ^= 0u;
                return h * FnvPrime;
            }

            static uint MixInt(uint h, int v)
            {
                h ^= unchecked((uint)v);
                return h * FnvPrime;
            }

            var names = Enum.GetNames(typeof(XeNetHeader));
            var values = (XeNetHeader[])Enum.GetValues(typeof(XeNetHeader));
            for (int i = 0; i < names.Length && i < values.Length; i++)
            {
                hash = MixString(hash, names[i]);
                hash = MixInt(hash, (int)values[i]);
            }

            var asm = typeof(XeNetProtocol).Assembly;
            var structs = new System.Collections.Generic.List<Type>();
            foreach (var t in asm.GetTypes())
            {
                if (t.IsValueType && t.IsPublic &&
                    string.Equals(t.Namespace, "XenoEnergistics.Protocol", StringComparison.Ordinal) &&
                    typeof(INetSerializableStruct).IsAssignableFrom(t))
                {
                    structs.Add(t);
                }
            }
            structs.Sort(static (a, b) => string.Compare(a.FullName, b.FullName, StringComparison.Ordinal));

            for (int s = 0; s < structs.Count; s++)
            {
                var st = structs[s];
                hash = MixString(hash, st.FullName);

                var fields = st.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                var serFields = new System.Collections.Generic.List<(System.Reflection.FieldInfo Field, NetworkSerialize Attr)>(fields.Length);
                for (int f = 0; f < fields.Length; f++)
                {
                    var attr = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<NetworkSerialize>(fields[f]);
                    if (attr != null)
                    {
                        serFields.Add((fields[f], attr));
                    }
                }
                serFields.Sort(static (a, b) =>
                {
                    int ord = a.Attr.OrderKey.CompareTo(b.Attr.OrderKey);
                    return ord != 0 ? ord : string.Compare(a.Field.Name, b.Field.Name, StringComparison.Ordinal);
                });

                for (int f = 0; f < serFields.Count; f++)
                {
                    var (field, attr) = serFields[f];
                    hash = MixString(hash, field.Name);
                    hash = MixString(hash, field.FieldType.FullName);
                    hash = MixInt(hash, attr.OrderKey);
                    hash = MixInt(hash, attr.ArrayMaxSize);
                    hash = MixInt(hash, attr.MinValueInt);
                    hash = MixInt(hash, attr.MaxValueInt);
                    hash = MixInt(hash, attr.NumberOfBits);
                }
            }
            return hash;
        }
    }

    public enum XeTerminalActionType
    {
        Extract = 0,
        DepositHeld = 1,
        QuickDeposit = 2,
        DepositItems = 3,
        SortContainers = 4,
        ImportCabinetsToDrives = 5,
        UnpackContainers = 6,
        ToggleAiLock = 7,
        PurgeMissingItem = 8
    }

    [NetworkSerialize]
    public struct XeNetTerminalInterest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public bool IsViewing;
    }

    [NetworkSerialize]
    public struct XeNetTerminalAction : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public XeTerminalActionType ActionType;

        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public string VariantKey;

        [NetworkSerialize]
        public int Count;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalActionItemIds)]
        public ushort[] ItemIds;
    }

    [NetworkSerialize]
    public struct XeNetBusRulePayload : INetSerializableStruct
    {
        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public XeBusRole Role;

        [NetworkSerialize]
        public XeAccessMode AccessMode;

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
        public string KeepList;

        [NetworkSerialize]
        public bool InvertKeepList;

        [NetworkSerialize]
        public bool AutoReclaimExcess;

        [NetworkSerialize]
        public bool ReclaimUnlisted;

        [NetworkSerialize]
        public bool RestockFromCellsOnly;

        [NetworkSerialize]
        public bool AllowLockedAutomation;

        public static XeNetBusRulePayload FromConfig(XeBusConfig? config)
        {
            if (config == null)
            {
                return new XeNetBusRulePayload
                {
                    Role = XeBusRole.Storage,
                    AccessMode = XeAccessMode.ReadWrite,
                    AllowTags = string.Empty,
                    DenyTags = string.Empty,
                    StockQuota = string.Empty,
                    KeepList = string.Empty
                };
            }

            return new XeNetBusRulePayload
            {
                Priority = config.Priority,
                Role = config.Role,
                AccessMode = config.AccessMode,
                AllowTags = config.AllowTags ?? string.Empty,
                DenyTags = config.DenyTags ?? string.Empty,
                EvictEmptyItems = config.EvictEmptyItems,
                AutoCraftMissing = config.AutoCraftMissing,
                StockQuota = config.StockQuota ?? string.Empty,
                KeepList = config.KeepList ?? string.Empty,
                InvertKeepList = config.InvertKeepList,
                AutoReclaimExcess = config.AutoReclaimExcess,
                ReclaimUnlisted = config.ReclaimUnlisted,
                RestockFromCellsOnly = config.RestockFromCellsOnly,
                AllowLockedAutomation = config.AllowLockedAutomation
            };
        }

        public readonly XeBusConfig ToConfig()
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

        public readonly string ToSignature()
        {
            return $"{Priority}:{(int)Role}:{(int)AccessMode}:{EvictEmptyItems}:{AutoCraftMissing}:{InvertKeepList}:{AutoReclaimExcess}:{ReclaimUnlisted}:{RestockFromCellsOnly}:{AllowLockedAutomation}:{AllowTags ?? ""}|{DenyTags ?? ""}|{StockQuota ?? ""}|{KeepList ?? ""}";
        }
    }

    [NetworkSerialize]
    public struct XeNetBusConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public XeNetBusRulePayload Rule;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetBusRebalance : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetBusAutoZone : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetLinkAction : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort ContainerItemId;

        [NetworkSerialize]
        public bool IsLink;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetItemEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier Identifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public string VariantKey;

        [NetworkSerialize]
        public int UsableCount;

        [NetworkSerialize]
        public int DegradedCount;

        [NetworkSerialize]
        public int MaxStackSize;

        [NetworkSerialize]
        public Identifier VariantItemId;

        [NetworkSerialize]
        public int AmmoCount;

        [NetworkSerialize]
        public int AmmoCapacity;

        [NetworkSerialize]
        public float AmmoFillPct;

        [NetworkSerialize]
        public string PayloadSummary;

        [NetworkSerialize]
        public bool IsAiLocked;
    }

    [NetworkSerialize]
    public struct XeNetGridHeader : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort GridId;

        [NetworkSerialize]
        public XeNetworkStatus Status;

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
    public struct XeNetTerminalSnapshot : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public XeNetGridHeader Header;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalEntries)]
        public XeNetItemEntry[] Entries;
    }

    [NetworkSerialize]
    public struct XeNetTerminalDelta : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public XeNetGridHeader Header;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalEntries)]
        public XeNetItemEntry[] Upserted;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalEntries)]
        public XeItemKey[] Removed;
    }

    [NetworkSerialize]
    public struct XeNetCommandFeedback : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EntityId;

        [NetworkSerialize]
        public bool Success;

        [NetworkSerialize]
        public XeResultCode Code;

        [NetworkSerialize]
        public int MovedCount;

        [NetworkSerialize]
        public string MessageKey;
    }

    [NetworkSerialize]
    public struct XeNetBusConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public XeNetBusRulePayload Rule;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public ushort[] LinkedContainerIds;
    }

    [NetworkSerialize]
    public struct XeNetLinkEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort ContainerItemId;
    }

    [NetworkSerialize]
    public struct XeLinkDeltaPacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public ushort ContainerItemId;

        [NetworkSerialize]
        public bool IsLinked;
    }

    [NetworkSerialize]
    public struct XeLinkFullSyncPacket : INetSerializableStruct
    {
        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalEntries)]
        public XeNetLinkEntry[] ActiveLinks;
    }

    [NetworkSerialize]
    public struct XeNetGridStatusSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public XeNetGridHeader Header;
    }

    [NetworkSerialize]
    public struct XeNetGridDirectoryRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;
    }

    [NetworkSerialize]
    public struct XeNetLocateItemRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public string VariantKey;
    }

    public static class XeNetBusItemFlags
    {
        public const byte None = 0;
        public const byte Degraded = 1 << 0;
        public const byte IoOverflow = 1 << 1;
        public const byte Nested = 1 << 2;
        public const byte Protected = 1 << 3;
    }

    [NetworkSerialize]
    public struct XeNetBusItemSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier PrefabId;

        [NetworkSerialize]
        public int Count;

        [NetworkSerialize]
        public byte Flags;
    }

    [NetworkSerialize]
    public struct XeNetBusDirectoryEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BusId;

        [NetworkSerialize]
        public XeNetBusRulePayload Rule;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public ushort[] LinkedContainerIds;

        [NetworkSerialize]
        public int UsedSlots;

        [NetworkSerialize]
        public int TotalSlots;

        [NetworkSerialize]
        public int ExtraItemTypeCount;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public XeNetBusItemSummary[] PreviewItems;
    }

    [NetworkSerialize]
    public struct XeNetDriveConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DriveId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public XeAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetDriveConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DriveId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public XeAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;
    }

    [NetworkSerialize]
    public struct XeNetCellSummary : INetSerializableStruct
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
    public struct XeNetDriveDirectoryEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DriveId;

        [NetworkSerialize]
        public int Priority;

        [NetworkSerialize]
        public XeAccessMode AccessMode;

        [NetworkSerialize]
        public string AllowTags;

        [NetworkSerialize]
        public string DenyTags;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public XeNetCellSummary[] Cells;
    }

    [NetworkSerialize]
    public struct XeNetControllerDirectoryEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ControllerId;

        [NetworkSerialize]
        public int MaxBandwidth;

        [NetworkSerialize]
        public int CoreTier;

        [NetworkSerialize]
        public float MaxWirelessWatts;

        [NetworkSerialize]
        public bool HasWirelessPowerModule;

        [NetworkSerialize]
        public bool HasWirelessApModule;

        [NetworkSerialize]
        public bool HasWirelessBridgeModule;

        [NetworkSerialize]
        public int BridgeChannel;

        [NetworkSerialize]
        public string StorageIdTags;

        [NetworkSerialize]
        public string AdminIdTags;

        [NetworkSerialize]
        public string CraftIdTags;

        [NetworkSerialize]
        public float RestartDelaySeconds;
    }

    [NetworkSerialize]
    public struct XeNetControllerConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ControllerId;

        [NetworkSerialize]
        public string StorageIdTags;

        [NetworkSerialize]
        public string AdminIdTags;

        [NetworkSerialize]
        public string CraftIdTags;

        [NetworkSerialize]
        public float RestartDelaySeconds;

        [NetworkSerialize]
        public bool AutoReturnDeconOutput;

        [NetworkSerialize]
        public int PowerGridAnchorId;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetWirelessBridgeEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BridgeId;

        [NetworkSerialize]
        public int Channel;
    }

    [NetworkSerialize]
    public struct XeNetWirelessBridgeConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BridgeId;

        [NetworkSerialize]
        public int Channel;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetWirelessBridgeConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort BridgeId;

        [NetworkSerialize]
        public int Channel;
    }

    [NetworkSerialize]
    public struct XeNetAssemblerStateSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EntityId;

        [NetworkSerialize]
        public bool IsActive;
    }

    [NetworkSerialize]
    public struct XeNetGridDirectorySync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ushort GridId;

        [NetworkSerialize]
        public bool IsDebugMode;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public XeNetControllerDirectoryEntry[] Controllers;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public XeNetBusDirectoryEntry[] Buses;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxMediumEntries)]
        public XeNetDriveDirectoryEntry[] Drives;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public ushort[] VirtualContainerIds;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public ushort[] WirelessApIds;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public ushort[] WirelessBridgeIds;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public XeNetWirelessBridgeEntry[] WirelessBridges;
    }

    [NetworkSerialize]
    public struct XeNetLocateResult : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public ushort[] TargetEntityIds;

        [NetworkSerialize]
        public string Label;
    }

    [NetworkSerialize]
    public struct XeNetAutomationStateRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ulong KnownStateHash;
    }

    [NetworkSerialize]
    public struct XeNetCraftOrderRequest : INetSerializableStruct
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
    public struct XeNetDeconstructOrderRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Quality;

        [NetworkSerialize]
        public string VariantKey;

        [NetworkSerialize]
        public int Count;
    }

    [NetworkSerialize]
    public struct XeNetCancelJobRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public int JobId;

        [NetworkSerialize]
        public XeCancelJobAction Action;
    }

    [NetworkSerialize]
    public struct XeNetMachineSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EntityId;

        [NetworkSerialize]
        public Identifier PrefabId;

        [NetworkSerialize]
        public XeMachineKind Kind;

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
    public struct XeNetJobSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public int JobId;

        [NetworkSerialize]
        public XeJobKind Kind;

        [NetworkSerialize]
        public XeJobState State;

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

        [NetworkSerialize]
        public int OrderGroupId;

        [NetworkSerialize]
        public bool IsPrerequisite;

        [NetworkSerialize]
        public float EstimatedRemainingSeconds;
    }

    [NetworkSerialize]
    public struct XeNetConditionStockEntry : INetSerializableStruct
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
    public struct XeNetAutoRuleUpdateRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public XeAutoRuleAction Action;

        [NetworkSerialize]
        public int RuleId;

        [NetworkSerialize]
        public XeAutoRuleKind Kind;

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
    public struct XeNetAutoRuleEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public int RuleId;

        [NetworkSerialize]
        public XeAutoRuleKind Kind;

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
        public XeAutoRuleStatus Status;
    }

    [NetworkSerialize]
    public struct XeNetMissingMaterialSummary : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier Identifier;

        [NetworkSerialize]
        public int MissingCount;
    }

    [NetworkSerialize]
    public struct XeNetAutomationStateSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ushort GridId;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public XeNetMachineSummary[] Machines;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public XeNetJobSummary[] Jobs;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public XeNetConditionStockEntry[] ConditionStocks;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public XeNetAutoRuleEntry[] AutoRules;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public XeNetMissingMaterialSummary[] DeficitSummary;

        [NetworkSerialize]
        public bool AutoRefillEmptyEnabled;

        [NetworkSerialize]
        public int AutoRefillThresholdPct;

        [NetworkSerialize]
        public ulong StateHash;
    }

    [NetworkSerialize]
    public struct XeNetFabricatorPullRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort FabricatorId;

        [NetworkSerialize]
        public uint RecipeHash;

        [NetworkSerialize]
        public int Cycles;

        [NetworkSerialize]
        public bool AutoStart;
    }

    [NetworkSerialize]
    public struct XeNetDisplayConfigUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort PanelId;

        [NetworkSerialize]
        public string ConfigJson;
    }

    [NetworkSerialize]
    public struct XeNetDisplayConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort PanelId;

        [NetworkSerialize]
        public string ConfigJson;
    }

    [NetworkSerialize]
    public struct XeNetDisplayTelemetrySync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort MasterPanelId;

        [NetworkSerialize]
        public string TelemetryJson;
    }

    [NetworkSerialize]
    public struct XeNetDisplaySwitchToggle : INetSerializableStruct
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
    public struct XeNetVanillaDisplayBindUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DisplayItemId;

        [NetworkSerialize]
        public bool Unbind;

        [NetworkSerialize]
        public string BindingJson;
    }

    [NetworkSerialize]
    public struct XeNetVanillaDisplayBindSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DisplayItemId;

        [NetworkSerialize]
        public bool Bound;

        [NetworkSerialize]
        public string BindingJson;
    }

    [NetworkSerialize]
    public struct XeNetDisplayDirectoryRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort RequestEntityId;
    }

    [NetworkSerialize]
    public struct XeNetDisplayDirectorySync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort RequestEntityId;

        [NetworkSerialize]
        public string DirectoryJson;
    }

    [NetworkSerialize]
    public struct XeNetPowerHubModeUpdate : INetSerializableStruct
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
    public struct XeNetPowerHubModeSync : INetSerializableStruct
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
    public struct XeNetWirelessPowerEnrollUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort SourceEntityId;

        [NetworkSerialize]
        public ushort TargetEntityId;

        [NetworkSerialize]
        public byte Action;

        [NetworkSerialize]
        public byte ExplicitTier;

        [NetworkSerialize]
        public ushort SourceTerminalId;
    }

    [NetworkSerialize]
    public struct XeNetWirelessPowerStateSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public int SubmarineId;

        [NetworkSerialize]
        public bool IncludeEntries;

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

        [NetworkSerialize]
        public float WirelessCapacityWatts;

        [NetworkSerialize]
        public float UnwiredXeWatts;

        [NetworkSerialize]
        public float AppliedChargeWatts;

        [NetworkSerialize]
        public float AppliedDischargeWatts;
    }

    [NetworkSerialize]
    public struct XeNetPackFixtureRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TargetEntityId;

        [NetworkSerialize]
        public bool VacuumToMe;
    }

    [NetworkSerialize]
    public struct XeNetDeployFixtureRequest : INetSerializableStruct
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

    [NetworkSerialize]
    public struct XeNetHudTelemetrySubscribe : INetSerializableStruct
    {
        [NetworkSerialize]
        public bool Enabled;

        [NetworkSerialize]
        public string WatchedItemsCsv;
    }

    [NetworkSerialize]
    public struct XeNetPackedFixtureSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public string TargetPrefabId;

        [NetworkSerialize]
        public string TargetDisplayName;

        [NetworkSerialize]
        public float SavedConditionPct;

        [NetworkSerialize]
        public int SavedQuality;

        [NetworkSerialize]
        public float SavedScale;

        [NetworkSerialize]
        public bool SavedFlippedX;

        [NetworkSerialize]
        public string SavedTags;

        [NetworkSerialize]
        public string SavedColorRgba;

        [NetworkSerialize]
        public string SavedOverrideName;

        [NetworkSerialize]
        public string SavedDescription;

        [NetworkSerialize]
        public bool SavedDisplaySideBySide;

        [NetworkSerialize]
        public string SavedVanillaLinksJson;
    }

    [NetworkSerialize]
    public struct XeNetVanillaLinkSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public bool DisplaySideBySide;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public ushort[] PartnerIds;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxSmallEntries)]
        public byte[] DirectionMasks;

        [NetworkSerialize]
        public string OverrideName;

        [NetworkSerialize]
        public string Description;
    }

    [NetworkSerialize]
    public struct XeNetApiExtractItemRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Count;

        [NetworkSerialize]
        public ushort TargetContainerId;

        [NetworkSerialize]
        public bool RespectAiLock;
    }

    [NetworkSerialize]
    public struct XeNetTerminalPresetUpdate : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public string DefaultOpenFilter;

        [NetworkSerialize]
        public string PinnedFilterIds;

        [NetworkSerialize]
        public ushort SourceEntityId;
    }

    [NetworkSerialize]
    public struct XeNetTerminalPresetSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public string DefaultOpenFilter;

        [NetworkSerialize]
        public string PinnedFilterIds;
    }

    [NetworkSerialize]
    public struct XeNetStoreDeliverToXeIntent : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier StoreIdentifier;
    }

    [NetworkSerialize]
    public struct XeNetStoreDeliverToXeResult : INetSerializableStruct
    {
        [NetworkSerialize]
        public int DepositedCount;

        [NetworkSerialize]
        public int OverflowCount;
    }

    [NetworkSerialize]
    public struct XeNetFloorCollectorEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public string DisplayName;

        [NetworkSerialize]
        public string RoomName;

        [NetworkSerialize]
        public byte Category;

        [NetworkSerialize]
        public int Count;
    }

    [NetworkSerialize]
    public struct XeNetFloorCollectorScanRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public byte CategoryMask;
    }

    [NetworkSerialize]
    public struct XeNetFloorCollectorScanResult : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public byte CategoryMask;

        [NetworkSerialize]
        public int TotalLooseCount;

        [NetworkSerialize]
        public float EstimatedCostKj;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxMediumEntries)]
        public XeNetFloorCollectorEntry[] Entries;
    }

    [NetworkSerialize]
    public struct XeNetFloorCollectorCollectRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public byte CategoryMask;
    }

    public enum XeDockSyncMode : byte
    {
        UnloadBufferIn = 1,
        RefillPickupOut = 2,
        SyncBoth = 3
    }

    [NetworkSerialize]
    public struct XeNetDockTransferStatusRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;
    }

    [NetworkSerialize]
    public struct XeNetDockTransferStatus : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public ushort GridId;

        [NetworkSerialize]
        public int PartnerCount;

        [NetworkSerialize]
        public string PartnerName;

        [NetworkSerialize]
        public int BufferInCabinetCount;

        [NetworkSerialize]
        public int BufferInItemCount;

        [NetworkSerialize]
        public int PickupOutCabinetCount;

        [NetworkSerialize]
        public bool CanSync;
    }

    [NetworkSerialize]
    public struct XeNetDockTransferExecuteRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort TerminalId;

        [NetworkSerialize]
        public byte Mode;
    }

    [NetworkSerialize]
    public struct XeNetControllerConfigSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ControllerId;

        [NetworkSerialize]
        public string StorageIdTags;

        [NetworkSerialize]
        public string AdminIdTags;

        [NetworkSerialize]
        public string CraftIdTags;

        [NetworkSerialize]
        public float RestartDelaySeconds;

        [NetworkSerialize]
        public bool AutoReturnDeconOutput;

        [NetworkSerialize]
        public int PowerGridAnchorId;
    }

    [NetworkSerialize]
    public struct XeNetDeconReturnOutputRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DeconstructorId;
    }

    [NetworkSerialize]
    public struct XeNetFabReturnInputRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort FabricatorId;
    }

    [NetworkSerialize]
    public struct XeNetCellSellProtectSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort CellItemId;

        [NetworkSerialize]
        public bool DisallowSelling;

        [NetworkSerialize]
        public int UsedTypes;

        [NetworkSerialize]
        public int UsedBytes;

        [NetworkSerialize]
        public int MaxTypes;

        [NetworkSerialize]
        public int MaxBytes;

        [NetworkSerialize]
        public int StoredItemCount;
    }

    [NetworkSerialize]
    public struct XeNetStoreVirtualStockRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public bool IncludeSellable;
    }

    [NetworkSerialize]
    public struct XeNetStoreOwnedEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int NonEmpty;

        [NetworkSerialize]
        public int Total;
    }

    [NetworkSerialize]
    public struct XeNetItemCountEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public int Count;
    }

    [NetworkSerialize]
    public struct XeNetStoreVirtualStockSync : INetSerializableStruct
    {
        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalEntries)]
        public XeNetStoreOwnedEntry[] OwnedEntries;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalEntries)]
        public XeNetItemCountEntry[] SellableEntries;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxTerminalEntries)]
        public XeNetItemCountEntry[] UpgradeL1Entries;
    }

    [NetworkSerialize]
    public struct XeNetVanillaDisplayVisualSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort DisplayItemId;

        [NetworkSerialize]
        public byte ColorR;

        [NetworkSerialize]
        public byte ColorG;

        [NetworkSerialize]
        public byte ColorB;

        [NetworkSerialize]
        public byte ColorA;

        [NetworkSerialize]
        public bool IgnoreLocalization;
    }

    [NetworkSerialize]
    public struct XeNetStatusMonitorSearchRequest : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize]
        public bool CatalogOnly;
    }

    [NetworkSerialize]
    public struct XeNetStatusMonitorSearchResult : INetSerializableStruct
    {
        [NetworkSerialize]
        public Identifier ItemIdentifier;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public ushort[] DriveEntityIds;

        [NetworkSerialize(ArrayMaxSize = XeNetLimits.MaxDirectoryEntries)]
        public Identifier[] CatalogItemIds;
    }

    [NetworkSerialize]
    public struct XeNetProtocolVersionSync : INetSerializableStruct
    {
        [NetworkSerialize]
        public uint SchemaVersion;

        [NetworkSerialize]
        public uint RoundEpoch;
    }
}
