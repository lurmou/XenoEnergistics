using System;
using System.Collections.Generic;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using XenoEnergistics.Network;
using XenoEnergistics.Storage;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Registers low-friction F3 developer/debugging console commands for XE across SP, Listen Server, and DedicatedServer.
    /// </summary>
    public static class XeConsoleCommands
    {
        private static readonly string[] CommandNames =
        {
            "xe_debug",
            "xe_quick",
            "xe_drive",
            "xe_assembler",
            "xe_wireless",
            "xe_kit",
            "xe_linkall",
            "xe_status"
        };

        private static readonly (string PrefabId, int Count)[] TestKitSpecs =
        {
            ("xe_controller_1", 1),
            ("xe_terminal", 1),
            ("xe_wireless_ap", 1),
            ("xe_wireless_terminal", 1),
            ("xe_drive", 1),
            ("xe_auto_assembler", 1),
            ("xe_cell_4k", 2),
            ("xe_armory_cell", 1),
            ("xe_energy_cell_1", 1),
            ("xe_energy_cell_2", 1),
            ("xe_storage_bus", 2),
            ("xe_level_emitter", 1),
            ("xe_display_panel", 2),
            ("xe_linker", 1),
            ("xe_relocator", 1),
            ("batterycell", 1),
            ("redwire", 4),
            ("screwdriver", 1),
            ("wrench", 1),
            ("steel", 4),
            ("copper", 4),
            ("oxygentank", 2),
            ("antibleeding1", 4)
        };

        private static readonly string[] DriveCellPrefabs =
        {
            "xe_cell_1k",
            "xe_cell_4k",
            "xe_cell_16k",
            "xe_cell_64k",
            "xe_armory_cell"
        };

        private static IDebugConsole? _console;
        private static bool _registered;

        public static void LogDiagnostic(string message, Color? color = null)
        {
            if (!XeDebugMode.Enabled || string.IsNullOrWhiteSpace(message)) { return; }
            try
            {
                _console?.NewMessage(message, color ?? Color.Yellow);
            }
            catch
            {
                // Ignore if console is unavailable during shutdown or unit tests
            }
        }

        public static void Register(IDebugConsole? console)
        {
            if (console == null || _registered) { return; }
            _console = console;
            _registered = true;

            RegisterOne("xe_debug", "xe_debug [on|off|toggle]: Toggle XE unconditional debug mode.", GetDebugValidArgs);
            RegisterOne("xe_quick", "xe_quick: Enable XE debug mode and spawn a wall-mounted terminal at player position.", null);
            RegisterOne("xe_drive", "xe_drive: Spawn a wall-mounted ME Drive preloaded with 1k/4k/16k/64k storage cells.", null);
            RegisterOne("xe_assembler", "xe_assembler: Spawn a wall-mounted XE Auto-Assembler at player position.", null);
            RegisterOne("xe_wireless", "xe_wireless: Spawn a wall-mounted XE Wireless AP and a handheld Wireless Terminal.", null);
            RegisterOne("xe_kit", "xe_kit: Spawn XE hardware, drive, assembler, cells, tools, wires, and sample items.", null);
            RegisterOne("xe_linkall", "xe_linkall: Auto-link submarine containers to existing XE storage buses.", null);
            RegisterOne("xe_status", "xe_status: Print XE debug mode, grids, drives, cells, machines, jobs, and offline reasons.", null);
        }

        public static void Deregister()
        {
            if (!_registered) { return; }
            _registered = false;

            if (_console != null)
            {
                for (int i = 0; i < CommandNames.Length; i++)
                {
                    try
                    {
                        _console.DeregisterCommand(CommandNames[i]);
                    }
                    catch
                    {
                        // Ignore during teardown if Barotrauma already cleared commands
                    }
                }
                _console = null;
            }
        }

        private static string[][] GetDebugValidArgs()
        {
            return new[]
            {
                new[] { "on", "off", "toggle" }
            };
        }

        private static void RegisterOne(string name, string help, Func<string[][]>? getValidArgs)
        {
            if (_console == null) { return; }
#if CLIENT
            _console.RegisterCommand(
                name,
                help,
                CommandFlags.None,
                args => DispatchLocal(name, args),
                getValidArgs);
#elif SERVER
            _console.RegisterCommand(
                name,
                help,
                CommandFlags.None,
                args => DispatchServerConsole(name, args),
                (client, cursorPos, args) => DispatchClientRelayed(name, client, cursorPos, args),
                getValidArgs);
#endif
        }

#if CLIENT
        private static void DispatchLocal(string name, string[] args)
        {
            if (!Authority.IsServerAuthority)
            {
                // In MP, Barotrauma relays CommandFlags.None to the server; avoid running twice locally.
                return;
            }

            Character? actor = Character.Controlled;
            if (actor == null || actor.Removed || actor.IsDead)
            {
                actor = FindFallbackHumanCharacter();
            }

            Vector2 spawnPos = actor != null
                ? actor.WorldPosition
                : (Submarine.MainSub?.WorldPosition ?? Vector2.Zero);

            ExecuteCommand(
                name,
                args,
                actor,
                spawnPos,
                reply: (msg, color) => _console?.NewMessage(msg, color));
        }
#endif

#if SERVER
        private static void DispatchServerConsole(string name, string[] args)
        {
            Character? actor = FindFallbackHumanCharacter();
            Vector2 spawnPos = actor != null
                ? actor.WorldPosition
                : (Submarine.MainSub?.WorldPosition ?? Vector2.Zero);

            ExecuteCommand(
                name,
                args,
                actor,
                spawnPos,
                reply: (msg, color) => _console?.NewMessage(msg, color));
        }

        private static void DispatchClientRelayed(string name, Client client, Vector2 cursorPos, string[] args)
        {
            if (client == null ||
                (!client.Permissions.HasFlag(ClientPermissions.ManageRound) &&
                 !client.Permissions.HasFlag(ClientPermissions.ConsoleCommands)))
            {
                if (client != null)
                {
                    GameMain.Server?.SendConsoleMessage("[XE] Permission denied (requires ManageRound or ConsoleCommands).", client, Color.OrangeRed);
                }
                return;
            }

            Character? actor = client.Character;
            if (actor != null && (actor.Removed || actor.IsDead))
            {
                actor = null;
            }

            Vector2 spawnPos = actor != null
                ? actor.WorldPosition
                : (cursorPos != Vector2.Zero ? cursorPos : (Submarine.MainSub?.WorldPosition ?? Vector2.Zero));

            ExecuteCommand(
                name,
                args,
                actor,
                spawnPos,
                reply: (msg, color) => GameMain.Server?.SendConsoleMessage(msg, client, color));
        }
#endif

        private static void ExecuteCommand(
            string name,
            string[] args,
            Character? actor,
            Vector2 spawnPos,
            Action<string, Color> reply)
        {
            switch (name)
            {
                case "xe_debug":
                    CmdDebug(args, reply);
                    break;
                case "xe_quick":
                    CmdQuick(actor, spawnPos, reply);
                    break;
                case "xe_drive":
                    CmdDrive(actor, spawnPos, reply);
                    break;
                case "xe_assembler":
                    CmdAssembler(actor, spawnPos, reply);
                    break;
                case "xe_wireless":
                    CmdWireless(actor, spawnPos, reply);
                    break;
                case "xe_kit":
                    CmdKit(actor, spawnPos, reply);
                    break;
                case "xe_linkall":
                    CmdLinkAll(actor, reply);
                    break;
                case "xe_status":
                    CmdStatus(reply);
                    break;
            }
        }

        private static void CmdDebug(string[] args, Action<string, Color> reply)
        {
            bool next;
            if (args != null && args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
            {
                string arg = args[0].Trim().ToLowerInvariant();
                if (arg is "on" or "1" or "true" or "enable")
                {
                    next = true;
                }
                else if (arg is "off" or "0" or "false" or "disable")
                {
                    next = false;
                }
                else if (arg is "toggle" or "t")
                {
                    next = !XeDebugMode.Enabled;
                }
                else
                {
                    reply($"[XE] Unknown argument '{args[0]}'. Usage: xe_debug [on|off|toggle]", Color.Orange);
                    return;
                }
            }
            else
            {
                next = !XeDebugMode.Enabled;
            }

            XeDebugMode.SetEnabled(next);
            XeServices.Network?.MarkTopologyDirty();
            XeServices.Network?.FlushTopologyIfDirty();

            int gridCount = XeServices.Network?.GetAllGrids().Count ?? 0;
            int mountedCount = (XeServices.Storage as XeStorageService)?.MountedContainerCount ?? 0;
            string modeLabel = next ? "ON (Unconditional)" : "OFF (Normal)";
            reply(
                $"[XE] Debug Mode: {modeLabel} | Grids: {gridCount} | Mounted Containers: {mountedCount}",
                next ? Color.Cyan : Color.LightGreen);
        }

        private static void QueueSpawnNearActor(
            ItemPrefab prefab,
            Character? actor,
            Vector2 fallbackWorldPos,
            Vector2 offset,
            Action<Item>? onSpawned = null)
        {
            if (Entity.Spawner == null) { return; }

            Submarine? targetSub = actor?.Submarine
                ?? Hull.FindHull(fallbackWorldPos)?.Submarine
                ?? Submarine.MainSub;

            if (targetSub != null)
            {
                Vector2 localPos = (actor != null && ReferenceEquals(actor.Submarine, targetSub))
                    ? actor.Position + offset
                    : (fallbackWorldPos - targetSub.Position) + offset;
                Entity.Spawner.AddItemToSpawnQueue(
                    prefab,
                    localPos,
                    targetSub,
                    condition: null,
                    quality: null,
                    onSpawned: onSpawned);
            }
            else
            {
                Entity.Spawner.AddItemToSpawnQueue(
                    prefab,
                    fallbackWorldPos + offset,
                    condition: null,
                    quality: null,
                    onSpawned: onSpawned);
            }
        }

        private static void CmdQuick(Character? actor, Vector2 spawnPos, Action<string, Color> reply)
        {
            XeDebugMode.SetEnabled(true);

            if (Entity.Spawner == null)
            {
                reply("[XE] Debug Mode ON, but Entity.Spawner is unavailable (start a round or sub test first).", Color.Orange);
                return;
            }

            if (!ItemPrefab.Prefabs.TryGet("xe_terminal".ToIdentifier(), out var terminalPrefab) || terminalPrefab == null)
            {
                reply("[XE] Failed to find prefab 'xe_terminal'.", Color.OrangeRed);
                return;
            }

            QueueSpawnNearActor(terminalPrefab, actor, spawnPos, new Vector2(0f, 16f), onSpawned: spawned =>
            {
                if (spawned == null || spawned.Removed) { return; }

                try
                {
                    var holdable = spawned.GetComponent<Holdable>();
                    if (holdable != null && spawned.Submarine != null)
                    {
                        holdable.AttachToWall();
#if SERVER
                        if (Authority.IsMultiplayerServer)
                        {
                            spawned.CreateServerEvent(holdable);
                        }
#endif
                    }
                }
                catch
                {
                    // Leave free-standing if no wall backdrop is present
                }

                XeServices.Network?.MarkTopologyDirty(spawned.ID);
                XeServices.Network?.FlushTopologyIfDirty();
            });

            string where = actor != null ? actor.Name : "spawn point";
            reply(
                $"[XE] Debug Mode ON + queued wall-mounted xe_terminal near {where}. Press E to access all submarine storage unconditionally.",
                Color.Cyan);
        }

        private static void CmdDrive(Character? actor, Vector2 spawnPos, Action<string, Color> reply)
        {
            if (Entity.Spawner == null)
            {
                reply("[XE] Entity.Spawner is unavailable (start a round or sub test first).", Color.Orange);
                return;
            }

            if (!ItemPrefab.Prefabs.TryGet("xe_drive".ToIdentifier(), out var drivePrefab) || drivePrefab == null)
            {
                reply("[XE] Failed to find prefab 'xe_drive'.", Color.OrangeRed);
                return;
            }

            QueueSpawnNearActor(drivePrefab, actor, spawnPos, new Vector2(42f, 20f), onSpawned: spawnedDrive =>
            {
                if (spawnedDrive == null || spawnedDrive.Removed) { return; }

                try
                {
                    var holdable = spawnedDrive.GetComponent<Holdable>();
                    if (holdable != null && spawnedDrive.Submarine != null)
                    {
                        holdable.AttachToWall();
#if SERVER
                        if (Authority.IsMultiplayerServer)
                        {
                            spawnedDrive.CreateServerEvent(holdable);
                        }
#endif
                    }
                }
                catch
                {
                    // Leave free-standing if no wall backdrop is present
                }

                var bayInv = spawnedDrive.GetComponent<ItemContainer>()?.Inventory;
                if (bayInv != null && Entity.Spawner != null)
                {
                    ushort driveId = spawnedDrive.ID;
                    for (int i = 0; i < DriveCellPrefabs.Length; i++)
                    {
                        if (ItemPrefab.Prefabs.TryGet(DriveCellPrefabs[i].ToIdentifier(), out var cellPrefab) && cellPrefab != null)
                        {
                            Entity.Spawner.AddItemToSpawnQueue(cellPrefab, bayInv, condition: null, quality: null, onSpawned: _ =>
                            {
                                XeServices.Network?.MarkTopologyDirty(driveId);
                            });
                        }
                    }
                }

                XeServices.Network?.MarkTopologyDirty(spawnedDrive.ID);
                XeServices.Network?.FlushTopologyIfDirty();
            });

            string where = actor != null ? actor.Name : "spawn point";
            reply($"[XE] Queued wall-mounted xe_drive + 1k/4k/16k/64k cells near {where}.", Color.Cyan);
        }

        private static void CmdAssembler(Character? actor, Vector2 spawnPos, Action<string, Color> reply)
        {
            if (Entity.Spawner == null)
            {
                reply("[XE] Entity.Spawner is unavailable (start a round or sub test first).", Color.Orange);
                return;
            }

            if (!ItemPrefab.Prefabs.TryGet("xe_auto_assembler".ToIdentifier(), out var prefab) || prefab == null)
            {
                reply("[XE] Failed to find prefab 'xe_auto_assembler'.", Color.OrangeRed);
                return;
            }

            QueueSpawnNearActor(prefab, actor, spawnPos, new Vector2(-42f, 20f), onSpawned: spawned =>
            {
                if (spawned == null || spawned.Removed) { return; }

                try
                {
                    var holdable = spawned.GetComponent<Holdable>();
                    if (holdable != null && spawned.Submarine != null)
                    {
                        holdable.AttachToWall();
#if SERVER
                        if (Authority.IsMultiplayerServer)
                        {
                            spawned.CreateServerEvent(holdable);
                        }
#endif
                    }
                }
                catch
                {
                    // Leave free-standing if no wall backdrop is present
                }

                XeServices.Network?.MarkTopologyDirty(spawned.ID);
                XeServices.Network?.FlushTopologyIfDirty();
            });

            string where = actor != null ? actor.Name : "spawn point";
            reply($"[XE] Queued wall-mounted xe_auto_assembler near {where}.", Color.Cyan);
        }

        private static void CmdWireless(Character? actor, Vector2 spawnPos, Action<string, Color> reply)
        {
            if (Entity.Spawner == null)
            {
                reply("[XE] Entity.Spawner is unavailable (start a round or sub test first).", Color.Orange);
                return;
            }

            if (ItemPrefab.Prefabs.TryGet("xe_wireless_ap".ToIdentifier(), out var apPrefab) && apPrefab != null)
            {
                QueueSpawnNearActor(apPrefab, actor, spawnPos, new Vector2(24f, 40f), onSpawned: spawned =>
                {
                    if (spawned == null || spawned.Removed) { return; }
                    try
                    {
                        var holdable = spawned.GetComponent<Holdable>();
                        if (holdable != null && spawned.Submarine != null)
                        {
                            holdable.AttachToWall();
#if SERVER
                            if (Authority.IsMultiplayerServer)
                            {
                                spawned.CreateServerEvent(holdable);
                            }
#endif
                        }
                    }
                    catch
                    {
                        // Leave free-standing if no wall backdrop is present
                    }

                    XeServices.Network?.MarkTopologyDirty(spawned.ID);
                    XeServices.Network?.FlushTopologyIfDirty();
                });
            }

            if (ItemPrefab.Prefabs.TryGet("xe_wireless_terminal".ToIdentifier(), out var termPrefab) && termPrefab != null)
            {
                if (actor?.Inventory != null)
                {
                    Entity.Spawner.AddItemToSpawnQueue(termPrefab, actor.Inventory, condition: null, quality: null);
                }
                else
                {
                    QueueSpawnNearActor(termPrefab, actor, spawnPos, Vector2.Zero);
                }
            }

            string where = actor != null ? actor.Name : "spawn point";
            reply($"[XE] Queued wall-mounted xe_wireless_ap + handheld xe_wireless_terminal for {where}.", Color.Cyan);
        }

        private static void CmdKit(Character? actor, Vector2 spawnPos, Action<string, Color> reply)
        {
            if (Entity.Spawner == null)
            {
                reply("[XE] Entity.Spawner is unavailable (start a round or sub test first).", Color.Orange);
                return;
            }

            int queued = 0;
            var missing = new List<string>();
            for (int i = 0; i < TestKitSpecs.Length; i++)
            {
                var (prefabId, count) = TestKitSpecs[i];
                if (!ItemPrefab.Prefabs.TryGet(prefabId.ToIdentifier(), out var prefab) || prefab == null)
                {
                    missing.Add(prefabId);
                    continue;
                }

                for (int n = 0; n < count; n++)
                {
                    float offsetX = ((queued % 5) - 2) * 14f;
                    QueueSpawnNearActor(
                        prefab,
                        actor,
                        spawnPos,
                        new Vector2(offsetX, 8f),
                        onSpawned: static item =>
                        {
                            if (item != null && !item.Removed)
                            {
                                XeServices.Network?.MarkTopologyDirty(item.ID);
                            }
                        });
                    queued++;
                }
            }

            string msg = $"[XE] Queued {queued} test kit items (controller, terminal, 2 buses, linker, wires, tools, samples).";
            if (missing.Count > 0)
            {
                msg += $" Missing prefabs: {string.Join(", ", missing)}.";
            }
            reply(msg, Color.LightGreen);
        }

        private static void CmdLinkAll(Character? actor, Action<string, Color> reply)
        {
            var net = XeServices.Network;
            if (net == null || Item.ItemList == null)
            {
                reply("[XE] Network service unavailable.", Color.Orange);
                return;
            }

            Submarine? targetSub = actor?.Submarine ?? Submarine.MainSub;
            var buses = new List<Item>();
            var containers = new List<Item>();

            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var item = Item.ItemList[i];
                if (item == null || item.Removed) { continue; }
                if (targetSub != null && item.Submarine != null &&
                    !ReferenceEquals(item.Submarine, targetSub) &&
                    !SubmarineBoundaryGuard.AreSubmarinesConnected(targetSub, item.Submarine))
                {
                    continue;
                }

                if (XeLinkerComponent.IsStorageBus(item))
                {
                    buses.Add(item);
                }
                else if (XeNetworkService.IsDebugAutoMountContainer(item))
                {
                    containers.Add(item);
                }
            }

            if (buses.Count == 0)
            {
                reply("[XE] No xe_storage_bus found on target submarine. Spawn one with 'xe_kit' or enable 'xe_debug on'.", Color.Orange);
                return;
            }

            int linkedCount = 0;
            for (int c = 0; c < containers.Count; c++)
            {
                var cont = containers[c];
                if (net.GetBusesForContainer(cont.ID).Count > 0) { continue; }

                buses.Sort((a, b) =>
                    Vector2.DistanceSquared(a.WorldPosition, cont.WorldPosition)
                        .CompareTo(Vector2.DistanceSquared(b.WorldPosition, cont.WorldPosition)));

                for (int b = 0; b < buses.Count; b++)
                {
                    if (net.TryLinkBusToContainer(buses[b].ID, cont.ID, out _))
                    {
                        linkedCount++;
                        break;
                    }
                }
            }

            net.FlushTopologyIfDirty();
            reply(
                $"[XE] Auto-linked {linkedCount} new container(s) across {buses.Count} storage bus(es) (DebugMode={(XeDebugMode.Enabled ? "ON" : "OFF")}).",
                Color.LightGreen);
        }

        private static void CmdStatus(Action<string, Color> reply)
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null)
            {
                reply("[XE] Network service not initialized.", Color.Orange);
                return;
            }

            net.FlushTopologyIfDirty();
            var grids = net.GetAllGrids();
            var netSvc = net as XeNetworkService;
            int mountedCount = (storage as XeStorageService)?.MountedContainerCount ?? 0;
            int mountedCells = (storage as XeStorageService)?.MountedCellCount ?? 0;

            var sb = new StringBuilder();
            sb.AppendLine($"[XE] Status | DebugMode: {(XeDebugMode.Enabled ? "ON (Unconditional)" : "OFF (Normal)")} | Grids: {grids.Count} | MountedCabs: {mountedCount} | MountedCells: {mountedCells}");

            for (int g = 0; g < grids.Count; g++)
            {
                var grid = grids[g];
                int itemTypes = 0;
                int totalItems = 0;
                int usedBytes = 0;
                int totalBytes = 0;
                int cellCount = 0;
                if (storage != null)
                {
                    var entries = storage.GetAggregatedEntries(grid.GridId);
                    var cap = storage.GetGridCapacity(grid.GridId);
                    usedBytes = cap.UsedBytes;
                    totalBytes = cap.TotalBytes;
                    cellCount = cap.MountedCellCount;
                    itemTypes = entries.Count;
                    for (int e = 0; e < entries.Count; e++)
                    {
                        totalItems += entries[e].TotalCount;
                    }
                }

                string bwMaxText = grid.IsDebugGrid ? "INF" : grid.BandwidthMax.ToString();
                int activeJobs = XeServices.Automation?.GetActiveJobCount(grid.GridId) ?? 0;
                sb.AppendLine(
                    $"  Grid #{grid.GridId}: Status={grid.Status}{(grid.IsDebugGrid ? " [DEBUG]" : "")} | Team={grid.TeamId} | Nodes={grid.OnlineNodeCount}/{grid.NodeEntityIds.Count} | BW={grid.BandwidthUsed}/{bwMaxText} | Buses={grid.OnlineBusIds.Count} | Drives={grid.OnlineDriveIds.Count} | Cells={cellCount} ({usedBytes}/{totalBytes}B) | APs={grid.OnlineWirelessApIds.Count} | Bridges={grid.OnlineWirelessBridgeIds.Count} | Assemblers={grid.OnlineAssemblerIds.Count} | Fabs={grid.OnlineFabricatorIds.Count} | Decons={grid.OnlineDeconstructorIds.Count} | Jobs={activeJobs} | Cabs={grid.LinkedCabinetCount} | Slots={grid.UsedSlots}/{grid.TotalSlots} | Items={totalItems} ({itemTypes} types)");
                if (!string.IsNullOrEmpty(grid.AdminIdTags) || !string.IsNullOrEmpty(grid.CraftIdTags))
                {
                    sb.AppendLine($"    ID Card Rules: Admin=[{grid.AdminIdTags}] Craft=[{grid.CraftIdTags}]");
                }

                for (int ph = 0; ph < grid.OnlineControllerIds.Count; ph++)
                {
                    ushort ctrlId = grid.OnlineControllerIds[ph];
                    if (Entity.FindEntityByID(ctrlId) is Item ctrlItem &&
                        !ctrlItem.Removed &&
                        ctrlItem.GetComponent<XeControllerComponent>() is { } ctrlComp)
                    {
                        string srcText = ctrlComp.ActiveSource switch
                        {
                            XePowerHubSource.GridWire => $"GridWire ({ctrlComp.EffectiveWirelessVoltage:0.00}V)",
                            XePowerHubSource.EnergyPool => "EnergyPool (1.00V)",
                            XePowerHubSource.PowerContainer => $"PowerContainer #{ctrlComp.CoupledContainerId} ({ctrlComp.CoupledChargeRatio * 100f:0}%)",
                            _ => "Offline"
                        };
                        string coupledInfo = ctrlComp.ActiveSource == XePowerHubSource.GridWire && ctrlComp.CoupledContainerId != 0
                            ? $" | Coupled=#{ctrlComp.CoupledContainerId} ({ctrlComp.CoupledChargeRatio * 100f:0}%)"
                            : string.Empty;
                        string upsInfo = ctrlComp.IsOnEmergencyUps ? " | UPS=ACTIVE" : string.Empty;
                        sb.AppendLine($"    Controller #{ctrlId}: Source={srcText}{coupledInfo}{upsInfo} | Mode={ctrlComp.HubMode} Res={ctrlComp.ReserveRatio * 100f:0}% | WirelessLoad={ctrlComp.WirelessLoadWatts:0}/{ctrlComp.MaxWirelessWatts:0}W | SuppliedNodes={ctrlComp.SuppliedNodeCount}");
                    }
                }

                var jobDiags = XeServices.Automation?.GetActiveJobDiagnostics(grid.GridId);
                if (jobDiags != null && jobDiags.Count > 0)
                {
                    for (int jd = 0; jd < jobDiags.Count; jd++)
                    {
                        sb.AppendLine($"    * {jobDiags[jd]}");
                    }
                }

                if (netSvc != null)
                {
                    for (int n = 0; n < grid.NodeEntityIds.Count; n++)
                    {
                        ushort nodeId = grid.NodeEntityIds[n];
                        var st = netSvc.GetNodeState(nodeId);
                        if (st != null && !st.IsOnline)
                        {
                            var item = Entity.FindEntityByID(nodeId) as Item;
                            string nodeName = item?.Prefab.Identifier.Value ?? "node";
                            string reason = !st.HasPower
                                ? "no power"
                                : (st.ConditionPercentage < XeGridBuilder.MinConditionPercentage
                                    ? $"low condition ({st.ConditionPercentage:0.#}%)"
                                    : (grid.ControllerId == 0 ? "no controller / disconnected" : "no bandwidth"));
                            string subHint = item != null && item.Submarine == null ? " [Sub=null]" : string.Empty;
                            sb.AppendLine($"    - Offline #{nodeId} ({nodeName}): {reason}{subHint}");
                        }
                    }
                }
            }

            reply(sb.ToString().TrimEnd(), XeDebugMode.Enabled ? Color.Cyan : Color.White);
        }

        private static Character? FindFallbackHumanCharacter()
        {
            if (Character.CharacterList == null) { return null; }
            for (int i = 0; i < Character.CharacterList.Count; i++)
            {
                var c = Character.CharacterList[i];
                if (c != null && !c.Removed && !c.IsDead && c.IsHuman)
                {
                    return c;
                }
            }
            return null;
        }
    }
}
