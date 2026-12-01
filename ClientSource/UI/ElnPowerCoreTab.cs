#if CLIENT
using System;
using System.Collections.Generic;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Core;
using ELN.Power;
using ELN.Protocol;
using ELN.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ELN.UI
{
    /// <summary>
    /// Dedicated terminal tab ("Power &amp; Core") combining:
    /// - Energy Matrix gauge &amp; native 90s 3-curve GTO oscilloscope trend graph (Charge%, Reactor kW, Wireless Load kW)
    /// - Power Hub controls (ELN Only / Peak Shave / Full Backup, Reserve%, Charge Rate Limit%)
    /// - Core Controller controls (RestartDelaySeconds 0-30s, UPS battery readout, Admin/Craft ID tag gates)
    /// - Full-height filterable Wireless Ship Power Grid device manager &amp; Power Profiles
    /// </summary>
    public sealed class ElnPowerCoreTab
    {
        private readonly ushort terminalId;
        private readonly List<ElnPowerTrendSample> trendBuffer = new(ElnPowerTrendHistory.MaxSamples);
        private readonly List<(GUIButton Button, ushort EntityId)> locateButtons = new();

        private ElnNetGridDirectorySync? currentDirectory;
        private bool directoryRequested;
        private double nextLiveRefreshTime;
        private int tierFilter = -1; // -1=All, 0=Critical, 1=Standard, 2=Low
        private bool isEditingTags;
        private ushort loadedCtrlId;
        private float workingRestartDelay = 5f;
        private string workingAdminTags = string.Empty;
        private string workingCraftTags = string.Empty;
        private string lastDeviceListSignature = string.Empty;

        // Summary & Hub UI
        private GUITextBlock? matrixSummaryLabel;
        private GUIButton? locateHubBtn;
        private GUITextBlock? hubTitleLabel;
        private GUIButton? hubModeElnBtn;
        private GUIButton? hubModePeakBtn;
        private GUIButton? hubModeFullBtn;
        private GUITextBlock? hubReserveValueLabel;
        private GUITextBlock? hubChargeCapValueLabel;

        // Controller UI
        private GUITextBlock? ctrlTitleLabel;
        private GUITextBlock? ctrlUpsLabel;
        private GUIButton? locateCtrlBtn;
        private GUITextBlock? ctrlDelayValueLabel;
        private GUITextBox? adminTagsBox;
        private GUITextBox? craftTagsBox;

        // Wireless Power Grid UI
        private GUITextBlock? wirelessSummaryLabel;
        private GUITextBlock? wirelessEmaLabel;
        private GUIButton? profNormalBtn;
        private GUIButton? profSilentBtn;
        private GUIButton? profCombatBtn;
        private GUIButton? profEcoBtn;
        private GUIButton? filterAllBtn;
        private GUIButton? filterCritBtn;
        private GUIButton? filterStdBtn;
        private GUIButton? filterLowBtn;
        private GUIListBox? deviceListBox;
        private GUITextBlock? emptyDeviceLabel;

        public ElnPowerCoreTab(ushort terminalId)
        {
            this.terminalId = terminalId;
        }

        public void Build(GUIFrame root)
        {
            root.ClearChildren();
            locateButtons.Clear();
            lastDeviceListSignature = string.Empty;
            nextLiveRefreshTime = 0;

            var split = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            BuildLeftColumn(split);
            BuildRightColumn(split);
        }

        public void OnTabActivated()
        {
            directoryRequested = true;
            nextLiveRefreshTime = 0;
            lastDeviceListSignature = string.Empty;
            ElnCommandBus.RequestGridDirectory(terminalId);
            RefreshLive(forceSyncControls: true);
        }

        public void ApplyDirectory(ElnNetGridDirectorySync sync)
        {
            if (sync.TerminalId != terminalId) { return; }
            currentDirectory = sync;
            RefreshLive(forceSyncControls: !isEditingTags);
        }

        public void RefreshIfNeeded()
        {
            if (PlayerInput.SecondaryMouseButtonClicked())
            {
                Vector2 mousePos = PlayerInput.MousePosition;
                for (int i = 0; i < locateButtons.Count; i++)
                {
                    var (btn, targetId) = locateButtons[i];
                    if (btn != null && btn.Visible && btn.Rect.Width > 0 && btn.Rect.Contains(mousePos))
                    {
                        OpenOrLocateDevice(targetId);
                        break;
                    }
                }
            }

            if (!directoryRequested)
            {
                OnTabActivated();
                return;
            }

            double now = Timing.TotalTime;
            if (now >= nextLiveRefreshTime)
            {
                nextLiveRefreshTime = now + 0.35;
                if (Authority.IsServerAuthority)
                {
                    currentDirectory = ElnCommandBus.BuildGridDirectory(terminalId);
                }
                RefreshLive(forceSyncControls: !isEditingTags);
            }
        }

        private void BuildLeftColumn(GUILayoutGroup split)
        {
            var leftFrame = new GUIFrame(new RectTransform(new Vector2(0.55f, 1f), split.RectTransform), "InnerFrameDark");
            var leftCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.96f), leftFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            // 1) Energy Matrix Card (0.13)
            var matrixFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.13f), leftCol.RectTransform), "InnerFrameDark");
            var matrixCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), matrixFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var matrixHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), matrixCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), matrixHdr.RectTransform), TextManager.Get("eln.power.matrix").Fallback("ELN Energy Matrix"), Color.LightGreen, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            matrixSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.58f, 1f), matrixHdr.RectTransform), string.Empty, GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            locateHubBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), matrixHdr.RectTransform), TextManager.Get("eln.ui.locate").Fallback("Locate"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    var hub = FindSubmarinePowerHub();
                    if (hub?.Item != null && !hub.Item.Removed)
                    {
                        LocateEntity(hub.Item.ID);
                        return true;
                    }
                    return false;
                }
            };
            locateHubBtn.TextBlock.AutoScaleHorizontal = true;

            new GUICustomComponent(new RectTransform(new Vector2(1f, 0.44f), matrixCol.RectTransform), DrawMatrixProgressBar, null)
            {
                CanBeFocused = false
            };

            // 2) Native 90s 3-Curve GTO Trend Chart (0.37)
            var trendFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.37f), leftCol.RectTransform), "InnerFrameDark");
            var trendCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), trendFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            var trendTop = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), trendCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.42f, 1f), trendTop.RectTransform), TextManager.Get("eln.power.trend.title").Fallback("90s Power & Energy Trend"), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new GUITextBlock(new RectTransform(new Vector2(0.58f, 1f), trendTop.RectTransform), TextManager.Get("eln.power.trend.legend").Fallback("Green:Charge%  Gold:Reactor kW  Cyan:Wireless kW  Amber:Reserve"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            new GUICustomComponent(new RectTransform(new Vector2(1f, 0.84f), trendCol.RectTransform), DrawTrendGraph, null)
            {
                CanBeFocused = false
            };

            // 3) Power Hub Tuning Card (0.22)
            var hubFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.22f), leftCol.RectTransform), "InnerFrameDark");
            var hubCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), hubFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.06f
            };
            hubTitleLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.26f), hubCol.RectTransform), TextManager.Get("eln.power.nohub").Fallback("No ELN Power Hub installed"), Color.LightGreen, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.34f), hubCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            hubModeElnBtn = MakeHubModeBtn(modeRow, ElnPowerHubMode.ElnOnly, "eln.powerhub.mode.elnonly", "ELN Only");
            hubModePeakBtn = MakeHubModeBtn(modeRow, ElnPowerHubMode.PeakShave, "eln.powerhub.mode.peakshave", "Peak Shave");
            hubModeFullBtn = MakeHubModeBtn(modeRow, ElnPowerHubMode.FullEmergency, "eln.powerhub.mode.fullemergency", "Full Backup");

            var tuningRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.34f), hubCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), tuningRow.RectTransform), TextManager.Get("eln.powerhub.reserve").Fallback("Reserve"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeHubTuningBtn(tuningRow, isReserve: true, -0.05f, "-5%");
            hubReserveValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.12f, 1f), tuningRow.RectTransform), "15%", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeHubTuningBtn(tuningRow, isReserve: true, 0.05f, "+5%");

            new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), tuningRow.RectTransform), TextManager.Get("eln.powerhub.chargecap").Fallback("Chg Cap"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeHubTuningBtn(tuningRow, isReserve: false, -0.10f, "-10%");
            hubChargeCapValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), tuningRow.RectTransform), "100%", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeHubTuningBtn(tuningRow, isReserve: false, 0.10f, "+10%");

            // 4) Core Controller Card (0.28)
            var ctrlFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.28f), leftCol.RectTransform), "InnerFrameDark");
            var ctrlCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.90f), ctrlFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.05f
            };

            var ctrlHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.23f), ctrlCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            ctrlTitleLabel = new GUITextBlock(new RectTransform(new Vector2(0.48f, 1f), ctrlHdr.RectTransform), TextManager.Get("eln.power.nocontroller").Fallback("No Controller"), Color.LightGoldenrodYellow, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            ctrlUpsLabel = new GUITextBlock(new RectTransform(new Vector2(0.34f, 1f), ctrlHdr.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            locateCtrlBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), ctrlHdr.RectTransform), TextManager.Get("eln.ui.locate").Fallback("Locate"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item != null && !ctrl.Item.Removed)
                    {
                        LocateEntity(ctrl.Item.ID);
                        return true;
                    }
                    return false;
                }
            };
            locateCtrlBtn.TextBlock.AutoScaleHorizontal = true;

            var delayRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.25f), ctrlCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.34f, 1f), delayRow.RectTransform), TextManager.Get("eln.ui.controller.restartdelay").Fallback("Heavy Restart Delay"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeDelayStepBtn(delayRow, -5f, "-5s");
            MakeDelayStepBtn(delayRow, -1f, "-1s");
            ctrlDelayValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), delayRow.RectTransform), "5s", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeDelayStepBtn(delayRow, 1f, "+1s");
            MakeDelayStepBtn(delayRow, 5f, "+5s");

            var adminRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.22f), ctrlCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), adminRow.RectTransform), TextManager.Get("eln.ui.controller.admintags").Fallback("Admin ID Tags"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            adminTagsBox = new GUITextBox(new RectTransform(new Vector2(0.72f, 1f), adminRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            adminTagsBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                workingAdminTags = text ?? string.Empty;
                return true;
            };
            adminTagsBox.OnEnterPressed += (_, text) =>
            {
                isEditingTags = false;
                workingAdminTags = text ?? string.Empty;
                SendControllerConfigUpdate();
                return true;
            };

            var craftRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.22f), ctrlCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), craftRow.RectTransform), TextManager.Get("eln.ui.controller.crafttags").Fallback("Craft ID Tags"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            craftTagsBox = new GUITextBox(new RectTransform(new Vector2(0.54f, 1f), craftRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            craftTagsBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                workingCraftTags = text ?? string.Empty;
                return true;
            };
            craftTagsBox.OnEnterPressed += (_, text) =>
            {
                isEditingTags = false;
                workingCraftTags = text ?? string.Empty;
                SendControllerConfigUpdate();
                return true;
            };
            var applyCtrlBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), craftRow.RectTransform), TextManager.Get("eln.bus.apply").Fallback("Apply"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (adminTagsBox != null) { workingAdminTags = adminTagsBox.Text ?? string.Empty; }
                    if (craftTagsBox != null) { workingCraftTags = craftTagsBox.Text ?? string.Empty; }
                    isEditingTags = false;
                    SendControllerConfigUpdate();
                    return true;
                }
            };
            applyCtrlBtn.TextBlock.AutoScaleHorizontal = true;
        }

        private void BuildRightColumn(GUILayoutGroup split)
        {
            var rightFrame = new GUIFrame(new RectTransform(new Vector2(0.45f, 1f), split.RectTransform), "InnerFrameDark");
            var rightCol = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), rightFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            var topBox = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.28f), rightCol.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.04f
            };

            wirelessSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.18f), topBox.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            wirelessEmaLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.16f), topBox.RectTransform), string.Empty, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var profRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.21f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            profNormalBtn = MakeProfileBtn(profRow, ElnPowerGridProfile.Normal, "eln.wpower.profile.normal", "Normal");
            profSilentBtn = MakeProfileBtn(profRow, ElnPowerGridProfile.SilentRunning, "eln.wpower.profile.silent", "Silent");
            profCombatBtn = MakeProfileBtn(profRow, ElnPowerGridProfile.Combat, "eln.wpower.profile.combat", "Combat");
            profEcoBtn = MakeProfileBtn(profRow, ElnPowerGridProfile.EmergencyBattery, "eln.wpower.profile.eco", "Eco");

            var bulkRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.21f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var enrollAllBtn = new GUIButton(new RectTransform(new Vector2(0.56f, 1f), bulkRow.RectTransform), TextManager.Get("eln.wpower.enrollsub").Fallback("Enroll Whole Sub"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    ushort srcId = ResolveCommandSourceEntityId();
                    ElnCommandBus.RequestWirelessPowerAction(srcId, 0, ElnWirelessPowerAction.EnrollSubmarine, ElnPowerPriorityTier.Standard, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    return true;
                }
            };
            enrollAllBtn.TextBlock.AutoScaleHorizontal = true;

            var clearAllBtn = new GUIButton(new RectTransform(new Vector2(0.44f, 1f), bulkRow.RectTransform), TextManager.Get("eln.wpower.unenrollall").Fallback("Clear All"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    ushort srcId = ResolveCommandSourceEntityId();
                    ElnCommandBus.RequestWirelessPowerAction(srcId, 0, ElnWirelessPowerAction.UnenrollAll, ElnPowerPriorityTier.Standard, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    return true;
                }
            };
            clearAllBtn.TextBlock.AutoScaleHorizontal = true;

            var filterRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.20f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            filterAllBtn = MakeTierFilterBtn(filterRow, -1, "eln.power.filter.all", "All");
            filterCritBtn = MakeTierFilterBtn(filterRow, 0, "eln.wpower.tier.critical", "CRIT");
            filterStdBtn = MakeTierFilterBtn(filterRow, 1, "eln.wpower.tier.standard", "STD");
            filterLowBtn = MakeTierFilterBtn(filterRow, 2, "eln.wpower.tier.low", "LOW");

            var listHolder = new GUIFrame(new RectTransform(new Vector2(1f, 0.72f), rightCol.RectTransform), "InnerFrameDark");
            deviceListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.96f), listHolder.RectTransform, Anchor.Center), isHorizontal: false)
            {
                Spacing = 2
            };
            emptyDeviceLabel = new GUITextBlock(new RectTransform(new Vector2(0.9f, 0.4f), listHolder.RectTransform, Anchor.Center), TextManager.Get("eln.ui.bus.nolinks").Fallback("None"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
            {
                CanBeFocused = false,
                Visible = false
            };
        }

        private void RefreshLive(bool forceSyncControls)
        {
            int subId = GetTerminalSubmarineId();
            var poolSnap = ElnEnergyPoolService.GetSnapshot(subId);
            var wpSnap = ElnWirelessPowerGridService.GetSnapshot(subId);
            var hub = FindSubmarinePowerHub();
            var ctrl = FindPrimaryController();

            if (matrixSummaryLabel != null)
            {
                float pct = poolSnap.CapacityWMin > 0.01f ? poolSnap.ChargeRatio * 100f : 0f;
                float flowW = Math.Abs(poolSnap.EmaNetFlowWatts) > 0.5f ? poolSnap.EmaNetFlowWatts : poolSnap.NetFlowWatts;
                string eta = ElnEnergyPoolService.FormatEtaLabel(poolSnap.EtaSeconds);
                matrixSummaryLabel.Text = $"{poolSnap.StoredWMin:0}/{poolSnap.CapacityWMin:0} W*min ({pct:0}%) | {flowW / 1000f:+0.0;-0.0;0.0}kW {eta} | Cells:{poolSnap.MountedEnergyCellCount}";
                matrixSummaryLabel.TextColor = poolSnap.CapacityWMin <= 0.01f
                    ? GUIStyle.TextColorDim
                    : (flowW < -5f ? GUIStyle.Orange : Color.LightGreen);
            }

            if (hubTitleLabel != null)
            {
                if (hub?.Item != null && !hub.Item.Removed)
                {
                    hubTitleLabel.Text = $"{TextManager.Get("entityname.eln_power_hub").Fallback("Power Hub").Value} #{hub.Item.ID} ({GetRoomName(hub.Item.ID)})";
                    hubTitleLabel.TextColor = Color.LightGreen;
                }
                else
                {
                    hubTitleLabel.Text = TextManager.Get("eln.power.nohub").Fallback("No ELN Power Hub installed").Value;
                    hubTitleLabel.TextColor = GUIStyle.TextColorDim;
                }
            }

            var activeHubMode = hub != null ? hub.HubMode : poolSnap.Mode;
            if (hubModeElnBtn != null) { hubModeElnBtn.Selected = activeHubMode == ElnPowerHubMode.ElnOnly; }
            if (hubModePeakBtn != null) { hubModePeakBtn.Selected = activeHubMode == ElnPowerHubMode.PeakShave; }
            if (hubModeFullBtn != null) { hubModeFullBtn.Selected = activeHubMode == ElnPowerHubMode.FullEmergency; }

            float curRes = hub != null ? Math.Clamp(hub.ReserveRatio, 0f, 0.80f) : poolSnap.ReserveRatio;
            float curCap = hub != null ? Math.Clamp(hub.ChargeRateLimitRatio, 0.10f, 1.0f) : poolSnap.ChargeRateLimitRatio;
            if (hubReserveValueLabel != null) { hubReserveValueLabel.Text = $"{curRes * 100f:0}%"; }
            if (hubChargeCapValueLabel != null) { hubChargeCapValueLabel.Text = $"{curCap * 100f:0}%"; }

            RefreshControllerSection(ctrl, forceSyncControls);

            if (wirelessSummaryLabel != null)
            {
                string profName = wpSnap.ActiveProfile switch
                {
                    ElnPowerGridProfile.SilentRunning => TextManager.Get("eln.wpower.profile.silent").Fallback("Silent").Value,
                    ElnPowerGridProfile.Combat => TextManager.Get("eln.wpower.profile.combat").Fallback("Combat").Value,
                    ElnPowerGridProfile.EmergencyBattery => TextManager.Get("eln.wpower.profile.eco").Fallback("Eco").Value,
                    _ => TextManager.Get("eln.wpower.profile.normal").Fallback("Normal").Value
                };
                string shedTag = wpSnap.IsShedding
                    ? $" [{TextManager.Get("eln.wpower.shedding").Fallback("SHEDDING").Value}]"
                    : string.Empty;
                string summary = TextManager.GetWithVariables(
                    "eln.wpower.summary",
                    ("%1", wpSnap.EnrolledCount.ToString()),
                    ("%2", $"{wpSnap.TotalDemandWatts / 1000f:0.0}"),
                    ("%3", $"{wpSnap.Tier0Voltage:0.0}/{wpSnap.Tier1Voltage:0.0}/{wpSnap.Tier2Voltage:0.0}"))
                    .Fallback($"Wireless Grid: {wpSnap.EnrolledCount} dev | {wpSnap.TotalDemandWatts / 1000f:0.0}kW | V:{wpSnap.Tier0Voltage:0.0}/{wpSnap.Tier1Voltage:0.0}/{wpSnap.Tier2Voltage:0.0}").Value;
                wirelessSummaryLabel.Text = $"{summary} [{profName}]{shedTag}";
                wirelessSummaryLabel.TextColor = wpSnap.IsShedding ? GUIStyle.Orange : Color.LightCyan;
            }

            if (wirelessEmaLabel != null)
            {
                string emaTxt = TextManager.GetWithVariables(
                    "eln.wpower.ema",
                    ("%1", $"{wpSnap.Ema5sDemandWatts / 1000f:0.0}"),
                    ("%2", $"{wpSnap.Ema30sDemandWatts / 1000f:0.0}"))
                    .Fallback($"5s:{wpSnap.Ema5sDemandWatts / 1000f:0.0} / 30s:{wpSnap.Ema30sDemandWatts / 1000f:0.0}kW").Value;
                float reactorKw = (ElnPowerTrendHistory.TryGetLatest(subId, out var latest) ? latest.ReactorOutputWatts : 0f) / 1000f;
                wirelessEmaLabel.Text = $"{emaTxt} | Reactor: {reactorKw:0.0} kW";
            }

            if (profNormalBtn != null) { profNormalBtn.Selected = wpSnap.ActiveProfile == ElnPowerGridProfile.Normal; }
            if (profSilentBtn != null) { profSilentBtn.Selected = wpSnap.ActiveProfile == ElnPowerGridProfile.SilentRunning; }
            if (profCombatBtn != null) { profCombatBtn.Selected = wpSnap.ActiveProfile == ElnPowerGridProfile.Combat; }
            if (profEcoBtn != null) { profEcoBtn.Selected = wpSnap.ActiveProfile == ElnPowerGridProfile.EmergencyBattery; }

            if (filterAllBtn != null) { filterAllBtn.Selected = tierFilter == -1; }
            if (filterCritBtn != null) { filterCritBtn.Selected = tierFilter == 0; }
            if (filterStdBtn != null) { filterStdBtn.Selected = tierFilter == 1; }
            if (filterLowBtn != null) { filterLowBtn.Selected = tierFilter == 2; }

            RebuildDeviceListIfChanged(subId, wpSnap);
        }

        private void RefreshControllerSection(ElnControllerComponent? ctrl, bool forceSyncControls)
        {
            if (ctrl?.Item == null || ctrl.Item.Removed)
            {
                loadedCtrlId = 0;
                if (ctrlTitleLabel != null)
                {
                    ctrlTitleLabel.Text = TextManager.Get("eln.power.nocontroller").Fallback("No Controller").Value;
                    ctrlTitleLabel.TextColor = GUIStyle.TextColorDim;
                }
                if (ctrlUpsLabel != null) { ctrlUpsLabel.Text = string.Empty; }
                return;
            }

            ushort ctrlId = ctrl.Item.ID;
            if (ctrlTitleLabel != null)
            {
                string cShort = TextManager.Get("entityname.eln_controller_1").Fallback("Controller").Value;
                ctrlTitleLabel.Text = $"{cShort} #{ctrlId} ({GetRoomName(ctrlId)})";
                ctrlTitleLabel.TextColor = Color.LightGoldenrodYellow;
            }

            if (ctrlUpsLabel != null)
            {
                Item? bat = FindControllerBattery(ctrl.Item);
                if (bat == null)
                {
                    ctrlUpsLabel.Text = TextManager.Get("eln.power.ups.none").Fallback("No UPS Battery").Value;
                    ctrlUpsLabel.TextColor = GUIStyle.TextColorDim;
                }
                else
                {
                    string pct = $"{Math.Clamp(bat.ConditionPercentage, 0f, 100f):0}";
                    if (ctrl.IsOnEmergencyUps)
                    {
                        ctrlUpsLabel.Text = TextManager.GetWithVariable("eln.power.ups.active", "%1", pct).Fallback($"UPS ACTIVE ({pct}%)").Value;
                        ctrlUpsLabel.TextColor = GUIStyle.Orange;
                    }
                    else
                    {
                        ctrlUpsLabel.Text = TextManager.GetWithVariable("eln.power.ups.ready", "%1", pct).Fallback($"UPS Ready ({pct}%)").Value;
                        ctrlUpsLabel.TextColor = GUIStyle.Green;
                    }
                }
            }

            bool ctrlChanged = loadedCtrlId != ctrlId;
            if (ctrlChanged || forceSyncControls)
            {
                loadedCtrlId = ctrlId;
                workingRestartDelay = Math.Clamp(ctrl.RestartDelaySeconds, 0f, 30f);
                workingAdminTags = ctrl.AdminIdTags ?? string.Empty;
                workingCraftTags = ctrl.CraftIdTags ?? string.Empty;

                if (currentDirectory.HasValue && currentDirectory.Value.Controllers != null)
                {
                    for (int i = 0; i < currentDirectory.Value.Controllers.Length; i++)
                    {
                        if (currentDirectory.Value.Controllers[i].ControllerId == ctrlId)
                        {
                            var dirEntry = currentDirectory.Value.Controllers[i];
                            workingRestartDelay = Math.Clamp(dirEntry.RestartDelaySeconds, 0f, 30f);
                            workingAdminTags = dirEntry.AdminIdTags ?? string.Empty;
                            workingCraftTags = dirEntry.CraftIdTags ?? string.Empty;
                            break;
                        }
                    }
                }

                if (ctrlDelayValueLabel != null)
                {
                    ctrlDelayValueLabel.Text = $"{workingRestartDelay:0}s";
                }
                if (adminTagsBox != null && !string.Equals(adminTagsBox.Text, workingAdminTags, StringComparison.Ordinal))
                {
                    adminTagsBox.Text = workingAdminTags;
                }
                if (craftTagsBox != null && !string.Equals(craftTagsBox.Text, workingCraftTags, StringComparison.Ordinal))
                {
                    craftTagsBox.Text = workingCraftTags;
                }
            }
        }

        private void RebuildDeviceListIfChanged(int subId, ElnSubPowerGridSnapshot wpSnap)
        {
            if (deviceListBox == null) { return; }

            var enrolled = ElnWirelessPowerGridService.GetEnrolledForSubmarine(subId);
            var sigSb = new StringBuilder(128);
            sigSb.Append(subId).Append('|').Append(tierFilter).Append('|').Append((int)wpSnap.ActiveProfile).Append('|').Append(enrolled.Count).Append('|');

            int shown = 0;
            for (int i = 0; i < enrolled.Count; i++)
            {
                var entry = enrolled[i];
                if (tierFilter >= 0 && (int)entry.Tier != tierFilter) { continue; }
                shown++;
                var dev = Entity.FindEntityByID(entry.EntityId) as Item;
                float kw = ElnWirelessPowerGridService.GetItemInstantWatts(dev) / 1000f;
                sigSb.Append(entry.EntityId).Append(':').Append((int)entry.Tier).Append(':').Append(kw.ToString("0.0")).Append(';');
            }

            string sig = sigSb.ToString();
            if (string.Equals(sig, lastDeviceListSignature, StringComparison.Ordinal)) { return; }
            lastDeviceListSignature = sig;

            deviceListBox.ClearChildren();
            locateButtons.Clear();
            if (emptyDeviceLabel != null)
            {
                emptyDeviceLabel.Visible = shown == 0;
            }
            if (shown == 0) { return; }

            int rowH = Math.Max(28, GUI.IntScale(31f));
            for (int i = 0; i < enrolled.Count; i++)
            {
                var entry = enrolled[i];
                if (tierFilter >= 0 && (int)entry.Tier != tierFilter) { continue; }

                ushort devId = entry.EntityId;
                var devItem = Entity.FindEntityByID(devId) as Item;
                string devName = devItem != null && !devItem.Removed ? $"{devItem.Name} #{devId}" : $"#{devId}";
                string room = GetRoomName(devId);
                float kw = ElnWirelessPowerGridService.GetItemInstantWatts(devItem) / 1000f;

                var rowFrame = new GUIFrame(new RectTransform(new Point(deviceListBox.Content.Rect.Width, rowH), deviceListBox.Content.RectTransform), "ListBoxElement");
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.012f
                };

                Color tierClr = entry.Tier switch
                {
                    ElnPowerPriorityTier.Critical => GUIStyle.Yellow,
                    ElnPowerPriorityTier.Low => new Color(130, 180, 255, 255),
                    _ => Color.LightCyan
                };
                new GUITextBlock(new RectTransform(new Vector2(0.52f, 1f), rowLayout.RectTransform), $"[{room}] {devName} ({kw:0.0}kW)", tierClr, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                string tierLbl = entry.Tier switch
                {
                    ElnPowerPriorityTier.Critical => TextManager.Get("eln.wpower.tier.critical").Fallback("CRIT").Value,
                    ElnPowerPriorityTier.Low => TextManager.Get("eln.wpower.tier.low").Fallback("LOW").Value,
                    _ => TextManager.Get("eln.wpower.tier.standard").Fallback("STD").Value
                };
                var tierBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), rowLayout.RectTransform), tierLbl, Alignment.Center, "GUIButtonSmall")
                {
                    TextColor = tierClr,
                    OnClicked = (_, _) =>
                    {
                        var next = (ElnPowerPriorityTier)(((int)entry.Tier + 1) % 3);
                        ElnCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, ElnWirelessPowerAction.CycleTier, next, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        return true;
                    }
                };
                tierBtn.TextBlock.AutoScaleHorizontal = true;

                var locateBtn = new GUIButton(new RectTransform(new Vector2(0.19f, 1f), rowLayout.RectTransform), TextManager.Get("eln.ui.locate").Fallback("Locate"), Alignment.Center, "GUIButtonSmall")
                {
                    ToolTip = TextManager.Get("eln.ui.locate.tip").Fallback("LClick: Locate | RClick: Open/Manage"),
                    OnClicked = (_, _) =>
                    {
                        LocateEntity(devId);
                        return true;
                    }
                };
                locateBtn.TextBlock.AutoScaleHorizontal = true;
                locateButtons.Add((locateBtn, devId));

                var rmBtn = new GUIButton(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), "X", Alignment.Center, "GUIButtonSmall")
                {
                    TextColor = GUIStyle.Orange,
                    OnClicked = (_, _) =>
                    {
                        ElnCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, ElnWirelessPowerAction.UnenrollDevice, entry.Tier, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        return true;
                    }
                };
                rmBtn.TextBlock.AutoScaleHorizontal = true;
            }
        }

        private void DrawMatrixProgressBar(SpriteBatch sb, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 4 || rect.Height <= 4) { return; }

            int subId = GetTerminalSubmarineId();
            var pool = ElnEnergyPoolService.GetSnapshot(subId);
            float ratio = pool.CapacityWMin > 0.01f ? pool.ChargeRatio : 0f;
            float reserveRatio = Math.Clamp(pool.ReserveRatio, 0f, 0.80f);

            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), new Color(10, 14, 20, 240), isFilled: true);
            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), new Color(60, 82, 98, 220), isFilled: false);

            if (ratio > 0.001f)
            {
                Color fillClr = ratio < Math.Max(0.16f, reserveRatio)
                    ? new Color(235, 90, 80, 235)
                    : (pool.EmaNetFlowWatts < -5f ? new Color(245, 195, 75, 235) : new Color(80, 220, 145, 235));
                GUI.DrawRectangle(sb, new Vector2(rect.X + 1f, rect.Y + 1f), new Vector2(Math.Max(2f, (rect.Width - 2f) * ratio), Math.Max(2f, rect.Height - 2f)), fillClr, isFilled: true);
            }

            if (pool.Mode == ElnPowerHubMode.PeakShave && reserveRatio > 0.01f)
            {
                float tickX = rect.X + (rect.Width - 2f) * reserveRatio;
                GUI.DrawRectangle(sb, new Vector2(tickX, rect.Y), new Vector2(2f, rect.Height), new Color(255, 205, 70, 245), isFilled: true);
            }

            string barText = pool.CapacityWMin > 0.01f
                ? $"{pool.StoredWMin:0} / {pool.CapacityWMin:0} W*min ({ratio * 100f:0.0}%)"
                : TextManager.Get("eln.header.energyempty").Fallback("Energy: No Cells").Value;
            Vector2 textSize = GUIStyle.SmallFont.MeasureString(barText);
            Vector2 textPos = new Vector2(rect.Center.X - textSize.X * 0.5f, rect.Center.Y - textSize.Y * 0.5f);
            GUI.DrawString(sb, textPos, barText, Color.WhiteSmoke, Color.Black * 0.65f, 2, GUIStyle.SmallFont);
        }

        private void DrawTrendGraph(SpriteBatch sb, GUICustomComponent component)
        {
            var outer = component.Rect;
            if (outer.Width <= 20 || outer.Height <= 20) { return; }

            GUI.DrawRectangle(sb, new Vector2(outer.X, outer.Y), new Vector2(outer.Width, outer.Height), new Color(8, 13, 19, 245), isFilled: true);

            float padL = 34f;
            float padR = 44f;
            float padT = 18f;
            float padB = 10f;
            Vector2 plotPos = new Vector2(outer.X + padL, outer.Y + padT);
            Vector2 plotSize = new Vector2(Math.Max(24f, outer.Width - padL - padR), Math.Max(24f, outer.Height - padT - padB));

            // Horizontal reference lines (0%, 25%, 50%, 75%, 100%)
            for (int g = 0; g <= 4; g++)
            {
                float frac = g / 4f;
                float gy = plotPos.Y + plotSize.Y * (1f - frac);
                GUI.DrawLine(sb, new Vector2(plotPos.X, gy), new Vector2(plotPos.X + plotSize.X, gy), new Color(45, 65, 80, 140), width: 1f);
            }
            GUI.DrawRectangle(sb, plotPos, plotSize, new Color(75, 100, 120, 180), isFilled: false);

            // Left % axis labels
            GUI.DrawString(sb, new Vector2(outer.X + 3f, plotPos.Y - 4f), "100%", new Color(110, 225, 165, 220), font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(outer.X + 6f, plotPos.Y + plotSize.Y * 0.5f - 7f), "50%", GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(outer.X + 10f, plotPos.Y + plotSize.Y - 12f), "0%", GUIStyle.TextColorDim, font: GUIStyle.SmallFont);

            int subId = GetTerminalSubmarineId();
            int count = ElnPowerTrendHistory.CopySamples(subId, trendBuffer);
            var pool = ElnEnergyPoolService.GetSnapshot(subId);

            // Peak kW auto-scaling across Reactor and Wireless load
            float peakWatts = 1000f;
            for (int i = 0; i < count; i++)
            {
                if (trendBuffer[i].ReactorOutputWatts > peakWatts) { peakWatts = trendBuffer[i].ReactorOutputWatts; }
                if (trendBuffer[i].WirelessLoadWatts > peakWatts) { peakWatts = trendBuffer[i].WirelessLoadWatts; }
            }
            float maxKw = MathF.Max(1.0f, MathF.Ceiling((peakWatts / 1000f) * 1.15f));
            float maxWatts = maxKw * 1000f;

            // Right kW axis labels
            string topKwLbl = $"{maxKw:0}kW";
            string midKwLbl = $"{maxKw * 0.5f:0.#}kW";
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y - 4f), topKwLbl, new Color(255, 210, 90, 220), font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y * 0.5f - 7f), midKwLbl, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y - 12f), "0kW", GUIStyle.TextColorDim, font: GUIStyle.SmallFont);

            // Reserve line overlay
            if (pool.Mode == ElnPowerHubMode.PeakShave && pool.ReserveRatio > 0.01f)
            {
                float resY = plotPos.Y + plotSize.Y * (1f - Math.Clamp(pool.ReserveRatio, 0f, 0.90f));
                GUI.DrawLine(sb, new Vector2(plotPos.X, resY), new Vector2(plotPos.X + plotSize.X, resY), new Color(255, 195, 70, 175), width: 1.5f);
            }

            if (count == 0)
            {
                string emptyMsg = TextManager.Get("eln.power.trend.empty").Fallback("Collecting power telemetry...").Value;
                Vector2 sz = GUIStyle.SmallFont.MeasureString(emptyMsg);
                GUI.DrawString(sb, new Vector2(plotPos.X + (plotSize.X - sz.X) * 0.5f, plotPos.Y + (plotSize.Y - sz.Y) * 0.5f), emptyMsg, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
                return;
            }

            float stepX = count > 1 ? plotSize.X / (count - 1) : plotSize.X;

            // Shedding red bands + energy fill
            for (int i = 0; i < count; i++)
            {
                var s = trendBuffer[i];
                float x = count > 1 ? plotPos.X + i * stepX : plotPos.X + plotSize.X * 0.5f;
                float bw = Math.Max(2f, stepX + 0.5f);
                if (s.IsShedding)
                {
                    GUI.DrawRectangle(sb, new Vector2(x - bw * 0.5f, plotPos.Y), new Vector2(bw, plotSize.Y), new Color(215, 50, 45, 55), isFilled: true);
                }

                float eRatio = Math.Clamp(s.EnergyRatio, 0f, 1f);
                if (eRatio > 0.005f)
                {
                    float barH = plotSize.Y * eRatio;
                    GUI.DrawRectangle(sb, new Vector2(x - bw * 0.5f, plotPos.Y + plotSize.Y - barH), new Vector2(bw, barH), new Color(65, 210, 135, 32), isFilled: true);
                }
            }

            // Plot lines: Green (Energy %), Gold (Reactor kW), Cyan (Wireless Load kW)
            Color energyClr = new Color(85, 235, 155, 255);
            Color reactorClr = new Color(255, 210, 85, 255);
            Color wirelessClr = new Color(80, 225, 255, 255);

            for (int i = 1; i < count; i++)
            {
                var prev = trendBuffer[i - 1];
                var curr = trendBuffer[i];
                float x0 = plotPos.X + (i - 1) * stepX;
                float x1 = plotPos.X + i * stepX;

                float ey0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.EnergyRatio, 0f, 1f));
                float ey1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.EnergyRatio, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, ey0), new Vector2(x1, ey1), energyClr, width: 2f);

                float ry0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.ReactorOutputWatts / maxWatts, 0f, 1f));
                float ry1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.ReactorOutputWatts / maxWatts, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, ry0), new Vector2(x1, ry1), reactorClr, width: 1.8f);

                float wy0 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(prev.WirelessLoadWatts / maxWatts, 0f, 1f));
                float wy1 = plotPos.Y + plotSize.Y * (1f - Math.Clamp(curr.WirelessLoadWatts / maxWatts, 0f, 1f));
                GUI.DrawLine(sb, new Vector2(x0, wy0), new Vector2(x1, wy1), wirelessClr, width: 1.8f);
            }

            // Interactive mouse hover crosshair & readout
            Vector2 mouse = PlayerInput.MousePosition;
            if (mouse.X >= plotPos.X && mouse.X <= plotPos.X + plotSize.X &&
                mouse.Y >= plotPos.Y && mouse.Y <= plotPos.Y + plotSize.Y)
            {
                int idx = count <= 1
                    ? 0
                    : Math.Clamp((int)MathF.Round((mouse.X - plotPos.X) / Math.Max(1f, stepX)), 0, count - 1);
                var hs = trendBuffer[idx];
                float hx = count <= 1 ? plotPos.X + plotSize.X * 0.5f : plotPos.X + idx * stepX;
                GUI.DrawLine(sb, new Vector2(hx, plotPos.Y), new Vector2(hx, plotPos.Y + plotSize.Y), Color.White * 0.65f, width: 1f);

                int secAgo = count - 1 - idx;
                string readout = $"[-{secAgo}s] E:{hs.EnergyRatio * 100f:0}%  R:{hs.ReactorOutputWatts / 1000f:0.0}kW  W:{hs.WirelessLoadWatts / 1000f:0.0}kW  Net:{hs.NetFlowWatts / 1000f:+0.0;-0.0;0.0}kW";
                GUI.DrawString(sb, new Vector2(plotPos.X + 4f, outer.Y + 2f), readout, Color.WhiteSmoke, new Color(8, 14, 20, 230), 2, GUIStyle.SmallFont);
            }
        }

        private GUIButton MakeHubModeBtn(GUILayoutGroup row, ElnPowerHubMode mode, string key, string fallback)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(0.33f, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    var hub = FindSubmarinePowerHub();
                    if (hub?.Item == null) { return false; }
                    ElnCommandBus.RequestUpdatePowerHubMode(hub.Item.ID, mode, Character.Controlled, terminalId);
                    RefreshLive(forceSyncControls: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private void MakeHubTuningBtn(GUILayoutGroup row, bool isReserve, float delta, string label)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(0.10f, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    var hub = FindSubmarinePowerHub();
                    if (hub?.Item == null) { return false; }
                    float nextReserve = isReserve ? Math.Clamp(hub.ReserveRatio + delta, 0f, 0.80f) : hub.ReserveRatio;
                    float nextCap = !isReserve ? Math.Clamp(hub.ChargeRateLimitRatio + delta, 0.10f, 1.0f) : hub.ChargeRateLimitRatio;
                    ElnCommandBus.RequestUpdatePowerHubMode(hub.Item.ID, hub.HubMode, Character.Controlled, terminalId, nextReserve, nextCap);
                    RefreshLive(forceSyncControls: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
        }

        private void MakeDelayStepBtn(GUILayoutGroup row, float deltaSeconds, string label)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(0.12f, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item == null) { return false; }
                    workingRestartDelay = Math.Clamp(workingRestartDelay + deltaSeconds, 0f, 30f);
                    if (ctrlDelayValueLabel != null)
                    {
                        ctrlDelayValueLabel.Text = $"{workingRestartDelay:0}s";
                    }
                    SendControllerConfigUpdate();
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
        }

        private GUIButton MakeProfileBtn(GUILayoutGroup row, ElnPowerGridProfile profile, string key, string fallback)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    ElnCommandBus.RequestSetWirelessPowerProfile(ResolveCommandSourceEntityId(), profile, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    RefreshLive(forceSyncControls: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private GUIButton MakeTierFilterBtn(GUILayoutGroup row, int filterValue, string key, string fallback)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    tierFilter = filterValue;
                    lastDeviceListSignature = string.Empty;
                    RefreshLive(forceSyncControls: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private void SendControllerConfigUpdate()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item == null || ctrl.Item.Removed) { return; }

            ElnCommandBus.RequestUpdateControllerConfig(
                ctrl.Item.ID,
                new ElnControllerConfig
                {
                    AdminIdTags = workingAdminTags ?? string.Empty,
                    CraftIdTags = workingCraftTags ?? string.Empty,
                    RestartDelaySeconds = Math.Clamp(workingRestartDelay, 0f, 30f)
                },
                Character.Controlled,
                terminalId);
        }

        private int GetTerminalSubmarineId()
        {
            var termItem = Entity.FindEntityByID(terminalId) as Item;
            return termItem?.Submarine?.ID ?? 0;
        }

        private ushort ResolveCommandSourceEntityId()
        {
            var hub = FindSubmarinePowerHub();
            if (hub?.Item != null && !hub.Item.Removed) { return hub.Item.ID; }
            var ctrl = FindPrimaryController();
            if (ctrl?.Item != null && !ctrl.Item.Removed) { return ctrl.Item.ID; }
            return terminalId;
        }

        private ElnPowerHubComponent? FindSubmarinePowerHub()
        {
            int subId = GetTerminalSubmarineId();
            if (subId == 0) { return null; }
            var hubs = ELN.Network.ElnNodeRegistry.GetPowerHubs();
            for (int i = 0; i < hubs.Count; i++)
            {
                var h = hubs[i];
                if (h != null && !h.Removed && h.ParentInventory == null && h.Submarine?.ID == subId &&
                    h.GetComponent<ElnPowerHubComponent>() is { } comp)
                {
                    return comp;
                }
            }
            return null;
        }

        private ElnControllerComponent? FindPrimaryController()
        {
            int subId = GetTerminalSubmarineId();
            if (subId == 0) { return null; }
            var nodes = ELN.Network.ElnNodeRegistry.GetNodes();
            ElnControllerComponent? best = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n == null || n.Removed || n.ParentInventory != null || n.Submarine?.ID != subId) { continue; }
                var ctrl = n.GetComponent<ElnControllerComponent>();
                if (ctrl == null) { continue; }
                if (best == null || n.ID < best.Item.ID)
                {
                    best = ctrl;
                }
            }
            return best;
        }

        private static Item? FindControllerBattery(Item controllerItem)
        {
            var inv = controllerItem.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return null; }
            for (int i = 0; i < inv.Capacity; i++)
            {
                foreach (var it in inv.GetItemsAt(i))
                {
                    if (it != null && !it.Removed) { return it; }
                }
            }
            return null;
        }

        private void LocateEntity(ushort entityId)
        {
            if (entityId == 0) { return; }
            string label = Entity.FindEntityByID(entityId) is Item item && !item.Removed
                ? $"{item.Name} ({GetRoomName(entityId)})"
                : $"#{entityId}";
            ElnCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            TerminalViewModel.Instance.SetFeedback(terminalId, ElnCommandResult.Ok(1, "eln.msg.located"));
        }

        private void OpenOrLocateDevice(ushort devId)
        {
            if (Entity.FindEntityByID(devId) is Item targetItem && !targetItem.Removed &&
                Character.Controlled is { } actor && !actor.Removed)
            {
                if (actor.CanInteractWith(targetItem))
                {
                    actor.SelectedItem = targetItem;
                    return;
                }
            }
            LocateEntity(devId);
        }

        private static string GetRoomName(ushort entityId)
        {
            if (Entity.FindEntityByID(entityId) is Item item && !item.Removed && item.CurrentHull?.DisplayName != null)
            {
                return item.CurrentHull.DisplayName.Value;
            }
            return TextManager.Get("eln.ui.roomunknown").Fallback("Unknown Room").Value;
        }
    }
}
#endif
