using System;
using Barotrauma;
using ELN.Core;
using ELN.Network;
using Microsoft.Xna.Framework;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Handheld ELN Linker tool component (shared/server logic; UI overlay in ElnLinkerComponent.Client.cs).
    /// </summary>
    public partial class ElnLinkerComponent : ItemComponent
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
                       (IsStorageBus(source) || IsPowerHub(source))
                    ? source
                    : null;
            }
        }

        public bool HasSelectedBus => SelectedBusItem != null;
        public bool HasSelectedPowerHub => SelectedBusItem is { } s && IsPowerHub(s);

        public ElnLinkerComponent(Item item, ContentXElement element)
            : base(item, element)
        {
        }

        public void ClearSelection()
        {
            SelectedBusId = 0;
        }

        public ElnLinkFailReason EvaluateTarget(Item? targetContainer)
        {
            if (!HasSelectedBus || targetContainer == null || targetContainer.Removed)
            {
                return ElnLinkFailReason.InvalidEntity;
            }

            if (ElnServices.Network == null)
            {
                return ElnLinkFailReason.InvalidEntity;
            }

            ElnServices.Network.CanLinkBusToContainer(SelectedBusId, targetContainer.ID, out var reason);
            return reason;
        }

        private static readonly Identifier StorageBusIdKey = "eln_storage_bus".ToIdentifier();
        private static readonly Identifier StorageBusComponentKey = "ElnStorageBusComponent".ToIdentifier();
        private static readonly Identifier TerminalIdKey = "eln_terminal".ToIdentifier();
        private static readonly Identifier TerminalComponentKey = "ElnTerminalComponent".ToIdentifier();
        private static readonly Identifier DriveIdKey = "eln_drive".ToIdentifier();
        private static readonly Identifier DriveComponentKey = "ElnDriveComponent".ToIdentifier();
        private static readonly Identifier AutoAssemblerIdKey = "eln_auto_assembler".ToIdentifier();
        private static readonly Identifier AutoAssemblerComponentKey = "ElnAutoAssemblerComponent".ToIdentifier();
        private static readonly Identifier WirelessApIdKey = "eln_wireless_ap".ToIdentifier();
        private static readonly Identifier WirelessApComponentKey = "ElnWirelessAccessPointComponent".ToIdentifier();
        private static readonly Identifier WirelessBridgeIdKey = "eln_wireless_bridge".ToIdentifier();
        private static readonly Identifier WirelessBridgeComponentKey = "ElnWirelessBridgeComponent".ToIdentifier();
        private static readonly Identifier WirelessTerminalIdKey = "eln_wireless_terminal".ToIdentifier();
        private static readonly Identifier PowerHubIdKey = "eln_power_hub".ToIdentifier();
        private static readonly Identifier PowerHubComponentKey = "ElnPowerHubComponent".ToIdentifier();
        private static readonly Identifier DisplayPanelIdKey = "eln_display_panel".ToIdentifier();
        private static readonly Identifier DisplayPanelComponentKey = "ElnDisplayPanelComponent".ToIdentifier();

#if CLIENT
        public ELN.Display.ElnDisplayConfig? CopiedPanelConfig { get; set; }
        public ELN.Display.ElnVanillaDisplayBinding? CopiedVanillaBinding { get; set; }
