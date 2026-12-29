#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Plugins;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.UI;

namespace XenoEnergistics.Net
{
    /// <summary>
    /// Client-side IGameNetwork transport: sends terminal/bus/linker actions to the server
    /// and dispatches incoming S2C snapshots, deltas, link updates, and feedback.
    /// </summary>
    public static class ClientMessenger
    {
        public readonly struct CachedBusState
        {
            public readonly XeBusConfig Config;
            public readonly ushort[] LinkedContainerIds;
            public readonly int Version;

            public CachedBusState(XeBusConfig config, ushort[] linkedContainerIds, int version)
            {
                Config = config;
                LinkedContainerIds = linkedContainerIds;
                Version = version;
            }
        }

        private static readonly Dictionary<ushort, CachedBusState> BusCache = new Dictionary<ushort, CachedBusState>();
        private static readonly Dictionary<ushort, XeNetGridHeader> GridHeaderCache = new Dictionary<ushort, XeNetGridHeader>();
        private static readonly Dictionary<ushort, XeControllerConfig> ControllerConfigCache = new Dictionary<ushort, XeControllerConfig>();
        private static readonly Dictionary<ushort, (string DefaultOpenFilter, string PinnedFilterIds)> TerminalPresetCache = new Dictionary<ushort, (string, string)>();
        private static readonly Dictionary<ushort, int> DisplayConfigVersions = new Dictionary<ushort, int>();
        private static readonly Dictionary<ushort, ulong> LastAutomationHashByTerminal = new Dictionary<ushort, ulong>();
        private static readonly PendingEntityBuffer<XeNetPackedFixtureSync> PendingPackedFixtureSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetVanillaLinkSync> PendingVanillaLinkSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetCellSellProtectSync> PendingCellSellProtectSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetDriveConfigSync> PendingDriveConfigSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetWirelessBridgeConfigSync> PendingWirelessBridgeConfigSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetAssemblerStateSync> PendingAssemblerStateSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetDisplayConfigSync> PendingDisplayConfigSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetPowerHubModeSync> PendingPowerHubModeSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetVanillaDisplayVisualSync> PendingVanillaDisplayVisualSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetControllerConfigSync> PendingControllerConfigSyncs = new(maxEntries: 128, ttlSeconds: 15.0);
        private static readonly PendingEntityBuffer<XeNetTerminalPresetSync> PendingTerminalPresetSyncs = new(maxEntries: 128, ttlSeconds: 15.0);

        public static int ProjectionVersion { get; private set; }
        public static bool ProtocolMismatchDetected { get; private set; }

        private static IGameNetwork? gameNetwork;
        private static ISimpleHookService? hookService;
        private static PluginOnPostUpdateDelegate? postUpdateHook;
        private static uint lastServerRoundEpoch;
        private static bool initialized;

        private static bool ShouldDropIncomingPacket() =>
            XeSessionLifecycle.IsUnloadingOrRoundEnding;

        public static event Action<ushort, XeBusConfig, ushort[]>? OnBusConfigSynced;
        public static event Action<XeNetGridHeader>? OnGridStatusSynced;
        public static event Action<ushort, XeControllerConfig>? OnControllerConfigSynced;

        public static void Initialize()
        {
            Initialize(PluginServiceProvider.GetService<IGameNetwork>());
        }

