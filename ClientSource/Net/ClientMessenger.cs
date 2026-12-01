#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Plugins;
using ELN.Core;
using ELN.Display;
using ELN.Protocol;
using ELN.Rendering;
using ELN.UI;

namespace ELN.Net
{
    /// <summary>
    /// Client-side IGameNetwork transport: sends terminal/bus/linker actions to the server
    /// and dispatches incoming S2C snapshots, deltas, link updates, and feedback.
    /// </summary>
    public static class ClientMessenger
    {
        public readonly struct CachedBusState
        {
            public readonly ElnBusConfig Config;
            public readonly ushort[] LinkedContainerIds;
            public readonly int Version;

            public CachedBusState(ElnBusConfig config, ushort[] linkedContainerIds, int version)
            {
                Config = config;
                LinkedContainerIds = linkedContainerIds;
                Version = version;
            }
        }

        public readonly struct CachedLevelEmitterState
        {
            public readonly ElnLevelEmitterConfig Config;
            public readonly int Version;

            public CachedLevelEmitterState(ElnLevelEmitterConfig config, int version)
            {
                Config = config;
                Version = version;
            }
        }

        private static readonly Dictionary<ushort, CachedBusState> BusCache = new Dictionary<ushort, CachedBusState>();
        private static readonly Dictionary<ushort, ElnNetGridHeader> GridHeaderCache = new Dictionary<ushort, ElnNetGridHeader>();
        private static readonly Dictionary<ushort, CachedLevelEmitterState> LevelEmitterCache = new Dictionary<ushort, CachedLevelEmitterState>();
        private static readonly Dictionary<ushort, int> DisplayConfigVersions = new Dictionary<ushort, int>();

        private static IGameNetwork? gameNetwork;
        private static ISimpleHookService? hookService;
        private static PluginOnPostUpdateDelegate? postUpdateHook;
        private static bool initialized;

