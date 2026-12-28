#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using XenoEnergistics.UI;
namespace XenoEnergistics.Rendering
{
    /// <summary>
    /// Draws the XE Linker world-space HUD overlay:
    /// - Highlight on the selected Storage Bus and all currently linked cabinets
    /// - Visual tether line from selected Storage Bus to cursor (or hovered target)
    /// - Green / Yellow / Red highlight box on the hovered target cabinet
    /// </summary>
    public static class XeLinkerOverlay
    {
        public static void Draw(SpriteBatch spriteBatch, Character character, ushort selectedBusId, Item? hoveredItem, XeLinkerComponent? linker = null)
        {
            if (character == null || character != Character.Controlled)
            {
                return;
            }

            Camera? cam = Screen.Selected?.Cam;
            if (cam == null)
            {
                return;
            }

            var net = XeServices.Network;
            Vector2 cursorScreen = PlayerInput.MousePosition;

            if (selectedBusId != 0 && Entity.FindEntityByID(selectedBusId) is Item selectedBus && !selectedBus.Removed)
            {
                bool isHub = XeLinkerComponent.IsController(selectedBus);
                Color sourceColor = isHub ? GUIStyle.Yellow : Color.Cyan;
                Vector2 busScreen = cam.WorldToScreen(selectedBus.DrawPosition);
                DrawWorldBox(spriteBatch, cam, selectedBus, sourceColor, 2f);

                if (isHub && selectedBus.GetComponent<XeControllerComponent>() is { } hub)
                {
                    if (net != null)
                    {
                        var linkedIds = net.GetLinkedContainers(selectedBusId);
                        for (int i = 0; i < linkedIds.Count; i++)
                        {
                            if (Entity.FindEntityByID(linkedIds[i]) is Item linkedItem && !linkedItem.Removed)
                            {
                                Vector2 linkedScreen = cam.WorldToScreen(linkedItem.DrawPosition);
                                GUI.DrawLine(spriteBatch, busScreen, linkedScreen, Color.Cyan * 0.55f, width: 2f);
                                DrawWorldBox(spriteBatch, cam, linkedItem, Color.Cyan * 0.8f, 2f);
                            }
                        }
                    }

                    var coupledPc = hub.ResolveCoupledPowerContainer();
                    if (coupledPc?.Item != null && !coupledPc.Item.Removed)
                    {
                        Vector2 coupledScreen = cam.WorldToScreen(coupledPc.Item.DrawPosition);
                        GUI.DrawLine(spriteBatch, busScreen, coupledScreen, GUIStyle.Yellow * 0.65f, width: 2f);
                        DrawWorldBox(spriteBatch, cam, coupledPc.Item, GUIStyle.Yellow * 0.85f, 2f);
                    }

                    int subId = selectedBus.Submarine?.ID ?? 0;
                    if (subId != 0)
                    {
                        var enrolled = XenoEnergistics.Power.XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
                        for (int i = 0; i < enrolled.Count; i++)
                        {
                            var entry = enrolled[i];
                            if (Entity.FindEntityByID(entry.EntityId) is Item devItem && !devItem.Removed)
                            {
                                Color tierColor = entry.Tier switch
                                {
                                    XenoEnergistics.Power.XePowerPriorityTier.Critical => GUIStyle.Yellow,
                                    XenoEnergistics.Power.XePowerPriorityTier.Low => XeUiPalette.AccentBlue,
                                    _ => Color.Cyan
                                };
                                Vector2 devScreen = cam.WorldToScreen(devItem.DrawPosition);
                                GUI.DrawLine(spriteBatch, busScreen, devScreen, tierColor * 0.32f, width: 1.5f);
                                DrawWorldBox(spriteBatch, cam, devItem, tierColor * 0.82f, 2f);
                            }
                        }
                    }
                }
                else if (net != null)
                {
                    var linkedIds = net.GetLinkedContainers(selectedBusId);
                    for (int i = 0; i < linkedIds.Count; i++)
                    {
                        if (Entity.FindEntityByID(linkedIds[i]) is Item linkedItem && !linkedItem.Removed)
                        {
                            Vector2 linkedScreen = cam.WorldToScreen(linkedItem.WorldPosition);
                            GUI.DrawLine(spriteBatch, busScreen, linkedScreen, Color.Cyan * 0.55f, width: 2f);
                            DrawWorldBox(spriteBatch, cam, linkedItem, Color.Cyan * 0.8f, 2f);
                        }
                    }
                }

                Vector2 lineEnd = hoveredItem != null && !hoveredItem.Removed
                    ? cam.WorldToScreen(hoveredItem.DrawPosition)
                    : cursorScreen;

                Color lineColor = GUIStyle.TextColorBright;
                string? statusHint = null;

                if (hoveredItem != null && !hoveredItem.Removed && hoveredItem.ID != selectedBusId)
                {
                    (lineColor, statusHint) = EvaluateTarget(net, selectedBus, hoveredItem);
                    DrawWorldBox(spriteBatch, cam, hoveredItem, lineColor, 3f);
                }

                GUI.DrawLine(spriteBatch, busScreen, lineEnd, lineColor, width: 3f);

                if (!string.IsNullOrEmpty(statusHint))
                {
                    XeWorldOverlayHelper.DrawCursorHintPill(spriteBatch, cursorScreen, statusHint, lineColor);
                }
            }
            else if (hoveredItem != null && !hoveredItem.Removed)
            {
                XeRenderLabels.EnsureFresh();
                bool isPowerHub = XeLinkerComponent.IsController(hoveredItem);
                bool hasContainer = hoveredItem.GetComponent<ItemContainer>() != null;
                if (isPowerHub)
                {
                    DrawWorldBox(spriteBatch, cam, hoveredItem, GUIStyle.Yellow, 2.5f);
                    XeWorldOverlayHelper.DrawCursorHintPill(spriteBatch, cursorScreen, XeRenderLabels.LinkerSelectPowerHub, GUIStyle.Yellow);
                }
                else if (XenoEnergistics.Display.XeVanillaDisplayService.IsVanillaDisplay(hoveredItem))
                {
                    bool hasClip = linker?.CopiedVanillaBinding != null;
                    Color hintClr = hasClip ? GUIStyle.Green : Color.Cyan;
                    DrawWorldBox(spriteBatch, cam, hoveredItem, hintClr, 2.5f);
                    string hint = hasClip ? XeRenderLabels.VanillaDisplayPaste : XeRenderLabels.VanillaDisplayBind;
                    XeWorldOverlayHelper.DrawCursorHintPill(spriteBatch, cursorScreen, hint, hintClr);
                }
                else if (XeLinkerComponent.IsDisplayPanel(hoveredItem))
                {
                    bool hasClip = linker?.CopiedPanelConfig != null;
                    Color hintClr = hasClip ? GUIStyle.Green : Color.Cyan;
                    DrawWorldBox(spriteBatch, cam, hoveredItem, hintClr, 2.5f);
                    string hint = hasClip ? XeRenderLabels.DisplayHintPaste : XeRenderLabels.DisplayHintCopy;
                    XeWorldOverlayHelper.DrawCursorHintPill(spriteBatch, cursorScreen, hint, hintClr);
                }
                else if (hasContainer || XeLinkerComponent.IsPowerContainer(hoveredItem))
                {
                    DrawWorldBox(spriteBatch, cam, hoveredItem, GUIStyle.Yellow, 2f);
                }
            }
        }