        public static void Initialize(IGameNetwork network)
        {
            if (initialized)
            {
                return;
            }

            gameNetwork = network ?? throw new ArgumentNullException(nameof(network));
            initialized = true;

            gameNetwork.RegisterHandler<XeNetHeader, XeNetTerminalSnapshot>(XeNetHeader.TerminalSnapshot, OnTerminalSnapshot);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetTerminalDelta>(XeNetHeader.TerminalDelta, OnTerminalDelta);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetCommandFeedback>(XeNetHeader.CommandFeedback, OnCommandFeedback);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetBusConfigSync>(XeNetHeader.BusConfigSync, OnBusConfigSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeLinkDeltaPacket>(XeNetHeader.LinkDelta, OnLinkDelta);
            gameNetwork.RegisterHandler<XeNetHeader, XeLinkFullSyncPacket>(XeNetHeader.LinkFullSync, OnLinkFullSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetGridStatusSync>(XeNetHeader.GridStatusSync, OnGridStatusSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetGridDirectorySync>(XeNetHeader.GridDirectorySync, OnGridDirectorySync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetLocateResult>(XeNetHeader.LocateResult, OnLocateResult);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetAutomationStateSync>(XeNetHeader.AutomationStateSync, OnAutomationStateSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetWirelessBridgeConfigSync>(XeNetHeader.WirelessBridgeConfigSync, OnWirelessBridgeConfigSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetAssemblerStateSync>(XeNetHeader.AssemblerStateSync, OnAssemblerStateSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetDisplayConfigSync>(XeNetHeader.DisplayConfigSync, OnDisplayConfigSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetDisplayTelemetrySync>(XeNetHeader.DisplayTelemetrySync, OnDisplayTelemetrySync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetVanillaDisplayBindSync>(XeNetHeader.VanillaDisplayBindSync, OnVanillaDisplayBindSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetDisplayDirectorySync>(XeNetHeader.DisplayDirectorySync, OnDisplayDirectorySync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetPowerHubModeSync>(XeNetHeader.PowerHubModeSync, OnPowerHubModeSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetWirelessPowerStateSync>(XeNetHeader.WirelessPowerStateSync, OnWirelessPowerStateSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetPowerTelemetrySync>(XeNetHeader.PowerTelemetrySync, OnPowerTelemetrySync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetPackedFixtureSync>(XeNetHeader.PackedFixtureSync, OnPackedFixtureSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetTerminalPresetSync>(XeNetHeader.TerminalPresetSync, OnTerminalPresetSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetStoreDeliverToXeResult>(XeNetHeader.StoreDeliverToXeResult, OnStoreDeliverToXeResult);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetFloorCollectorScanResult>(XeNetHeader.FloorCollectorScanResult, OnFloorCollectorScanResult);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetDockTransferStatus>(XeNetHeader.DockTransferStatusResult, OnDockTransferStatusResult);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetControllerConfigSync>(XeNetHeader.ControllerConfigSync, OnControllerConfigSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetCellSellProtectSync>(XeNetHeader.CellSellProtectSync, OnCellSellProtectSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetStoreVirtualStockSync>(XeNetHeader.StoreVirtualStockSync, OnStoreVirtualStockSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetVanillaDisplayVisualSync>(XeNetHeader.VanillaDisplayVisualSync, OnVanillaDisplayVisualSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetStatusMonitorSearchResult>(XeNetHeader.StatusMonitorSearchResult, OnStatusMonitorSearchResult);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetProtocolVersionSync>(XeNetHeader.ProtocolVersionSync, OnProtocolVersionSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetDriveConfigSync>(XeNetHeader.DriveConfigSync, OnDriveConfigSync);
            gameNetwork.RegisterHandler<XeNetHeader, XeNetVanillaLinkSync>(XeNetHeader.VanillaLinkSync, OnVanillaLinkSync);

            XeCommandBus.ClientSendTerminalInterest = SendTerminalInterest;
            XeCommandBus.ClientSendTerminalAction = SendTerminalAction;
            XeCommandBus.ClientSendBusConfigUpdate = SendBusConfigUpdate;
            XeCommandBus.ClientSendBusAutoZone = SendBusAutoZone;
            XeCommandBus.ClientSendBusRebalance = SendBusRebalance;
            XeCommandBus.ClientSendLinkAction = SendLinkAction;
            XeCommandBus.ClientSendGridDirectoryRequest = SendGridDirectoryRequest;
            XeCommandBus.ClientSendLocateItem = SendLocateItem;
            XeCommandBus.ClientSendDriveConfigUpdate = SendDriveConfigUpdate;
            XeCommandBus.ClientSendControllerConfigUpdate = SendControllerConfigUpdate;
            XeCommandBus.ClientSendWirelessBridgeConfigUpdate = SendWirelessBridgeConfigUpdate;
            XeCommandBus.ClientSendAutomationStateRequest = SendAutomationStateRequest;
            XeCommandBus.ClientSendCraftOrder = SendCraftOrder;
            XeCommandBus.ClientSendDeconstructOrder = SendDeconstructOrder;
            XeCommandBus.ClientSendCancelJob = SendCancelJob;
            XeCommandBus.ClientSendAutoRuleUpdate = SendAutoRuleUpdate;
            XeCommandBus.ClientSendFabricatorPull = SendFabricatorPull;
            XeCommandBus.ClientSendDeconReturnOutput = SendDeconReturnOutput;
            XeCommandBus.ClientSendFabReturnInput = SendFabReturnInput;
            XeCommandBus.ClientSendDisplayConfigUpdate = SendDisplayConfigUpdate;
            XeCommandBus.ClientSendDisplaySwitchToggle = SendDisplaySwitchToggle;
            XeCommandBus.ClientSendVanillaDisplayBindUpdate = SendVanillaDisplayBindUpdate;
            XeCommandBus.ClientSendDisplayDirectoryRequest = SendDisplayDirectoryRequest;
            XeCommandBus.ClientSendPowerHubModeUpdate = SendPowerHubModeUpdate;
            XeCommandBus.ClientSendWirelessPowerEnrollUpdate = SendWirelessPowerEnrollUpdate;
            XeCommandBus.ClientSendPackFixture = SendPackFixture;
            XeCommandBus.ClientSendDeployFixture = SendDeployFixture;
            XeCommandBus.ClientSendStoreVirtualStockRequest = SendStoreVirtualStockRequest;
            XeCommandBus.ClientSendStatusMonitorSearchRequest = SendStatusMonitorSearchRequest;
            XeCommandBus.ClientSendApiExtractRequest = SendApiExtractRequest;
            XeCommandBus.ClientSendHudTelemetrySubscribe = SendHudTelemetrySubscribe;
            XeCommandBus.ClientSendTerminalPresetUpdate = SendTerminalPresetUpdate;
            XeCommandBus.ClientSendStoreDeliverToXeIntent = SendStoreDeliverToXeIntent;
            XeCommandBus.ClientSendFloorCollectorScanRequest = SendFloorCollectorScanRequest;
            XeCommandBus.ClientSendFloorCollectorCollectRequest = SendFloorCollectorCollectRequest;
            XeCommandBus.ClientSendDockTransferStatusRequest = SendDockTransferStatusRequest;
            XeCommandBus.ClientSendDockTransferExecuteRequest = SendDockTransferExecuteRequest;
            XenoEnergistics.UI.XeFloorCollectorOverlay.RegisterToolbarButton();
            XenoEnergistics.UI.XeDockTransferOverlay.RegisterToolbarButton();

            try
            {
                hookService = PluginServiceProvider.GetService<ISimpleHookService>();
                postUpdateHook = OnClientPostUpdate;
                hookService.RegisterHook(postUpdateHook);
            }
            catch (Exception ex)
            {
                XeLog.Error($"ClientMessenger failed to register post-update hook: {ex.Message}");
                hookService = null;
                postUpdateHook = null;
            }
        }

        public static void Dispose()
        {
            if (hookService != null && postUpdateHook != null)
            {
                hookService.DeregisterHook(postUpdateHook);
            }
            postUpdateHook = null;
            hookService = null;

            XeCommandBus.ClearTransports();
            ClearCaches();
            lastServerRoundEpoch = 0;
            XenoEnergistics.UI.XeRuleIconHelper.DisposeCachedSprites();
            XenoEnergistics.UI.XeUiKit.XeUiToolbarRegistry.Clear();
            OnBusConfigSynced = null;
            OnGridStatusSynced = null;
            OnControllerConfigSynced = null;
            gameNetwork = null;
            initialized = false;
        }

        private static void OnClientPostUpdate(float deltaTime)
        {
            if (!XeRuntime.IsActiveGameplayContext()) { return; }
            double now = Timing.TotalTime;
            if (PendingPackedFixtureSyncs.Count > 0)
            {
                PendingPackedFixtureSyncs.FlushReady(now, static (id, pkt) =>
                {
                    if (Entity.FindEntityByID(id) is Item item && !item.Removed &&
                        item.GetComponent<Barotrauma.Items.Components.XePackedFixtureComponent>() is { } pf)
                    {
                        pf.ApplySyncedState(pkt);
                        return true;
                    }
                    return false;
                });
            }
            if (PendingVanillaLinkSyncs.Count > 0)
            {
                PendingVanillaLinkSyncs.FlushReady(
                    now,
                    static (id, pkt) => TryApplyVanillaLinkSyncIfReady(id, pkt),
                    static (id, pkt) =>
                    {
                        if (Entity.FindEntityByID(id) is Item item && !item.Removed)
                        {
                            XeFixtureRelocatorService.ApplySyncedVanillaLinks(
                                item,
                                pkt.PartnerIds,
                                pkt.DirectionMasks,
                                pkt.DisplaySideBySide,
                                pkt.OverrideName,
                                pkt.Description);
                        }
                    });
            }
            if (PendingCellSellProtectSyncs.Count > 0) { PendingCellSellProtectSyncs.FlushReady(now, static (_, pkt) => TryApplyCellSellProtectSync(pkt)); }
            if (PendingDriveConfigSyncs.Count > 0) { PendingDriveConfigSyncs.FlushReady(now, static (_, pkt) => TryApplyDriveConfigSync(pkt)); }
            if (PendingWirelessBridgeConfigSyncs.Count > 0) { PendingWirelessBridgeConfigSyncs.FlushReady(now, static (_, pkt) => TryApplyWirelessBridgeConfigSync(pkt)); }
            if (PendingAssemblerStateSyncs.Count > 0) { PendingAssemblerStateSyncs.FlushReady(now, static (_, pkt) => TryApplyAssemblerStateSync(pkt)); }
            if (PendingDisplayConfigSyncs.Count > 0) { PendingDisplayConfigSyncs.FlushReady(now, static (_, pkt) => TryApplyDisplayConfigSync(pkt)); }
            if (PendingPowerHubModeSyncs.Count > 0) { PendingPowerHubModeSyncs.FlushReady(now, static (_, pkt) => TryApplyPowerHubModeSync(pkt)); }
            if (PendingVanillaDisplayVisualSyncs.Count > 0) { PendingVanillaDisplayVisualSyncs.FlushReady(now, static (_, pkt) => TryApplyVanillaDisplayVisualSync(pkt)); }
            if (PendingControllerConfigSyncs.Count > 0) { PendingControllerConfigSyncs.FlushReady(now, static (_, pkt) => TryApplyControllerConfigSync(pkt)); }
            if (PendingTerminalPresetSyncs.Count > 0) { PendingTerminalPresetSyncs.FlushReady(now, static (_, pkt) => TryApplyTerminalPresetSync(pkt)); }
            ushort activeId = TerminalViewModel.CurrentActiveTerminalId;
            if (activeId == 0)
            {
                return;
            }

            var controlled = Character.Controlled;
            if (controlled?.SelectedItem?.ID == activeId || controlled?.SelectedSecondaryItem?.ID == activeId)
            {
                return;
            }

            if (XeWirelessHotkeyController.IsHotkeyPinned(activeId))
            {
                return;
            }

            if (controlled != null &&
                Entity.FindEntityByID(activeId) is Item activeItem &&
                !activeItem.Removed &&
                activeItem.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>()?.IsWireless == true &&
                controlled.HasEquippedItem(activeItem) &&
                controlled.SelectedItem == null)
            {
                return;
            }

            LastAutomationHashByTerminal.Remove(activeId);
            XeCommandBus.SetTerminalViewing(activeId, false);
            if (TerminalViewModel.TryGetSession(activeId, out var activeVm))
            {
                activeVm.ClearActiveTerminal(activeId);
            }
        }

        public static void ClearCaches(bool preserveLiveUiSessions = false)
        {
            BusCache.Clear();
            GridHeaderCache.Clear();
            ControllerConfigCache.Clear();
            TerminalPresetCache.Clear();
            DisplayConfigVersions.Clear();
            LastAutomationHashByTerminal.Clear();
            PendingPackedFixtureSyncs.Clear();
            PendingVanillaLinkSyncs.Clear();
            PendingCellSellProtectSyncs.Clear();
            PendingDriveConfigSyncs.Clear();
            PendingWirelessBridgeConfigSyncs.Clear();
            PendingAssemblerStateSyncs.Clear();
            PendingDisplayConfigSyncs.Clear();
            PendingPowerHubModeSyncs.Clear();
            PendingVanillaDisplayVisualSyncs.Clear();
            PendingControllerConfigSyncs.Clear();
            PendingTerminalPresetSyncs.Clear();
            ProjectionVersion++;
            ProtocolMismatchDetected = false;
            XenoEnergistics.Power.XePowerTelemetrySync.Reset();
            TerminalViewModel.ResetAllSessions(clearSessionMap: !preserveLiveUiSessions);
            if (!preserveLiveUiSessions)
            {
                XeDragDropBridge.Clear();
                XeCabinetLocatorOverlay.Clear();
                XeDisplayWorldRenderer.ClearCaches();
                XenoEnergistics.Rendering.XeDisplayChrome.Reset();
                XenoEnergistics.UI.XeRuleIconHelper.ResetCache();
                XenoEnergistics.UI.XeStorageGridView.ResetStaticCache();
                XenoEnergistics.UI.XeNetworkManagerTab.ResetStaticCache();
                XenoEnergistics.UI.XeCraftingTab.ResetStaticCache();
                XenoEnergistics.UI.XeFloorCollectorOverlay.Reset();
                XenoEnergistics.UI.XeDockTransferOverlay.Reset();
                XenoEnergistics.UI.XeToastOverlay.Reset();
                XenoEnergistics.UI.XeFabricatorBridge.Reset();
                XenoEnergistics.UI.XeDeconstructorBridge.Reset();
                XenoEnergistics.UI.XeWirelessHotkeyController.Reset();
                XenoEnergistics.UI.XeVanillaDisplayUiBuilder.ClosePopup();
                XenoEnergistics.UI.XeCabinetQuickRuleOverlay.Reset();
                XenoEnergistics.UI.XeStatusMonitorBridge.Reset();
                XenoEnergistics.HudOverlay.XeHudOverlayController.ResetRound();
            }
        }

        public static int GetDisplayConfigVersion(ushort panelId)
        {
            return DisplayConfigVersions.TryGetValue(panelId, out int ver) ? ver : 0;
        }

        public static bool IsCachedBus(ushort busId)
        {
            return busId != 0 && BusCache.ContainsKey(busId);
        }

        public static bool TryGetCachedBusConfig(ushort busId, out CachedBusState state)
        {
            return BusCache.TryGetValue(busId, out state);
        }

        public static bool TryGetCachedGridHeader(ushort gridId, out XeNetGridHeader header)
        {
            return GridHeaderCache.TryGetValue(gridId, out header);
        }

        public static bool TryGetCachedControllerConfig(ushort controllerId, out XeControllerConfig config)
        {
            return ControllerConfigCache.TryGetValue(controllerId, out config!);
        }

        public static bool TryGetCachedTerminalPreset(ushort terminalId, out string defaultOpenFilter, out string pinnedFilterIds)
        {
            if (TerminalPresetCache.TryGetValue(terminalId, out var cached))
            {
                defaultOpenFilter = cached.DefaultOpenFilter;
                pinnedFilterIds = cached.PinnedFilterIds;
                return true;
            }
            defaultOpenFilter = string.Empty;
            pinnedFilterIds = string.Empty;
            return false;
        }

        public static bool HasAnyCachedOnlineGrid()
        {
            foreach (var header in GridHeaderCache.Values)
            {
                if (header.Status == XeNetworkStatus.Online)
                {
                    return true;
                }
            }
            return false;
        }

        private static void SendTerminalInterest(ushort terminalId, bool isViewing)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.TerminalInterest, new XeNetTerminalInterest
            {
                TerminalId = terminalId,
                IsViewing = isViewing
            });
        }

        private static void SendTerminalAction(XeNetTerminalAction action)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            action.ItemIds = XeNetLimits.ClampArray(action.ItemIds, XeNetLimits.MaxTerminalActionItemIds);
            gameNetwork?.Send(XeNetHeader.TerminalAction, action);
        }

        private static void SendBusConfigUpdate(XeNetBusConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.BusConfigUpdate, update);
        }

        private static void SendBusAutoZone(ushort busId, ushort sourceTerminalId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.BusAutoZone, new XeNetBusAutoZone
            {
                BusId = busId,
                SourceTerminalId = sourceTerminalId
            });
        }

        private static void SendBusRebalance(ushort busId, ushort sourceTerminalId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.BusRebalance, new XeNetBusRebalance
            {
                BusId = busId,
                SourceTerminalId = sourceTerminalId
            });
        }

        private static void SendLinkAction(ushort busId, ushort containerItemId, bool isLink, ushort sourceTerminalId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.LinkAction, new XeNetLinkAction
            {
                BusId = busId,
                ContainerItemId = containerItemId,
                IsLink = isLink,
                SourceTerminalId = sourceTerminalId
            });
        }

        private static void SendGridDirectoryRequest(ushort terminalId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.GridDirectoryRequest, new XeNetGridDirectoryRequest
            {
                TerminalId = terminalId
            });
        }

        private static void SendLocateItem(ushort terminalId, XeItemKey key)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.LocateItemRequest, new XeNetLocateItemRequest
            {
                TerminalId = terminalId,
                ItemIdentifier = key.Identifier,
                Quality = key.Quality,
                VariantKey = key.NormalizedVariantKey
            });
        }

        private static void SendDriveConfigUpdate(XeNetDriveConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.DriveConfigUpdate, update);
        }

        private static void SendControllerConfigUpdate(XeNetControllerConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.ControllerConfigUpdate, update);
        }

        private static void SendWirelessBridgeConfigUpdate(XeNetWirelessBridgeConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.WirelessBridgeConfigUpdate, update);
        }

        private static void SendAutomationStateRequest(ushort terminalId, bool forceFull)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            ulong knownHash = forceFull
                ? 0UL
                : (LastAutomationHashByTerminal.TryGetValue(terminalId, out var h) ? h : 0UL);
            gameNetwork?.Send(XeNetHeader.AutomationStateRequest, new XeNetAutomationStateRequest
            {
                TerminalId = terminalId,
                KnownStateHash = knownHash
            });
        }

        private static void SendCraftOrder(XeNetCraftOrderRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.CraftOrderRequest, req);
        }

        private static void SendDeconstructOrder(XeNetDeconstructOrderRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.DeconstructOrderRequest, req);
        }

        private static void SendCancelJob(ushort terminalId, int jobId, XeCancelJobAction action)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.CancelJobRequest, new XeNetCancelJobRequest
            {
                TerminalId = terminalId,
                JobId = jobId,
                Action = action
            });
        }

        private static void SendAutoRuleUpdate(XeNetAutoRuleUpdateRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.AutoRuleUpdateRequest, req);
        }

        private static void SendFabricatorPull(XeNetFabricatorPullRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.FabricatorPullRequest, req);
        }

        private static void SendDisplayConfigUpdate(XeNetDisplayConfigUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.DisplayConfigUpdate, update);
        }

