#if CLIENT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Tracks collapsed section keys per tab instance so rebuilds, refreshes,
    /// and filter switches preserve the user's expand/collapse state.
    /// </summary>
    internal sealed class XeCollapsibleState
    {
        private readonly HashSet<string> collapsedKeys = new(StringComparer.Ordinal);

        public bool IsCollapsed(string key, bool forceExpanded = false)
        {
            if (forceExpanded || string.IsNullOrEmpty(key)) { return false; }
            return collapsedKeys.Contains(key);
        }

        public bool Toggle(string key)
        {
            if (string.IsNullOrEmpty(key)) { return false; }
            if (!collapsedKeys.Remove(key))
            {
                collapsedKeys.Add(key);
                return true;
            }
            return false;
        }

        public void SetCollapsed(string key, bool collapsed)
        {
            if (string.IsNullOrEmpty(key)) { return; }
            if (collapsed)
            {
                collapsedKeys.Add(key);
            }
            else
            {
                collapsedKeys.Remove(key);
            }
        }

        public void Clear() => collapsedKeys.Clear();

        public void AppendSignature(StringBuilder sb)
        {
            if (collapsedKeys.Count == 0)
            {
                sb.Append("F0|");
                return;
            }
            var sorted = new List<string>(collapsedKeys);
            sorted.Sort(StringComparer.Ordinal);
            sb.Append('F').Append(sorted.Count).Append(':');
            for (int i = 0; i < sorted.Count; i++)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(sorted[i]);
            }
            sb.Append('|');
        }
    }

    /// <summary>
    /// Reusable collapsible section header for GUIListBox containers across XE tabs:
    /// [silver chevron] [title] [horizontal rule] [optional count].
    /// </summary>
    internal static class XeCollapsibleSection
    {
        private static readonly Color DefaultBgColor = XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 160);
        private static readonly Color HoverBgColor = XeUiPalette.WithAlpha(XeUiPalette.TealBgDark, 200);
        private static readonly Color DefaultCountColor = XeUiPalette.TextDim;

        public static (GUIFrame Bar, GUITextBlock Label) AddHeader(
            GUIListBox listBox,
            string key,
            LocalizedString title,
            int? count,
            Color accentColor,
            int width,
            int height,
            bool isCollapsed,
            Action? onToggle,
            Color? backgroundColor = null,
            string? countTextOverride = null)
        {
            Color bg = backgroundColor ?? DefaultBgColor;
            bool interactive = onToggle != null;

            GUIFrame bar = interactive
                ? XeUiKit.Init(XeUiKit.CreateButton(
                    new RectTransform(new Point(width, height), listBox.Content.RectTransform, isFixedSize: true),
                    string.Empty,
                    Alignment.CenterLeft,
                    style: null), _w =>
                {
                    _w.Color = bg;
                    _w.HoverColor = HoverBgColor;
                    _w.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.NeutralBtnHover, 225);
                    _w.SelectedColor = bg;
                    _w.OutlineColor = Color.Transparent;
                    _w.HoverTextColor = Color.Transparent;
                    _w.UserData = key;
                    _w.OnClicked = (_, _) =>
                    {
                        onToggle!();
                        return true;
                    };
                }).Frame
                : new GUIFrame(
                    new RectTransform(new Point(width, height), listBox.Content.RectTransform, isFixedSize: true),
                    style: null)
                {
                    Color = bg,
                    CanBeFocused = false,
                    UserData = null
                };

            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(0.96f, 0.90f), bar.RectTransform, Anchor.Center),
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.016f,
                CanBeFocused = false
            };

            if (interactive)
            {
                var chevron = new GUIImage(
                    new RectTransform(new Vector2(0.72f, 0.72f), row.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ChevronDown),
                    scaleToFit: true)
                {
                    CanBeFocused = false,
                    Color = accentColor,
                    Rotation = isCollapsed ? -MathHelper.PiOver2 : 0f
                };
                _ = chevron;
            }

            string? rightText = countTextOverride ?? (count.HasValue ? count.Value.ToString(CultureInfo.InvariantCulture) : null);
            bool hasRight = !string.IsNullOrEmpty(rightText);

            float titleWidth = hasRight
                ? (interactive ? 0.56f : 0.60f)
                : (interactive ? 0.66f : 0.70f);
            float lineWidth = hasRight ? 0.25f : 0.26f;

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(titleWidth, 1f), row.RectTransform),
                title,
                accentColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            new GUIFrame(
                new RectTransform(new Vector2(lineWidth, 0.14f), row.RectTransform, Anchor.CenterLeft),
                "HorizontalLine")
            {
                Color = accentColor * 0.58f,
                CanBeFocused = false
            };

            if (hasRight)
            {
                new GUITextBlock(
                    new RectTransform(new Vector2(0.11f, 1f), row.RectTransform),
                    rightText!,
                    DefaultCountColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterRight)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }

            return (bar, lbl);
        }
    }
}
#endif
