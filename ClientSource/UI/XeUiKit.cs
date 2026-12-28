#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Single unified UI toolkit for XenoEnergistics (layout primitives, button styles,
    /// pixel-square icon controls, toolbar registry, bindings, and Frame-0 layout flushing).
    /// Replaces the old split XeUiChromeHelper + ad-hoc per-file MakeSmallBtn/CreateRowLabel clones.
    /// </summary>
    public static class XeUiKit
    {
        public static int BtnSm => Math.Max(22, GUI.IntScale(24f));
        public static int BtnMd => Math.Max(28, GUI.IntScale(32f));
        public static int ChipSize => Math.Max(28, GUI.IntScale(32f));
        public static int GapXs => Math.Max(2, GUI.IntScale(4f));
        public static int GapSm => Math.Max(4, GUI.IntScale(6f));
        public static int GapMd => Math.Max(6, GUI.IntScale(10f));
        public static int LabelColPx => Math.Max(58, GUI.IntScale(74f));
        public static int DividerW => Math.Max(1, GUI.IntScale(2f));
        public static int DividerH => Math.Max(16, GUI.IntScale(22f));

        // ── Layout Primitives ────────────────────────────────────────────────────

        public static GUILayoutGroup Row(
            RectTransform parent,
            int heightPx,
            int spacingPx = -1,
            bool stretch = false,
            Anchor childAnchor = Anchor.CenterLeft,
            Anchor anchor = Anchor.TopLeft)
        {
            return new GUILayoutGroup(
                new RectTransform(new Vector2(1f, 0f), parent, anchor)
                {
                    MinSize = new Point(0, heightPx),
                    MaxSize = new Point(int.MaxValue, heightPx)
                },
                isHorizontal: true,
                childAnchor)
            {
                Stretch = stretch,
                AbsoluteSpacing = spacingPx >= 0 ? spacingPx : GapXs,
                CanBeFocused = false
            };
        }

        public static GUILayoutGroup LabeledRow(
            RectTransform parent,
            string labelKey,
            string fallback,
            out GUITextBlock labelBlock,
            int labelWidthPx = -1,
            int heightPx = -1,
            int spacingPx = -1,
            bool stretch = false,
            Color? labelColor = null)
        {
            int lw = labelWidthPx > 0 ? labelWidthPx : LabelColPx;
            int h = heightPx > 0 ? heightPx : BtnMd;
            var row = Row(parent, h, spacingPx >= 0 ? spacingPx : GapSm, stretch);
            labelBlock = FixedRowLabel(row, lw, h, labelKey, fallback, labelColor);
            return row;
        }

        public static GUITextBlock FixedRowLabel(
            GUILayoutGroup parent,
            int widthPx,
            int heightPx,
            string key,
            string fallback,
            Color? color = null)
        {
            return new GUITextBlock(
                new RectTransform(new Point(widthPx, heightPx), parent.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                string.IsNullOrEmpty(key) ? fallback : TextManager.Get(key).Fallback(fallback),
                color ?? XeUiPalette.TextMutedGray,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 2, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        public static GUITextBlock RowLabel(
            GUILayoutGroup parent,
            float widthRatio,
            string key,
            string fallback,
            Color? color = null)
        {
            return new GUITextBlock(
                new RectTransform(new Vector2(widthRatio, 1f), parent.RectTransform),
                string.IsNullOrEmpty(key) ? fallback : TextManager.Get(key).Fallback(fallback),
                color ?? XeUiPalette.TextMutedGray,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 2, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        public static GUIFrame VDivider(RectTransform parent, int heightPx = -1, Color? color = null)
        {
            int h = heightPx > 0 ? heightPx : DividerH;
            return new GUIFrame(
                new RectTransform(new Point(DividerW, h), parent, Anchor.CenterLeft, isFixedSize: true),
                style: null)
            {
                Color = color ?? XeUiPalette.BorderTealMuted,
                OutlineColor = Color.Transparent,
                CanBeFocused = false
            };
        }

        public static GUILayoutGroup Stepper(
            RectTransform parent,
            string initialValue,
            int btnSizePx,
            int valueWidthPx,
            Action onDec,
            Action onInc,
            out GUITextBlock valueLabel,
            LocalizedString? decTip = null,
            LocalizedString? incTip = null)
        {
            int gap = Math.Max(2, GUI.IntScale(3f));
            var group = new GUILayoutGroup(
                new RectTransform(new Point(btnSizePx * 2 + valueWidthPx + gap * 2, btnSizePx), parent, Anchor.CenterLeft, isFixedSize: true),
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = gap,
                CanBeFocused = false
            };

            SquareTextButton(group.RectTransform, btnSizePx, "-", decTip ?? string.Empty, onDec);
            valueLabel = new GUITextBlock(
                new RectTransform(new Point(valueWidthPx, btnSizePx), group.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                initialValue,
                GUIStyle.TextColorBright,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            SquareTextButton(group.RectTransform, btnSizePx, "+", incTip ?? string.Empty, onInc);
            return group;
        }

        public static (GUIFrame Frame, GUIButton Button, GUIImage Icon) CategoryIconSlot(
            RectTransform parent,
            int sizePx,
            Sprite? sprite,
            Color tint,
            string tooltip,
            Action onClick,
            float iconScale = 0.72f)
        {
            var frame = new GUIFrame(
                new RectTransform(new Point(sizePx, sizePx), parent, Anchor.CenterLeft, isFixedSize: true),
                style: null)
            {
                Color = XeUiPalette.PanelElevated,
                OutlineColor = XeUiPalette.BorderTealStrong,
                OutlineThickness = 1f
            };
            var icon = new GUIImage(
                new RectTransform(new Vector2(iconScale, iconScale), frame.RectTransform, Anchor.Center),
                sprite,
                scaleToFit: true)
            {
                Color = tint,
                CanBeFocused = false
            };
            var btn = new GUIButton(new RectTransform(Vector2.One, frame.RectTransform), string.Empty, style: null)
            {
                Color = Color.Transparent,
                HoverColor = XeUiPalette.WithAlpha(XeUiPalette.TextSage, 45),
                PressedColor = XeUiPalette.WithAlpha(XeUiPalette.TextSage, 75),
                SelectedColor = Color.Transparent,
                ToolTip = tooltip,
                OnClicked = (_, _) => { onClick(); return true; }
            };
            return (frame, btn, icon);
        }

        // ── Buttons & Inputs ─────────────────────────────────────────────────────

        /// <summary>
        /// Single icon-button implementation (framed or frameless). SquareIconButton delegates straight here.
        /// </summary>
        public static GUIButton IconButton(
            RectTransform rect,
            Sprite? sprite,
            LocalizedString tooltip,
            Action onClick,
            out GUIImage iconImg,
            Color? normalTint = null,
            float iconScale = 0.74f,
            bool framed = true)
        {
            var tint = normalTint ?? (framed ? XeRuleIconHelper.VanillaFramedIconNormal : XeRuleIconHelper.VanillaIconNormal);
            var btn = new GUIButton(rect, string.Empty, Alignment.Center, framed ? "GUIButtonSmallFreeScale" : null)
            {
                ToolTip = tooltip,
                OnClicked = (_, _) => { onClick(); return true; }
            };
            if (!framed)
            {
                btn.Color = Color.Transparent;
                btn.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.TextSage, 45);
                btn.SelectedColor = XeUiPalette.WithAlpha(XeUiPalette.StatusGold, 38);
                btn.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.TextSage, 75);
                btn.OutlineColor = Color.Transparent;
            }
            iconImg = new GUIImage(new RectTransform(new Vector2(iconScale, iconScale), btn.RectTransform, Anchor.Center), sprite, scaleToFit: true)
            {
                CanBeFocused = false,
                Color = tint
            };
            return btn;
        }

        public static GUIButton SquareIconButton(
            RectTransform parent,
            int sizePx,
            Sprite? sprite,
            LocalizedString tooltip,
            Action onClick,
            out GUIImage iconImg,
            Color? normalTint = null,
            float iconScale = 0.72f,
            string? style = "GUIButtonSmallFreeScale",
            Anchor anchor = Anchor.CenterLeft)
        {
            var rt = new RectTransform(new Point(sizePx, sizePx), parent, anchor, isFixedSize: true);
            bool framed = style != null;
            var btn = IconButton(rt, sprite, tooltip, onClick, out iconImg, normalTint, iconScale, framed);
            if (framed && !string.Equals(style, "GUIButtonSmallFreeScale", StringComparison.Ordinal))
            {
                GUIStyle.Apply(btn, style!);
            }
            return btn;
        }

        public static GUIButton SquareTextButton(
            RectTransform parent,
            int sizePx,
            string text,
            LocalizedString tooltip,
            Action onClick,
            string style = "GUIButtonSmallFreeScale",
            Anchor anchor = Anchor.CenterLeft)
        {
            var btn = new GUIButton(
                new RectTransform(new Point(sizePx, sizePx), parent, anchor, isFixedSize: true),
                text,
                Alignment.Center,
                style)
            {
                ToolTip = tooltip,
                OnClicked = (_, _) => { onClick(); return true; }
            };
            btn.TextBlock.Padding = Vector4.Zero;
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        public static GUIButton SmallButton(
            GUILayoutGroup row,
            float widthRatio,
            LocalizedString label,
            Action onClick,
            bool selected = false,
            Color? activeTextColor = null,
            string style = "GUIButtonSmall",
            float heightRatio = 1f)
        {
            var btn = new GUIButton(
                new RectTransform(new Vector2(widthRatio, heightRatio), row.RectTransform),
                label,
                Alignment.Center,
                style)
            {
                Selected = selected,
                OnClicked = (_, _) => { onClick(); return true; }
            };
            if (activeTextColor.HasValue)
            {
                btn.TextColor = selected ? activeTextColor.Value : GUIStyle.TextColorDim;
            }
            btn.TextBlock.Padding = new Vector4(3, 0, 3, 0);
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        public static GUIButton CreateIconLabelButton(
            RectTransform rect,
            Sprite? icon,
            LocalizedString label,
            LocalizedString tooltip,
            Action onClick,
            out GUIImage iconImg,
            out GUITextBlock textBlock,
            Color? iconTint = null,
            Color? textColor = null,
            string style = "GUIButtonSmallFreeScale",
            float iconRatio = 0.30f,
            float iconScale = 0.78f)
        {
            _ = iconRatio;
            var btn = new GUIButton(rect, string.Empty, Alignment.Center, style)
            {
                ToolTip = tooltip,
                OnClicked = (_, _) => { onClick(); return true; }
            };
            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.88f, 0.90f), btn.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };
            float sqScale = Math.Clamp(iconScale, 0.62f, 0.88f);
            iconImg = new GUIImage(new RectTransform(new Vector2(sqScale, sqScale), row.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), icon, scaleToFit: true)
            {
                CanBeFocused = false,
                Color = iconTint ?? XeRuleIconHelper.VanillaFramedIconNormal
            };
            textBlock = new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), row.RectTransform, Anchor.CenterLeft), label, textColor ?? GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.Center)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            return btn;
        }

        public static GUIButton CreateSwitchRow(
            RectTransform rowRect,
            LocalizedString label,
            bool initialState,
            Action<bool> onChanged,
            LocalizedString? toolTip = null)
        {
            var row = new GUILayoutGroup(rowRect, isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var lbl = new GUITextBlock(new RectTransform(new Vector2(0.72f, 1f), row.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var sw = new GUIButton(new RectTransform(new Vector2(0.26f, 0.85f), row.RectTransform, Anchor.CenterRight), string.Empty, Alignment.Center, "SwitchHorizontal")
            {
                Selected = initialState,
                ClickSound = GUISoundType.UISwitch,
                OnClicked = (btn, _) =>
                {
                    btn.Selected = !btn.Selected;
                    onChanged?.Invoke(btn.Selected);
                    return true;
                }
            };
            if (toolTip != null)
            {
                lbl.ToolTip = toolTip;
                sw.ToolTip = toolTip;
            }
            return sw;
        }

        public static void BindAutoCommitTextBox(
            GUITextBox box,
            Func<bool> isSuppressed,
            Action<string> onCommit)
        {
            if (box == null || onCommit == null) { return; }
            string textAtFocus = string.Empty;
            box.OnSelected += (_, _) => { textAtFocus = box.Text ?? string.Empty; };
            box.OnEnterPressed += (_, text) =>
            {
                string next = text ?? string.Empty;
                textAtFocus = next;
                onCommit(next);
                box.Deselect();
                return true;
            };
            box.OnTextChanged += (_, text) =>
            {
                if (!isSuppressed() && string.IsNullOrEmpty(text))
                {
                    textAtFocus = string.Empty;
                    onCommit(string.Empty);
                }
                return true;
            };
            box.OnDeselected += (_, _) =>
            {
                string next = box.Text ?? string.Empty;
                if (!isSuppressed() && !string.Equals(next, textAtFocus, StringComparison.Ordinal))
                {
                    textAtFocus = next;
                    onCommit(next);
                }
            };
        }

        public static void SyncSliderValue(GUIScrollBar? slider, float value)
        {
            if (slider != null && GUIScrollBar.DraggingBar != slider)
            {
                slider.BarScrollValue = value;
            }
        }

        // ── Chrome, Styling & Rows ───────────────────────────────────────────────

        public static void ClearContentPreservingDragHandle(GUIFrame rootFrame)
        {
            if (rootFrame?.RectTransform == null) { return; }
            var toDetach = new List<RectTransform>();
            foreach (var child in rootFrame.RectTransform.Children)
            {
                if (child?.GUIComponent is GUIDragHandle) { continue; }
                if (child != null) { toDetach.Add(child); }
            }
            for (int i = 0; i < toDetach.Count; i++) { toDetach[i].Parent = null; }
        }

        public static GUILayoutGroup CreateVanillaPaddedBody(GUIFrame rootFrame, float relativeSpacing = 0.01f)
        {
            var margin = GUIStyle.ItemFrameMargin;
            RectTransform rectT = (rootFrame.Rect.Width > margin.X + 40 && rootFrame.Rect.Height > margin.Y + 40)
                ? new RectTransform(new Point(rootFrame.Rect.Width - margin.X, rootFrame.Rect.Height - margin.Y), rootFrame.RectTransform, Anchor.Center, isFixedSize: true)
                {
                    AbsoluteOffset = GUIStyle.ItemFrameOffset
                }
                : new RectTransform(new Vector2(0.95f, 0.89f), rootFrame.RectTransform, Anchor.BottomCenter)
                {
                    RelativeOffset = new Vector2(0f, 0.025f)
                };

            return new GUILayoutGroup(rectT, isHorizontal: false, Anchor.TopCenter)
            {
                CanBeFocused = true,
                HoverCursor = CursorState.Default,
                AlwaysOverrideCursor = true,
                Stretch = true,
                RelativeSpacing = relativeSpacing
            };
        }

        public static void ApplyPrimaryButtonStyle(GUIButton? btn)
        {
            if (btn == null) { return; }
            btn.Color = XeUiPalette.PrimaryBtn;
            btn.HoverColor = XeUiPalette.PrimaryBtnHover;
            btn.PressedColor = XeUiPalette.PrimaryBtnPressed;
            btn.SelectedColor = XeUiPalette.PrimaryBtnSelected;
            btn.TextColor = XeUiPalette.TextIceBright;
            btn.TextBlock?.OverrideTextColor(XeUiPalette.TextIceBright);
        }

        public static void ApplyDangerButtonStyle(GUIButton? btn)
        {
            if (btn == null) { return; }
            btn.Color = XeUiPalette.DangerBtn;
            btn.HoverColor = XeUiPalette.DangerBtnHover;
            btn.PressedColor = XeUiPalette.DangerBtnPressed;
            btn.TextColor = XeUiPalette.TextDangerSoft;
            btn.TextBlock?.OverrideTextColor(XeUiPalette.TextDangerSoft);
        }

        public static void ApplySecondaryButtonStyle(GUIButton? btn)
        {
            if (btn == null) { return; }
            btn.Color = XeUiPalette.PanelElevated;
            btn.HoverColor = XeUiPalette.PrimaryBtnHover;
            btn.PressedColor = XeUiPalette.PrimaryBtnPressed;
            btn.SelectedColor = XeUiPalette.PrimaryBtnSelected;
            btn.TextColor = XeUiPalette.TextCyan;
            btn.TextBlock?.OverrideTextColor(XeUiPalette.TextCyan);
        }

        public static void ApplyAccentToggleStyle(GUIButton? btn, bool active)
        {
            if (btn == null) { return; }
            btn.Selected = active;
            Color txt = active ? XeUiPalette.TextMintBright : XeUiPalette.TextDim;
            btn.Color = active ? XeUiPalette.AccentTealMid : XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 200);
            btn.HoverColor = active ? XeUiPalette.PrimaryBtn : XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 230);
            btn.SelectedColor = XeUiPalette.AccentTealMid;
            btn.TextColor = txt;
            btn.TextBlock?.OverrideTextColor(txt);
        }

        public static void SetIconLabelButtonColors(GUIButton? btn, GUIImage? icon, GUITextBlock? label, bool active, Color activeColor, Color normalColor, bool alsoStyleBg = false)
        {
            if (btn != null)
            {
                btn.Selected = active;
                if (alsoStyleBg) { ApplyAccentToggleStyle(btn, active); }
            }
            Color fg = active ? activeColor : normalColor;
            if (icon != null) { icon.Color = fg; }
            if (label != null) { label.OverrideTextColor(fg); }
        }

        public static void SetIconButtonState(GUIButton? btn, GUIImage? icon, bool active, Color activeColor, Color normalColor)
        {
            if (btn != null) { btn.Selected = active; }
            if (icon != null) { icon.Color = active ? activeColor : normalColor; }
        }

        public static void MakeReadOnlyLamp(GUITickBox? lamp)
        {
            if (lamp == null) { return; }
            lamp.CanBeFocused = false;
            lamp.OnSelected = null;
            if (lamp.Box != null) { lamp.Box.CanBeFocused = false; }
            if (lamp.TextBlock != null) { lamp.TextBlock.CanBeFocused = false; }
        }

        public static void ApplyLampStyle(GUITickBox lamp, string styleName, bool lit)
        {
            if (!string.Equals(lamp.Box.UserData as string, styleName, StringComparison.Ordinal))
            {
                GUIStyle.Apply(lamp.Box, styleName);
                lamp.Box.UserData = styleName;
            }
            lamp.Selected = lit;
            MakeReadOnlyLamp(lamp);
        }

        public static GUIFrame CreateItemRow(
            RectTransform parent,
            int rowWidth,
            int rowHeight,
            ItemPrefab? prefab,
            string primaryText,
            Color primaryColor,
            string rightText,
            Color rightColor,
            object? userData,
            bool selected = false)
        {
            var rowFrame = new GUIFrame(new RectTransform(new Point(rowWidth, rowHeight), parent, isFixedSize: true), "ListBoxElement")
            {
                UserData = userData,
                Selected = selected
            };
            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (sprite != null && XeRuleIconHelper.IsSpriteDrawable(sprite))
            {
                new GUIImage(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), sprite, scaleToFit: true)
                {
                    CanBeFocused = false,
                    Color = prefab != null && prefab.InventoryIcon != null ? prefab.InventoryIconColor : (prefab?.SpriteColor ?? Color.White)
                };
            }
            else
            {
                new GUIFrame(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), style: null)
                {
                    Color = Color.Transparent,
                    OutlineColor = Color.Transparent,
                    CanBeFocused = false
                };
            }
            new GUITextBlock(new RectTransform(new Vector2(0.65f, 1f), rowLayout.RectTransform), primaryText, primaryColor, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new GUITextBlock(new RectTransform(new Vector2(0.20f, 1f), rowLayout.RectTransform), rightText ?? string.Empty, rightColor, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            return rowFrame;
        }

        // ── Toolbar Extension Registry ───────────────────────────────────────────

        public sealed class XeUiToolbarButtonSpec
        {
            public string Id { get; init; } = string.Empty;
            public Sprite? Icon { get; init; }
            public Func<Sprite?>? IconProvider { get; init; }
            public LocalizedString? Tooltip { get; init; }
            public int Order { get; init; } = 100;
            public Color? NormalTint { get; init; }
            public Func<bool>? IsVisible { get; init; }
            public Action? OnClick { get; init; }
            public Action<ushort>? OnClickWithTerminal { get; init; }
            public Func<ushort, bool>? IsVisibleForTerminal { get; init; }
        }

        public static class XeUiToolbarRegistry
        {
            private static readonly Dictionary<string, List<XeUiToolbarButtonSpec>> Slots =
                new(StringComparer.OrdinalIgnoreCase);

            public static void Clear() => Slots.Clear();

            public static void Register(string slotId, XeUiToolbarButtonSpec spec)
            {
                if (string.IsNullOrWhiteSpace(slotId) || spec == null || string.IsNullOrWhiteSpace(spec.Id)) { return; }
                if (!Slots.TryGetValue(slotId, out var list))
                {
                    list = new List<XeUiToolbarButtonSpec>();
                    Slots[slotId] = list;
                }
                list.RemoveAll(s => string.Equals(s.Id, spec.Id, StringComparison.OrdinalIgnoreCase));
                list.Add(spec);
                list.Sort((a, b) => a.Order.CompareTo(b.Order));
            }

            public static void Unregister(string slotId, string buttonId)
            {
                if (string.IsNullOrWhiteSpace(slotId) || string.IsNullOrWhiteSpace(buttonId)) { return; }
                if (Slots.TryGetValue(slotId, out var list))
                {
                    list.RemoveAll(s => string.Equals(s.Id, buttonId, StringComparison.OrdinalIgnoreCase));
                }
            }

            public static IReadOnlyList<XeUiToolbarButtonSpec> Get(string slotId)
            {
                if (string.IsNullOrWhiteSpace(slotId) || !Slots.TryGetValue(slotId, out var list))
                {
                    return Array.Empty<XeUiToolbarButtonSpec>();
                }
                return list;
            }
        }

        public static List<(GUIButton Button, XeUiToolbarButtonSpec Spec)> PopulateToolbarExtras(GUILayoutGroup target, string slotId, float heightScale = 0.88f, ushort terminalId = 0)
        {
            var created = new List<(GUIButton, XeUiToolbarButtonSpec)>();
            if (target == null) { return created; }
            var specs = XeUiToolbarRegistry.Get(slotId);
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                bool visible = (spec.IsVisible == null || spec.IsVisible()) &&
                               (spec.IsVisibleForTerminal == null || spec.IsVisibleForTerminal(terminalId));
                var sprite = spec.IconProvider?.Invoke() ?? spec.Icon;
                var captured = spec;
                ushort capturedTermId = terminalId;
                var btn = IconButton(
                    new RectTransform(new Vector2(heightScale, heightScale), target.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                    sprite,
                    spec.Tooltip ?? spec.Id,
                    () =>
                    {
                        if (captured.OnClickWithTerminal != null) { captured.OnClickWithTerminal(capturedTermId); }
                        else { captured.OnClick?.Invoke(); }
                    },
                    out _,
                    spec.NormalTint ?? XeRuleIconHelper.VanillaFramedIconNormal,
                    iconScale: 0.74f,
                    framed: true);
                btn.Visible = visible;
                btn.IgnoreLayoutGroups = !visible;
                created.Add((btn, spec));
            }
            target.Recalculate();
            return created;
        }

        // ── Layout Flushing & Clipped Tooltips ───────────────────────────────────

        private static readonly Action? GuiRefreshUpdateListDelegate = CreateGuiRefreshDelegate();
        private static readonly Action<GUIImage>? GuiImageRecalculateScaleDelegate = CreateGuiImageRecalcDelegate();
        private static readonly FieldInfo? GuiImageScaleToFitField = typeof(GUIImage).GetField("scaleToFit", BindingFlags.Instance | BindingFlags.NonPublic);
        private static bool pendingUpdateListFlush;

        private sealed class ClippedToolTipState { public LocalizedString Text = string.Empty; }
        private static readonly ConditionalWeakTable<GUIComponent, ClippedToolTipState> ClippedToolTips = new();

        private static Action? CreateGuiRefreshDelegate()
        {
            try
            {
                var m = typeof(GUI).GetMethod("RefreshUpdateList", BindingFlags.Static | BindingFlags.NonPublic);
                return m != null ? (Action)Delegate.CreateDelegate(typeof(Action), m) : null;
            }
            catch { return null; }
        }

        private static Action<GUIImage>? CreateGuiImageRecalcDelegate()
        {
            try
            {
                var m = typeof(GUIImage).GetMethod("RecalculateScale", BindingFlags.Instance | BindingFlags.NonPublic);
                return m != null ? (Action<GUIImage>)Delegate.CreateDelegate(typeof(Action<GUIImage>), m) : null;
            }
            catch { return null; }
        }

        public static int SafeClamp(int value, int min, int max) =>
            XenoEnergistics.Core.XeMath.SafeClamp(value, min, max);

        public static float SafeClamp(float value, float min, float max) =>
            XenoEnergistics.Core.XeMath.SafeClamp(value, min, max);

        /// <summary>
        /// Single source of truth for resetting child RelativeSize fractions inside a
        /// <see cref="GUILayoutGroup"/> whose Stretch=true mutates children in place.
        /// Preserves exact proportional weights within <paramref name="availableFraction"/>
        /// so repeated toggles/collapses never accumulate drift.
        /// </summary>
        public static void NormalizeStretchWeights(
            GUILayoutGroup? group,
            float availableFraction,
            params (GUIComponent? Child, float Weight)[] entries)
        {
            if (group == null || entries == null || entries.Length == 0) { return; }
            float total = 0f;
            for (int i = 0; i < entries.Length; i++)
            {
                var (child, weight) = entries[i];
                if (child == null || child.IgnoreLayoutGroups || !child.Visible || weight <= 0f) { continue; }
                total += weight;
            }
            if (total <= 0.0001f) { return; }

            float scale = SafeClamp(availableFraction, 0.05f, 1.0f) / total;
            bool horizontal = group.IsHorizontal;
            for (int i = 0; i < entries.Length; i++)
            {
                var (child, weight) = entries[i];
                if (child == null || child.IgnoreLayoutGroups || !child.Visible || weight <= 0f) { continue; }
                float frac = weight * scale;
                var cur = child.RectTransform.RelativeSize;
                child.RectTransform.RelativeSize = horizontal
                    ? new Vector2(frac, cur.Y)
                    : new Vector2(cur.X, frac);
            }
        }

        public static void CommitVisibleNow(GUIComponent? root)
        {
            if (root == null || !root.Visible) { return; }
            root.AddToGUIUpdateList();
            pendingUpdateListFlush = true;
        }

        public static void FlushPendingUpdateList()
        {
            if (!pendingUpdateListFlush) { return; }
            pendingUpdateListFlush = false;
            try { GuiRefreshUpdateListDelegate?.Invoke(); }
            catch { }
        }

        public static void FlushLayout(GUIComponent? root, bool commitVisible = false)
        {
            if (root == null) { return; }
            root.RectTransform.RecalculateChildren(true);
            FlushLayoutPass(root);
            if (commitVisible && root.Visible) { CommitVisibleNow(root); }
        }

        private static double lastScrollWheelTime = double.NegativeInfinity;
        private const double ScrollToolTipDebounceSeconds = 0.10;

        public static void NotifyScrollWheelActive()
        {
            lastScrollWheelTime = Timing.TotalTime;
        }

        public static void SetDropDownToolTip(GUIDropDown? dropDown, LocalizedString? tooltip)
        {
            if (dropDown == null) { return; }
            dropDown.ToolTip = string.Empty;
            if (dropDown.ListBox != null)
            {
                dropDown.ListBox.ToolTip = string.Empty;
            }
            if (dropDown.Button == null) { return; }
            LocalizedString tip = tooltip ?? string.Empty;
            dropDown.Button.ToolTip = tip;
            dropDown.Button.OnDrawToolTip = btn =>
            {
                btn.ToolTip = dropDown.Dropped ? string.Empty : tip;
            };
        }

        public static GUIDropDown CreateDropDown(
            RectTransform rectT,
            int elementCount,
            LocalizedString? buttonToolTip = null,
            int minListWidthPx = 0)
        {
            var dd = new GUIDropDown(rectT, elementCount: elementCount);
            if (dd.Button?.TextBlock != null)
            {
                dd.Button.TextBlock.AutoScaleHorizontal = true;
            }
            if (minListWidthPx > 0 && dd.ListBox != null)
            {
                dd.ListBox.RectTransform.MinSize = new Point(minListWidthPx, 0);
            }
            SetDropDownToolTip(dd, buttonToolTip);
            return dd;
        }

        public static void SetSafeSprite(GUIImage? img, Sprite? sprite, Color? color = null)
        {
            if (img == null) { return; }
            if (sprite != null && XeRuleIconHelper.IsSpriteDrawable(sprite))
            {
                img.Sprite = sprite;
                if (color.HasValue) { img.Color = color.Value; }
                img.Visible = true;
            }
            else
            {
                img.Sprite = null;
                img.Visible = false;
            }
        }

        public static GUITextBox CreateSearchBox(
            RectTransform rectTransform,
            string initialText = "",
            LocalizedString? tooltip = null,
            Action<string>? onTextChanged = null)
        {
            var box = new GUITextBox(
                rectTransform,
                initialText ?? string.Empty,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true)
            {
                OverflowClip = true
            };
            if (tooltip != null && !string.IsNullOrEmpty(tooltip.Value))
            {
                box.ToolTip = tooltip;
            }
            box.OnEnterPressed += (_, _) =>
            {
                box.Deselect();
                return true;
            };
            if (onTextChanged != null)
            {
                box.OnTextChanged += (_, txt) =>
                {
                    onTextChanged(txt ?? string.Empty);
                    return true;
                };
            }
            return box;
        }

        public static void SetClippedRowToolTip(GUIComponent row, GUIListBox listBox, LocalizedString tooltip)
        {
            if (row == null || listBox == null) { return; }
            var state = ClippedToolTips.GetOrCreateValue(row);
            state.Text = tooltip;
            row.ToolTip = tooltip;
            row.OnDrawToolTip = comp =>
            {
                if (!ClippedToolTips.TryGetValue(comp, out var s)) { return; }
                if ((Timing.TotalTime - lastScrollWheelTime) < ScrollToolTipDebounceSeconds)
                {
                    comp.ToolTip = string.Empty;
                    return;
                }
                var view = listBox.Rect;
                var rowRect = comp.Rect;
                Vector2 mouse = PlayerInput.MousePosition;
                bool outOfView = !view.Contains(mouse) ||
                                 !rowRect.Contains(mouse) ||
                                 rowRect.Top < view.Top - 2 ||
                                 rowRect.Bottom > view.Bottom + 2 ||
                                 rowRect.Left < view.Left - 2 ||
                                 rowRect.Right > view.Right + 2;
                comp.ToolTip = outOfView ? string.Empty : s.Text;
            };
        }

        public static T Init<T>(T control, Action<T> configure) where T : GUIComponent
        {
            configure(control);
            return control;
        }

        public static GUIButton CreateButton(
            RectTransform rectT,
            LocalizedString text,
            Alignment textAlignment = Alignment.Center,
            string? style = "GUIButtonSmall")
            => new GUIButton(rectT, text, textAlignment, style);

        public static GUIButton CreateButton(
            RectTransform rectT,
            Alignment textAlignment,
            string? style = "GUIButtonSmall")
            => new GUIButton(rectT, textAlignment, style);

        public static GUIButton CreateIconButton(
            RectTransform rectT,
            string? style = "GUIButtonSmall")
            => new GUIButton(rectT, style: style);

        public static GUIButton CreateCloseButton(
            RectTransform rectT,
            string toolTip = "")
        {
            var btn = new GUIButton(rectT, string.Empty, Alignment.Center, "GUICancelButton");
            if (!string.IsNullOrEmpty(toolTip))
            {
                btn.ToolTip = toolTip;
            }
            return btn;
        }

        public static GUITickBox CreateTickBox(
            RectTransform rectT,
            LocalizedString label,
            GUIFont? font = null,
            string style = "GUITickBox")
            => new GUITickBox(rectT, label, font ?? GUIStyle.SmallFont, style);

        public static GUITextBox CreateTextBox(
            RectTransform rectT,
            string text = "",
            Color? textColor = null,
            GUIFont? font = null,
            Alignment textAlignment = Alignment.CenterLeft,
            bool wrap = false,
            string style = "",
            Color? color = null,
            bool createClearButton = false)
            => new GUITextBox(rectT, text, textColor, font, textAlignment, wrap, style, color, createClearButton);

        public static GUILayoutGroup CreateQtyStepperBar(
            RectTransform parent,
            string initialText,
            Action<int> onAdjust,
            Action<string> onCommitText,
            out GUITextBox qtyBox,
            float heightRatio = 0.54f)
        {
            var qtyBar = new GUILayoutGroup(
                new RectTransform(new Vector2(1f, heightRatio), parent),
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            GUIButton MakeStepBtn(float ratio, string label, int delta)
            {
                var b = Init(CreateButton(
                    new RectTransform(new Vector2(ratio, 1f), qtyBar.RectTransform),
                    label,
                    Alignment.Center,
                    "GUIButtonSmallFreeScale"), _w =>
                {
                    _w.OnClicked = (_, _) => { onAdjust(delta); return true; };
                });
                b.TextBlock.Padding = Vector4.Zero;
                b.TextBlock.AutoScaleHorizontal = true;
                return b;
            }
            MakeStepBtn(0.17f, "-10", -10);
            MakeStepBtn(0.15f, "-1", -1);
            var box = CreateTextBox(
                new RectTransform(new Vector2(0.32f, 1f), qtyBar.RectTransform),
                initialText,
                GUIStyle.TextColorBright,
                GUIStyle.SmallFont,
                Alignment.Center);
            box.OnEnterPressed += (tb, text) =>
            {
                onCommitText(text);
                tb.Deselect();
                return true;
            };
            box.OnDeselected += (_, _) => onCommitText(box.Text ?? string.Empty);
            qtyBox = box;
            MakeStepBtn(0.15f, "+1", 1);
            MakeStepBtn(0.17f, "+10", 10);
            return qtyBar;
        }

        public static GUIListBox CreateListBox(
            RectTransform rectT,
            bool isHorizontal = false,
            string style = "")
            => string.IsNullOrEmpty(style)
                ? new GUIListBox(rectT, isHorizontal: isHorizontal)
                : new GUIListBox(rectT, isHorizontal: isHorizontal, style: style);

        public static void FlushListBox(GUIListBox? listBox, float targetScroll)
        {
            if (listBox == null) { return; }
            FlushLayoutPass(listBox);
            listBox.UpdateScrollBarSize();
            listBox.BarScroll = targetScroll;
            listBox.RecalculateChildren();
        }

        private static void FlushLayoutPass(GUIComponent comp)
        {
            if (!comp.Visible) { return; }
            if (comp is GUIListBox lb)
            {
                lb.RecalculateChildren();
                lb.UpdateScrollBarSize();
            }
            else if (comp is GUILayoutGroup lg)
            {
                lg.Recalculate();
            }
            else if (comp is GUIImage img)
            {
                PrewarmGuiImage(img);
            }

            foreach (var child in comp.Children)
            {
                if (child != null && child.Visible) { FlushLayoutPass(child); }
            }
        }

        private static void PrewarmGuiImage(GUIImage img)
        {
            img.LoadAsynchronously = false;
            var sp = img.Sprite;
            if (sp == null) { return; }
            if (!XeRuleIconHelper.IsSpriteDrawable(sp))
            {
                img.Sprite = null;
                return;
            }
            if (GuiImageRecalculateScaleDelegate != null && GuiImageScaleToFitField != null)
            {
                object? modeObj = GuiImageScaleToFitField.GetValue(img);
                if (modeObj is GUIImage.ScalingMode mode && mode != GUIImage.ScalingMode.None)
                {
                    GuiImageRecalculateScaleDelegate(img);
                }
            }
        }
    }
}
#endif
