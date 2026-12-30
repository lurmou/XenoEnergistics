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
    public static partial class XeConsoleCommands
    {
        private static ushort _stGridId;
        private static ushort _stCtrlId;
        private static ushort _stTermId;
        private static ushort _stDriveId;
        private static ushort _stAssemblerId;
        private static ushort _stDeconId;
        private static ushort _stBridgeId;
        private static ushort _stCabId;
        private static ushort _stRelocCabId;
        private static bool _stPackedSyncFired;
        private static ushort _stPackedCrateId;
        private static ushort _stRedeployedCabId;
        private static ushort _stDispId;
        private static ushort _stDisp2Id;
        private static ushort _stVanillaDispId;
        private static int _stBeforeCraftCount;
        private static int _stBeforeScrapCount;
        private static int _stAutoRuleId;
        private static bool _stDeconQueued;
        private static ushort _stStressTermId;
        private static ushort _stStressDrive1Id;
        private static ushort _stStressDrive2Id;
        private static readonly List<ushort> _stStressCabIds = new();
        private static readonly Identifier SelfTestCraftTarget = new("xe_module_wireless_ap");
        private static readonly Identifier DeconTestTarget = new("wrench");

        public static void ResetSelfTestState()
        {
            _stGridId = 0;
            _stCtrlId = 0;
            _stTermId = 0;
            _stDriveId = 0;
            _stAssemblerId = 0;
            _stDeconId = 0;
            _stBridgeId = 0;
            _stCabId = 0;
            _stRelocCabId = 0;
            _stPackedSyncFired = false;
            _stPackedCrateId = 0;
            _stRedeployedCabId = 0;
            _stDispId = 0;
            _stDisp2Id = 0;
            _stVanillaDispId = 0;
            _stBeforeCraftCount = 0;
            _stBeforeScrapCount = 0;
            _stAutoRuleId = 0;
            _stDeconQueued = false;
            _stStressTermId = 0;
            _stStressDrive1Id = 0;
            _stStressDrive2Id = 0;
            _stStressCabIds.Clear();
        }

        private static void CmdSelfTest(string[] args, Character? actor, Vector2 spawnPos, Action<string, Color> reply)
        {
            string step = (args != null && args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
                ? args[0].Trim().ToLowerInvariant()
                : "setup";

            if (step == "setup")
            {
                if (Entity.Spawner == null)
                {
                    reply("[XE_SELFTEST] FAIL Entity.Spawner unavailable", Color.OrangeRed);
                    return;
                }

                Submarine? sub = (actor?.Submarine?.Info?.Type == SubmarineType.Player)
                    ? actor.Submarine
                    : (GameMain.GameSession?.Submarine ?? Submarine.MainSub);
                if (sub == null || sub.Info.Type != SubmarineType.Player)
                {
                    reply($"[XE_SELFTEST] WAITING_ROUND sub={(sub?.Info.Name ?? "null")} type={(sub?.Info.Type.ToString() ?? "none")}", Color.Yellow);
                    return;
                }

                XeDebugMode.SetEnabled(false);

                // Ensure reactor is powered and fueled
                Item? reactorItem = null;
                Item? targetCab = null;
                var jbPowerConns = new List<Connection>();
                ItemPrefab.Prefabs.TryGet("steel".ToIdentifier(), out var steelPrefab);
                ItemPrefab.Prefabs.TryGet("copper".ToIdentifier(), out var copperPrefab);
                ItemPrefab.Prefabs.TryGet("fpgacircuit".ToIdentifier(), out var fpgaPrefab);

                int CountFreeSlots(Inventory inv)
                {
                    int free = 0;
                    for (int s = 0; s < inv.Capacity; s++)
                    {
                        if (inv.GetItemAt(s) == null) { free++; }
                    }
                    return free;
                }

                int bestCabFree = -1;
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var it = Item.ItemList[i];
                    if (it == null || it.Removed || it.Submarine != sub) { continue; }
                    if (reactorItem == null && it.GetComponent<Reactor>() is { } reactor)
                    {
                        reactorItem = it;
                        reactor.PowerOn = true;
                        reactor.AutoTemp = true;
                        reactor.Temperature = 50f;
                        reactor.FissionRate = 55f;
                        reactor.TargetFissionRate = 55f;
                        reactor.TurbineOutput = 55f;
                        reactor.TargetTurbineOutput = 55f;
                        var rInv = it.GetComponent<ItemContainer>()?.Inventory;
                        if (rInv != null && rInv.IsEmpty() && ItemPrefab.Prefabs.TryGet("fuelrod".ToIdentifier(), out var rodPrefab) && rodPrefab != null)
                        {
                            Entity.Spawner.AddItemToSpawnQueue(rodPrefab, rInv);
                        }
                    }

                    if ((it.HasTag(JunctionBoxTag) || it.GetComponent<Reactor>() != null || it.GetComponent<PowerTransfer>() != null) &&
                        it.Connections != null)
                    {
                        for (int c = 0; c < it.Connections.Count; c++)
                        {
                            var conn = it.Connections[c];
                            int curW = conn?.Wires?.Count ?? 0;
                            if (conn != null && conn.IsPower && curW < conn.MaxWires)
                            {
                                jbPowerConns.Add(conn);
                            }
                        }
                    }

                    if (XeNetworkService.IsDebugAutoMountContainer(it) &&
                        it.GetComponent<ItemContainer>() is { } ic &&
                        ic.Inventory is { } inv &&
                        steelPrefab != null && copperPrefab != null && fpgaPrefab != null &&
                        ic.CanBeContained(steelPrefab) && ic.CanBeContained(copperPrefab) && ic.CanBeContained(fpgaPrefab))
                    {
                        int free = CountFreeSlots(inv);
                        if (free >= 4 && free > bestCabFree)
                        {
                            bestCabFree = free;
                            targetCab = it;
                        }
                    }
                }

                if (jbPowerConns.Count == 0 || targetCab == null)
                {
                    reply($"[XE_SELFTEST] FAIL Missing submarine infrastructure (jbs={jbPowerConns.Count}, cab={(targetCab != null)})", Color.OrangeRed);
                    return;
                }

                _stCtrlId = 0;
                _stTermId = 0;
                _stDriveId = 0;
                _stAssemblerId = 0;
                _stDeconId = 0;
                _stBridgeId = 0;
                _stDispId = 0;
                _stDisp2Id = 0;
                _stVanillaDispId = 0;
                _stGridId = 0;
                _stCabId = targetCab.ID;
                _stRelocCabId = 0;
                _stPackedSyncFired = false;
                _stPackedCrateId = 0;
                _stRedeployedCabId = 0;
                _stBeforeScrapCount = 0;
                _stAutoRuleId = 0;
                _stDeconQueued = false;

                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var it = Item.ItemList[i];
                    if (it != null && !it.Removed && it.Submarine == sub && it.GetComponent<Deconstructor>() != null)
                    {
                        _stDeconId = it.ID;
                        break;
                    }
                }

                jbPowerConns.Sort((a, b) =>
                {
                    int jbCmp = (b.Item.HasTag(JunctionBoxTag) || b.Item.GetComponent<Reactor>() != null ? 1 : 0)
                        .CompareTo(a.Item.HasTag(JunctionBoxTag) || a.Item.GetComponent<Reactor>() != null ? 1 : 0);
                    if (jbCmp != 0) { return jbCmp; }
                    int gCmp = (b.Grid != null ? 1 : 0).CompareTo(a.Grid != null ? 1 : 0);
                    if (gCmp != 0) { return gCmp; }
                    int vCmp = (b.Grid?.Voltage ?? 0f).CompareTo(a.Grid?.Voltage ?? 0f);
                    if (vCmp != 0) { return vCmp; }
                    return (b.MaxWires - (b.Wires?.Count ?? 0)).CompareTo(a.MaxWires - (a.Wires?.Count ?? 0));
                });

                Vector2 anchorPos = jbPowerConns[0].Item.WorldPosition;
                var wireCounts = new Dictionary<Connection, int>();
                Connection PickFreeJbConn()
                {
                    for (int i = 0; i < jbPowerConns.Count; i++)
                    {
                        var c = jbPowerConns[i];
                        int existing = (c.Wires?.Count ?? 0) + wireCounts.GetValueOrDefault(c);
                        if (existing < c.MaxWires)
                        {
                            wireCounts[c] = wireCounts.GetValueOrDefault(c) + 1;
                            return c;
                        }
                    }
                    return jbPowerConns[0];
                }

                static Connection? FindNamedOrFirst(Item it, string exactName, bool powerFallback)
                {
                    if (it.Connections == null) { return null; }
                    for (int i = 0; i < it.Connections.Count; i++)
                    {
                        if (string.Equals(it.Connections[i]?.Name, exactName, StringComparison.OrdinalIgnoreCase))
                        {
                            return it.Connections[i];
                        }
                    }
                    if (powerFallback)
                    {
                        for (int i = 0; i < it.Connections.Count; i++)
                        {
                            if (it.Connections[i]?.IsPower == true) { return it.Connections[i]; }
                        }
                    }
                    return null;
                }

                void ConnectAsyncWire(Connection? a, Connection? b)
                {
                    if (a == null || b == null || Entity.Spawner == null) { return; }
                    if (!ItemPrefab.Prefabs.TryGet("redwire".ToIdentifier(), out var wirePrefab) || wirePrefab == null) { return; }
                    Vector2 localPos = sub != null ? (a.Item.WorldPosition - sub.Position) : a.Item.WorldPosition;
                    Entity.Spawner.AddItemToSpawnQueue(wirePrefab, localPos, sub, onSpawned: wItem =>
                    {
                        var wire = wItem?.GetComponent<Wire>();
                        if (wire == null) { return; }
                        bool syncNet = Authority.IsMultiplayerServer;
                        wire.Connect(a, 0, addNode: true, sendNetworkEvent: syncNet);
                        wire.Connect(b, 1, addNode: true, sendNetworkEvent: syncNet);
                        a.ConnectWire(wire);
                        b.ConnectWire(wire);
                        Powered.ChangedConnections.Add(a);
                        Powered.ChangedConnections.Add(b);
                    });
                }

                void AttachWallSafely(Item it)
                {
                    try
                    {
                        var h = it.GetComponent<Holdable>();
                        if (h != null && it.Submarine != null)
                        {
                            h.AttachToWall();
                        }
                    }
                    catch { }
                }

                var pendingDataChildren = new List<Item>();
                void TryWireDataToController(Item? child)
                {
                    var ctrl = _stCtrlId != 0 ? Entity.FindEntityByID(_stCtrlId) as Item : null;
                    if (ctrl == null)
                    {
                        if (child != null) { pendingDataChildren.Add(child); }
                        return;
                    }
                    var ctrlData = FindNamedOrFirst(ctrl, "xe_data_1", false);
                    if (child != null)
                    {
                        ConnectAsyncWire(ctrlData, FindNamedOrFirst(child, "xe_data_in", false));
                    }
                    for (int i = 0; i < pendingDataChildren.Count; i++)
                    {
                        ConnectAsyncWire(ctrlData, FindNamedOrFirst(pendingDataChildren[i], "xe_data_in", false));
                    }
                    pendingDataChildren.Clear();
                }

                // 1. All-in-One Logistics Host Terminal (Controller + Terminal + 6-Bay Drive + Module/UPS Bay) + Direct Cabinet Link
                if (ItemPrefab.Prefabs.TryGet("xe_terminal".ToIdentifier(), out var termPrefab) && termPrefab != null)
                {
                    QueueSpawnNearActor(termPrefab, actor, anchorPos, new Vector2(0f, 10f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stCtrlId = it.ID;
                        _stTermId = it.ID;
                        ConnectAsyncWire(PickFreeJbConn(), FindNamedOrFirst(it, "power", true));
                        TryWireDataToController(null);
                        XeServices.Network?.TryLinkBusToContainer(it.ID, _stCabId, out _);

                        if (it.GetComponent<ItemContainer>()?.Inventory is { } inv && Entity.Spawner != null)
                        {
                            if (ItemPrefab.Prefabs.TryGet("xe_cell_4k".ToIdentifier(), out var c4k) && c4k != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(c4k, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                            if (ItemPrefab.Prefabs.TryGet("xe_energy_cell_1".ToIdentifier(), out var ec) && ec != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(ec, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                            if (ItemPrefab.Prefabs.TryGet("xe_module_wireless_power".ToIdentifier(), out var wpMod) && wpMod != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(wpMod, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                            if (ItemPrefab.Prefabs.TryGet("xe_module_wireless_ap".ToIdentifier(), out var apMod) && apMod != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(apMod, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                            if (ItemPrefab.Prefabs.TryGet("xe_core_module_2".ToIdentifier(), out var coreMod) && coreMod != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(coreMod, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                            if (ItemPrefab.Prefabs.TryGet("xe_module_wireless_bridge".ToIdentifier(), out var brMod) && brMod != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(brMod, inv, onSpawned: _ =>
                                {
                                    _stBridgeId = it.ID;
                                    XeServices.Network?.MarkTopologyDirty(it.ID);
                                });
                            }
                        }
                    });
                }

                // 2. External Drive with Armory Cell (multi-drive + heterogeneous cell coverage)
                if (ItemPrefab.Prefabs.TryGet("xe_drive".ToIdentifier(), out var drivePrefab) && drivePrefab != null)
                {
                    QueueSpawnNearActor(drivePrefab, actor, anchorPos, new Vector2(150f, 10f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stDriveId = it.ID;
                        ConnectAsyncWire(PickFreeJbConn(), FindNamedOrFirst(it, "power_in", true));
                        TryWireDataToController(it);
                        if (it.GetComponent<ItemContainer>()?.Inventory is { } dInv &&
                            ItemPrefab.Prefabs.TryGet("xe_armory_cell".ToIdentifier(), out var armCell) &&
                            armCell != null && Entity.Spawner != null)
                        {
                            Entity.Spawner.AddItemToSpawnQueue(armCell, dInv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                        }
                    });
                }

                // 3. Auto-Assembler (+ fallback Deconstructor if submarine has none)
                if (ItemPrefab.Prefabs.TryGet("xe_auto_assembler".ToIdentifier(), out var asmPrefab) && asmPrefab != null)
                {
                    QueueSpawnNearActor(asmPrefab, actor, anchorPos, new Vector2(76f, 10f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stAssemblerId = it.ID;
                        ConnectAsyncWire(PickFreeJbConn(), FindNamedOrFirst(it, "power_in", true));
                        TryWireDataToController(it);
                    });
                }
                if (_stDeconId == 0 && ItemPrefab.Prefabs.TryGet("deconstructor".ToIdentifier(), out var deconPrefab) && deconPrefab != null)
                {
                    QueueSpawnNearActor(deconPrefab, actor, anchorPos, new Vector2(120f, -10f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stDeconId = it.ID;
                        ConnectAsyncWire(PickFreeJbConn(), FindNamedOrFirst(it, "power_in", true));
                        XeServices.Network?.MarkNormalMachinesDirty();
                    });
                }

                // 4. 2x1 Adjacent Display Matrix (exact 72px X pitch, identical Y)
                if (ItemPrefab.Prefabs.TryGet("xe_display_panel".ToIdentifier(), out var dispPrefab) && dispPrefab != null)
                {
                    QueueSpawnNearActor(dispPrefab, actor, anchorPos, new Vector2(-108f, 46f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stDispId = it.ID;
                        ConnectAsyncWire(PickFreeJbConn(), FindNamedOrFirst(it, "power_in", true));
                        TryWireDataToController(it);
                        XeDisplayClusterManager.MarkDirty();
                    });
                    QueueSpawnNearActor(dispPrefab, actor, anchorPos, new Vector2(-36f, 46f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stDisp2Id = it.ID;
                        ConnectAsyncWire(PickFreeJbConn(), FindNamedOrFirst(it, "power_in", true));
                        TryWireDataToController(it);
                        XeDisplayClusterManager.MarkDirty();
                    });
                }

                // 5. Vanilla TextDisplay & Empty SteelCabinet (for relocator pack test)
                if (ItemPrefab.Prefabs.TryGet("textdisplay".ToIdentifier(), out var txtPrefab) && txtPrefab != null)
                {
                    QueueSpawnNearActor(txtPrefab, actor, anchorPos, new Vector2(-260f, -60f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stVanillaDispId = it.ID;
                    });
                }
                if (ItemPrefab.Prefabs.TryGet("steelcabinet".ToIdentifier(), out var relocCabPrefab) && relocCabPrefab != null)
                {
                    QueueSpawnNearActor(relocCabPrefab, actor, anchorPos, new Vector2(40f, -15f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWallSafely(it);
                        _stRelocCabId = it.ID;
                    });
                }

                // Seed raw materials + scrap + degraded oxygen tank (condition bucket test)
                var cabInv = targetCab.GetComponent<ItemContainer>()!.Inventory;
                void SpawnMat(string id, int count, float? cond = null)
                {
                    if (!ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var p) || p == null || Entity.Spawner == null) { return; }
                    for (int k = 0; k < count; k++)
                    {
                        Entity.Spawner.AddItemToSpawnQueue(p, cabInv, condition: cond);
                    }
                }
                SpawnMat("steel", 6);
                SpawnMat("copper", 4);
                SpawnMat("fpgacircuit", 4);
                SpawnMat("wificomponent", 2);
                SpawnMat("wrench", 2);
                SpawnMat("scrap", 2);
                if (ItemPrefab.Prefabs.TryGet("oxygentank".ToIdentifier(), out var oxyPrefab) && oxyPrefab != null)
                {
                    float halfCond = oxyPrefab.Health > 0f ? oxyPrefab.Health * 0.45f : 45f;
                    SpawnMat("oxygentank", 1, halfCond);
                }

                reply($"[XE_SELFTEST] SETUP_QUEUED sub={sub.Info.Name} jb={jbPowerConns[0].Item.ID} cab={targetCab.ID}({targetCab.Prefab.Identifier},free={bestCabFree})", Color.Cyan);
                return;
            }

            if (step == "verify")
            {
                var net = XeServices.Network;
                var storage = XeServices.Storage;
                var auto = XeServices.Automation;
                if (net == null || storage == null || auto == null)
                {
                    reply("[XE_SELFTEST] FAIL XE services unavailable", Color.OrangeRed);
                    return;
                }

                if (_stCtrlId != 0 && _stCabId != 0)
                {
                    net.TryLinkBusToContainer(_stCtrlId, _stCabId, out _);
                }

                net.MarkNormalMachinesDirty();
                net.FlushTopologyIfDirty();

                if (_stTermId == 0)
                {
                    reply("[XE_SELFTEST] FAIL Terminal not spawned yet", Color.OrangeRed);
                    return;
                }

                var grid = net.GetGridForEntity(_stTermId);
                if (grid == null || !grid.IsOnline)
                {
                    string reason = grid == null ? "grid=null" : $"status={grid.Status} bw={grid.BandwidthUsed}/{grid.BandwidthMax}";
                    var ctrlItem = Entity.FindEntityByID(_stCtrlId) as Item;
                    var ctrlComp = ctrlItem?.GetComponent<XeControllerComponent>();
                    var pIn = ctrlItem != null ? FindPowerConnection(ctrlItem, isOutput: false) : null;
                    reply($"[XE_SELFTEST] FAIL Grid offline ({reason}, ctrlHasPower={ctrlComp?.HasPower}, ctrlVoltage={ctrlComp?.Voltage:0.00}, pinWires={pIn?.Wires?.Count ?? -1}, pinGridV={pIn?.Grid?.Voltage ?? -1f:0.00})", Color.OrangeRed);
                    return;
                }
                _stGridId = grid.GridId;

                var capBefore = storage.GetGridCapacity(grid.GridId);
                if (capBefore.TotalSlots <= 0 || capBefore.TotalBytes <= 0)
                {
                    reply($"[XE_SELFTEST] FAIL Capacity invalid slots={capBefore.TotalSlots} bytes={capBefore.TotalBytes}", Color.OrangeRed);
                    return;
                }

                var countsBefore = storage.GetUsableItemCountsByIdentifier(grid.GridId);
                int steelBefore = countsBefore.GetValueOrDefault("steel".ToIdentifier());
                int copperBefore = countsBefore.GetValueOrDefault("copper".ToIdentifier());
                int fpgaBefore = countsBefore.GetValueOrDefault("fpgacircuit".ToIdentifier());
                if (steelBefore < 6 || copperBefore < 4 || fpgaBefore < 4)
                {
                    reply($"[XE_SELFTEST] FAIL Seeded materials missing steel={steelBefore} copper={copperBefore} fpga={fpgaBefore}", Color.OrangeRed);
                    return;
                }

                // Exercise Sort + Cabinet->Drive import, Bus/Drive config, Wireless bridge, PowerHub, Condition bucket tracking,
                // PLUS MP server regressions: CanActorAccessBusViaTerminal on linked vanilla cabinet, L2 Vault loaded-weapon roundtrip,
                // Wireless Power enrollment/profile, non-ship display config save, and PackedFixture sync event.
                var stTermItem = Entity.FindEntityByID(_stTermId) as Item;
                bool canAccessCabViaTerminal = false;
                var (importRes, sortRes, busRes, drvRes, brRes, hubRes) = RunWithReachableSelfTestActor(actor, stTermItem, acting =>
                {
                    canAccessCabViaTerminal = acting == null || storage.CanActorAccessBusViaTerminal(acting, _stCabId);
                    var imp = storage.ExecuteImportCabinetsToDrives(acting, _stTermId);
                    var srt = storage.ExecuteSortContainers(acting, _stTermId);
                    var bus = storage.ExecuteUpdateBusConfig(acting, _stCabId, new XeBusConfig
                    {
                        Priority = 3,
                        Role = XeBusRole.Storage,
                        AccessMode = XeAccessMode.ReadWrite,
                        EvictEmptyItems = false,
                        StockQuota = "steel:2"
                    });
                    var drv = _stDriveId != 0
                        ? storage.ExecuteUpdateDriveConfig(acting, _stDriveId, new XeDriveConfig
                        {
                            Priority = 1,
                            AccessMode = XeAccessMode.ReadWrite
                        })
                        : XeCommandResult.Ok(0, string.Empty);
                    var br = _stBridgeId != 0
                        ? net.ExecuteUpdateWirelessBridgeConfig(acting, _stBridgeId, 7)
                        : XeCommandResult.Ok(0, string.Empty);
                    var hub = net.ExecuteUpdatePowerHubMode(acting, _stCtrlId, XePowerHubMode.PeakShave, 0.20f, 0.85f);
                    return (imp, srt, bus, drv, br, hub);
                });

                var countsAfterImport = storage.GetUsableItemCountsByIdentifier(grid.GridId);
                int steelAfterImport = countsAfterImport.GetValueOrDefault("steel".ToIdentifier());
                var capAfterImport = storage.GetGridCapacity(grid.GridId);
                if (!importRes.Success || steelAfterImport != steelBefore || capAfterImport.UsedBytes <= 0)
                {
                    reply($"[XE_SELFTEST] FAIL Import conservation error (ok={importRes.Success}, code={importRes.Code}, msg={importRes.MessageKey}, steel {steelBefore}->{steelAfterImport}, usedB={capAfterImport.UsedBytes})", Color.OrangeRed);
                    return;
                }

                if (!sortRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL SortContainers failed ({sortRes.Code} {sortRes.MessageKey})", Color.OrangeRed);
                    return;
                }
                int degradedOxy = storage.CountItemsMatchingCondition(grid.GridId, "oxygentank".ToIdentifier(), 0f, 0.79f);
                if (degradedOxy < 1)
                {
                    reply($"[XE_SELFTEST] FAIL Condition bucket missed degraded oxygentank (count={degradedOxy})", Color.OrangeRed);
                    return;
                }
                if (!busRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL BusConfig update rejected ({busRes.Code} {busRes.MessageKey})", Color.OrangeRed);
                    return;
                }
                if (_stDriveId != 0 && !drvRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL DriveConfig update rejected ({drvRes.Code} {drvRes.MessageKey})", Color.OrangeRed);
                    return;
                }

                if (_stBridgeId != 0 && !brRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL WirelessBridge config rejected ({brRes.Code} {brRes.MessageKey})", Color.OrangeRed);
                    return;
                }
                if (!hubRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL PowerHub mode update rejected ({hubRes.Code} {hubRes.MessageKey})", Color.OrangeRed);
                    return;
                }
                if (!canAccessCabViaTerminal)
                {
                    reply($"[XE_SELFTEST] FAIL CanActorAccessBusViaTerminal returned false for linked cabinet #{_stCabId}", Color.OrangeRed);
                    return;
                }

                // Verify backpack-carried wireless terminal grants remote bus access (without holding or selecting terminal)
                if (actor?.Inventory != null &&
                    ItemPrefab.Prefabs.TryGet("xe_wireless_terminal".ToIdentifier(), out var wtPrefab) &&
                    wtPrefab != null)
                {
                    Item? prevSel = actor.SelectedItem;
                    actor.SelectedItem = null;
                    var wt = new Item(wtPrefab, actor.Position, actor.Submarine);
                    bool putWt = actor.Inventory.TryPutItem(wt, actor, allowedSlots: CharacterInventory.AnySlot, createNetworkEvent: false);
                    bool viaBackpackWireless = putWt && storage.CanActorAccessBusViaTerminal(actor, _stCabId);
                    actor.Inventory.RemoveItem(wt);
                    wt.Remove();
                    bool withoutTerminalAfter = storage.CanActorAccessBusViaTerminal(actor, _stCabId);
                    actor.SelectedItem = prevSel;
                    if (putWt && (!viaBackpackWireless || withoutTerminalAfter))
                    {
                        reply($"[XE_SELFTEST] FAIL Wireless backpack bus access check failed (withWt={viaBackpackWireless}, withoutWt={withoutTerminalAfter})", Color.OrangeRed);
                        return;
                    }
                }

                // L2 Stateful Vault Loaded-Weapon & ID-Card Server Roundtrip (verifies MP SpawnEntity WriteSpawnData + sub-item + metadata conservation)
                {
                    var subForVault = stTermItem?.Submarine ?? Submarine.MainSub;
                    Vector2 vaultPos = stTermItem?.WorldPosition ?? Vector2.Zero;
                    Vector2 localPos = subForVault != null ? (vaultPos - subForVault.Position) : vaultPos;
                    if (ItemPrefab.Prefabs.TryGet("smg".ToIdentifier(), out var smgPrefab) && smgPrefab != null &&
                        ItemPrefab.Prefabs.TryGet("smgmagazine".ToIdentifier(), out var magPrefab) && magPrefab != null)
                    {
                        var smg = new Item(smgPrefab, localPos, subForVault) { Quality = 2 };
                        var mag = new Item(magPrefab, localPos, subForVault);
                        float expectedMagCond = mag.MaxCondition > 0f ? mag.MaxCondition * 0.6f : 60f;
                        if (mag.MaxCondition > 0f) { mag.Condition = expectedMagCond; }
                        smg.OwnInventory?.TryPutItem(mag, user: null, allowedSlots: null, createNetworkEvent: false);
                        var expectedSmgKey = XenoEnergistics.Storage.XeItemVariantHelper.BuildItemKey(smg, out var smgVarInfo);
                        if (!expectedSmgKey.HasVariant || !smgVarInfo.HasAmmoTelemetry)
                        {
                            smg.Remove();
                            reply($"[XE_SELFTEST] FAIL L2 loaded SMG missing variant/ammo telemetry (variant='{expectedSmgKey.VariantKey}', fill={smgVarInfo.AmmoFillPct})", Color.OrangeRed);
                            return;
                        }

                        if (!storage.TryDepositMachineOutput(grid.GridId, smg, out var depFail))
                        {
                            smg.Remove();
                            reply($"[XE_SELFTEST] FAIL L2 loaded SMG deposit rejected ({depFail})", Color.OrangeRed);
                            return;
                        }
                        storage.FlushTick(0.05f);

                        if (!storage.TryExtractOneForBenchmark(grid.GridId, expectedSmgKey, subForVault, vaultPos, out var restoredSmg, out bool fromVault) ||
                            restoredSmg == null || !fromVault)
                        {
                            reply($"[XE_SELFTEST] FAIL L2 loaded SMG restore failed (restored={restoredSmg != null}, fromVault={fromVault})", Color.OrangeRed);
                            return;
                        }

                        var restoredMag = restoredSmg.OwnInventory?.AllItems.FirstOrDefault(x => x != null && !x.Removed && x.Prefab.Identifier == "smgmagazine");
                        bool magCondOk = restoredMag != null && (restoredMag.MaxCondition <= 0f || Math.Abs(restoredMag.Condition - expectedMagCond) <= 2f);
                        if (restoredSmg.Quality != 2 || restoredMag == null || !magCondOk)
                        {
                            reply($"[XE_SELFTEST] FAIL L2 SMG conservation mismatch (q={restoredSmg.Quality}, mag={restoredMag != null}, cond={restoredMag?.Condition:0.0}/{expectedMagCond:0.0})", Color.OrangeRed);
                            return;
                        }

#if SERVER
                        if (Entity.Spawner != null && Authority.IsMultiplayerServer)
                        {
                            var spawnParentEvt = new EntitySpawner.SpawnEntity(restoredSmg);
                            var spawnChildEvt = new EntitySpawner.SpawnEntity(restoredMag);
                            if (spawnChildEvt.InventoryID != restoredSmg.ID)
                            {
                                reply($"[XE_SELFTEST] FAIL L2 SpawnEntity child InventoryID mismatch ({spawnChildEvt.InventoryID} != {restoredSmg.ID})", Color.OrangeRed);
                                return;
                            }
                            var parentMsg = new Barotrauma.Networking.WriteOnlyMessage();
                            var childMsg = new Barotrauma.Networking.WriteOnlyMessage();
                            Entity.Spawner.ServerEventWrite(parentMsg, null, spawnParentEvt);
                            Entity.Spawner.ServerEventWrite(childMsg, null, spawnChildEvt);
                            if (parentMsg.LengthBytes <= 8 || childMsg.LengthBytes <= 8)
                            {
                                reply($"[XE_SELFTEST] FAIL L2 ServerEventWrite produced empty payload (p={parentMsg.LengthBytes}B, c={childMsg.LengthBytes}B)", Color.OrangeRed);
                                return;
                            }
                        }
#endif
                        Entity.Spawner?.AddItemToRemoveQueue(restoredSmg);
                        storage.FlushTick(0.05f);
                    }
                }

                // Wireless Ship Power Enrollment, Profile Switch & Admin Permission Enforcement Check
                {
                    var wpSub = stTermItem?.Submarine ?? Submarine.MainSub;
                    if (wpSub != null && Item.ItemList != null)
                    {
                        Item? eligibleConsumer = Item.ItemList.FirstOrDefault(it =>
                            it != null && !it.Removed && it.Submarine == wpSub &&
                            XeWirelessPowerGridService.IsEligibleConsumer(it));
                        if (eligibleConsumer != null)
                        {
                            var enrollRes = XeWirelessPowerGridService.ExecuteAction(null, _stCtrlId, eligibleConsumer.ID, XeWirelessPowerAction.ToggleDevice, XePowerPriorityTier.Critical);
                            var profRes = XeWirelessPowerGridService.ExecuteSetProfile(null, _stCtrlId, XePowerGridProfile.Combat);
                            var profBackRes = XeWirelessPowerGridService.ExecuteSetProfile(null, _stCtrlId, XePowerGridProfile.Normal);
                            if (!enrollRes.Success || !profRes.Success || !profBackRes.Success)
                            {
                                reply($"[XE_SELFTEST] FAIL WirelessPower enroll/profile failed (enroll={enrollRes.Code}, prof={profRes.Code}, back={profBackRes.Code})", Color.OrangeRed);
                                return;
                            }
                        }

                        if (actor != null && stTermItem?.GetComponent<XeControllerComponent>() is { } wpCtrl)
                        {
                            string origAdmin = wpCtrl.AdminIdTags;
                            bool prevDbg = XeDebugMode.Enabled;
                            try
                            {
                                XeDebugMode.SetEnabled(false);
                                wpCtrl.AdminIdTags = "id_xe_selftest_nonexistent_role";
                                net.MarkTopologyDirty(_stCtrlId);
                                net.FlushTopologyIfDirty();
                                var deniedRes = XeWirelessPowerGridService.ExecuteSetProfile(actor, _stCtrlId, XePowerGridProfile.SilentRunning);
                                if (deniedRes.Success || deniedRes.Code != XeResultCode.PermissionDenied)
                                {
                                    reply($"[XE_SELFTEST] FAIL WirelessPower admin guard did not deny unauthorized actor (ok={deniedRes.Success}, code={deniedRes.Code})", Color.OrangeRed);
                                    return;
                                }
                            }
                            finally
                            {
                                wpCtrl.AdminIdTags = origAdmin;
                                XeDebugMode.SetEnabled(prevDbg);
                                net.MarkTopologyDirty(_stCtrlId);
                                net.FlushTopologyIfDirty();
                            }
                        }
                    }
                }

                // Real-engine placed toxcabinet (id_captain,id_medic) ID-lock + AllowLockedAutomation opt-in check
                if (ItemPrefab.Prefabs.TryGet("huskeggs".ToIdentifier(), out var eggPf) && ItemPrefab.Prefabs.TryGet("mediumsteelcabinet".ToIdentifier(), out var dstPf)) {
                    bool prevDbg = XeDebugMode.Enabled; XeDebugMode.SetEnabled(false);
                    var subT = stTermItem?.Submarine ?? Submarine.MainSub; Vector2 posT = stTermItem?.Position ?? Vector2.Zero;
                    var tox = Item.ItemList?.FirstOrDefault(it => !it.Removed && it.Submarine == subT && it.Prefab?.Identifier == "toxcabinet" && XePermissionGuard.HasJobOrNonPlainIdCardLock(it.GetComponent<ItemContainer>()));
                    bool spawnedTox = tox == null && ItemPrefab.Prefabs.TryGet("toxcabinet".ToIdentifier(), out _);
                    if (spawnedTox && ItemPrefab.Prefabs.TryGet("toxcabinet".ToIdentifier(), out var toxPf2)) { tox = new Item(toxPf2, posT, subT); tox.GetComponent<ItemContainer>()!.RequiredItems[RelatedItem.RelationType.Picked] = new List<RelatedItem> { new RelatedItem(new[] { "id_captain".ToIdentifier(), "id_medic".ToIdentifier() }, Array.Empty<Identifier>()) }; }
                    var dst = new Item(dstPf, posT, subT); var egg = new Item(eggPf, posT, subT);
                    var origBuses = tox != null ? net.GetBusesForContainer(tox.ID) : Array.Empty<ushort>(); bool wasLinked = origBuses.Count > 0;
                    var origCfg = tox != null && wasLinked ? (Entity.FindEntityByID(origBuses[0]) as Item)?.GetComponent<XeControllerComponent>()?.GetCabinetConfig(tox.ID)?.Clone() : null;
                    try {
                        var toxIc = tox?.GetComponent<ItemContainer>(); var dstInv = dst.GetComponent<ItemContainer>()?.Inventory;
                        bool hasLock = toxIc != null && XePermissionGuard.HasJobOrNonPlainIdCardLock(toxIc), putOk = toxIc?.Inventory?.TryPutItem(egg, null, null, false) == true, linkedTox = tox != null && (wasLinked || net.TryLinkBusToContainer(grid.ControllerId, tox.ID, out _)); net.FlushTopologyIfDirty();
                        var eggReq = new[] { new XeMachinePullRequest { AcceptedIdentifiers = new[] { "huskeggs".ToIdentifier() }, Amount = 1, MinCondition = 0f, MaxCondition = 1f } };
                        if (tox != null && linkedTox) { storage.ExecuteUpdateBusConfig(null, tox.ID, new XeBusConfig { Role = XeBusRole.Storage, AccessMode = XeAccessMode.ReadWrite, AllowLockedAutomation = false }); }
                        bool pulled0 = linkedTox && dstInv != null && storage.TryPullItemsForMachine(grid.GridId, eggReq, dstInv, out int mv0, out _) && mv0 == 1, defaultOk = Authority.IsSingleplayer ? pulled0 : (!pulled0 && storage.LastPullFailedDueToLockedContainer), optInOk = true;
                        if (!Authority.IsSingleplayer && tox != null && toxIc != null && dstInv != null && linkedTox) { storage.ExecuteUpdateBusConfig(null, tox.ID, new XeBusConfig { Role = XeBusRole.Storage, AccessMode = XeAccessMode.ReadWrite, AllowLockedAutomation = true }); optInOk = XePermissionGuard.CanAccessContainer(toxIc, null, true) && storage.TryPullItemsForMachine(grid.GridId, eggReq, dstInv, out int mv1, out _) && mv1 == 1; }
                        if (!hasLock || !putOk || !defaultOk || !optInOk) { reply($"[XE_SELFTEST] FAIL toxcabinet check (spawned={spawnedTox}, hasLock={hasLock}, put={putOk}, defaultOk={defaultOk}, optInOk={optInOk}, reason={storage.LastPullFailureReason})", Color.OrangeRed); return; }
                    } finally { if (tox != null && wasLinked && origCfg != null) { storage.ExecuteUpdateBusConfig(null, tox.ID, origCfg); } else if (tox != null && !wasLinked) { net.TryUnlinkBusFromContainer(grid.ControllerId, tox.ID); } egg.Remove(); dst.Remove(); if (spawnedTox) { tox?.Remove(); } XeDebugMode.SetEnabled(prevDbg); net.FlushTopologyIfDirty(); }
                }

                // 2x1 Display Cluster Merge + RemoteSwitch + Signal Outputs + HUD Telemetry Snapshot
                XeDisplayClusterManager.MarkDirty();
                var dispCluster = XeDisplayClusterManager.GetClusterForPanel(_stDispId);
                if (dispCluster == null || dispCluster.TilesWide != 2 || dispCluster.TilesHigh != 1 || dispCluster.LogicalCols != 2)
                {
                    reply($"[XE_SELFTEST] FAIL 2x1 DisplayCluster did not merge (wide={dispCluster?.TilesWide}, high={dispCluster?.TilesHigh}, cols={dispCluster?.LogicalCols})", Color.OrangeRed); return; }
                ushort interactPanelId = _stDisp2Id != 0 ? _stDisp2Id : _stDispId;
                var dispCfg = new XeDisplayConfig
                {
                    DisplayName = string.Empty,
                    Theme = XeDisplayTheme.DeepSea,
                    Widgets = new List<XeDisplayWidgetConfig>
                    {
                        new() { Id = "sw1", Type = XeDisplayWidgetType.RemoteSwitch, SwitchChannel = 1, Col = 0, Row = 0, ColSpan = 1, RowSpan = 1 },
                        new() { Id = "st2", Type = XeDisplayWidgetType.ItemStock, TargetItemId = "steel", Threshold = 4, SignalOutputChannel = 2, SignalOutputMode = XeEmitterOutputMode.AboveOrEqual, Col = 1, Row = 0, ColSpan = 1, RowSpan = 1 }
                    }
                };
                var masterDispItem = Entity.FindEntityByID(dispCluster.MasterEntityId) as Item;
                var panel2Item = Entity.FindEntityByID(interactPanelId) as Item;
                // On headless DedicatedServer, the fallback AI crewman may wander >320px away during the 5s spawn delay;
                // pass actor when within reach (e.g., real player in SP/MP), otherwise run as server authority (null).
                Character? dispActor = (actor != null && panel2Item != null && Vector2.Distance(actor.WorldPosition, panel2Item.WorldPosition) <= 280f)
                    ? actor
                    : null;
                // Verify non-ship item ("fulguriumfuelrod") persists cleanly across save before applying final cluster config
                var nonShipCfg = new XeDisplayConfig
                {
                    DisplayName = string.Empty,
                    Theme = XeDisplayTheme.DeepSea,
                    Widgets = new List<XeDisplayWidgetConfig>
                    {
                        new() { Id = "ns1", Type = XeDisplayWidgetType.ItemStock, TargetItemId = "fulguriumfuelrod", Threshold = 2, Col = 0, Row = 0, ColSpan = 1, RowSpan = 1 }
                    }
                };
                var nonShipRes = net.ExecuteUpdateDisplayConfig(dispActor, interactPanelId, nonShipCfg);
                var savedNonShipSnap = masterDispItem?.GetComponent<XeDisplayPanelComponent>()?.GetConfigSnapshot();
                if (!nonShipRes.Success || savedNonShipSnap == null || !savedNonShipSnap.Widgets.Any(w => w.TargetItemId == "fulguriumfuelrod"))
                {
                    reply($"[XE_SELFTEST] FAIL Non-ship display item config did not persist (ok={nonShipRes.Success})", Color.OrangeRed);
                    return;
                }
                var dispCfgRes = net.ExecuteUpdateDisplayConfig(dispActor, interactPanelId, dispCfg);
                if (!dispCfgRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL DisplayConfig update rejected ({dispCfgRes.Code} {dispCfgRes.MessageKey})", Color.OrangeRed);
                    return;
                }
                var swOnRes = net.ExecuteToggleDisplaySwitch(dispActor, interactPanelId, 1, true);
                var masterDispComp = masterDispItem?.GetComponent<XeDisplayPanelComponent>();
                Connection? sig1 = masterDispItem?.Connections?.FirstOrDefault(c => c != null && c.Name == "signal_out_1");
                Connection? sig2 = masterDispItem?.Connections?.FirstOrDefault(c => c != null && c.Name == "signal_out_2");
                if (!swOnRes.Success || masterDispComp == null || !masterDispComp.Switch1State ||
                    sig1?.LastSentSignal.value != "1" || sig2?.LastSentSignal.value != "1")
                {
                    reply($"[XE_SELFTEST] FAIL Switch/Emitter signal mismatch (sw1={masterDispComp?.Switch1State}, s1={sig1?.LastSentSignal.value}, s2={sig2?.LastSentSignal.value})", Color.OrangeRed);
                    return;
                }
                _ = net.ExecuteToggleDisplaySwitch(dispActor, interactPanelId, 1, false);
                if (masterDispComp.Switch1State || sig1?.LastSentSignal.value != "0")
                {
                    reply($"[XE_SELFTEST] FAIL Switch OFF failed (sw1={masterDispComp.Switch1State}, s1={sig1?.LastSentSignal.value})", Color.OrangeRed);
                    return;
                }
                _ = net.ExecuteToggleDisplaySwitch(dispActor, interactPanelId, 1, true);

                var hudSub = (Entity.FindEntityByID(_stTermId) as Item)?.Submarine ?? Submarine.MainSub;
                var hudSnap = XeDisplayTelemetryService.BuildSnapshotForSubmarine(hudSub, new[] { "steel" });
                if (!hudSnap.GridOnline || hudSnap.EnergyCapacityWMin <= 0f || !hudSnap.Items.Any(s => s.ItemId == "steel" && s.UsableCount >= 6))
                {
                    reply($"[XE_SELFTEST] FAIL HUD telemetry snapshot incomplete (online={hudSnap.GridOnline}, eCap={hudSnap.EnergyCapacityWMin}, items={hudSnap.Items.Count})", Color.OrangeRed);
                    return;
                }

                // Vanilla TextDisplay Sync
                if (_stVanillaDispId != 0 && Entity.FindEntityByID(_stVanillaDispId) is Item vanillaDispItem)
                {
                    Character? vActor = (actor != null && Vector2.Distance(actor.WorldPosition, vanillaDispItem.WorldPosition) <= 280f)
                        ? actor
                        : null;
                    var vRes = XeVanillaDisplayService.ExecuteBindOrUnbind(vActor, _stVanillaDispId, unbind: false, new XeVanillaDisplayBinding
                    {
                        DisplayItemId = _stVanillaDispId,
                        TargetItemId = "steel",
                        LowThreshold = 2,
                        Format = XeVanillaDisplayFormat.NameAndCount
                    });
                    if (!vRes.Success)
                    {
                        reply($"[XE_SELFTEST] FAIL VanillaDisplay bind failed ({vRes.Code} {vRes.MessageKey})", Color.OrangeRed);
                        return;
                    }
                    XeVanillaDisplayService.Tick(2.5f);
                    string? vText = vanillaDispItem.GetComponent<ItemLabel>()?.Text;
                    if (string.IsNullOrWhiteSpace(vText) || !vText.Contains(steelAfterImport.ToString()))
                    {
                        reply($"[XE_SELFTEST] FAIL VanillaDisplay did not render count (text='{vText}')", Color.OrangeRed);
                        return;
                    }
                }

                // Relocator Pack Fixture Test (also verifies MP PackedFixtureSync fires on real EntitySpawner spawn)
                if (_stRelocCabId != 0)
                {
                    if (Entity.FindEntityByID(_stRelocCabId) is not Item relocItem || relocItem.Removed)
                    {
                        reply($"[XE_SELFTEST] FAIL Relocator target item #{_stRelocCabId} missing before pack", Color.OrangeRed);
                        return;
                    }
                    Character? relocActor = (actor != null && Vector2.Distance(actor.WorldPosition, relocItem.WorldPosition) <= 190f)
                        ? actor
                        : null;
                    _stPackedSyncFired = false;
                    _stPackedCrateId = 0;
                    void OnPackedSync(ushort id, XePackedFixtureComponent c)
                    {
                        if (c.TargetPrefabId == "steelcabinet")
                        {
                            _stPackedSyncFired = true;
                            _stPackedCrateId = id;
                        }
                    }
                    XeFixtureRelocatorService.OnPackedFixtureSynced += OnPackedSync;
                    try
                    {
                        var packRes = XeFixtureRelocatorService.ExecutePackFixture(relocActor, _stRelocCabId);
                        if (!packRes.Success)
                        {
                            reply($"[XE_SELFTEST] FAIL Relocator pack failed ({packRes.Code} {packRes.MessageKey})", Color.OrangeRed);
                            return;
                        }
                        Entity.Spawner?.Update(createNetworkEvents: true);
                    }
                    finally
                    {
                        XeFixtureRelocatorService.OnPackedFixtureSynced -= OnPackedSync;
                    }

                    if (!_stPackedSyncFired || _stPackedCrateId == 0)
                    {
                        reply($"[XE_SELFTEST] FAIL PackedFixtureSync event did not fire after pack spawn (fired={_stPackedSyncFired}, crateId={_stPackedCrateId})", Color.OrangeRed);
                        return;
                    }

                    // Redeploy packed fixture onto a genuinely clear hull wall spot and verify Holdable.Attached + MP sync path
                    if (actor != null &&
                        Entity.FindEntityByID(_stPackedCrateId) is Item packedCrate &&
                        !packedCrate.Removed &&
                        ItemPrefab.Prefabs.TryGet("steelcabinet".ToIdentifier(), out var redeployPrefab) &&
                        redeployPrefab != null)
                    {
                        Vector2 deployPos = actor.WorldPosition;
                        bool foundClearSpot = false;
                        bool prevDbg = XeDebugMode.Enabled;
                        try
                        {
                            // Scan player submarine hulls at vertical center (actor feet are near the floor, so tall cabinets need hull mid-Y)
                            var subHulls = Hull.HullList?.Where(h => h != null && h.Submarine == actor.Submarine && h.Rect.Height >= 110).ToList();
                            if (subHulls != null)
                            {
                                XeDebugMode.SetEnabled(true);
                                for (int hi = 0; hi < subHulls.Count && !foundClearSpot; hi++)
                                {
                                    var h = subHulls[hi];
                                    float midY = h.WorldRect.Y - (h.WorldRect.Height * 0.5f);
                                    for (float x = h.WorldRect.X + 48f; x <= h.WorldRect.Right - 48f; x += 24f)
                                    {
                                        var cand = new Vector2(x, midY);
                                        if (XeFixtureRelocatorService.EvaluateDeployPlacement(actor, redeployPrefab, 0.5f, cand, packedCrate.ID).IsValid)
                                        {
                                            deployPos = cand;
                                            foundClearSpot = true;
                                            break;
                                        }
                                    }
                                }
                            }
                            if (!foundClearSpot)
                            {
                                reply("[XE_SELFTEST] FAIL Could not find clear wall position on submarine for relocator deploy", Color.OrangeRed);
                                return;
                            }
                            int cabCountBeforeDeploy = Item.ItemList?.Count(it => it != null && !it.Removed && it.Prefab.Identifier == "steelcabinet") ?? 0;
                            var deployRes = XeFixtureRelocatorService.ExecuteDeployFixture(actor, packedCrate.ID, deployPos, flippedX: true);
                            if (!deployRes.Success)
                            {
                                reply($"[XE_SELFTEST] FAIL Relocator deploy failed ({deployRes.Code} {deployRes.MessageKey})", Color.OrangeRed);
                                return;
                            }
                            Entity.Spawner?.Update(createNetworkEvents: true);
                            var redeployed = Item.ItemList?
                                .Where(it => it != null && !it.Removed && it.Prefab.Identifier == "steelcabinet")
                                .OrderByDescending(it => it.ID)
                                .FirstOrDefault();
                            int cabCountAfterDeploy = Item.ItemList?.Count(it => it != null && !it.Removed && it.Prefab.Identifier == "steelcabinet") ?? 0;
                            if (cabCountAfterDeploy <= cabCountBeforeDeploy || redeployed == null || !redeployed.FlippedX)
                            {
                                reply($"[XE_SELFTEST] FAIL Relocator redeploy verification failed (count {cabCountBeforeDeploy}->{cabCountAfterDeploy}, flipped={redeployed?.FlippedX})", Color.OrangeRed);
                                return;
                            }
                            _stRedeployedCabId = redeployed.ID;
                        }
                        finally
                        {
                            XeDebugMode.SetEnabled(prevDbg);
                        }
                    }
                }

                // AutoRule Upsert + Readback (run with debug access or actor at terminal so random bot drift cannot flake OutOfRange)
                bool prevAutoDbg = XeDebugMode.Enabled;
                XeNetAutoRuleUpdateRequest upsertReq = new XeNetAutoRuleUpdateRequest
                {
                    TerminalId = _stTermId,
                    Action = XeAutoRuleAction.Upsert,
                    Kind = XeAutoRuleKind.MaintainStock,
                    TargetIdentifier = "steel".ToIdentifier(),
                    TargetCount = 4,
                    TriggerBelow = 2,
                    Enabled = true
                };
                XeCommandResult ruleRes;
                try
                {
                    XeDebugMode.SetEnabled(true);
                    ruleRes = auto.ExecuteAutoRuleUpdate(actor, upsertReq);
                }
                finally
                {
                    XeDebugMode.SetEnabled(prevAutoDbg);
                }
                if (!ruleRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL AutoRule upsert rejected ({ruleRes.Code} {ruleRes.MessageKey})", Color.OrangeRed);
                    return;
                }
                var autoState = auto.BuildAutomationState(_stTermId);
                var createdRule = autoState.AutoRules?.FirstOrDefault(r => r.TargetIdentifier == "steel") ?? default;
                if (createdRule.RuleId <= 0)
                {
                    reply("[XE_SELFTEST] FAIL AutoRule missing in BuildAutomationState", Color.OrangeRed);
                    return;
                }
                _stAutoRuleId = createdRule.RuleId;

                // Queue real craft job (recursive enabled) + real deconstruct job
                _stBeforeCraftCount = countsAfterImport.GetValueOrDefault(SelfTestCraftTarget);
                _stBeforeScrapCount = countsAfterImport.GetValueOrDefault(DeconTestTarget);
                var specs = XeRecipeCatalog.GetSpecsForTarget(SelfTestCraftTarget);
                if (specs.Count == 0)
                {
                    reply($"[XE_SELFTEST] FAIL No recipe found for {SelfTestCraftTarget}", Color.OrangeRed);
                    return;
                }

                var craftRes = auto.ExecuteCraftOrder(actor, _stTermId, specs[0].RecipeHash, SelfTestCraftTarget, 1, autoCraftSubItems: true);
                if (!craftRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL Craft order rejected: {craftRes.Code} {craftRes.MessageKey}", Color.OrangeRed);
                    return;
                }

                if (grid.OnlineDeconstructorIds.Count > 0 && _stBeforeScrapCount >= 1)
                {
                    var deconKey = new XeItemKey(DeconTestTarget, 0);
                    var deconRes = auto.ExecuteDeconstructOrder(actor, _stTermId, deconKey, 1);
                    if (!deconRes.Success)
                    {
                        var agg = storage.GetAggregatedEntries(grid.GridId)
                            .Where(e => e.Key.Identifier == DeconTestTarget)
                            .Select(e => $"q={e.Key.Quality}:u={e.UsableCount}/d={e.DegradedCount}");
                        reply($"[XE_SELFTEST] FAIL Deconstruct order rejected: {deconRes.Code} {deconRes.MessageKey} (safe={storage.GetSafeDeconstructableCount(grid.GridId, deconKey)}, agg=[{string.Join(",", agg)}])", Color.OrangeRed);
                        return;
                    }
                    _stDeconQueued = true;
                }

                // Verify new 1x1 machines (xe_auto_medical_assembler & xe_auto_deconstructor) prefabs & xe_drive cabinet storage + weapon variant split
                if (!ItemPrefab.Prefabs.TryGet("xe_auto_medical_assembler".ToIdentifier(), out var medAsmPf) || medAsmPf == null ||
                    !ItemPrefab.Prefabs.TryGet("xe_auto_deconstructor".ToIdentifier(), out var autoDeconPf) || autoDeconPf == null)
                {
                    reply("[XE_SELFTEST] FAIL New machine prefabs (xe_auto_medical_assembler / xe_auto_deconstructor) missing", Color.OrangeRed);
                    return;
                }
                if (ItemPrefab.Prefabs.TryGet("xe_drive".ToIdentifier(), out var drivePf) && drivePf != null)
                {
                    if (!drivePf.Tags.Contains("smallitem".ToIdentifier()) || !storage.CanGridPotentiallyStorePrefab(grid.GridId, drivePf))
                    {
                        reply("[XE_SELFTEST] FAIL xe_drive must carry smallitem tag and be storable in linked physical cabinets", Color.OrangeRed);
                        return;
                    }
                }
                if (ItemPrefab.Prefabs.TryGet("shotgun".ToIdentifier(), out var sgPf) && sgPf != null &&
                    ItemPrefab.Prefabs.TryGet("shotgunshell".ToIdentifier(), out var shellPf) && shellPf != null &&
                    Entity.FindEntityByID(_stTermId) is Item varTerm && varTerm.Submarine != null)
                {
                    Vector2 lpos = varTerm.Position;
                    var sgEmpty = new Item(sgPf, lpos, varTerm.Submarine);
                    var sgLoaded = new Item(sgPf, lpos, varTerm.Submarine);
                    for (int sh = 0; sh < 4; sh++)
                    {
                        var shell = new Item(shellPf, lpos, varTerm.Submarine);
                        sgLoaded.OwnInventory?.TryPutItem(shell, null, null, createNetworkEvent: false);
                    }
                    var kEmpty = XenoEnergistics.Storage.XeItemVariantHelper.BuildItemKey(sgEmpty, out var emptyVi);
                    var kLoaded = XenoEnergistics.Storage.XeItemVariantHelper.BuildItemKey(sgLoaded, out var loadedVi);
                    bool depE = storage.TryDepositMachineOutput(grid.GridId, sgEmpty, out _);
                    bool depL = storage.TryDepositMachineOutput(grid.GridId, sgLoaded, out _);
                    storage.FlushTick(0.05f);
                    var sgEntries = storage.GetAggregatedEntries(grid.GridId).Where(e => e.Key.Identifier == "shotgun").ToList();
                    bool hasDistinct = depE && depL && !kEmpty.HasVariant && kLoaded.HasVariant &&
                                       loadedVi.AmmoCount == 4 && loadedVi.AmmoCapacity >= 4 &&
                                       sgEntries.Any(e => e.Key == kEmpty) && sgEntries.Any(e => e.Key == kLoaded && e.AmmoCount == 4);
                    // Clean up test shotguns
                    if (storage.TryExtractOneForBenchmark(grid.GridId, kEmpty, varTerm.Submarine, varTerm.WorldPosition, out var exE, out _)) { exE?.Remove(); }
                    if (storage.TryExtractOneForBenchmark(grid.GridId, kLoaded, varTerm.Submarine, varTerm.WorldPosition, out var exL, out _))
                    {
                        if (exL != null)
                        {
                            var subs = new List<Item>();
                            XenoEnergistics.Storage.XeVaultSerializer.CollectSubItemsPostOrder(exL, subs);
                            foreach (var s in subs) { s.Remove(); }
                            exL.Remove();
                        }
                    }
                    storage.FlushTick(0.05f);
                    if (!hasDistinct)
                    {
                        reply($"[XE_SELFTEST] FAIL Weapon variant split failed (depE={depE}, depL={depL}, kE='{kEmpty.VariantKey}', kL='{kLoaded.VariantKey}', ammo={loadedVi.AmmoCount}/{loadedVi.AmmoCapacity}, entries={sgEntries.Count})", Color.OrangeRed);
                        return;
                    }
                }

                reply($"[XE_SELFTEST] VERIFY_STAGE1_OK grid={grid.GridId} steel={steelAfterImport} bytes={capAfterImport.UsedBytes}/{capAfterImport.TotalBytes} craft={SelfTestCraftTarget} decon={_stDeconQueued} cluster=2x1", Color.LightGreen);
                return;
            }

            if (step == "verify_craft")
            {
                var net = XeServices.Network;
                var storage = XeServices.Storage;
                var auto = XeServices.Automation;
                if (net == null || storage == null || auto == null || _stGridId == 0)
                {
                    reply("[XE_SELFTEST] FAIL State not initialized", Color.OrangeRed);
                    return;
                }

                int activeJobs = auto.GetActiveJobCount(_stGridId);
                if (activeJobs > 0)
                {
                    var diag = string.Join("; ", auto.GetActiveJobDiagnostics(_stGridId));
                    reply($"[XE_SELFTEST] PENDING jobs={activeJobs} diag=[{diag}]", Color.Yellow);
                    return;
                }

                var counts = storage.GetUsableItemCountsByIdentifier(_stGridId);
                int afterCount = counts.GetValueOrDefault(SelfTestCraftTarget);
                if (afterCount < _stBeforeCraftCount + 1)
                {
                    var diag = string.Join("; ", auto.GetActiveJobDiagnostics(_stGridId));
                    reply($"[XE_SELFTEST] FAIL Craft output missing before={_stBeforeCraftCount} after={afterCount} diag=[{diag}]", Color.OrangeRed);
                    return;
                }

                if (_stDeconQueued)
                {
                    int afterDeconTarget = counts.GetValueOrDefault(DeconTestTarget);
                    if (afterDeconTarget > _stBeforeScrapCount - 1)
                    {
                        reply($"[XE_SELFTEST] FAIL Deconstruct did not consume {DeconTestTarget} before={_stBeforeScrapCount} after={afterDeconTarget}", Color.OrangeRed);
                        return;
                    }
                }

                if (_stRelocCabId != 0)
                {
                    bool redeployedAlive = _stRedeployedCabId != 0 &&
                                           Entity.FindEntityByID(_stRedeployedCabId) is Item rd &&
                                           !rd.Removed;
                    var packedItems = Item.ItemList != null
                        ? Item.ItemList.Where(it => it != null && !it.Removed && it.GetComponent<XePackedFixtureComponent>() != null).ToList()
                        : new List<Item>();
                    int vaultPacked = counts.GetValueOrDefault("xe_packed_fixture".ToIdentifier());
                    bool foundPacked = redeployedAlive ||
                                       packedItems.Any(it => it.GetComponent<XePackedFixtureComponent>()?.TargetPrefabId == "steelcabinet") ||
                                       vaultPacked >= 1;
                    if (!foundPacked)
                    {
                        string pDiag = string.Join(",", packedItems.Select(p => $"{p.ID}:{p.GetComponent<XePackedFixtureComponent>()?.TargetPrefabId ?? "null"}"));
                        reply($"[XE_SELFTEST] FAIL Relocator packed/redeployed fixture missing (relocId={_stRelocCabId}, redeployed={_stRedeployedCabId}, vault={vaultPacked}, packed=[{pDiag}])", Color.OrangeRed);
                        return;
                    }
                }

                if (_stAutoRuleId > 0)
                {
                    _ = auto.ExecuteAutoRuleUpdate(actor, new XeNetAutoRuleUpdateRequest
                    {
                        TerminalId = _stTermId,
                        Action = XeAutoRuleAction.Remove,
                        RuleId = _stAutoRuleId
                    });
                }

                int subId = (Entity.FindEntityByID(_stTermId) as Item)?.Submarine?.ID ?? (Submarine.MainSub?.ID ?? 0);
                var energy = XeEnergyPoolService.GetSnapshot(subId);
                if (energy.CapacityWMin <= 0f)
                {
                    reply($"[XE_SELFTEST] FAIL EnergyPool capacity is 0 on sub {subId}", Color.OrangeRed);
                    return;
                }

                if (Entity.FindEntityByID(_stDispId) is Item dispItem && !dispItem.Removed)
                {
                    var snap = XeDisplayTelemetryService.BuildSnapshotForMasterPanel(dispItem);
                    if (!snap.GridOnline)
                    {
                        reply("[XE_SELFTEST] FAIL Display telemetry reports offline", Color.OrangeRed);
                        return;
                    }
                }

                // AshnakAGQ Report B E2E: Self-healing link rehydration after dropped linkedTo + explicit unlink persistence.
                string rehydrateTag = "skip";
                if (net is XeNetworkService xeNet &&
                    _stCtrlId != 0 &&
                    _stCabId != 0 &&
                    Entity.FindEntityByID(_stCtrlId) is Item stCtrlItem &&
                    !stCtrlItem.Removed &&
                    stCtrlItem.GetComponent<XeControllerComponent>() is { } stHostCtrl &&
                    Entity.FindEntityByID(_stCabId) is Item stCabItem &&
                    !stCabItem.Removed)
                {
                    var prevCabCfg = stHostCtrl.GetCabinetConfig(_stCabId);
                    var probeCfg = new XeBusConfig
                    {
                        Priority = 3,
                        AllowTags = "medical",
                        KeepList = "bandage:2"
                    };
                    stHostCtrl.SetCabinetConfig(_stCabId, probeCfg);

                    // Simulate vanilla SaveLinkedEntities or another mod dropping native linkedTo while rules remain saved.
                    stCtrlItem.RemoveLinked(stCabItem);
                    xeNet.Reset();
                    xeNet.FlushTopologyIfDirty();

                    var restoredCfg = stHostCtrl.GetCabinetConfig(_stCabId);
                    bool rehydratedOk =
                        stCtrlItem.linkedTo.Contains(stCabItem) &&
                        xeNet.IsContainerManaged(_stCabId) &&
                        restoredCfg.Priority == 3 &&
                        restoredCfg.AllowTags == "medical" &&
                        restoredCfg.KeepList == "bandage:2";
                    if (!rehydratedOk)
                    {
                        reply($"[XE_SELFTEST] FAIL AshnakAGQ rehydration failed (linked={stCtrlItem.linkedTo.Contains(stCabItem)}, managed={xeNet.IsContainerManaged(_stCabId)}, pri={restoredCfg.Priority}, allow='{restoredCfg.AllowTags}', keep='{restoredCfg.KeepList}')", Color.OrangeRed);
                        return;
                    }

                    // Explicit user unlink must NEVER be falsely auto-relinked on next reset/hydration.
                    bool unlinked = xeNet.TryUnlinkBusFromContainer(_stCtrlId, _stCabId);
                    xeNet.Reset();
                    xeNet.FlushTopologyIfDirty();
                    if (!unlinked || xeNet.IsContainerManaged(_stCabId) || stCtrlItem.linkedTo.Contains(stCabItem))
                    {
                        reply($"[XE_SELFTEST] FAIL Explicit unlink did not stick (unlinked={unlinked}, managed={xeNet.IsContainerManaged(_stCabId)}, linked={stCtrlItem.linkedTo.Contains(stCabItem)})", Color.OrangeRed);
                        return;
                    }

                    // Restore link & original config cleanly.
                    _ = xeNet.TryLinkBusToContainer(_stCtrlId, _stCabId, out _);
                    stHostCtrl.SetCabinetConfig(_stCabId, prevCabCfg);
                    xeNet.FlushTopologyIfDirty();
                    rehydrateTag = "ok";
                }

                var wpSnap = XeWirelessPowerGridService.GetSnapshot(subId);
                reply($"[XE_SELFTEST] ALL_PASSED target={SelfTestCraftTarget} before={_stBeforeCraftCount} after={afterCount} decon={_stDeconQueued} cluster=2x1 vanillaDisp={(_stVanillaDispId != 0)} reloc={(_stRelocCabId != 0)} energyCapWMin={energy.CapacityWMin:0} wpEnrolled={wpSnap.EnrolledCount} hh={XenoEnergistics.Compat.HomeAndHarborCompat.IsActive} rehydrate={rehydrateTag}", Color.LimeGreen);
                return;
            }

            if (step == "stress_setup")
            {
                if (Entity.Spawner == null)
                {
                    reply("[XE_SELFTEST] FAIL Entity.Spawner unavailable", Color.OrangeRed);
                    return;
                }

                Submarine? sub = (actor?.Submarine?.Info?.Type == SubmarineType.Player)
                    ? actor.Submarine
                    : (GameMain.GameSession?.Submarine ?? Submarine.MainSub);
                if (sub == null || sub.Info.Type != SubmarineType.Player)
                {
                    reply($"[XE_SELFTEST] WAITING_ROUND sub={(sub?.Info.Name ?? "null")} type={(sub?.Info.Type.ToString() ?? "none")}", Color.Yellow);
                    return;
                }

                XeDebugMode.SetEnabled(false);

                var jbPowerConns = new List<Connection>();
                Item? reactorItem = null;
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var it = Item.ItemList[i];
                    if (it == null || it.Removed || it.Submarine != sub) { continue; }
                    if (reactorItem == null && it.GetComponent<Reactor>() is { } reactor)
                    {
                        reactorItem = it;
                        reactor.PowerOn = true;
                        reactor.AutoTemp = true;
                        reactor.Temperature = 50f;
                        reactor.FissionRate = 55f;
                        reactor.TargetFissionRate = 55f;
                        reactor.TurbineOutput = 55f;
                        reactor.TargetTurbineOutput = 55f;
                        var rInv = it.GetComponent<ItemContainer>()?.Inventory;
                        if (rInv != null && rInv.IsEmpty() && ItemPrefab.Prefabs.TryGet("fuelrod".ToIdentifier(), out var rodPrefab) && rodPrefab != null)
                        {
                            Entity.Spawner.AddItemToSpawnQueue(rodPrefab, rInv);
                        }
                    }

                    if ((it.HasTag(JunctionBoxTag) || it.GetComponent<Reactor>() != null || it.GetComponent<PowerTransfer>() != null) &&
                        it.Connections != null)
                    {
                        for (int c = 0; c < it.Connections.Count; c++)
                        {
                            var conn = it.Connections[c];
                            if (conn != null && conn.IsPower && (conn.Wires?.Count ?? 0) < conn.MaxWires)
                            {
                                jbPowerConns.Add(conn);
                            }
                        }
                    }
                }

                if (jbPowerConns.Count == 0)
                {
                    reply("[XE_SELFTEST] FAIL Missing submarine power junction boxes", Color.OrangeRed);
                    return;
                }

                jbPowerConns.Sort((a, b) =>
                    (b.MaxWires - (b.Wires?.Count ?? 0)).CompareTo(a.MaxWires - (a.Wires?.Count ?? 0)));

                _stStressTermId = 0;
                _stStressDrive1Id = 0;
                _stStressDrive2Id = 0;
                _stStressCabIds.Clear();

                Vector2 anchorPos = jbPowerConns[0].Item.WorldPosition;
                var wireCounts = new Dictionary<Connection, int>();
                Connection PickJbConn()
                {
                    for (int i = 0; i < jbPowerConns.Count; i++)
                    {
                        var c = jbPowerConns[i];
                        int existing = (c.Wires?.Count ?? 0) + wireCounts.GetValueOrDefault(c);
                        if (existing < c.MaxWires)
                        {
                            wireCounts[c] = wireCounts.GetValueOrDefault(c) + 1;
                            return c;
                        }
                    }
                    return jbPowerConns[0];
                }

                static Connection? FindConn(Item it, string exactName, bool powerFallback)
                {
                    if (it.Connections == null) { return null; }
                    for (int i = 0; i < it.Connections.Count; i++)
                    {
                        if (string.Equals(it.Connections[i]?.Name, exactName, StringComparison.OrdinalIgnoreCase))
                        {
                            return it.Connections[i];
                        }
                    }
                    if (powerFallback)
                    {
                        for (int i = 0; i < it.Connections.Count; i++)
                        {
                            if (it.Connections[i]?.IsPower == true) { return it.Connections[i]; }
                        }
                    }
                    return null;
                }

                void ConnectWireAsync(Connection? a, Connection? b)
                {
                    if (a == null || b == null || Entity.Spawner == null) { return; }
                    if (!ItemPrefab.Prefabs.TryGet("redwire".ToIdentifier(), out var wp) || wp == null) { return; }
                    Vector2 lp = a.Item.WorldPosition - sub.Position;
                    Entity.Spawner.AddItemToSpawnQueue(wp, lp, sub, onSpawned: wItem =>
                    {
                        var wire = wItem?.GetComponent<Wire>();
                        if (wire == null) { return; }
                        bool syncNet = Authority.IsMultiplayerServer;
                        wire.Connect(a, 0, addNode: true, sendNetworkEvent: syncNet);
                        wire.Connect(b, 1, addNode: true, sendNetworkEvent: syncNet);
                        a.ConnectWire(wire);
                        b.ConnectWire(wire);
                        Powered.ChangedConnections.Add(a);
                        Powered.ChangedConnections.Add(b);
                    });
                }

                static void AttachWall(Item it)
                {
                    try { it.GetComponent<Holdable>()?.AttachToWall(); }
                    catch { }
                }

                var pendingDrives = new List<Item>();
                void WireDriveToTerm(Item? drv)
                {
                    var term = _stStressTermId != 0 ? Entity.FindEntityByID(_stStressTermId) as Item : null;
                    if (term == null)
                    {
                        if (drv != null) { pendingDrives.Add(drv); }
                        return;
                    }
                    var tData = FindConn(term, "xe_data_1", false);
                    if (drv != null)
                    {
                        ConnectWireAsync(tData, FindConn(drv, "xe_data_in", false));
                    }
                    for (int i = 0; i < pendingDrives.Count; i++)
                    {
                        ConnectWireAsync(tData, FindConn(pendingDrives[i], "xe_data_in", false));
                    }
                    pendingDrives.Clear();
                }

                void TryLinkStressCabinets()
                {
                    if (_stStressTermId == 0) { return; }
                    for (int i = 0; i < _stStressCabIds.Count; i++)
                    {
                        XeServices.Network?.TryLinkBusToContainer(_stStressTermId, _stStressCabIds[i], out _);
                    }
                }

                // 1. Spawn Host Terminal with 2x xe_cell_64k + core_2 + energy cell
                if (ItemPrefab.Prefabs.TryGet("xe_terminal".ToIdentifier(), out var termPrefab) && termPrefab != null)
                {
                    QueueSpawnNearActor(termPrefab, actor, anchorPos, new Vector2(0f, 15f), it =>
                    {
                        if (it == null || it.Removed) { return; }
                        AttachWall(it);
                        _stStressTermId = it.ID;
                        ConnectWireAsync(PickJbConn(), FindConn(it, "power", true));
                        WireDriveToTerm(null);
                        TryLinkStressCabinets();

                        if (it.GetComponent<ItemContainer>()?.Inventory is { } inv && Entity.Spawner != null)
                        {
                            if (ItemPrefab.Prefabs.TryGet("xe_cell_64k".ToIdentifier(), out var c64) && c64 != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(c64, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                                Entity.Spawner.AddItemToSpawnQueue(c64, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                            if (ItemPrefab.Prefabs.TryGet("xe_energy_cell_1".ToIdentifier(), out var ec) && ec != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(ec, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                            if (ItemPrefab.Prefabs.TryGet("xe_core_module_2".ToIdentifier(), out var core) && core != null)
                            {
                                Entity.Spawner.AddItemToSpawnQueue(core, inv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                            }
                        }
                    });
                }

                // 2. Spawn 2x external ME Drives (each with 2x xe_cell_64k + 1x xe_armory_cell = 6x 64k + 2x Armory total)
                if (ItemPrefab.Prefabs.TryGet("xe_drive".ToIdentifier(), out var drivePrefab) && drivePrefab != null)
                {
                    for (int d = 0; d < 2; d++)
                    {
                        int drvIdx = d;
                        QueueSpawnNearActor(drivePrefab, actor, anchorPos, new Vector2(120f + (d * 90f), 15f), it =>
                        {
                            if (it == null || it.Removed) { return; }
                            AttachWall(it);
                            if (drvIdx == 0) { _stStressDrive1Id = it.ID; }
                            else { _stStressDrive2Id = it.ID; }
                            ConnectWireAsync(PickJbConn(), FindConn(it, "power_in", true));
                            WireDriveToTerm(it);

                            if (it.GetComponent<ItemContainer>()?.Inventory is { } dInv && Entity.Spawner != null)
                            {
                                if (ItemPrefab.Prefabs.TryGet("xe_cell_64k".ToIdentifier(), out var c64) && c64 != null)
                                {
                                    Entity.Spawner.AddItemToSpawnQueue(c64, dInv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                                    Entity.Spawner.AddItemToSpawnQueue(c64, dInv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                                }
                                if (ItemPrefab.Prefabs.TryGet("xe_armory_cell".ToIdentifier(), out var arm) && arm != null)
                                {
                                    Entity.Spawner.AddItemToSpawnQueue(arm, dInv, onSpawned: _ => XeServices.Network?.MarkTopologyDirty(it.ID));
                                }
                            }
                        });
                    }
                }

                // 3. Spawn 5x fresh steelcabinets (35 slots each) seeded with 65 diverse items each (~325 items across 18 types)
                string[] bulkMats = { "steel", "copper", "aluminium", "plastic", "lead", "silicon", "tin", "zinc", "iron", "carbon", "phosphorus", "lithium" };
                string[] statefulGear = { "batterycell", "idcard", "wrench", "screwdriver", "scrap" };
                float[] oxyScales = { 0.15f, 0.45f, 0.85f, 1.0f };

                if (ItemPrefab.Prefabs.TryGet("steelcabinet".ToIdentifier(), out var cabPrefab) && cabPrefab != null)
                {
                    for (int c = 0; c < 5; c++)
                    {
                        QueueSpawnNearActor(cabPrefab, actor, anchorPos, new Vector2(-240f + (c * 75f), -35f), cabItem =>
                        {
                            if (cabItem == null || cabItem.Removed) { return; }
                            AttachWall(cabItem);
                            _stStressCabIds.Add(cabItem.ID);
                            TryLinkStressCabinets();

                            var cabInv = cabItem.GetComponent<ItemContainer>()?.Inventory;
                            if (cabInv == null || Entity.Spawner == null) { return; }

                            for (int m = 0; m < bulkMats.Length; m++)
                            {
                                if (ItemPrefab.Prefabs.TryGet(bulkMats[m].ToIdentifier(), out var mp) && mp != null)
                                {
                                    for (int q = 0; q < 4; q++)
                                    {
                                        Entity.Spawner.AddItemToSpawnQueue(mp, cabInv);
                                    }
                                }
                            }

                            if (ItemPrefab.Prefabs.TryGet("oxygentank".ToIdentifier(), out var op) && op != null)
                            {
                                for (int s = 0; s < oxyScales.Length; s++)
                                {
                                    float cond = op.Health > 0f ? op.Health * oxyScales[s] : oxyScales[s] * 100f;
                                    Entity.Spawner.AddItemToSpawnQueue(op, cabInv, condition: cond);
                                }
                            }

                            for (int g = 0; g < statefulGear.Length; g++)
                            {
                                int cnt = statefulGear[g] == "scrap" ? 4 : (statefulGear[g] == "batterycell" ? 3 : 2);
                                if (ItemPrefab.Prefabs.TryGet(statefulGear[g].ToIdentifier(), out var gp) && gp != null)
                                {
                                    for (int q = 0; q < cnt; q++)
                                    {
                                        Entity.Spawner.AddItemToSpawnQueue(gp, cabInv);
                                    }
                                }
                            }
                        });
                    }
                }

                reply($"[XE_SELFTEST] STRESS_SETUP_QUEUED sub={sub.Info.Name} jbs={jbPowerConns.Count}", Color.Cyan);
                return;
            }

            if (step == "stress_verify")
            {
                var net = XeServices.Network;
                var storage = XeServices.Storage;
                if (net == null || storage == null)
                {
                    reply("[XE_SELFTEST] FAIL XE services unavailable", Color.OrangeRed);
                    return;
                }

                if (_stStressTermId == 0)
                {
                    reply("[XE_SELFTEST] FAIL Stress terminal not spawned yet", Color.OrangeRed);
                    return;
                }

                for (int i = 0; i < _stStressCabIds.Count; i++)
                {
                    net.TryLinkBusToContainer(_stStressTermId, _stStressCabIds[i], out _);
                }

                net.MarkNormalMachinesDirty();
                net.FlushTopologyIfDirty();

                var grid = net.GetGridForEntity(_stStressTermId);
                if (grid == null || !grid.IsOnline)
                {
                    string reason = grid == null ? "grid=null" : $"status={grid.Status} bw={grid.BandwidthUsed}/{grid.BandwidthMax}";
                    reply($"[XE_SELFTEST] FAIL Stress grid offline ({reason})", Color.OrangeRed);
                    return;
                }

                var capBefore = storage.GetGridCapacity(grid.GridId);
                if (capBefore.LinkedCabinetCount < 5 || capBefore.MountedCellCount < 6 || capBefore.TotalBytes < 262144)
                {
                    reply($"[XE_SELFTEST] FAIL Insufficient stress capacity cabs={capBefore.LinkedCabinetCount} cells={capBefore.MountedCellCount} bytes={capBefore.TotalBytes}", Color.OrangeRed);
                    return;
                }

                var totalsBefore = storage.GetTotalItemCountsByIdentifier(grid.GridId);
                int beforeSum = totalsBefore.Values.Sum();
                int beforeTypes = totalsBefore.Count;
                int beforeSteel = totalsBefore.GetValueOrDefault("steel".ToIdentifier());
                int beforeDegradedOxy = storage.CountItemsMatchingCondition(grid.GridId, "oxygentank".ToIdentifier(), 0f, 0.79f);
                if (beforeSum < 250 || beforeTypes < 15 || beforeDegradedOxy < 5)
                {
                    reply($"[XE_SELFTEST] FAIL Insufficient seeded stress inventory sum={beforeSum} types={beforeTypes} degradedOxy={beforeDegradedOxy}", Color.OrangeRed);
                    return;
                }

                if (actor == null)
                {
                    reply("[XE_SELFTEST] FAIL No fallback human character available for stress verification", Color.OrangeRed);
                    return;
                }

                var termItem = Entity.FindEntityByID(_stStressTermId) as Item;
                if (termItem == null || termItem.Removed)
                {
                    reply("[XE_SELFTEST] FAIL Stress terminal item missing", Color.OrangeRed);
                    return;
                }

                Stopwatch swSort = default!;
                Stopwatch swImport = default!;
                XeCommandResult sortRes = default;
                XeCommandResult importRes = default;
                int afterSortSum = 0;
                bool sortDrift = false;
                RunWithReachableSelfTestActor(actor, termItem, acting =>
                {
                    swSort = Stopwatch.StartNew();
                    sortRes = storage.ExecuteSortContainers(acting, _stStressTermId);
                    swSort.Stop();
                    if (!sortRes.Success)
                    {
                        return false;
                    }

                    afterSortSum = storage.GetTotalItemCountsByIdentifier(grid.GridId).Values.Sum();
                    if (afterSortSum != beforeSum)
                    {
                        sortDrift = true;
                        return false;
                    }

                    swImport = Stopwatch.StartNew();
                    importRes = storage.ExecuteImportCabinetsToDrives(acting, _stStressTermId);
                    swImport.Stop();
                    return importRes.Success;
                });

                if (!sortRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL Stress SortContainers rejected ({sortRes.Code} {sortRes.MessageKey})", Color.OrangeRed);
                    return;
                }
                if (sortDrift)
                {
                    reply($"[XE_SELFTEST] FAIL Stress SortContainers item drift {beforeSum}->{afterSortSum}", Color.OrangeRed);
                    return;
                }
                if (!importRes.Success)
                {
                    reply($"[XE_SELFTEST] FAIL Stress Import rejected ({importRes.Code} {importRes.MessageKey})", Color.OrangeRed);
                    return;
                }

                var totalsAfterImport = storage.GetTotalItemCountsByIdentifier(grid.GridId);
                int afterImportSum = totalsAfterImport.Values.Sum();
                int afterSteel = totalsAfterImport.GetValueOrDefault("steel".ToIdentifier());
                var capAfterImport = storage.GetGridCapacity(grid.GridId);
                if (afterImportSum != beforeSum || afterSteel != beforeSteel || capAfterImport.UsedBytes <= 0)
                {
                    reply($"[XE_SELFTEST] FAIL Stress Import conservation error sum={beforeSum}->{afterImportSum} steel={beforeSteel}->{afterSteel} usedB={capAfterImport.UsedBytes}", Color.OrangeRed);
                    return;
                }

                var swTicks = Stopwatch.StartNew();
                for (int f = 0; f < 50; f++)
                {
                    net.TickTopology(0.05f);
                    storage.FlushTick(0.05f);
                }
                swTicks.Stop();

                var swTelemetry = Stopwatch.StartNew();
                var snap = XeDisplayTelemetryService.BuildSnapshotForSubmarine(
                    termItem?.Submarine,
                    new[] { "steel", "copper", "oxygentank", "batterycell" });
                swTelemetry.Stop();
                if (!snap.GridOnline || snap.Items.Count < 4)
                {
                    reply($"[XE_SELFTEST] FAIL Stress telemetry snapshot failed online={snap.GridOnline} items={snap.Items.Count}", Color.OrangeRed);
                    return;
                }

                int finalSum = storage.GetTotalItemCountsByIdentifier(grid.GridId).Values.Sum();
                if (finalSum != beforeSum)
                {
                    reply($"[XE_SELFTEST] FAIL Stress post-tick conservation drift {beforeSum}->{finalSum}", Color.OrangeRed);
                    return;
                }

                int totalPayloadBytes = 0;
                int roundTripVerifiedCells = 0;
                ushort[] cellHostIds = { _stStressTermId, _stStressDrive1Id, _stStressDrive2Id };
                for (int h = 0; h < cellHostIds.Length; h++)
                {
                    if (Entity.FindEntityByID(cellHostIds[h]) is not Item hostItem) { continue; }
                    var hostInv = hostItem.GetComponent<ItemContainer>()?.Inventory;
                    if (hostInv == null) { continue; }
                    foreach (var cellItem in hostInv.AllItems)
                    {
                        var cellComp = cellItem?.GetComponent<XeStorageCellComponent>();
                        if (cellComp == null) { continue; }
                        cellComp.SyncPayloadFromStore(force: true);
                        string payload = cellComp.SerializedPayload ?? string.Empty;
                        totalPayloadBytes += payload.Length;
                        if (payload.Length > 0)
                        {
                            var probe = new XeVirtualCellStore(
                                cellComp.MaxBytes,
                                cellComp.MaxTypes,
                                cellComp.BytesPerType,
                                cellComp.IsArmoryCell);
                            probe.Deserialize(payload);
                            if (probe.UsedBytes != cellComp.Store.UsedBytes || probe.UsedTypes != cellComp.Store.UsedTypes)
                            {
                                reply($"[XE_SELFTEST] FAIL Stress payload roundtrip mismatch on {cellItem!.Prefab.Identifier} usedB={cellComp.Store.UsedBytes}->{probe.UsedBytes}", Color.OrangeRed);
                                return;
                            }
                            roundTripVerifiedCells++;
                        }
                    }
                }

                reply($"[XE_SELFTEST] STRESS_PASSED items={beforeSum} types={beforeTypes} cabs={capAfterImport.LinkedCabinetCount} cells={capAfterImport.MountedCellCount} verifiedCells={roundTripVerifiedCells} usedBytes={capAfterImport.UsedBytes}/{capAfterImport.TotalBytes} payloadChars={totalPayloadBytes} sortMs={swSort.Elapsed.TotalMilliseconds:0.00} importMs={swImport.Elapsed.TotalMilliseconds:0.00} tick50Ms={swTicks.Elapsed.TotalMilliseconds:0.00} telemetryMs={swTelemetry.Elapsed.TotalMilliseconds:0.00}", Color.LimeGreen);
                return;
            }

            if (step == "power_sim_setup")
            {
                XePowerSimHarness.QueueSetup(reply);
                return;
            }

            if (step == "power_sim_start")
            {
                XePowerSimHarness.Start(reply);
                return;
            }

            reply($"[XE_SELFTEST] Unknown step '{step}'. Use setup|verify|verify_craft|stress_setup|stress_verify|power_sim_setup|power_sim_start.", Color.Orange);
        }

        private static T RunWithReachableSelfTestActor<T>(
            Character? preferredActor,
            Item? terminalItem,
            Func<Character?, T> action)
        {
            Character? acting = preferredActor;
            if (terminalItem != null && Character.CharacterList != null)
            {
                float bestDistSq = float.MaxValue;
                if (acting != null && !acting.Removed && !acting.IsDead && acting.IsHuman && acting.Submarine == terminalItem.Submarine)
                {
                    bestDistSq = Vector2.DistanceSquared(acting.WorldPosition, terminalItem.WorldPosition);
                }
                for (int i = 0; i < Character.CharacterList.Count; i++)
                {
                    var c = Character.CharacterList[i];
                    if (c == null || c.Removed || c.IsDead || c.IsIncapacitated || !c.IsHuman || c.Submarine != terminalItem.Submarine)
                    {
                        continue;
                    }
                    float dSq = Vector2.DistanceSquared(c.WorldPosition, terminalItem.WorldPosition);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        acting = c;
                    }
                }
            }

            Item? prevSelected = acting?.SelectedItem;
            bool prevDebug = XeDebugMode.Enabled;
            bool actorCanReach = acting != null && terminalItem != null &&
                XePermissionGuard.IsCharacterInteractionEligible(acting) &&
                Vector2.DistanceSquared(acting.WorldPosition, terminalItem.WorldPosition) <= SubmarineBoundaryGuard.MaxInteractionDistance * SubmarineBoundaryGuard.MaxInteractionDistance &&
                terminalItem.IsInteractable(acting);
            bool needDebugBypass = !actorCanReach;
            try
            {
                if (acting != null && terminalItem != null)
                {
                    acting.SelectedItem = terminalItem;
                }
                if (needDebugBypass && !prevDebug)
                {
                    XeDebugMode.SetEnabled(true);
                }
                return action(acting);
            }
            finally
            {
                if (needDebugBypass && !prevDebug)
                {
                    XeDebugMode.SetEnabled(false);
                }
                if (acting != null)
                {
                    acting.SelectedItem = prevSelected;
                }
            }
        }

    }
}
