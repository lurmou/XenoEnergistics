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
    public static partial class ServerMessenger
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
            StatusMonitorSearch,
            ApiExtractItem,
            DeconReturnOutput,
            FabReturnInput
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
            network.RegisterHandler<XeNetHeader, XeNetApiExtractItemRequest>(XeNetHeader.ApiExtractItemRequest, OnApiExtractItemRequest);
            network.RegisterHandler<XeNetHeader, XeNetDeconReturnOutputRequest>(XeNetHeader.DeconReturnOutputRequest, OnDeconReturnOutputRequest);
            network.RegisterHandler<XeNetHeader, XeNetFabReturnInputRequest>(XeNetHeader.FabReturnInputRequest, OnFabReturnInputRequest);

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
            XenoEnergistics.Power.XePowerTelemetrySync.OnPowerTelemetrySynced += OnPowerTelemetrySyncedHandler;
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
            XenoEnergistics.Power.XePowerTelemetrySync.OnPowerTelemetrySynced -= OnPowerTelemetrySyncedHandler;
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
            XeRuntime.EnsureRoundStartInitialized();
            XeServices.Network?.FlushTopologyIfDirty();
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
                            RestartDelaySeconds = Math.Clamp(host.RestartDelaySeconds, 0f, 30f),
                            AutoReturnDeconOutput = host.AutoReturnDeconOutput,
                            PowerGridAnchorId = host.PowerGridAnchorId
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

                if (item.GetComponent<XeDriveComponent>() is { } driveComp)
                {
                    var dCfg = driveComp.GetConfig();
                    if (dCfg.Priority != 0 || dCfg.AccessMode != XeAccessMode.ReadWrite || !string.IsNullOrEmpty(dCfg.AllowTags) || !string.IsNullOrEmpty(dCfg.DenyTags))
                    {
                        gameNetwork.SendToClient(client, XeNetHeader.DriveConfigSync, new XeNetDriveConfigSync
                        {
                            DriveId = item.ID, Priority = Math.Clamp(dCfg.Priority, -999, 999), AccessMode = dCfg.AccessMode,
                            AllowTags = dCfg.AllowTags ?? string.Empty, DenyTags = dCfg.DenyTags ?? string.Empty
                        });
                    }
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
                    var pPool = XenoEnergistics.Power.XeEnergyPoolService.GetSnapshot(sub.ID);
                    var pCtrl = XenoEnergistics.Power.XeEnergyPoolService.ResolvePrimaryController(sub.ID);
                    if (pCtrl != null || pPool.CapacityWMin > 0.01f || enrolled.Count > 0)
                    {
                        gameNetwork.SendToClient(client, XeNetHeader.PowerTelemetrySync, XenoEnergistics.Power.XePowerTelemetrySync.BuildAuthoritativePacket(sub.ID, 0f));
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
    }
}
#endif
