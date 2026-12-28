#if CLIENT
using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Shared flat-bordered square rule chip rendering helpers used by both
    /// XeCabinetQuickRuleOverlay and XeNetworkManagerTab so icon sizing, inner
    /// padding, and quantity badges stay strictly contained and visually identical.
    /// </summary>
    internal static class XeRuleChipStrip
    {
        public static readonly Color NeutralSlotBg = XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 238);
        public static readonly Color AllowSlotBg = XeUiPalette.WithAlpha(XeUiPalette.PanelElevated, 230);
        public static readonly Color DenySlotBg = XeUiPalette.WithAlpha(XeUiPalette.DangerBgDark, 230);
        public const float IconRelativeSize = 0.74f;

        public static void ConfigureHorizontalChipStrip(GUIListBox strip, int spacing = 5)
        {
            strip.Spacing = spacing;
            strip.ResizeContentToMakeSpaceForScrollBar = false;
            strip.ScrollBarVisible = false;
            strip.UpdateDimensions();
        }

        public static int ComputeChipSize(GUIListBox strip, int minPx, int maxPx, int verticalInsetPx)
        {
            int availH = strip.Content.Rect.Height > 0 ? strip.Content.Rect.Height : strip.Rect.Height;
            return Math.Clamp(
                availH - GUI.IntScale(verticalInsetPx),
                GUI.IntScale(minPx),
                GUI.IntScale(maxPx));
        }

        public static GUIFrame CreateSlotFrame(GUIListBox strip, int size, Color backgroundColor, Color borderColor)
        {
            int hostH = Math.Max(size, strip.Content.Rect.Height > 0 ? strip.Content.Rect.Height : strip.Rect.Height);
            var slotHost = new GUIFrame(
                new RectTransform(new Point(size, hostH), strip.Content.RectTransform, isFixedSize: true)
                {
                    MinSize = new Point(size, hostH),
                    MaxSize = new Point(size, hostH)
                },
                style: null)
            {
                Color = Color.Transparent,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };

            return new GUIFrame(
                new RectTransform(new Point(size, size), slotHost.RectTransform, Anchor.Center, isFixedSize: true)
                {
                    MinSize = new Point(size, size),
                    MaxSize = new Point(size, size)
                },
                style: null)
            {
                Color = backgroundColor,
                OutlineColor = borderColor,
                OutlineThickness = 1f
            };
        }

        public static void AddFilterChip(
            GUIListBox strip,
            int size,
            string token,
            bool isDeny,
            Color borderColor,
            Action<bool> onPrimaryClick)
        {
            var sprite = XeRuleIconHelper.ResolveTokenSprite(token, out Color tint, out bool isExactPrefab);
            var frame = CreateSlotFrame(strip, size, isDeny ? DenySlotBg : AllowSlotBg, borderColor);
            new GUIImage(new RectTransform(new Vector2(IconRelativeSize, IconRelativeSize), frame.RectTransform, Anchor.Center), sprite, scaleToFit: true)
            {
                Color = tint,
                CanBeFocused = false
            };
            var clickBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(Vector2.One, frame.RectTransform), string.Empty, style: null), _w =>
            {
                _w.UserData = token;
                _w.OnClicked = (_, _) =>
                {
                    onPrimaryClick(isExactPrefab);
                    return true;
                };
            });
            XeUiKit.SetClippedRowToolTip(clickBtn, strip, XeRuleIconHelper.FormatFilterChipTooltip(token, isDeny, isExactPrefab));
        }

        public static void AddCountChip(
            GUIListBox strip,
            int size,
            string token,
            int count,
            bool isQuota,
            Action onPrimaryClick)
        {
            var sprite = XeRuleIconHelper.ResolveTokenSprite(token, out Color tint, out _);
            Color borderColor = isQuota ? XeRuleIconHelper.QuotaColor : XeRuleIconHelper.KeepColor;
            var frame = CreateSlotFrame(strip, size, NeutralSlotBg, borderColor);
            new GUIImage(new RectTransform(new Vector2(IconRelativeSize, IconRelativeSize), frame.RectTransform, Anchor.Center), sprite, scaleToFit: true)
            {
                Color = tint,
                CanBeFocused = false
            };
            string qtyBadge = count == int.MaxValue ? "∞" : count.ToString();
            new GUITextBlock(new RectTransform(new Vector2(0.92f, 0.48f), frame.RectTransform, Anchor.BottomRight), qtyBadge, Color.White, GUIStyle.SmallFont, Alignment.BottomRight)
            {
                AutoScaleHorizontal = true,
                Padding = new Vector4(0f, 0f, 3f, 2f),
                Shadow = true,
                CanBeFocused = false
            };
            var clickBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(Vector2.One, frame.RectTransform), string.Empty, style: null), _w =>
            {
                _w.UserData = token;
                _w.OnClicked = (_, _) =>
                {
                    onPrimaryClick();
                    return true;
                };
            });
            XeUiKit.SetClippedRowToolTip(clickBtn, strip, XeRuleIconHelper.FormatCountChipTooltip(token, count, isQuota));
        }
    }
}
#endif
