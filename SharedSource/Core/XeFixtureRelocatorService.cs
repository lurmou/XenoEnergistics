using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Display;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Stage D2: Zero-override ship fixture &amp; cabinet relocation service.
    /// Packs empty, unwired vanilla wall cabinets, storage racks, and junction boxes/relays
    /// into portable crates (xe_packed_fixture), and deploys them back onto player submarine walls.
    /// </summary>
    public static class XeFixtureRelocatorService
    {
        public const float MaxPackDistance = 220f;
        public const float MaxDeployDistance = 260f;

        public static event Action<ushort, XePackedFixtureComponent>? OnPackedFixtureSynced;

        public static void NotifyPackedFixtureSynced(ushort itemId, XePackedFixtureComponent comp)
        {
            if (itemId == 0 || comp == null) { return; }
            OnPackedFixtureSynced?.Invoke(itemId, comp);
        }

        private static readonly Identifier PackedFixturePrefabId = new("xe_packed_fixture");
        private static readonly Identifier JunctionBoxTag = new("junctionbox");
        private static readonly Identifier DontTakeTag = new("donttakeitems");
        private static readonly Identifier HiddenTag = new("hidden");
        private static readonly Identifier TurretAmmoSourceTag = new("turretammosource");
        private static readonly Identifier OxygenGeneratorComp = new("OxygenGenerator");
        private static readonly Identifier SonarComp = new("Sonar");
        private static readonly Identifier MiniMapComp = new("MiniMap");
        private static readonly Identifier RelayComp = new("RelayComponent");
        private static readonly Identifier ControllerComp = new("Controller");
        private static readonly Identifier MedicalFabricatorComp = new("MedicalFabricator");
        private static readonly Identifier ResearchStationComp = new("ResearchStation");
        private static readonly Identifier[] UnpackableExternalStorageTags =
        {
            new("iostorage"),
            new("io_box"),
            new("item_storage_box"),
            new("data_card"),
            new("disposable_data_card"),
            new("conditionstorage"),
            new("itemio"),
            new("materialio")
        };

        /// <summary>
        /// Rejects dedicated third-party virtual-storage terminals/boxes/cards while still allowing
        /// ordinary wall cabinets that merely carry an adapted SlotStackManager (e.g. IO Storage - Cabinets).
        /// </summary>
        public static bool IsProtectedThirdPartyVirtualMachine(Item? target)
        {
            if (target == null || target.Removed)
            {
                return false;
            }
            for (int i = 0; i < UnpackableExternalStorageTags.Length; i++)
            {
                if (target.HasTag(UnpackableExternalStorageTags[i]))
                {
                    return true;
                }
            }
            var comps = target.Components;
            if (comps != null)
            {
                for (int i = 0; i < comps.Count; i++)
                {
                    var comp = comps[i];
                    if (comp != null && comp.GetType().Name.StartsWith("StorageTerminal", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public readonly struct XeDeployValidationResult
        {
            public bool IsValid { get; init; }
            public string FailReasonKey { get; init; }
            public string BlockerName { get; init; }
            public Rectangle? BlockerWorldRect { get; init; }
            public ushort BlockerEntityId { get; init; }
            public Vector2 SnappedWorldPosition { get; init; }
            public Hull? TargetHull { get; init; }
        }

        public static Rectangle ComputeInsetRect(Rectangle raw, int insetPx = 6)
        {
            int insetX = Math.Clamp(insetPx, 0, Math.Max(0, (raw.Width - 4) / 2));
            int insetY = Math.Clamp(insetPx, 0, Math.Max(0, (raw.Height - 4) / 2));
            return new Rectangle(
                raw.X + insetX,
                raw.Y - insetY,
                Math.Max(4, raw.Width - insetX * 2),
                Math.Max(4, raw.Height - insetY * 2));
        }

        public static Rectangle ComputeFixtureWorldRect(ItemPrefab prefab, Vector2 snappedWorldCenter, float scale)
        {
            float effScale = scale > 0.05f ? scale : (prefab.Scale > 0.05f ? prefab.Scale : 1f);
            Vector2 size = prefab.Size * effScale;
            if (size.X < 4f && prefab.Sprite != null)
            {
                size.X = prefab.Sprite.size.X * effScale;
            }
            if (size.Y < 4f && prefab.Sprite != null)
            {
                size.Y = prefab.Sprite.size.Y * effScale;
            }
            int w = Math.Max(8, (int)MathF.Round(size.X));
            int h = Math.Max(8, (int)MathF.Round(size.Y));
            int x = (int)MathF.Round(snappedWorldCenter.X - w * 0.5f);
            int y = (int)MathF.Round(snappedWorldCenter.Y + h * 0.5f);
            return new Rectangle(x, y, w, h);
        }

        public static bool WorldRectsOverlap(Rectangle a, Rectangle b)
        {
            bool horiz = a.X < b.Right && a.Right > b.X;
            bool vert = a.Y > (b.Y - b.Height) && (a.Y - a.Height) < b.Y;
            return horiz && vert;
        }

        public static bool IsBlockingFixtureItem(Item? other)
        {
            if (other == null || other.Removed || other.ParentInventory != null || other.body != null)
            {
                return false;
            }
            if (other.HasTag(HiddenTag))
            {
                return false;
            }
            if (XeNodeRegistry.IsXeNodeItem(other))
            {
                return true;
            }
            return other.GetComponent<ItemContainer>() != null ||
                   other.GetComponent<Door>() != null ||
                   other.GetComponent<DockingPort>() != null ||
                   other.GetComponent<Ladder>() != null ||
                   other.GetComponent<Vent>() != null ||
                   other.GetComponent<Reactor>() != null ||
                   other.GetComponent<Engine>() != null ||
                   other.GetComponent<Pump>() != null ||
                   other.GetComponent<Steering>() != null ||
                   other.GetComponent<Fabricator>() != null ||
                   other.GetComponent<Deconstructor>() != null ||
                   other.GetComponent<PowerContainer>() != null ||
                   other.GetComponent<PowerTransfer>() != null ||
                   other.GetComponent<Turret>() != null ||
                   other.GetComponentByName(OxygenGeneratorComp) != null ||
                   other.GetComponentByName(SonarComp) != null ||
                   other.GetComponentByName(MiniMapComp) != null ||
                   other.GetComponentByName(ControllerComp) != null ||
                   other.GetComponentByName(MedicalFabricatorComp) != null ||
                   other.GetComponentByName(ResearchStationComp) != null;
        }

        public static XeDeployValidationResult EvaluateDeployPlacement(
            Character? actor,
            ItemPrefab? targetPrefab,
            float scale,
            Vector2 worldPosition,
            ushort ignoreEntityId = 0)
        {
            if (actor == null || actor.Removed || actor.IsDead || actor.IsIncapacitated)
            {
                return new XeDeployValidationResult
                {
                    IsValid = false,
                    FailReasonKey = "xe.result.characterincapacitated",
                    BlockerName = string.Empty,
                    SnappedWorldPosition = worldPosition
                };
            }

            if (targetPrefab == null || !float.IsFinite(worldPosition.X) || !float.IsFinite(worldPosition.Y))
            {
                return new XeDeployValidationResult
                {
                    IsValid = false,
                    FailReasonKey = "xe.result.invalidtarget",
                    BlockerName = string.Empty,
                    SnappedWorldPosition = actor.WorldPosition
                };
            }

            var sub = actor.Submarine;
            if (sub == null || (!XeDebugMode.Enabled && !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, actor.TeamID)))
            {
                return new XeDeployValidationResult
                {
                    IsValid = false,
                    FailReasonKey = "xe.linkfail.outpostprotected",
                    BlockerName = string.Empty,
                    SnappedWorldPosition = worldPosition
                };
            }

            Vector2 localPos = SnapLocalPositionToGrid(worldPosition - sub.Position, 4f);
            Vector2 snappedWorld = sub.Position + localPos;

            if (!XeDebugMode.Enabled && Vector2.Distance(actor.WorldPosition, snappedWorld) > MaxDeployDistance)
            {
                return new XeDeployValidationResult
                {
                    IsValid = false,
                    FailReasonKey = "xe.result.outofrange",
                    BlockerName = string.Empty,
                    SnappedWorldPosition = snappedWorld
                };
            }

            var targetHull = Hull.FindHull(snappedWorld, actor.CurrentHull);
            if (targetHull == null || targetHull.Submarine != sub)
            {
                return new XeDeployValidationResult
                {
                    IsValid = false,
                    FailReasonKey = "xe.relocator.outsidehull",
                    BlockerName = string.Empty,
                    SnappedWorldPosition = snappedWorld
                };
            }

            Rectangle candidateWorld = ComputeInsetRect(ComputeFixtureWorldRect(targetPrefab, snappedWorld, scale), 6);

            // Tier 1: Solid structural walls, floors, ceilings, platforms (HasBody == true)
            foreach (var me in MapEntity.MapEntityList)
            {
                if (me is Structure st && !st.Removed && st.Submarine == sub && st.HasBody)
                {
                    Rectangle stRect = ComputeInsetRect(st.WorldRect, 2);
                    if (WorldRectsOverlap(candidateWorld, stRect))
                    {
                        return new XeDeployValidationResult
                        {
                            IsValid = false,
                            FailReasonKey = "xe.relocator.blockedwall",
                            BlockerName = st.Name ?? string.Empty,
                            BlockerWorldRect = st.WorldRect,
                            BlockerEntityId = st.ID,
                            SnappedWorldPosition = snappedWorld,
                            TargetHull = targetHull
                        };
                    }
                }
            }

            // Tier 2: Mounted functional machines, containers, doors, XE nodes
            foreach (var other in Item.ItemList)
            {
                if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(other) || other!.Submarine != sub || other.ID == ignoreEntityId)
                {
                    continue;
                }
                if (!IsBlockingFixtureItem(other))
                {
                    continue;
                }
                Rectangle otherRect = ComputeInsetRect(other.WorldRect, 6);
                if (WorldRectsOverlap(candidateWorld, otherRect))
                {
                    return new XeDeployValidationResult
                    {
                        IsValid = false,
                        FailReasonKey = "xe.relocator.blockeditem",
                        BlockerName = other.Name ?? other.Prefab.Identifier.Value,
                        BlockerWorldRect = other.WorldRect,
                        BlockerEntityId = other.ID,
                        SnappedWorldPosition = snappedWorld,
                        TargetHull = targetHull
                    };
                }
            }

            return new XeDeployValidationResult
            {
                IsValid = true,
                FailReasonKey = string.Empty,
                BlockerName = string.Empty,
                SnappedWorldPosition = snappedWorld,
                TargetHull = targetHull
            };
        }

        public static Vector2 SnapLocalPositionToGrid(Vector2 localPos, float gridStep = 4f)
        {
            float step = Math.Max(1f, gridStep);
            return new Vector2(
                MathF.Round(localPos.X / step) * step,
                MathF.Round(localPos.Y / step) * step);
        }

        public static bool IsPackableFixtureKind(Item? target)
        {
            if (target == null || target.Removed || target.IsInRemoveQueue || target.ParentInventory != null || target.body != null)
            {
                return false;
            }
            if (XeNodeRegistry.IsXeNodeItem(target))
            {
                return false;
            }
            if (target.HasTag(DontTakeTag) || target.HasTag(HiddenTag) || target.HasTag(TurretAmmoSourceTag))
            {
                return false;
            }
            if (IsProtectedThirdPartyVirtualMachine(target) ||
                XenoEnergistics.Storage.XeVaultSerializer.HasSaveableThirdPartyComponent(target))
            {
                return false;
            }

            if (target.GetComponent<Reactor>() != null ||
                target.GetComponent<Engine>() != null ||
                target.GetComponent<Pump>() != null ||
                target.GetComponentByName(OxygenGeneratorComp) != null ||
                target.GetComponent<Steering>() != null ||
                target.GetComponentByName(SonarComp) != null ||
                target.GetComponentByName(MiniMapComp) != null ||
                target.GetComponent<Turret>() != null ||
                target.GetComponent<Door>() != null ||
                target.GetComponent<DockingPort>() != null ||
                target.GetComponent<Fabricator>() != null ||
                target.GetComponent<Deconstructor>() != null ||
                target.GetComponent<PowerContainer>() != null ||
                target.GetComponent<Vent>() != null ||
                target.GetComponent<Ladder>() != null ||
                target.GetComponentByName(ControllerComp) != null ||
                target.GetComponentByName(MedicalFabricatorComp) != null ||
                target.GetComponentByName(ResearchStationComp) != null)
            {
                return false;
            }

            if (target.GetComponent<ItemContainer>() != null)
            {
                return true;
            }

            if (target.GetComponent<PowerTransfer>() != null &&
                (target.HasTag(JunctionBoxTag) || target.GetComponentByName(RelayComp) != null))
            {
                return true;
            }

            return false;
        }

        public static bool EvaluatePackTarget(Character? actor, Item? target, out string failReasonKey, bool allowVacuumToMe = false)
        {
            if (!IsPackableFixtureKind(target))
            {
                failReasonKey = "xe.result.invalidtarget";
                return false;
            }

            var sub = target!.Submarine;
            if (sub == null)
            {
                failReasonKey = "xe.result.invalidtarget";
                return false;
            }

            if (!XeDebugMode.Enabled && !XenoEnergistics.Network.SubmarineBoundaryGuard.IsPlayerManagedSubmarine(sub, actor?.TeamID ?? CharacterTeamType.None))
            {
                failReasonKey = "xe.linkfail.outpostprotected";
                return false;
            }

            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    failReasonKey = "xe.result.characterincapacitated";
                    return false;
                }

                if (!XeDebugMode.Enabled)
                {
                    if (sub.TeamID != CharacterTeamType.None && actor.TeamID != CharacterTeamType.None && sub.TeamID != actor.TeamID)
                    {
                        failReasonKey = "xe.linkfail.notsameteam";
                        return false;
                    }

                    if (Vector2.Distance(actor.WorldPosition, target.WorldPosition) > MaxPackDistance)
                    {
                        failReasonKey = "xe.result.outofrange";
                        return false;
                    }

                    foreach (var ic in target.GetComponents<ItemContainer>())
                    {
                        if (ic != null && !ic.HasRequiredItems(actor, addMessage: false))
                        {
                            failReasonKey = "xe.result.accessdenied";
                            return false;
                        }
                    }

                    if (Character.CharacterList != null)
                    {
                        foreach (var c in Character.CharacterList)
                        {
                            if (c == null || c.Removed || c.IsDead || ReferenceEquals(c, actor)) { continue; }
                            if (c.SelectedItem == target || c.SelectedSecondaryItem == target)
                            {
                                failReasonKey = "xe.result.accessdenied";
                                return false;
                            }
                        }
                    }

                    if (XeServices.Network != null)
                    {
                        var grid = ResolvePrimarySubmarineGrid(sub);
                        if (grid != null && !XeServices.Network.HasAdminPermission(actor, grid.GridId))
                        {
                            failReasonKey = "xe.result.permissiondenied";
                            return false;
                        }
                    }
                }
            }

            bool hasPhysicalItems = false;
            foreach (var ic in target.GetComponents<ItemContainer>())
            {
                if (ic?.Inventory != null && !ic.Inventory.IsEmpty())
                {
                    hasPhysicalItems = true;
                    break;
                }
            }
            bool hasExternalOverflow = XenoEnergistics.Compat.XeContainerLogicalStock.HasExternalOverflow(target);
            if (hasPhysicalItems || hasExternalOverflow)
            {
                if (!allowVacuumToMe)
                {
                    failReasonKey = "xe.relocator.notempty";
                    return false;
                }

                var grid = ResolvePrimarySubmarineGrid(sub);
                if (Authority.IsServerAuthority)
                {
                    if (grid == null || !grid.IsOnline || XeServices.Storage == null)
                    {
                        failReasonKey = "xe.relocator.nogridforvacuum";
                        return false;
                    }
                }
                else
                {
                    bool hasOnlineOrCtrl = (grid != null && grid.IsOnline) || HasSubmarineController(sub);
                    if (!hasOnlineOrCtrl)
                    {
                        failReasonKey = "xe.relocator.nogridforvacuum";
                        return false;
                    }
                }
            }

            if (target.GetComponent<ConnectionPanel>()?.Connections is { } conns)
            {
                for (int i = 0; i < conns.Count; i++)
                {
                    if (conns[i]?.Wires != null && conns[i].Wires.Count > 0)
                    {
                        failReasonKey = "xe.relocator.haswires";
                        return false;
                    }
                }
            }

            failReasonKey = string.Empty;
            return true;
        }

        public static XeCommandResult ExecutePackFixture(Character? actor, ushort targetEntityId, bool vacuumToMe = false)
        {
            if (targetEntityId == 0 || Entity.FindEntityByID(targetEntityId) is not Item target)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (!EvaluatePackTarget(actor, target, out string failKey, allowVacuumToMe: vacuumToMe))
            {
                return XeCommandResult.Fail(MapFailCode(failKey), failKey);
            }

            int vacuumedCount = 0;
            bool hasContents = XenoEnergistics.Compat.XeContainerLogicalStock.HasExternalOverflow(target);
            if (!hasContents)
            {
                foreach (var ic in target.GetComponents<ItemContainer>())
                {
                    if (ic?.Inventory != null && !ic.Inventory.IsEmpty())
                    {
                        hasContents = true;
                        break;
                    }
                }
            }
            if (hasContents)
            {
                var subForGrid = target.Submarine;
                var grid = subForGrid != null ? ResolvePrimarySubmarineGrid(subForGrid) : null;
                if (grid == null || !grid.IsOnline || XeServices.Storage == null)
                {
                    return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.relocator.nogridforvacuum");
                }

                vacuumedCount = XeServices.Storage.VacuumContainerIntoGrid(grid.GridId, target, actor, out int remainingCount, out _);
                bool anyLeft = remainingCount > 0 || XenoEnergistics.Compat.XeContainerLogicalStock.HasExternalOverflow(target);
                if (!anyLeft)
                {
                    foreach (var ic in target.GetComponents<ItemContainer>())
                    {
                        if (ic?.Inventory != null && !ic.Inventory.IsEmpty())
                        {
                            anyLeft = true;
                            break;
                        }
                    }
                }
                if (anyLeft)
                {
                    return XeCommandResult.Fail(XeResultCode.ContainerFull, "xe.relocator.vacuumpartial");
                }
            }

            if (!ItemPrefab.Prefabs.TryGet(PackedFixturePrefabId, out ItemPrefab? packedPrefab) || packedPrefab == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            // Capture metadata before removing target
            string prefabId = target.Prefab.Identifier.Value;
            string displayName = target.Name ?? target.Prefab.Name?.Value ?? prefabId;
            float condPct = target.MaxCondition <= 0f ? 100f : Math.Clamp(target.ConditionPercentage, 1f, 100f);
            int quality = target.Quality;
            float scale = target.Scale;
            bool flippedX = target.FlippedX;
            string tagsCsv = JoinTags(target.GetTags());
            Color clr = target.SpriteColor;
            string colorRgba = $"{clr.R},{clr.G},{clr.B},{clr.A}";
            Vector2 dropPos = actor?.WorldPosition ?? target.WorldPosition;
            Submarine? sub = target.Submarine;

            // Clean up any dynamic bus links or XE bindings referencing this entity
            if (XeServices.Network != null)
            {
                var buses = XeNodeRegistry.GetNodes();
                for (int i = 0; i < buses.Count; i++)
                {
                    var b = buses[i];
                    if (b != null && !b.Removed && XeLinkerComponent.IsController(b))
                    {
                        XeServices.Network.TryUnlinkBusFromContainer(b.ID, target.ID);
                    }
                }
            }
            XeVanillaDisplayService.OnItemRemoved(target);
            XeWirelessPowerGridService.OnItemRemoved(target);

            void PopulatePacked(Item spawned)
            {
                if (spawned == null || spawned.Removed) { return; }
                if (spawned.GetComponent<XePackedFixtureComponent>() is { } comp)
                {
                    comp.TargetPrefabId = prefabId;
                    comp.TargetDisplayName = displayName;
                    comp.SavedConditionPct = condPct;
                    comp.SavedQuality = quality;
                    comp.SavedScale = scale;
                    comp.SavedFlippedX = flippedX;
                    comp.SavedTags = tagsCsv;
                    comp.SavedColorRgba = colorRgba;
                    NotifyPackedFixtureSynced(spawned.ID, comp);
                }
            }

            if (actor?.Inventory != null)
            {
                Entity.Spawner.AddItemToSpawnQueue(
                    packedPrefab,
                    actor.Inventory,
                    condition: null,
                    quality: null,
                    onSpawned: PopulatePacked,
                    spawnIfInventoryFull: true);
            }
            else if (sub != null)
            {
                Entity.Spawner.AddItemToSpawnQueue(
                    packedPrefab,
                    dropPos - sub.Position,
                    sub,
                    onSpawned: PopulatePacked);
            }
            else
            {
                Entity.Spawner.AddItemToSpawnQueue(
                    packedPrefab,
                    dropPos,
                    onSpawned: PopulatePacked);
            }

            Entity.Spawner.AddEntityToRemoveQueue(target);
            XeServices.Network?.MarkTopologyDirty(target.ID);
            return vacuumedCount > 0
                ? XeCommandResult.Ok(vacuumedCount, "xe.relocator.msg.vacuumpacked")
                : XeCommandResult.Ok(1, "xe.relocator.msg.packed");
        }

        public static XeCommandResult ExecuteDeployFixture(Character? actor, ushort packedItemId, Vector2 worldPosition, bool flippedX)
        {
            if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
            {
                return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
            }

            if (packedItemId == 0 ||
                Entity.FindEntityByID(packedItemId) is not Item packedItem ||
                packedItem.Removed ||
                packedItem.IsInRemoveQueue ||
                packedItem.GetComponent<XePackedFixtureComponent>() is not { } comp)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (!XeDebugMode.Enabled)
            {
                bool carriedByActor = ReferenceEquals(packedItem.GetRootInventoryOwner(), actor);
                bool nearbyWorld = packedItem.ParentInventory == null &&
                                   packedItem.Submarine == actor!.Submarine &&
                                   Vector2.DistanceSquared(actor.WorldPosition, packedItem.WorldPosition) <= 320f * 320f &&
                                   packedItem.IsInteractable(actor);
                if (!carriedByActor && !nearbyWorld)
                {
                    return XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange");
                }
            }

            if (string.IsNullOrWhiteSpace(comp.TargetPrefabId) ||
                !ItemPrefab.Prefabs.TryGet(new Identifier(comp.TargetPrefabId), out ItemPrefab? targetPrefab) ||
                targetPrefab == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            var eval = EvaluateDeployPlacement(actor, targetPrefab, comp.SavedScale, worldPosition, packedItem.ID);
            if (!eval.IsValid)
            {
                XeResultCode code = eval.FailReasonKey switch
                {
                    "xe.result.characterincapacitated" => XeResultCode.CharacterIncapacitated,
                    "xe.linkfail.outpostprotected" => XeResultCode.Unauthorized,
                    "xe.result.outofrange" => XeResultCode.OutOfRange,
                    _ => XeResultCode.InvalidTarget
                };
                return XeCommandResult.Fail(code, eval.FailReasonKey);
            }

            var sub = actor!.Submarine!;
            Vector2 localPos = eval.SnappedWorldPosition - sub.Position;
            var targetHull = eval.TargetHull;

            if (!XeDebugMode.Enabled && XeServices.Network != null)
            {
                var grid = ResolvePrimarySubmarineGrid(sub);
                if (grid != null && !XeServices.Network.HasAdminPermission(actor, grid.GridId))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            float savedScale = comp.SavedScale;
            float savedCondPct = comp.SavedConditionPct;
            string savedTags = comp.SavedTags;
            string savedColor = comp.SavedColorRgba;
            float? spawnCond = targetPrefab.Health > 0f
                ? targetPrefab.Health * (Math.Clamp(savedCondPct, 1f, 100f) / 100f)
                : null;

            Entity.Spawner.AddItemToSpawnQueue(
                targetPrefab,
                localPos,
                sub,
                condition: spawnCond,
                quality: comp.SavedQuality,
                onSpawned: spawned =>
                {
                    if (spawned == null || spawned.Removed) { return; }
                    if (savedScale > 0.05f)
                    {
                        spawned.Scale = savedScale;
                    }
                    if (spawned.FlippedX != flippedX)
                    {
                        spawned.FlipX(relativeToSub: false);
                    }
                    if (!string.IsNullOrWhiteSpace(savedTags))
                    {
                        var parts = savedTags.Split(',', StringSplitOptions.RemoveEmptyEntries);
                        for (int i = 0; i < parts.Length; i++)
                        {
                            string t = parts[i].Trim();
                            if (!string.IsNullOrEmpty(t))
                            {
                                spawned.AddTag(t.ToIdentifier());
                            }
                        }
                    }
                    if (TryParseColorRgba(savedColor, out var parsedColor))
                    {
                        spawned.SpriteColor = parsedColor;
                    }
                    spawned.CurrentHull = Hull.FindHull(spawned.WorldPosition, targetHull);
                    if (spawned.GetComponent<Holdable>() is { } h && h.Attachable)
                    {
                        h.AttachToWall();
#if SERVER
                        if (GameMain.NetworkMember is { IsServer: true })
                        {
                            spawned.CreateServerEvent(h);
                        }
#endif
                    }
#if SERVER
                    if (GameMain.NetworkMember is { IsServer: true })
                    {
                        SyncDeployedEditableProperties(spawned);
                    }
#endif
                });

            Entity.Spawner.AddEntityToRemoveQueue(packedItem);
            return XeCommandResult.Ok(1, "xe.relocator.msg.deployed");
        }

#if SERVER
        private static readonly Identifier[] SyncedDeployedPropNames =
        {
            new("Scale"),
            new("Tags"),
            new("SpriteColor")
        };

        private static readonly System.Reflection.MethodInfo? ServerCreateEntityEventMethod =
            HarmonyLib.AccessTools.Method(
                typeof(Barotrauma.Networking.GameServer),
                "CreateEntityEvent",
                new[]
                {
                    typeof(Barotrauma.Networking.INetSerializable),
                    typeof(Barotrauma.Networking.NetEntityEvent.IData),
                    typeof(Option<uint>)
                });

        private static void SyncDeployedEditableProperties(Item spawned)
        {
            if (GameMain.Server == null || spawned == null || spawned.Removed)
            {
                return;
            }

            if (ServerCreateEntityEventMethod != null)
            {
                ServerCreateEntityEventMethod.Invoke(GameMain.Server, new object?[]
                {
                    spawned,
                    new Item.FlipItemEventData(spawned.FlippedX, spawned.FlippedY),
                    default(Option<uint>)
                });
                for (int i = 0; i < SyncedDeployedPropNames.Length; i++)
                {
                    if (spawned.SerializableProperties != null &&
                        spawned.SerializableProperties.TryGetValue(SyncedDeployedPropNames[i], out var prop) &&
                        prop.GetAttribute<Editable>() != null)
                    {
                        ServerCreateEntityEventMethod.Invoke(GameMain.Server, new object?[]
                        {
                            spawned,
                            new Item.ChangePropertyEventData(prop, spawned),
                            default(Option<uint>)
                        });
                    }
                }
            }
            spawned.CreateStatusEvent(loadingRound: false);
        }
#endif

        private static XeGridSnapshot? ResolvePrimarySubmarineGrid(Submarine sub)
        {
            if (XeServices.Network == null) { return null; }
            var grids = XeServices.Network.GetAllGrids();
            XeGridSnapshot? fallback = null;
            for (int i = 0; i < grids.Count; i++)
            {
                var g = grids[i];
                if (g.ControllerId != 0 && Entity.FindEntityByID(g.ControllerId) is Item cItem && cItem.Submarine == sub)
                {
                    if (g.IsOnline) { return g; }
                    fallback ??= g;
                }
            }
            return fallback;
        }

        private static bool HasSubmarineController(Submarine sub)
        {
            var nodes = XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n != null && !n.Removed && n.ParentInventory == null && n.Submarine == sub && n.GetComponent<XeControllerComponent>() != null)
                {
                    return true;
                }
            }
            return false;
        }

        private static XeResultCode MapFailCode(string key) => key switch
        {
            "xe.result.characterincapacitated" => XeResultCode.CharacterIncapacitated,
            "xe.result.outofrange" => XeResultCode.OutOfRange,
            "xe.result.permissiondenied" => XeResultCode.PermissionDenied,
            "xe.linkfail.notsameteam" => XeResultCode.Unauthorized,
            "xe.linkfail.outpostprotected" => XeResultCode.Unauthorized,
            "xe.relocator.vacuumpartial" => XeResultCode.ContainerFull,
            _ => XeResultCode.InvalidTarget
        };

        private static string JoinTags(IReadOnlyCollection<Identifier>? tags)
        {
            if (tags == null || tags.Count == 0) { return string.Empty; }
            var list = new List<string>(tags.Count);
            foreach (var t in tags)
            {
                if (!t.IsEmpty) { list.Add(t.Value); }
            }
            return string.Join(",", list);
        }

        private static bool TryParseColorRgba(string? raw, out Color color)
        {
            color = Color.White;
            if (string.IsNullOrWhiteSpace(raw)) { return false; }
            var parts = raw.Split(',');
            if (parts.Length < 3) { return false; }
            if (!byte.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r) ||
                !byte.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g) ||
                !byte.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b))
            {
                return false;
            }
            byte a = 255;
            if (parts.Length >= 4 && byte.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte parsedA))
            {
                a = parsedA;
            }
            color = new Color(r, g, b, a);
            return true;
        }
    }
}
