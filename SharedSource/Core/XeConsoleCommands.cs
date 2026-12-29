using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using XenoEnergistics.Automation;
using XenoEnergistics.Display;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Registers low-friction F3 developer/debugging console commands for XE across SP, Listen Server, and DedicatedServer.
    /// </summary>
    public static partial class XeConsoleCommands
    {
        private static readonly Identifier JunctionBoxTag = new("junctionbox");
        private static readonly string[] CommandNames =
        {
            "xe_debug",
            "xe_quick",
            "xe_drive",
            "xe_assembler",
            "xe_wireless",
            "xe_kit",
            "xe_linkall",
            "xe_status",
            "xe_power_diag",
            "xe_power_trace",
            "xe_selftest",
            "xe_flood",
            "xe_where",
            "xe_purge_missing"
        };

        private static readonly (string PrefabId, int Count)[] TestKitSpecs =
        {
            ("xe_terminal", 1),
            ("xe_core_module_2", 1),
            ("xe_module_wireless_power", 1),
            ("xe_module_wireless_ap", 1),
            ("xe_wireless_terminal", 1),
            ("xe_drive", 1),
            ("xe_auto_assembler", 1),
            ("xe_auto_medical_assembler", 1),
            ("xe_auto_deconstructor", 1),
            ("xe_cell_4k", 2),
            ("xe_armory_cell", 1),
            ("xe_energy_cell_1", 1),
            ("xe_energy_cell_2", 1),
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
            RegisterOne("xe_wireless", "xe_wireless: Spawn an XE Wireless AP Expansion Module and a handheld Wireless Terminal.", null);
            RegisterOne("xe_kit", "xe_kit: Spawn XE host terminal, modules, drive, assembler, cells, tools, wires, and sample items.", null);
            RegisterOne("xe_linkall", "xe_linkall: Auto-link submarine containers directly to existing XE Host Terminals.", null);
            RegisterOne("xe_status", "xe_status: Print XE debug mode, grids, drives, cells, machines, jobs, and offline reasons.", null, CommandFlags.None);
            RegisterOne("xe_power_diag", "xe_power_diag: Dump detailed XE & vanilla power grid diagnostics to console (in-memory, no host disk write).", null);
            RegisterOne("xe_power_trace", "xe_power_trace [seconds=15|stop]: Continuously sample 4Hz power telemetry (GridV, Reactor, VanillaBat, XE Chg/Dis, Overloads) and print summary to console.", null);
            RegisterOne("xe_selftest", "xe_selftest <setup|verify|verify_craft|stress_setup|stress_verify|power_sim_setup|power_sim_start>: Automated real-engine integration self-test.", null);
            RegisterOne("xe_flood", "xe_flood <start [rate=20] [mixed|bulk|weapons] [durationSec=0] [extract=0]|stop|status|bench [bulkCount=500] [weaponCount=100]>: Live random item injection & Bulk/Weapons I/O stutter benchmark.", GetFloodValidArgs);
            RegisterOne("xe_where", "xe_where <itemIdOrName>: Locate exact counts across physical cabinets, nested containers, crew, L1 cells, and L2 vault.", null);
            RegisterOne("xe_purge_missing", "xe_purge_missing: Remove residual virtual storage entries whose ItemPrefab no longer exists (unloaded mods).", null);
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

        private static string[][] GetFloodValidArgs()
        {
            return new[]
            {
                new[] { "start", "stop", "status", "bench", "help" },
                new[] { "20", "50", "100", "200", "500" },
                new[] { "mixed", "bulk", "weapons" }
            };
        }

        private static void RegisterOne(string name, string help, Func<string[][]>? getValidArgs, CommandFlags flags = CommandFlags.IsCheat)
        {
            if (_console == null) { return; }
#if CLIENT
            _console.RegisterCommand(
                name,
                help,
                flags,
                args => DispatchLocal(name, args),
                getValidArgs);
#elif SERVER
            _console.RegisterCommand(
                name,
                help,
                flags,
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
                if (string.Equals(name, "xe_status", StringComparison.OrdinalIgnoreCase))
                {
                    ushort tid = XenoEnergistics.UI.TerminalViewModel.CurrentActiveTerminalId;
                    var vm = tid != 0 && XenoEnergistics.UI.TerminalViewModel.TryGetSession(tid, out var s) ? s : XenoEnergistics.UI.TerminalViewModel.Active;
                    var ch = Character.Controlled;
                    var sub = (tid != 0 && Entity.FindEntityByID(tid) is Item ti ? ti.Submarine : null) ?? ch?.Submarine;
                    _console?.NewMessage(
                        $"[XE Client] Authority=ClientOnly Schema={XenoEnergistics.Protocol.XeNetProtocol.SchemaVersion:X8} " +
                        $"Mismatch={XenoEnergistics.Net.ClientMessenger.ProtocolMismatchDetected} " +
                        $"ActiveTerm={tid} HasHdr={vm.HasReceivedServerHeader} Status={vm.Header.Status} " +
                        $"BW={vm.Header.BandwidthUsed}/{vm.Header.BandwidthMax} " +
                        $"LastFb={(string.IsNullOrEmpty(vm.FeedbackText) ? "none" : (vm.FeedbackIsError ? "ERR:" : "OK:") + vm.FeedbackText)} " +
                        $"Team={ch?.TeamID} Sub={(sub == null ? "none" : $"{sub.Info?.Name}(Team={sub.TeamID},Outpost={sub.Info?.IsOutpost == true})")}",
                        Color.Cyan);
                }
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
            if (client == null || !client.Permissions.HasFlag(ClientPermissions.ConsoleCommands))
            {
                if (client != null)
                {
                    GameMain.Server?.SendConsoleMessage("[XE] Permission denied (requires ConsoleCommands).", client, Color.OrangeRed);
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
                case "xe_power_diag":
                    CmdPowerDiag(reply);
                    break;
                case "xe_power_trace":
                    CmdPowerTrace(args, actor, reply);
                    break;
                case "xe_selftest":
                    CmdSelfTest(args, actor, spawnPos, reply);
                    break;
                case "xe_flood":
                    XeStressFloodService.HandleCommand(args, actor, reply);
                    break;
                case "xe_where":
                    CmdWhere(args, reply);
                    break;
                case "xe_purge_missing":
                    CmdPurgeMissing(actor, reply);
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

            if (ItemPrefab.Prefabs.TryGet("xe_module_wireless_ap".ToIdentifier(), out var apModPrefab) && apModPrefab != null)
            {
                if (actor?.Inventory != null)
                {
                    Entity.Spawner.AddItemToSpawnQueue(apModPrefab, actor.Inventory, condition: null, quality: null);
                }
                else
                {
                    QueueSpawnNearActor(apModPrefab, actor, spawnPos, new Vector2(24f, 40f));
                }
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
            reply($"[XE] Queued xe_module_wireless_ap + handheld xe_wireless_terminal for {where}. Insert the AP module into the Host Terminal.", Color.Cyan);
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
            var hosts = new List<Item>();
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

                if (XeLinkerComponent.IsController(item))
                {
                    hosts.Add(item);
                }
                else if (XeNetworkService.IsDebugAutoMountContainer(item))
                {
                    containers.Add(item);
                }
            }

            if (hosts.Count == 0)
            {
                reply("[XE] No xe_terminal Host found on target submarine. Spawn one with 'xe_quick' or 'xe_kit'.", Color.Orange);
                return;
            }

            int linkedCount = 0;
            for (int c = 0; c < containers.Count; c++)
            {
                var cont = containers[c];
                if (net.GetBusesForContainer(cont.ID).Count > 0) { continue; }

                hosts.Sort((a, b) =>
                    Vector2.DistanceSquared(a.WorldPosition, cont.WorldPosition)
                        .CompareTo(Vector2.DistanceSquared(b.WorldPosition, cont.WorldPosition)));

                for (int b = 0; b < hosts.Count; b++)
                {
                    if (net.TryLinkBusToContainer(hosts[b].ID, cont.ID, out _))
                    {
                        linkedCount++;
                        break;
                    }
                }
            }

            net.FlushTopologyIfDirty();
            reply(
                $"[XE] Auto-linked {linkedCount} new cabinet(s) across {hosts.Count} Host Terminal(s) (DebugMode={(XeDebugMode.Enabled ? "ON" : "OFF")}).",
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
                    $"  Grid #{grid.GridId}: Status={grid.Status}{(grid.IsDebugGrid ? " [DEBUG]" : "")} | Team={grid.TeamId} | Nodes={grid.OnlineNodeCount}/{grid.NodeEntityIds.Count} | BW={grid.BandwidthUsed}/{bwMaxText} | Drives={grid.OnlineDriveIds.Count} | Cells={cellCount} ({usedBytes}/{totalBytes}B) | APs={grid.OnlineWirelessApIds.Count} | Bridges={grid.OnlineWirelessBridgeIds.Count} | Assemblers={grid.OnlineAssemblerIds.Count} | Fabs={grid.OnlineFabricatorIds.Count} | Decons={grid.OnlineDeconstructorIds.Count} | Jobs={activeJobs} | Cabs={grid.LinkedCabinetCount} | Slots={grid.UsedSlots}/{grid.TotalSlots} | Items={totalItems} ({itemTypes} types)");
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
                        sb.AppendLine($"    Host #{ctrlId} (Mk.{ctrlComp.EffectiveCoreTier}): Source={srcText}{coupledInfo}{upsInfo} | Mode={ctrlComp.HubMode} Res={ctrlComp.ReserveRatio * 100f:0}% | WirelessLoad={ctrlComp.WirelessLoadWatts:0}/{ctrlComp.EffectiveMaxWirelessWatts:0}W | SuppliedNodes={ctrlComp.SuppliedNodeCount}");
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

        private static void CmdPowerTrace(string[] args, Character? actor, Action<string, Color> reply)
        {
            if (args != null && args.Length > 0 && string.Equals(args[0].Trim(), "stop", StringComparison.OrdinalIgnoreCase))
            {
                XePowerTraceService.Stop(reply);
                return;
            }

            float durationSec = 15f;
            if (args != null && args.Length > 0 && float.TryParse(args[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed))
            {
                durationSec = Math.Clamp(parsed, 2f, 180f);
            }

            int subId = actor?.Submarine?.ID ?? Submarine.MainSub?.ID ?? 0;
            string path = XePowerTraceService.Start(subId, durationSec, reply);
            reply($"[XE] xe_power_trace started ({durationSec:0.0}s @ 4Hz, sub=#{subId}). Output: {path}", Color.LightCyan);
        }

        private static void CmdPowerDiag(Action<string, Color> reply)
        {
            var sb = new StringBuilder(4096);
            string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            sb.AppendLine($"=== XE POWER DIAG [{ts}] ===");
            sb.AppendLine($"Authority.IsServerAuthority={Authority.IsServerAuthority} | XeDebugMode={XeDebugMode.Enabled}");

            var targetSubs = new List<Submarine>();
            if (Submarine.Loaded != null)
            {
                foreach (var sub in Submarine.Loaded)
                {
                    if (sub == null) { continue; }
                    bool relevant = sub == Submarine.MainSub || HasSubmarinePowerInterest(sub);
                    if (relevant)
                    {
                        targetSubs.Add(sub);
                    }
                }
            }

            if (targetSubs.Count == 0 && Submarine.MainSub != null)
            {
                targetSubs.Add(Submarine.MainSub);
            }

            sb.AppendLine($"Submarines ({targetSubs.Count} relevant / {Submarine.Loaded?.Count ?? 0} loaded):");
            foreach (var sub in targetSubs)
            {
                var dockedIds = new List<int>();
                if (sub.DockedTo != null)
                {
                    foreach (var ds in sub.DockedTo)
                    {
                        if (ds != null) { dockedIds.Add(ds.ID); }
                    }
                }
                sb.AppendLine($"  Sub #{sub.ID} \"{sub.Info?.Name}\" | Team={sub.TeamID} | IsOutpost={sub.Info?.IsOutpost} | DockedTo=[{string.Join(",", dockedIds)}]");
            }

            int totalCtrls = 0;
            int totalGrids = 0;
            foreach (var sub in targetSubs)
            {
                int subId = sub.ID;
                sb.AppendLine();
                sb.AppendLine($"--- Submarine #{subId} ({sub.Info?.Name}) ---");

                // 1) Reactors
                var reactors = new List<(Item Item, Reactor Comp)>();
                if (Item.ItemList != null)
                {
                    for (int i = 0; i < Item.ItemList.Count; i++)
                    {
                        var it = Item.ItemList[i];
                        if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub) { continue; }
                        if (it.GetComponent<Reactor>() is { } r)
                        {
                            reactors.Add((it, r));
                        }
                    }
                }
                sb.AppendLine($"[Reactors: {reactors.Count}]");
                foreach (var (it, r) in reactors)
                {
                    Connection? outConn = FindPowerConnection(it, isOutput: true);
                    sb.AppendLine($"  Reactor #{it.ID} \"{it.Name}\" ({GetDiagRoom(it)}): PowerOn={r.PowerOn} | MaxOut={r.MaxPowerOutput:0}W | Turbine={r.TurbineOutput:0.0}% | Fission={r.FissionRate:0.0}% | CurrPowerConsumption={r.CurrPowerConsumption:0.0}W | {FormatConnSummary("power_out", outConn)}");
                }

                // 2) XE Energy Pool
                var pool = XeEnergyPoolService.GetSnapshot(subId);
                sb.AppendLine($"[XE Energy Pool] Cells={pool.MountedEnergyCellCount} | Stored={pool.StoredWMin:0.0}/{pool.CapacityWMin:0.0} W*min ({pool.ChargeRatio * 100f:0.0}%) | MaxChg={pool.MaxChargeWatts:0}W | MaxDis={pool.MaxTransferWatts:0}W | NetFlow={pool.NetFlowWatts:0.0}W (EMA={pool.EmaNetFlowWatts:0.0}W) | Mode={pool.Mode} | Reserve={pool.ReserveRatio * 100f:0}% | ChargeLimit={pool.ChargeRateLimitRatio * 100f:0}%");

                // 3) XE Controllers
                var ctrls = new List<XeControllerComponent>();
                var allCtrls = XeNodeRegistry.GetControllers();
                for (int i = 0; i < allCtrls.Count; i++)
                {
                    var cItem = allCtrls[i];
                    if (cItem == null || cItem.Removed || cItem.ParentInventory != null || cItem.Submarine?.ID != subId) { continue; }
                    if (cItem.GetComponent<XeControllerComponent>() is { } comp)
                    {
                        ctrls.Add(comp);
                    }
                }
                totalCtrls += ctrls.Count;
                sb.AppendLine($"[XE Controllers: {ctrls.Count}]");
                foreach (var c in ctrls)
                {
                    var cItem = c.Item;
                    sb.AppendLine($"  Controller #{cItem.ID} \"{cItem.Name}\" ({GetDiagRoom(cItem)}): Cond={cItem.ConditionPercentage:0.0}% | Healthy={c.IsHealthy} | Mode={c.HubMode} | Reserve={c.ReserveRatio * 100f:0}% | ChgCap={c.ChargeRateLimitRatio * 100f:0}% (AllowChg={c.AllowGridCharge}) | MaxWireless={c.MaxWirelessWatts:0}W");
                    sb.AppendLine($"    Source={c.ActiveSource} | SupplyingWireless={c.IsSupplyingWirelessPower} | SupplyingShip={c.IsSupplyingShipWireless} | EffWirelessV={c.EffectiveWirelessVoltage:0.00}V | HasPower={c.HasPower} | Voltage={c.Voltage:0.00}V | CurrCons={c.CurrPowerConsumption:0.0}W");
                    sb.AppendLine($"    WirelessLoad={c.WirelessLoadWatts:0.0}W (Ship={c.ShipWirelessLoadWatts:0.0}W) | SuppliedNodes={c.SuppliedNodeCount} | UPS={c.IsOnEmergencyUps} | CanRunHeavy={c.CanRunHeavyNodes} | Coupled=# {c.CoupledContainerId} ({c.CoupledChargeRatio * 100f:0.0}%)");
                    sb.AppendLine($"    Dispatch: DesiredChg={c.DesiredChargeWatts:0.0}W | AppliedChg={c.AppliedChargeWatts:0.0}W | AppliedDis={c.AppliedDischargeWatts:0.0}W | UpstreamGen={c.LastGridBreakdown.UpstreamGeneratorWatts:0.0}W | ShipBatOut={c.LastGridBreakdown.VanillaBatteryOutputWatts:0.0}W");
                    sb.AppendLine($"    {FormatConnSummary("power", c.PowerInConn)}");
                }

                // 4) XE Wireless Power Grid
                var wp = XeWirelessPowerGridService.GetSnapshot(subId);
                sb.AppendLine($"[XE Wireless Grid] Enrolled={wp.EnrolledCount} (Unwired={wp.UnwiredEnrolledCount}) | Profile={wp.ActiveProfile} | IsShedding={wp.IsShedding} | Cap={wp.WirelessCapacityWatts:0}W | TotalDemand={wp.TotalDemandWatts:0.0}W | EMA5s={wp.Ema5sDemandWatts:0.0}W | EMA30s={wp.Ema30sDemandWatts:0.0}W");
                sb.AppendLine($"  Tiers: Critical={wp.Tier0DemandWatts:0.0}W@{wp.Tier0Voltage:0.00}V | Standard={wp.Tier1DemandWatts:0.0}W@{wp.Tier1Voltage:0.00}V | Low={wp.Tier2DemandWatts:0.0}W@{wp.Tier2Voltage:0.00}V");

                var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
                var ranked = new List<(XeWirelessPowerEntry Entry, Item? Item, float Watts, bool Unwired)>(enrolled.Count);
                for (int i = 0; i < enrolled.Count; i++)
                {
                    var e = enrolled[i];
                    var dev = Entity.FindEntityByID(e.EntityId) as Item;
                    float w = XeWirelessPowerGridService.GetItemInstantWatts(dev);
                    bool unwired = XeWirelessPowerGridService.HasUnwiredSupply(dev);
                    ranked.Add((e, dev, w, unwired));
                }
                ranked.Sort(static (a, b) =>
                {
                    int wCmp = b.Watts.CompareTo(a.Watts);
                    return wCmp != 0 ? wCmp : a.Entry.EntityId.CompareTo(b.Entry.EntityId);
                });
                int topN = Math.Min(25, ranked.Count);
                for (int i = 0; i < topN; i++)
                {
                    var r = ranked[i];
                    string rName = r.Item != null && !r.Item.Removed ? r.Item.Name : "<removed>";
                    sb.AppendLine($"    #{r.Entry.EntityId} \"{rName}\" ({GetDiagRoom(r.Item)}) | Tier={r.Entry.Tier} | Instant={r.Watts:0.0}W | UnwiredSupply={r.Unwired} | Voltage={r.Item?.GetComponent<Powered>()?.Voltage ?? 0f:0.00}V");
                }
                if (ranked.Count > topN)
                {
                    sb.AppendLine($"    ... and {ranked.Count - topN} more enrolled devices");
                }

                // 5) Vanilla PowerContainers (Batteries & Supercapacitors)
                var containers = new List<(Item Item, PowerContainer Comp)>();
                if (Item.ItemList != null)
                {
                    for (int i = 0; i < Item.ItemList.Count; i++)
                    {
                        var it = Item.ItemList[i];
                        if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub) { continue; }
                        if (it.GetComponent<PowerContainer>() is { } pc)
                        {
                            containers.Add((it, pc));
                        }
                    }
                }
                sb.AppendLine($"[Vanilla PowerContainers: {containers.Count}]");
                foreach (var (it, pc) in containers)
                {
                    bool isEnrolled = XeWirelessPowerGridService.IsEnrolled(it.ID, out var pcTier);
                    string enrolledStr = isEnrolled ? $"YES({pcTier})" : "NO";
                    Connection? inConn = FindPowerConnection(it, isOutput: false);
                    Connection? outConn = FindPowerConnection(it, isOutput: true);
                    sb.AppendLine($"  PC #{it.ID} \"{it.Name}\" [{it.Prefab.Identifier}] ({GetDiagRoom(it)}): Charge={pc.Charge:0.0}/{pc.Capacity:0.0} ({pc.ChargePercentage:0.0}%) | RechgSpd={pc.RechargeSpeed:0.0} | MaxOut={pc.MaxOutPut:0.0}W | CurrIn={pc.CurrPowerConsumption:0.0}W | CurrOut={pc.CurrPowerOutput:0.0}W | OutDis={pc.OutputDisabled} | Enrolled={enrolledStr}");
                    sb.AppendLine($"    {FormatConnSummary("power_in", inConn)}");
                    sb.AppendLine($"    {FormatConnSummary("power_out", outConn)}");
                }

                // 6) Vanilla Powered.Grids touching this sub
                var subGrids = new List<GridInfo>();
                if (Powered.Grids != null)
                {
                    foreach (var g in Powered.Grids.Values)
                    {
                        if (g == null || g.Connections == null) { continue; }
                        bool touches = false;
                        for (int c = 0; c < g.Connections.Count; c++)
                        {
                            if (g.Connections[c]?.Item?.Submarine?.ID == subId)
                            {
                                touches = true;
                                break;
                            }
                        }
                        if (touches)
                        {
                            subGrids.Add(g);
                        }
                    }
                }
                totalGrids += subGrids.Count;
                sb.AppendLine($"[Vanilla Powered.Grids: {subGrids.Count}]");
                foreach (var g in subGrids)
                {
                    int jbCount = 0;
                    var highlights = new List<string>();
                    for (int c = 0; c < g.Connections.Count; c++)
                    {
                        var conn = g.Connections[c];
                        var cItem = conn?.Item;
                        if (cItem == null || cItem.Removed) { continue; }
                        if (cItem.HasTag(JunctionBoxTag))
                        {
                            jbCount++;
                        }
                        else if (cItem.GetComponent<Reactor>() != null ||
                                 cItem.GetComponent<PowerContainer>() != null ||
                                 cItem.GetComponent<XeControllerComponent>() != null)
                        {
                            highlights.Add($"{cItem.Name}#{cItem.ID}.{conn!.Name}");
                        }
                    }
                    sb.AppendLine($"  Grid #{g.ID}: Power={g.Power:0.0}W | Load={g.Load:0.0}W | Voltage={g.Voltage:0.000}V | Conns={g.Connections.Count} (JB={jbCount}) | Key=[{string.Join(", ", highlights)}]");
                }
            }

            string logPath = WritePowerDiagLog(sb.ToString());
            int subCount = targetSubs.Count;
            string summary = $"[XE] xe_power_diag complete: Subs={subCount}, Controllers={totalCtrls}, Grids={totalGrids}. Full log written to: {logPath}";
            reply(summary, Color.LightCyan);
        }

        private static bool HasSubmarinePowerInterest(Submarine sub)
        {
            if (XeEnergyPoolService.GetSnapshot(sub.ID).MountedEnergyCellCount > 0) { return true; }
            if (XeWirelessPowerGridService.GetSnapshot(sub.ID).EnrolledCount > 0) { return true; }
            var ctrls = XeNodeRegistry.GetControllers();
            for (int i = 0; i < ctrls.Count; i++)
            {
                if (ctrls[i] != null && !ctrls[i].Removed && ctrls[i].Submarine == sub) { return true; }
            }
            return false;
        }

        private static string GetDiagRoom(Item? item)
        {
            return item?.CurrentHull?.DisplayName?.Value ?? "NoHull";
        }

        private static Connection? FindPowerConnection(Item item, bool isOutput)
        {
            if (item.Connections == null) { return null; }
            for (int i = 0; i < item.Connections.Count; i++)
            {
                var c = item.Connections[i];
                if (c != null && c.IsPower && c.IsOutput == isOutput)
                {
                    return c;
                }
            }
            return null;
        }

        private static string FormatConnSummary(string pinLabel, Connection? conn)
        {
            if (conn == null) { return $"{pinLabel}=<none>"; }
            int wires = conn.Wires?.Count ?? 0;
            string gridText = conn.Grid != null
                ? $"Grid#{conn.Grid.ID}(P={conn.Grid.Power:0}W,L={conn.Grid.Load:0}W,V={conn.Grid.Voltage:0.00}V)"
                : "Grid=<null>";
            var recips = new List<string>();
            if (conn.Recipients != null)
            {
                int lim = Math.Min(8, conn.Recipients.Count);
                for (int i = 0; i < lim; i++)
                {
                    var r = conn.Recipients[i];
                    if (r?.Item != null)
                    {
                        recips.Add($"{r.Item.Name}#{r.Item.ID}.{r.Name}");
                    }
                }
                if (conn.Recipients.Count > lim)
                {
                    recips.Add($"+{conn.Recipients.Count - lim}");
                }
            }
            return $"{pinLabel}: Wires={wires} | {gridText} | Recipients=[{string.Join(", ", recips)}]";
        }

        private static string WritePowerDiagLog(string content)
        {
            _ = content;
            return "(console-only; host disk write disabled)";
        }

        private static void CmdWhere(string[] args, Action<string, Color> reply)
        {
            if (args == null || args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
            {
                reply("[XE] Usage: xe_where <itemIdOrName>", Color.Orange);
                return;
            }

            string query = string.Join(" ", args).Trim();
            bool hasExactPrefab = ItemPrefab.Prefabs.TryGet(query.ToIdentifier(), out var exactPrefab) && exactPrefab != null;
            bool MatchesId(Identifier id)
            {
                if (id.IsEmpty) { return false; }
                if (hasExactPrefab)
                {
                    return id == exactPrefab!.Identifier;
                }
                if (id.Value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
                if (ItemPrefab.Prefabs.TryGet(id, out var pf) && pf?.Name?.Value is { } nm &&
                    nm.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
                return false;
            }

            var linkedContainerIds = new HashSet<ushort>();
            if (Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var hostItem = Item.ItemList[i];
                    if (hostItem == null || hostItem.Removed) { continue; }
                    if (hostItem.GetComponent<XeControllerComponent>() == null) { continue; }
                    var links = XeServices.Network?.GetLinkedContainers(hostItem.ID);
                    if (links == null) { continue; }
                    for (int k = 0; k < links.Count; k++)
                    {
                        linkedContainerIds.Add(links[k]);
                    }
                }
            }

            var allowedSubs = Submarine.MainSub != null ? Submarine.MainSub.GetConnectedSubs() : null;
            var groupCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var cellDetails = new List<string>();
            var ioDetails = new List<string>();
            var ioSlots = new List<XenoEnergistics.Compat.XeExternalStorageSlot>();
            int physLoose = 0;
            int physNested = 0;
            int crewCount = 0;
            int nonPlayerCount = 0;
            int ioOverflowTotal = 0;
            int l1Usable = 0;
            int l1Empty = 0;
            int l2Clean = 0;
            int l2Illicit = 0;

            if (Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var it = Item.ItemList[i];
                    if (it == null || it.Removed || it.Prefab == null) { continue; }

                    bool onPlayerSub = it.Submarine?.Info?.Type == SubmarineType.Player &&
                                       (allowedSubs == null || allowedSubs.Contains(it.Submarine));

                    if (onPlayerSub && it.GetComponent<XeStorageCellComponent>() is { } cellComp)
                    {
                        string cellLabel = $"cell#{it.ID}({it.Prefab.Identifier.Value})";
                        cellComp.Store.CollectDiagnosticLocations(MatchesId, cellLabel, cellDetails, ref l1Usable, ref l1Empty, ref l2Clean, ref l2Illicit);
                    }

                    if (onPlayerSub && XenoEnergistics.Compat.XeExternalStorageRegistry.IsExternalStorageItem(it))
                    {
                        XenoEnergistics.Compat.XeExternalStorageRegistry.CollectSlots(it, ioSlots);
                        for (int s = 0; s < ioSlots.Count; s++)
                        {
                            var slot = ioSlots[s];
                            if (slot.CurrentCount <= 0 || slot.ItemPrefab == null || !MatchesId(slot.ItemPrefab.Identifier))
                            {
                                continue;
                            }
                            ioOverflowTotal += slot.CurrentCount;
                            string room = it.CurrentHull?.DisplayName?.Value ?? it.CurrentHull?.RoomName ?? "Hull?";
                            string compName = slot.SlotHandle?.GetType().Name ?? "slot";
                            ioDetails.Add($"  [IO:{slot.AdapterName}] {room} / {it.Name}#{it.ID} slot#{slot.PhysicalSlotIndex} ({compName}): {slot.ItemPrefab.Identifier.Value} (+{slot.CurrentCount})");
                        }
                    }

                    if (!MatchesId(it.Prefab.Identifier)) { continue; }

                    if (it.ParentInventory?.Owner is Character ownerChar)
                    {
                        if (ownerChar.Submarine?.Info?.Type == SubmarineType.Player ||
                            ownerChar.TeamID == CharacterTeamType.Team1)
                        {
                            crewCount++;
                            string key = $"[CREW] {ownerChar.Name}: {it.Prefab.Identifier.Value}{(it.OrderedToBeIgnored ? " [AI-Lock]" : "")}{(XeVaultSerializer.HasStolenDisplayBadge(it) ? " [Stolen]" : "")}";
                            groupCounts[key] = groupCounts.TryGetValue(key, out int prev) ? prev + 1 : 1;
                        }
                        else
                        {
                            nonPlayerCount++;
                        }
                        continue;
                    }

                    if (!onPlayerSub)
                    {
                        nonPlayerCount++;
                        continue;
                    }

                    bool isNested = it.ParentInventory?.Owner is Item parentItem &&
                                    parentItem.ParentInventory != null;
                    string loc;
                    if (it.ParentInventory?.Owner is Item contItem)
                    {
                        string room = contItem.CurrentHull?.DisplayName?.Value ?? contItem.CurrentHull?.RoomName ?? "Hull?";
                        bool isLinked = linkedContainerIds.Contains(contItem.ID);
                        if (isNested && contItem.ParentInventory?.Owner is Item outerItem)
                        {
                            physNested++;
                            bool outerLinked = linkedContainerIds.Contains(outerItem.ID);
                            loc = $"[NESTED] {room} / {outerItem.Name}#{outerItem.ID}{(outerLinked ? "[XE]" : "")} > {contItem.Name}#{contItem.ID}{(isLinked ? "[XE]" : "")}";
                        }
                        else
                        {
                            physLoose++;
                            loc = $"[CONT] {room} / {contItem.Name}#{contItem.ID}{(isLinked ? "[XE]" : "")}";
                        }
                    }
                    else
                    {
                        physLoose++;
                        string room = it.CurrentHull?.DisplayName?.Value ?? it.CurrentHull?.RoomName ?? "Hull?";
                        loc = $"[FLOOR] {room}";
                    }

                    string flags = (it.OrderedToBeIgnored ? " [AI-Lock]" : "") +
                                   (XeVaultSerializer.HasStolenDisplayBadge(it) ? " [Stolen]" : "") +
                                   (it.SpawnedInNonPlayerOutpostOrSubmarine && !it.AllowSellingIfSpawnedInCurrentOutpost ? " [NoResell]" : "");
                    string fullKey = $"{loc}: {it.Prefab.Identifier.Value}{flags}";
                    groupCounts[fullKey] = groupCounts.TryGetValue(fullKey, out int c) ? c + 1 : 1;
                }
            }

            int totalPlayer = physLoose + physNested + crewCount + ioOverflowTotal + l1Usable + l1Empty + l2Clean + l2Illicit;
            reply($"[XE] Where '{query}' => Total={totalPlayer} (PhysLoose={physLoose}, PhysNested={physNested}, Crew={crewCount}, IO={ioOverflowTotal}, L1Usable={l1Usable}, L1Empty={l1Empty}, L2Clean={l2Clean}, L2Stolen={l2Illicit}) | NonPlayerIgnored={nonPlayerCount}", Color.LightCyan);

            var sortedGroups = groupCounts.OrderByDescending(k => k.Value).Take(30).ToList();
            for (int i = 0; i < sortedGroups.Count; i++)
            {
                reply($"  x{sortedGroups[i].Value} {sortedGroups[i].Key}", Color.LightGray);
            }
            if (groupCounts.Count > sortedGroups.Count)
            {
                reply($"  ... ({groupCounts.Count - sortedGroups.Count} more physical groups)", Color.DarkGray);
            }

            int ioLimit = Math.Min(30, ioDetails.Count);
            for (int i = 0; i < ioLimit; i++)
            {
                reply(ioDetails[i], Color.Khaki);
            }
            if (ioDetails.Count > ioLimit)
            {
                reply($"  ... ({ioDetails.Count - ioLimit} more IO entries)", Color.DarkGray);
            }

            int cellLimit = Math.Min(30, cellDetails.Count);
            for (int i = 0; i < cellLimit; i++)
            {
                reply(cellDetails[i], Color.PaleTurquoise);
            }
            if (cellDetails.Count > cellLimit)
            {
                reply($"  ... ({cellDetails.Count - cellLimit} more cell entries)", Color.DarkGray);
            }
        }

        private static void CmdPurgeMissing(Character? actor, Action<string, Color> reply)
        {
            if (XeServices.Storage is not XeStorageService storage)
            {
                reply("[XE] Storage service unavailable.", Color.Orange);
                return;
            }
            int purged = storage.PurgeAllMissingPrefabsOnPlayerSub(actor?.Submarine);
            reply($"[XE] Purged {purged} missing-mod residual virtual item(s).", purged > 0 ? Color.LightGreen : Color.LightGray);
        }

        private static Character? FindFallbackHumanCharacter()
        {
            if (Character.CharacterList == null) { return null; }
            for (int i = 0; i < Character.CharacterList.Count; i++)
            {
                var c = Character.CharacterList[i];
                if (c != null && !c.Removed && !c.IsDead && c.IsHuman && c.Submarine?.Info?.Type == SubmarineType.Player)
                {
                    return c;
                }
            }
            return null;
        }
    }
}
