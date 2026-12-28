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
    }
}
#endif