        private static (Color Color, string Hint) EvaluateTarget(INetworkService? net, Item selectedSource, Item target)
        {
            XeRenderLabels.EnsureFresh();
            if (net == null)
            {
                return (GUIStyle.Red, XeRenderLabels.Offline);
            }

            if (XeLinkerComponent.IsController(target))
            {
                return (GUIStyle.Yellow, XeRenderLabels.LinkerSelectPowerHub);
            }

            if (XeLinkerComponent.IsController(selectedSource))
            {
                var hubComp = selectedSource.GetComponent<XeControllerComponent>();
                bool isUnwiredUpsHub = hubComp != null && !hubComp.HasWiredPowerInput && !hubComp.HasPowerBusWire;
                if (isUnwiredUpsHub && XeLinkerComponent.IsPowerContainer(target))
                {
                    if (hubComp!.LinkedPowerContainerId == target.ID)
                    {
                        return (GUIStyle.Yellow, XeRenderLabels.LinkerAlreadyCoupled);
                    }
                    if (net.CanLinkBusToContainer(selectedSource.ID, target.ID, out var hubReason))
                    {
                        return (GUIStyle.Green, XeRenderLabels.LinkerCanCouple);
                    }
                    return (GUIStyle.Red, XeRenderLabels.FormatLinkFail(hubReason));
                }

                if (XeLinkerComponent.IsLinkableContainer(target))
                {
                    var linkedCabs = net.GetLinkedContainers(selectedSource.ID);
                    bool isLinked = false;
                    for (int i = 0; i < linkedCabs.Count; i++)
                    {
                        if (linkedCabs[i] == target.ID)
                        {
                            isLinked = true;
                            break;
                        }
                    }

                    string storageHint = isLinked
                        ? XeRenderLabels.LinkerAlreadyLinked
                        : (net.CanLinkBusToContainer(selectedSource.ID, target.ID, out var cabReason)
                            ? XeRenderLabels.LinkerCanLinkHost
                            : XeRenderLabels.FormatLinkFail(cabReason));
                    Color storageColor = isLinked ? GUIStyle.Yellow : (net.CanLinkBusToContainer(selectedSource.ID, target.ID, out _) ? GUIStyle.Green : GUIStyle.Red);

                    if (XenoEnergistics.Power.XeWirelessPowerGridService.IsEligibleConsumer(target))
                    {
                        string powerSuffix = XenoEnergistics.Power.XeWirelessPowerGridService.IsEnrolled(target.ID, out var t)
                            ? $" | RMB: [{XeRenderLabels.FormatTier(t)}]"
                            : $" | RMB: {XeRenderLabels.TabPowerCore}";
                        return (storageColor, storageHint + powerSuffix);
                    }
                    return (storageColor, storageHint);
                }

                if (XenoEnergistics.Power.XeWirelessPowerGridService.IsEligibleConsumer(target))
                {
                    if (XenoEnergistics.Power.XeWirelessPowerGridService.IsEnrolled(target.ID, out var tier))
                    {
                        return (GUIStyle.Yellow, XeRenderLabels.FormatWPowerEnrolled(XeRenderLabels.FormatTier(tier)));
                    }

                    return (GUIStyle.Green, XeRenderLabels.WPowerHintEnroll);
                }

                return (GUIStyle.Red, XeRenderLabels.WPowerHintNotConsumer);
            }

            ushort selectedBusId = selectedSource.ID;

            if (!XeLinkerComponent.IsLinkableContainer(target))
            {
                return (GUIStyle.Red, XeRenderLabels.LinkerNotContainer);
            }

            var linked = net.GetLinkedContainers(selectedBusId);
            for (int i = 0; i < linked.Count; i++)
            {
                if (linked[i] == target.ID)
                {
                    return (GUIStyle.Yellow, XeRenderLabels.LinkerAlreadyLinked);
                }
            }

            if (net.CanLinkBusToContainer(selectedBusId, target.ID, out var reason))
            {
                return (GUIStyle.Green, XeRenderLabels.LinkerCanLink);
            }

            return (GUIStyle.Red, XeRenderLabels.FormatLinkFail(reason));
        }

        private static void DrawWorldBox(SpriteBatch spriteBatch, Camera cam, Item item, Color color, float thickness)
        {
            XeWorldOverlayHelper.DrawItemWorldHighlight(spriteBatch, cam, item, color, thickness: thickness, cornerBrackets: true, fillAlpha: 0.06f);
        }
    }
}
#endif
