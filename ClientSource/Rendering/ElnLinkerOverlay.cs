#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Core;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ELN.Rendering
{
    /// <summary>
    /// Draws the ELN Linker world-space HUD overlay:
    /// - Highlight on the selected Storage Bus and all currently linked cabinets
    /// - Visual tether line from selected Storage Bus to cursor (or hovered target)
    /// - Green / Yellow / Red highlight box on the hovered target cabinet
    /// </summary>
    public static class ElnLinkerOverlay
    {
        public static void Draw(SpriteBatch spriteBatch, Character character, ushort selectedBusId, Item? hoveredItem, ElnLinkerComponent? linker = null)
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

            var net = ElnServices.Network;
            Vector2 cursorScreen = PlayerInput.MousePosition;

            if (selectedBusId != 0 && Entity.FindEntityByID(selectedBusId) is Item selectedBus && !selectedBus.Removed)
            {
                bool isHub = ElnLinkerComponent.IsPowerHub(selectedBus);
                Color sourceColor = isHub ? GUIStyle.Yellow : Color.Cyan;
                Vector2 busScreen = cam.WorldToScreen(selectedBus.WorldPosition);
                DrawWorldBox(spriteBatch, cam, selectedBus, sourceColor, 2f);

                if (isHub && selectedBus.GetComponent<ElnPowerHubComponent>() is { } hub)
                {
                    var coupledPc = hub.ResolveCoupledPowerContainer();
                    if (coupledPc?.Item != null && !coupledPc.Item.Removed)
                    {
                        Vector2 coupledScreen = cam.WorldToScreen(coupledPc.Item.WorldPosition);
                        GUI.DrawLine(spriteBatch, busScreen, coupledScreen, GUIStyle.Yellow * 0.65f, width: 2f);
                        DrawWorldBox(spriteBatch, cam, coupledPc.Item, GUIStyle.Yellow * 0.85f, 2f);
                    }

                    int subId = selectedBus.Submarine?.ID ?? 0;
                    if (subId != 0)
                    {
                        var enrolled = ELN.Power.ElnWirelessPowerGridService.GetEnrolledForSubmarine(subId);
                        for (int i = 0; i < enrolled.Count; i++)
                        {
                            var entry = enrolled[i];
                            if (Entity.FindEntityByID(entry.EntityId) is Item devItem && !devItem.Removed)
                            {
                                Color tierColor = entry.Tier switch
                                {
                                    ELN.Power.ElnPowerPriorityTier.Critical => GUIStyle.Yellow,
                                    ELN.Power.ElnPowerPriorityTier.Low => new Color(130, 175, 255, 255),
                                    _ => Color.Cyan
                                };
                                Vector2 devScreen = cam.WorldToScreen(devItem.WorldPosition);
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
                    ? cam.WorldToScreen(hoveredItem.WorldPosition)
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
                    GUI.DrawString(spriteBatch, cursorScreen + new Vector2(18f, 18f), statusHint, lineColor, Color.Black * 0.75f, 3, GUIStyle.SmallFont);
                }
            }
            else if (hoveredItem != null && !hoveredItem.Removed)
            {
                bool isStorageBus = ElnLinkerComponent.IsStorageBus(hoveredItem);
                bool isPowerHub = ElnLinkerComponent.IsPowerHub(hoveredItem);
                bool hasContainer = hoveredItem.GetComponent<ItemContainer>() != null;
                if (isStorageBus)
                {
                    DrawWorldBox(spriteBatch, cam, hoveredItem, Color.Cyan, 2.5f);
                    string selectHint = TextManager.Get("eln.linker.selectbus").Fallback("Click Storage Bus to select").Value;
                    GUI.DrawString(spriteBatch, cursorScreen + new Vector2(18f, 18f), selectHint, Color.Cyan, Color.Black * 0.75f, 3, GUIStyle.SmallFont);
                }
                else if (isPowerHub)
                {
                    DrawWorldBox(spriteBatch, cam, hoveredItem, GUIStyle.Yellow, 2.5f);
                    string hubHint = TextManager.Get("eln.linker.selectpowerhub").Fallback("Click Power Hub to couple Supercapacitor/Battery").Value;
                    GUI.DrawString(spriteBatch, cursorScreen + new Vector2(18f, 18f), hubHint, GUIStyle.Yellow, Color.Black * 0.75f, 3, GUIStyle.SmallFont);
                }
                else if (ELN.Display.ElnVanillaDisplayService.IsVanillaDisplay(hoveredItem))
                {
                    bool hasClip = linker?.CopiedVanillaBinding != null;
                    Color hintClr = hasClip ? GUIStyle.Green : Color.Cyan;
                    DrawWorldBox(spriteBatch, cam, hoveredItem, hintClr, 2.5f);
                    string hint = hasClip
                        ? TextManager.Get("eln.vanilladisplay.hint.paste").Fallback("LMB: Paste Binding · RMB: Copy").Value
                        : TextManager.Get("eln.vanilladisplay.hint.bind").Fallback("LMB: Wireless ELN Config · RMB: Copy").Value;
                    GUI.DrawString(spriteBatch, cursorScreen + new Vector2(18f, 18f), hint, hintClr, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
                }
                else if (ElnLinkerComponent.IsDisplayPanel(hoveredItem))
                {
                    bool hasClip = linker?.CopiedPanelConfig != null;
                    Color hintClr = hasClip ? GUIStyle.Green : Color.Cyan;
                    DrawWorldBox(spriteBatch, cam, hoveredItem, hintClr, 2.5f);
                    string hint = hasClip
                        ? TextManager.Get("eln.display.hint.paste").Fallback("LMB: Paste Screen Layout · RMB: Copy").Value
                        : TextManager.Get("eln.display.hint.copy").Fallback("RMB: Copy Screen Layout (E: Open Editor)").Value;
                    GUI.DrawString(spriteBatch, cursorScreen + new Vector2(18f, 18f), hint, hintClr, Color.Black * 0.8f, 3, GUIStyle.SmallFont);
                }
                else if (hasContainer || ElnLinkerComponent.IsPowerContainer(hoveredItem))
                {
                    DrawWorldBox(spriteBatch, cam, hoveredItem, GUIStyle.Yellow, 2f);
                }
            }
        }

        private static (Color Color, string Hint) EvaluateTarget(INetworkService? net, Item selectedSource, Item target)
        {
            if (net == null)
            {
                return (GUIStyle.Red, TextManager.Get("eln.status.offline").Fallback("Offline").Value);
            }

            if (ElnLinkerComponent.IsStorageBus(target))
            {
                return (Color.Cyan, TextManager.Get("eln.linker.selectbus").Fallback("Click Storage Bus to select").Value);
            }

            if (ElnLinkerComponent.IsPowerHub(target))
            {
                return (GUIStyle.Yellow, TextManager.Get("eln.linker.selectpowerhub").Fallback("Click Power Hub to couple Supercapacitor/Battery").Value);
            }

            if (ElnLinkerComponent.IsPowerHub(selectedSource))
            {
                var hubComp = selectedSource.GetComponent<ElnPowerHubComponent>();
                bool isUnwiredUpsHub = hubComp != null && !hubComp.HasWiredPowerInput && !hubComp.HasPowerBusWire;
                if (isUnwiredUpsHub && ElnLinkerComponent.IsPowerContainer(target))
                {
                    if (hubComp!.LinkedPowerContainerId == target.ID)
                    {
                        return (GUIStyle.Yellow, TextManager.Get("eln.ui.linker.alreadycoupled").Fallback("Coupled (Click to decouple)").Value);
                    }
                    if (net.CanLinkBusToContainer(selectedSource.ID, target.ID, out var hubReason))
                    {
                        return (GUIStyle.Green, TextManager.Get("eln.ui.linker.cancouple").Fallback("Click to couple power").Value);
                    }
                    string hubReasonKey = $"eln.linkfail.{hubReason.ToString().ToLowerInvariant()}";
                    return (GUIStyle.Red, TextManager.Get(hubReasonKey).Fallback(hubReason.ToString()).Value);
                }

                if (ELN.Power.ElnWirelessPowerGridService.IsEligibleConsumer(target))
                {
                    if (ELN.Power.ElnWirelessPowerGridService.IsEnrolled(target.ID, out var tier))
                    {
                        string tierKey = tier switch
                        {
                            ELN.Power.ElnPowerPriorityTier.Critical => "eln.wpower.tier.critical",
                            ELN.Power.ElnPowerPriorityTier.Low => "eln.wpower.tier.low",
                            _ => "eln.wpower.tier.standard"
                        };
                        string tierLbl = TextManager.Get(tierKey).Fallback(tier.ToString()).Value;
                        return (GUIStyle.Yellow, TextManager.GetWithVariable("eln.wpower.hint.enrolled", "%1", tierLbl)
                            .Fallback($"Enrolled [{tierLbl}] (LMB: Unenroll | RMB: Tier)").Value);
                    }

                    return (GUIStyle.Green, TextManager.Get("eln.wpower.hint.enroll")
                        .Fallback("LMB: Wireless Power | Shift+LMB: Room").Value);
                }

                return (GUIStyle.Red, TextManager.Get("eln.wpower.hint.notconsumer").Fallback("Not a Powered Device").Value);
            }

            ushort selectedBusId = selectedSource.ID;

            if (!ElnLinkerComponent.IsLinkableContainer(target))
            {
                return (GUIStyle.Red, TextManager.Get("eln.linkfail.noitemcontainer").Fallback("Not a container").Value);
            }

            var linked = net.GetLinkedContainers(selectedBusId);
            for (int i = 0; i < linked.Count; i++)
            {
                if (linked[i] == target.ID)
                {
                    return (GUIStyle.Yellow, TextManager.Get("eln.ui.linker.alreadylinked").Fallback("Linked (Click to unlink)").Value);
                }
            }

            if (net.CanLinkBusToContainer(selectedBusId, target.ID, out var reason))
            {
                return (GUIStyle.Green, TextManager.Get("eln.ui.linker.canlink").Fallback("Click to link").Value);
            }

            string reasonKey = $"eln.linkfail.{reason.ToString().ToLowerInvariant()}";
            return (GUIStyle.Red, TextManager.Get(reasonKey).Fallback(reason.ToString()).Value);
        }

        private static void DrawWorldBox(SpriteBatch spriteBatch, Camera cam, Item item, Color color, float thickness)
        {
            Rectangle worldRect = item.WorldRect;
            if (worldRect.Width <= 0 || worldRect.Height <= 0)
            {
                Vector2 center = cam.WorldToScreen(item.WorldPosition);
                GUI.DrawRectangle(spriteBatch, new Rectangle((int)center.X - 24, (int)center.Y - 24, 48, 48), color, isFilled: false, thickness: thickness);
                return;
            }

            Vector2 topLeft = cam.WorldToScreen(new Vector2(worldRect.X, worldRect.Y));
            Vector2 bottomRight = cam.WorldToScreen(new Vector2(worldRect.Right, worldRect.Bottom));
            int x = (int)MathF.Min(topLeft.X, bottomRight.X);
            int y = (int)MathF.Min(topLeft.Y, bottomRight.Y);
            int w = Math.Max(8, (int)MathF.Abs(bottomRight.X - topLeft.X));
            int h = Math.Max(8, (int)MathF.Abs(bottomRight.Y - topLeft.Y));

            GUI.DrawRectangle(spriteBatch, new Rectangle(x, y, w, h), color, isFilled: false, thickness: thickness);
        }
    }
}
#endif
