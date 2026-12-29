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
                RestartDelaySeconds = float.IsFinite(data.RestartDelaySeconds) ? data.RestartDelaySeconds : 0f,
                AutoReturnDeconOutput = data.AutoReturnDeconOutput,
                PowerGridAnchorId = data.PowerGridAnchorId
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
                data.Cycles,
                data.AutoStart);
            SendFeedback(client, data.FabricatorId, sourceTerminalId: 0, result);
        }

        private static void OnDeconReturnOutputRequest(XeNetDeconReturnOutputRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.DeconstructorId, RateLimitBucket.DeconReturnOutput, 0.25, out var actor, requireStorage: true, requireStoragePerm: true))
            {
                return;
            }

            var result = XeServices.Storage!.ExecuteReturnDeconstructorOutput(actor, data.DeconstructorId);
            SendFeedback(client, data.DeconstructorId, sourceTerminalId: 0, result);
        }

        private static void OnFabReturnInputRequest(XeNetFabReturnInputRequest data, Client client)
        {
            if (!TryBeginTerminalCommand(client, data.FabricatorId, RateLimitBucket.FabReturnInput, 0.25, out var actor, requireStorage: true, requireStoragePerm: true))
            {
                return;
            }

            var result = XeServices.Storage!.ExecuteReturnFabricatorInput(actor, data.FabricatorId);
            SendFeedback(client, data.FabricatorId, sourceTerminalId: 0, result);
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
                RestartDelaySeconds = Math.Clamp(ctrl.RestartDelaySeconds, 0f, 30f),
                AutoReturnDeconOutput = ctrl.AutoReturnDeconOutput,
                PowerGridAnchorId = ctrl.PowerGridAnchorId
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

        private static void OnPowerTelemetrySyncedHandler(XeNetPowerTelemetrySync packet)
        {
            if (gameNetwork == null || packet.SubmarineId == 0) { return; }
            CharacterTeamType team = ResolveSubTeam(packet.SubmarineId);
            if (!HasAnyConnectedClientOnTeam(team)) { return; }
            SendToTeam(team, XeNetHeader.PowerTelemetrySync, packet);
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
            XenoEnergistics.Power.XePowerTelemetry.SumSubmarineWiredHubDispatch(submarineId, out float hubXeW, out float hubChgW, out float hubDisW);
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
                WirelessCapacityWatts = snap.WirelessCapacityWatts,
                UnwiredXeWatts = hubXeW,
                AppliedChargeWatts = hubChgW,
                AppliedDischargeWatts = hubDisW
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
    }
}
#endif
