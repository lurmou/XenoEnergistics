#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Network;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Shared SSOT helpers for injecting compact XE UI controls into vanilla machine windows
    /// (Fabricator, Deconstructor, and side-docked popovers such as XeCabinetQuickRuleOverlay).
    /// </summary>
    public static class XeVanillaMachineUiHelper
    {
        public static bool TryResolveManagedMachineGrid(
            Item? item,
            out ushort gridId,
            out ushort controllerId,
            out bool isOnline)
        {
            gridId = 0;
            controllerId = 0;
            isOnline = false;
            if (item == null || item.Removed)
            {
                return false;
            }
            CharacterTeamType team = Character.Controlled?.TeamID ?? CharacterTeamType.None;
            if (!SubmarineBoundaryGuard.IsPlayerManagedSubmarine(item.Submarine, team))
            {
                return false;
            }
            if (Authority.IsServerAuthority && XeServices.Network != null)
            {
                var grid = XeServices.Network.ResolveGridForTerminal(item.ID, Character.Controlled);
                if (grid != null)
                {
                    gridId = grid.GridId;
                    controllerId = grid.ControllerId;
                    isOnline = grid.IsOnline;
                    return controllerId != 0;
                }
                return false;
            }
            if (Authority.IsClientOnly)
            {
                var controllers = XeNodeRegistry.GetControllers();
                for (int i = 0; i < controllers.Count; i++)
                {
                    var ctrlItem = controllers[i];
                    if (ctrlItem == null || ctrlItem.Removed || !SubmarineBoundaryGuard.IsPlayerManagedSubmarine(ctrlItem.Submarine, team))
                    {
                        continue;
                    }
                    if (ReferenceEquals(item.Submarine, ctrlItem.Submarine) ||
                        SubmarineBoundaryGuard.AreSubmarinesConnected(item.Submarine, ctrlItem.Submarine))
                    {
                        if (ctrlItem.GetComponent<XeControllerComponent>() is { } ctrl &&
                            (ctrl.HasPower || ctrl.IsSupplyingWirelessPower || XeDebugMode.Enabled))
                        {
                            controllerId = ctrlItem.ID;
                            isOnline = true;
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        public static GUITextBlock? FindWindowTitleBlock(GUIFrame? guiFrame)
        {
            if (guiFrame == null) { return null; }
            foreach (var child in guiFrame.Children)
            {
                if (child is GUILayoutGroup lg && !lg.IsHorizontal)
                {
                    foreach (var inner in lg.Children)
                    {
                        if (inner is GUITextBlock tb)
                        {
                            return tb;
                        }
                    }
                }
            }
            return null;
        }

        public static void ComputeTitleStripMetrics(
            int hostHeightPx,
            float uiScale,
            int buttonCount,
            out int btnSz,
            out int iconSz,
            out int gap,
            out int totalWidth)
        {
            float safeScale = uiScale > 0f ? uiScale : 1f;
            int scaledTarget = Math.Max(18, (int)MathF.Round(24f * safeScale));
            int maxFit = hostHeightPx > 0 ? Math.Max(18, hostHeightPx - 2) : scaledTarget;
            btnSz = Math.Min(scaledTarget, maxFit);
            iconSz = Math.Max(14, (int)MathF.Round(btnSz * 0.74f));
            gap = Math.Max(3, (int)MathF.Round(4f * safeScale));
            int count = Math.Max(0, buttonCount);
            totalWidth = iconSz + btnSz * count + gap * count;
        }

        public static void ApplyTitleRowPadding(
            GUITextBlock? titleBlock,
            int stripWidthPx,
            int rightInsetPx,
            ref Vector4? savedOriginalPadding,
            ref bool savedAutoScaleHorizontal)
        {
            if (titleBlock == null || titleBlock.Rect.Width <= 0) { return; }
            if (!savedOriginalPadding.HasValue)
            {
                savedOriginalPadding = titleBlock.Padding;
                savedAutoScaleHorizontal = titleBlock.AutoScaleHorizontal;
            }
            var orig = savedOriginalPadding.Value;
            int reserve = stripWidthPx + rightInsetPx + Math.Max(6, GUI.IntScale(8f));
            int padX = Math.Min(reserve, Math.Max(0, (titleBlock.Rect.Width - 60) / 2));
            titleBlock.AutoScaleHorizontal = true;
            titleBlock.Padding = new Vector4(padX, orig.Y, padX, orig.W);
            titleBlock.SetTextPos();
        }

        public static void RestoreTitleRowPadding(
            GUITextBlock? titleBlock,
            Vector4? originalPadding,
            bool originalAutoScaleHorizontal)
        {
            if (titleBlock == null || !originalPadding.HasValue) { return; }
            titleBlock.AutoScaleHorizontal = originalAutoScaleHorizontal;
            titleBlock.TextScale = 1f;
            titleBlock.Padding = originalPadding.Value;
            titleBlock.SetTextPos();
        }

        public static void PositionPopoverNearRect(GUIFrame popover, Rectangle anchorRect, int gapPx = 8, bool alignBottom = false)
        {
            int w = popover.RectTransform.NonScaledSize.X;
            int h = popover.RectTransform.NonScaledSize.Y;
            int screenW = GameMain.GraphicsWidth;
            int screenH = GameMain.GraphicsHeight;

            if (anchorRect.Width > 0)
            {
                int scaledGap = GUI.IntScale(gapPx);
                int x = anchorRect.Right + scaledGap;
                if (x + w > screenW - 8)
                {
                    x = Math.Max(8, anchorRect.X - w - scaledGap);
                }
                int rawY = alignBottom ? anchorRect.Bottom - h : anchorRect.Y;
                int y = Math.Clamp(rawY, 8, Math.Max(8, screenH - h - 8));
                popover.RectTransform.AbsoluteOffset = new Point(x, y);
            }
            else
            {
                popover.RectTransform.AbsoluteOffset = new Point((screenW - w) / 2, (screenH - h) / 2);
            }
        }

        public static void ApplyIconButtonState(GUIButton btn, GUIImage icon, bool enabled, bool primary, Color? activeTint = null)
        {
            btn.Enabled = enabled;
            if (enabled)
            {
                if (primary)
                {
                    XeUiKit.ApplyPrimaryButtonStyle(btn);
                }
                else
                {
                    XeUiKit.ApplyAccentToggleStyle(btn, active: true);
                }
                icon.Color = activeTint ?? XeUiPalette.TextIceBright;
            }
            else
            {
                XeUiKit.ApplyAccentToggleStyle(btn, active: false);
                icon.Color = XeUiPalette.TextDim;
            }
        }
    }
}
#endif
