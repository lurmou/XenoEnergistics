#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI.Chrome
{
    public sealed class XeBadgeWidget
    {
        public GUICustomComponent View { get; }
        public XeBadgeTone Tone { get; set; } = XeBadgeTone.Neutral;
        public XeIconId Icon { get; set; } = XeIconId.None;
        public string Text { get; set; } = string.Empty;
        public bool Pill { get; set; } = true;
        public GUIFont? Font { get; set; }

        public bool Visible
        {
            get => View.Visible;
            set => View.Visible = value;
        }

        public LocalizedString ToolTip
        {
            get => View.ToolTip;
            set
            {
                View.ToolTip = value;
                View.CanBeFocused = !string.IsNullOrEmpty(value?.Value);
            }
        }

        public XeBadgeWidget(RectTransform rectT, XeBadgeTone tone = XeBadgeTone.Neutral, XeIconId icon = XeIconId.None, string text = "", bool pill = true, bool canFocus = false)
        {
            Tone = tone;
            Icon = icon;
            Text = text;
            Pill = pill;
            View = new GUICustomComponent(rectT, Draw, null)
            {
                CanBeFocused = canFocus
            };
        }

        private void Draw(SpriteBatch sb, GUICustomComponent component)
        {
            if (!Visible) { return; }
            var r = component.Rect;
            int padV = r.Height > 26 ? (r.Height - 22) / 2 : 1;
            var drawRect = new Rectangle(r.X, r.Y + padV, r.Width, Math.Max(14, r.Height - padV * 2));
            XeUiDraw.DrawSemanticBadge(sb, drawRect, Tone, Icon, Text, Font ?? GUIStyle.SmallFont, Pill);
        }
    }

    public sealed class XeStatMeterWidget
    {
        public GUICustomComponent View { get; }
        public float Ratio { get; set; }
        public Color FillColor { get; set; } = XeUiPalette.MeterGreen;
        public string Label { get; set; } = string.Empty;
        public float ReserveMarkerRatio { get; set; } = -1f;
        public Color? ReserveColor { get; set; }
        public GUIFont? Font { get; set; }

        public bool Visible
        {
            get => View.Visible;
            set => View.Visible = value;
        }

        public LocalizedString ToolTip
        {
            get => View.ToolTip;
            set
            {
                View.ToolTip = value;
                View.CanBeFocused = !string.IsNullOrEmpty(value?.Value);
            }
        }

        public XeStatMeterWidget(RectTransform rectT, bool canFocus = false)
        {
            View = new GUICustomComponent(rectT, Draw, null)
            {
                CanBeFocused = canFocus
            };
        }

        private void Draw(SpriteBatch sb, GUICustomComponent component)
        {
            if (!Visible) { return; }
            XeUiDraw.DrawStatMeter(sb, component.Rect, Ratio, FillColor, Label, ReserveMarkerRatio, ReserveColor, Font ?? GUIStyle.SmallFont);
        }
    }

    public sealed class XeInlineAlertWidget
    {
        public GUICustomComponent View { get; }
        public XeBadgeTone Tone { get; set; } = XeBadgeTone.Neutral;
        public XeIconId Icon { get; set; } = XeIconId.Info;
        public string Text { get; set; } = string.Empty;
        public GUIFont? Font { get; set; }

        public bool Visible
        {
            get => View.Visible;
            set => View.Visible = value;
        }

        public XeInlineAlertWidget(RectTransform rectT, XeBadgeTone tone = XeBadgeTone.Neutral, XeIconId icon = XeIconId.Info, string text = "")
        {
            Tone = tone;
            Icon = icon;
            Text = text;
            View = new GUICustomComponent(rectT, Draw, null)
            {
                CanBeFocused = false
            };
        }

        private void Draw(SpriteBatch sb, GUICustomComponent component)
        {
            if (!Visible) { return; }
            XeUiDraw.DrawInlineAlert(sb, component.Rect, Tone, Icon, Text, Font ?? GUIStyle.SmallFont);
        }
    }

    /// <summary>
    /// Transparent native GUIButton host paired with a zero-GC EmberUI custom renderer.
    /// Preserves vanilla audio, ToolTip, Z-order modal blocking, and HoldPan attachments.
    /// </summary>
    public sealed class XeChipButton
    {
        public GUIButton Button { get; }
        public XeIconId Icon { get; set; } = XeIconId.None;
        public string Label { get; set; } = string.Empty;
        public string? CountBadge { get; set; }
        public XeBadgeTone? SelectedTone { get; set; } = XeBadgeTone.Active;
        public XeBadgeTone? BaseTone { get; set; }
        public XeBadgeTone? HoverTone { get; set; }
        public bool ShowCheckbox { get; set; }
        public bool IconOnly { get; set; }
        public bool Pill { get; set; }
        public Alignment TextAlign { get; set; } = Alignment.Center;
        public GUIFont? Font { get; set; }
        public Color? TextColorOverride { get; set; }
        public Color? IconColorOverride { get; set; }

        public bool Selected
        {
            get => Button.Selected;
            set => Button.Selected = value;
        }

        public bool Enabled
        {
            get => Button.Enabled;
            set => Button.Enabled = value;
        }

        public bool Visible
        {
            get => Button.Visible;
            set => Button.Visible = value;
        }

        public LocalizedString ToolTip
        {
            get => Button.ToolTip;
            set => Button.ToolTip = value;
        }

        public object? UserData
        {
            get => Button.UserData;
            set => Button.UserData = value;
        }

        public XeChipButton(RectTransform rectT, string label = "", XeIconId icon = XeIconId.None, Func<bool>? onClick = null)
        {
            Label = label;
            Icon = icon;

            Button = new GUIButton(rectT, LocalizedString.EmptyString, Alignment.Center, style: null)
            {
                Color = Color.Transparent,
                HoverColor = Color.Transparent,
                SelectedColor = Color.Transparent,
                PressedColor = Color.Transparent,
                OutlineColor = Color.Transparent
            };

            if (onClick != null)
            {
                Button.OnClicked = (_, _) => onClick();
            }

            new GUICustomComponent(new RectTransform(Vector2.One, Button.RectTransform), Draw, null)
            {
                CanBeFocused = false
            };
        }

        private void Draw(SpriteBatch sb, GUICustomComponent component)
        {
            if (!Visible) { return; }
            var r = Button.Rect;
            if (r.Width <= 4 || r.Height <= 4) { return; }

            var state = Button.State;
            bool isSelected = Button.Selected;
            bool isEnabled = Button.Enabled;
            bool isHover = isEnabled && (state == GUIComponent.ComponentState.Hover || state == GUIComponent.ComponentState.HoverSelected);
            bool isPressed = isEnabled && state == GUIComponent.ComponentState.Pressed;

            Color fill;
            Color border;
            Color fg;
            Color iconFg;

            if (!isEnabled)
            {
                fill = XeUiPalette.SurfaceDisabled;
                border = XeUiPalette.BorderDisabled;
                fg = XeUiPalette.TextDisabled;
                iconFg = XeUiPalette.TextDisabled;
            }
            else if (isSelected && SelectedTone.HasValue)
            {
                var st = XeUiPalette.GetTone(SelectedTone.Value);
                fill = isPressed ? Color.Lerp(st.Fill, Color.Black, 0.20f) : st.Fill;
                border = isHover ? Color.Lerp(st.Border, Color.White, 0.25f) : st.Border;
                fg = st.Text;
                iconFg = st.Icon;
            }
            else if (isHover && HoverTone.HasValue)
            {
                var ht = XeUiPalette.GetTone(HoverTone.Value);
                fill = isPressed ? Color.Lerp(ht.Fill, Color.Black, 0.20f) : ht.Fill;
                border = ht.Border;
                fg = ht.Text;
                iconFg = ht.Icon;
            }
            else if (BaseTone.HasValue)
            {
                var bt = XeUiPalette.GetTone(BaseTone.Value);
                fill = isPressed ? Color.Lerp(bt.Fill, Color.Black, 0.20f) : (isHover ? Color.Lerp(bt.Fill, Color.White, 0.08f) : bt.Fill);
                border = isHover ? Color.Lerp(bt.Border, Color.White, 0.25f) : bt.Border;
                fg = bt.Text;
                iconFg = bt.Icon;
            }
            else
            {
                fill = isPressed ? XeUiPalette.SurfacePressed : (isHover ? XeUiPalette.SurfaceHover : (isSelected ? XeUiPalette.SurfaceSelected : XeUiPalette.SurfaceControl));
                border = isHover ? XeUiPalette.BorderHover : (isSelected ? XeUiPalette.BorderSelected : XeUiPalette.BorderDefault);
                fg = isHover || isSelected ? XeUiPalette.TextBright : XeUiPalette.TextNormal;
                iconFg = isHover || isSelected ? XeUiPalette.BorderSelected : XeUiPalette.TextNormal;
            }

            if (TextColorOverride.HasValue && isEnabled && !isSelected)
            {
                fg = TextColorOverride.Value;
            }
            if (IconColorOverride.HasValue && isEnabled)
            {
                iconFg = IconColorOverride.Value;
            }

            if (Pill)
            {
                XeUiDraw.DrawPill(sb, r, fill, border);
            }
            else
            {
                XeUiDraw.DrawRoundedRect(sb, r, fill, border, 5);
            }

            if (IconOnly)
            {
                if (Icon != XeIconId.None)
                {
                    int sz = Math.Clamp(Math.Min(r.Width, r.Height) - 8, 10, 18);
                    XeUiDraw.DrawIcon(sb, Icon, new Rectangle(r.Center.X - sz / 2, r.Center.Y - sz / 2, sz, sz), iconFg);
                }
                return;
            }

            var font = Font ?? GUIStyle.SmallFont;
            int padX = Math.Clamp(r.Height / 4, 5, 10);
            int leftCursor = r.X + padX;
            int rightCursor = r.Right - padX;

            if (ShowCheckbox)
            {
                int boxSz = Math.Clamp(r.Height - 10, 12, 16);
                XeUiDraw.DrawCheckBox(sb, new Rectangle(leftCursor, r.Y + (r.Height - boxSz) / 2, boxSz, boxSz), isSelected, isHover);
                leftCursor += boxSz + 7;
            }

            if (!string.IsNullOrEmpty(CountBadge))
            {
                float cw = font != null ? font.MeasureString(CountBadge).X : 12f;
                int pillH = Math.Clamp(r.Height - 8, 13, 18);
                int pillW = Math.Clamp((int)MathF.Ceiling(cw) + 10, pillH, Math.Max(pillH, r.Width / 2));
                var badgeRect = new Rectangle(rightCursor - pillW, r.Y + (r.Height - pillH) / 2, pillW, pillH);
                var badgeBg = isSelected ? XeUiPalette.WithAlpha(XeUiPalette.GetTone(SelectedTone ?? XeBadgeTone.Active).Border, 0.32f) : XeUiPalette.SurfaceWell;
                var badgeBorder = isSelected ? XeUiPalette.WithAlpha(border, 0.85f) : XeUiPalette.BorderSubtle;
                XeUiDraw.DrawCountPill(sb, badgeRect, CountBadge, badgeBg, badgeBorder, isSelected ? XeUiPalette.TextBright : XeUiPalette.TextDim, font);
                rightCursor = badgeRect.X - 5;
            }

            bool hasIcon = Icon != XeIconId.None;
            bool hasText = !string.IsNullOrEmpty(Label);

            if (hasIcon && hasText && TextAlign == Alignment.Center && !ShowCheckbox)
            {
                int iconSz = Math.Clamp(r.Height - 10, 10, 15);
                int gap = 5;
                float textW = font != null ? font.MeasureString(Label).X : 0f;
                float totalW = iconSz + gap + textW;
                int availW = Math.Max(4, rightCursor - leftCursor);
                int startX = totalW < availW
                    ? leftCursor + (availW - (int)MathF.Round(totalW)) / 2
                    : leftCursor;
                XeUiDraw.DrawIcon(sb, Icon, new Rectangle(startX, r.Y + (r.Height - iconSz) / 2, iconSz, iconSz), iconFg);
                int tx = startX + iconSz + gap;
                XeUiDraw.DrawFittedText(sb, font, Label, new Rectangle(tx, r.Y, Math.Max(4, rightCursor - tx), r.Height), fg, Alignment.CenterLeft);
                return;
            }

            if (hasIcon)
            {
                int iconSz = Math.Clamp(r.Height - 10, 10, 15);
                XeUiDraw.DrawIcon(sb, Icon, new Rectangle(leftCursor, r.Y + (r.Height - iconSz) / 2, iconSz, iconSz), iconFg);
                leftCursor += iconSz + 5;
            }

            if (hasText)
            {
                int avail = Math.Max(4, rightCursor - leftCursor);
                XeUiDraw.DrawFittedText(sb, font, Label, new Rectangle(leftCursor, r.Y, avail, r.Height), fg, ShowCheckbox && TextAlign == Alignment.Center ? Alignment.CenterLeft : TextAlign);
            }
        }
    }

    /// <summary>
    /// EmberUI-style capsule toggle switch row hosted inside a Barotrauma GUIButton.
    /// </summary>
    public sealed class XeToggleWidget
    {
        public GUIButton Button { get; }
        public bool IsOn { get; set; }
        public string Label { get; set; } = string.Empty;
        public Action<bool>? OnToggled { get; set; }
        public GUIFont? Font { get; set; }

        public bool Visible
        {
            get => Button.Visible;
            set => Button.Visible = value;
        }

        public bool Enabled
        {
            get => Button.Enabled;
            set => Button.Enabled = value;
        }

        public LocalizedString ToolTip
        {
            get => Button.ToolTip;
            set => Button.ToolTip = value;
        }

        public XeToggleWidget(RectTransform rectT, string label, bool initialState = false, Action<bool>? onToggled = null)
        {
            Label = label;
            IsOn = initialState;
            OnToggled = onToggled;

            Button = new GUIButton(rectT, LocalizedString.EmptyString, Alignment.Center, style: null)
            {
                Color = Color.Transparent,
                HoverColor = Color.Transparent,
                SelectedColor = Color.Transparent,
                PressedColor = Color.Transparent,
                OutlineColor = Color.Transparent,
                OnClicked = (btn, _) =>
                {
                    if (!btn.Enabled) { return false; }
                    IsOn = !IsOn;
                    OnToggled?.Invoke(IsOn);
                    return true;
                }
            };

            new GUICustomComponent(new RectTransform(Vector2.One, Button.RectTransform), Draw, null)
            {
                CanBeFocused = false
            };
        }

        private void Draw(SpriteBatch sb, GUICustomComponent component)
        {
            if (!Visible) { return; }
            var r = Button.Rect;
            if (r.Width <= 8 || r.Height <= 8) { return; }

            var state = Button.State;
            bool isHover = Button.Enabled && (state == GUIComponent.ComponentState.Hover || state == GUIComponent.ComponentState.HoverSelected);
            bool isPressed = Button.Enabled && state == GUIComponent.ComponentState.Pressed;

            Color bg = !Button.Enabled
                ? XeUiPalette.SurfaceDisabled
                : (isPressed ? XeUiPalette.SurfacePressed : (isHover ? XeUiPalette.SurfaceHover : XeUiPalette.SurfaceControl));
            Color border = !Button.Enabled
                ? XeUiPalette.BorderDisabled
                : (isHover ? XeUiPalette.BorderHover : (IsOn ? XeUiPalette.WithAlpha(XeUiPalette.SwitchBorderOn, 0.65f) : XeUiPalette.BorderDefault));

            XeUiDraw.DrawRoundedRect(sb, r, bg, border, 5);

            int trackH = Math.Clamp(r.Height - 10, 12, 17);
            int trackW = Math.Clamp((int)MathF.Round(trackH * 1.9f), 24, 34);
            var trackRect = new Rectangle(r.Right - trackW - 7, r.Y + (r.Height - trackH) / 2, trackW, trackH);

            XeUiDraw.DrawToggleSwitch(sb, trackRect, IsOn, isHover, Button.Enabled);

            int textW = Math.Max(4, trackRect.X - 6 - (r.X + 8));
            Color textColor = !Button.Enabled
                ? XeUiPalette.TextDisabled
                : (IsOn ? XeUiPalette.TextBright : XeUiPalette.TextNormal);
            XeUiDraw.DrawFittedText(sb, Font ?? GUIStyle.SmallFont, Label, new Rectangle(r.X + 8, r.Y, textW, r.Height), textColor, Alignment.CenterLeft);
        }
    }

    public readonly struct XeLegendEntry
    {
        public readonly Color Color;
        public readonly string Label;
        public readonly bool Dashed;

        public XeLegendEntry(Color color, string label, bool dashed = false)
        {
            Color = color;
            Label = label;
            Dashed = dashed;
        }
    }

    /// <summary>
    /// Visual chart legend bar rendering real color swatches / dashed reserve segments next to concise labels.
    /// </summary>
    public sealed class XeLegendBarWidget
    {
        private readonly List<XeLegendEntry> entries = new();
        public GUICustomComponent View { get; }

        public XeLegendBarWidget(RectTransform rectT)
        {
            View = new GUICustomComponent(rectT, Draw, null)
            {
                CanBeFocused = false
            };
        }

        public void SetEntries(params XeLegendEntry[] items)
        {
            entries.Clear();
            if (items != null)
            {
                entries.AddRange(items);
            }
        }

        private void Draw(SpriteBatch sb, GUICustomComponent component)
        {
            if (entries.Count == 0) { return; }
            var r = component.Rect;
            var font = GUIStyle.SmallFont;
            if (font == null || r.Width <= 20 || r.Height <= 8) { return; }

            XeUiIcons.EnsureInitialized(sb);

            // Compute total unscaled width and scale down slightly if needed to prevent overflow
            float totalUnscaled = 0f;
            const float swatchW = 11f;
            const float gapAfterSwatch = 3f;
            const float gapBetweenEntries = 8f;
            for (int i = 0; i < entries.Count; i++)
            {
                float lw = font.MeasureString(entries[i].Label).X;
                totalUnscaled += swatchW + gapAfterSwatch + lw;
                if (i + 1 < entries.Count) { totalUnscaled += gapBetweenEntries; }
            }

            float scale = totalUnscaled > r.Width ? Math.Clamp(r.Width / Math.Max(1f, totalUnscaled), 0.72f, 1f) : 1f;
            float cursorX = Math.Max(r.X, r.Right - totalUnscaled * scale);
            float centerY = r.Y + r.Height * 0.5f;

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                int sx = (int)MathF.Round(cursorX);
                int sw = Math.Max(6, (int)MathF.Round(swatchW * scale));
                if (e.Dashed)
                {
                    int cy = (int)MathF.Round(centerY) - 1;
                    int seg1 = Math.Max(2, sw / 2 - 1);
                    sb.Draw(XeUiIcons.Pixel, new Rectangle(sx, cy, seg1, 2), e.Color);
                    sb.Draw(XeUiIcons.Pixel, new Rectangle(sx + sw - seg1, cy, seg1, 2), e.Color);
                }
                else
                {
                    int sy = (int)MathF.Round(centerY - 2f);
                    sb.Draw(XeUiIcons.Pixel, new Rectangle(sx, sy, sw, 4), e.Color);
                }

                float tx = cursorX + (swatchW + gapAfterSwatch) * scale;
                float lw = font.MeasureString(e.Label).X;
                float ty = centerY - font.LineHeight * scale * 0.5f;
                font.DrawString(sb, e.Label, new Vector2(MathF.Round(tx), MathF.Round(ty)), XeUiPalette.TextDim, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                cursorX = tx + lw * scale + gapBetweenEntries * scale;
            }
        }
    }
}
#endif
