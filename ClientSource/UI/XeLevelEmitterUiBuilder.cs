#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Builds and synchronizes the Barotrauma configuration GUI for XeLevelEmitterComponent.
    /// </summary>
    public sealed class XeLevelEmitterUiBuilder
    {
        private readonly ushort emitterId;
        private XeLevelEmitterConfig workingConfig = new XeLevelEmitterConfig();

        private GUITextBox? targetItemBox;
        private GUITextBlock? thresholdLabel;
        private GUIButton? modeBelowBtn;
        private GUIButton? modeAboveBtn;
        private GUIButton? modeExactBtn;
        private GUITickBox? usableOnlyTick;
        private GUITickBox? statusLamp;
        private GUITextBlock? feedbackLabel;

        private int lastSeenCacheVersion = -1;
        private bool isEditingTarget;
        private double feedbackExpiresAt;

        public XeLevelEmitterUiBuilder(ushort emitterId)
        {
            this.emitterId = emitterId;
        }

        public void Build(GUIFrame rootFrame)
        {
            XeUiChromeHelper.ClearContentPreservingDragHandle(rootFrame);

            var outer = XeUiChromeHelper.CreateVanillaPaddedBody(rootFrame, 0.03f);

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.11f), outer.RectTransform), TextManager.Get("xe.emitter.title").Fallback("XE Level Emitter"), null, GUIStyle.SubHeadingFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var targetRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.13f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), targetRow.RectTransform), TextManager.Get("xe.emitter.target").Fallback("Target ID"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            targetItemBox = new GUITextBox(new RectTransform(new Vector2(0.68f, 1f), targetRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            targetItemBox.OnTextChanged += (_, text) =>
            {
                isEditingTarget = true;
                workingConfig.TargetItemId = text ?? string.Empty;
                return true;
            };
            targetItemBox.OnEnterPressed += (_, text) =>
            {
                workingConfig.TargetItemId = (text ?? string.Empty).Trim();
                isEditingTarget = false;
                SendConfigUpdate();
                return true;
            };

            var thresholdRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.13f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.30f, 1f), thresholdRow.RectTransform), TextManager.Get("xe.emitter.threshold").Fallback("Threshold"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeDeltaBtn(thresholdRow, 0.13f, "-10", -10);
            MakeDeltaBtn(thresholdRow, 0.12f, "-1", -1);
            thresholdLabel = new GUITextBlock(new RectTransform(new Vector2(0.20f, 1f), thresholdRow.RectTransform), "4", GUIStyle.TextColorBright, GUIStyle.Font, Alignment.Center)
            {
                CanBeFocused = false
            };
            MakeDeltaBtn(thresholdRow, 0.12f, "+1", 1);
            MakeDeltaBtn(thresholdRow, 0.13f, "+10", 10);

            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            modeBelowBtn = MakeModeBtn(modeRow, 0.34f, XeEmitterOutputMode.BelowThreshold, "xe.emitter.mode.below", "< Threshold (1/0)");
            modeAboveBtn = MakeModeBtn(modeRow, 0.34f, XeEmitterOutputMode.AboveOrEqual, "xe.emitter.mode.above", ">= Threshold (1/0)");
            modeExactBtn = MakeModeBtn(modeRow, 0.32f, XeEmitterOutputMode.ExactCount, "xe.emitter.mode.exact", "Exact Count");

            var optRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            usableOnlyTick = new GUITickBox(new RectTransform(new Vector2(0.55f, 1f), optRow.RectTransform), TextManager.Get("xe.emitter.usableonly").Fallback("Usable Only"), GUIStyle.SmallFont)
            {
                OnSelected = box =>
                {
                    workingConfig.OnlyCountUsable = box.Selected;
                    SendConfigUpdate();
                    RefreshControls(updateTargetBox: false);
                    return true;
                }
            };
            usableOnlyTick.TextBlock.AutoScaleHorizontal = true;

            var applyBtn = new GUIButton(new RectTransform(new Vector2(0.45f, 1f), optRow.RectTransform), TextManager.Get("xe.bus.apply").Fallback("Apply"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (targetItemBox != null)
                    {
                        workingConfig.TargetItemId = (targetItemBox.Text ?? string.Empty).Trim();
                    }
                    isEditingTarget = false;
                    SendConfigUpdate();
                    return true;
                }
            };
            applyBtn.TextBlock.AutoScaleHorizontal = true;

            statusLamp = new GUITickBox(new RectTransform(new Vector2(1f, 0.14f), outer.RectTransform), string.Empty, GUIStyle.SmallFont, "IndicatorLightGreen")
            {
                CanBeFocused = false,
                Selected = false
            };
            statusLamp.TextBlock.AutoScaleHorizontal = true;

            feedbackLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.11f), outer.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            LoadInitialState();
            RefreshControls(updateTargetBox: true);
        }

        private void MakeDeltaBtn(GUILayoutGroup row, float width, string label, int delta)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(width, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    workingConfig.Threshold = Math.Clamp(workingConfig.Threshold + delta, 0, 9999);
                    SendConfigUpdate();
                    RefreshControls(updateTargetBox: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
        }

        private GUIButton MakeModeBtn(GUILayoutGroup row, float width, XeEmitterOutputMode mode, string key, string fallback)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(width, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    workingConfig.OutputMode = mode;
                    SendConfigUpdate();
                    RefreshControls(updateTargetBox: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        public void SyncFromState()
        {
            if (feedbackLabel != null && feedbackExpiresAt > 0 && Timing.TotalTime >= feedbackExpiresAt)
            {
                feedbackLabel.Text = string.Empty;
                feedbackExpiresAt = 0;
            }

            if (Authority.IsServerAuthority)
            {
                if (Entity.FindEntityByID(emitterId) is Item item &&
                    !item.Removed &&
                    item.GetComponent<XeLevelEmitterComponent>() is { } comp)
                {
                    var cfg = comp.GetConfig();
                    if (!isEditingTarget && !ConfigsEqual(workingConfig, cfg))
                    {
                        workingConfig = cfg;
                        RefreshControls(updateTargetBox: true);
                    }
                    UpdateStatusLabel(comp.LastObservedCount, comp.LastEmittedSignal);
                }
            }
            else if (ClientMessenger.TryGetCachedLevelEmitterConfig(emitterId, out var cached) && cached.Version != lastSeenCacheVersion)
            {
                lastSeenCacheVersion = cached.Version;
                if (!isEditingTarget)
                {
                    workingConfig = cached.Config.Clone();
                }
                RefreshControls(updateTargetBox: !isEditingTarget);
            }
        }

        public void SetFeedback(XeCommandResult result)
        {
            if (feedbackLabel == null) { return; }
            feedbackLabel.Text = TerminalViewModel.FormatFeedback(result);
            feedbackLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
            feedbackExpiresAt = Timing.TotalTime + 4.0;
        }

        private void LoadInitialState()
        {
            if (Entity.FindEntityByID(emitterId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeLevelEmitterComponent>() is { } comp)
            {
                workingConfig = comp.GetConfig();
                UpdateStatusLabel(comp.LastObservedCount, comp.LastEmittedSignal);
            }
            else if (!Authority.IsServerAuthority && ClientMessenger.TryGetCachedLevelEmitterConfig(emitterId, out var cached))
            {
                lastSeenCacheVersion = cached.Version;
                workingConfig = cached.Config.Clone();
            }
        }

        private void SendConfigUpdate()
        {
            XeCommandBus.RequestUpdateLevelEmitterConfig(emitterId, workingConfig.Clone(), Character.Controlled);
        }

        private void RefreshControls(bool updateTargetBox)
        {
            if (thresholdLabel != null) thresholdLabel.Text = workingConfig.Threshold.ToString();
            if (modeBelowBtn != null) modeBelowBtn.Selected = workingConfig.OutputMode == XeEmitterOutputMode.BelowThreshold;
            if (modeAboveBtn != null) modeAboveBtn.Selected = workingConfig.OutputMode == XeEmitterOutputMode.AboveOrEqual;
            if (modeExactBtn != null) modeExactBtn.Selected = workingConfig.OutputMode == XeEmitterOutputMode.ExactCount;
            if (usableOnlyTick != null)
            {
                usableOnlyTick.SetSelected(workingConfig.OnlyCountUsable, callOnSelected: false);
            }
            if (updateTargetBox && targetItemBox != null && targetItemBox.Text != (workingConfig.TargetItemId ?? string.Empty))
            {
                targetItemBox.Text = workingConfig.TargetItemId ?? string.Empty;
            }
        }

        private void UpdateStatusLabel(int count, string signal)
        {
            if (statusLamp == null) { return; }
            bool active = !string.IsNullOrEmpty(signal) && signal != "0";
            XeUiChromeHelper.ApplyLampStyle(statusLamp, "IndicatorLightGreen", active);
            statusLamp.Text = TextManager.GetWithVariables("xe.emitter.status", ("%1", count.ToString()), ("%2", signal ?? "0"))
                .Fallback($"Stock: {count} · Out: {signal}").Value;
            statusLamp.TextBlock.OverrideTextColor(active ? GUIStyle.Green : GUIStyle.TextColorNormal);
        }

        private static bool ConfigsEqual(XeLevelEmitterConfig a, XeLevelEmitterConfig b)
        {
            return a.Threshold == b.Threshold &&
                   a.OutputMode == b.OutputMode &&
                   a.OnlyCountUsable == b.OnlyCountUsable &&
                   string.Equals(a.TargetItemId ?? string.Empty, b.TargetItemId ?? string.Empty, StringComparison.Ordinal);
        }
    }
}
#endif