        private static void SendDisplaySwitchToggle(XeNetDisplaySwitchToggle toggle)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.DisplaySwitchToggle, toggle);
        }

        private static void SendVanillaDisplayBindUpdate(XeNetVanillaDisplayBindUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.VanillaDisplayBindUpdate, update);
        }

        private static void SendDisplayDirectoryRequest(XeNetDisplayDirectoryRequest req)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.DisplayDirectoryRequest, req);
        }

        private static void SendPowerHubModeUpdate(XeNetPowerHubModeUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.PowerHubModeUpdate, update);
        }

        private static void SendWirelessPowerEnrollUpdate(XeNetWirelessPowerEnrollUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.WirelessPowerEnrollUpdate, update);
        }

        private static void SendPackFixture(XeNetPackFixtureRequest req)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.PackFixtureRequest, req);
        }

        private static void SendDeployFixture(XeNetDeployFixtureRequest req)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.DeployFixtureRequest, req);
        }

        private static void SendHudTelemetrySubscribe(XeNetHudTelemetrySubscribe sub)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.HudTelemetrySubscribe, sub);
        }

        private static void OnTerminalSnapshot(XeNetTerminalSnapshot packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            GridHeaderCache[packet.Header.GridId] = packet.Header;
            ProjectionVersion++;
            TerminalViewModel.GetOrCreate(packet.TerminalId).ApplySnapshot(packet);
        }

        private static void OnTerminalDelta(XeNetTerminalDelta packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            GridHeaderCache[packet.Header.GridId] = packet.Header;
            ProjectionVersion++;
            TerminalViewModel.GetOrCreate(packet.TerminalId).ApplyDelta(packet);
        }

        private static void OnCommandFeedback(XeNetCommandFeedback packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            var result = new XeCommandResult(packet.Success, packet.Code, packet.MovedCount, packet.MessageKey);
            XeCommandBus.NotifyFeedback(packet.EntityId, result);
            TerminalViewModel.SetFeedbackForTerminal(packet.EntityId, result);
        }

        private static void OnBusConfigSync(XeNetBusConfigSync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            var config = packet.Rule.ToConfig();
            var linked = packet.LinkedContainerIds ?? Array.Empty<ushort>();
            int nextVersion = BusCache.TryGetValue(packet.BusId, out var existing) ? existing.Version + 1 : 1;
            BusCache[packet.BusId] = new CachedBusState(config, linked, nextVersion);
            ProjectionVersion++;
            if (XeServices.Network != null &&
                XeServices.Network.TryGetPrimaryHostForContainer(packet.BusId, out ushort hostId) &&
                Entity.FindEntityByID(hostId) is Item hostItem && !hostItem.Removed &&
                hostItem.GetComponent<Barotrauma.Items.Components.XeControllerComponent>() is { } hostCtrl)
            {
                hostCtrl.SetCabinetConfig(packet.BusId, config);
            }
            OnBusConfigSynced?.Invoke(packet.BusId, config, linked);
        }

        private static void OnLinkDelta(XeLinkDeltaPacket packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            XeServices.Network?.ApplyRemoteLinkDelta(packet.BusId, packet.ContainerItemId, packet.IsLinked);
            if (!packet.IsLinked && (XeServices.Network?.IsContainerManaged(packet.ContainerItemId) != true))
            {
                if (BusCache.Remove(packet.ContainerItemId))
                {
                    ProjectionVersion++;
                }
            }
        }

        private static void OnLinkFullSync(XeLinkFullSyncPacket packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            var entries = packet.ActiveLinks ?? Array.Empty<XeNetLinkEntry>();
            var pairs = new List<(ushort BusId, ushort ContainerItemId)>(entries.Length);
            var activeContainers = new HashSet<ushort>();
            for (int i = 0; i < entries.Length; i++)
            {
                pairs.Add((entries[i].BusId, entries[i].ContainerItemId));
                activeContainers.Add(entries[i].ContainerItemId);
            }
            XeServices.Network?.ApplyRemoteFullLinkSync(pairs);
            if (activeContainers.Count == 0)
            {
                if (BusCache.Count > 0)
                {
                    BusCache.Clear();
                    ProjectionVersion++;
                }
            }
            else if (BusCache.Count > 0)
            {
                var toRemove = new List<ushort>();
                foreach (var busId in BusCache.Keys)
                {
                    if (!activeContainers.Contains(busId)) { toRemove.Add(busId); }
                }
                if (toRemove.Count > 0)
                {
                    for (int i = 0; i < toRemove.Count; i++) { BusCache.Remove(toRemove[i]); }
                    ProjectionVersion++;
                }
            }
        }

        private static void OnGridStatusSync(XeNetGridStatusSync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            GridHeaderCache[packet.Header.GridId] = packet.Header;
            ProjectionVersion++;
            TerminalViewModel.ApplyGridStatusToMatchingSessions(packet.Header);
            OnGridStatusSynced?.Invoke(packet.Header);
        }

        private static void OnGridDirectorySync(XeNetGridDirectorySync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            if (packet.Buses != null)
            {
                for (int i = 0; i < packet.Buses.Length; i++)
                {
                    var b = packet.Buses[i];
                    var cfg = b.Rule.ToConfig();
                    var linked = b.LinkedContainerIds ?? Array.Empty<ushort>();
                    int nextVersion = BusCache.TryGetValue(b.BusId, out var existing) ? existing.Version + 1 : 1;
                    BusCache[b.BusId] = new CachedBusState(cfg, linked, nextVersion);
                }
            }

            ProjectionVersion++;
            XeCommandBus.NotifyGridDirectory(packet);
        }

        private static void OnLocateResult(XeNetLocateResult packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            XeCommandBus.NotifyLocateResult(packet);
        }

        private static void OnAutomationStateSync(XeNetAutomationStateSync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            if (packet.TerminalId != 0 && packet.StateHash != 0)
            {
                LastAutomationHashByTerminal[packet.TerminalId] = packet.StateHash;
            }
            XeCommandBus.NotifyAutomationState(packet);
        }

        private static bool TryApplyWirelessBridgeConfigSync(XeNetWirelessBridgeConfigSync packet)
        {
            if (Entity.FindEntityByID(packet.BridgeId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeControllerComponent>() is { } host)
            {
                host.BridgeChannel = packet.Channel;
                return true;
            }
            return false;
        }

        private static void OnWirelessBridgeConfigSync(XeNetWirelessBridgeConfigSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.BridgeId == 0) { return; }
            if (!TryApplyWirelessBridgeConfigSync(packet))
            {
                PendingWirelessBridgeConfigSyncs.Store(packet.BridgeId, packet, Timing.TotalTime);
            }
        }

        private static bool TryApplyAssemblerStateSync(XeNetAssemblerStateSync packet)
        {
            if (Entity.FindEntityByID(packet.EntityId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeAutoAssemblerComponent>() is { } assembler)
            {
                assembler.SetClientActive(packet.IsActive);
                return true;
            }
            return false;
        }

        private static void OnAssemblerStateSync(XeNetAssemblerStateSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.EntityId == 0) { return; }
            if (!TryApplyAssemblerStateSync(packet))
            {
                PendingAssemblerStateSyncs.Store(packet.EntityId, packet, Timing.TotalTime);
            }
        }

        private static bool TryApplyDisplayConfigSync(XeNetDisplayConfigSync packet)
        {
            if (Entity.FindEntityByID(packet.PanelId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeDisplayPanelComponent>() is { } panel)
            {
                var cfg = XeDisplayConfigCodec.Deserialize(packet.ConfigJson);
                panel.ApplyConfig(cfg);
                return true;
            }
            return false;
        }

        private static void OnDisplayConfigSync(XeNetDisplayConfigSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.PanelId == 0) { return; }
            DisplayConfigVersions[packet.PanelId] = DisplayConfigVersions.TryGetValue(packet.PanelId, out int ver) ? ver + 1 : 1;
            ProjectionVersion++;
            if (!TryApplyDisplayConfigSync(packet))
            {
                PendingDisplayConfigSyncs.Store(packet.PanelId, packet, Timing.TotalTime);
            }
        }

        private static void OnDisplayTelemetrySync(XeNetDisplayTelemetrySync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            if (string.IsNullOrEmpty(packet.TelemetryJson))
            {
                if (packet.MasterPanelId == 0)
                {
                    XeDisplayTelemetryService.ClearClientHudTelemetry();
                }
                return;
            }
            var snap = XeDisplayTelemetryService.DeserializeTelemetry(packet.TelemetryJson);
            if (snap != null)
            {
                snap.MasterPanelId = packet.MasterPanelId;
                XeDisplayTelemetryService.ApplyClientTelemetry(snap);
            }
        }

        private static void OnVanillaDisplayBindSync(XeNetVanillaDisplayBindSync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            var binding = packet.Bound ? XeVanillaDisplayCodec.DeserializeBinding(packet.BindingJson) : null;
            XeVanillaDisplayService.ApplySyncedBinding(packet.DisplayItemId, packet.Bound, binding);
            ProjectionVersion++;
        }

        private static void OnDisplayDirectorySync(XeNetDisplayDirectorySync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            if (packet.DirectoryJson != null && packet.DirectoryJson.Length > 64 * 1024)
            {
                XeCommandBus.NotifyDisplayDirectory(packet.RequestEntityId, new List<XeDisplayDirectoryEntry>());
                return;
            }
            var entries = new List<XeDisplayDirectoryEntry>();
            if (!string.IsNullOrWhiteSpace(packet.DirectoryJson))
            {
                try
                {
                    var parsed = System.Text.Json.JsonSerializer.Deserialize<List<XeDisplayDirectoryEntry>>(
                        packet.DirectoryJson,
                        XePersistentJson.DefaultOptions);
                    if (parsed != null) { entries = parsed; }
                }
                catch
                {
                    entries = new List<XeDisplayDirectoryEntry>();
                }
            }
            XeCommandBus.NotifyDisplayDirectory(packet.RequestEntityId, entries);
        }

        private static bool TryApplyPowerHubModeSync(XeNetPowerHubModeSync packet)
        {
            if (Entity.FindEntityByID(packet.HubId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeControllerComponent>() is { } hub &&
                Enum.IsDefined(typeof(XenoEnergistics.Power.XePowerHubMode), packet.Mode))
            {
                hub.HubMode = (XenoEnergistics.Power.XePowerHubMode)packet.Mode;
                if (packet.ReserveRatio >= 0f)
                {
                    hub.ReserveRatio = Math.Clamp(packet.ReserveRatio, 0f, 0.80f);
                }
                if (packet.ChargeRateLimitRatio >= 0f)
                {
                    hub.ChargeRateLimitRatio = Math.Clamp(packet.ChargeRateLimitRatio, 0.0f, 1.0f);
                }

                if (item.Submarine != null)
                {
                    var allHubs = XenoEnergistics.Network.XeNodeRegistry.GetControllers();
                    for (int i = 0; i < allHubs.Count; i++)
                    {
                        var other = allHubs[i];
                        if (other != null && !other.Removed && other.ID != item.ID && other.Submarine == item.Submarine &&
                            other.GetComponent<Barotrauma.Items.Components.XeControllerComponent>() is { } otherHub)
                        {
                            otherHub.HubMode = hub.HubMode;
                            otherHub.ReserveRatio = hub.ReserveRatio;
                            otherHub.ChargeRateLimitRatio = hub.ChargeRateLimitRatio;
                        }
                    }
                }
                return true;
            }
            return false;
        }

        private static void OnPowerHubModeSync(XeNetPowerHubModeSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.HubId == 0) { return; }
            ProjectionVersion++;
            if (!TryApplyPowerHubModeSync(packet))
            {
                PendingPowerHubModeSyncs.Store(packet.HubId, packet, Timing.TotalTime);
            }
        }

        private static void OnWirelessPowerStateSync(XeNetWirelessPowerStateSync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            var profile = Enum.IsDefined(typeof(XenoEnergistics.Power.XePowerGridProfile), packet.ActiveProfile)
                ? (XenoEnergistics.Power.XePowerGridProfile)packet.ActiveProfile
                : XenoEnergistics.Power.XePowerGridProfile.Normal;
            XenoEnergistics.Power.XeWirelessPowerGridService.ApplySyncedState(
                packet.SubmarineId,
                packet.EntriesJson,
                packet.Tier0Voltage,
                packet.Tier1Voltage,
                packet.Tier2Voltage,
                packet.IsShedding,
                packet.TotalDemandWatts,
                packet.Tier0DemandWatts,
                packet.Tier1DemandWatts,
                packet.Tier2DemandWatts,
                profile,
                packet.Ema5sDemandWatts,
                packet.Ema30sDemandWatts,
                packet.WirelessCapacityWatts,
                packet.IncludeEntries,
                packet.UnwiredXeWatts,
                packet.AppliedChargeWatts,
                packet.AppliedDischargeWatts);
            ProjectionVersion++;
        }

        private static void OnPowerTelemetrySync(XeNetPowerTelemetrySync packet)
        {
            if (ShouldDropIncomingPacket() || packet.SubmarineId == 0) { return; }
            XenoEnergistics.Power.XePowerTelemetrySync.ApplySyncedSnapshot(packet);
            ProjectionVersion++;
        }

        public static bool TryTakePendingPackedFixtureSync(ushort itemId, out XeNetPackedFixtureSync packet)
        {
            return PendingPackedFixtureSyncs.TryTake(itemId, Timing.TotalTime, out packet);
        }

        private static void OnPackedFixtureSync(XeNetPackedFixtureSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.ItemId == 0) { return; }
            if (Entity.FindEntityByID(packet.ItemId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XePackedFixtureComponent>() is { } comp)
            {
                comp.TargetPrefabId = packet.TargetPrefabId ?? string.Empty;
                comp.TargetDisplayName = packet.TargetDisplayName ?? string.Empty;
                comp.SavedConditionPct = packet.SavedConditionPct;
                comp.SavedQuality = packet.SavedQuality;
                comp.SavedScale = packet.SavedScale;
                comp.SavedTags = packet.SavedTags ?? string.Empty;
                comp.SavedColorRgba = packet.SavedColorRgba ?? string.Empty;
                comp.SavedOverrideName = packet.SavedOverrideName ?? string.Empty;
                comp.SavedDescription = packet.SavedDescription ?? string.Empty;
                comp.SavedDisplaySideBySide = packet.SavedDisplaySideBySide;
                comp.SavedVanillaLinksJson = packet.SavedVanillaLinksJson ?? string.Empty;
                comp.ApplySyncedFlip(packet.SavedFlippedX);
                return;
            }

            PendingPackedFixtureSyncs.Store(packet.ItemId, packet, Timing.TotalTime);
        }

        private static bool TryApplyVanillaLinkSyncIfReady(ushort itemId, XeNetVanillaLinkSync packet)
        {
            if (Entity.FindEntityByID(itemId) is not Item item || item.Removed)
            {
                return false;
            }
            if (packet.PartnerIds != null)
            {
                for (int i = 0; i < packet.PartnerIds.Length; i++)
                {
                    ushort pid = packet.PartnerIds[i];
                    if (pid == 0 || pid == itemId) { continue; }
                    if (Entity.FindEntityByID(pid) is not Item partner || partner.Removed)
                    {
                        return false;
                    }
                }
            }
            XeFixtureRelocatorService.ApplySyncedVanillaLinks(
                item,
                packet.PartnerIds,
                packet.DirectionMasks,
                packet.DisplaySideBySide,
                packet.OverrideName,
                packet.Description);
            return true;
        }

        private static void OnVanillaLinkSync(XeNetVanillaLinkSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.ItemId == 0) { return; }
            if (TryApplyVanillaLinkSyncIfReady(packet.ItemId, packet))
            {
                return;
            }

            PendingVanillaLinkSyncs.Store(packet.ItemId, packet, Timing.TotalTime);
        }

        private static void OnProtocolVersionSync(XeNetProtocolVersionSync packet)
        {
            if (XeSessionLifecycle.IsUnloading) { return; }
            if (packet.RoundEpoch != 0 && packet.RoundEpoch != lastServerRoundEpoch)
            {
                ClearCaches(preserveLiveUiSessions: true);
                lastServerRoundEpoch = packet.RoundEpoch;
            }
            if (packet.SchemaVersion == XeNetProtocol.SchemaVersion)
            {
                ProtocolMismatchDetected = false;
                return;
            }
            ProtocolMismatchDetected = true;
            string msg = $"Network protocol mismatch (server={packet.SchemaVersion:X8}, client={XeNetProtocol.SchemaVersion:X8}). Update both client and server to the same mod version.";
            XeLog.Error(msg);
            XeToastOverlay.Show(
                TextManager.Get("xe.result.protocolmismatch").Fallback($"XE protocol mismatch (S:{packet.SchemaVersion:X4} / C:{XeNetProtocol.SchemaVersion:X4})").Value,
                XeToastTone.Error);
        }

        private static bool TryApplyDriveConfigSync(XeNetDriveConfigSync packet)
        {
            if (Entity.FindEntityByID(packet.DriveId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeDriveComponent>() is { } drive)
            {
                var cfg = new XeDriveConfig
                {
                    Priority = Math.Clamp(packet.Priority, -999, 999),
                    AccessMode = Enum.IsDefined(typeof(XeAccessMode), packet.AccessMode) ? packet.AccessMode : XeAccessMode.ReadWrite,
                    AllowTags = packet.AllowTags ?? string.Empty,
                    DenyTags = packet.DenyTags ?? string.Empty
                };
                drive.ApplyConfig(cfg);
                return true;
            }
            return false;
        }

        private static void OnDriveConfigSync(XeNetDriveConfigSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.DriveId == 0) { return; }
            ProjectionVersion++;
            if (!TryApplyDriveConfigSync(packet))
            {
                PendingDriveConfigSyncs.Store(packet.DriveId, packet, Timing.TotalTime);
            }
        }

        private static bool TryApplyControllerConfigSync(XeNetControllerConfigSync packet)
        {
            var cfg = new XeControllerConfig
            {
                StorageIdTags = packet.StorageIdTags ?? string.Empty,
                AdminIdTags = packet.AdminIdTags ?? string.Empty,
                CraftIdTags = packet.CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(packet.RestartDelaySeconds, 0f, 30f),
                AutoReturnDeconOutput = packet.AutoReturnDeconOutput,
                PowerGridAnchorId = packet.PowerGridAnchorId
            };
            if (Entity.FindEntityByID(packet.ControllerId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeControllerComponent>() is { } ctrl)
            {
                ctrl.ApplyConfig(cfg);
                return true;
            }
            return false;
        }

        private static void OnControllerConfigSync(XeNetControllerConfigSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.ControllerId == 0) { return; }
            var cfg = new XeControllerConfig
            {
                StorageIdTags = packet.StorageIdTags ?? string.Empty,
                AdminIdTags = packet.AdminIdTags ?? string.Empty,
                CraftIdTags = packet.CraftIdTags ?? string.Empty,
                RestartDelaySeconds = Math.Clamp(packet.RestartDelaySeconds, 0f, 30f),
                AutoReturnDeconOutput = packet.AutoReturnDeconOutput,
                PowerGridAnchorId = packet.PowerGridAnchorId
            };
            ControllerConfigCache[packet.ControllerId] = cfg.Clone();
            ProjectionVersion++;
            if (!TryApplyControllerConfigSync(packet))
            {
                PendingControllerConfigSyncs.Store(packet.ControllerId, packet, Timing.TotalTime);
            }
            OnControllerConfigSynced?.Invoke(packet.ControllerId, cfg);
        }

        private static bool TryApplyCellSellProtectSync(XeNetCellSellProtectSync packet)
        {
            if (Entity.FindEntityByID(packet.CellItemId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeStorageCellComponent>() is { } cell)
            {
                cell.ApplyClientCellSummary(
                    packet.DisallowSelling,
                    packet.UsedTypes,
                    packet.UsedBytes,
                    packet.MaxTypes,
                    packet.MaxBytes,
                    packet.StoredItemCount);
                return true;
            }
            return false;
        }

        private static void OnCellSellProtectSync(XeNetCellSellProtectSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.CellItemId == 0) { return; }
            if (!TryApplyCellSellProtectSync(packet))
            {
                PendingCellSellProtectSyncs.Store(packet.CellItemId, packet, Timing.TotalTime);
            }
        }

        private static void SendStoreVirtualStockRequest(bool includeSellable)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.StoreVirtualStockRequest, new XeNetStoreVirtualStockRequest
            {
                IncludeSellable = includeSellable
            });
        }

        private static void SendApiExtractRequest(XeNetApiExtractItemRequest request)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.ApiExtractItemRequest, request);
        }

        private static void SendDeconReturnOutput(XeNetDeconReturnOutputRequest request)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.DeconReturnOutputRequest, request);
        }

        private static void SendFabReturnInput(XeNetFabReturnInputRequest request)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.FabReturnInputRequest, request);
        }

        private static void OnStoreVirtualStockSync(XeNetStoreVirtualStockSync packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            XeVanillaIntegrationBridge.ApplyClientVirtualStockSync(packet);
        }

        private static bool TryApplyVanillaDisplayVisualSync(XeNetVanillaDisplayVisualSync packet)
        {
            if (Entity.FindEntityByID(packet.DisplayItemId) is Item disp &&
                !disp.Removed &&
                disp.GetComponent<Barotrauma.Items.Components.ItemLabel>() is { } label)
            {
                label.IgnoreLocalization = packet.IgnoreLocalization;
                label.TextColor = new Microsoft.Xna.Framework.Color(packet.ColorR, packet.ColorG, packet.ColorB, packet.ColorA); // xe-color-ok: network packet RGB
                return true;
            }
            return false;
        }

        private static void OnVanillaDisplayVisualSync(XeNetVanillaDisplayVisualSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.DisplayItemId == 0) { return; }
            if (!TryApplyVanillaDisplayVisualSync(packet))
            {
                PendingVanillaDisplayVisualSyncs.Store(packet.DisplayItemId, packet, Timing.TotalTime);
            }
        }

        private static void SendStatusMonitorSearchRequest(Identifier itemId, bool catalogOnly)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.StatusMonitorSearchRequest, new XeNetStatusMonitorSearchRequest
            {
                ItemIdentifier = itemId,
                CatalogOnly = catalogOnly
            });
        }

        private static void OnStatusMonitorSearchResult(XeNetStatusMonitorSearchResult packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            XeCommandBus.NotifyStatusMonitorSearchReady(packet);
        }

        private static void SendTerminalPresetUpdate(XeNetTerminalPresetUpdate req)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(XeNetHeader.TerminalPresetUpdate, req);
        }

        private static bool TryApplyTerminalPresetSync(XeNetTerminalPresetSync packet)
        {
            string normFilter = packet.DefaultOpenFilter ?? string.Empty;
            string normPinned = packet.PinnedFilterIds ?? string.Empty;
            if (Entity.FindEntityByID(packet.TerminalId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.XeTerminalComponent>() is { } term)
            {
                term.DefaultOpenFilter = normFilter;
                term.PinnedFilterIds = normPinned;
                return true;
            }
            return false;
        }

        private static void OnTerminalPresetSync(XeNetTerminalPresetSync packet)
        {
            if (ShouldDropIncomingPacket() || packet.TerminalId == 0) { return; }
            string normFilter = packet.DefaultOpenFilter ?? string.Empty;
            string normPinned = packet.PinnedFilterIds ?? string.Empty;
            TerminalPresetCache[packet.TerminalId] = (normFilter, normPinned);
            ProjectionVersion++;
            if (!TryApplyTerminalPresetSync(packet))
            {
                PendingTerminalPresetSyncs.Store(packet.TerminalId, packet, Timing.TotalTime);
            }
            XeCommandBus.NotifyTerminalPresetSynced(packet.TerminalId, normFilter, normPinned);
        }

        private static void SendStoreDeliverToXeIntent(Identifier storeId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(XeNetHeader.StoreDeliverToXeIntent, new XeNetStoreDeliverToXeIntent
            {
                StoreIdentifier = storeId
            });
        }

        private static void OnStoreDeliverToXeResult(XeNetStoreDeliverToXeResult packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            XeVanillaIntegrationBridge.ShowStoreDeliverNotification(packet.DepositedCount, packet.OverflowCount);
        }

        private static void SendFloorCollectorScanRequest(XeNetFloorCollectorScanRequest req)
        {
            if (!Authority.IsClientOnly || req.TerminalId == 0) { return; }
            gameNetwork?.Send(XeNetHeader.FloorCollectorScanRequest, req);
        }

        private static void SendFloorCollectorCollectRequest(XeNetFloorCollectorCollectRequest req)
        {
            if (!Authority.IsClientOnly || req.TerminalId == 0) { return; }
            gameNetwork?.Send(XeNetHeader.FloorCollectorCollectRequest, req);
        }

        private static void OnFloorCollectorScanResult(XeNetFloorCollectorScanResult packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            XeCommandBus.NotifyFloorCollectorScanReady(packet);
        }

        private static void SendDockTransferStatusRequest(XeNetDockTransferStatusRequest req)
        {
            if (!Authority.IsClientOnly || req.TerminalId == 0) { return; }
            gameNetwork?.Send(XeNetHeader.DockTransferStatusRequest, req);
        }

        private static void SendDockTransferExecuteRequest(XeNetDockTransferExecuteRequest req)
        {
            if (!Authority.IsClientOnly || req.TerminalId == 0) { return; }
            gameNetwork?.Send(XeNetHeader.DockTransferExecuteRequest, req);
        }

        private static void OnDockTransferStatusResult(XeNetDockTransferStatus packet)
        {
            if (ShouldDropIncomingPacket()) { return; }
            XeCommandBus.NotifyDockTransferStatusReady(packet);
        }
    }
}
#endif