        public static event Action<ushort, ElnBusConfig, ushort[]>? OnBusConfigSynced;
        public static event Action<ElnNetGridHeader>? OnGridStatusSynced;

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

            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetTerminalSnapshot>(ElnNetHeader.TerminalSnapshot, OnTerminalSnapshot);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetTerminalDelta>(ElnNetHeader.TerminalDelta, OnTerminalDelta);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetCommandFeedback>(ElnNetHeader.CommandFeedback, OnCommandFeedback);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetBusConfigSync>(ElnNetHeader.BusConfigSync, OnBusConfigSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnLinkDeltaPacket>(ElnNetHeader.LinkDelta, OnLinkDelta);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnLinkFullSyncPacket>(ElnNetHeader.LinkFullSync, OnLinkFullSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetGridStatusSync>(ElnNetHeader.GridStatusSync, OnGridStatusSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetGridDirectorySync>(ElnNetHeader.GridDirectorySync, OnGridDirectorySync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetLocateResult>(ElnNetHeader.LocateResult, OnLocateResult);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetAutomationStateSync>(ElnNetHeader.AutomationStateSync, OnAutomationStateSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetWirelessBridgeConfigSync>(ElnNetHeader.WirelessBridgeConfigSync, OnWirelessBridgeConfigSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetAssemblerStateSync>(ElnNetHeader.AssemblerStateSync, OnAssemblerStateSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetLevelEmitterConfigSync>(ElnNetHeader.LevelEmitterConfigSync, OnLevelEmitterConfigSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetDisplayConfigSync>(ElnNetHeader.DisplayConfigSync, OnDisplayConfigSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetDisplayTelemetrySync>(ElnNetHeader.DisplayTelemetrySync, OnDisplayTelemetrySync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetVanillaDisplayBindSync>(ElnNetHeader.VanillaDisplayBindSync, OnVanillaDisplayBindSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetDisplayDirectorySync>(ElnNetHeader.DisplayDirectorySync, OnDisplayDirectorySync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetPowerHubModeSync>(ElnNetHeader.PowerHubModeSync, OnPowerHubModeSync);
            gameNetwork.RegisterHandler<ElnNetHeader, ElnNetWirelessPowerStateSync>(ElnNetHeader.WirelessPowerStateSync, OnWirelessPowerStateSync);

            ElnCommandBus.ClientSendTerminalInterest = SendTerminalInterest;
            ElnCommandBus.ClientSendTerminalAction = SendTerminalAction;
            ElnCommandBus.ClientSendBusConfigUpdate = SendBusConfigUpdate;
            ElnCommandBus.ClientSendBusAutoZone = SendBusAutoZone;
            ElnCommandBus.ClientSendLinkAction = SendLinkAction;
            ElnCommandBus.ClientSendGridDirectoryRequest = SendGridDirectoryRequest;
            ElnCommandBus.ClientSendLocateItem = SendLocateItem;
            ElnCommandBus.ClientSendDriveConfigUpdate = SendDriveConfigUpdate;
            ElnCommandBus.ClientSendControllerConfigUpdate = SendControllerConfigUpdate;
            ElnCommandBus.ClientSendWirelessBridgeConfigUpdate = SendWirelessBridgeConfigUpdate;
            ElnCommandBus.ClientSendAutomationStateRequest = SendAutomationStateRequest;
            ElnCommandBus.ClientSendCraftOrder = SendCraftOrder;
            ElnCommandBus.ClientSendDeconstructOrder = SendDeconstructOrder;
            ElnCommandBus.ClientSendCancelJob = SendCancelJob;
            ElnCommandBus.ClientSendAutoRuleUpdate = SendAutoRuleUpdate;
            ElnCommandBus.ClientSendLevelEmitterConfigUpdate = SendLevelEmitterConfigUpdate;
            ElnCommandBus.ClientSendFabricatorPull = SendFabricatorPull;
            ElnCommandBus.ClientSendDisplayConfigUpdate = SendDisplayConfigUpdate;
            ElnCommandBus.ClientSendDisplaySwitchToggle = SendDisplaySwitchToggle;
            ElnCommandBus.ClientSendVanillaDisplayBindUpdate = SendVanillaDisplayBindUpdate;
            ElnCommandBus.ClientSendDisplayDirectoryRequest = SendDisplayDirectoryRequest;
            ElnCommandBus.ClientSendPowerHubModeUpdate = SendPowerHubModeUpdate;
            ElnCommandBus.ClientSendWirelessPowerEnrollUpdate = SendWirelessPowerEnrollUpdate;
            ElnCommandBus.ClientSendPackFixture = SendPackFixture;
            ElnCommandBus.ClientSendDeployFixture = SendDeployFixture;

            try
            {
                hookService = PluginServiceProvider.GetService<ISimpleHookService>();
                postUpdateHook = OnClientPostUpdate;
                hookService.RegisterHook(postUpdateHook);
            }
            catch
            {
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

            ElnCommandBus.ClearTransports();
            ClearCaches();
            OnBusConfigSynced = null;
            OnGridStatusSynced = null;
            gameNetwork = null;
            initialized = false;
        }

        private static void OnClientPostUpdate(float deltaTime)
        {
            ushort activeId = TerminalViewModel.Instance.ActiveTerminalId;
            if (activeId == 0)
            {
                return;
            }

            var controlled = Character.Controlled;
            var selected = controlled?.SelectedItem;
            if (selected != null && selected.ID == activeId)
            {
                return;
            }

            if (ElnWirelessHotkeyController.IsHotkeyPinned(activeId))
            {
                return;
            }

            if (controlled != null &&
                Entity.FindEntityByID(activeId) is Item activeItem &&
                !activeItem.Removed &&
                activeItem.GetComponent<Barotrauma.Items.Components.ElnTerminalComponent>()?.IsWireless == true &&
                controlled.HasEquippedItem(activeItem) &&
                selected == null)
            {
                return;
            }

            ElnCommandBus.SetTerminalViewing(activeId, false);
            TerminalViewModel.Instance.ClearActiveTerminal(activeId);
        }

        public static void ClearCaches()
        {
            BusCache.Clear();
            GridHeaderCache.Clear();
            LevelEmitterCache.Clear();
            DisplayConfigVersions.Clear();
            TerminalViewModel.Instance.ResetAll();
            ElnDragDropBridge.Clear();
            ElnCabinetLocatorOverlay.Clear();
            ElnDisplayWorldRenderer.ClearCaches();
        }

        public static int GetDisplayConfigVersion(ushort panelId)
        {
            return DisplayConfigVersions.TryGetValue(panelId, out int ver) ? ver : 0;
        }

        public static bool TryGetCachedBusConfig(ushort busId, out CachedBusState state)
        {
            return BusCache.TryGetValue(busId, out state);
        }

        public static bool TryGetCachedLevelEmitterConfig(ushort emitterId, out CachedLevelEmitterState state)
        {
            return LevelEmitterCache.TryGetValue(emitterId, out state);
        }

        public static bool TryGetCachedGridHeader(ushort gridId, out ElnNetGridHeader header)
        {
            return GridHeaderCache.TryGetValue(gridId, out header);
        }

        private static void SendTerminalInterest(ushort terminalId, bool isViewing)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.TerminalInterest, new ElnNetTerminalInterest
            {
                TerminalId = terminalId,
                IsViewing = isViewing
            });
        }

        private static void SendTerminalAction(ElnNetTerminalAction action)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.TerminalAction, action);
        }

        private static void SendBusConfigUpdate(ElnNetBusConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.BusConfigUpdate, update);
        }

        private static void SendBusAutoZone(ushort busId, ushort sourceTerminalId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.BusAutoZone, new ElnNetBusAutoZone
            {
                BusId = busId,
                SourceTerminalId = sourceTerminalId
            });
        }

        private static void SendLinkAction(ushort busId, ushort containerItemId, bool isLink)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.LinkAction, new ElnNetLinkAction
            {
                BusId = busId,
                ContainerItemId = containerItemId,
                IsLink = isLink
            });
        }

        private static void SendGridDirectoryRequest(ushort terminalId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.GridDirectoryRequest, new ElnNetGridDirectoryRequest
            {
                TerminalId = terminalId
            });
        }

        private static void SendLocateItem(ushort terminalId, ElnItemKey key)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.LocateItemRequest, new ElnNetLocateItemRequest
            {
                TerminalId = terminalId,
                ItemIdentifier = key.Identifier,
                Quality = key.Quality
            });
        }

        private static void SendDriveConfigUpdate(ElnNetDriveConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.DriveConfigUpdate, update);
        }

