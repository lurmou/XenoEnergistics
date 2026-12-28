#if CLIENT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using XenoEnergistics.Network;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Injects ultra-compact GregTech-style icon-only XE output controls into the top-right title row of vanilla Deconstructor UIs:
    /// - [XE] status emblem (online green / offline red)
    /// - [⟳] Auto-Return XE toggle icon button (lit teal = ON, dimmed = OFF; persisted on XeControllerConfig)
    /// - [↓] Return XE icon button (immediately returns all safe outputs to the online XE network)
    /// Leaves the vanilla "Output ────" header and output slot hitboxes completely untouched.
    /// Zero XML overrides and zero modifications to vanilla Deconstructor processing logic.
    /// </summary>
    public static class XeDeconstructorBridge
    {
        public sealed class OutputControlRefs
        {
            public GUILayoutGroup Root = null!;
            public GUIImage XeIcon = null!;
            public GUIButton AutoReturnBtn = null!;
            public GUIImage AutoReturnIcon = null!;
            public GUIButton ReturnNowBtn = null!;
            public GUIImage ReturnNowIcon = null!;
        }

        private sealed class OverlayState
        {
            public GUIFrame? BoundFrame;
            public GUITextBlock? BoundTitleBlock;
            public Vector4? SavedTitlePadding;
            public bool SavedTitleAutoScaleH;
            public int LastTitleWidth;
            public int LastTitleHeight;
            public OutputControlRefs? Controls;
            public bool WasManagedVisible;
            public ushort ControllerId;
            public bool CurrentAutoReturn = true;
            public string LastTipSig = string.Empty;
        }

        private static readonly ConditionalWeakTable<Deconstructor, OverlayState> States = new();
        private static readonly HashSet<ushort> ActiveDeconIds = new();
        private static bool isSubscribed;

        public static void Reset()
        {
            if (isSubscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
                isSubscribed = false;
            }
            ActiveDeconIds.Clear();
        }

        public static void OnSelectPostfix(Deconstructor __instance, Character character)
        {
            if (character != Character.Controlled) { return; }
            if (__instance?.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateUi(__instance);
        }

        public static void OnUpdateHudPostfix(Deconstructor __instance, Character character, float deltaTime, Camera cam)
        {
            if (character != Character.Controlled) { return; }
            if (__instance?.Item == null || __instance.Item.Removed) { return; }
            EnsureOrUpdateUi(__instance);
        }

        private static bool ResolveGridController(Deconstructor decon, out ushort controllerId, out bool isOnline)
        {
            controllerId = 0;
            isOnline = false;
            var item = decon?.Item;
            if (item == null || item.Removed || !XeLinkerComponent.IsVanillaDeconstructor(item))
            {
                return false;
            }
            return XeVanillaMachineUiHelper.TryResolveManagedMachineGrid(item, out _, out controllerId, out isOnline);
        }

        private static void EnsureSubscribed()
        {
            if (isSubscribed) { return; }
            XeCommandBus.OnCommandFeedback -= OnCommandFeedback;
            XeCommandBus.OnCommandFeedback += OnCommandFeedback;
            isSubscribed = true;
        }

        private static void EnsureOrUpdateUi(Deconstructor decon)
        {
            var guiFrame = decon.GuiFrame;
            if (guiFrame == null) { return; }

            bool managed = ResolveGridController(decon, out ushort controllerId, out bool isOnline);
            var state = States.GetOrCreateValue(decon);
            state.ControllerId = controllerId;

            if (!managed)
            {
                if (state.Controls != null)
                {
                    state.Controls.Root.Visible = false;
                    state.Controls.Root.IgnoreLayoutGroups = true;
                }
                if (state.WasManagedVisible)
                {
                    state.WasManagedVisible = false;
                    XeVanillaMachineUiHelper.RestoreTitleRowPadding(state.BoundTitleBlock, state.SavedTitlePadding, state.SavedTitleAutoScaleH);
                    state.SavedTitlePadding = null;
                }
                return;
            }

            EnsureSubscribed();
            ActiveDeconIds.Add(decon.Item.ID);

            var titleBlock = XeVanillaMachineUiHelper.FindWindowTitleBlock(guiFrame);
            bool anchoredToTitle = titleBlock != null;
            int hostH = titleBlock != null ? titleBlock.Rect.Height : 0;
            int rightInsetPx = titleBlock != null ? (int)MathF.Round(titleBlock.Rect.Width * 0.025f) : GUI.IntScale(12f);
            bool needsRebuildForMetrics = state.Controls != null &&
                anchoredToTitle &&
                state.LastTitleHeight == 0 &&
                hostH > 0;

            if (state.Controls == null ||
                needsRebuildForMetrics ||
                !ReferenceEquals(state.BoundFrame, guiFrame) ||
                !ReferenceEquals(state.BoundTitleBlock, titleBlock) ||
                state.Controls.Root.Parent == null)
            {
                if (state.Controls != null)
                {
                    state.Controls.Root.Parent?.RemoveChild(state.Controls.Root);
                    state.Controls = null;
                }
                if (state.BoundTitleBlock != null && !ReferenceEquals(state.BoundTitleBlock, titleBlock))
                {
                    XeVanillaMachineUiHelper.RestoreTitleRowPadding(state.BoundTitleBlock, state.SavedTitlePadding, state.SavedTitleAutoScaleH);
                    state.SavedTitlePadding = null;
                }

                state.BoundFrame = guiFrame;
                state.BoundTitleBlock = titleBlock;
                state.SavedTitlePadding = null;
                var hostParent = titleBlock != null ? titleBlock.RectTransform : guiFrame.RectTransform;
                state.Controls = BuildOutputControls(
                    hostParent,
                    onToggleAutoReturn: () =>
                    {
                        if (state.ControllerId == 0) { return; }
                        if (!XeReadView.Current.TryGetControllerConfig(state.ControllerId, out var cfg))
                        {
                            cfg = new XeControllerConfig();
                        }
                        cfg.AutoReturnDeconOutput = !state.CurrentAutoReturn;
                        XeCommandBus.RequestUpdateControllerConfig(state.ControllerId, cfg, Character.Controlled, sourceTerminalId: decon.Item.ID);
                    },
                    onReturnNow: () =>
                    {
                        XeCommandBus.RequestDeconReturnOutput(decon.Item.ID, Character.Controlled);
                    },
                    hostHeightPx: hostH,
                    rightInsetPx: rightInsetPx,
                    anchoredToTitleRow: anchoredToTitle);
                state.LastTitleWidth = titleBlock?.Rect.Width ?? 0;
                state.LastTitleHeight = hostH;
                state.WasManagedVisible = true;
                XeVanillaMachineUiHelper.ApplyTitleRowPadding(
                    titleBlock,
                    state.Controls.Root.RectTransform.NonScaledSize.X,
                    rightInsetPx,
                    ref state.SavedTitlePadding,
                    ref state.SavedTitleAutoScaleH);
            }
            else if (!state.WasManagedVisible)
            {
                state.Controls.Root.Visible = true;
                state.Controls.Root.IgnoreLayoutGroups = true;
                state.WasManagedVisible = true;
                state.LastTitleWidth = titleBlock?.Rect.Width ?? 0;
                state.LastTitleHeight = hostH;
                XeVanillaMachineUiHelper.ApplyTitleRowPadding(
                    titleBlock,
                    state.Controls.Root.RectTransform.NonScaledSize.X,
                    rightInsetPx,
                    ref state.SavedTitlePadding,
                    ref state.SavedTitleAutoScaleH);
            }
            else if (titleBlock != null && titleBlock.Rect.Width > 0 && titleBlock.Rect.Width != state.LastTitleWidth)
            {
                state.LastTitleWidth = titleBlock.Rect.Width;
                state.LastTitleHeight = hostH;
                state.Controls.Root.RectTransform.AbsoluteOffset = new Point(rightInsetPx, 0);
                XeVanillaMachineUiHelper.ApplyTitleRowPadding(
                    titleBlock,
                    state.Controls.Root.RectTransform.NonScaledSize.X,
                    rightInsetPx,
                    ref state.SavedTitlePadding,
                    ref state.SavedTitleAutoScaleH);
            }

            var controls = state.Controls;
            controls.Root.Visible = true;
            controls.Root.RectTransform.SetAsLastChild();

            bool autoReturn = true;
            if (state.ControllerId != 0 && XeReadView.Current.TryGetControllerConfig(state.ControllerId, out var curCfg))
            {
                autoReturn = curCfg.AutoReturnDeconOutput;
            }
            state.CurrentAutoReturn = autoReturn;

            controls.XeIcon.Color = isOnline ? XeUiPalette.StatusGreen : XeUiPalette.StatusRed;
            XeUiKit.ApplyAccentToggleStyle(controls.AutoReturnBtn, active: autoReturn);
            controls.AutoReturnIcon.Color = autoReturn ? XeUiPalette.TextMintBright : XeUiPalette.TextDim;

            bool hasOutput = decon.OutputContainer?.Inventory != null && !decon.OutputContainer.Inventory.IsEmpty();
            bool canReturn = isOnline && hasOutput;
            XeVanillaMachineUiHelper.ApplyIconButtonState(controls.ReturnNowBtn, controls.ReturnNowIcon, canReturn, primary: true);

            string tipSig = $"{isOnline}|{autoReturn}|{canReturn}";
            if (!string.Equals(state.LastTipSig, tipSig, StringComparison.Ordinal))
            {
                state.LastTipSig = tipSig;
                string statusHex = isOnline ? "#6ee8a5" : "#ff7a5c";
                string statusText = isOnline
                    ? TextManager.Get("xe.status.online").Fallback("Online").Value
                    : TextManager.Get("xe.ui.fab.status.offline").Fallback("Offline").Value;
                string autoTitle = TextManager.Get("xe.ui.decon.autoreturn").Fallback("Auto-Return XE").Value;
                string autoState = TextManager.Get(autoReturn ? "xe.state.on" : "xe.state.off").Fallback(autoReturn ? "On" : "Off").Value;
                string autoHex = autoReturn ? "#6ee8a5" : "#8ba3ad";
                string autoDesc = TextManager.Get("xe.ui.decon.autoreturn.tip").Fallback("Automatically return manual deconstructor outputs to the online XE network").Value;
                string retTitle = TextManager.Get("xe.ui.decon.return").Fallback("Return XE").Value;
                string retDesc = TextManager.Get("xe.ui.decon.return.tip").Fallback("Immediately return all safe items in output slots to the online XE network").Value;

                controls.XeIcon.ToolTip = RichString.Rich(
                    $"{XeUiPalette.FormatTitle("XE")}{XeUiPalette.MetricSep}‖color:{statusHex}‖{statusText}‖color:end‖\n" +
                    XeUiPalette.FormatMetric(autoTitle, autoState, autoHex));
                controls.AutoReturnBtn.ToolTip = RichString.Rich(
                    $"{XeUiPalette.FormatTitle(autoTitle)}{XeUiPalette.MetricSep}‖color:{autoHex}‖{autoState}‖color:end‖\n" +
                    $"‖color:#c8d6dc‖{autoDesc}‖color:end‖");
                controls.ReturnNowBtn.ToolTip = RichString.Rich(
                    $"{XeUiPalette.FormatTitle(retTitle)}\n" +
                    $"‖color:#c8d6dc‖{retDesc}‖color:end‖");
            }
        }

        /// <summary>
        /// Pure reusable builder for the compact icon-only Deconstructor top-right title strip.
        /// Anchored inside the window's dedicated title row so output slots and "Output ────" stay untouched.
        /// Called by both live Deconstructor injection and offline preview harnesses.
        /// </summary>
        public static OutputControlRefs BuildOutputControls(
            RectTransform hostParent,
            Action onToggleAutoReturn,
            Action onReturnNow,
            int hostHeightPx = 0,
            int rightInsetPx = 0,
            bool anchoredToTitleRow = true)
        {
            XeVanillaMachineUiHelper.ComputeTitleStripMetrics(
                hostHeightPx,
                GUI.Scale,
                buttonCount: 2,
                out int btnSz,
                out int iconSz,
                out int gap,
                out int totalW);

            var strip = new GUILayoutGroup(
                new RectTransform(
                    new Point(totalW, btnSz),
                    hostParent,
                    anchoredToTitleRow ? Anchor.CenterRight : Anchor.TopRight,
                    isFixedSize: true)
                {
                    AbsoluteOffset = anchoredToTitleRow
                        ? new Point(rightInsetPx, 0)
                        : new Point(Math.Max(rightInsetPx, GUI.IntScale(12f)), GUI.IntScale(26f))
                },
                isHorizontal: true,
                Anchor.CenterLeft)
            {
                Stretch = false,
                AbsoluteSpacing = gap,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };

            var xeIcon = new GUIImage(
                new RectTransform(new Point(iconSz, iconSz), strip.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                XeRuleIconHelper.GetXeHeaderIconSprite(),
                scaleToFit: true)
            {
                Color = XeUiPalette.StatusGreen,
                CanBeFocused = true,
                ClampMouseRectToParent = false,
                ToolTip = TextManager.Get("xe.ui.decon.autoreturn").Fallback("Auto-Return XE")
            };

            var autoBtn = XeUiKit.SquareIconButton(
                strip.RectTransform,
                btnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ModeAutoRules),
                TextManager.Get("xe.ui.decon.autoreturn.tip").Fallback("Automatically return manual deconstructor outputs to the online XE network"),
                onToggleAutoReturn,
                out var autoIcon,
                normalTint: XeUiPalette.TextMintBright,
                iconScale: 0.78f);
            autoBtn.ClampMouseRectToParent = false;
            XeUiKit.ApplyAccentToggleStyle(autoBtn, active: true);

            var returnBtn = XeUiKit.SquareIconButton(
                strip.RectTransform,
                btnSz,
                XeRuleIconHelper.GetUiIconSprite(XeUiIcon.QuickDeposit),
                TextManager.Get("xe.ui.decon.return.tip").Fallback("Immediately return all safe items in output slots to the online XE network"),
                onReturnNow,
                out var returnIcon,
                normalTint: XeUiPalette.TextIceBright,
                iconScale: 0.78f);
            returnBtn.ClampMouseRectToParent = false;
            XeUiKit.ApplyPrimaryButtonStyle(returnBtn);

            return new OutputControlRefs
            {
                Root = strip,
                XeIcon = xeIcon,
                AutoReturnBtn = autoBtn,
                AutoReturnIcon = autoIcon,
                ReturnNowBtn = returnBtn,
                ReturnNowIcon = returnIcon
            };
        }

        private static void OnCommandFeedback(ushort entityId, XeCommandResult result)
        {
            if (entityId == 0 || !ActiveDeconIds.Contains(entityId)) { return; }
            if (Entity.FindEntityByID(entityId) is not Item item || item.Removed || !XeLinkerComponent.TryGetVanillaDeconstructor(item, out _)) { return; }
            string msg = TerminalViewModel.FormatFeedback(result);
            if (!string.IsNullOrEmpty(msg))
            {
                XeToastOverlay.Show(msg, result.Success ? XeToastTone.Ok : XeToastTone.Error);
            }
        }
    }
}
#endif
