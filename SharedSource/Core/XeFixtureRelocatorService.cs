using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    public sealed class XePackedVanillaLink
    {
        public ushort EntityId { get; set; }
        public bool Outgoing { get; set; }
        public bool Incoming { get; set; }
        public string? PrefabId { get; set; }
        public string? SubName { get; set; }
        public float? LocalX { get; set; }
        public float? LocalY { get; set; }
        public string? DisplayName { get; set; }
    }

    public static class XeFixtureRelocatorService
    {
        public const float MaxPackDistance = 220f;
        public const float MaxDeployDistance = 260f;
        public const int MaxSavedVanillaLinks = 32;
        public const int MaxSavedVanillaLinksJsonLength = 4096;

        public const byte LinkDirOutgoing = 1;
        public const byte LinkDirIncoming = 2;

        public static event Action<ushort, XePackedFixtureComponent>? OnPackedFixtureSynced;
        public static event Action<ushort, ushort[], byte[], bool, string, string>? OnVanillaLinksRestored;

        public static void NotifyPackedFixtureSynced(ushort itemId, XePackedFixtureComponent comp)
        {
            if (itemId == 0 || comp == null) { return; }
            OnPackedFixtureSynced?.Invoke(itemId, comp);
        }

        public static string SerializeVanillaLinks(IReadOnlyList<XePackedVanillaLink>? links)
        {
            if (links == null || links.Count == 0) { return string.Empty; }
            int take = Math.Min(links.Count, MaxSavedVanillaLinks);
            var sanitized = new List<XePackedVanillaLink>(take);
            for (int i = 0; i < take; i++)
            {
                var l = links[i];
                if (l == null || (!l.Outgoing && !l.Incoming)) { continue; }
                if (l.EntityId == 0 && string.IsNullOrWhiteSpace(l.PrefabId)) { continue; }
                sanitized.Add(new XePackedVanillaLink
                {
                    EntityId = l.EntityId,
                    Outgoing = l.Outgoing,
                    Incoming = l.Incoming,
                    PrefabId = string.IsNullOrWhiteSpace(l.PrefabId) ? null : l.PrefabId.Trim(),
                    SubName = string.IsNullOrWhiteSpace(l.SubName) ? null : l.SubName.Trim(),
                    LocalX = l.LocalX.HasValue && float.IsFinite(l.LocalX.Value) ? l.LocalX : null,
                    LocalY = l.LocalY.HasValue && float.IsFinite(l.LocalY.Value) ? l.LocalY : null,
                    DisplayName = string.IsNullOrWhiteSpace(l.DisplayName) ? null : l.DisplayName.Trim()
                });
            }
            if (sanitized.Count == 0) { return string.Empty; }
            string json = XePersistentJson.SerializeArray(sanitized);
            return json.Length <= MaxSavedVanillaLinksJsonLength ? json : string.Empty;
        }

        public static bool TryDeserializeVanillaLinks(string? json, out List<XePackedVanillaLink> links)
        {
            return XePersistentJson.TryDeserializeArray(
                json,
                MaxSavedVanillaLinksJsonLength,
                out links,
                validateAndNormalize: l =>
                {
                    if (!l.Outgoing && !l.Incoming) { return false; }
                    if (l.LocalX.HasValue && !float.IsFinite(l.LocalX.Value)) { l.LocalX = null; }
                    if (l.LocalY.HasValue && !float.IsFinite(l.LocalY.Value)) { l.LocalY = null; }
                    return l.EntityId != 0 || !string.IsNullOrWhiteSpace(l.PrefabId);
                });
        }

        public static string RemapSerializedVanillaLinks(string? json, Func<int, ushort> remapId)
        {
            if (string.IsNullOrWhiteSpace(json) || remapId == null) { return string.Empty; }
            if (!TryDeserializeVanillaLinks(json, out var parsed))
            {
                // Preserve corrupt/oversized raw blob verbatim read-only
                return json;
            }
            if (parsed.Count == 0) { return string.Empty; }
            var remapped = new List<XePackedVanillaLink>(parsed.Count);
            for (int i = 0; i < parsed.Count && remapped.Count < MaxSavedVanillaLinks; i++)
            {
                var l = parsed[i];
                ushort mapped = l.EntityId != 0 ? remapId(l.EntityId) : (ushort)0;
                if (mapped != 0 || !string.IsNullOrWhiteSpace(l.PrefabId))
                {
                    remapped.Add(new XePackedVanillaLink
                    {
                        EntityId = mapped,
                        Outgoing = l.Outgoing,
                        Incoming = l.Incoming,
                        PrefabId = string.IsNullOrWhiteSpace(l.PrefabId) ? null : l.PrefabId.Trim(),
                        SubName = string.IsNullOrWhiteSpace(l.SubName) ? null : l.SubName.Trim(),
                        LocalX = l.LocalX.HasValue && float.IsFinite(l.LocalX.Value) ? l.LocalX : null,
                        LocalY = l.LocalY.HasValue && float.IsFinite(l.LocalY.Value) ? l.LocalY : null,
                        DisplayName = string.IsNullOrWhiteSpace(l.DisplayName) ? null : l.DisplayName.Trim()
                    });
                }
            }
            return SerializeVanillaLinks(remapped);
        }

        public static bool IsUnsafeStructuralLinkPartner(MapEntity? partner)
        {
            if (partner == null || partner.Removed) { return false; }
            if (partner is not Item pItem) { return true; }
            if (XeNodeRegistry.IsXeNodeItem(pItem)) { return false; }
            return pItem.HasTag(TurretAmmoSourceTag) ||
                   pItem.GetComponent<Turret>() != null ||
                   pItem.GetComponent<DockingPort>() != null ||
                   pItem.GetComponent<Door>() != null ||
                   pItem.GetComponent<Reactor>() != null ||
                   pItem.GetComponent<Engine>() != null ||
                   pItem.GetComponent<Pump>() != null ||
                   pItem.GetComponent<Vent>() != null ||
                   pItem.GetComponent<Steering>() != null ||
                   pItem.GetComponentByName(OxygenGeneratorComp) != null;
        }

        private static List<XePackedVanillaLink> CaptureSafeVanillaLinks(Item target)
        {
            var byId = new Dictionary<ushort, XePackedVanillaLink>();
            var sub = target.Submarine;
            if (sub == null) { return new List<XePackedVanillaLink>(); }

            XePackedVanillaLink GetOrAdd(Item partner)
            {
                if (!byId.TryGetValue(partner.ID, out var entry))
                {
                    var anchor = XeEntityAnchor.Capture(partner);
                    entry = new XePackedVanillaLink
                    {
                        EntityId = partner.ID,
                        PrefabId = anchor.IsValid ? anchor.PrefabId : null,
                        SubName = string.IsNullOrEmpty(anchor.SubName) ? null : anchor.SubName,
                        LocalX = anchor.IsValid ? anchor.LocalX : null,
                        LocalY = anchor.IsValid ? anchor.LocalY : null,
                        DisplayName = partner.Name ?? partner.Prefab?.Name?.Value ?? partner.Prefab?.Identifier.Value
                    };
                    byId[partner.ID] = entry;
                }
                return entry;
            }

            if (target.linkedTo != null)
            {
                for (int i = 0; i < target.linkedTo.Count; i++)
                {
                    if (target.linkedTo[i] is Item p && !p.Removed && p.ID != target.ID &&
                        p.Submarine == sub && !XeNodeRegistry.IsXeNodeItem(p) && !IsUnsafeStructuralLinkPartner(p))
                    {
                        GetOrAdd(p).Outgoing = true;
                    }
                }
            }

            var subItems = sub.GetItems(alsoFromConnectedSubs: false);
            for (int i = 0; i < subItems.Count; i++)
            {
                var p = subItems[i];
                if (p == null || p.Removed || p.ID == target.ID || p.linkedTo == null || p.linkedTo.Count == 0) { continue; }
                if (XeNodeRegistry.IsXeNodeItem(p) || IsUnsafeStructuralLinkPartner(p)) { continue; }
                if (p.linkedTo.Contains(target))
                {
                    GetOrAdd(p).Incoming = true;
                }
            }

            var list = new List<XePackedVanillaLink>(byId.Values);
            list.Sort((a, b) => a.EntityId.CompareTo(b.EntityId));
            if (list.Count > MaxSavedVanillaLinks)
            {
                list.RemoveRange(MaxSavedVanillaLinks, list.Count - MaxSavedVanillaLinks);
            }
            return list;
        }

        private static Item? ResolveSavedLinkPartnerOnSub(Submarine sub, XePackedVanillaLink link, ushort ignoreId)
        {
            if (!string.IsNullOrWhiteSpace(link.SubName) &&
                !string.IsNullOrWhiteSpace(sub.Info?.Name) &&
                !string.Equals(link.SubName.Trim(), sub.Info.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (link.EntityId != 0 &&
                Entity.FindEntityByID(link.EntityId) is Item byId &&
                !byId.Removed &&
                byId.ID != ignoreId &&
                byId.Submarine == sub &&
                !XeNodeRegistry.IsXeNodeItem(byId) &&
                !IsUnsafeStructuralLinkPartner(byId) &&
                (string.IsNullOrWhiteSpace(link.PrefabId) ||
                 string.Equals(byId.Prefab?.Identifier.Value, link.PrefabId, StringComparison.OrdinalIgnoreCase)))
            {
                return byId;
            }

            if (XeEntityAnchor.TryFromNullable(link.PrefabId, link.SubName, link.LocalX, link.LocalY, out var anchor))
            {
                return anchor.ResolveBestMatch(
                    sub,
                    cand => cand.Submarine == sub &&
                            cand.ID != ignoreId &&
                            !XeNodeRegistry.IsXeNodeItem(cand) &&
                            !IsUnsafeStructuralLinkPartner(cand),
                    alsoFromConnectedSubs: false,
                    requireSubNameMatch: true);
            }
            return null;
        }

        public static void ApplySyncedVanillaLinks(
            Item spawned,
            ushort[]? partnerIds,
            byte[]? directionMasks,
            bool displaySideBySide,
            string? overrideName = null,
            string? description = null)
        {
            if (spawned == null || spawned.Removed) { return; }
            spawned.DisplaySideBySideWhenLinked = displaySideBySide;
            if (!string.IsNullOrEmpty(overrideName))
            {
                spawned.OverrideName = new RawLString(overrideName);
            }
            if (!string.IsNullOrEmpty(description))
            {
                spawned.Description = description;
            }
            if (partnerIds == null || directionMasks == null || spawned.Submarine == null) { return; }
            int count = Math.Min(partnerIds.Length, directionMasks.Length);
            for (int i = 0; i < count; i++)
            {
                ushort pid = partnerIds[i];
                byte mask = directionMasks[i];
                if (pid == 0 || pid == spawned.ID || mask == 0) { continue; }
                if (Entity.FindEntityByID(pid) is not Item partner || partner.Removed || partner.Submarine != spawned.Submarine)
                {
                    continue;
                }
                if ((mask & LinkDirOutgoing) != 0 && spawned.linkedTo != null && !spawned.linkedTo.Contains(partner))
                {
                    spawned.linkedTo.Add(partner);
                }
                if ((mask & LinkDirIncoming) != 0 && partner.linkedTo != null && !partner.linkedTo.Contains(spawned))
                {
                    partner.linkedTo.Add(spawned);
                }
            }
        }

        private static readonly Identifier PackedFixturePrefabId = XeIds.PackedFixture;
        private static readonly Identifier JunctionBoxTag = new("junctionbox");
        private static readonly Identifier DontTakeTag = XeTags.DontTakeItems;
        private static readonly Identifier HiddenTag = XeTags.Hidden;
        private static readonly Identifier TurretAmmoSourceTag = XeTags.TurretAmmoSource;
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
            if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(target))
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
            if (target.DisallowSelling ||
                XenoEnergistics.Storage.XeVaultSerializer.HasRestrictedOriginOrStealingFlags(target) ||
                XenoEnergistics.Core.XeMissionBridge.IsProtectedMissionItem(target) ||
                XenoEnergistics.Compat.HomeAndHarborCompat.IsTrackedColonyResourceItem(target) ||
                target.GetComponent<ConnectionPanel>()?.Locked == true)
            {
                return false;
            }
            if (IsProtectedThirdPartyVirtualMachine(target) ||
                XenoEnergistics.Storage.XeVaultSerializer.HasSaveableThirdPartyComponent(target, excludeAdaptedHostComponents: true))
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
                    if (!XePermissionGuard.IsSameTeamForSubmarineAccess(actor, sub))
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
                        if (ic != null && !XePermissionGuard.CanAccessContainer(ic, actor))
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
                        if (!HasAdminPermissionAcrossConnectedSubs(actor, sub))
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
            if (XenoEnergistics.Compat.XeExternalStorageRegistry.HasLockedOrUncertainStorage(target))
            {
                failReasonKey = "xe.relocator.notempty";
                return false;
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

            if (target!.linkedTo != null)
            {
                for (int i = 0; i < target.linkedTo.Count; i++)
                {
                    if (IsUnsafeStructuralLinkPartner(target.linkedTo[i]))
                    {
                        failReasonKey = "xe.relocator.linkedmachine";
                        return false;
                    }
                }
            }
            if (target.Submarine != null)
            {
                var subItems = target.Submarine.GetItems(alsoFromConnectedSubs: false);
                for (int i = 0; i < subItems.Count; i++)
                {
                    var p = subItems[i];
                    if (p == null || p.Removed || p.ID == target.ID || p.linkedTo == null || !p.linkedTo.Contains(target)) { continue; }
                    if (IsUnsafeStructuralLinkPartner(p))
                    {
                        failReasonKey = "xe.relocator.linkedmachine";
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

            if (Entity.Spawner == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (!ItemPrefab.Prefabs.TryGet(PackedFixturePrefabId, out ItemPrefab? packedPrefab) || packedPrefab == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            // Capture metadata before removing target
            string prefabId = target.Prefab.Identifier.Value;
            string displayName = target.Name ?? target.Prefab.Name?.Value ?? prefabId;
            float condPct = target.MaxCondition <= 0f ? 100f : Math.Clamp(target.ConditionPercentage, 0f, 100f);
            int quality = target.Quality;
            float scale = target.Scale;
            bool flippedX = target.FlippedX;
            string tagsCsv = JoinTags(target.GetTags());
            Color clr = target.SpriteColor;
            string colorRgba = $"{clr.R},{clr.G},{clr.B},{clr.A}";
            string savedOverrideName = target.OverrideName?.Value ?? string.Empty;
            string defaultDesc = target.Prefab.Description?.Value ?? string.Empty;
            string savedDesc = !string.IsNullOrEmpty(target.Description) && !string.Equals(target.Description, defaultDesc, StringComparison.Ordinal)
                ? target.Description
                : string.Empty;
            bool savedDisplaySideBySide = target.DisplaySideBySideWhenLinked;
            string savedLinksJson = SerializeVanillaLinks(CaptureSafeVanillaLinks(target));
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
            XeSessionLifecycle.NotifyItemRemovedFromWorld(target);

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
                    comp.SavedOverrideName = savedOverrideName;
                    comp.SavedDescription = savedDesc;
                    comp.SavedDisplaySideBySide = savedDisplaySideBySide;
                    comp.SavedVanillaLinksJson = savedLinksJson;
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
                targetPrefab == null ||
                !IsDeployableFixturePrefab(targetPrefab))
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
                if (!HasAdminPermissionAcrossConnectedSubs(actor, sub))
                {
                    return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                }
            }

            if (Entity.Spawner == null)
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            float savedScale = comp.SavedScale;
            float savedCondPct = comp.SavedConditionPct;
            string savedTags = comp.SavedTags;
            string savedColor = comp.SavedColorRgba;
            string savedOverrideName = comp.SavedOverrideName ?? string.Empty;
            string savedDesc = comp.SavedDescription ?? string.Empty;
            bool savedDisplaySideBySide = comp.SavedDisplaySideBySide;
            string savedLinksJson = comp.SavedVanillaLinksJson ?? string.Empty;
            TryDeserializeVanillaLinks(savedLinksJson, out var savedLinks);
            int expectedRestoredLinks = 0;
            for (int li = 0; li < savedLinks.Count; li++)
            {
                if (ResolveSavedLinkPartnerOnSub(sub, savedLinks[li], ignoreId: 0) != null)
                {
                    expectedRestoredLinks++;
                }
            }
            float? spawnCond = targetPrefab.Health > 0f
                ? targetPrefab.Health * (Math.Clamp(savedCondPct, 0f, 100f) / 100f)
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
                        int appliedTags = 0;
                        for (int i = 0; i < parts.Length && appliedTags < 32; i++)
                        {
                            string t = parts[i].Trim();
                            if (string.IsNullOrEmpty(t) || IsRestrictedDeployTag(t))
                            {
                                continue;
                            }
                            spawned.AddTag(t.ToIdentifier());
                            appliedTags++;
                        }
                    }
                    if (TryParseColorRgba(savedColor, out var parsedColor))
                    {
                        spawned.SpriteColor = parsedColor;
                    }
                    if (!string.IsNullOrEmpty(savedOverrideName))
                    {
                        spawned.OverrideName = new RawLString(savedOverrideName);
                    }
                    if (!string.IsNullOrEmpty(savedDesc))
                    {
                        spawned.Description = savedDesc;
                    }
                    spawned.DisplaySideBySideWhenLinked = savedDisplaySideBySide;
                    if (savedLinks.Count > 0 && spawned.Submarine != null)
                    {
                        var restoredPartnerIds = new List<ushort>(savedLinks.Count);
                        var restoredMasks = new List<byte>(savedLinks.Count);
                        var seenPartners = new HashSet<ushort>();
                        for (int li = 0; li < savedLinks.Count; li++)
                        {
                            var sl = savedLinks[li];
                            var partner = ResolveSavedLinkPartnerOnSub(spawned.Submarine, sl, spawned.ID);
                            if (partner == null || !seenPartners.Add(partner.ID)) { continue; }
                            byte mask = 0;
                            if (sl.Outgoing)
                            {
                                mask |= LinkDirOutgoing;
                                if (spawned.linkedTo != null && !spawned.linkedTo.Contains(partner))
                                {
                                    spawned.linkedTo.Add(partner);
                                }
                            }
                            if (sl.Incoming)
                            {
                                mask |= LinkDirIncoming;
                                if (partner.linkedTo != null && !partner.linkedTo.Contains(spawned))
                                {
                                    partner.linkedTo.Add(spawned);
                                }
                            }
                            if (mask != 0)
                            {
                                restoredPartnerIds.Add(partner.ID);
                                restoredMasks.Add(mask);
                            }
                        }
                        if (restoredPartnerIds.Count > 0 || savedDisplaySideBySide || !string.IsNullOrEmpty(savedOverrideName) || !string.IsNullOrEmpty(savedDesc))
                        {
                            OnVanillaLinksRestored?.Invoke(
                                spawned.ID,
                                restoredPartnerIds.ToArray(),
                                restoredMasks.ToArray(),
                                savedDisplaySideBySide,
                                savedOverrideName,
                                savedDesc);
                        }
                    }
                    else if (savedDisplaySideBySide || !string.IsNullOrEmpty(savedOverrideName) || !string.IsNullOrEmpty(savedDesc))
                    {
                        OnVanillaLinksRestored?.Invoke(
                            spawned.ID,
                            Array.Empty<ushort>(),
                            Array.Empty<byte>(),
                            savedDisplaySideBySide,
                            savedOverrideName,
                            savedDesc);
                    }
                    spawned.CurrentHull = Hull.FindHull(spawned.WorldPosition, targetHull);
                    if (spawned.GetComponent<Holdable>() is { } h && h.Attachable)
                    {
                        h.AttachToWall();
#if SERVER
                        if (Authority.IsMultiplayerServer)
                        {
                            spawned.CreateServerEvent(h);
                        }
#endif
                    }
#if SERVER
                    if (Authority.IsMultiplayerServer)
                    {
                        SyncDeployedEditableProperties(spawned);
                    }
#endif
                });

            Entity.Spawner.AddEntityToRemoveQueue(packedItem);
            if (savedLinks.Count > 0)
            {
                return expectedRestoredLinks > 0
                    ? XeCommandResult.Ok(expectedRestoredLinks, "xe.relocator.msg.deployedlinks")
                    : XeCommandResult.Ok(1, "xe.relocator.msg.deployedlinkscleared");
            }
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
            if (!Authority.IsMultiplayerServer || spawned == null || spawned.Removed)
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

        private static bool IsDeployableFixturePrefab(ItemPrefab prefab)
        {
            if (prefab == null || prefab.Identifier.IsEmpty) { return false; }
            if (prefab.Identifier.Value.StartsWith("xe_", StringComparison.OrdinalIgnoreCase)) { return false; }
            if (prefab.Tags.Contains(DontTakeTag) || prefab.Tags.Contains(HiddenTag) || prefab.Tags.Contains(TurretAmmoSourceTag))
            {
                return false;
            }
            for (int i = 0; i < UnpackableExternalStorageTags.Length; i++)
            {
                if (prefab.Tags.Contains(UnpackableExternalStorageTags[i])) { return false; }
            }
            if (prefab.ConfigElement == null) { return false; }

            bool hasContainer = false;
            bool hasPowerTransfer = false;
            bool hasRelay = false;
            foreach (var child in prefab.ConfigElement.Elements())
            {
                string name = child.Name.LocalName;
                if (name.Equals("Reactor", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Engine", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Pump", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("OxygenGenerator", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Steering", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Sonar", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("MiniMap", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Turret", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Door", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("DockingPort", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Fabricator", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Deconstructor", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("PowerContainer", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Vent", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Ladder", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Controller", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("MedicalFabricator", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("ResearchStation", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (name.Equals("ItemContainer", StringComparison.OrdinalIgnoreCase)) { hasContainer = true; }
                if (name.Equals("PowerTransfer", StringComparison.OrdinalIgnoreCase)) { hasPowerTransfer = true; }
                if (name.Equals("RelayComponent", StringComparison.OrdinalIgnoreCase)) { hasRelay = true; }
            }
            return hasContainer || hasRelay || (hasPowerTransfer && prefab.Tags.Contains(JunctionBoxTag));
        }

        private static bool HasAdminPermissionAcrossConnectedSubs(Character? actor, Submarine sub)
        {
            if (actor == null || XeServices.Network == null || XeDebugMode.Enabled) { return true; }
            var allowedSubs = new HashSet<Submarine>(sub.GetConnectedSubs());
            var grids = XeServices.Network.GetAllGrids();
            for (int i = 0; i < grids.Count; i++)
            {
                var g = grids[i];
                if (g.ControllerId == 0 || Entity.FindEntityByID(g.ControllerId) is not Item cItem || cItem.Submarine == null) { continue; }
                if (!allowedSubs.Contains(cItem.Submarine)) { continue; }
                if (!SubmarineBoundaryGuard.IsPlayerManagedSubmarine(cItem.Submarine, actor.TeamID)) { continue; }
                if (!XeServices.Network.HasAdminPermission(actor, g.GridId))
                {
                    return false;
                }
            }
            return true;
        }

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
            "xe.relocator.linkedmachine" => XeResultCode.InvalidTarget,
            _ => XeResultCode.InvalidTarget
        };

        private static readonly HashSet<string> RestrictedDeployTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "donttakeitems",
            "dontsellitems",
            "ignoredbyai",
            "missionitem",
            "stolen",
            "allowstealing",
            "allowcleanup"
        };

        private static bool IsRestrictedDeployTag(string tag)
        {
            return tag.Length > 48 || RestrictedDeployTags.Contains(tag);
        }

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
