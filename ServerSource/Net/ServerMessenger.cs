#if SERVER
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using ELN.Core;
using ELN.Display;
using ELN.Protocol;

namespace ELN.Net
{
    /// <summary>
    /// Server-side authoritative network dispatcher and mid-round link synchronizer.
    /// </summary>
    public static class ServerMessenger
    {
        private static IGameNetwork? gameNetwork;
        private static ISimpleHookService? hookService;
        private static PluginClientJoinedRoundDelegate? clientJoinedHook;
        private static PluginClientDisconnectedDelegate? clientDisconnectedHook;
        private static PluginOnPostUpdateDelegate? postUpdateHook;
        private static float telemetryBroadcastAccum;
        private static INetworkService? boundNetwork;
        private static IStorageService? boundStorage;
        private static IAutomationService? boundAutomation;
        private static bool registered;

        public static void Register(IGameNetwork network, ISimpleHookService hooks)
        {
            if (registered) { return; }
            registered = true;
            gameNetwork = network;
            hookService = hooks;

            network.RegisterHandler<ElnNetHeader, ElnNetTerminalInterest>(ElnNetHeader.TerminalInterest, OnTerminalInterest);
            network.RegisterHandler<ElnNetHeader, ElnNetTerminalAction>(ElnNetHeader.TerminalAction, OnTerminalAction);
            network.RegisterHandler<ElnNetHeader, ElnNetBusConfigUpdate>(ElnNetHeader.BusConfigUpdate, OnBusConfigUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetBusAutoZone>(ElnNetHeader.BusAutoZone, OnBusAutoZone);
            network.RegisterHandler<ElnNetHeader, ElnNetLinkAction>(ElnNetHeader.LinkAction, OnLinkAction);
            network.RegisterHandler<ElnNetHeader, ElnNetGridDirectoryRequest>(ElnNetHeader.GridDirectoryRequest, OnGridDirectoryRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetLocateItemRequest>(ElnNetHeader.LocateItemRequest, OnLocateItemRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetDriveConfigUpdate>(ElnNetHeader.DriveConfigUpdate, OnDriveConfigUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetAutomationStateRequest>(ElnNetHeader.AutomationStateRequest, OnAutomationStateRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetCraftOrderRequest>(ElnNetHeader.CraftOrderRequest, OnCraftOrderRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetDeconstructOrderRequest>(ElnNetHeader.DeconstructOrderRequest, OnDeconstructOrderRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetCancelJobRequest>(ElnNetHeader.CancelJobRequest, OnCancelJobRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetControllerConfigUpdate>(ElnNetHeader.ControllerConfigUpdate, OnControllerConfigUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetWirelessBridgeConfigUpdate>(ElnNetHeader.WirelessBridgeConfigUpdate, OnWirelessBridgeConfigUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetAutoRuleUpdateRequest>(ElnNetHeader.AutoRuleUpdateRequest, OnAutoRuleUpdateRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetLevelEmitterConfigUpdate>(ElnNetHeader.LevelEmitterConfigUpdate, OnLevelEmitterConfigUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetFabricatorPullRequest>(ElnNetHeader.FabricatorPullRequest, OnFabricatorPullRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetDisplayConfigUpdate>(ElnNetHeader.DisplayConfigUpdate, OnDisplayConfigUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetDisplaySwitchToggle>(ElnNetHeader.DisplaySwitchToggle, OnDisplaySwitchToggle);
            network.RegisterHandler<ElnNetHeader, ElnNetVanillaDisplayBindUpdate>(ElnNetHeader.VanillaDisplayBindUpdate, OnVanillaDisplayBindUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetDisplayDirectoryRequest>(ElnNetHeader.DisplayDirectoryRequest, OnDisplayDirectoryRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetPowerHubModeUpdate>(ElnNetHeader.PowerHubModeUpdate, OnPowerHubModeUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetWirelessPowerEnrollUpdate>(ElnNetHeader.WirelessPowerEnrollUpdate, OnWirelessPowerEnrollUpdate);
            network.RegisterHandler<ElnNetHeader, ElnNetPackFixtureRequest>(ElnNetHeader.PackFixtureRequest, OnPackFixtureRequest);
            network.RegisterHandler<ElnNetHeader, ElnNetDeployFixtureRequest>(ElnNetHeader.DeployFixtureRequest, OnDeployFixtureRequest);

            clientJoinedHook = OnClientJoinedRound;
            clientDisconnectedHook = OnClientDisconnected;
            postUpdateHook = OnServerPostUpdate;
            hooks.RegisterHook(clientJoinedHook);
            hooks.RegisterHook(clientDisconnectedHook);
            hooks.RegisterHook(postUpdateHook);

            ElnVanillaDisplayService.OnVanillaDisplayBindSynced += OnVanillaDisplayBindSyncedHandler;
            ELN.Power.ElnWirelessPowerGridService.OnPowerGridStateSynced += OnWirelessPowerStateSynced;

            BindServices();
        }

        public static void BindServices()
        {
            if (!registered) { return; }

            var net = ElnServices.Network;
            if (net != null && !ReferenceEquals(boundNetwork, net))
            {
                if (boundNetwork != null)
                {
                    boundNetwork.OnDynamicLinkChanged -= OnDynamicLinkChanged;
                    boundNetwork.OnWirelessBridgeConfigSynced -= OnWirelessBridgeConfigSynced;
                    boundNetwork.OnLevelEmitterConfigSynced -= OnLevelEmitterConfigSynced;
                    boundNetwork.OnDisplayConfigSynced -= OnDisplayConfigSynced;
                    boundNetwork.OnPowerHubModeSynced -= OnPowerHubModeSynced;
                }
                boundNetwork = net;
                boundNetwork.OnDynamicLinkChanged += OnDynamicLinkChanged;
                boundNetwork.OnWirelessBridgeConfigSynced += OnWirelessBridgeConfigSynced;
                boundNetwork.OnLevelEmitterConfigSynced += OnLevelEmitterConfigSynced;
                boundNetwork.OnDisplayConfigSynced += OnDisplayConfigSynced;
                boundNetwork.OnPowerHubModeSynced += OnPowerHubModeSynced;
            }

            var storage = ElnServices.Storage;
            if (storage != null && !ReferenceEquals(boundStorage, storage))
            {
                if (boundStorage != null)
                {
                    boundStorage.OnTerminalSnapshotReady -= OnTerminalSnapshotReady;
                    boundStorage.OnTerminalDeltaReady -= OnTerminalDeltaReady;
                    boundStorage.OnBusConfigSynced -= OnBusConfigSynced;
                }
                boundStorage = storage;
                boundStorage.OnTerminalSnapshotReady += OnTerminalSnapshotReady;
                boundStorage.OnTerminalDeltaReady += OnTerminalDeltaReady;
                boundStorage.OnBusConfigSynced += OnBusConfigSynced;
            }

            var automation = ElnServices.Automation;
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

            ElnVanillaDisplayService.OnVanillaDisplayBindSynced -= OnVanillaDisplayBindSyncedHandler;
            ELN.Power.ElnWirelessPowerGridService.OnPowerGridStateSynced -= OnWirelessPowerStateSynced;

            if (boundNetwork != null)
            {
                boundNetwork.OnDynamicLinkChanged -= OnDynamicLinkChanged;
                boundNetwork.OnWirelessBridgeConfigSynced -= OnWirelessBridgeConfigSynced;
                boundNetwork.OnLevelEmitterConfigSynced -= OnLevelEmitterConfigSynced;
                boundNetwork.OnDisplayConfigSynced -= OnDisplayConfigSynced;
                boundNetwork.OnPowerHubModeSynced -= OnPowerHubModeSynced;
                boundNetwork = null;
            }

            if (boundStorage != null)
            {
                boundStorage.OnTerminalSnapshotReady -= OnTerminalSnapshotReady;
                boundStorage.OnTerminalDeltaReady -= OnTerminalDeltaReady;
                boundStorage.OnBusConfigSynced -= OnBusConfigSynced;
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
            telemetryBroadcastAccum = 0f;
            hookService = null;
            gameNetwork = null;
        }

        private static void OnClientJoinedRound(Client client)
        {
            if (gameNetwork == null || client == null) { return; }
            var links = ElnServices.Network?.GetAllActiveDynamicLinks();
            if (links != null && links.Count > 0)
            {
                var entries = new ElnNetLinkEntry[links.Count];
                for (int i = 0; i < links.Count; i++)
                {
                    entries[i] = new ElnNetLinkEntry
                    {
                        BusId = links[i].BusId,
                        ContainerItemId = links[i].ContainerItemId
                    };
                }

                gameNetwork.SendToClient(client, ElnNetHeader.LinkFullSync, new ElnLinkFullSyncPacket
                {
                    ActiveLinks = entries
                });
            }

            if (Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var item = Item.ItemList[i];
                    if (item == null || item.Removed) { continue; }

                    var bus = item.GetComponent<ElnStorageBusComponent>();
                    if (bus != null)
                    {
                        var cfg = bus.GetConfig();
                        var busLinks = ElnServices.Network?.GetLinkedContainers(item.ID) ?? Array.Empty<ushort>();
                        gameNetwork.SendToClient(client, ElnNetHeader.BusConfigSync, new ElnNetBusConfigSync
                        {
                            BusId = item.ID,
                            Priority = cfg.Priority,
                            Role = cfg.Role,
                            AccessMode = cfg.AccessMode,
                            AllowTags = cfg.AllowTags ?? string.Empty,
                            DenyTags = cfg.DenyTags ?? string.Empty,
                            EvictEmptyItems = cfg.EvictEmptyItems,
                            AutoCraftMissing = cfg.AutoCraftMissing,
                            StockQuota = cfg.StockQuota ?? string.Empty,
                            LinkedContainerIds = busLinks is ushort[] arr ? arr : busLinks.ToArray()
                        });
                    }

                    var bridge = item.GetComponent<ElnWirelessBridgeComponent>();
                    if (bridge != null)
                    {
                        gameNetwork.SendToClient(client, ElnNetHeader.WirelessBridgeConfigSync, new ElnNetWirelessBridgeConfigSync
                        {
                            BridgeId = item.ID,
                            Channel = bridge.Channel
                        });
                    }

                    var emitter = item.GetComponent<ElnLevelEmitterComponent>();
                    if (emitter != null)
                    {
                        var eCfg = emitter.GetConfig();
                        gameNetwork.SendToClient(client, ElnNetHeader.LevelEmitterConfigSync, new ElnNetLevelEmitterConfigSync
                        {
                            EmitterId = item.ID,
                            TargetItemId = eCfg.TargetItemId,
                            Threshold = eCfg.Threshold,
                            OutputMode = eCfg.OutputMode,
                            OnlyCountUsable = eCfg.OnlyCountUsable
                        });
                    }

                    var assembler = item.GetComponent<ElnAutoAssemblerComponent>();
                    if (assembler != null && assembler.IsActive)
                    {
                        gameNetwork.SendToClient(client, ElnNetHeader.AssemblerStateSync, new ElnNetAssemblerStateSync
                        {
                            EntityId = item.ID,
                            IsActive = true
                        });
                    }

                    var displayPanel = item.GetComponent<ElnDisplayPanelComponent>();
                    if (displayPanel != null)
                    {
                        gameNetwork.SendToClient(client, ElnNetHeader.DisplayConfigSync, new ElnNetDisplayConfigSync
                        {
                            PanelId = item.ID,
                            ConfigJson = ElnDisplayConfigCodec.Serialize(displayPanel.GetConfigSnapshot())
                        });
                    }
                }
            }

            var vanillaBindings = ElnVanillaDisplayService.GetAllBindingsSnapshot();
            for (int i = 0; i < vanillaBindings.Count; i++)
            {
                var vb = vanillaBindings[i];
                gameNetwork.SendToClient(client, ElnNetHeader.VanillaDisplayBindSync, new ElnNetVanillaDisplayBindSync
                {
                    DisplayItemId = vb.DisplayItemId,
                    Bound = true,
                    BindingJson = ElnVanillaDisplayCodec.SerializeBinding(vb)
                });
            }

            var powerHubs = ELN.Network.ElnNodeRegistry.GetPowerHubs();
            for (int i = 0; i < powerHubs.Count; i++)
            {
                var h = powerHubs[i];
                if (h != null && !h.Removed && h.ParentInventory == null && h.GetComponent<ElnPowerHubComponent>() is { } hc)
                {
                    gameNetwork.SendToClient(client, ElnNetHeader.PowerHubModeSync, new ElnNetPowerHubModeSync
                    {
                        HubId = h.ID,
                        Mode = (int)hc.HubMode,
                        ReserveRatio = hc.ReserveRatio,
                        ChargeRateLimitRatio = hc.ChargeRateLimitRatio
                    });
                }
            }

            if (Submarine.Loaded != null)
            {
                foreach (var sub in Submarine.Loaded)
                {
                    if (sub == null) { continue; }
                    var enrolled = ELN.Power.ElnWirelessPowerGridService.GetEnrolledForSubmarine(sub.ID);
                    var profile = ELN.Power.ElnWirelessPowerGridService.GetProfile(sub.ID);
                    if (enrolled.Count > 0 || profile != ELN.Power.ElnPowerGridProfile.Normal)
                    {
                        gameNetwork.SendToClient(client, ElnNetHeader.WirelessPowerStateSync, BuildWirelessPowerSyncPacket(sub.ID));
                    }
                }
            }
        }

        private static void OnClientDisconnected(Client client)
        {
            if (client == null) { return; }
            ElnServices.Storage?.RemoveViewer(Authority.GetClientKey(client));
        }

        private static bool TryValidateActor(Client? client, ushort entityId, out Character? actor, out ElnCommandResult failResult)
        {
            actor = client?.Character;
            if (actor == null || actor.Removed || actor.IsDead || actor.IsIncapacitated)
            {
                failResult = ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                return false;
            }

            if (ElnServices.Network != null && !ElnServices.Network.CanInteractWithEntity(actor, entityId))
            {
                failResult = ElnCommandResult.Fail(ElnResultCode.Unauthorized, "eln.result.unauthorized");
                return false;
            }

            failResult = default;
            return true;
        }

        private static void OnTerminalInterest(ElnNetTerminalInterest data, Client client)
        {
            if (client == null || ElnServices.Storage == null) { return; }
            ulong key = Authority.GetClientKey(client);

            if (!data.IsViewing)
            {
                ElnServices.Storage.SetTerminalViewer(key, data.TerminalId, false);
                return;
            }

            if (!TryValidateActor(client, data.TerminalId, out _, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            ElnServices.Storage.SetTerminalViewer(key, data.TerminalId, true);
        }

        private static void OnTerminalAction(ElnNetTerminalAction data, Client client)
        {
            if (client == null || ElnServices.Storage == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            ElnCommandResult result = data.ActionType switch
            {
                ElnTerminalActionType.Extract => ElnServices.Storage.ExecuteExtract(
                    actor,
                    data.TerminalId,
                    new ElnItemKey(data.ItemIdentifier, data.Quality),
                    data.Count),
                ElnTerminalActionType.DepositHeld => ElnServices.Storage.ExecuteDepositHeldItem(actor, data.TerminalId),
                ElnTerminalActionType.QuickDeposit => ElnServices.Storage.ExecuteQuickDeposit(actor, data.TerminalId),
                ElnTerminalActionType.DepositItems => ElnServices.Storage.ExecuteDepositItems(actor, data.TerminalId, data.ItemIds ?? Array.Empty<ushort>()),
                ElnTerminalActionType.SortContainers => ElnServices.Storage.ExecuteSortContainers(actor, data.TerminalId),
                ElnTerminalActionType.ImportCabinetsToDrives => ElnServices.Storage.ExecuteImportCabinetsToDrives(actor, data.TerminalId),
                ElnTerminalActionType.UnpackContainers => ElnServices.Storage.ExecuteUnpackContainers(actor, data.TerminalId, data.ItemIds ?? Array.Empty<ushort>()),
                _ => ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget")
            };

            SendFeedback(client, data.TerminalId, result);
        }

        private static void OnBusConfigUpdate(ElnNetBusConfigUpdate data, Client client)
        {
            if (client == null || ElnServices.Storage == null) { return; }
            if (!TryValidateActor(client, data.BusId, out var actor, out var fail))
            {
                if (client.Character == null || !ElnServices.Storage.CanActorAccessBusViaTerminal(client.Character, data.BusId))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, fail);
                    return;
                }
                actor = client.Character;
            }

            var cfg = new ElnBusConfig
            {
                Priority = data.Priority,
                Role = data.Role,
                AccessMode = data.AccessMode,
                AllowTags = data.AllowTags ?? string.Empty,
                DenyTags = data.DenyTags ?? string.Empty,
                EvictEmptyItems = data.EvictEmptyItems,
                AutoCraftMissing = data.AutoCraftMissing,
                StockQuota = data.StockQuota ?? string.Empty
            };

            var result = ElnServices.Storage.ExecuteUpdateBusConfig(actor, data.BusId, cfg);
            SendFeedback(client, data.BusId, data.SourceTerminalId, result);
        }

        private static void OnBusAutoZone(ElnNetBusAutoZone data, Client client)
        {
            if (client == null || ElnServices.Storage == null) { return; }
            if (!TryValidateActor(client, data.BusId, out var actor, out var fail))
            {
                if (client.Character == null || !ElnServices.Storage.CanActorAccessBusViaTerminal(client.Character, data.BusId))
                {
                    SendFeedback(client, data.BusId, data.SourceTerminalId, fail);
                    return;
                }
                actor = client.Character;
            }

            var result = ElnServices.Storage.ExecuteAutoZoneBus(actor, data.BusId);
            SendFeedback(client, data.BusId, data.SourceTerminalId, result);
        }

        private static void OnDriveConfigUpdate(ElnNetDriveConfigUpdate data, Client client)
        {
            if (client == null || ElnServices.Storage == null) { return; }
            if (!TryValidateActor(client, data.DriveId, out var actor, out var fail))
            {
                if (client.Character == null || !ElnServices.Storage.CanActorAccessDriveViaTerminal(client.Character, data.DriveId))
                {
                    SendFeedback(client, data.DriveId, data.SourceTerminalId, fail);
                    return;
                }
                actor = client.Character;
            }

            var cfg = new ElnDriveConfig
            {
                Priority = data.Priority,
                AccessMode = data.AccessMode,
                AllowTags = data.AllowTags ?? string.Empty,
                DenyTags = data.DenyTags ?? string.Empty
            };

            var result = ElnServices.Storage.ExecuteUpdateDriveConfig(actor, data.DriveId, cfg);
            SendFeedback(client, data.DriveId, data.SourceTerminalId, result);
        }

        private static void OnAutomationStateRequest(ElnNetAutomationStateRequest data, Client client)
        {
            if (client == null || gameNetwork == null || ElnServices.Automation == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out _, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            var sync = ElnServices.Automation.BuildAutomationState(data.TerminalId);
            gameNetwork.SendToClient(client, ElnNetHeader.AutomationStateSync, sync);
        }

        private static void OnCraftOrderRequest(ElnNetCraftOrderRequest data, Client client)
        {
            if (client == null || gameNetwork == null || ElnServices.Automation == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            var result = ElnServices.Automation.ExecuteCraftOrder(
                actor,
                data.TerminalId,
                data.RecipeHash,
                data.TargetIdentifier,
                data.Count,
                data.AutoCraftSubItems);
            SendFeedback(client, data.TerminalId, result);
            gameNetwork.SendToClient(client, ElnNetHeader.AutomationStateSync, ElnServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnDeconstructOrderRequest(ElnNetDeconstructOrderRequest data, Client client)
        {
            if (client == null || gameNetwork == null || ElnServices.Automation == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            var result = ElnServices.Automation.ExecuteDeconstructOrder(
                actor,
                data.TerminalId,
                new ElnItemKey(data.ItemIdentifier, data.Quality),
                data.Count);
            SendFeedback(client, data.TerminalId, result);
            gameNetwork.SendToClient(client, ElnNetHeader.AutomationStateSync, ElnServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnCancelJobRequest(ElnNetCancelJobRequest data, Client client)
        {
            if (client == null || gameNetwork == null || ElnServices.Automation == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            var result = ElnServices.Automation.ExecuteCancelJob(actor, data.TerminalId, data.JobId);
            SendFeedback(client, data.TerminalId, result);
            gameNetwork.SendToClient(client, ElnNetHeader.AutomationStateSync, ElnServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnControllerConfigUpdate(ElnNetControllerConfigUpdate data, Client client)
        {
            if (client == null || ElnServices.Network == null) { return; }
            var actor = client.Character;
            var cfg = new ElnControllerConfig
            {
                AdminIdTags = data.AdminIdTags ?? string.Empty,
                CraftIdTags = data.CraftIdTags ?? string.Empty,
                RestartDelaySeconds = data.RestartDelaySeconds
            };

            var result = ElnServices.Network.ExecuteUpdateControllerConfig(actor, data.ControllerId, cfg);
            SendFeedback(client, data.ControllerId, data.SourceTerminalId, result);
        }

        private static void OnWirelessBridgeConfigUpdate(ElnNetWirelessBridgeConfigUpdate data, Client client)
        {
            if (client == null || ElnServices.Network == null) { return; }
            var result = ElnServices.Network.ExecuteUpdateWirelessBridgeConfig(client.Character, data.BridgeId, data.Channel);
            SendFeedback(client, data.BridgeId, data.SourceTerminalId, result);
        }

        private static void OnAutoRuleUpdateRequest(ElnNetAutoRuleUpdateRequest data, Client client)
        {
            if (client == null || gameNetwork == null || ElnServices.Automation == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            var result = ElnServices.Automation.ExecuteAutoRuleUpdate(actor, data);
            SendFeedback(client, data.TerminalId, result);
            gameNetwork.SendToClient(client, ElnNetHeader.AutomationStateSync, ElnServices.Automation.BuildAutomationState(data.TerminalId));
        }

        private static void OnLevelEmitterConfigUpdate(ElnNetLevelEmitterConfigUpdate data, Client client)
        {
            if (client == null || ElnServices.Network == null) { return; }
            if (!TryValidateActor(client, data.EmitterId, out var actor, out var fail))
            {
                SendFeedback(client, data.EmitterId, fail);
                return;
            }

            var cfg = new ElnLevelEmitterConfig
            {
                TargetItemId = data.TargetItemId ?? string.Empty,
                Threshold = data.Threshold,
                OutputMode = data.OutputMode,
                OnlyCountUsable = data.OnlyCountUsable
            };
            var result = ElnServices.Network.ExecuteUpdateLevelEmitterConfig(actor, data.EmitterId, cfg);
            SendFeedback(client, data.EmitterId, result);
        }

        private static void OnFabricatorPullRequest(ElnNetFabricatorPullRequest data, Client client)
        {
            if (client == null || ElnServices.Storage == null) { return; }
            if (!TryValidateActor(client, data.FabricatorId, out var actor, out var fail))
            {
                SendFeedback(client, data.FabricatorId, fail);
                return;
            }

            var result = ElnServices.Storage.ExecutePullFabricatorIngredients(
                actor,
                data.FabricatorId,
                data.RecipeHash,
                data.Cycles);
            SendFeedback(client, data.FabricatorId, result);
        }

        private static void OnGridDirectoryRequest(ElnNetGridDirectoryRequest data, Client client)
        {
            if (client == null || gameNetwork == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out _, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            var directory = ElnCommandBus.BuildGridDirectory(data.TerminalId);
            gameNetwork.SendToClient(client, ElnNetHeader.GridDirectorySync, directory);
        }

        private static void OnLocateItemRequest(ElnNetLocateItemRequest data, Client client)
        {
            if (client == null || gameNetwork == null || ElnServices.Network == null || ElnServices.Storage == null) { return; }
            if (!TryValidateActor(client, data.TerminalId, out var actor, out var fail))
            {
                SendFeedback(client, data.TerminalId, fail);
                return;
            }

            var grid = ElnServices.Network.ResolveGridForTerminal(data.TerminalId, actor);
            var targets = grid != null && grid.IsOnline
                ? ElnServices.Storage.FindContainersHoldingItem(grid.GridId, new ElnItemKey(data.ItemIdentifier, data.Quality))
                : Array.Empty<ushort>();

            string label = ItemPrefab.Prefabs.TryGet(data.ItemIdentifier, out var prefab) && !string.IsNullOrEmpty(prefab.Name?.Value)
                ? prefab.Name.Value
                : data.ItemIdentifier.Value;

            gameNetwork.SendToClient(client, ElnNetHeader.LocateResult, new ElnNetLocateResult
            {
                TerminalId = data.TerminalId,
                TargetEntityIds = targets is ushort[] arr ? arr : targets.ToArray(),
                Label = label
            });
        }

        private static void OnLinkAction(ElnNetLinkAction data, Client client)
        {
            if (client == null || ElnServices.Network == null) { return; }
            if (!TryValidateActor(client, data.BusId, out var actor, out var fail))
            {
                SendFeedback(client, data.BusId, fail);
                return;
            }

            var busGrid = ElnServices.Network.GetGridForEntity(data.BusId);
            if (busGrid != null && !ElnServices.Network.HasAdminPermission(actor, busGrid.GridId))
            {
                SendFeedback(client, data.BusId, ElnCommandResult.Fail(ElnResultCode.PermissionDenied, "eln.result.permissiondenied"));
                return;
            }

            if (data.IsLink)
            {
                bool ok = ElnServices.Network.TryLinkBusToContainer(data.BusId, data.ContainerItemId, out var reason);
                SendFeedback(client, data.BusId, ok
                    ? ElnCommandResult.Ok(1, "eln.msg.linked")
                    : ElnCommandResult.Fail(ElnResultCode.InvalidTarget, $"eln.linkfail.{reason.ToString().ToLowerInvariant()}"));
            }
            else
            {
                bool ok = ElnServices.Network.TryUnlinkBusFromContainer(data.BusId, data.ContainerItemId);
                SendFeedback(client, data.BusId, ok
                    ? ElnCommandResult.Ok(1, "eln.msg.unlinked")
                    : ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.linkfail.notlinked"));
            }
        }

        private static void OnTerminalSnapshotReady(ulong clientKey, ElnNetTerminalSnapshot snapshot)
        {
            var client = FindClient(clientKey);
            if (client == null || gameNetwork == null) { return; }
            gameNetwork.SendToClient(client, ElnNetHeader.TerminalSnapshot, snapshot);
        }

        private static void OnTerminalDeltaReady(ulong clientKey, ElnNetTerminalDelta delta)
        {
            var client = FindClient(clientKey);
            if (client == null || gameNetwork == null) { return; }
            gameNetwork.SendToClient(client, ElnNetHeader.TerminalDelta, delta);
        }

        private static void OnDynamicLinkChanged(ushort busId, ushort containerItemId, bool isLinked)
        {
            gameNetwork?.Broadcast(ElnNetHeader.LinkDelta, new ElnLinkDeltaPacket
            {
                BusId = busId,
                ContainerItemId = containerItemId,
                IsLinked = isLinked
            });
        }

        private static void OnBusConfigSynced(ushort busId, ElnBusConfig config, IReadOnlyList<ushort> linkedIds)
        {
            if (gameNetwork == null) { return; }
            gameNetwork.Broadcast(ElnNetHeader.BusConfigSync, new ElnNetBusConfigSync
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
                LinkedContainerIds = linkedIds is ushort[] arr ? arr : linkedIds.ToArray()
            });
        }

        private static void OnWirelessBridgeConfigSynced(ushort bridgeId, int channel)
        {
            gameNetwork?.Broadcast(ElnNetHeader.WirelessBridgeConfigSync, new ElnNetWirelessBridgeConfigSync
            {
                BridgeId = bridgeId,
                Channel = channel
            });
        }

        private static void OnLevelEmitterConfigSynced(ushort emitterId, ElnLevelEmitterConfig config)
        {
            gameNetwork?.Broadcast(ElnNetHeader.LevelEmitterConfigSync, new ElnNetLevelEmitterConfigSync
            {
                EmitterId = emitterId,
                TargetItemId = config.TargetItemId ?? string.Empty,
                Threshold = config.Threshold,
                OutputMode = config.OutputMode,
                OnlyCountUsable = config.OnlyCountUsable
            });
        }

        private static void OnAssemblerActiveChanged(ushort entityId, bool isActive)
        {
            gameNetwork?.Broadcast(ElnNetHeader.AssemblerStateSync, new ElnNetAssemblerStateSync
            {
                EntityId = entityId,
                IsActive = isActive
            });
        }

        private static void OnDisplayConfigUpdate(ElnNetDisplayConfigUpdate data, Client client)
        {
            if (client == null || ElnServices.Network == null) { return; }
            if (!TryValidateActor(client, data.PanelId, out var actor, out var fail))
            {
                SendFeedback(client, data.PanelId, fail);
                return;
            }

            var cfg = ElnDisplayConfigCodec.Deserialize(data.ConfigJson);
            var result = ElnServices.Network.ExecuteUpdateDisplayConfig(actor, data.PanelId, cfg);
            SendFeedback(client, data.PanelId, result);
        }

        private static void OnDisplaySwitchToggle(ElnNetDisplaySwitchToggle data, Client client)
        {
            if (client == null || ElnServices.Network == null) { return; }
            if (!TryValidateActor(client, data.MasterPanelId, out var actor, out var fail))
            {
                SendFeedback(client, data.MasterPanelId, fail);
                return;
            }

            bool? explicitVal = data.HasExplicit ? data.ExplicitState : null;
            var result = ElnServices.Network.ExecuteToggleDisplaySwitch(actor, data.MasterPanelId, data.Channel, explicitVal);
            SendFeedback(client, data.MasterPanelId, result);
        }

        private static void OnVanillaDisplayBindUpdate(ElnNetVanillaDisplayBindUpdate data, Client client)
        {
            if (client == null) { return; }
            if (!TryValidateActor(client, data.DisplayItemId, out var actor, out var fail))
            {
                SendFeedback(client, data.DisplayItemId, fail);
                return;
            }

            var binding = data.Unbind ? null : ElnVanillaDisplayCodec.DeserializeBinding(data.BindingJson);
            var result = ElnVanillaDisplayService.ExecuteBindOrUnbind(actor, data.DisplayItemId, data.Unbind, binding);
            SendFeedback(client, data.DisplayItemId, result);
        }

        private static void OnDisplayDirectoryRequest(ElnNetDisplayDirectoryRequest data, Client client)
        {
            if (client == null || gameNetwork == null) { return; }
            var entries = ElnCommandBus.BuildDisplayDirectory(data.RequestEntityId);
            string json = System.Text.Json.JsonSerializer.Serialize(
                entries,
                new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
            gameNetwork.SendToClient(client, ElnNetHeader.DisplayDirectorySync, new ElnNetDisplayDirectorySync
            {
                RequestEntityId = data.RequestEntityId,
                DirectoryJson = json
            });
        }

        private static void OnDisplayConfigSynced(ushort panelId, string configJson)
        {
            gameNetwork?.Broadcast(ElnNetHeader.DisplayConfigSync, new ElnNetDisplayConfigSync
            {
                PanelId = panelId,
                ConfigJson = configJson ?? string.Empty
            });
        }

        private static void OnPowerHubModeUpdate(ElnNetPowerHubModeUpdate data, Client client)
        {
            if (client == null || ElnServices.Network == null) { return; }
            if (!Enum.IsDefined(typeof(ELN.Power.ElnPowerHubMode), (int)data.Mode))
            {
                SendFeedback(client, data.HubId, data.SourceTerminalId, ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget"));
                return;
            }
            var mode = (ELN.Power.ElnPowerHubMode)data.Mode;
            var result = ElnServices.Network.ExecuteUpdatePowerHubMode(client.Character, data.HubId, mode, data.ReserveRatio, data.ChargeRateLimitRatio);
            SendFeedback(client, data.HubId, data.SourceTerminalId, result);
        }

        private static void OnPowerHubModeSynced(ushort hubId, int mode, float reserveRatio, float chargeRateLimitRatio)
        {
            gameNetwork?.Broadcast(ElnNetHeader.PowerHubModeSync, new ElnNetPowerHubModeSync
            {
                HubId = hubId,
                Mode = mode,
                ReserveRatio = reserveRatio,
                ChargeRateLimitRatio = chargeRateLimitRatio
            });
        }

        private static void OnWirelessPowerEnrollUpdate(ElnNetWirelessPowerEnrollUpdate data, Client client)
        {
            if (client == null) { return; }
            var action = Enum.IsDefined(typeof(ELN.Power.ElnWirelessPowerAction), data.Action)
                ? (ELN.Power.ElnWirelessPowerAction)data.Action
                : ELN.Power.ElnWirelessPowerAction.ToggleDevice;
            if (action == ELN.Power.ElnWirelessPowerAction.SetProfile)
            {
                var profile = Enum.IsDefined(typeof(ELN.Power.ElnPowerGridProfile), data.ExplicitTier)
                    ? (ELN.Power.ElnPowerGridProfile)data.ExplicitTier
                    : ELN.Power.ElnPowerGridProfile.Normal;
                var pRes = ELN.Power.ElnWirelessPowerGridService.ExecuteSetProfile(client.Character, data.SourceEntityId, profile);
                SendFeedback(client, data.SourceEntityId, pRes);
                return;
            }
            var tier = Enum.IsDefined(typeof(ELN.Power.ElnPowerPriorityTier), data.ExplicitTier)
                ? (ELN.Power.ElnPowerPriorityTier)data.ExplicitTier
                : ELN.Power.ElnPowerPriorityTier.Standard;
            var res = ELN.Power.ElnWirelessPowerGridService.ExecuteAction(client.Character, data.SourceEntityId, data.TargetEntityId, action, tier);
            SendFeedback(client, data.SourceEntityId != 0 ? data.SourceEntityId : data.TargetEntityId, res);
        }

        private static void OnWirelessPowerStateSynced(int submarineId)
        {
            if (gameNetwork == null || submarineId == 0) { return; }
            gameNetwork.Broadcast(ElnNetHeader.WirelessPowerStateSync, BuildWirelessPowerSyncPacket(submarineId));
        }

        private static ElnNetWirelessPowerStateSync BuildWirelessPowerSyncPacket(int submarineId)
        {
            var enrolled = ELN.Power.ElnWirelessPowerGridService.GetEnrolledForSubmarine(submarineId);
            var snap = ELN.Power.ElnWirelessPowerGridService.GetSnapshot(submarineId);
            return new ElnNetWirelessPowerStateSync
            {
                SubmarineId = submarineId,
                EntriesJson = enrolled.Count == 0 ? string.Empty : ELN.Power.ElnWirelessPowerGridService.SerializeEntries(enrolled),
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
                Ema30sDemandWatts = snap.Ema30sDemandWatts
            };
        }

        private static void OnPackFixtureRequest(ElnNetPackFixtureRequest data, Client client)
        {
            if (client == null) { return; }
            var res = ElnFixtureRelocatorService.ExecutePackFixture(client.Character, data.TargetEntityId, data.VacuumToMe);
            SendFeedback(client, data.TargetEntityId, res);
        }

        private static void OnDeployFixtureRequest(ElnNetDeployFixtureRequest data, Client client)
        {
            if (client == null) { return; }
            var pos = new Microsoft.Xna.Framework.Vector2(data.WorldX, data.WorldY);
            var res = ElnFixtureRelocatorService.ExecuteDeployFixture(client.Character, data.PackedItemId, pos, data.FlippedX);
            SendFeedback(client, data.PackedItemId, res);
        }

        private static void OnVanillaDisplayBindSyncedHandler(ushort displayItemId, bool bound, ElnVanillaDisplayBinding? binding)
        {
            gameNetwork?.Broadcast(ElnNetHeader.VanillaDisplayBindSync, new ElnNetVanillaDisplayBindSync
            {
                DisplayItemId = displayItemId,
                Bound = bound,
                BindingJson = bound && binding != null ? ElnVanillaDisplayCodec.SerializeBinding(binding) : string.Empty
            });
        }

        private static void OnServerPostUpdate(float deltaTime)
        {
            if (gameNetwork == null || !Authority.IsServerAuthority) { return; }
            var clients = GameMain.Server?.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            telemetryBroadcastAccum += Math.Max(0f, deltaTime);
            if (telemetryBroadcastAccum < 1.0f) { return; }
            telemetryBroadcastAccum = 0f;

            var clusters = ElnDisplayClusterManager.GetAllClusters();
            for (int i = 0; i < clusters.Count; i++)
            {
                var c = clusters[i];
                if (Entity.FindEntityByID(c.MasterEntityId) is not Item masterItem || masterItem.Removed) { continue; }
                var snap = ElnDisplayTelemetryService.BuildSnapshotForMasterPanel(masterItem);
                string json = ElnDisplayTelemetryService.SerializeTelemetry(snap);
                gameNetwork.Broadcast(ElnNetHeader.DisplayTelemetrySync, new ElnNetDisplayTelemetrySync
                {
                    MasterPanelId = c.MasterEntityId,
                    TelemetryJson = json
                });
            }
        }

        private static void SendFeedback(Client client, ushort entityId, ushort sourceTerminalId, ElnCommandResult result)
        {
            SendFeedback(client, entityId, result);
            if (sourceTerminalId != 0 && sourceTerminalId != entityId)
            {
                SendFeedback(client, sourceTerminalId, result);
            }
        }

        private static void SendFeedback(Client client, ushort entityId, ElnCommandResult result)
        {
            gameNetwork?.SendToClient(client, ElnNetHeader.CommandFeedback, new ElnNetCommandFeedback
            {
                EntityId = entityId,
                Success = result.Success,
                Code = result.Code,
                MovedCount = result.MovedCount,
                MessageKey = result.MessageKey ?? string.Empty
            });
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
