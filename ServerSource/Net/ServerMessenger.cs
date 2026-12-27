#if SERVER
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.Net
{
    /// <summary>
    /// Server-side authoritative network dispatcher and mid-round link synchronizer.
    /// </summary>
    public static class ServerMessenger
    {
        private enum RateLimitBucket
        {
            TerminalBulkAction = 1,
            TerminalBatchItemAction,
            TerminalFastAction,
            GridDirectory,
            LocateItem,
            BusConfigUpdate,
            BusAutoZone,
            BusRebalance,
            DriveConfigUpdate,
            CraftOrder,
            DeconstructOrder,
            CancelJob,
            ControllerConfigUpdate,
            WirelessBridgeConfigUpdate,
            AutoRuleUpdate,
            FabricatorPull,
            LinkBulk,
            LinkSingle,
            DisplayConfigUpdate,
            DisplaySwitchToggle,
            VanillaDisplayBindUpdate,
            DisplayDirectory,
            PowerHubModeUpdate,
            WirelessPowerEnroll,
            PackFixture,
            DeployFixture,
            HudTelemetrySubscribe,
            TerminalPresetUpdate,
            StoreDeliverIntent,
            StoreVirtualStock,
            FloorCollectorScan,
            FloorCollectorCollect,
            DockTransferStatus,
            DockTransferExecute,
            AutomationState,
            TerminalInterestOpen,
            StatusMonitorSearch
        }

        private static readonly RateLimitBucket[] AllRateLimitBuckets = (RateLimitBucket[])Enum.GetValues(typeof(RateLimitBucket));

        private sealed class HudSubEntry
        {
            public string WatchedCsv = string.Empty;
            public readonly List<string> Items = new();
            public string LastJson = string.Empty;
            public double LastSentTime;
            public double LastSeenTime;
        }

        private static readonly Dictionary<ushort, (string Json, double LastSentTime)> LastDisplayTelemetryByMaster = new();
        private static readonly Dictionary<ushort, string> VanillaDisplayBindJsonCache = new();
        private static readonly Dictionary<ulong, HudSubEntry> HudSubscribers = new();
        private static readonly List<ulong> PruneHudClientsBuffer = new();
        private static readonly HashSet<ushort> ActiveDisplayMasterIdsBuffer = new();
        private static readonly List<ushort> PruneMasterIdsBuffer = new();
        private static readonly Dictionary<(ulong ClientKey, RateLimitBucket Bucket), double> LastClientActionTime = new();
        private const double DisplayTelemetryHeartbeatSeconds = 15.0;
        private const double HudSubscriberTtlSeconds = 15.0;
        private const int MaxRuleStringLength = 512;

        private static readonly Dictionary<(int SubId, string Csv), string> HudSnapshotCacheBuffer = new();

        private static bool IsPvPGameMode()
        {
            string? gmName = GameMain.GameSession?.GameMode?.GetType().Name;
            return gmName != null && gmName.Contains("PvP", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasAnyConnectedClientOnTeam(CharacterTeamType team)
        {
            var clients = GameMain.Server?.ConnectedClients;
            if (clients == null || clients.Count == 0) { return false; }
            if (team == CharacterTeamType.None) { return !IsPvPGameMode(); }
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                if (c == null) { continue; }
                CharacterTeamType cTeam = c.Character?.TeamID ?? c.TeamID;
                if (cTeam != CharacterTeamType.None && cTeam == team)
                {
                    return true;
                }
            }
            return false;
        }

        private static void OnGameplayItemRemoved(Item item)
        {
            if (item == null) { return; }
            RestoredVanillaLinksThisRound.Remove(item.ID);
            VanillaDisplayBindJsonCache.Remove(item.ID);
            LastDisplayTelemetryByMaster.Remove(item.ID);
        }

        private static string ClampRuleString(string? s) => ClampLength(s, MaxRuleStringLength);
        private const int MaxControllerTagsLength = 512;

        private static IGameNetwork? gameNetwork;
        private static ISimpleHookService? hookService;
        private static PluginClientJoinedRoundDelegate? clientJoinedHook;
        private static PluginClientDisconnectedDelegate? clientDisconnectedHook;
        private static PluginOnPostUpdateDelegate? postUpdateHook;
        private static float telemetryBroadcastAccum;
        private static INetworkService? boundNetwork;
        private static IStorageService? boundStorage;
        private static IAutomationService? boundAutomation;
        private static uint currentRoundEpoch = 1;
        private static readonly Dictionary<ushort, XeNetVanillaLinkSync> RestoredVanillaLinksThisRound = new();
        private static bool registered;

        private static bool IsActiveServerGameplay() => XeRuntime.IsGameplayServerActive();

        private static bool ValidateTerminalViewer(ulong clientKey, ushort terminalId, ushort gridId)
        {
            var client = FindClient(clientKey);
            if (client == null || XeServices.Network == null) { return false; }
            if (!XePermissionGuard.IsCharacterInteractionEligible(client.Character)) { return false; }
            if (!XeServices.Network.CanInteractWithEntity(client.Character, terminalId)) { return false; }
            if (gridId != 0 && !XeServices.Network.HasStoragePermission(client.Character, gridId)) { return false; }
            return true;
        }

        public static void Register(IGameNetwork network, ISimpleHookService hooks)
        {
            if (registered) { return; }
            registered = true;
            gameNetwork = network;
            hookService = hooks;

            network.RegisterHandler<XeNetHeader, XeNetTerminalInterest>(XeNetHeader.TerminalInterest, OnTerminalInterest);
            network.RegisterHandler<XeNetHeader, XeNetTerminalAction>(XeNetHeader.TerminalAction, OnTerminalAction);
            network.RegisterHandler<XeNetHeader, XeNetBusConfigUpdate>(XeNetHeader.BusConfigUpdate, OnBusConfigUpdate);
            network.RegisterHandler<XeNetHeader, XeNetBusAutoZone>(XeNetHeader.BusAutoZone, OnBusAutoZone);
            network.RegisterHandler<XeNetHeader, XeNetBusRebalance>(XeNetHeader.BusRebalance, OnBusRebalance);
            network.RegisterHandler<XeNetHeader, XeNetLinkAction>(XeNetHeader.LinkAction, OnLinkAction);
            network.RegisterHandler<XeNetHeader, XeNetGridDirectoryRequest>(XeNetHeader.GridDirectoryRequest, OnGridDirectoryRequest);
            network.RegisterHandler<XeNetHeader, XeNetLocateItemRequest>(XeNetHeader.LocateItemRequest, OnLocateItemRequest);
            network.RegisterHandler<XeNetHeader, XeNetDriveConfigUpdate>(XeNetHeader.DriveConfigUpdate, OnDriveConfigUpdate);
            network.RegisterHandler<XeNetHeader, XeNetAutomationStateRequest>(XeNetHeader.AutomationStateRequest, OnAutomationStateRequest);
            network.RegisterHandler<XeNetHeader, XeNetCraftOrderRequest>(XeNetHeader.CraftOrderRequest, OnCraftOrderRequest);
            network.RegisterHandler<XeNetHeader, XeNetDeconstructOrderRequest>(XeNetHeader.DeconstructOrderRequest, OnDeconstructOrderRequest);
            network.RegisterHandler<XeNetHeader, XeNetCancelJobRequest>(XeNetHeader.CancelJobRequest, OnCancelJobRequest);
            network.RegisterHandler<XeNetHeader, XeNetControllerConfigUpdate>(XeNetHeader.ControllerConfigUpdate, OnControllerConfigUpdate);
            network.RegisterHandler<XeNetHeader, XeNetWirelessBridgeConfigUpdate>(XeNetHeader.WirelessBridgeConfigUpdate, OnWirelessBridgeConfigUpdate);
            network.RegisterHandler<XeNetHeader, XeNetAutoRuleUpdateRequest>(XeNetHeader.AutoRuleUpdateRequest, OnAutoRuleUpdateRequest);
            network.RegisterHandler<XeNetHeader, XeNetFabricatorPullRequest>(XeNetHeader.FabricatorPullRequest, OnFabricatorPullRequest);
            network.RegisterHandler<XeNetHeader, XeNetDisplayConfigUpdate>(XeNetHeader.DisplayConfigUpdate, OnDisplayConfigUpdate);
            network.RegisterHandler<XeNetHeader, XeNetDisplaySwitchToggle>(XeNetHeader.DisplaySwitchToggle, OnDisplaySwitchToggle);
            network.RegisterHandler<XeNetHeader, XeNetVanillaDisplayBindUpdate>(XeNetHeader.VanillaDisplayBindUpdate, OnVanillaDisplayBindUpdate);
            network.RegisterHandler<XeNetHeader, XeNetDisplayDirectoryRequest>(XeNetHeader.DisplayDirectoryRequest, OnDisplayDirectoryRequest);
            network.RegisterHandler<XeNetHeader, XeNetPowerHubModeUpdate>(XeNetHeader.PowerHubModeUpdate, OnPowerHubModeUpdate);
            network.RegisterHandler<XeNetHeader, XeNetWirelessPowerEnrollUpdate>(XeNetHeader.WirelessPowerEnrollUpdate, OnWirelessPowerEnrollUpdate);
            network.RegisterHandler<XeNetHeader, XeNetPackFixtureRequest>(XeNetHeader.PackFixtureRequest, OnPackFixtureRequest);
            network.RegisterHandler<XeNetHeader, XeNetDeployFixtureRequest>(XeNetHeader.DeployFixtureRequest, OnDeployFixtureRequest);
            network.RegisterHandler<XeNetHeader, XeNetHudTelemetrySubscribe>(XeNetHeader.HudTelemetrySubscribe, OnHudTelemetrySubscribe);
            network.RegisterHandler<XeNetHeader, XeNetTerminalPresetUpdate>(XeNetHeader.TerminalPresetUpdate, OnTerminalPresetUpdate);
            network.RegisterHandler<XeNetHeader, XeNetStoreDeliverToXeIntent>(XeNetHeader.StoreDeliverToXeIntent, OnStoreDeliverToXeIntent);
            network.RegisterHandler<XeNetHeader, XeNetFloorCollectorScanRequest>(XeNetHeader.FloorCollectorScanRequest, OnFloorCollectorScanRequest);
            network.RegisterHandler<XeNetHeader, XeNetFloorCollectorCollectRequest>(XeNetHeader.FloorCollectorCollectRequest, OnFloorCollectorCollectRequest);
            network.RegisterHandler<XeNetHeader, XeNetDockTransferStatusRequest>(XeNetHeader.DockTransferStatusRequest, OnDockTransferStatusRequest);
            network.RegisterHandler<XeNetHeader, XeNetDockTransferExecuteRequest>(XeNetHeader.DockTransferExecuteRequest, OnDockTransferExecuteRequest);
            network.RegisterHandler<XeNetHeader, XeNetStoreVirtualStockRequest>(XeNetHeader.StoreVirtualStockRequest, OnStoreVirtualStockRequest);
            network.RegisterHandler<XeNetHeader, XeNetStatusMonitorSearchRequest>(XeNetHeader.StatusMonitorSearchRequest, OnStatusMonitorSearchRequest);

            clientJoinedHook = OnClientJoinedRound;
            clientDisconnectedHook = OnClientDisconnected;
            postUpdateHook = OnServerPostUpdate;
            hooks.RegisterHook(clientJoinedHook);
            hooks.RegisterHook(clientDisconnectedHook);
            hooks.RegisterHook(postUpdateHook);

            XeVanillaDisplayService.OnVanillaDisplayBindSynced += OnVanillaDisplayBindSyncedHandler;
            XeVanillaDisplayService.OnVanillaDisplayVisualSynced += OnVanillaDisplayVisualSyncedHandler;
            XeCommandBus.OnTerminalPresetSynced += OnTerminalPresetSyncedHandler;
            XenoEnergistics.Power.XeWirelessPowerGridService.OnPowerGridStateSynced += OnWirelessPowerStateSynced;
            XeFixtureRelocatorService.OnPackedFixtureSynced += OnPackedFixtureSyncedHandler;
            XeFixtureRelocatorService.OnVanillaLinksRestored += OnVanillaLinksRestoredHandler;
            XeStorageCellComponent.OnCellProtectStateChanged += OnCellProtectStateChangedHandler;
            XeSessionLifecycle.RegisterGameplayItemRemoved("ServerMessenger", OnGameplayItemRemoved);
            XeVanillaIntegrationBridge.ServerNotifyStoreDeliverResult = SendStoreDeliverToXeResult;
            XenoEnergistics.Storage.XeStorageService.ServerValidateViewer = ValidateTerminalViewer;

            BindServices();
        }

        public static void BindServices()
        {
            if (!registered) { return; }

            var net = XeServices.Network;
            if (net != null && !ReferenceEquals(boundNetwork, net))
            {
                if (boundNetwork != null)
                {
                    boundNetwork.OnDynamicLinkChanged -= OnDynamicLinkChanged;
                    boundNetwork.OnWirelessBridgeConfigSynced -= OnWirelessBridgeConfigSynced;
                    boundNetwork.OnDisplayConfigSynced -= OnDisplayConfigSynced;
                    boundNetwork.OnPowerHubModeSynced -= OnPowerHubModeSynced;
                    boundNetwork.OnControllerConfigSynced -= OnControllerConfigSynced;
                }
                boundNetwork = net;
                boundNetwork.OnDynamicLinkChanged += OnDynamicLinkChanged;
                boundNetwork.OnWirelessBridgeConfigSynced += OnWirelessBridgeConfigSynced;
                boundNetwork.OnDisplayConfigSynced += OnDisplayConfigSynced;
                boundNetwork.OnPowerHubModeSynced += OnPowerHubModeSynced;
                boundNetwork.OnControllerConfigSynced += OnControllerConfigSynced;
            }

            var storage = XeServices.Storage;
            if (storage != null && !ReferenceEquals(boundStorage, storage))
            {
                if (boundStorage != null)
                {
                    boundStorage.OnTerminalSnapshotReady -= OnTerminalSnapshotReady;
                    boundStorage.OnTerminalDeltaReady -= OnTerminalDeltaReady;
                    boundStorage.OnBusConfigSynced -= OnBusConfigSynced;
                    boundStorage.OnDriveConfigSynced -= OnDriveConfigSynced;
                }
                boundStorage = storage;
                boundStorage.OnTerminalSnapshotReady += OnTerminalSnapshotReady;
                boundStorage.OnTerminalDeltaReady += OnTerminalDeltaReady;
                boundStorage.OnBusConfigSynced += OnBusConfigSynced;
                boundStorage.OnDriveConfigSynced += OnDriveConfigSynced;
            }

            var automation = XeServices.Automation;
            if (automation != null && !ReferenceEquals(boundAutomation, automation))
            {
                if (boundAutomation != null)
                {
                    boundAutomation.OnAssemblerActiveChanged -= OnAssemblerActiveChanged;
                }
                boundAutomation = automation;
                boundAutomation.OnAssemblerActiveChanged += OnAssemblerActiveChanged;
            }
        }

        public static void Unregister()
        {
            if (!registered) { return; }
            registered = false;

            if (hookService != null)
            {
                if (clientJoinedHook != null) { hookService.DeregisterHook(clientJoinedHook); }
                if (clientDisconnectedHook != null) { hookService.DeregisterHook(clientDisconnectedHook); }
                if (postUpdateHook != null) { hookService.DeregisterHook(postUpdateHook); }
            }

            XeVanillaDisplayService.OnVanillaDisplayBindSynced -= OnVanillaDisplayBindSyncedHandler;
            XeVanillaDisplayService.OnVanillaDisplayVisualSynced -= OnVanillaDisplayVisualSyncedHandler;
            XeCommandBus.OnTerminalPresetSynced -= OnTerminalPresetSyncedHandler;
            XeVanillaDisplayService.ClearEventHandlers();
            XenoEnergistics.Power.XeWirelessPowerGridService.OnPowerGridStateSynced -= OnWirelessPowerStateSynced;
            XeFixtureRelocatorService.OnPackedFixtureSynced -= OnPackedFixtureSyncedHandler;
            XeFixtureRelocatorService.OnVanillaLinksRestored -= OnVanillaLinksRestoredHandler;
            XeStorageCellComponent.OnCellProtectStateChanged -= OnCellProtectStateChangedHandler;

            if (boundNetwork != null)
            {
                boundNetwork.OnDynamicLinkChanged -= OnDynamicLinkChanged;
                boundNetwork.OnWirelessBridgeConfigSynced -= OnWirelessBridgeConfigSynced;
                boundNetwork.OnDisplayConfigSynced -= OnDisplayConfigSynced;
                boundNetwork.OnPowerHubModeSynced -= OnPowerHubModeSynced;
                boundNetwork.OnControllerConfigSynced -= OnControllerConfigSynced;
                boundNetwork = null;
            }

            if (boundStorage != null)
            {
                boundStorage.OnTerminalSnapshotReady -= OnTerminalSnapshotReady;
                boundStorage.OnTerminalDeltaReady -= OnTerminalDeltaReady;
                boundStorage.OnBusConfigSynced -= OnBusConfigSynced;
                boundStorage.OnDriveConfigSynced -= OnDriveConfigSynced;
                boundStorage = null;
            }

            if (boundAutomation != null)
            {
                boundAutomation.OnAssemblerActiveChanged -= OnAssemblerActiveChanged;
                boundAutomation = null;
            }

            clientJoinedHook = null;
            clientDisconnectedHook = null;
            postUpdateHook = null;
            XeVanillaIntegrationBridge.ServerNotifyStoreDeliverResult = null;
            XenoEnergistics.Storage.XeStorageService.ServerValidateViewer = null;
            ClearRoundCaches();
            hookService = null;
            gameNetwork = null;
        }

        public static void ClearRoundCaches()
        {
            currentRoundEpoch = unchecked(currentRoundEpoch + 1);
            if (currentRoundEpoch == 0) { currentRoundEpoch = 1; }
            telemetryBroadcastAccum = 0f;
            LastDisplayTelemetryByMaster.Clear();
            VanillaDisplayBindJsonCache.Clear();
            HudSubscribers.Clear();
            PruneHudClientsBuffer.Clear();
            ActiveDisplayMasterIdsBuffer.Clear();
            PruneMasterIdsBuffer.Clear();
            LastClientActionTime.Clear();
            RestoredVanillaLinksThisRound.Clear();
        }

        private static void OnClientJoinedRound(Client client)
        {
            if (gameNetwork == null || client == null) { return; }
            gameNetwork.SendToClient(client, XeNetHeader.ProtocolVersionSync, new XeNetProtocolVersionSync
            {
                SchemaVersion = XeNetProtocol.SchemaVersion,
                RoundEpoch = currentRoundEpoch
            });
            CharacterTeamType clientTeam = client.Character?.TeamID ?? client.TeamID;
            bool isPvp = IsPvPGameMode();
            bool CanSendTeam(CharacterTeamType targetTeam) =>
                (targetTeam == CharacterTeamType.None && !isPvp) ||
                (clientTeam != CharacterTeamType.None && clientTeam == targetTeam);

            var filteredLinks = new List<XeNetLinkEntry>();
            var links = XeServices.Network?.GetAllActiveDynamicLinks();
            if (links != null && links.Count > 0)
            {
                for (int i = 0; i < links.Count; i++)
                {
                    if (!CanSendTeam(ResolveEntityTeam(links[i].BusId))) { continue; }
                    filteredLinks.Add(new XeNetLinkEntry
                    {
                        BusId = links[i].BusId,
                        ContainerItemId = links[i].ContainerItemId
                    });
                }
            }
            gameNetwork.SendToClient(client, XeNetHeader.LinkFullSync, new XeLinkFullSyncPacket
            {
                ActiveLinks = XeNetLimits.ClampArray(filteredLinks.ToArray(), XeNetLimits.MaxTerminalEntries)
            });

            var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                if (item == null || item.Removed) { continue; }
                if (!CanSendTeam(item.Submarine?.TeamID ?? CharacterTeamType.None)) { continue; }

                var host = item.GetComponent<XeControllerComponent>();
                if (host != null)
                {
                    if (host.BridgeChannel != 0)
                    {
                        gameNetwork.SendToClient(client, XeNetHeader.WirelessBridgeConfigSync, new XeNetWirelessBridgeConfigSync
                        {
                            BridgeId = item.ID,
                            Channel = host.BridgeChannel
                        });
                    }

                    var hostLinks = XeServices.Network?.GetLinkedContainers(item.ID);
                    if (hostLinks != null)
                    {
                        for (int c = 0; c < hostLinks.Count; c++)
                        {
                            ushort cabId = hostLinks[c];
                            var cfg = host.GetCabinetConfig(cabId);
                            gameNetwork.SendToClient(client, XeNetHeader.BusConfigSync, new XeNetBusConfigSync
                            {
                                BusId = cabId,
                                Rule = XeNetBusRulePayload.FromConfig(cfg),
                                LinkedContainerIds = new[] { cabId }
                            });
                        }
                    }

                    if (item.ParentInventory == null)
                    {
                        gameNetwork.SendToClient(client, XeNetHeader.PowerHubModeSync, new XeNetPowerHubModeSync
                        {
                            HubId = item.ID,
                            Mode = (int)host.HubMode,
                            ReserveRatio = host.ReserveRatio,
                            ChargeRateLimitRatio = host.ChargeRateLimitRatio
                        });
                        gameNetwork.SendToClient(client, XeNetHeader.ControllerConfigSync, new XeNetControllerConfigSync
                        {
                            ControllerId = item.ID,
                            StorageIdTags = host.StorageIdTags ?? string.Empty,
                            AdminIdTags = host.AdminIdTags ?? string.Empty,
                            CraftIdTags = host.CraftIdTags ?? string.Empty,
                            RestartDelaySeconds = Math.Clamp(host.RestartDelaySeconds, 0f, 30f)
                        });
                    }
                }

                if (item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is { } termComp &&
                    (!string.IsNullOrEmpty(termComp.DefaultOpenFilter) || !string.IsNullOrEmpty(termComp.PinnedFilterIds)))
                {
                    gameNetwork.SendToClient(client, XeNetHeader.TerminalPresetSync, new XeNetTerminalPresetSync
                    {
                        TerminalId = item.ID,
                        DefaultOpenFilter = termComp.DefaultOpenFilter ?? string.Empty,
                        PinnedFilterIds = termComp.PinnedFilterIds ?? string.Empty
                    });
                }

                var assembler = item.GetComponent<XeAutoAssemblerComponent>();
                if (assembler != null && assembler.IsActive)
                {
                    gameNetwork.SendToClient(client, XeNetHeader.AssemblerStateSync, new XeNetAssemblerStateSync
                    {
                        EntityId = item.ID,
                        IsActive = true
                    });
                }

                var displayPanel = XenoEnergistics.Network.XeNodeRegistry.GetCachedDisplayPanel(item);
                if (displayPanel != null)
                {
                    string cfgJson = !string.IsNullOrEmpty(displayPanel.DisplayConfigJson)
                        ? displayPanel.DisplayConfigJson
                        : XeDisplayConfigCodec.Serialize(displayPanel.GetConfigSnapshot());
                    gameNetwork.SendToClient(client, XeNetHeader.DisplayConfigSync, new XeNetDisplayConfigSync
                    {
                        PanelId = item.ID,
                        ConfigJson = cfgJson
                    });
                }
            }

            var clusters = XeDisplayClusterManager.GetAllClusters();
            for (int i = 0; i < clusters.Count; i++)
            {
                var c = clusters[i];
                if (Entity.FindEntityByID(c.MasterEntityId) is not Item masterItem || masterItem.Removed) { continue; }
                if (!CanSendTeam(masterItem.Submarine?.TeamID ?? CharacterTeamType.None)) { continue; }
                string telemetryJson;
                if (LastDisplayTelemetryByMaster.TryGetValue(c.MasterEntityId, out var cachedTelemetry))
                {
                    telemetryJson = cachedTelemetry.Json;
                }
                else
                {
                    var snap = XeDisplayTelemetryService.BuildSnapshotForMasterPanel(masterItem);
                    telemetryJson = XeDisplayTelemetryService.SerializeTelemetry(snap);
                    LastDisplayTelemetryByMaster[c.MasterEntityId] = (telemetryJson, Timing.TotalTime);
                }

                gameNetwork.SendToClient(client, XeNetHeader.DisplayTelemetrySync, new XeNetDisplayTelemetrySync
                {
                    MasterPanelId = c.MasterEntityId,
                    TelemetryJson = telemetryJson
                });
            }

            var vanillaBindings = XeVanillaDisplayService.GetAllBindingsSnapshot();
            for (int i = 0; i < vanillaBindings.Count; i++)
            {
                var vb = vanillaBindings[i];
                if (!CanSendTeam(ResolveEntityTeam(vb.DisplayItemId))) { continue; }
                if (!VanillaDisplayBindJsonCache.TryGetValue(vb.DisplayItemId, out string? bindJson))
                {
                    bindJson = XeVanillaDisplayCodec.SerializeBinding(vb);
                    VanillaDisplayBindJsonCache[vb.DisplayItemId] = bindJson;
                }
                gameNetwork.SendToClient(client, XeNetHeader.VanillaDisplayBindSync, new XeNetVanillaDisplayBindSync
                {
                    DisplayItemId = vb.DisplayItemId,
                    Bound = true,
                    BindingJson = bindJson
                });
                if (Entity.FindEntityByID(vb.DisplayItemId) is Item dispItem &&
                    !dispItem.Removed &&
                    dispItem.GetComponent<ItemLabel>() is { } dispLabel)
                {
                    gameNetwork.SendToClient(client, XeNetHeader.VanillaDisplayVisualSync, new XeNetVanillaDisplayVisualSync
                    {
                        DisplayItemId = vb.DisplayItemId,
                        IgnoreLocalization = dispLabel.IgnoreLocalization,
                        ColorR = dispLabel.TextColor.R,
                        ColorG = dispLabel.TextColor.G,
                        ColorB = dispLabel.TextColor.B,
                        ColorA = dispLabel.TextColor.A
                    });
                }
            }

            if (Submarine.Loaded != null)
            {
                foreach (var sub in Submarine.Loaded)
                {
                    if (sub == null) { continue; }
                    if (!CanSendTeam(sub.TeamID)) { continue; }
                    var enrolled = XenoEnergistics.Power.XeWirelessPowerGridService.GetEnrolledForSubmarine(sub.ID);
                    var profile = XenoEnergistics.Power.XeWirelessPowerGridService.GetProfile(sub.ID);
                    if (enrolled.Count > 0 || profile != XenoEnergistics.Power.XePowerGridProfile.Normal)
                    {
                        gameNetwork.SendToClient(client, XeNetHeader.WirelessPowerStateSync, BuildWirelessPowerSyncPacket(sub.ID, includeEntries: true));
                    }
                }
            }

            if (Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var item = Item.ItemList[i];
                    if (item == null || item.Removed) { continue; }
                    if (item.GetComponent<XePackedFixtureComponent>() is { } packed && !string.IsNullOrWhiteSpace(packed.TargetPrefabId))
                    {
                        if (!CanSendTeam(ResolveEntityTeam(item.ID))) { continue; }
                        gameNetwork.SendToClient(client, XeNetHeader.PackedFixtureSync, BuildPackedFixturePacket(item.ID, packed));
                    }
                    if (item.GetComponent<XeStorageCellComponent>() is { } cell && item.DisallowSelling)
                    {
                        if (!CanSendTeam(ResolveEntityTeam(item.ID))) { continue; }
                        gameNetwork.SendToClient(client, XeNetHeader.CellSellProtectSync, new XeNetCellSellProtectSync
                        {
                            CellItemId = item.ID,
                            DisallowSelling = item.DisallowSelling,
                            UsedTypes = cell.UsedTypes,
                            UsedBytes = cell.UsedBytes,
                            MaxTypes = cell.Store.MaxTypes,
                            MaxBytes = cell.Store.MaxBytes,
                            StoredItemCount = cell.StoredItemCount
                        });
                    }
                }
            }

            if (RestoredVanillaLinksThisRound.Count > 0)
            {
                foreach (var kv in RestoredVanillaLinksThisRound)
                {
                    if (Entity.FindEntityByID(kv.Key) is Item liveItem && !liveItem.Removed && CanSendTeam(ResolveEntityTeam(kv.Key)))
                    {
                        gameNetwork.SendToClient(client, XeNetHeader.VanillaLinkSync, kv.Value);
                    }
                }
            }
        }

        private static void OnClientDisconnected(Client client)
        {
            if (client == null) { return; }
            ulong key = Authority.GetClientKey(client);
            XeServices.Storage?.RemoveViewer(key);
            HudSubscribers.Remove(key);
            XeVanillaIntegrationBridge.ClearDeliverToXeIntent(client.SessionId);
            for (int i = 0; i < AllRateLimitBuckets.Length; i++)
            {
                LastClientActionTime.Remove((key, AllRateLimitBuckets[i]));
            }
        }

        private static string ClampLength(string? value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) { return string.Empty; }
            return value.Length <= maxLength ? value : value[..maxLength];
        }

        private static bool TryRequireEligibleCharacter(Client? client, out Character actor, out XeCommandResult failResult)
        {
            actor = client?.Character!;
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                failResult = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                return false;
            }
            failResult = default;
            return true;
        }

        private static bool AllowClientRequest(Client client, RateLimitBucket bucket, double cooldownSeconds)
        {
            ulong key = Authority.GetClientKey(client);
            double now = Timing.TotalTime;
            var cacheKey = (key, bucket);
            if (LastClientActionTime.TryGetValue(cacheKey, out double last) && (now - last) < cooldownSeconds)
            {
                return false;
            }
            LastClientActionTime[cacheKey] = now;
            return true;
        }

        private static bool TryValidateDisplayClusterActor(Client? client, ushort panelId, out Character? actor, out XeCommandResult failResult)
        {
            actor = client?.Character;
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                failResult = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                return false;
            }

            if (XeServices.Network != null && !XeDebugMode.Enabled)
            {
                ushort masterId = XeDisplayClusterManager.ResolveMasterPanelId(panelId);
                if (!XeServices.Network.CanInteractWithDisplayCluster(actor, masterId, panelId))
                {
                    failResult = XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                    return false;
                }
            }

            failResult = default;
            return true;
        }

        private static bool TryValidateActor(Client? client, ushort entityId, out Character? actor, out XeCommandResult failResult)
        {
            actor = client?.Character;
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                failResult = XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                return false;
            }

            if (XeServices.Network != null && !XeServices.Network.CanInteractWithEntity(actor, entityId))
            {
                failResult = XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                return false;
            }

            failResult = default;
            return true;
        }

        private static bool TryBeginTerminalCommand(
            Client? client,
            ushort terminalId,
            RateLimitBucket bucket,
            double cooldown,
            out Character actor,
            bool requireNetwork = false,
            bool requireStorage = false,
            bool requireAutomation = false,
            bool requireStoragePerm = false,
            bool requireGameNetwork = false,
            Action? onRejectResync = null)
        {
            actor = null!;
            if (client == null || !IsActiveServerGameplay()) { return false; }
            if (requireGameNetwork && gameNetwork == null) { return false; }
            if (requireNetwork && XeServices.Network == null) { return false; }
            if (requireStorage && XeServices.Storage == null) { return false; }
            if (requireAutomation && XeServices.Automation == null) { return false; }
            if (!AllowClientRequest(client, bucket, cooldown))
            {
                onRejectResync?.Invoke();
                return false;
            }
            if (!TryValidateActor(client, terminalId, out var validated, out var fail) || validated == null)
            {
                SendFeedback(client, terminalId, sourceTerminalId: 0, fail);
                onRejectResync?.Invoke();
                return false;
            }
            if (requireStoragePerm && XeServices.Network != null)
            {
                var pGrid = XeServices.Network.ResolveGridForTerminal(terminalId, validated);
                if (pGrid != null && !XeServices.Network.HasStoragePermission(validated, pGrid.GridId))
                {
                    SendFeedback(client, terminalId, sourceTerminalId: 0, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                    onRejectResync?.Invoke();
                    return false;
                }
            }
            actor = validated;
            return true;
        }

        private static bool TryBeginBusOrDriveCommand(
            Client? client,
            ushort targetId,
            ushort sourceTerminalId,
            RateLimitBucket bucket,
            double cooldown,
            bool isDrive,
            out Character actor,
            Action? onRejectResync = null)
        {
            actor = null!;
            if (client == null || XeServices.Storage == null || !IsActiveServerGameplay()) { return false; }
            if (!AllowClientRequest(client, bucket, cooldown))
            {
                onRejectResync?.Invoke();
                return false;
            }
            if (!TryValidateActor(client, targetId, out var validated, out var fail))
            {
                bool viaTerminal = client.Character != null &&
                    (isDrive
                        ? XeServices.Storage.CanActorAccessDriveViaTerminal(client.Character, targetId)
                        : XeServices.Storage.CanActorAccessBusViaTerminal(client.Character, targetId));
                if (!viaTerminal)
                {
                    SendFeedback(client, targetId, sourceTerminalId, fail);
                    onRejectResync?.Invoke();
                    return false;
                }
                validated = client.Character;
            }
            if (validated == null || !XePermissionGuard.IsCharacterInteractionEligible(validated))
            {
                SendFeedback(client, targetId, sourceTerminalId, XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated"));
                onRejectResync?.Invoke();
                return false;
            }
            actor = validated;
            return true;
        }

        private static bool TryBeginCharacterCommand(
            Client? client,
            RateLimitBucket bucket,
            double cooldown,
            out Character actor,
            ushort feedbackTargetId = 0,
            ushort sourceTerminalId = 0,
            bool requireNetwork = false,
            bool requireStorage = false,
            bool requireGameNetwork = false,
            Action? onRejectResync = null)
        {
            actor = null!;
            if (client == null || !IsActiveServerGameplay()) { return false; }
            if (requireGameNetwork && gameNetwork == null) { return false; }
            if (requireNetwork && XeServices.Network == null) { return false; }
            if (requireStorage && XeServices.Storage == null) { return false; }
            if (!AllowClientRequest(client, bucket, cooldown))
            {
                onRejectResync?.Invoke();
                return false;
            }
            if (!TryRequireEligibleCharacter(client, out var validated, out var fail))
            {
                if (feedbackTargetId != 0)
                {
                    SendFeedback(client, feedbackTargetId, sourceTerminalId, fail);
                }
                onRejectResync?.Invoke();
                return false;
            }
            actor = validated;
            return true;
        }

        private static void OnTerminalInterest(XeNetTerminalInterest data, Client client)
        {
            if (client == null || XeServices.Storage == null) { return; }
            ulong key = Authority.GetClientKey(client);

            if (!data.IsViewing)
            {
                XeServices.Storage.SetTerminalViewer(key, data.TerminalId, false);
                return;
            }

            if (!IsActiveServerGameplay()) { return; }
            if (!AllowClientRequest(client, RateLimitBucket.TerminalInterestOpen, 0.08)) { return; }

            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, sourceTerminalId: 0, fail);
                return;
            }
            if (XeServices.Network != null)
            {
                var pGrid = XeServices.Network.ResolveGridForTerminal(data.TerminalId, actor);
                if (pGrid != null && !XeServices.Network.HasStoragePermission(actor, pGrid.GridId))
                {
                    SendFeedback(client, data.TerminalId, sourceTerminalId: 0, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                    return;
                }
            }

            XeServices.Storage.SetTerminalViewer(key, data.TerminalId, true);
        }

        private static void OnTerminalAction(XeNetTerminalAction data, Client client)
        {
            if (client == null || XeServices.Storage == null || !IsActiveServerGameplay()) { return; }
            if ((data.ActionType == XeTerminalActionType.QuickDeposit ||
                 data.ActionType == XeTerminalActionType.SortContainers ||
                 data.ActionType == XeTerminalActionType.ImportCabinetsToDrives ||
                 data.ActionType == XeTerminalActionType.UnpackContainers) &&
                !AllowClientRequest(client, RateLimitBucket.TerminalBulkAction, 0.25))
            {
                return;
            }
            if ((data.ActionType == XeTerminalActionType.DepositItems ||
                 data.ActionType == XeTerminalActionType.PurgeMissingItem) &&
                !AllowClientRequest(client, RateLimitBucket.TerminalBatchItemAction, 0.15))
            {
                return;
            }
            if ((data.ActionType == XeTerminalActionType.Extract ||
                 data.ActionType == XeTerminalActionType.DepositHeld ||
                 data.ActionType == XeTerminalActionType.ToggleAiLock) &&
                !AllowClientRequest(client, RateLimitBucket.TerminalFastAction, 0.04))
            {
                return;
            }
            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, sourceTerminalId: 0, fail);
                return;
            }
            if (!XeDebugMode.Enabled &&
                XeServices.Network?.ResolveGridForTerminal(data.TerminalId, actor) is { } termGrid &&
                !XeServices.Network.HasStoragePermission(actor, termGrid.GridId))
            {
                SendFeedback(client, data.TerminalId, sourceTerminalId: 0, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                return;
            }

            XeCommandResult result = data.ActionType switch
            {
                XeTerminalActionType.Extract => XeServices.Storage.ExecuteExtract(
                    actor,
                    data.TerminalId,
                    new XeItemKey(data.ItemIdentifier, data.Quality, ClampLength(data.VariantKey, 128)),
                    Math.Clamp(data.Count, 0, XenoEnergistics.Storage.XeStorageService.MaxExtractBatch)),
                XeTerminalActionType.DepositHeld => XeServices.Storage.ExecuteDepositHeldItem(actor, data.TerminalId),
                XeTerminalActionType.QuickDeposit => XeServices.Storage.ExecuteQuickDeposit(actor, data.TerminalId),
                XeTerminalActionType.DepositItems => XeServices.Storage.ExecuteDepositItems(actor, data.TerminalId, data.ItemIds ?? Array.Empty<ushort>()),
                XeTerminalActionType.SortContainers => XeServices.Storage.ExecuteSortContainers(actor, data.TerminalId),
                XeTerminalActionType.ImportCabinetsToDrives => XeServices.Storage.ExecuteImportCabinetsToDrives(actor, data.TerminalId),
                XeTerminalActionType.UnpackContainers => XeServices.Storage.ExecuteUnpackContainers(actor, data.TerminalId, data.ItemIds ?? Array.Empty<ushort>()),
                XeTerminalActionType.ToggleAiLock => XeServices.Storage.ExecuteToggleAiLock(
                    actor,
                    data.TerminalId,
                    new XeItemKey(data.ItemIdentifier, data.Quality, ClampLength(data.VariantKey, 128))),
                XeTerminalActionType.PurgeMissingItem => XeServices.Storage.ExecutePurgeMissingItem(
                    actor,
                    data.TerminalId,
                    new XeItemKey(data.ItemIdentifier, data.Quality, ClampLength(data.VariantKey, 128))),
                _ => XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget")
            };

            SendFeedback(client, data.TerminalId, sourceTerminalId: 0, result);
        }

        private static void OnBusConfigUpdate(XeNetBusConfigUpdate data, Client client)
        {
            if (!TryBeginBusOrDriveCommand(client, data.BusId, data.SourceTerminalId, RateLimitBucket.BusConfigUpdate, 0.10, isDrive: false, out var actor, () => SendAuthoritativeBusResync(client, data.BusId)))
            {
                return;
            }
            if (!XeCallerContext.TryCreateForPlayer(actor, data.SourceTerminalId, out var caller, out var ctxFail))
            {
                SendFeedback(client, data.BusId, data.SourceTerminalId, ctxFail);
                SendAuthoritativeBusResync(client, data.BusId);
                return;
            }

            var cfg = data.Rule.ToConfig();
            if (!Enum.IsDefined(typeof(XeBusRole), cfg.Role) || !Enum.IsDefined(typeof(XeAccessMode), cfg.AccessMode))
            {
                SendFeedback(client, data.BusId, caller.SourceTerminalId, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                SendAuthoritativeBusResync(client, data.BusId);
                return;
            }
            cfg.Priority = Math.Clamp(cfg.Priority, -999, 999);
            cfg.AllowTags = ClampRuleString(cfg.AllowTags);
            cfg.DenyTags = ClampRuleString(cfg.DenyTags);
            cfg.StockQuota = ClampRuleString(cfg.StockQuota);
            cfg.KeepList = ClampRuleString(cfg.KeepList);

            var result = XeServices.Storage!.ExecuteUpdateBusConfig(caller.Actor, data.BusId, cfg);
            SendFeedback(client, data.BusId, caller.SourceTerminalId, result);
            if (!result.Success)
            {
                SendAuthoritativeBusResync(client, data.BusId);
            }
        }

        private static void OnBusAutoZone(XeNetBusAutoZone data, Client client)
        {
            if (data.BusId == 0)
            {
                if (!TryBeginTerminalCommand(client, data.SourceTerminalId, RateLimitBucket.BusAutoZone, 0.25, out var bulkActor, requireStorage: true, requireStoragePerm: true, onRejectResync: () => SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, 0)))
                {
                    return;
                }
                var bulkRes = XeServices.Storage!.ExecuteBulkAutoZone(bulkActor, data.SourceTerminalId);
                SendFeedback(client, data.SourceTerminalId, sourceTerminalId: 0, bulkRes);
                if (gameNetwork != null)
                {
                    if (bulkRes.Success)
                    {
                        gameNetwork.SendToClient(client, XeNetHeader.GridDirectorySync, XeCommandBus.BuildGridDirectory(data.SourceTerminalId));
                    }
                    else
                    {
                        SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, 0);
                    }
                }
                return;
            }
            if (!TryBeginBusOrDriveCommand(client, data.BusId, data.SourceTerminalId, RateLimitBucket.BusAutoZone, 0.25, isDrive: false, out var actor, () => SendAuthoritativeBusResync(client, data.BusId)))
            {
                return;
            }

            var result = XeServices.Storage!.ExecuteAutoZoneBus(actor, data.BusId);
            SendFeedback(client, data.BusId, data.SourceTerminalId, result);
            if (!result.Success)
            {
                SendAuthoritativeBusResync(client, data.BusId);
            }
        }

        private static void OnBusRebalance(XeNetBusRebalance data, Client client)
        {
            if (!TryBeginBusOrDriveCommand(client, data.BusId, data.SourceTerminalId, RateLimitBucket.BusRebalance, 0.25, isDrive: false, out var actor))
            {
                return;
            }

            var result = XeServices.Storage!.ExecuteRebalanceCabinet(actor, data.BusId);
            SendFeedback(client, data.BusId, data.SourceTerminalId, result);
        }

        private static void OnDriveConfigUpdate(XeNetDriveConfigUpdate data, Client client)
        {
            if (!TryBeginBusOrDriveCommand(client, data.DriveId, data.SourceTerminalId, RateLimitBucket.DriveConfigUpdate, 0.10, isDrive: true, out var actor, () => SendAuthoritativeDriveResync(client, data.DriveId)))
            {
                return;
            }

            if (!Enum.IsDefined(typeof(XeAccessMode), data.AccessMode))
            {
                SendFeedback(client, data.DriveId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                SendAuthoritativeDriveResync(client, data.DriveId);
                return;
            }
            var cfg = new XeDriveConfig
            {
                Priority = Math.Clamp(data.Priority, -999, 999),
                AccessMode = data.AccessMode,
                AllowTags = ClampRuleString(data.AllowTags),
                DenyTags = ClampRuleString(data.DenyTags)
            };

            var result = XeServices.Storage!.ExecuteUpdateDriveConfig(actor, data.DriveId, cfg);
            SendFeedback(client, data.DriveId, data.SourceTerminalId, result);
            if (!result.Success)
            {
                SendAuthoritativeDriveResync(client, data.DriveId);
            }
        }

        private static void OnAutomationStateRequest(XeNetAutomationStateRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.AutomationState, 0.15, out _, requireAutomation: true, requireStoragePerm: true, requireGameNetwork: true))
            {
                return;
            }

            var sync = XeServices.Automation!.BuildAutomationState(data.TerminalId);
            if (data.KnownStateHash != 0 && sync.StateHash == data.KnownStateHash)
            {
                return;
            }
            gameNetwork!.SendToClient(client, XeNetHeader.AutomationStateSync, sync);
        }

        private static void OnCraftOrderRequest(XeNetCraftOrderRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.CraftOrder, 0.12, out var actor, requireAutomation: true, requireStoragePerm: true, requireGameNetwork: true, onRejectResync: () => SendAuthoritativeAutomationResync(client, data.TerminalId)))
            {
                return;
            }

            if (data.Count <= 0 || data.Count > XenoEnergistics.Automation.XeAutomationService.MaxCraftOrderCount)
            {
                SendFeedback(client, data.TerminalId, sourceTerminalId: 0, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                SendAuthoritativeAutomationResync(client, data.TerminalId);
                return;
            }
            var result = XeServices.Automation!.ExecuteCraftOrder(
                actor,
                data.TerminalId,
                data.RecipeHash,
                data.TargetIdentifier,
                data.Count,
                data.AutoCraftSubItems);
            SendFeedback(client, data.TerminalId, sourceTerminalId: 0, result);
            gameNetwork!.SendToClient(client, XeNetHeader.AutomationStateSync, XeServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnDeconstructOrderRequest(XeNetDeconstructOrderRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.DeconstructOrder, 0.12, out var actor, requireAutomation: true, requireStoragePerm: true, requireGameNetwork: true, onRejectResync: () => SendAuthoritativeAutomationResync(client, data.TerminalId)))
            {
                return;
            }

            var result = XeServices.Automation!.ExecuteDeconstructOrder(
                actor,
                data.TerminalId,
                new XeItemKey(data.ItemIdentifier, data.Quality, ClampLength(data.VariantKey, 128)),
                data.Count);
            SendFeedback(client, data.TerminalId, sourceTerminalId: 0, result);
            gameNetwork!.SendToClient(client, XeNetHeader.AutomationStateSync, XeServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnCancelJobRequest(XeNetCancelJobRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.CancelJob, 0.10, out var actor, requireAutomation: true, requireStoragePerm: true, requireGameNetwork: true, onRejectResync: () => SendAuthoritativeAutomationResync(client, data.TerminalId)))
            {
                return;
            }

            XeCommandResult result = data.Action switch
            {
                XeCancelJobAction.CancelAll => XeServices.Automation!.ExecuteCancelAllJobs(actor, data.TerminalId),
                XeCancelJobAction.EjectOutput => XeServices.Automation!.ExecuteEjectJobOutput(actor, data.TerminalId, data.JobId),
                _ => XeServices.Automation!.ExecuteCancelJob(actor, data.TerminalId, data.JobId)
            };
            SendFeedback(client, data.TerminalId, sourceTerminalId: 0, result);
            gameNetwork!.SendToClient(client, XeNetHeader.AutomationStateSync, XeServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnControllerConfigUpdate(XeNetControllerConfigUpdate data, Client client)
        {
            if (!TryBeginCharacterCommand(client, RateLimitBucket.ControllerConfigUpdate, 0.10, out var actor, data.ControllerId, data.SourceTerminalId, requireNetwork: true, onRejectResync: () => SendAuthoritativeControllerResync(client, data.ControllerId)))
            {
                return;
            }
            if (!XeCallerContext.TryCreateForPlayer(actor, data.SourceTerminalId, out var caller, out var ctxFail))
            {
                SendFeedback(client, data.ControllerId, data.SourceTerminalId, ctxFail);
                SendAuthoritativeControllerResync(client, data.ControllerId);
                return;
            }
            var cfg = new XeControllerConfig
            {
                StorageIdTags = ClampLength(data.StorageIdTags, MaxControllerTagsLength),
                AdminIdTags = ClampLength(data.AdminIdTags, MaxControllerTagsLength),
                CraftIdTags = ClampLength(data.CraftIdTags, MaxControllerTagsLength),
                RestartDelaySeconds = float.IsFinite(data.RestartDelaySeconds) ? data.RestartDelaySeconds : 0f
            };

            var result = XeServices.Network!.ExecuteUpdateControllerConfig(caller.Actor, data.ControllerId, cfg);
            SendFeedback(client, data.ControllerId, caller.SourceTerminalId, result);
            if (!result.Success)
            {
                SendAuthoritativeControllerResync(client, data.ControllerId);
            }
        }

        private static void OnWirelessBridgeConfigUpdate(XeNetWirelessBridgeConfigUpdate data, Client client)
        {
            if (!TryBeginCharacterCommand(client, RateLimitBucket.WirelessBridgeConfigUpdate, 0.10, out var actor, data.BridgeId, data.SourceTerminalId, requireNetwork: true, onRejectResync: () => SendAuthoritativeBridgeResync(client, data.BridgeId)))
            {
                return;
            }
            var result = XeServices.Network!.ExecuteUpdateWirelessBridgeConfig(actor, data.BridgeId, data.Channel);
            SendFeedback(client, data.BridgeId, data.SourceTerminalId, result);
            if (!result.Success)
            {
                SendAuthoritativeBridgeResync(client, data.BridgeId);
            }
        }

        private static void OnAutoRuleUpdateRequest(XeNetAutoRuleUpdateRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.AutoRuleUpdate, 0.10, out var actor, requireAutomation: true, requireStoragePerm: true, requireGameNetwork: true, onRejectResync: () => SendAuthoritativeAutomationResync(client, data.TerminalId)))
            {
                return;
            }

            var result = XeServices.Automation!.ExecuteAutoRuleUpdate(actor, data);
            SendFeedback(client, data.TerminalId, sourceTerminalId: 0, result);
            gameNetwork!.SendToClient(client, XeNetHeader.AutomationStateSync, XeServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnFabricatorPullRequest(XeNetFabricatorPullRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.FabricatorId, RateLimitBucket.FabricatorPull, 0.20, out var actor, requireStorage: true))
            {
                return;
            }

            var result = XeServices.Storage!.ExecutePullFabricatorIngredients(
                actor,
                data.FabricatorId,
                data.RecipeHash,
                data.Cycles);
            SendFeedback(client, data.FabricatorId, sourceTerminalId: 0, result);
        }

        private static void OnGridDirectoryRequest(XeNetGridDirectoryRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.GridDirectory, 0.15, out _, requireStoragePerm: true, requireGameNetwork: true))
            {
                return;
            }

            var directory = XeCommandBus.BuildGridDirectory(data.TerminalId);
            gameNetwork!.SendToClient(client, XeNetHeader.GridDirectorySync, directory);
        }

        private static void OnLocateItemRequest(XeNetLocateItemRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.LocateItem, 0.15, out var actor, requireNetwork: true, requireStorage: true, requireStoragePerm: true, requireGameNetwork: true))
            {
                return;
            }

            var grid = XeServices.Network!.ResolveGridForTerminal(data.TerminalId, actor);
            var targets = grid != null && grid.IsOnline
                ? XeServices.Storage!.FindContainersHoldingItem(grid.GridId, new XeItemKey(data.ItemIdentifier, data.Quality, ClampLength(data.VariantKey, 128)))
                : Array.Empty<ushort>();

            string label = ItemPrefab.Prefabs.TryGet(data.ItemIdentifier, out var prefab) && !string.IsNullOrEmpty(prefab.Name?.Value)
                ? prefab.Name.Value
                : data.ItemIdentifier.Value;

            gameNetwork!.SendToClient(client, XeNetHeader.LocateResult, new XeNetLocateResult
            {
                TerminalId = data.TerminalId,
                TargetEntityIds = XeNetLimits.ClampArray(targets is ushort[] arr ? arr : targets.ToArray(), XeNetLimits.MaxDirectoryEntries),
                Label = label
            });
        }

        private static ushort ResolveAuthorizedDirectoryTarget(Client client, ushort sourceTerminalId, ushort fallbackBusId)
        {
            if (XeServices.Network == null) { return 0; }
            if (sourceTerminalId != 0 &&
                TryValidateActor(client, sourceTerminalId, out var termActor, out _))
            {
                var tg = XeServices.Network.ResolveGridForTerminal(sourceTerminalId, termActor);
                if (tg == null || XeServices.Network.HasStoragePermission(termActor, tg.GridId))
                {
                    return sourceTerminalId;
                }
            }
            if (fallbackBusId != 0 && client.Character != null && XePermissionGuard.IsCharacterInteractionEligible(client.Character))
            {
                var actor = client.Character;
                bool canReach = XeDebugMode.Enabled ||
                                XeServices.Network.CanInteractWithEntity(actor, fallbackBusId) ||
                                (XeServices.Storage != null && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, fallbackBusId));
                if (canReach)
                {
                    var fg = XeServices.Network.GetGridForEntity(fallbackBusId) ?? XeServices.Network.ResolveGridForTerminal(fallbackBusId, actor);
                    if (fg == null || XeServices.Network.HasStoragePermission(actor, fg.GridId))
                    {
                        return fallbackBusId;
                    }
                }
            }
            return 0;
        }

        private static void OnLinkAction(XeNetLinkAction data, Client client)
        {
            if (client == null || XeServices.Network == null || !IsActiveServerGameplay()) { return; }

            if (data.ContainerItemId == 0)
            {
                if (!TryValidateActor(client, data.BusId, out var bulkActor, out var bulkFail))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, bulkFail);
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
                if (!AllowClientRequest(client, RateLimitBucket.LinkBulk, 0.35))
                {
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
                var bulkRes = XeServices.Network.ExecuteBulkContainerLink(bulkActor, data.BusId, data.IsLink);
                XeServices.Network.FlushTopologyIfDirty();
                SendFeedback(client, data.BusId, data.SourceTerminalId, bulkRes);
                SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                return;
            }

            if (!TryRequireEligibleCharacter(client, out var actor, out var elFail))
            {
                SendFeedback(client, data.BusId, data.SourceTerminalId, elFail);
                return;
            }
            if (!AllowClientRequest(client, RateLimitBucket.LinkSingle, 0.10))
            {
                SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                return;
            }

            bool canAccess = XeDebugMode.Enabled ||
                             XeServices.Network.CanInteractWithEntity(actor, data.BusId) ||
                             XeServices.Network.CanInteractWithEntity(actor, data.ContainerItemId) ||
                             (XeServices.Storage != null && XeServices.Storage.CanActorAccessEntityViaTerminal(actor, data.BusId));
            if (!canAccess)
            {
                SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized"));
                SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                return;
            }

            var busGrid = XeServices.Network.GetGridForEntity(data.BusId);
            if (busGrid != null)
            {
                if (!XeServices.Network.HasAdminPermission(actor, busGrid.GridId))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
                if (!XeDebugMode.Enabled &&
                    Entity.FindEntityByID(data.ContainerItemId) is Item linkedCont &&
                    !linkedCont.Removed &&
                    !XePermissionGuard.IsSameTeamForSubmarineAccess(actor, linkedCont.Submarine))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam"));
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
            }
            else if (!XeDebugMode.Enabled)
            {
                if (Entity.FindEntityByID(data.BusId) is not Item busItem || busItem.Removed)
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
                if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, busItem.Submarine))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam"));
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
                if (busItem.GetComponent<XeControllerComponent>() is { } offlineCtrl &&
                    !string.IsNullOrWhiteSpace(offlineCtrl.AdminIdTags) &&
                    !XePermissionGuard.CharacterSatisfiesTags(actor, busItem.Submarine, offlineCtrl.AdminIdTags))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
                if (Entity.FindEntityByID(data.ContainerItemId) is Item contItem && !contItem.Removed &&
                    !XePermissionGuard.IsSameTeamForSubmarineAccess(actor, contItem.Submarine))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam"));
                    SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                    return;
                }
            }

            if (data.IsLink)
            {
                bool ok = XeServices.Network.TryLinkBusToContainer(data.BusId, data.ContainerItemId, out var reason);
                SendFeedback(client, data.BusId, data.SourceTerminalId, ok
                    ? XeCommandResult.Ok(1, "xe.msg.linked")
                    : XeCommandResult.Fail(XeResultCode.InvalidTarget, $"xe.linkfail.{reason.ToString().ToLowerInvariant()}"));
            }
            else
            {
                bool ok = XeServices.Network.TryUnlinkBusFromContainer(data.BusId, data.ContainerItemId);
                SendFeedback(client, data.BusId, data.SourceTerminalId, ok
                    ? XeCommandResult.Ok(1, "xe.msg.unlinked")
                    : XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.linkfail.notlinked"));
            }
            if (gameNetwork != null)
            {
                XeServices.Network.FlushTopologyIfDirty();
                SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
            }
        }

        private static void OnTerminalSnapshotReady(ulong clientKey, XeNetTerminalSnapshot snapshot)
        {
            var client = FindClient(clientKey);
            if (client == null || gameNetwork == null) { return; }
            gameNetwork.SendToClient(client, XeNetHeader.TerminalSnapshot, snapshot);
        }

        private static void OnTerminalDeltaReady(ulong clientKey, XeNetTerminalDelta delta)
        {
            var client = FindClient(clientKey);
            if (client == null || gameNetwork == null) { return; }
            gameNetwork.SendToClient(client, XeNetHeader.TerminalDelta, delta);
        }

        private static void SendToTeam<T>(CharacterTeamType team, XeNetHeader header, T packet) where T : struct, INetSerializableStruct
        {
            if (gameNetwork == null) { return; }
            if (GameMain.Server?.ConnectedClients == null)
            {
                gameNetwork.Broadcast(header, packet);
                return;
            }
            if (team == CharacterTeamType.None)
            {
                if (IsPvPGameMode()) { return; }
                gameNetwork.Broadcast(header, packet);
                return;
            }
            foreach (var c in GameMain.Server.ConnectedClients)
            {
                if (c == null) { continue; }
                CharacterTeamType cTeam = c.Character?.TeamID ?? c.TeamID;
                if (cTeam != CharacterTeamType.None && cTeam == team)
                {
                    gameNetwork.SendToClient(c, header, packet);
                }
            }
        }

        private static CharacterTeamType ResolveEntityTeam(ushort entityId)
        {
            if (entityId == 0 || Entity.FindEntityByID(entityId) is not Item it)
            {
                return CharacterTeamType.None;
            }
            if (it.GetRootInventoryOwner() is Character owner && owner.TeamID != CharacterTeamType.None)
            {
                return owner.TeamID;
            }
            return it.Submarine?.TeamID ?? CharacterTeamType.None;
        }

        private static CharacterTeamType ResolveSubTeam(int subId)
        {
            if (subId == 0 || Submarine.Loaded == null) { return CharacterTeamType.None; }
            for (int i = 0; i < Submarine.Loaded.Count; i++)
            {
                if (Submarine.Loaded[i]?.ID == subId)
                {
                    return Submarine.Loaded[i].TeamID;
                }
            }
            return CharacterTeamType.None;
        }

        private static void OnDynamicLinkChanged(ushort busId, ushort containerItemId, bool isLinked)
        {
            SendToTeam(ResolveEntityTeam(busId), XeNetHeader.LinkDelta, new XeLinkDeltaPacket
            {
                BusId = busId,
                ContainerItemId = containerItemId,
                IsLinked = isLinked
            });
        }

        private static void OnBusConfigSynced(ushort busId, XeBusConfig config, IReadOnlyList<ushort> linkedIds)
        {
            if (gameNetwork == null) { return; }
            SendToTeam(ResolveEntityTeam(busId), XeNetHeader.BusConfigSync, new XeNetBusConfigSync
            {
                BusId = busId,
                Rule = XeNetBusRulePayload.FromConfig(config),
                LinkedContainerIds = XeNetLimits.ClampArray(linkedIds is ushort[] arr ? arr : linkedIds.ToArray(), XeNetLimits.MaxDirectoryEntries)
            });
        }

        private static void OnDriveConfigSynced(ushort driveId, XeDriveConfig config)
        {
            if (gameNetwork == null || driveId == 0 || config == null) { return; }
            SendToTeam(ResolveEntityTeam(driveId), XeNetHeader.DriveConfigSync, new XeNetDriveConfigSync
            {
                DriveId = driveId,
                Priority = Math.Clamp(config.Priority, -999, 999),
                AccessMode = config.AccessMode,
                AllowTags = config.AllowTags ?? string.Empty,
                DenyTags = config.DenyTags ?? string.Empty
            });
        }

        private static void OnWirelessBridgeConfigSynced(ushort bridgeId, int channel)
        {
            SendToTeam(ResolveEntityTeam(bridgeId), XeNetHeader.WirelessBridgeConfigSync, new XeNetWirelessBridgeConfigSync
            {
                BridgeId = bridgeId,
                Channel = channel
            });
        }

        private static void OnAssemblerActiveChanged(ushort entityId, bool isActive)
        {
            SendToTeam(ResolveEntityTeam(entityId), XeNetHeader.AssemblerStateSync, new XeNetAssemblerStateSync
            {
                EntityId = entityId,
                IsActive = isActive
            });
        }

        private static void OnDisplayConfigUpdate(XeNetDisplayConfigUpdate data, Client client)
        {
            if (client == null || XeServices.Network == null || !IsActiveServerGameplay()) { return; }
            if (!AllowClientRequest(client, RateLimitBucket.DisplayConfigUpdate, 0.10))
            {
                SendAuthoritativeDisplayResync(client, data.PanelId);
                return;
            }
            if (!TryValidateDisplayClusterActor(client, data.PanelId, out var actor, out var fail))
            {
                SendFeedback(client, data.PanelId, sourceTerminalId: 0, fail);
                SendAuthoritativeDisplayResync(client, data.PanelId);
                return;
            }

            var cfg = XeDisplayConfigCodec.Deserialize(data.ConfigJson);
            var result = XeServices.Network.ExecuteUpdateDisplayConfig(actor, data.PanelId, cfg);
            SendFeedback(client, data.PanelId, sourceTerminalId: 0, result);
            if (!result.Success)
            {
                SendAuthoritativeDisplayResync(client, data.PanelId);
            }
        }

        private static void OnDisplaySwitchToggle(XeNetDisplaySwitchToggle data, Client client)
        {
            if (client == null || XeServices.Network == null || !IsActiveServerGameplay()) { return; }
            if (!AllowClientRequest(client, RateLimitBucket.DisplaySwitchToggle, 0.08))
            {
                SendAuthoritativeDisplayResync(client, data.MasterPanelId);
                return;
            }
            if (!TryValidateDisplayClusterActor(client, data.MasterPanelId, out var actor, out var fail))
            {
                SendFeedback(client, data.MasterPanelId, sourceTerminalId: 0, fail);
                SendAuthoritativeDisplayResync(client, data.MasterPanelId);
                return;
            }

            bool? explicitVal = data.HasExplicit ? data.ExplicitState : null;
            var result = XeServices.Network.ExecuteToggleDisplaySwitch(actor, data.MasterPanelId, data.Channel, explicitVal);
            SendFeedback(client, data.MasterPanelId, sourceTerminalId: 0, result);
            if (!result.Success)
            {
                SendAuthoritativeDisplayResync(client, data.MasterPanelId);
            }
        }

        private static void OnVanillaDisplayBindUpdate(XeNetVanillaDisplayBindUpdate data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.DisplayItemId, RateLimitBucket.VanillaDisplayBindUpdate, 0.10, out var actor, onRejectResync: () => SendAuthoritativeVanillaDisplayResync(client, data.DisplayItemId)))
            {
                return;
            }

            var binding = data.Unbind ? null : XeVanillaDisplayCodec.DeserializeBinding(data.BindingJson);
            var result = XeVanillaDisplayService.ExecuteBindOrUnbind(actor, data.DisplayItemId, data.Unbind, binding);
            SendFeedback(client, data.DisplayItemId, sourceTerminalId: 0, result);
            if (!result.Success)
            {
                SendAuthoritativeVanillaDisplayResync(client, data.DisplayItemId);
            }
        }

        private static void OnDisplayDirectoryRequest(XeNetDisplayDirectoryRequest data, Client client)
        {
            if (client == null || gameNetwork == null || !IsActiveServerGameplay()) { return; }
            if (!AllowClientRequest(client, RateLimitBucket.DisplayDirectory, 0.15)) { return; }
            if (!TryValidateDisplayClusterActor(client, data.RequestEntityId, out var dispActor, out var fail))
            {
                SendFeedback(client, data.RequestEntityId, sourceTerminalId: 0, fail);
                return;
            }
            if (!XeDebugMode.Enabled &&
                XeServices.Network?.GetGridForEntity(data.RequestEntityId) is { } dg &&
                !XeServices.Network.HasStoragePermission(dispActor, dg.GridId))
            {
                SendFeedback(client, data.RequestEntityId, sourceTerminalId: 0, XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied"));
                return;
            }
            var entries = XeCommandBus.BuildDisplayDirectory(data.RequestEntityId);
            string json = System.Text.Json.JsonSerializer.Serialize(entries, XePersistentJson.DefaultOptions);
            while (json.Length > 64 * 1024 && entries.Count > 0)
            {
                entries.RemoveAt(entries.Count - 1);
                json = System.Text.Json.JsonSerializer.Serialize(entries, XePersistentJson.DefaultOptions);
            }
            gameNetwork.SendToClient(client, XeNetHeader.DisplayDirectorySync, new XeNetDisplayDirectorySync
            {
                RequestEntityId = data.RequestEntityId,
                DirectoryJson = json
            });
        }

        private static void OnDisplayConfigSynced(ushort panelId, string configJson)
        {
            SendToTeam(ResolveEntityTeam(panelId), XeNetHeader.DisplayConfigSync, new XeNetDisplayConfigSync
            {
                PanelId = panelId,
                ConfigJson = configJson ?? string.Empty
            });
        }

        private static void OnPowerHubModeUpdate(XeNetPowerHubModeUpdate data, Client client)
        {
            if (!TryBeginCharacterCommand(client, RateLimitBucket.PowerHubModeUpdate, 0.10, out var actor, data.HubId, data.SourceTerminalId, requireNetwork: true, onRejectResync: () => SendAuthoritativePowerHubResync(client, data.HubId)))
            {
                return;
            }
            if (!XeCallerContext.TryCreateForPlayer(actor, data.SourceTerminalId, out var caller, out var ctxFail))
            {
                SendFeedback(client, data.HubId, data.SourceTerminalId, ctxFail);
                SendAuthoritativePowerHubResync(client, data.HubId);
                return;
            }
            if (!Enum.IsDefined(typeof(XenoEnergistics.Power.XePowerHubMode), (int)data.Mode))
            {
                SendFeedback(client, data.HubId, caller.SourceTerminalId, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                SendAuthoritativePowerHubResync(client, data.HubId);
                return;
            }
            var mode = (XenoEnergistics.Power.XePowerHubMode)data.Mode;
            var result = XeServices.Network!.ExecuteUpdatePowerHubMode(caller.Actor, data.HubId, mode, data.ReserveRatio, data.ChargeRateLimitRatio);
            SendFeedback(client, data.HubId, caller.SourceTerminalId, result);
            if (!result.Success)
            {
                SendAuthoritativePowerHubResync(client, data.HubId);
            }
        }

        private static bool CanClientReceiveEntityConfigResync(Client? client, ushort entityId)
        {
            if (client == null || entityId == 0) { return false; }
            var actor = client.Character;
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor)) { return false; }
            if (XeDebugMode.Enabled) { return true; }
            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed) { return false; }
            if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, item.Submarine)) { return false; }

            var net = XeServices.Network;
            if (net != null)
            {
                var grid = net.GetGridForEntity(entityId);
                if (grid == null && net.TryGetPrimaryHostForContainer(entityId, out ushort hostId))
                {
                    grid = net.GetGridForEntity(hostId);
                }
                if (grid != null && !net.HasStoragePermission(actor, grid.GridId))
                {
                    return false;
                }
            }
            return true;
        }

        private static void SendAuthoritativeAutomationResync(Client client, ushort terminalId)
        {
            if (gameNetwork == null || terminalId == 0 || XeServices.Automation == null || !CanClientReceiveEntityConfigResync(client, terminalId)) { return; }
            gameNetwork.SendToClient(client, XeNetHeader.AutomationStateSync, XeServices.Automation.BuildAutomationState(terminalId));
        }

        private static void SendAuthoritativeDirectoryResync(Client client, ushort sourceTerminalId, ushort fallbackBusId)
        {
            if (gameNetwork == null) { return; }
            ushort dirTarget = ResolveAuthorizedDirectoryTarget(client, sourceTerminalId, fallbackBusId);
            if (dirTarget != 0)
            {
                gameNetwork.SendToClient(client, XeNetHeader.GridDirectorySync, XeCommandBus.BuildGridDirectory(dirTarget));
            }
        }

        private static void SendAuthoritativeBusResync(Client client, ushort busId)
        {
            if (gameNetwork == null || busId == 0 || XeServices.Network == null || !CanClientReceiveEntityConfigResync(client, busId)) { return; }
            if (!XeServices.Network.TryGetPrimaryHostForContainer(busId, out ushort hostId) ||
                Entity.FindEntityByID(hostId) is not Item hostItem ||
                hostItem.Removed ||
                hostItem.GetComponent<XeControllerComponent>() is not { } hostCtrl)
            {
                return;
            }
            var cfg = hostCtrl.GetCabinetConfig(busId);
            gameNetwork.SendToClient(client, XeNetHeader.BusConfigSync, new XeNetBusConfigSync
            {
                BusId = busId,
                Rule = XeNetBusRulePayload.FromConfig(cfg),
                LinkedContainerIds = new[] { busId }
            });
        }

        private static void SendAuthoritativeControllerResync(Client client, ushort controllerId)
        {
            if (gameNetwork == null ||
                controllerId == 0 ||
                !CanClientReceiveEntityConfigResync(client, controllerId) ||
                Entity.FindEntityByID(controllerId) is not Item item ||
                item.Removed ||
                item.GetComponent<XeControllerComponent>() is not { } ctrl)
            {
                return;
            }
            gameNetwork.SendToClient(client, XeNetHeader.ControllerConfigSync, new XeNetControllerConfigSync
            {
                ControllerId = controllerId,
                StorageIdTags = ctrl.StorageIdTags ?? string.Empty,
                AdminIdTags = ctrl.AdminIdTags ?? string.Empty,
                CraftIdTags = ctrl.CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(ctrl.RestartDelaySeconds, 0f, 30f)
            });
        }

        private static void SendAuthoritativeDriveResync(Client client, ushort driveId)
        {
            if (gameNetwork == null ||
                driveId == 0 ||
                !CanClientReceiveEntityConfigResync(client, driveId) ||
                Entity.FindEntityByID(driveId) is not Item item ||
                item.Removed ||
                item.GetComponent<XeDriveComponent>() is not { } drive)
            {
                return;
            }
            var cfg = drive.GetConfig();
            gameNetwork.SendToClient(client, XeNetHeader.DriveConfigSync, new XeNetDriveConfigSync
            {
                DriveId = driveId,
                Priority = Math.Clamp(cfg.Priority, -999, 999),
                AccessMode = cfg.AccessMode,
                AllowTags = cfg.AllowTags ?? string.Empty,
                DenyTags = cfg.DenyTags ?? string.Empty
            });
        }

        private static void SendAuthoritativeBridgeResync(Client client, ushort bridgeId)
        {
            if (gameNetwork == null ||
                bridgeId == 0 ||
                !CanClientReceiveEntityConfigResync(client, bridgeId) ||
                Entity.FindEntityByID(bridgeId) is not Item item ||
                item.Removed ||
                item.GetComponent<XeControllerComponent>() is not { } host)
            {
                return;
            }
            gameNetwork.SendToClient(client, XeNetHeader.WirelessBridgeConfigSync, new XeNetWirelessBridgeConfigSync
            {
                BridgeId = bridgeId,
                Channel = host.BridgeChannel
            });
        }

        private static void SendAuthoritativeDisplayResync(Client client, ushort panelId)
        {
            if (gameNetwork == null || panelId == 0 || !CanClientReceiveEntityConfigResync(client, panelId)) { return; }
            ushort masterId = XeDisplayClusterManager.ResolveMasterPanelId(panelId);
            if (Entity.FindEntityByID(masterId) is not Item item ||
                item.Removed ||
                item.GetComponent<XeDisplayPanelComponent>() is not { } panel)
            {
                return;
            }
            string cfgJson = !string.IsNullOrEmpty(panel.DisplayConfigJson)
                ? panel.DisplayConfigJson
                : XeDisplayConfigCodec.Serialize(panel.GetConfigSnapshot());
            gameNetwork.SendToClient(client, XeNetHeader.DisplayConfigSync, new XeNetDisplayConfigSync
            {
                PanelId = masterId,
                ConfigJson = cfgJson
            });
        }

        private static void SendAuthoritativeVanillaDisplayResync(Client client, ushort displayItemId)
        {
            if (gameNetwork == null || displayItemId == 0 || !CanClientReceiveEntityConfigResync(client, displayItemId)) { return; }
            bool bound = XeVanillaDisplayService.TryGetBinding(displayItemId, out var binding);
            string bindJson = string.Empty;
            if (bound && binding != null)
            {
                if (!VanillaDisplayBindJsonCache.TryGetValue(displayItemId, out string? cachedBind))
                {
                    cachedBind = XeVanillaDisplayCodec.SerializeBinding(binding);
                    VanillaDisplayBindJsonCache[displayItemId] = cachedBind;
                }
                bindJson = cachedBind;
            }
            gameNetwork.SendToClient(client, XeNetHeader.VanillaDisplayBindSync, new XeNetVanillaDisplayBindSync
            {
                DisplayItemId = displayItemId,
                Bound = bound,
                BindingJson = bindJson
            });
        }

        private static void SendAuthoritativePowerHubResync(Client client, ushort hubId)
        {
            if (gameNetwork == null ||
                hubId == 0 ||
                !CanClientReceiveEntityConfigResync(client, hubId) ||
                Entity.FindEntityByID(hubId) is not Item item ||
                item.Removed ||
                item.GetComponent<XeControllerComponent>() is not { } ctrl)
            {
                return;
            }
            gameNetwork.SendToClient(client, XeNetHeader.PowerHubModeSync, new XeNetPowerHubModeSync
            {
                HubId = hubId,
                Mode = (int)ctrl.HubMode,
                ReserveRatio = ctrl.ReserveRatio,
                ChargeRateLimitRatio = ctrl.ChargeRateLimitRatio
            });
        }

        private static void OnPowerHubModeSynced(ushort hubId, int mode, float reserveRatio, float chargeRateLimitRatio)
        {
            SendToTeam(ResolveEntityTeam(hubId), XeNetHeader.PowerHubModeSync, new XeNetPowerHubModeSync
            {
                HubId = hubId,
                Mode = mode,
                ReserveRatio = reserveRatio,
                ChargeRateLimitRatio = chargeRateLimitRatio
            });
        }

        private static void OnWirelessPowerEnrollUpdate(XeNetWirelessPowerEnrollUpdate data, Client client)
        {
            ushort target = data.SourceEntityId != 0 ? data.SourceEntityId : data.TargetEntityId;
            if (!TryBeginCharacterCommand(
                    client,
                    RateLimitBucket.WirelessPowerEnroll,
                    0.10,
                    out var actor,
                    target,
                    data.SourceTerminalId,
                    onRejectResync: () => SendAuthoritativeWirelessPowerResync(client, target)))
            {
                return;
            }
            if (!Enum.IsDefined(typeof(XenoEnergistics.Power.XeWirelessPowerAction), data.Action))
            {
                SendFeedback(client, target, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                SendAuthoritativeWirelessPowerResync(client, target);
                return;
            }
            var action = (XenoEnergistics.Power.XeWirelessPowerAction)data.Action;
            if (action == XenoEnergistics.Power.XeWirelessPowerAction.SetProfile)
            {
                if (!Enum.IsDefined(typeof(XenoEnergistics.Power.XePowerGridProfile), data.ExplicitTier))
                {
                    SendFeedback(client, data.SourceEntityId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                    SendAuthoritativeWirelessPowerResync(client, data.SourceEntityId);
                    return;
                }
                var profile = (XenoEnergistics.Power.XePowerGridProfile)data.ExplicitTier;
                var pRes = XenoEnergistics.Power.XeWirelessPowerGridService.ExecuteSetProfile(actor, data.SourceEntityId, profile);
                SendFeedback(client, data.SourceEntityId, data.SourceTerminalId, pRes);
                if (!pRes.Success) { SendAuthoritativeWirelessPowerResync(client, data.SourceEntityId); }
                return;
            }
            if (!Enum.IsDefined(typeof(XenoEnergistics.Power.XePowerPriorityTier), data.ExplicitTier))
            {
                SendFeedback(client, target, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                SendAuthoritativeWirelessPowerResync(client, target);
                return;
            }
            var tier = (XenoEnergistics.Power.XePowerPriorityTier)data.ExplicitTier;
            var res = XenoEnergistics.Power.XeWirelessPowerGridService.ExecuteAction(actor, data.SourceEntityId, data.TargetEntityId, action, tier);
            SendFeedback(client, target, data.SourceTerminalId, res);
            if (!res.Success) { SendAuthoritativeWirelessPowerResync(client, target); }
        }

        private static void SendAuthoritativeWirelessPowerResync(Client client, ushort entityId)
        {
            if (gameNetwork == null || !CanClientReceiveEntityConfigResync(client, entityId)) { return; }
            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed || item.Submarine == null) { return; }
            gameNetwork.SendToClient(client, XeNetHeader.WirelessPowerStateSync, BuildWirelessPowerSyncPacket(item.Submarine.ID, includeEntries: true));
        }

        private static void OnWirelessPowerStateSynced(int submarineId, bool includeEntries)
        {
            if (gameNetwork == null || submarineId == 0) { return; }
            SendToTeam(ResolveSubTeam(submarineId), XeNetHeader.WirelessPowerStateSync, BuildWirelessPowerSyncPacket(submarineId, includeEntries));
        }

        private static XeNetWirelessPowerStateSync BuildWirelessPowerSyncPacket(int submarineId, bool includeEntries)
        {
            string entriesJson = string.Empty;
            if (includeEntries)
            {
                var enrolled = XenoEnergistics.Power.XeWirelessPowerGridService.GetEnrolledForSubmarine(submarineId);
                if (enrolled.Count > 0)
                {
                    entriesJson = XenoEnergistics.Power.XeWirelessPowerGridService.SerializeEntries(enrolled);
                }
            }
            var snap = XenoEnergistics.Power.XeWirelessPowerGridService.GetSnapshot(submarineId);
            return new XeNetWirelessPowerStateSync
            {
                SubmarineId = submarineId,
                IncludeEntries = includeEntries,
                EntriesJson = entriesJson,
                Tier0Voltage = snap.Tier0Voltage,
                Tier1Voltage = snap.Tier1Voltage,
                Tier2Voltage = snap.Tier2Voltage,
                IsShedding = snap.IsShedding,
                TotalDemandWatts = snap.TotalDemandWatts,
                Tier0DemandWatts = snap.Tier0DemandWatts,
                Tier1DemandWatts = snap.Tier1DemandWatts,
                Tier2DemandWatts = snap.Tier2DemandWatts,
                ActiveProfile = (byte)snap.ActiveProfile,
                Ema5sDemandWatts = snap.Ema5sDemandWatts,
                Ema30sDemandWatts = snap.Ema30sDemandWatts,
                WirelessCapacityWatts = snap.WirelessCapacityWatts
            };
        }

        private static bool ActorHasRelocator(Character? actor)
        {
            if (actor?.Inventory == null) { return false; }
            foreach (var it in actor.Inventory.AllItems)
            {
                if (it == null || it.Removed) { continue; }
                if (it.GetComponent<XeRelocatorComponent>() != null || it.HasTag("xe_relocator".ToIdentifier()))
                {
                    return true;
                }
            }
            return false;
        }

        private static void OnPackFixtureRequest(XeNetPackFixtureRequest data, Client client)
        {
            if (!TryBeginCharacterCommand(client, RateLimitBucket.PackFixture, 0.20, out var actor, data.TargetEntityId))
            {
                return;
            }
            if (!XeDebugMode.Enabled && !ActorHasRelocator(actor))
            {
                SendFeedback(client, data.TargetEntityId, sourceTerminalId: 0, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized"));
                return;
            }
            var res = XeFixtureRelocatorService.ExecutePackFixture(actor, data.TargetEntityId, data.VacuumToMe);
            SendFeedback(client, data.TargetEntityId, sourceTerminalId: 0, res);
        }

        private static void OnDeployFixtureRequest(XeNetDeployFixtureRequest data, Client client)
        {
            if (!TryBeginCharacterCommand(client, RateLimitBucket.DeployFixture, 0.20, out var actor, data.PackedItemId))
            {
                return;
            }
            if (!float.IsFinite(data.WorldX) || !float.IsFinite(data.WorldY))
            {
                SendFeedback(client, data.PackedItemId, sourceTerminalId: 0, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                return;
            }
            var pos = new Microsoft.Xna.Framework.Vector2(data.WorldX, data.WorldY);
            var res = XeFixtureRelocatorService.ExecuteDeployFixture(actor, data.PackedItemId, pos, data.FlippedX);
            SendFeedback(client, data.PackedItemId, sourceTerminalId: 0, res);
        }

        private static void OnHudTelemetrySubscribe(XeNetHudTelemetrySubscribe data, Client client)
        {
            // no-actor-guard: subscribes caller's own HUD key; server filters by client.Character.Submarine on send.
            if (client == null) { return; }
            ulong key = Authority.GetClientKey(client);
            if (!data.Enabled)
            {
                HudSubscribers.Remove(key);
                return;
            }
            if (!IsActiveServerGameplay()) { return; }

            if (!AllowClientRequest(client, RateLimitBucket.HudTelemetrySubscribe, 0.25)) { return; }

            var entry = new HudSubEntry { LastSeenTime = Timing.TotalTime };
            string rawCsv = data.WatchedItemsCsv ?? string.Empty;
            if (rawCsv.Length > 1024) { rawCsv = rawCsv[..1024]; }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(rawCsv))
            {
                string[] parts = rawCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (int i = 0; i < parts.Length && entry.Items.Count < 24; i++)
                {
                    if (parts[i].Length > 0 && seen.Add(parts[i]))
                    {
                        entry.Items.Add(parts[i]);
                    }
                }
            }
            entry.WatchedCsv = string.Join(",", entry.Items);
            HudSubscribers[key] = entry;
        }

        private static void OnPackedFixtureSyncedHandler(ushort itemId, XePackedFixtureComponent comp)
        {
            if (gameNetwork == null || itemId == 0 || comp == null) { return; }
            SendToTeam(ResolveEntityTeam(itemId), XeNetHeader.PackedFixtureSync, BuildPackedFixturePacket(itemId, comp));
        }

        private static void OnVanillaLinksRestoredHandler(ushort itemId, ushort[] partnerIds, byte[] directionMasks, bool displaySideBySide, string overrideName, string description)
        {
            if (gameNetwork == null || itemId == 0) { return; }
            var packet = new XeNetVanillaLinkSync
            {
                ItemId = itemId,
                DisplaySideBySide = displaySideBySide,
                PartnerIds = XeNetLimits.ClampArray(partnerIds, XeNetLimits.MaxSmallEntries),
                DirectionMasks = XeNetLimits.ClampArray(directionMasks, XeNetLimits.MaxSmallEntries),
                OverrideName = ClampLength(overrideName, 256),
                Description = ClampLength(description, 1024)
            };
            RestoredVanillaLinksThisRound[itemId] = packet;
            SendToTeam(ResolveEntityTeam(itemId), XeNetHeader.VanillaLinkSync, packet);
        }

        private static XeNetPackedFixtureSync BuildPackedFixturePacket(ushort itemId, XePackedFixtureComponent comp)
        {
            return new XeNetPackedFixtureSync
            {
                ItemId = itemId,
                TargetPrefabId = comp.TargetPrefabId ?? string.Empty,
                TargetDisplayName = comp.TargetDisplayName ?? string.Empty,
                SavedConditionPct = comp.SavedConditionPct,
                SavedQuality = comp.SavedQuality,
                SavedScale = comp.SavedScale,
                SavedFlippedX = comp.SavedFlippedX,
                SavedTags = comp.SavedTags ?? string.Empty,
                SavedColorRgba = comp.SavedColorRgba ?? string.Empty,
                SavedOverrideName = comp.SavedOverrideName ?? string.Empty,
                SavedDescription = comp.SavedDescription ?? string.Empty,
                SavedDisplaySideBySide = comp.SavedDisplaySideBySide,
                SavedVanillaLinksJson = ClampLength(comp.SavedVanillaLinksJson, XeFixtureRelocatorService.MaxSavedVanillaLinksJsonLength)
            };
        }

        private static void OnVanillaDisplayBindSyncedHandler(ushort displayItemId, bool bound, XeVanillaDisplayBinding? binding)
        {
            string bindJson = string.Empty;
            if (bound && binding != null)
            {
                bindJson = XeVanillaDisplayCodec.SerializeBinding(binding);
                VanillaDisplayBindJsonCache[displayItemId] = bindJson;
            }
            else
            {
                VanillaDisplayBindJsonCache.Remove(displayItemId);
            }
            SendToTeam(ResolveEntityTeam(displayItemId), XeNetHeader.VanillaDisplayBindSync, new XeNetVanillaDisplayBindSync
            {
                DisplayItemId = displayItemId,
                Bound = bound,
                BindingJson = bindJson
            });
        }

        private static void OnVanillaDisplayVisualSyncedHandler(ushort displayItemId, Microsoft.Xna.Framework.Color textColor, bool ignoreLocalization)
        {
            SendToTeam(ResolveEntityTeam(displayItemId), XeNetHeader.VanillaDisplayVisualSync, new XeNetVanillaDisplayVisualSync
            {
                DisplayItemId = displayItemId,
                IgnoreLocalization = ignoreLocalization,
                ColorR = textColor.R,
                ColorG = textColor.G,
                ColorB = textColor.B,
                ColorA = textColor.A
            });
        }

        private static void OnTerminalPresetSyncedHandler(ushort terminalId, string defaultOpenFilter, string pinnedFilterIds)
        {
            if (gameNetwork == null || !Authority.IsServerAuthority || terminalId == 0) { return; }
            SendToTeam(ResolveEntityTeam(terminalId), XeNetHeader.TerminalPresetSync, new XeNetTerminalPresetSync
            {
                TerminalId = terminalId,
                DefaultOpenFilter = defaultOpenFilter ?? string.Empty,
                PinnedFilterIds = pinnedFilterIds ?? string.Empty
            });
        }

        private static void OnServerPostUpdate(float deltaTime)
        {
            if (gameNetwork == null || !Authority.IsServerAuthority || !IsActiveServerGameplay()) { return; }
            var clients = GameMain.Server?.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            telemetryBroadcastAccum += Math.Max(0f, deltaTime);
            if (telemetryBroadcastAccum < 1.0f) { return; }
            telemetryBroadcastAccum = 0f;

            double now = Timing.TotalTime;
            ActiveDisplayMasterIdsBuffer.Clear();

            var clusters = XeDisplayClusterManager.GetAllClusters();
            for (int i = 0; i < clusters.Count; i++)
            {
                var c = clusters[i];
                if (Entity.FindEntityByID(c.MasterEntityId) is not Item masterItem || masterItem.Removed) { continue; }
                ActiveDisplayMasterIdsBuffer.Add(c.MasterEntityId);
                CharacterTeamType panelTeam = ResolveEntityTeam(c.MasterEntityId);
                if (!HasAnyConnectedClientOnTeam(panelTeam)) { continue; }
                var snap = XeDisplayTelemetryService.BuildSnapshotForMasterPanel(masterItem);
                string json = XeDisplayTelemetryService.SerializeTelemetry(snap);

                if (LastDisplayTelemetryByMaster.TryGetValue(c.MasterEntityId, out var prev) &&
                    string.Equals(prev.Json, json, StringComparison.Ordinal) &&
                    (now - prev.LastSentTime) < DisplayTelemetryHeartbeatSeconds)
                {
                    continue;
                }

                LastDisplayTelemetryByMaster[c.MasterEntityId] = (json, now);
                SendToTeam(panelTeam, XeNetHeader.DisplayTelemetrySync, new XeNetDisplayTelemetrySync
                {
                    MasterPanelId = c.MasterEntityId,
                    TelemetryJson = json
                });
            }

            if (LastDisplayTelemetryByMaster.Count > ActiveDisplayMasterIdsBuffer.Count)
            {
                PruneMasterIdsBuffer.Clear();
                foreach (var masterId in LastDisplayTelemetryByMaster.Keys)
                {
                    if (!ActiveDisplayMasterIdsBuffer.Contains(masterId))
                    {
                        PruneMasterIdsBuffer.Add(masterId);
                    }
                }
                for (int i = 0; i < PruneMasterIdsBuffer.Count; i++)
                {
                    LastDisplayTelemetryByMaster.Remove(PruneMasterIdsBuffer[i]);
                }
                PruneMasterIdsBuffer.Clear();
            }

            if (HudSubscribers.Count > 0)
            {
                PruneHudClientsBuffer.Clear();
                HudSnapshotCacheBuffer.Clear();
                foreach (var kv in HudSubscribers)
                {
                    Client? client = FindClient(kv.Key);
                    if (client == null || (now - kv.Value.LastSeenTime) > HudSubscriberTtlSeconds)
                    {
                        PruneHudClientsBuffer.Add(kv.Key);
                        continue;
                    }
                    var actor = client.Character;
                    var sub = actor?.Submarine;
                    CharacterTeamType actorTeam = actor != null ? XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(actor) : CharacterTeamType.None;
                    if (sub == null && actor != null && !actor.Removed && Submarine.Loaded != null)
                    {
                        const float MaxEvaTelemetryDistSq = 2400f * 2400f;
                        float bestDistSq = MaxEvaTelemetryDistSq;
                        for (int s = 0; s < Submarine.Loaded.Count; s++)
                        {
                            var cand = Submarine.Loaded[s];
                            if (cand == null || cand.Removed) { continue; }
                            if (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(cand, actorTeam)) { continue; }
                            float dSq = Microsoft.Xna.Framework.Vector2.DistanceSquared(cand.WorldPosition, actor.WorldPosition);
                            if (float.IsFinite(dSq) && dSq <= bestDistSq)
                            {
                                bestDistSq = dSq;
                                sub = cand;
                            }
                        }
                    }
                    bool allowedSub = client != null &&
                                      sub != null &&
                                      actor != null &&
                                      XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, actorTeam);
                    if (!allowedSub)
                    {
                        if (client != null && !string.IsNullOrEmpty(kv.Value.LastJson))
                        {
                            kv.Value.LastJson = string.Empty;
                            kv.Value.LastSentTime = now;
                            gameNetwork.SendToClient(client!, XeNetHeader.DisplayTelemetrySync, new XeNetDisplayTelemetrySync
                            {
                                MasterPanelId = 0,
                                TelemetryJson = string.Empty
                            });
                        }
                        continue;
                    }

                    var subKey = (sub!.ID, kv.Value.WatchedCsv);
                    if (!HudSnapshotCacheBuffer.TryGetValue(subKey, out string? hudJson))
                    {
                        var hudSnap = XeDisplayTelemetryService.BuildSnapshotForSubmarine(sub, kv.Value.Items);
                        hudJson = XeDisplayTelemetryService.SerializeTelemetry(hudSnap);
                        HudSnapshotCacheBuffer[subKey] = hudJson;
                    }

                    if (string.Equals(kv.Value.LastJson, hudJson, StringComparison.Ordinal) &&
                        (now - kv.Value.LastSentTime) < DisplayTelemetryHeartbeatSeconds)
                    {
                        continue;
                    }

                    kv.Value.LastJson = hudJson;
                    kv.Value.LastSentTime = now;
                    gameNetwork.SendToClient(client!, XeNetHeader.DisplayTelemetrySync, new XeNetDisplayTelemetrySync
                    {
                        MasterPanelId = 0,
                        TelemetryJson = hudJson
                    });
                }
                for (int i = 0; i < PruneHudClientsBuffer.Count; i++)
                {
                    HudSubscribers.Remove(PruneHudClientsBuffer[i]);
                }
                PruneHudClientsBuffer.Clear();
            }
        }

        private static void SendFeedback(Client client, ushort entityId, ushort sourceTerminalId, XeCommandResult result)
        {
            SendFeedbackSingle(client, entityId, result);
            if (sourceTerminalId != 0 && sourceTerminalId != entityId)
            {
                SendFeedbackSingle(client, sourceTerminalId, result);
            }
        }

        private static void SendFeedbackSingle(Client client, ushort entityId, XeCommandResult result)
        {
            gameNetwork?.SendToClient(client, XeNetHeader.CommandFeedback, new XeNetCommandFeedback
            {
                EntityId = entityId,
                Success = result.Success,
                Code = result.Code,
                MovedCount = result.MovedCount,
                MessageKey = result.MessageKey ?? string.Empty
            });
        }

        private static void OnTerminalPresetUpdate(XeNetTerminalPresetUpdate data, Client client)
        {
            if (data.TerminalId == 0) { return; }
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.TerminalPresetUpdate, 0.10, out _, requireStoragePerm: true, onRejectResync: () => SendCurrentTerminalPreset(client, data.TerminalId)))
            {
                return;
            }
            if (Entity.FindEntityByID(data.TerminalId) is not Item item ||
                item.Removed ||
                item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is not { } term)
            {
                return;
            }

            term.DefaultOpenFilter = Barotrauma.Items.Components.XeTerminalComponent.NormalizeDefaultOpenFilter(data.DefaultOpenFilter);
            term.PinnedFilterIds = Barotrauma.Items.Components.XeTerminalComponent.NormalizePinnedFilterIds(data.PinnedFilterIds);
            XeCommandBus.NotifyTerminalPresetSynced(item.ID, term.DefaultOpenFilter, term.PinnedFilterIds);
        }

        private static void SendCurrentTerminalPreset(Client client, ushort terminalId)
        {
            if (gameNetwork == null ||
                !CanClientReceiveEntityConfigResync(client, terminalId) ||
                Entity.FindEntityByID(terminalId) is not Item item ||
                item.Removed ||
                item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is not { } term)
            {
                return;
            }
            gameNetwork.SendToClient(client, XeNetHeader.TerminalPresetSync, new XeNetTerminalPresetSync
            {
                TerminalId = item.ID,
                DefaultOpenFilter = term.DefaultOpenFilter ?? string.Empty,
                PinnedFilterIds = term.PinnedFilterIds ?? string.Empty
            });
        }

        private static void OnStoreDeliverToXeIntent(XeNetStoreDeliverToXeIntent data, Client client)
        {
            // no-actor-guard: arms or clears caller SessionId intent; validated during CargoManager.PurchaseItems.
            if (client == null) { return; }
            if (data.StoreIdentifier.IsEmpty)
            {
                XeVanillaIntegrationBridge.ClearDeliverToXeIntent(client.SessionId);
                return;
            }
            if (!IsActiveServerGameplay()) { return; }
            if (!AllowClientRequest(client, RateLimitBucket.StoreDeliverIntent, 0.25)) { return; }
            XeVanillaIntegrationBridge.ArmDeliverToXeIntent(client.SessionId, data.StoreIdentifier);
        }

        private static void SendStoreDeliverToXeResult(Client client, int depositedCount, int overflowCount)
        {
            if (client == null || gameNetwork == null) { return; }
            gameNetwork.SendToClient(client, XeNetHeader.StoreDeliverToXeResult, new XeNetStoreDeliverToXeResult
            {
                DepositedCount = depositedCount,
                OverflowCount = overflowCount
            });
        }

        private static void OnFloorCollectorScanRequest(XeNetFloorCollectorScanRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.FloorCollectorScan, 0.40, out var actor, requireGameNetwork: true))
            {
                return;
            }
            var result = XenoEnergistics.Storage.XeFloorCollectorService.ScanLooseItems(
                data.TerminalId,
                actor,
                (XenoEnergistics.Storage.XeFloorCollectorCategory)data.CategoryMask);
            gameNetwork!.SendToClient(client, XeNetHeader.FloorCollectorScanResult, result);
        }

        private static void OnFloorCollectorCollectRequest(XeNetFloorCollectorCollectRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.FloorCollectorCollect, 3.00, out var actor, requireGameNetwork: true))
            {
                return;
            }
            var cmdRes = XenoEnergistics.Storage.XeFloorCollectorService.ExecuteCollect(
                actor,
                data.TerminalId,
                (XenoEnergistics.Storage.XeFloorCollectorCategory)data.CategoryMask);
            SendFeedback(client, data.TerminalId, sourceTerminalId: 0, cmdRes);
            var scanRes = XenoEnergistics.Storage.XeFloorCollectorService.ScanLooseItems(
                data.TerminalId,
                actor,
                (XenoEnergistics.Storage.XeFloorCollectorCategory)data.CategoryMask);
            gameNetwork!.SendToClient(client, XeNetHeader.FloorCollectorScanResult, scanRes);
        }

        private static void OnDockTransferStatusRequest(XeNetDockTransferStatusRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.DockTransferStatus, 0.40, out var actor, requireGameNetwork: true))
            {
                return;
            }
            var status = XenoEnergistics.Network.XeDockTransferService.InspectDockStatus(data.TerminalId, actor);
            gameNetwork!.SendToClient(client, XeNetHeader.DockTransferStatusResult, status);
        }

        private static void OnControllerConfigSynced(ushort controllerId, XeControllerConfig cfg)
        {
            if (gameNetwork == null || controllerId == 0 || cfg == null) { return; }
            SendToTeam(ResolveEntityTeam(controllerId), XeNetHeader.ControllerConfigSync, new XeNetControllerConfigSync
            {
                ControllerId = controllerId,
                StorageIdTags = cfg.StorageIdTags ?? string.Empty,
                AdminIdTags = cfg.AdminIdTags ?? string.Empty,
                CraftIdTags = cfg.CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(cfg.RestartDelaySeconds, 0f, 30f)
            });
        }

        private static void OnCellProtectStateChangedHandler(
            ushort cellItemId,
            bool disallowSelling,
            int usedTypes,
            int usedBytes,
            int maxTypes,
            int maxBytes,
            int storedItemCount)
        {
            if (gameNetwork == null || cellItemId == 0) { return; }
            var packet = new XeNetCellSellProtectSync
            {
                CellItemId = cellItemId,
                DisallowSelling = disallowSelling,
                UsedTypes = usedTypes,
                UsedBytes = usedBytes,
                MaxTypes = maxTypes,
                MaxBytes = maxBytes,
                StoredItemCount = storedItemCount
            };
            SendToTeam(ResolveEntityTeam(cellItemId), XeNetHeader.CellSellProtectSync, packet);
        }

        private static void OnStoreVirtualStockRequest(XeNetStoreVirtualStockRequest data, Client client)
        {
            if (XeServices.Storage is not XenoEnergistics.Storage.XeStorageService storage) { return; }
            if (!TryBeginCharacterCommand(client, RateLimitBucket.StoreVirtualStock, 0.35, out var actor, requireGameNetwork: true)) { return; }
            CharacterTeamType team = XenoEnergistics.Network.SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(actor);

            var owned = new Dictionary<Identifier, (int NonEmpty, int Total)>();
            storage.AccumulatePlayerSubVirtualOwnedCounts(owned, playerTeam: team, excludeOutposts: true, actor: actor);
            var ownedList = new List<XeNetStoreOwnedEntry>(owned.Count);
            foreach (var kv in owned)
            {
                ownedList.Add(new XeNetStoreOwnedEntry { ItemIdentifier = kv.Key, NonEmpty = kv.Value.NonEmpty, Total = kv.Value.Total });
            }

            var upgradeDict = new Dictionary<Identifier, int>();
            storage.CollectPlayerSubUpgradeEligibleCounts(upgradeDict, playerTeam: team, actor: actor);
            var upgradeList = new List<XeNetItemCountEntry>(upgradeDict.Count);
            foreach (var kv in upgradeDict)
            {
                upgradeList.Add(new XeNetItemCountEntry { ItemIdentifier = kv.Key, Count = kv.Value });
            }

            var sellList = new List<XeNetItemCountEntry>();
            if (data.IncludeSellable)
            {
                var sellDict = new Dictionary<Identifier, int>();
                storage.CollectPlayerSubVirtualSellableCounts(sellDict, playerTeam: team, excludeOutposts: true, actor: actor);
                foreach (var kv in sellDict)
                {
                    sellList.Add(new XeNetItemCountEntry { ItemIdentifier = kv.Key, Count = kv.Value });
                }
            }

            gameNetwork!.SendToClient(client, XeNetHeader.StoreVirtualStockSync, new XeNetStoreVirtualStockSync
            {
                OwnedEntries = XeNetLimits.ClampArray(ownedList.ToArray(), XeNetLimits.MaxTerminalEntries),
                SellableEntries = XeNetLimits.ClampArray(sellList.ToArray(), XeNetLimits.MaxTerminalEntries),
                UpgradeL1Entries = XeNetLimits.ClampArray(upgradeList.ToArray(), XeNetLimits.MaxTerminalEntries)
            });
        }

        private static void OnStatusMonitorSearchRequest(XeNetStatusMonitorSearchRequest data, Client client)
        {
            if (XeServices.Storage is not XenoEnergistics.Storage.XeStorageService storage) { return; }
            if (!TryBeginCharacterCommand(client, RateLimitBucket.StatusMonitorSearch, 0.25, out var actor, requireGameNetwork: true)) { return; }
            var sub = actor.Submarine;
            if (sub == null) { return; }
            if (!XeDebugMode.Enabled &&
                (!XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, actor.TeamID) ||
                 !XePermissionGuard.IsSameTeamForSubmarineAccess(actor, sub)))
            {
                return;
            }

            if (data.CatalogOnly)
            {
                var ids = new HashSet<Identifier>();
                storage.CollectVirtualCellItemIdentifiers(sub, ids, actor);
                var arr = ids.Count > 256 ? ids.Take(256).ToArray() : ids.ToArray();
                gameNetwork!.SendToClient(client, XeNetHeader.StatusMonitorSearchResult, new XeNetStatusMonitorSearchResult
                {
                    ItemIdentifier = Identifier.Empty,
                    DriveEntityIds = Array.Empty<ushort>(),
                    CatalogItemIds = XeNetLimits.ClampArray(arr, XeNetLimits.MaxDirectoryEntries)
                });
            }
            else if (!data.ItemIdentifier.IsEmpty)
            {
                var drives = storage.FindDrivesHoldingItem(sub, data.ItemIdentifier, actor);
                gameNetwork!.SendToClient(client, XeNetHeader.StatusMonitorSearchResult, new XeNetStatusMonitorSearchResult
                {
                    ItemIdentifier = data.ItemIdentifier,
                    DriveEntityIds = XeNetLimits.ClampArray(drives.ToArray(), XeNetLimits.MaxDirectoryEntries),
                    CatalogItemIds = Array.Empty<Identifier>()
                });
            }
        }

        private static void OnDockTransferExecuteRequest(XeNetDockTransferExecuteRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.TerminalId, RateLimitBucket.DockTransferExecute, 1.50, out var actor, requireGameNetwork: true))
            {
                return;
            }
            var cmdRes = XenoEnergistics.Network.XeDockTransferService.ExecuteDockSync(
                actor,
                data.TerminalId,
                (XeDockSyncMode)data.Mode);
            SendFeedback(client, data.TerminalId, sourceTerminalId: 0, cmdRes);
            var status = XenoEnergistics.Network.XeDockTransferService.InspectDockStatus(data.TerminalId, actor);
            gameNetwork!.SendToClient(client, XeNetHeader.DockTransferStatusResult, status);
        }

        private static Client? FindClient(ulong clientKey)
        {
            var clients = GameMain.Server?.ConnectedClients;
            if (clients == null) { return null; }
            foreach (var c in clients)
            {
                if (Authority.GetClientKey(c) == clientKey)
                {
                    return c;
                }
            }
            return null;
        }
    }
}
#endif
