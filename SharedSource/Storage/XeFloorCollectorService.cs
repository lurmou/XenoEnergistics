using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.Storage
{
    [Flags]
    public enum XeFloorCollectorCategory : byte
    {
        None = 0,
        Materials = 1 << 0,
        Misc = 1 << 1,
        Consumables = 1 << 2,
        Equipment = 1 << 3,
        Weapons = 1 << 4,
        Medical = 1 << 5,
        DefaultMask = Materials | Misc | Consumables,
        All = Materials | Misc | Consumables | Equipment | Weapons | Medical
    }

    /// <summary>
    /// On-demand loose floor item scanner &amp; collector for player-managed submarines and outposts.
    /// Zero per-frame cost: scans Submarine.GetItems(true) only when the user clicks Scan or Collect.
    /// </summary>
    public static class XeFloorCollectorService
    {
        public const int MaxScanEntries = 100;
        public const int MaxCollectPerBatch = 64;
        public const float BaseEnergyCostKj = 1.0f;
        public const float EnergyCostPerItemKj = 0.2f;

        private static readonly Identifier DontTakeTag = new("donttakeitems");
        private static readonly Identifier MaterialTag = new("material");
        private static readonly Identifier OreTag = new("ore");
        private static readonly Identifier ScrapTag = new("scrap");
        private static readonly Identifier AmmoTag = new("ammobox");
        private static readonly Identifier WeaponTag = new("weapon");
        private static readonly Identifier MedicalTag = new("medical");
        private static readonly Identifier DivingSuitTag = new("divingsuit");
        private static readonly Identifier ToolTag = new("tool");
        private static readonly Identifier WeldingToolTag = new("weldingequipment");
        private static readonly Identifier FuelTag = new("fuel");
        private static readonly Identifier OxygenTag = new("oxygensource");
        private static readonly Identifier BatteryTag = new("mobilebattery");
        private static readonly Identifier MagTag = new("magazine");

        public static XeFloorCollectorCategory ClassifyPrefab(ItemPrefab? prefab)
        {
            if (prefab == null || prefab.Identifier.IsEmpty) { return XeFloorCollectorCategory.Misc; }

            var cat = prefab.Category;
            if (cat.HasFlag(MapEntityCategory.Medical) || prefab.Tags.Contains(MedicalTag))
            {
                return XeFloorCollectorCategory.Medical;
            }
            if (cat.HasFlag(MapEntityCategory.Weapon) || prefab.Tags.Contains(WeaponTag) || prefab.Tags.Contains(AmmoTag))
            {
                return XeFloorCollectorCategory.Weapons;
            }
            if (prefab.Tags.Contains(DivingSuitTag) ||
                prefab.Tags.Contains(ToolTag) ||
                prefab.Tags.Contains(WeldingToolTag) ||
                cat.HasFlag(MapEntityCategory.Equipment))
            {
                if (prefab.Tags.Contains(FuelTag) || prefab.Tags.Contains(OxygenTag) ||
                    prefab.Tags.Contains(BatteryTag) || prefab.Tags.Contains(MagTag))
                {
                    return XeFloorCollectorCategory.Consumables;
                }
                return XeFloorCollectorCategory.Equipment;
            }
            if (prefab.Tags.Contains(FuelTag) || prefab.Tags.Contains(OxygenTag) ||
                prefab.Tags.Contains(BatteryTag) || prefab.Tags.Contains(MagTag))
            {
                return XeFloorCollectorCategory.Consumables;
            }
            if (cat.HasFlag(MapEntityCategory.Material) || prefab.Tags.Contains(MaterialTag) || prefab.Tags.Contains(OreTag) || prefab.Tags.Contains(ScrapTag))
            {
                return XeFloorCollectorCategory.Materials;
            }
            return XeFloorCollectorCategory.Misc;
        }

        public static bool IsEligibleLooseFloorItem(Item? item)
        {
            if (item == null || item.Removed || item.IsInRemoveQueue || item.ParentInventory != null)
            {
                return false;
            }
            if (item.Prefab == null || !XeItemPolicy.IsWorldEntityInteractable(item))
            {
                return false;
            }
            if (item.HasTag(DontTakeTag) || item.OrderedToBeIgnored)
            {
                return false;
            }
            if (item.SpawnedInNonPlayerOutpostOrSubmarine && !item.AllowStealing)
            {
                return false;
            }
            if (XeMissionBridge.IsProtectedMissionItem(item) ||
                XeExternalStorageRegistry.IsExternalStorageItem(item) ||
                XenoEnergistics.Compat.HomeAndHarborCompat.IsTrackedColonyResourceItem(item))
            {
                return false;
            }
            if (IsTargetedByAnyCharacterOrAi(item))
            {
                return false;
            }
            if (item.OwnInventory != null && ContainsProtectedNestedItem(item, depth: 0))
            {
                return false;
            }

            var holdable = item.GetComponent<Holdable>();
            if (holdable == null || holdable.Attached)
            {
                return false;
            }

            // Never scoop wired components or fixed ship equipment
            if (item.GetComponent<ConnectionPanel>() != null ||
                item.GetComponent<Reactor>() != null ||
                item.GetComponent<Fabricator>() != null ||
                item.GetComponent<Deconstructor>() != null ||
                item.GetComponent<Pump>() != null ||
                item.GetComponent<Door>() != null ||
                item.GetComponent<Turret>() != null ||
                item.GetComponent<XeControllerComponent>() != null ||
                item.GetComponent<XeTerminalComponent>() != null ||
                item.GetComponent<XeDriveComponent>() != null ||
                item.GetComponent<XeAutoAssemblerComponent>() != null ||
                item.GetComponent<XeDisplayPanelComponent>() != null)
            {
                return false;
            }

            if (item.GetComponent<Wire>() is { } wire)
            {
                foreach (var conn in wire.Connections)
                {
                    if (conn != null) { return false; }
                }
            }

            // Skip furniture-like containers mounted in the world (diving suit lockers, cabinets, shelves)
            if (item.GetComponent<ItemContainer>() is { } ic &&
                item.GetComponent<Holdable>() is { Attachable: true })
            {
                _ = ic;
                return false;
            }

            return true;
        }

        private static bool IsTargetedByAnyCharacterOrAi(Item item)
        {
            if (Character.CharacterList == null) { return false; }
            for (int i = 0; i < Character.CharacterList.Count; i++)
            {
                var c = Character.CharacterList[i];
                if (c == null || c.Removed || c.IsDead) { continue; }
                if (ReferenceEquals(c.SelectedItem, item) || ReferenceEquals(c.SelectedSecondaryItem, item))
                {
                    return true;
                }
                if (c.AIController is HumanAIController hai && hai.ObjectiveManager != null)
                {
                    foreach (var obj in hai.ObjectiveManager.GetActiveObjectives<AIObjectiveGetItem>())
                    {
                        if (ReferenceEquals(obj?.TargetItem, item))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool ContainsProtectedNestedItem(Item root, int depth)
        {
            if (depth >= 4 || root?.OwnInventory == null || root.OwnInventory.IsEmpty()) { return false; }
            using var childrenSnap = XeInventorySnapshot.SnapshotAll(root.OwnInventory);
            for (int i = 0; i < childrenSnap.Count; i++)
            {
                var child = childrenSnap[i];
                if (child.Removed) { continue; }
                if (child.HasTag(DontTakeTag) ||
                    child.OrderedToBeIgnored ||
                    child.HasTag(Tags.IgnoredByAI) ||
                    (child.SpawnedInNonPlayerOutpostOrSubmarine && !child.AllowStealing) ||
                    XeMissionBridge.IsProtectedMissionItem(child) ||
                    XeExternalStorageRegistry.IsExternalStorageItem(child) ||
                    HomeAndHarborCompat.IsTrackedColonyResourceItem(child))
                {
                    return true;
                }
                if (child.OwnInventory != null && ContainsProtectedNestedItem(child, depth + 1))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasStoragePermissionForCandidateSub(Character? actor, Submarine? candSub, Submarine termSub)
        {
            if (actor == null || candSub == null || XeDebugMode.Enabled || XeServices.Network == null) { return true; }
            if (candSub == termSub) { return true; }
            var candGrid = XenoEnergistics.Display.XeDisplayTelemetryService.ResolveGridForSubmarine(candSub);
            if (candGrid != null && candGrid.IsOnline && !XeServices.Network.HasStoragePermission(actor, candGrid.GridId))
            {
                return false;
            }
            return true;
        }

        public static bool HasCollectorModuleOnGrid(ushort gridId)
        {
            if (XeDebugMode.Enabled) { return true; }
            var net = XeServices.Network;
            if (net == null || gridId == 0) { return false; }
            var grid = net.GetGridById(gridId);
            if (grid == null || !grid.IsOnline) { return false; }
            for (int i = 0; i < grid.OnlineControllerIds.Count; i++)
            {
                if (Entity.FindEntityByID(grid.OnlineControllerIds[i]) is Item ctrlItem &&
                    !ctrlItem.Removed &&
                    ctrlItem.GetComponent<XeControllerComponent>() is { HasFloorCollectorModule: true })
                {
                    return true;
                }
            }
            return false;
        }

        public static Submarine? ResolveTerminalSubmarine(ushort terminalId, Character? actor = null)
        {
            if (terminalId == 0 || Entity.FindEntityByID(terminalId) is not Item termItem || termItem.Removed)
            {
                return null;
            }
            if (XeServices.Network?.ResolveGridForTerminal(terminalId, actor) is { ControllerId: > 0 } grid &&
                Entity.FindEntityByID(grid.ControllerId) is Item ctrlItem &&
                !ctrlItem.Removed &&
                ctrlItem.Submarine != null)
            {
                return ctrlItem.Submarine;
            }
            return termItem.Submarine ?? (termItem.GetRootInventoryOwner() as Entity)?.Submarine;
        }

        public static bool HasCollectorCardOnConnectedSubs(ushort terminalId)
        {
            if (XeDebugMode.Enabled) { return true; }
            var termSub = ResolveTerminalSubmarine(terminalId);
            if (termSub == null)
            {
                return false;
            }
            var allowedSubs = new HashSet<Submarine>(termSub.GetConnectedSubs());
            var controllers = XeNodeRegistry.GetControllers();
            for (int i = 0; i < controllers.Count; i++)
            {
                var ctrlItem = controllers[i];
                if (ctrlItem == null || ctrlItem.Removed || ctrlItem.Submarine == null) { continue; }
                if (!allowedSubs.Contains(ctrlItem.Submarine)) { continue; }
                if (ctrlItem.GetComponent<XeControllerComponent>() is { HasFloorCollectorModule: true })
                {
                    return true;
                }
            }
            return false;
        }

        public static XeNetFloorCollectorScanResult ScanLooseItems(
            ushort terminalId,
            Character? actor,
            XeFloorCollectorCategory categoryMask)
        {
            var empty = new XeNetFloorCollectorScanResult
            {
                TerminalId = terminalId,
                CategoryMask = (byte)categoryMask,
                TotalLooseCount = 0,
                EstimatedCostKj = 0f,
                Entries = Array.Empty<XeNetFloorCollectorEntry>()
            };

            var termSub = ResolveTerminalSubmarine(terminalId, actor);
            if (termSub == null)
            {
                return empty;
            }
            if (!XeDebugMode.Enabled && !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(termSub, actor?.TeamID ?? CharacterTeamType.None))
            {
                return empty;
            }
            if (actor != null && !XeDebugMode.Enabled && XeServices.Network != null)
            {
                var grid = XeServices.Network.ResolveGridForTerminal(terminalId, actor);
                if (grid == null || !grid.IsOnline || !XeServices.Network.HasStoragePermission(actor, grid.GridId))
                {
                    return empty;
                }
            }

            var grouped = new Dictionary<(Identifier Id, string Room), (string Name, XeFloorCollectorCategory Cat, int Count)>();
            int totalMatched = 0;
            var allItems = termSub.GetItems(alsoFromConnectedSubs: true);
            CharacterTeamType team = actor?.TeamID ?? CharacterTeamType.None;
            for (int i = 0; i < allItems.Count; i++)
            {
                var it = allItems[i];
                if (!IsEligibleLooseFloorItem(it)) { continue; }
                if (!XeDebugMode.Enabled && !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(it.Submarine, team)) { continue; }
                if (!HasStoragePermissionForCandidateSub(actor, it.Submarine, termSub)) { continue; }

                var cat = ClassifyPrefab(it.Prefab);
                if (!categoryMask.HasFlag(cat)) { continue; }

                totalMatched++;
                string room = it.CurrentHull?.DisplayName?.Value ?? string.Empty;
                var key = (it.Prefab.Identifier, room);
                if (grouped.TryGetValue(key, out var existing))
                {
                    grouped[key] = (existing.Name, existing.Cat, existing.Count + 1);
                }
                else
                {
                    string name = !string.IsNullOrWhiteSpace(it.Prefab.Name?.Value) ? it.Prefab.Name.Value : it.Prefab.Identifier.Value;
                    grouped[key] = (name, cat, 1);
                }
            }

            var list = new List<XeNetFloorCollectorEntry>(Math.Min(grouped.Count, MaxScanEntries));
            foreach (var kv in grouped)
            {
                list.Add(new XeNetFloorCollectorEntry
                {
                    ItemIdentifier = kv.Key.Id,
                    DisplayName = kv.Value.Name,
                    RoomName = kv.Key.Room,
                    Category = (byte)kv.Value.Cat,
                    Count = kv.Value.Count
                });
            }
            list.Sort(static (a, b) =>
            {
                int cmp = b.Count.CompareTo(a.Count);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            if (list.Count > MaxScanEntries)
            {
                list.RemoveRange(MaxScanEntries, list.Count - MaxScanEntries);
            }

            int batchCount = Math.Min(totalMatched, MaxCollectPerBatch);
            float estCost = batchCount > 0 ? BaseEnergyCostKj + EnergyCostPerItemKj * batchCount : 0f;

            return new XeNetFloorCollectorScanResult
            {
                TerminalId = terminalId,
                CategoryMask = (byte)categoryMask,
                TotalLooseCount = totalMatched,
                EstimatedCostKj = estCost,
                Entries = XeNetLimits.ClampArray(list.ToArray(), XeNetLimits.MaxMediumEntries)
            };
        }

        public static XeCommandResult ExecuteCollect(
            Character? actor,
            ushort terminalId,
            XeFloorCollectorCategory categoryMask)
        {
            if (XeServices.Network == null || XeServices.Storage is not XeStorageService storage)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }
            var termSub = ResolveTerminalSubmarine(terminalId, actor);
            if (termSub == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var grid = XeServices.Network.ResolveGridForTerminal(terminalId, actor);
            if (grid == null || !grid.IsOnline)
            {
                return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.result.networkoffline");
            }
            if (!XeServices.Network.HasStoragePermission(actor, grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
            }
            if (!HasCollectorModuleOnGrid(grid.GridId))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.floor.msg.needmodule");
            }
            if (!XeDebugMode.Enabled && !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(termSub, actor!.TeamID))
            {
                return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.linkfail.outpostprotected");
            }

            var targets = new List<Item>(MaxCollectPerBatch);
            var allItems = termSub.GetItems(alsoFromConnectedSubs: true);
            for (int i = 0; i < allItems.Count && targets.Count < MaxCollectPerBatch; i++)
            {
                var it = allItems[i];
                if (!IsEligibleLooseFloorItem(it)) { continue; }
                if (!XeDebugMode.Enabled && !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(it.Submarine, actor!.TeamID)) { continue; }
                if (!HasStoragePermissionForCandidateSub(actor, it.Submarine, termSub)) { continue; }
                if (!categoryMask.HasFlag(ClassifyPrefab(it.Prefab))) { continue; }
                targets.Add(it);
            }

            if (targets.Count == 0)
            {
                return XeCommandResult.Ok(0, "xe.floor.msg.empty");
            }

            int subId = termSub.ID;
            bool checkEnergy = false;
            float availableKj = float.PositiveInfinity;
            if (!XeDebugMode.Enabled)
            {
                var energySnap = XeEnergyPoolService.GetSnapshot(subId);
                if (energySnap.CapacityWMin > 0.01f)
                {
                    checkEnergy = true;
                    availableKj = energySnap.StoredWMin * (60f / 1000f);
                    if (availableKj + 0.001f < BaseEnergyCostKj + EnergyCostPerItemKj)
                    {
                        return XeCommandResult.Fail(XeResultCode.NetworkOffline, "xe.floor.msg.noenergy");
                    }
                }
            }

            int moved = 0;
            bool sawFull = false;
            for (int i = 0; i < targets.Count; i++)
            {
                if (checkEnergy && BaseEnergyCostKj + EnergyCostPerItemKj * (moved + 1) > availableKj + 0.001f)
                {
                    break;
                }
                var item = targets[i];
                if (item.Removed || item.IsInRemoveQueue || item.ParentInventory != null) { continue; }
                if (storage.TryInsertLooseItemFromFloor(grid.GridId, item, actor, out var failCode))
                {
                    moved++;
                }
                else if (failCode == XeResultCode.ContainerFull)
                {
                    sawFull = true;
                }
            }

            if (checkEnergy && moved > 0)
            {
                float actualCostKj = BaseEnergyCostKj + EnergyCostPerItemKj * moved;
                XeEnergyPoolService.TryConsumeKilojoules(subId, actualCostKj);
            }

            if (moved > 0)
            {
                return XeCommandResult.Ok(moved, sawFull ? "xe.floor.msg.collectedpartial" : "xe.floor.msg.collected");
            }
            return XeCommandResult.Fail(sawFull ? XeResultCode.ContainerFull : XeResultCode.NoMatchingBus,
                sawFull ? "xe.result.containerfull" : "xe.result.nomatchingbus");
        }
    }
}