        private static void SendControllerConfigUpdate(ElnNetControllerConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.ControllerConfigUpdate, update);
        }

        private static void SendWirelessBridgeConfigUpdate(ElnNetWirelessBridgeConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.WirelessBridgeConfigUpdate, update);
        }

        private static void SendAutomationStateRequest(ushort terminalId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.AutomationStateRequest, new ElnNetAutomationStateRequest
            {
                TerminalId = terminalId
            });
        }

        private static void SendCraftOrder(ElnNetCraftOrderRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.CraftOrderRequest, req);
        }

        private static void SendDeconstructOrder(ElnNetDeconstructOrderRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.DeconstructOrderRequest, req);
        }

        private static void SendCancelJob(ushort terminalId, int jobId)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.CancelJobRequest, new ElnNetCancelJobRequest
            {
                TerminalId = terminalId,
                JobId = jobId
            });
        }

        private static void SendAutoRuleUpdate(ElnNetAutoRuleUpdateRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.AutoRuleUpdateRequest, req);
        }

        private static void SendLevelEmitterConfigUpdate(ElnNetLevelEmitterConfigUpdate update)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.LevelEmitterConfigUpdate, update);
        }

        private static void SendFabricatorPull(ElnNetFabricatorPullRequest req)
        {
            if (!Authority.IsClientOnly)
            {
                return;
            }
            gameNetwork?.Send(ElnNetHeader.FabricatorPullRequest, req);
        }

        private static void SendDisplayConfigUpdate(ElnNetDisplayConfigUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.DisplayConfigUpdate, update);
        }

        private static void SendDisplaySwitchToggle(ElnNetDisplaySwitchToggle toggle)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.DisplaySwitchToggle, toggle);
        }

        private static void SendVanillaDisplayBindUpdate(ElnNetVanillaDisplayBindUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.VanillaDisplayBindUpdate, update);
        }

        private static void SendDisplayDirectoryRequest(ElnNetDisplayDirectoryRequest req)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.DisplayDirectoryRequest, req);
        }

        private static void SendPowerHubModeUpdate(ElnNetPowerHubModeUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.PowerHubModeUpdate, update);
        }

        private static void SendWirelessPowerEnrollUpdate(ElnNetWirelessPowerEnrollUpdate update)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.WirelessPowerEnrollUpdate, update);
        }

        private static void SendPackFixture(ElnNetPackFixtureRequest req)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.PackFixtureRequest, req);
        }

        private static void SendDeployFixture(ElnNetDeployFixtureRequest req)
        {
            if (!Authority.IsClientOnly) { return; }
            gameNetwork?.Send(ElnNetHeader.DeployFixtureRequest, req);
        }

        private static void OnTerminalSnapshot(ElnNetTerminalSnapshot packet)
        {
            GridHeaderCache[packet.Header.GridId] = packet.Header;
            TerminalViewModel.Instance.ApplySnapshot(packet);
        }

        private static void OnTerminalDelta(ElnNetTerminalDelta packet)
        {
            GridHeaderCache[packet.Header.GridId] = packet.Header;
            TerminalViewModel.Instance.ApplyDelta(packet);
        }

        private static void OnCommandFeedback(ElnNetCommandFeedback packet)
        {
            var result = new ElnCommandResult(packet.Success, packet.Code, packet.MovedCount, packet.MessageKey);
            ElnCommandBus.NotifyFeedback(packet.EntityId, result);
            TerminalViewModel.Instance.SetFeedback(packet.EntityId, result);
        }

        private static void OnBusConfigSync(ElnNetBusConfigSync packet)
        {
            var config = new ElnBusConfig
            {
                Priority = packet.Priority,
                Role = packet.Role,
                AccessMode = packet.AccessMode,
                AllowTags = packet.AllowTags ?? string.Empty,
                DenyTags = packet.DenyTags ?? string.Empty,
                EvictEmptyItems = packet.EvictEmptyItems,
                AutoCraftMissing = packet.AutoCraftMissing,
                StockQuota = packet.StockQuota ?? string.Empty
            };
            var linked = packet.LinkedContainerIds ?? Array.Empty<ushort>();
            int nextVersion = BusCache.TryGetValue(packet.BusId, out var existing) ? existing.Version + 1 : 1;
            BusCache[packet.BusId] = new CachedBusState(config, linked, nextVersion);
            OnBusConfigSynced?.Invoke(packet.BusId, config, linked);
        }

        private static void OnLinkDelta(ElnLinkDeltaPacket packet)
        {
            ElnServices.Network?.ApplyRemoteLinkDelta(packet.BusId, packet.ContainerItemId, packet.IsLinked);
        }

        private static void OnLinkFullSync(ElnLinkFullSyncPacket packet)
        {
            var entries = packet.ActiveLinks ?? Array.Empty<ElnNetLinkEntry>();
            var pairs = new List<(ushort BusId, ushort ContainerItemId)>(entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                pairs.Add((entries[i].BusId, entries[i].ContainerItemId));
            }
            ElnServices.Network?.ApplyRemoteFullLinkSync(pairs);
        }

        private static void OnGridStatusSync(ElnNetGridStatusSync packet)
        {
            GridHeaderCache[packet.Header.GridId] = packet.Header;
            TerminalViewModel.Instance.ApplyGridStatus(packet.Header);
            OnGridStatusSynced?.Invoke(packet.Header);
        }

        private static void OnGridDirectorySync(ElnNetGridDirectorySync packet)
        {
            if (packet.Buses != null)
            {
                for (int i = 0; i < packet.Buses.Length; i++)
                {
                    var b = packet.Buses[i];
                    var cfg = new ElnBusConfig
                    {
                        Priority = b.Priority,
                        Role = b.Role,
                        AccessMode = b.AccessMode,
                        AllowTags = b.AllowTags ?? string.Empty,
                        DenyTags = b.DenyTags ?? string.Empty,
                        EvictEmptyItems = b.EvictEmptyItems,
                        AutoCraftMissing = b.AutoCraftMissing,
                        StockQuota = b.StockQuota ?? string.Empty
                    };
                    var linked = b.LinkedContainerIds ?? Array.Empty<ushort>();
                    int nextVersion = BusCache.TryGetValue(b.BusId, out var existing) ? existing.Version + 1 : 1;
                    BusCache[b.BusId] = new CachedBusState(cfg, linked, nextVersion);
                }
            }

            ElnCommandBus.NotifyGridDirectory(packet);
        }

        private static void OnLocateResult(ElnNetLocateResult packet)
        {
            ElnCommandBus.NotifyLocateResult(packet);
        }

        private static void OnAutomationStateSync(ElnNetAutomationStateSync packet)
        {
            ElnCommandBus.NotifyAutomationState(packet);
        }

        private static void OnWirelessBridgeConfigSync(ElnNetWirelessBridgeConfigSync packet)
        {
            if (Entity.FindEntityByID(packet.BridgeId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.ElnWirelessBridgeComponent>() is { } bridge)
            {
                bridge.Channel = packet.Channel;
            }
        }

        private static void OnAssemblerStateSync(ElnNetAssemblerStateSync packet)
        {
            if (Entity.FindEntityByID(packet.EntityId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.ElnAutoAssemblerComponent>() is { } assembler)
            {
                assembler.SetClientActive(packet.IsActive);
            }
        }

        private static void OnLevelEmitterConfigSync(ElnNetLevelEmitterConfigSync packet)
        {
            var cfg = new ElnLevelEmitterConfig
            {
                TargetItemId = packet.TargetItemId ?? string.Empty,
                Threshold = packet.Threshold,
                OutputMode = packet.OutputMode,
                OnlyCountUsable = packet.OnlyCountUsable
            };
            int nextVersion = LevelEmitterCache.TryGetValue(packet.EmitterId, out var existing) ? existing.Version + 1 : 1;
            LevelEmitterCache[packet.EmitterId] = new CachedLevelEmitterState(cfg, nextVersion);

            if (Entity.FindEntityByID(packet.EmitterId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.ElnLevelEmitterComponent>() is { } emitter)
            {
                emitter.ApplyConfig(cfg);
            }
        }

        private static void OnDisplayConfigSync(ElnNetDisplayConfigSync packet)
        {
            var cfg = ElnDisplayConfigCodec.Deserialize(packet.ConfigJson);
            DisplayConfigVersions[packet.PanelId] = DisplayConfigVersions.TryGetValue(packet.PanelId, out int ver) ? ver + 1 : 1;
            if (Entity.FindEntityByID(packet.PanelId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.ElnDisplayPanelComponent>() is { } panel)
            {
                panel.ApplyConfig(cfg);
            }
        }

        private static void OnDisplayTelemetrySync(ElnNetDisplayTelemetrySync packet)
        {
            var snap = ElnDisplayTelemetryService.DeserializeTelemetry(packet.TelemetryJson);
            if (snap != null)
            {
                snap.MasterPanelId = packet.MasterPanelId;
                ElnDisplayTelemetryService.ApplyClientTelemetry(snap);
            }
        }

        private static void OnVanillaDisplayBindSync(ElnNetVanillaDisplayBindSync packet)
        {
            var binding = packet.Bound ? ElnVanillaDisplayCodec.DeserializeBinding(packet.BindingJson) : null;
            ElnVanillaDisplayService.ApplySyncedBinding(packet.DisplayItemId, packet.Bound, binding);
        }

        private static void OnDisplayDirectorySync(ElnNetDisplayDirectorySync packet)
        {
            var entries = new List<ElnDisplayDirectoryEntry>();
            if (!string.IsNullOrWhiteSpace(packet.DirectoryJson))
            {
                try
                {
                    var parsed = System.Text.Json.JsonSerializer.Deserialize<List<ElnDisplayDirectoryEntry>>(
                        packet.DirectoryJson,
                        new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                    if (parsed != null) { entries = parsed; }
                }
                catch
                {
                    entries = new List<ElnDisplayDirectoryEntry>();
                }
            }
            ElnCommandBus.NotifyDisplayDirectory(packet.RequestEntityId, entries);
        }

        private static void OnPowerHubModeSync(ElnNetPowerHubModeSync packet)
        {
            if (Entity.FindEntityByID(packet.HubId) is Item item &&
                !item.Removed &&
                item.GetComponent<Barotrauma.Items.Components.ElnPowerHubComponent>() is { } hub &&
                Enum.IsDefined(typeof(ELN.Power.ElnPowerHubMode), packet.Mode))
            {
                hub.HubMode = (ELN.Power.ElnPowerHubMode)packet.Mode;
                if (packet.ReserveRatio >= 0f)
                {
                    hub.ReserveRatio = Math.Clamp(packet.ReserveRatio, 0f, 0.80f);
                }
                if (packet.ChargeRateLimitRatio >= 0f)
                {
                    hub.ChargeRateLimitRatio = Math.Clamp(packet.ChargeRateLimitRatio, 0.10f, 1.0f);
                }

                if (item.Submarine != null)
                {
                    var allHubs = ELN.Network.ElnNodeRegistry.GetPowerHubs();
                    for (int i = 0; i < allHubs.Count; i++)
                    {
                        var other = allHubs[i];
                        if (other != null && !other.Removed && other.ID != item.ID && other.Submarine == item.Submarine &&
                            other.GetComponent<Barotrauma.Items.Components.ElnPowerHubComponent>() is { } otherHub)
                        {
                            otherHub.HubMode = hub.HubMode;
                            otherHub.ReserveRatio = hub.ReserveRatio;
                            otherHub.ChargeRateLimitRatio = hub.ChargeRateLimitRatio;
                        }
                    }
                }
            }
        }

        private static void OnWirelessPowerStateSync(ElnNetWirelessPowerStateSync packet)
        {
            var profile = Enum.IsDefined(typeof(ELN.Power.ElnPowerGridProfile), packet.ActiveProfile)
                ? (ELN.Power.ElnPowerGridProfile)packet.ActiveProfile
                : ELN.Power.ElnPowerGridProfile.Normal;
            ELN.Power.ElnWirelessPowerGridService.ApplySyncedState(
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
                packet.Ema30sDemandWatts);
        }
    }
}
#endif