#endif

        public static bool IsStorageBus(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == StorageBusIdKey ||
                   item.GetComponentByName(StorageBusComponentKey) != null;
        }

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

        public static bool IsWirelessAp(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == WirelessApIdKey ||
                   item.GetComponentByName(WirelessApComponentKey) != null;
        }

        public static bool IsWirelessBridge(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == WirelessBridgeIdKey ||
                   item.GetComponentByName(WirelessBridgeComponentKey) != null;
        }

        public static bool IsWirelessTerminal(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == WirelessTerminalIdKey ||
                   (item.GetComponent<ElnTerminalComponent>()?.IsWireless == true);
        }

        public static bool IsPowerHub(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == PowerHubIdKey ||
                   item.GetComponentByName(PowerHubComponentKey) != null;
        }

        public static bool IsDisplayPanel(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.Prefab.Identifier == DisplayPanelIdKey ||
                   item.GetComponentByName(DisplayPanelComponentKey) != null;
        }

        public static bool IsDisplayTarget(Item? item)
        {
            return IsDisplayPanel(item) || ELN.Display.ElnVanillaDisplayService.IsVanillaDisplay(item);
        }

        public static bool IsPowerContainer(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null) { return false; }
            return item.GetComponent<PowerContainer>() != null;
        }

        public static bool IsLinkSource(Item? item)
        {
            return IsStorageBus(item) || IsPowerHub(item);
        }

        public static bool IsVanillaFabricator(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.GetComponent<Fabricator>() != null;
        }

        public static bool IsVanillaDeconstructor(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.GetComponent<Deconstructor>() != null;
        }

        public static bool IsAutomationMachine(Item? item)
        {
            return IsAutoAssembler(item) || IsVanillaFabricator(item) || IsVanillaDeconstructor(item);
        }

        public static bool IsLinkableContainer(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (item.ParentInventory != null) { return false; }
            if (IsStorageBus(item) || IsDrive(item) || IsAutoAssembler(item) || IsWirelessAp(item) || IsWirelessBridge(item) || IsWirelessTerminal(item) || IsPowerHub(item)) { return false; }
            if (item.Prefab.Identifier == TerminalIdKey || item.GetComponentByName(TerminalComponentKey) != null)
            {
                return false;
            }
            return item.GetComponent<ItemContainer>() != null;
        }

        public static Item? FindBestBusAt(Vector2 worldPos, float maxPickRadius = 48f)
        {
            return FindBestItemAt(worldPos, maxPickRadius, IsStorageBus);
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
            return FindBestItemAt(worldPos, maxPickRadius, ELN.Power.ElnWirelessPowerGridService.IsEligibleConsumer);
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
                if (candidate == null || candidate.Removed || candidate.ParentInventory != null) { continue; }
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
                    if (!ElnDebugMode.Enabled &&
                        (source.Submarine == null ||
                        (source.Submarine.Info?.IsOutpost == true && source.Submarine.TeamID != character.TeamID) ||
                        (source.Submarine.TeamID != CharacterTeamType.None && character.TeamID != CharacterTeamType.None && source.Submarine.TeamID != character.TeamID)))
                    {
                        ElnCommandBus.NotifyFeedback(source.ID, ElnCommandResult.Fail(ElnResultCode.Unauthorized, "eln.linkfail.notsameteam"));
                        return true;
                    }

                    SelectedBusId = source.ID;
                    string selectedMsg = IsPowerHub(source) ? "eln.msg.powerhubselected" : "eln.msg.busselected";
                    ElnCommandBus.NotifyFeedback(source.ID, ElnCommandResult.Ok(0, selectedMsg));
                    return true;
                }

                if (HasSelectedPowerHub)
                {
                    if (PlayerInput.IsShiftDown())
                    {
                        var roomConsumer = FindBestWirelessPowerConsumerAt(worldPos);
                        if (roomConsumer != null)
                        {
                            ElnCommandBus.RequestWirelessPowerAction(
                                SelectedBusId,
                                roomConsumer.ID,
                                ELN.Power.ElnWirelessPowerAction.EnrollRoom,
                                ELN.Power.ElnPowerPriorityTier.Standard,
                                character);
                            return true;
                        }
                    }

                    var pc = FindBestPowerContainerAt(worldPos);
                    if (pc != null &&
                        SelectedBusItem?.GetComponent<ElnPowerHubComponent>() is { } hub &&
                        (!hub.HasWiredPowerInput && !hub.HasPowerBusWire))
                    {
                        if (hub.LinkedPowerContainerId == pc.ID)
                        {
                            ElnCommandBus.RequestUnlinkBus(SelectedBusId, pc.ID, character);
                        }
                        else
                        {
                            ElnCommandBus.RequestLinkBus(SelectedBusId, pc.ID, character);
                        }
                        return true;
                    }

                    var consumer = FindBestWirelessPowerConsumerAt(worldPos);
                    if (consumer != null)
                    {
                        ElnCommandBus.RequestWirelessPowerAction(
                            SelectedBusId,
                            consumer.ID,
                            ELN.Power.ElnWirelessPowerAction.ToggleDevice,
                            ELN.Power.ElnPowerPriorityTier.Standard,
                            character);
                        return true;
                    }
                }
                else if (HasSelectedBus)
                {
                    var container = FindBestContainerAt(worldPos);
                    if (container != null)
                    {
                        bool alreadyLinked = false;
                        var linked = ElnServices.Network?.GetLinkedContainers(SelectedBusId);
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
                            ElnCommandBus.RequestUnlinkBus(SelectedBusId, container.ID, character);
                        }
                        else
                        {
                            ElnCommandBus.RequestLinkBus(SelectedBusId, container.ID, character);
                        }
                        return true;
                    }
                }
                else
                {
                    var dispTarget = FindBestDisplayTargetAt(worldPos);
                    if (dispTarget != null)
                    {
                        if (!ElnDebugMode.Enabled &&
                            (dispTarget.Submarine == null ||
                            (dispTarget.Submarine.Info?.IsOutpost == true && dispTarget.Submarine.TeamID != character.TeamID) ||
                            (dispTarget.Submarine.TeamID != CharacterTeamType.None && character.TeamID != CharacterTeamType.None && dispTarget.Submarine.TeamID != character.TeamID)))
                        {
                            ElnCommandBus.NotifyFeedback(dispTarget.ID, ElnCommandResult.Fail(ElnResultCode.Unauthorized, "eln.linkfail.notsameteam"));
                            return true;
                        }

                        if (ELN.Display.ElnVanillaDisplayService.IsVanillaDisplay(dispTarget))
                        {
                            if (CopiedVanillaBinding != null)
                            {
                                var pasted = CopiedVanillaBinding.Clone();
                                pasted.DisplayItemId = dispTarget.ID;
                                ElnCommandBus.RequestVanillaDisplayBind(dispTarget.ID, unbind: false, pasted, character);
                                ElnCommandBus.NotifyFeedback(dispTarget.ID, ElnCommandResult.Ok(1, "eln.display.msg.pasted"));
                            }
                            else
                            {
                                ELN.UI.ElnVanillaDisplayUiBuilder.OpenForDisplay(dispTarget.ID);
                            }
                            return true;
                        }

                        if (IsDisplayPanel(dispTarget))
                        {
                            ushort masterId = ELN.Display.ElnDisplayClusterManager.ResolveMasterPanelId(dispTarget.ID);
                            if (CopiedPanelConfig != null)
                            {
                                var cloned = ELN.Display.ElnDisplayLayoutHelper.CloneConfig(CopiedPanelConfig, keepStandaloneAndGroup: false);
                                var cluster = ELN.Display.ElnDisplayClusterManager.GetClusterForPanel(masterId);
                                if (cluster != null)
                                {
                                    ELN.Display.ElnDisplayLayoutHelper.ClampLayoutToGrid(cloned, cluster.LogicalCols, cluster.LogicalRows);
                                }
                                ElnCommandBus.RequestUpdateDisplayConfig(masterId, cloned, character);
                                ElnCommandBus.NotifyFeedback(masterId, ElnCommandResult.Ok(1, "eln.display.msg.pasted"));
                            }
                            else
                            {
                                ElnCommandBus.NotifyFeedback(masterId, ElnCommandResult.Ok(0, "eln.display.msg.interacthint"));
                            }
                            return true;
                        }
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

                if (HasSelectedPowerHub)
                {
                    var consumer = FindBestWirelessPowerConsumerAt(character.CursorWorldPosition);
                    if (consumer != null && ELN.Power.ElnWirelessPowerGridService.IsEnrolled(consumer.ID, out var curTier))
                    {
                        var nextTier = (ELN.Power.ElnPowerPriorityTier)(((int)curTier + 1) % 3);
                        ElnCommandBus.RequestWirelessPowerAction(
                            SelectedBusId,
                            consumer.ID,
                            ELN.Power.ElnWirelessPowerAction.CycleTier,
                            nextTier,
                            character);
                        return true;
                    }

                    var pc = FindBestPowerContainerAt(character.CursorWorldPosition);
                    if (pc != null && SelectedBusItem?.GetComponent<ElnPowerHubComponent>() is { } hub && hub.LinkedPowerContainerId == pc.ID)
                    {
                        ElnCommandBus.RequestUnlinkBus(SelectedBusId, pc.ID, character);
                        return true;
                    }

                    ClearSelection();
                    return true;
                }

                if (HasSelectedBus)
                {
                    var container = FindBestContainerAt(character.CursorWorldPosition);
                    if (container != null)
                    {
                        var linked = ElnServices.Network?.GetLinkedContainers(SelectedBusId);
                        if (linked != null)
                        {
                            for (int i = 0; i < linked.Count; i++)
                            {
                                if (linked[i] == container.ID)
                                {
                                    ElnCommandBus.RequestUnlinkBus(SelectedBusId, container.ID, character);
                                    return true;
                                }
                            }
                        }
                    }

                    ClearSelection();
                    return true;
                }

                var dispTarget = FindBestDisplayTargetAt(character.CursorWorldPosition);
                if (dispTarget != null)
                {
                    if (ELN.Display.ElnVanillaDisplayService.IsVanillaDisplay(dispTarget))
                    {
                        if (ELN.Display.ElnVanillaDisplayService.TryGetBinding(dispTarget.ID, out var existingBinding))
                        {
                            CopiedVanillaBinding = existingBinding.Clone();
                            ElnCommandBus.NotifyFeedback(dispTarget.ID, ElnCommandResult.Ok(1, "eln.display.msg.copied"));
                        }
                        else
                        {
                            CopiedVanillaBinding = null;
                            ElnCommandBus.NotifyFeedback(dispTarget.ID, ElnCommandResult.Fail(ElnResultCode.ItemNotFound, "eln.vanilladisplay.msg.notbound"));
                        }
                        return true;
                    }

                    if (IsDisplayPanel(dispTarget))
                    {
                        ushort masterId = ELN.Display.ElnDisplayClusterManager.ResolveMasterPanelId(dispTarget.ID);
                        if (Entity.FindEntityByID(masterId) is Item masterItem &&
                            masterItem.GetComponent<ElnDisplayPanelComponent>() is { } panelComp)
                        {
                            CopiedPanelConfig = ELN.Display.ElnDisplayLayoutHelper.CloneConfig(panelComp.GetConfigSnapshot(), keepStandaloneAndGroup: false);
                            ElnCommandBus.NotifyFeedback(masterId, ElnCommandResult.Ok(1, "eln.display.msg.copied"));
                            return true;
                        }
                    }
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
