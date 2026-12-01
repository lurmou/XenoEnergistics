#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using XenoEnergistics.UI.Chrome;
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
        private XeChipButton? modeBelowBtn;
        private XeChipButton? modeAboveBtn;
        private XeChipButton? modeExactBtn;
        private XeToggleWidget? usableOnlyToggle;
        private XeBadgeWidget? stockBadge;
        private XeBadgeWidget? signalBadge;
        private XeInlineAlertWidget? feedbackAlert;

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

            var outer = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.875f), rootFrame.RectTransform, Anchor.BottomCenter) { RelativeOffset = new Vector2(0f, 0.025f) }, isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };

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
            usableOnlyToggle = new XeToggleWidget(new RectTransform(new Vector2(0.55f, 1f), optRow.RectTransform), TextManager.Get("xe.emitter.usableonly").Fallback("Usable Only").Value, workingConfig.OnlyCountUsable, nextVal =>
            {
                workingConfig.OnlyCountUsable = nextVal;
                SendConfigUpdate();
                RefreshControls(updateTargetBox: false);
            });

            var applyBtn = new XeChipButton(new RectTransform(new Vector2(0.45f, 1f), optRow.RectTransform), TextManager.Get("xe.bus.apply").Fallback("Apply").Value, XeIconId.Check, () =>
            {
                if (targetItemBox != null)
                {
                    workingConfig.TargetItemId = (targetItemBox.Text ?? string.Empty).Trim();
                }
                isEditingTarget = false;
                SendConfigUpdate();
                return true;
            })
            {
                BaseTone = XeBadgeTone.Active
            };

            var statusRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            stockBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.50f, 0.90f), statusRow.RectTransform, Anchor.Center), XeBadgeTone.Active, XeIconId.Box, string.Empty, pill: true);
            signalBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.50f, 0.90f), statusRow.RectTransform, Anchor.Center), XeBadgeTone.Neutral, XeIconId.Bolt, string.Empty, pill: true);

            feedbackAlert = new XeInlineAlertWidget(new RectTransform(new Vector2(1f, 0.11f), outer.RectTransform), XeBadgeTone.Neutral, XeIconId.Info, string.Empty);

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

        private XeChipButton MakeModeBtn(GUILayoutGroup row, float width, XeEmitterOutputMode mode, string key, string fallback)
        {
            return new XeChipButton(new RectTransform(new Vector2(width, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback).Value, XeIconId.None, () =>
            {
                workingConfig.OutputMode = mode;
                SendConfigUpdate();
                RefreshControls(updateTargetBox: false);
                return true;
            })
            {
                SelectedTone = XeBadgeTone.Active
            };
        }

        public void SyncFromState()
        {
            if (feedbackAlert != null && feedbackExpiresAt > 0 && Timing.TotalTime >= feedbackExpiresAt)
            {
                feedbackAlert.Text = string.Empty;
                feedbackAlert.Tone = XeBadgeTone.Neutral;
                feedbackAlert.Icon = XeIconId.Info;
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
            if (feedbackAlert == null) { return; }
            feedbackAlert.Text = TerminalViewModel.FormatFeedback(result);
            feedbackAlert.Tone = result.Success ? XeBadgeTone.Ready : XeBadgeTone.Error;
            feedbackAlert.Icon = result.Success ? XeIconId.Check : XeIconId.Warn;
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
            if (usableOnlyToggle != null)
            {
                usableOnlyToggle.IsOn = workingConfig.OnlyCountUsable;
            }
            if (updateTargetBox && targetItemBox != null && targetItemBox.Text != (workingConfig.TargetItemId ?? string.Empty))
            {
                targetItemBox.Text = workingConfig.TargetItemId ?? string.Empty;
            }
        }

        private void UpdateStatusLabel(int count, string signal)
        {
            if (stockBadge != null)
            {
                stockBadge.Text = TextManager.GetWithVariable("xe.emitter.stock", "%1", count.ToString())
                    .Fallback($"Stock {count}").Value;
            }
            if (signalBadge != null)
            {
                string sigVal = string.IsNullOrEmpty(signal) ? "0" : signal;
                bool activeSig = sigVal != "0";
                signalBadge.Tone = activeSig ? XeBadgeTone.Ready : XeBadgeTone.Neutral;
                signalBadge.Icon = activeSig ? XeIconId.Bolt : XeIconId.Pause;
                signalBadge.Text = TextManager.GetWithVariable("xe.emitter.signal", "%1", sigVal)
                    .Fallback($"Out {sigVal}").Value;
            }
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
