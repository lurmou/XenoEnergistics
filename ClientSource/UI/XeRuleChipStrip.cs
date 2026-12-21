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
        public static readonly Color NeutralSlotBg = new(18, 26, 28, 238);
        public static readonly Color AllowSlotBg = new(18, 48, 34, 230);
        public static readonly Color DenySlotBg = new(62, 22, 20, 230);
        public const float IconRelativeSize = 0.74f;

        public static int ComputeChipSize(GUIListBox strip, int minPx, int maxPx, int verticalInsetPx)
        {
            return Math.Clamp(
                strip.Content.Rect.Height - GUI.IntScale(verticalInsetPx),
                GUI.IntScale(minPx),
                GUI.IntScale(maxPx));
        }

        public static GUIFrame CreateSlotFrame(GUIListBox strip, int size, Color backgroundColor, Color borderColor)
        {
            return new GUIFrame(new RectTransform(new Point(size, size), strip.Content.RectTransform), style: null)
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
            Action<bool> onPrimaryClick,
            Action<bool> onSecondaryClick)
        {
            var sprite = XeRuleIconHelper.ResolveTokenSprite(token, out Color tint, out bool isExactPrefab);
            var frame = CreateSlotFrame(strip, size, isDeny ? DenySlotBg : AllowSlotBg, borderColor);
            new GUIImage(new RectTransform(new Vector2(IconRelativeSize, IconRelativeSize), frame.RectTransform, Anchor.Center), sprite, scaleToFit: true)
            {
                Color = tint,
                CanBeFocused = false
            };
            new GUIButton(new RectTransform(Vector2.One, frame.RectTransform), string.Empty, style: null)
            {
                ToolTip = XeRuleIconHelper.FormatFilterChipTooltip(token, isDeny, isExactPrefab),
                UserData = token,
                OnClicked = (_, _) =>
                {
                    onPrimaryClick(isExactPrefab);
                    return true;
                },
                OnSecondaryClicked = (_, _) =>
                {
                    onSecondaryClick(isExactPrefab);
                    return true;
                }
            };
        }

        public static void AddCountChip(
            GUIListBox strip,
            int size,
            string token,
            int count,
            bool isQuota,
            Action onPrimaryClick,
            Action onSecondaryClick)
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
            new GUITextBlock(new RectTransform(new Vector2(0.88f, 0.42f), frame.RectTransform, Anchor.BottomRight), qtyBadge, Color.White, GUIStyle.SmallFont, Alignment.BottomRight)
            {
                AutoScaleHorizontal = true,
                Padding = new Vector4(0f, 0f, 2f, 1f),
                Shadow = true,
                CanBeFocused = false
            };
            new GUIButton(new RectTransform(Vector2.One, frame.RectTransform), string.Empty, style: null)
            {
                ToolTip = XeRuleIconHelper.FormatCountChipTooltip(token, count, isQuota),
                UserData = token,
                OnClicked = (_, _) =>
                {
                    onPrimaryClick();
                    return true;
                },
                OnSecondaryClicked = (_, _) =>
                {
                    onSecondaryClick();
                    return true;
                }
            };
        }
    }
}
#endif
