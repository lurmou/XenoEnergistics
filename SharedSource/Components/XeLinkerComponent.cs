using System;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Handheld XE Linker tool component (shared/server logic; UI overlay in XeLinkerComponent.Client.cs).
    /// </summary>
    public partial class XeLinkerComponent : ItemComponent
    {
#if CLIENT
        private const long UseDebounceMs = 250;

        private long _lastUseTickMs;
        private long _lastSecondaryTickMs;
#endif

        public float MaxLinkDistance => DynamicLinkJournal.DefaultMaxLinkDistance;
        public int MaxTargetsPerBus => DynamicLinkJournal.DefaultMaxTargetsPerBus;

        public ushort SelectedBusId { get; set; }

        public Item? SelectedBusItem
        {
            get
            {
                if (SelectedBusId == 0) { return null; }
                return Entity.FindEntityByID(SelectedBusId) is Item source &&
                       !source.Removed &&
                       IsController(source)
                    ? source
                    : null;
            }
        }

        public bool HasSelectedBus => SelectedBusItem != null;
        public bool HasSelectedController => SelectedBusItem is { } s && IsController(s);

        public XeLinkerComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public void ClearSelection()
        {
            SelectedBusId = 0;
        }

        public XeLinkFailReason EvaluateTarget(Item? targetContainer)
        {
            if (!HasSelectedBus || targetContainer == null || targetContainer.Removed)
            {
                return XeLinkFailReason.InvalidEntity;
            }

            if (XeServices.Network == null)
            {
                return XeLinkFailReason.InvalidEntity;
            }

            XeServices.Network.CanLinkBusToContainer(SelectedBusId, targetContainer.ID, out var reason);
            return reason;
        }

        private static readonly Identifier TerminalIdKey = "xe_terminal".ToIdentifier();
        private static readonly Identifier TerminalComponentKey = "XeTerminalComponent".ToIdentifier();
        private static readonly Identifier DriveIdKey = "xe_drive".ToIdentifier();
        private static readonly Identifier DriveComponentKey = "XeDriveComponent".ToIdentifier();
        private static readonly Identifier AutoAssemblerIdKey = "xe_auto_assembler".ToIdentifier();
        private static readonly Identifier AutoAssemblerComponentKey = "XeAutoAssemblerComponent".ToIdentifier();
        private static readonly Identifier WirelessTerminalIdKey = "xe_wireless_terminal".ToIdentifier();
        private static readonly Identifier ControllerTagKey = "xe_controller".ToIdentifier();
        private static readonly Identifier ControllerComponentKey = "XeControllerComponent".ToIdentifier();
        private static readonly Identifier DisplayPanelIdKey = "xe_display_panel".ToIdentifier();
        private static readonly Identifier DisplayPanelComponentKey = "XeDisplayPanelComponent".ToIdentifier();
        private static readonly Identifier OxygenGeneratorCompKey = "OxygenGenerator".ToIdentifier();
        private static readonly Identifier RelocatorIdKey = "xe_relocator".ToIdentifier();
        private static readonly Identifier PackedFixtureIdKey = "xe_packed_fixture".ToIdentifier();
        private static readonly Identifier GeneticResearchStationTag = "geneticresearchstation".ToIdentifier();
        private static readonly Identifier OpResearchTerminalId = "op_researchterminal".ToIdentifier();
        private static readonly Identifier ResearchStationId = "researchstation".ToIdentifier();

        public static bool IsHiddenOrNonInteractable(Item? item)
        {
            return !XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(item);
        }

        public static void CollectPrefabAndVariantIds(ItemPrefab? prefab, System.Collections.Generic.ISet<Identifier> target)
        {
            var cur = prefab;
            for (int depth = 0; cur != null && depth < 8; depth++)
            {
                if (!cur.Identifier.IsEmpty)
                {
                    target.Add(cur.Identifier);
                }
                if (cur.VariantOf.IsEmpty || !ItemPrefab.Prefabs.TryGet(cur.VariantOf, out var parent) || ReferenceEquals(parent, cur))
                {
                    break;
                }
                cur = parent;
            }
        }

        public static void CollectFabricatorMatchKeys(Item? item, System.Collections.Generic.ISet<Identifier> target)
        {
            if (item == null || item.Removed) { return; }
            // Mirror vanilla Fabricator.cs:1490 (Identifier == i || item.HasTag(i)) plus VariantOf chain.
            CollectPrefabAndVariantIds(item.Prefab, target);
            foreach (var tag in item.GetTags())
            {
                if (!tag.IsEmpty)
                {
                    target.Add(tag);
                }
            }
        }

        private static readonly Identifier StandardDeconstructorTag = new("deconstructor");

        public static bool IsAutoDeconstructorTagMatch(bool isAutoDecon, Identifier requiredTag)
        {
            return isAutoDecon && requiredTag == StandardDeconstructorTag;
        }

        public static bool MatchesDeconstructRequirement(Item? deconItem, DeconstructItem entry)
        {
            if (deconItem == null || deconItem.Removed) { return false; }
            if (entry.RequiredDeconstructor.Length == 0) { return true; }
            bool isAutoDecon = deconItem.GetComponent<XeAutoAssemblerComponent>()?.SupportsDeconstruct == true;
            // Mirror vanilla Deconstructor.cs:997 (item.HasTag(req) || item.Prefab.Identifier == req) plus VariantOf chain,
            // and treat XE's compact auto-deconstructor as matching the default "deconstructor" requirement (not research stations).
            foreach (var req in entry.RequiredDeconstructor)
            {
                if (IsAutoDeconstructorTagMatch(isAutoDecon, req))
                {
                    return true;
                }
                if (deconItem.HasTag(req) || MatchesPrefabOrVariant(deconItem.Prefab, req))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool MatchesPrefabOrVariant(ItemPrefab? prefab, Identifier targetId)
        {
            var cur = prefab;
            for (int depth = 0; cur != null && depth < 8; depth++)
            {
                if (cur.Identifier == targetId || cur.VariantOf == targetId)
                {
                    return true;
                }
                if (cur.VariantOf.IsEmpty || !ItemPrefab.Prefabs.TryGet(cur.VariantOf, out var parent) || ReferenceEquals(parent, cur))
                {
                    break;
                }
                cur = parent;
            }
            return false;
        }

#if CLIENT
        public XenoEnergistics.Display.XeDisplayConfig? CopiedPanelConfig { get; set; }
        public XenoEnergistics.Display.XeVanillaDisplayBinding? CopiedVanillaBinding { get; set; }
#endif

        public static bool IsDrive(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == DriveIdKey ||
                   item.GetComponentByName(DriveComponentKey) != null;
        }

        public static bool IsAutoAssembler(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == AutoAssemblerIdKey ||
                   item.GetComponentByName(AutoAssemblerComponentKey) != null;
        }

        public static bool IsWirelessTerminal(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == WirelessTerminalIdKey ||
                   (item.GetComponent<XeTerminalComponent>()?.IsWireless == true);
        }

        public static bool IsController(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.HasTag(ControllerTagKey) ||
                   item.GetComponentByName(ControllerComponentKey) != null;
        }

        public static bool IsDisplayPanel(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == DisplayPanelIdKey ||
                   item.GetComponentByName(DisplayPanelComponentKey) != null;
        }

        public static bool IsDisplayTarget(Item? item)
        {
            if (IsHiddenOrNonInteractable(item)) { return false; }
            return IsDisplayPanel(item) || XenoEnergistics.Display.XeVanillaDisplayService.IsVanillaDisplay(item);
        }

        public static bool IsPowerContainer(Item? item)
        {
            if (IsHiddenOrNonInteractable(item) || item!.ParentInventory != null) { return false; }
            return item.GetComponent<PowerContainer>() != null;
        }

        public static bool IsLinkSource(Item? item)
        {
            return IsController(item);
        }

        public static bool IsVanillaFabricator(Item? item)
        {
            if (IsHiddenOrNonInteractable(item)) { return false; }
            var fab = item!.GetComponent<Fabricator>();
            return fab != null && fab.InputContainer?.Inventory is { Capacity: > 0 };
        }

        public static bool IsVanillaDeconstructor(Item? item)
        {
            if (IsHiddenOrNonInteractable(item)) { return false; }
            var decon = item!.GetComponent<Deconstructor>();
            if (decon == null) { return false; }
            // Mirror vanilla Deconstructor.cs / genetic.xml:14: research stations reuse Deconstructor
            // with ShowOutput=false / DeconstructItemsSimultaneously=true and must never accept regular jobs.
            if (decon.DeconstructItemsSimultaneously)
            {
                return false;
            }
#if CLIENT
            if (!decon.ShowOutput)
            {
                return false;
            }
#endif
            if (item.HasTag(GeneticResearchStationTag) ||
                MatchesPrefabOrVariant(item.Prefab, OpResearchTerminalId) ||
                MatchesPrefabOrVariant(item.Prefab, ResearchStationId))
            {
                return false;
            }
            return true;
        }

        public static bool IsAutomationMachine(Item? item)
        {
            return IsAutoAssembler(item) || IsVanillaFabricator(item) || IsVanillaDeconstructor(item);
        }

        public static bool IsLinkableContainer(Item? item)
        {
            if (IsHiddenOrNonInteractable(item)) { return false; }
            if (item!.ParentInventory != null) { return false; }
            if (IsController(item) || IsDrive(item) || IsAutoAssembler(item) || IsWirelessTerminal(item) || IsDisplayPanel(item))
            {
                return false;
            }
            if (item.Prefab.Identifier == TerminalIdKey ||
                item.Prefab.Identifier == RelocatorIdKey ||
                item.Prefab.Identifier == PackedFixtureIdKey ||
                item.GetComponentByName(TerminalComponentKey) != null)
            {
                return false;
            }
            if (item.GetComponent<Fabricator>() != null ||
                item.GetComponent<Deconstructor>() != null ||
                item.GetComponentByName(OxygenGeneratorCompKey) != null ||
                item.GetComponent<Reactor>() != null ||
                item.GetComponent<PowerContainer>() != null ||
                item.GetComponent<Turret>() != null ||
                item.GetComponent<Pump>() != null ||
                item.GetComponent<Engine>() != null)
            {
                return false;
            }
            return item.GetComponent<ItemContainer>() != null;
        }

        public static Item? FindBestLinkSourceAt(Vector2 worldPos, float maxPickRadius = 48f)
        {
            return FindBestItemAt(worldPos, maxPickRadius, IsLinkSource);
        }

        public static Item? FindBestContainerAt(Vector2 worldPos, float maxPickRadius = 48f)
        {
            return FindBestItemAt(worldPos, maxPickRadius, IsLinkableContainer);
        }

        public static Item? FindBestPowerContainerAt(Vector2 worldPos, float maxPickRadius = 48f)
        {
            return FindBestItemAt(worldPos, maxPickRadius, IsPowerContainer);
        }

        public static Item? FindBestWirelessPowerConsumerAt(Vector2 worldPos, float maxPickRadius = 56f)
        {
            return FindBestItemAt(worldPos, maxPickRadius, XenoEnergistics.Power.XeWirelessPowerGridService.IsEligibleConsumer);
        }

        public static Item? FindBestDisplayTargetAt(Vector2 worldPos, float maxPickRadius = 52f)
        {
            return FindBestItemAt(worldPos, maxPickRadius, IsDisplayTarget);
        }

        private static Item? FindBestItemAt(Vector2 worldPos, float maxPickRadius, Func<Item, bool> predicate)
        {
            if (Item.ItemList == null) { return null; }

            Item? best = null;
            float bestDistSq = maxPickRadius * maxPickRadius;
            float broad = Math.Max(maxPickRadius, 240f);
            float broadSq = broad * broad;

            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var candidate = Item.ItemList[i];
                if (IsHiddenOrNonInteractable(candidate) || candidate.ParentInventory != null) { continue; }
                float distSq = Vector2.DistanceSquared(candidate.WorldPosition, worldPos);
                if (distSq > broadSq) { continue; }
                if (!predicate(candidate)) { continue; }

                if (distSq <= bestDistSq || candidate.IsMouseOn(worldPos))
                {
                    if (candidate.IsMouseOn(worldPos))
                    {
                        return candidate;
                    }
                    bestDistSq = distSq;
                    best = candidate;
                }
            }

            return best;
        }

        public override bool Use(float deltaTime, Character character)
        {
            if (character == null || character.Removed || character.IsDead || character.IsIncapacitated)
            {
                return false;
            }

#if CLIENT
            if (character == Character.Controlled)
            {
                long now = Environment.TickCount64;
                if (now - _lastUseTickMs < UseDebounceMs) { return true; }
                _lastUseTickMs = now;

                Vector2 worldPos = character.CursorWorldPosition;
                var source = FindBestLinkSourceAt(worldPos);
                if (source != null)
                {
                    if (!XeDebugMode.Enabled &&
                        (source.Submarine == null ||
                        (source.Submarine.Info?.IsOutpost == true && source.Submarine.TeamID != character.TeamID) ||
                        (source.Submarine.TeamID != CharacterTeamType.None && character.TeamID != CharacterTeamType.None && source.Submarine.TeamID != character.TeamID)))
                    {
                        XeCommandBus.NotifyFeedback(source.ID, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam"));
                        return true;
                    }

                    SelectedBusId = source.ID;
                    string selectedMsg = IsController(source) ? "xe.msg.powerhubselected" : "xe.msg.busselected";
                    XeCommandBus.NotifyFeedback(source.ID, XeCommandResult.Ok(0, selectedMsg));
                    return true;
                }

                var dispTarget = FindBestDisplayTargetAt(worldPos);
                if (dispTarget != null)
                {
                    if (!XeDebugMode.Enabled &&
                        (dispTarget.Submarine == null ||
                        (dispTarget.Submarine.Info?.IsOutpost == true && dispTarget.Submarine.TeamID != character.TeamID) ||
                        (dispTarget.Submarine.TeamID != CharacterTeamType.None && character.TeamID != CharacterTeamType.None && dispTarget.Submarine.TeamID != character.TeamID)))
                    {
                        XeCommandBus.NotifyFeedback(dispTarget.ID, XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.linkfail.notsameteam"));
                        return true;
                    }

                    if (XenoEnergistics.Display.XeVanillaDisplayService.IsVanillaDisplay(dispTarget))
                    {
                        if (CopiedVanillaBinding != null)
                        {
                            var pasted = CopiedVanillaBinding.Clone();
                            pasted.DisplayItemId = dispTarget.ID;
                            XeCommandBus.RequestVanillaDisplayBind(dispTarget.ID, unbind: false, pasted, character);
                            XeCommandBus.NotifyFeedback(dispTarget.ID, XeCommandResult.Ok(1, "xe.display.msg.pasted"));
                        }
                        else
                        {
                            XenoEnergistics.UI.XeVanillaDisplayUiBuilder.OpenForDisplay(dispTarget.ID);
                        }
                        return true;
                    }

                    if (IsDisplayPanel(dispTarget))
                    {
                        ushort masterId = XenoEnergistics.Display.XeDisplayClusterManager.ResolveMasterPanelId(dispTarget.ID);
                        if (CopiedPanelConfig != null)
                        {
                            var cloned = XenoEnergistics.Display.XeDisplayLayoutHelper.CloneConfig(CopiedPanelConfig, keepStandaloneAndGroup: false);
                            var cluster = XenoEnergistics.Display.XeDisplayClusterManager.GetClusterForPanel(masterId);
                            if (cluster != null)
                            {
                                XenoEnergistics.Display.XeDisplayLayoutHelper.ClampLayoutToGrid(cloned, cluster.LogicalCols, cluster.LogicalRows);
                            }
                            XeCommandBus.RequestUpdateDisplayConfig(masterId, cloned, character);
                            XeCommandBus.NotifyFeedback(masterId, XeCommandResult.Ok(1, "xe.display.msg.pasted"));
                        }
                        else
                        {
                            if (Entity.FindEntityByID(masterId) is Item masterItem)
                            {
                                character.SelectedItem = masterItem;
                            }
                            else
                            {
                                XeCommandBus.NotifyFeedback(masterId, XeCommandResult.Ok(0, "xe.display.msg.interacthint"));
                            }
                        }
                        return true;
                    }
                }

                if (HasSelectedController)
                {
                    if (PlayerInput.IsShiftDown())
                    {
                        var roomConsumer = FindBestWirelessPowerConsumerAt(worldPos);
                        if (roomConsumer != null)
                        {
                            XeCommandBus.RequestWirelessPowerAction(
                                SelectedBusId,
                                roomConsumer.ID,
                                XenoEnergistics.Power.XeWirelessPowerAction.EnrollRoom,
                                XenoEnergistics.Power.XePowerPriorityTier.Standard,
                                character);
                            return true;
                        }
                    }

                    var pc = FindBestPowerContainerAt(worldPos);
                    if (pc != null &&
                        SelectedBusItem?.GetComponent<XeControllerComponent>() is { } hub &&
                        (!hub.HasWiredPowerInput && !hub.HasPowerBusWire))
                    {
                        if (hub.LinkedPowerContainerId == pc.ID)
                        {
                            XeCommandBus.RequestUnlinkBus(SelectedBusId, pc.ID, character);
                        }
                        else
                        {
                            XeCommandBus.RequestLinkBus(SelectedBusId, pc.ID, character);
                        }
                        return true;
                    }

                    var container = FindBestContainerAt(worldPos);
                    if (container != null)
                    {
                        bool alreadyLinked = false;
                        var linked = XeServices.Network?.GetLinkedContainers(SelectedBusId);
                        if (linked != null)
                        {
                            for (int i = 0; i < linked.Count; i++)
                            {
                                if (linked[i] == container.ID)
                                {
                                    alreadyLinked = true;
                                    break;
                                }
                            }
                        }

                        if (alreadyLinked)
                        {
                            XeCommandBus.RequestUnlinkBus(SelectedBusId, container.ID, character);
                        }
                        else
                        {
                            XeCommandBus.RequestLinkBus(SelectedBusId, container.ID, character);
                        }
                        return true;
                    }

                    var consumer = FindBestWirelessPowerConsumerAt(worldPos);
                    if (consumer != null)
                    {
                        XeCommandBus.RequestWirelessPowerAction(
                            SelectedBusId,
                            consumer.ID,
                            XenoEnergistics.Power.XeWirelessPowerAction.ToggleDevice,
                            XenoEnergistics.Power.XePowerPriorityTier.Standard,
                            character);
                        return true;
                    }
                }
            }
#endif
            return base.Use(deltaTime, character);
        }

        public override bool SecondaryUse(float deltaTime, Character character)
        {
            if (character == null || character.Removed || character.IsDead || character.IsIncapacitated)
            {
                return false;
            }

#if CLIENT
            if (character == Character.Controlled)
            {
                long now = Environment.TickCount64;
                if (now - _lastSecondaryTickMs < UseDebounceMs) { return true; }
                _lastSecondaryTickMs = now;

                var dispTarget = FindBestDisplayTargetAt(character.CursorWorldPosition);
                if (dispTarget != null)
                {
                    if (XenoEnergistics.Display.XeVanillaDisplayService.IsVanillaDisplay(dispTarget))
                    {
                        if (XenoEnergistics.Display.XeVanillaDisplayService.TryGetBinding(dispTarget.ID, out var existingBinding))
                        {
                            CopiedVanillaBinding = existingBinding.Clone();
                            XeCommandBus.NotifyFeedback(dispTarget.ID, XeCommandResult.Ok(1, "xe.display.msg.copied"));
                        }
                        else
                        {
                            CopiedVanillaBinding = null;
                            XeCommandBus.NotifyFeedback(dispTarget.ID, XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.vanilladisplay.msg.notbound"));
                        }
                        return true;
                    }

                    if (IsDisplayPanel(dispTarget))
                    {
                        ushort masterId = XenoEnergistics.Display.XeDisplayClusterManager.ResolveMasterPanelId(dispTarget.ID);
                        if (Entity.FindEntityByID(masterId) is Item masterItem &&
                            masterItem.GetComponent<XeDisplayPanelComponent>() is { } panelComp)
                        {
                            CopiedPanelConfig = XenoEnergistics.Display.XeDisplayLayoutHelper.CloneConfig(panelComp.GetConfigSnapshot(), keepStandaloneAndGroup: false);
                            XeCommandBus.NotifyFeedback(masterId, XeCommandResult.Ok(1, "xe.display.msg.copied"));
                            return true;
                        }
                    }
                }

                if (HasSelectedController)
                {
                    var consumer = FindBestWirelessPowerConsumerAt(character.CursorWorldPosition);
                    if (consumer != null)
                    {
                        if (XenoEnergistics.Power.XeWirelessPowerGridService.IsEnrolled(consumer.ID, out var curTier))
                        {
                            var nextTier = (XenoEnergistics.Power.XePowerPriorityTier)(((int)curTier + 1) % 3);
                            XeCommandBus.RequestWirelessPowerAction(
                                SelectedBusId,
                                consumer.ID,
                                XenoEnergistics.Power.XeWirelessPowerAction.CycleTier,
                                nextTier,
                                character);
                            return true;
                        }
                        if (IsLinkableContainer(consumer))
                        {
                            // Resolve LMB/RMB conflict on powered containers (suit locker, O2 shelf):
                            // LMB links storage, RMB enrolls wireless power.
                            XeCommandBus.RequestWirelessPowerAction(
                                SelectedBusId,
                                consumer.ID,
                                XenoEnergistics.Power.XeWirelessPowerAction.ToggleDevice,
                                XenoEnergistics.Power.XePowerPriorityTier.Standard,
                                character);
                            return true;
                        }
                    }

                    var pc = FindBestPowerContainerAt(character.CursorWorldPosition);
                    if (pc != null && SelectedBusItem?.GetComponent<XeControllerComponent>() is { } hub && hub.LinkedPowerContainerId == pc.ID)
                    {
                        XeCommandBus.RequestUnlinkBus(SelectedBusId, pc.ID, character);
                        return true;
                    }

                    var container = FindBestContainerAt(character.CursorWorldPosition);
                    if (container != null)
                    {
                        var linked = XeServices.Network?.GetLinkedContainers(SelectedBusId);
                        if (linked != null)
                        {
                            for (int i = 0; i < linked.Count; i++)
                            {
                                if (linked[i] == container.ID)
                                {
                                    XeCommandBus.RequestUnlinkBus(SelectedBusId, container.ID, character);
                                    return true;
                                }
                            }
                        }
                    }

                    ClearSelection();
                    return true;
                }

                CopiedPanelConfig = null;
                CopiedVanillaBinding = null;
            }
#endif
            return base.SecondaryUse(deltaTime, character);
        }

        public override void Unequip(Character character)
        {
            base.Unequip(character);
            ClearSelection();
        }

        public override void Drop(Character dropper, bool setTransform)
        {
            base.Drop(dropper, setTransform);
            ClearSelection();
        }

        protected override void RemoveComponentSpecific()
        {
            base.RemoveComponentSpecific();
            ClearSelection();
        }
    }
}
