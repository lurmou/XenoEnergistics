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

            if (!XeDebugMode.Enabled &&
                Entity.FindEntityByID(data.ContainerItemId) is Item authCont &&
                !authCont.Removed &&
                !XeLinkerComponent.IsPowerContainer(authCont) &&
                authCont.GetComponent<ItemContainer>() is { } authIc &&
                !XePermissionGuard.CanAccessContainer(authIc, actor))
            {
                SendFeedback(client, data.BusId, data.SourceTerminalId, XeCommandResult.Fail(XeResultCode.AccessDenied, "xe.result.accessdenied"));
                SendAuthoritativeDirectoryResync(client, data.SourceTerminalId, data.BusId);
                return;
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
            ushort reachEntityId = data.SourceEntityId != 0 ? data.SourceEntityId : data.TerminalId;
            if (!TryBeginTerminalCommand(client, reachEntityId, RateLimitBucket.TerminalPresetUpdate, 0.10, out var actor, requireStoragePerm: true, onRejectResync: () => SendCurrentTerminalPreset(client, data.TerminalId)))
            {
                return;
            }
            if (data.SourceEntityId != 0)
            {
                var srcGrid = XeServices.Network?.ResolveGridForTerminal(data.SourceEntityId, actor);
                var dstGrid = XeServices.Network?.ResolveGridForTerminal(data.TerminalId, actor);
                if (srcGrid == null || dstGrid == null || srcGrid.GridId != dstGrid.GridId)
                {
                    SendCurrentTerminalPreset(client, data.TerminalId);
                    return;
                }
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
                RestartDelaySeconds = Math.Clamp(cfg.RestartDelaySeconds, 0f, 30f),
                AutoReturnDeconOutput = cfg.AutoReturnDeconOutput,
                PowerGridAnchorId = cfg.PowerGridAnchorId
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
            if (XeServices.Storage is not XenoEnergistics.Storage.XeStorageService) { return; }
            if (!TryBeginCharacterCommand(client, RateLimitBucket.StoreVirtualStock, 0.35, out var actor, requireGameNetwork: true)) { return; }
            SendStoreVirtualStockSync(client, actor, data.IncludeSellable);
        }

        private static void SendStoreVirtualStockSync(Client client, Character actor, bool includeSellable)
        {
            if (gameNetwork == null || XeServices.Storage is not XenoEnergistics.Storage.XeStorageService storage) { return; }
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
            if (includeSellable)
            {
                var sellDict = new Dictionary<Identifier, int>();
                storage.CollectPlayerSubVirtualSellableCounts(sellDict, playerTeam: team, excludeOutposts: true, actor: actor);
                foreach (var kv in sellDict)
                {
                    sellList.Add(new XeNetItemCountEntry { ItemIdentifier = kv.Key, Count = kv.Value });
                }
            }

            gameNetwork.SendToClient(client, XeNetHeader.StoreVirtualStockSync, new XeNetStoreVirtualStockSync
            {
                OwnedEntries = XeNetLimits.ClampArray(ownedList.ToArray(), XeNetLimits.MaxTerminalEntries),
                SellableEntries = XeNetLimits.ClampArray(sellList.ToArray(), XeNetLimits.MaxTerminalEntries),
                UpgradeL1Entries = XeNetLimits.ClampArray(upgradeList.ToArray(), XeNetLimits.MaxTerminalEntries)
            });
        }

        private static void OnApiExtractItemRequest(XeNetApiExtractItemRequest data, Client client)
        {
            if (!TryBeginCharacterCommand(client, RateLimitBucket.ApiExtractItem, 0.15, out var actor, requireNetwork: true, requireStorage: true, requireGameNetwork: true))
            {
                return;
            }
            if (data.ItemIdentifier.IsEmpty || data.Count <= 0)
            {
                SendFeedback(client, data.TargetContainerId, 0, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                return;
            }
            int clamped = Math.Clamp(data.Count, 1, XenoEnergistics.Storage.XeStorageService.MaxExtractBatch);
            var targetInv = XenoEnergistics.Api.XeApi.ResolveApiExtractTargetInventory(actor, data.TargetContainerId);
            if (targetInv == null)
            {
                SendFeedback(client, data.TargetContainerId, 0, XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget"));
                return;
            }
            bool ok = XenoEnergistics.Api.XeApi.TryExtractAccessibleItemToInventory(
                data.ItemIdentifier,
                clamped,
                targetInv,
                out int moved,
                out int pending,
                actor,
                data.RespectAiLock);
            int totalGot = moved + pending;
            SendFeedback(
                client,
                data.TargetContainerId,
                0,
                ok && totalGot > 0
                    ? XeCommandResult.Ok(totalGot, "xe.msg.extracted")
                    : XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound"));
            if (totalGot > 0)
            {
                SendStoreVirtualStockSync(client, actor, includeSellable: false);
            }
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
