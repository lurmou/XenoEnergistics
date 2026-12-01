#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.UI.Chrome;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Dedicated terminal tab ("Power &amp; Core") combining:
    /// - Energy Matrix gauge &amp; drive-containing-cell locator (Click + Hold-to-Pan)
    /// - Native 90s 3-curve GTO oscilloscope trend graph with status headline
    /// - Unified Core &amp; Wireless Power Card (Mk tier, wireless load/cap, UPS, mode/reserve/charge/delay, visual Crew &amp; Job permissions)
    /// - Filterable Wireless Ship Power Grid device manager with wired-pending detection &amp; Hold-to-Pan locate
    /// </summary>
    public sealed class XePowerCoreTab
    {
        private static readonly string[] VanillaJobIds =
        {
            "captain",
            "engineer",
            "mechanic",
            "medicaldoctor",
            "securityofficer",
            "assistant"
        };

        private readonly ushort terminalId;
        private readonly List<XePowerTrendSample> trendBuffer = new(XePowerTrendHistory.MaxSamples);
        private readonly List<(GUIButton Button, ushort EntityId)> locateButtons = new();
        private readonly List<ushort> energyCellDriveIds = new();

        private XeNetGridDirectorySync? currentDirectory;
        private bool directoryRequested;
        private double nextLiveRefreshTime;
        private int tierFilter = -1; // -1=All, 0=Critical, 1=Standard, 2=Low
        private bool isEditingTags;
        private ushort loadedCtrlId;
        private float workingRestartDelay = 5f;
        private string workingAdminTags = string.Empty;
        private string workingCraftTags = string.Empty;
        private string lastDeviceListSignature = string.Empty;

        // Visual Permission Picker state: 0 = closed, 1 = editing admin tags, 2 = editing craft tags
        private int activePermSlot;
        private string lastCrewSignature = string.Empty;

        // Summary & Matrix UI
        private XeBadgeWidget? matrixFlowBadge;
        private GUITextBlock? matrixSummaryLabel;
        private XeBadgeWidget? matrixCellsBadge;
        private XeChipButton? locateMatrixBtn;

        // Trend Graph UI
        private XeBadgeWidget? trendStatusBadge;
        private XeLegendBarWidget? trendLegendBar;

        // Unified Core & Wireless Power Card UI
        private GUITextBlock? ctrlTitleLabel;
        private GUITextBlock? ctrlWirelessCapLabel;
        private XeBadgeWidget? ctrlUpsBadge;
        private XeChipButton? locateCtrlBtn;
        private XeChipButton? hubModeXeBtn;
        private XeChipButton? hubModePeakBtn;
        private XeChipButton? hubModeFullBtn;
        private GUITextBlock? hubReserveValueLabel;
        private GUITextBlock? hubChargeCapValueLabel;
        private GUITextBlock? ctrlDelayValueLabel;

        private GUITextBlock? adminPermSummaryLabel;
        private GUITextBlock? craftPermSummaryLabel;
        private XeChipButton? adminPermEditBtn;
        private XeChipButton? craftPermEditBtn;

        private GUIFrame? permOverlayBackdrop;
        private GUITextBlock? permPickerTitleLabel;
        private XeChipButton? permOpenAllBtn;
        private readonly List<(string JobId, XeChipButton Btn)> jobChipButtons = new();
        private GUIListBox? crewListBox;
        private GUITextBox? customPermBox;

        // Wireless Power Grid UI
        private XeBadgeWidget? wirelessHealthBadge;
        private GUITextBlock? wirelessSummaryLabel;
        private XeBadgeWidget? wirelessProfileBadge;
        private GUITextBlock? wirelessEmaLabel;
        private XeChipButton? profNormalBtn;
        private XeChipButton? profSilentBtn;
        private XeChipButton? profCombatBtn;
        private XeChipButton? profEcoBtn;
        private XeChipButton? filterAllBtn;
        private XeChipButton? filterCritBtn;
        private XeChipButton? filterStdBtn;
        private XeChipButton? filterLowBtn;
        private GUIListBox? deviceListBox;
        private GUITextBlock? emptyDeviceLabel;

        public XePowerCoreTab(ushort terminalId)
        {
            this.terminalId = terminalId;
        }

        public void Build(GUIFrame root)
        {
            root.ClearChildren();
            locateButtons.Clear();
            jobChipButtons.Clear();
            lastDeviceListSignature = string.Empty;
            lastCrewSignature = string.Empty;
            activePermSlot = 0;
            nextLiveRefreshTime = 0;

            var split = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            BuildLeftColumn(split);
            BuildRightColumn(split);
            BuildPermissionModalOverlay(root);
        }

        public void OnTabActivated()
        {
            ClosePermissionPicker();
            directoryRequested = true;
            nextLiveRefreshTime = 0;
            lastDeviceListSignature = string.Empty;
            XeCommandBus.RequestGridDirectory(terminalId);
            RefreshLive(forceSyncControls: true);
        }

        public void ApplyDirectory(XeNetGridDirectorySync sync)
        {
            if (sync.TerminalId != terminalId) { return; }
            currentDirectory = sync;
            RefreshLive(forceSyncControls: !isEditingTags && activePermSlot == 0);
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
                    currentDirectory = XeCommandBus.BuildGridDirectory(terminalId);
                }
                RefreshLive(forceSyncControls: !isEditingTags && activePermSlot == 0);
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

            // 1) Energy Matrix Card (0.14)
            var matrixFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.14f), leftCol.RectTransform), "InnerFrameDark");
            var matrixCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), matrixFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f
            };

            var matrixHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), matrixCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), matrixHdr.RectTransform), TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix"), Color.LightGreen, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.matrix"),
                AutoScaleHorizontal = true
            };
            matrixFlowBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.19f, 0.88f), matrixHdr.RectTransform, Anchor.Center), XeBadgeTone.Neutral, XeIconId.Bolt, string.Empty, pill: true, canFocus: true)
            {
                ToolTip = TextManager.Get("xe.tip.matrix")
            };
            matrixSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), matrixHdr.RectTransform), string.Empty, GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.matrix"),
                AutoScaleHorizontal = true
            };
            matrixCellsBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.15f, 0.88f), matrixHdr.RectTransform, Anchor.Center), XeBadgeTone.Info, XeIconId.Disc, "0", pill: true);
            locateMatrixBtn = new XeChipButton(new RectTransform(new Vector2(0.16f, 0.92f), matrixHdr.RectTransform, Anchor.Center), TextManager.Get("xe.ui.locate").Fallback("Locate").Value, XeIconId.Eye, () =>
            {
                LocateEnergyCellDrives();
                return true;
            })
            {
                ToolTip = TextManager.Get("xe.tip.locate")
            };
            XeCabinetLocatorOverlay.AttachHoldPanMulti(
                locateMatrixBtn.Button,
                FindEnergyCellDriveIds,
                () => TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix").Value);

            new GUICustomComponent(new RectTransform(new Vector2(1f, 0.44f), matrixCol.RectTransform), DrawMatrixProgressBar, null)
            {
                CanBeFocused = false
            };

            // 2) Native 90s 3-Curve GTO Trend Chart (0.34)
            var trendFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.34f), leftCol.RectTransform), "InnerFrameDark");
            var trendCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), trendFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            var trendTop = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), trendCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.30f, 1f), trendTop.RectTransform), TextManager.Get("xe.power.trend.title").Fallback("90s Power Trend"), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            trendStatusBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.24f, 0.90f), trendTop.RectTransform, Anchor.Center), XeBadgeTone.Ready, XeIconId.Check, string.Empty, pill: true);
            trendLegendBar = new XeLegendBarWidget(new RectTransform(new Vector2(0.46f, 1f), trendTop.RectTransform));
            trendLegendBar.SetEntries(
                new XeLegendEntry(new Color(80, 225, 145, 240), TextManager.Get("xe.power.legend.charge").Fallback("Charge%").Value),
                new XeLegendEntry(new Color(255, 210, 90, 240), TextManager.Get("xe.power.legend.supply").Fallback("Supply").Value),
                new XeLegendEntry(new Color(85, 225, 255, 240), TextManager.Get("xe.power.legend.wireless").Fallback("Wireless").Value),
                new XeLegendEntry(XeUiPalette.ReserveCoral, TextManager.Get("xe.power.legend.reserve").Fallback("Floor").Value, dashed: true));

            new GUICustomComponent(new RectTransform(new Vector2(1f, 0.84f), trendCol.RectTransform), DrawTrendGraph, null)
            {
                ToolTip = TextManager.Get("xe.power.trend.legend"),
                CanBeFocused = false
            };

            // 3) Unified Core & Wireless Power Card (0.50)
            var ctrlFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.50f), leftCol.RectTransform), "InnerFrameDark");
            var ctrlCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), ctrlFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.035f
            };

            // Header: Controller Mk.I/II/III (Room) | Wireless X/Y kW | UPS | Locate
            var ctrlHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), ctrlCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            ctrlTitleLabel = new GUITextBlock(new RectTransform(new Vector2(0.38f, 1f), ctrlHdr.RectTransform), TextManager.Get("xe.power.nocontroller").Fallback("No Controller"), Color.LightGoldenrodYellow, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            ctrlWirelessCapLabel = new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), ctrlHdr.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            ctrlUpsBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.22f, 0.88f), ctrlHdr.RectTransform, Anchor.Center), XeBadgeTone.Neutral, XeIconId.Pause, string.Empty, pill: true);
            locateCtrlBtn = new XeChipButton(new RectTransform(new Vector2(0.16f, 0.92f), ctrlHdr.RectTransform, Anchor.Center), TextManager.Get("xe.ui.locate").Fallback("Locate").Value, XeIconId.Eye, () =>
            {
                var ctrl = FindPrimaryController();
                if (ctrl?.Item != null && !ctrl.Item.Removed)
                {
                    LocateEntity(ctrl.Item.ID);
                    return true;
                }
                return false;
            })
            {
                ToolTip = TextManager.Get("xe.tip.locate")
            };
            XeCabinetLocatorOverlay.AttachHoldPan(
                locateCtrlBtn.Button,
                () => FindPrimaryController()?.Item?.ID ?? 0,
                () =>
                {
                    var ctrl = FindPrimaryController();
                    return ctrl?.Item != null ? $"{ctrl.Item.Name} ({GetRoomName(ctrl.Item.ID)})" : string.Empty;
                });

            var coreBody = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.84f), ctrlCol.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.045f
            };

            // Row A: Energy Modes
            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.19f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            hubModeXeBtn = MakeHubModeBtn(modeRow, XePowerHubMode.XeOnly, "xe.powerhub.mode.xeonly", "XE Only", "xe.tip.powermode.onlyxe");
            hubModePeakBtn = MakeHubModeBtn(modeRow, XePowerHubMode.PeakShave, "xe.powerhub.mode.peakshave", "Peak Shave", "xe.tip.powermode.peakshave");
            hubModeFullBtn = MakeHubModeBtn(modeRow, XePowerHubMode.FullEmergency, "xe.powerhub.mode.fullemergency", "Full Backup", "xe.tip.powermode.emergency");

            // Row B: Reserve % & Charge Cap %
            var tuningRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.19f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), tuningRow.RectTransform), TextManager.Get("xe.powerhub.reserve").Fallback("Reserve"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.reserve"),
                AutoScaleHorizontal = true
            };
            MakeHubTuningBtn(tuningRow, isReserve: true, -0.05f, "-5%", "xe.tip.reserve");
            hubReserveValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.12f, 1f), tuningRow.RectTransform), "15%", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeHubTuningBtn(tuningRow, isReserve: true, 0.05f, "+5%", "xe.tip.reserve");

            new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), tuningRow.RectTransform), TextManager.Get("xe.powerhub.chargecap").Fallback("Chg Cap"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                ToolTip = TextManager.Get("xe.tip.chargecap"),
                AutoScaleHorizontal = true
            };
            MakeHubTuningBtn(tuningRow, isReserve: false, -0.10f, "-10%", "xe.tip.chargecap");
            hubChargeCapValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), tuningRow.RectTransform), "100%", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeHubTuningBtn(tuningRow, isReserve: false, 0.10f, "+10%", "xe.tip.chargecap");

            // Row C: Restart Delay
            var delayRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.19f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.34f, 1f), delayRow.RectTransform), TextManager.Get("xe.ui.controller.restartdelay").Fallback("Heavy Restart Delay"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.restartdelay"),
                AutoScaleHorizontal = true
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

            // Row D: Admin Permission Summary + Visual Picker Button
            var adminRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), adminRow.RectTransform), TextManager.Get("xe.ui.controller.admintags").Fallback("Manage Auth"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.perms"),
                AutoScaleHorizontal = true
            };
            adminPermSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.54f, 1f), adminRow.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            adminPermEditBtn = new XeChipButton(new RectTransform(new Vector2(0.22f, 1f), adminRow.RectTransform), TextManager.Get("xe.perm.btn").Fallback("Permissions").Value, XeIconId.Shield, () =>
            {
                OpenPermissionPicker(1);
                return true;
            })
            {
                ToolTip = TextManager.Get("xe.tip.perms")
            };

            // Row E: Craft Permission Summary + Visual Picker Button
            var craftRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.18f), coreBody.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), craftRow.RectTransform), TextManager.Get("xe.ui.controller.crafttags").Fallback("Craft Auth"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.perms"),
                AutoScaleHorizontal = true
            };
            craftPermSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.54f, 1f), craftRow.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            craftPermEditBtn = new XeChipButton(new RectTransform(new Vector2(0.22f, 1f), craftRow.RectTransform), TextManager.Get("xe.perm.btn").Fallback("Permissions").Value, XeIconId.Shield, () =>
            {
                OpenPermissionPicker(2);
                return true;
            })
            {
                ToolTip = TextManager.Get("xe.tip.perms")
            };
        }

        private void BuildPermissionModalOverlay(GUIFrame root)
        {
            permOverlayBackdrop = new GUIFrame(new RectTransform(Vector2.One, root.RectTransform), style: null, color: Color.Black * 0.65f)
            {
                Visible = false,
                CanBeFocused = true
            };

            var modal = new GUIFrame(new RectTransform(new Vector2(0.68f, 0.78f), permOverlayBackdrop.RectTransform, Anchor.Center), "GUIFrame")
            {
                CanBeFocused = true
            };
            var pickerCol = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.92f), modal.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            // Header row
            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.10f), pickerCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            permPickerTitleLabel = new GUITextBlock(new RectTransform(new Vector2(0.46f, 1f), hdr.RectTransform), string.Empty, Color.LightGoldenrodYellow, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            permOpenAllBtn = new XeChipButton(new RectTransform(new Vector2(0.36f, 1f), hdr.RectTransform), TextManager.Get("xe.perm.all").Fallback("Everyone").Value, XeIconId.None, () =>
            {
                SetActiveSlotTags(string.Empty);
                SyncPermissionPickerButtons();
                return true;
            })
            {
                ShowCheckbox = true,
                SelectedTone = XeBadgeTone.Ready
            };
            var closePickerBtn = new XeChipButton(new RectTransform(new Vector2(0.18f, 1f), hdr.RectTransform), TextManager.Get("xe.perm.close").Fallback("Close").Value, XeIconId.Cross, () =>
            {
                ClosePermissionPicker();
                return true;
            });

            // Job chips (2 rows x 3 cols)
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.065f), pickerCol.RectTransform) { MinSize = new Point(0, 20) }, TextManager.Get("xe.perm.jobs").Fallback("By Job:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var jobRow1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), pickerCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            var jobRow2 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), pickerCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            for (int i = 0; i < VanillaJobIds.Length; i++)
            {
                string jobId = VanillaJobIds[i];
                LocalizedString jobLabel = TextManager.Get("jobname." + jobId).Fallback(jobId);
                var targetRow = i < 3 ? jobRow1 : jobRow2;
                var jBtn = new XeChipButton(new RectTransform(new Vector2(1f / 3f, 1f), targetRow.RectTransform), jobLabel.Value, XeIconId.None, () =>
                {
                    ToggleTokenInActiveSlot(jobId);
                    SyncPermissionPickerButtons();
                    return true;
                })
                {
                    ShowCheckbox = true,
                    SelectedTone = XeBadgeTone.Ready
                };
                jobChipButtons.Add((jobId, jBtn));
            }

            // Living crew scrollable list
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.065f), pickerCol.RectTransform) { MinSize = new Point(0, 20) }, TextManager.Get("xe.perm.crew").Fallback("Active Crew:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var crewListHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.42f), pickerCol.RectTransform), "InnerFrameDark");
            crewListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.94f), crewListHost.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                Spacing = 3
            };

            // Custom ID tag textbox + Apply
            var botRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), pickerCol.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), botRow.RectTransform), TextManager.Get("xe.perm.custom").Fallback("Custom ID Tags:"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            customPermBox = new GUITextBox(new RectTransform(new Vector2(0.46f, 1f), botRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            customPermBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                SetActiveSlotTags(text ?? string.Empty);
                SyncPermissionPickerButtons(skipTextbox: true);
                return true;
            };
            customPermBox.OnEnterPressed += (_, text) =>
            {
                SetActiveSlotTags(text ?? string.Empty);
                isEditingTags = false;
                SendControllerConfigUpdate();
                ClosePermissionPicker();
                return true;
            };

            var applyBtn = new GUIButton(new RectTransform(new Vector2(0.22f, 1f), botRow.RectTransform), TextManager.Get("xe.perm.apply").Fallback("Apply"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (customPermBox != null)
                    {
                        SetActiveSlotTags(customPermBox.Text ?? string.Empty);
                    }
                    isEditingTags = false;
                    SendControllerConfigUpdate();
                    ClosePermissionPicker();
                    return true;
                }
            };
            applyBtn.TextBlock.AutoScaleHorizontal = true;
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

            var wirelessHdrRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.20f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            wirelessHealthBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.32f, 0.92f), wirelessHdrRow.RectTransform, Anchor.Center), XeBadgeTone.Ready, XeIconId.Wifi, string.Empty, pill: true, canFocus: true);
            wirelessSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(0.42f, 1f), wirelessHdrRow.RectTransform), string.Empty, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = true
            };
            wirelessProfileBadge = new XeBadgeWidget(new RectTransform(new Vector2(0.26f, 0.92f), wirelessHdrRow.RectTransform, Anchor.Center), XeBadgeTone.Active, XeIconId.Gear, string.Empty, pill: true);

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
            profNormalBtn = MakeProfileBtn(profRow, XePowerGridProfile.Normal, "xe.wpower.profile.normal", "Normal", "xe.tip.profile.normal");
            profSilentBtn = MakeProfileBtn(profRow, XePowerGridProfile.SilentRunning, "xe.wpower.profile.silent", "Silent", "xe.tip.profile.silent");
            profCombatBtn = MakeProfileBtn(profRow, XePowerGridProfile.Combat, "xe.wpower.profile.combat", "Combat", "xe.tip.profile.combat");
            profEcoBtn = MakeProfileBtn(profRow, XePowerGridProfile.EmergencyBattery, "xe.wpower.profile.eco", "Eco", "xe.tip.profile.eco");

            var bulkRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.21f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var enrollAllBtn = new XeChipButton(new RectTransform(new Vector2(0.56f, 1f), bulkRow.RectTransform), TextManager.Get("xe.wpower.enrollsub").Fallback("Enroll Whole Sub").Value, XeIconId.Plus, () =>
            {
                ushort srcId = ResolveCommandSourceEntityId();
                XeCommandBus.RequestWirelessPowerAction(srcId, 0, XeWirelessPowerAction.EnrollSubmarine, XePowerPriorityTier.Standard, Character.Controlled, terminalId);
                return true;
            })
            {
                ToolTip = TextManager.Get("xe.tip.enrollall")
            };

            var clearAllBtn = new XeChipButton(new RectTransform(new Vector2(0.44f, 1f), bulkRow.RectTransform), TextManager.Get("xe.wpower.unenrollall").Fallback("Clear All").Value, XeIconId.Cross, () =>
            {
                ushort srcId = ResolveCommandSourceEntityId();
                XeCommandBus.RequestWirelessPowerAction(srcId, 0, XeWirelessPowerAction.UnenrollAll, XePowerPriorityTier.Standard, Character.Controlled, terminalId);
                return true;
            })
            {
                HoverTone = XeBadgeTone.Warning,
                ToolTip = TextManager.Get("xe.tip.removeall")
            };

            var filterRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.20f), topBox.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            filterAllBtn = MakeTierFilterBtn(filterRow, -1, "xe.power.filter.all", "All");
            filterCritBtn = MakeTierFilterBtn(filterRow, 0, "xe.wpower.tier.critical", "CRIT");
            filterStdBtn = MakeTierFilterBtn(filterRow, 1, "xe.wpower.tier.standard", "STD");
            filterLowBtn = MakeTierFilterBtn(filterRow, 2, "xe.wpower.tier.low", "LOW");

            var listHolder = new GUIFrame(new RectTransform(new Vector2(1f, 0.72f), rightCol.RectTransform), "InnerFrameDark");
            deviceListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.96f), listHolder.RectTransform, Anchor.Center), isHorizontal: false)
            {
                Spacing = 2
            };
            emptyDeviceLabel = new GUITextBlock(new RectTransform(new Vector2(0.9f, 0.4f), listHolder.RectTransform, Anchor.Center), TextManager.Get("xe.ui.bus.nolinks").Fallback("None"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
            {
                CanBeFocused = false,
                Visible = false
            };
        }

        private void RefreshLive(bool forceSyncControls)
        {
            int subId = GetTerminalSubmarineId();
            var poolSnap = XeEnergyPoolService.GetSnapshot(subId);
            var wpSnap = XeWirelessPowerGridService.GetSnapshot(subId);
            var ctrl = FindPrimaryController();

            if (matrixFlowBadge != null && matrixSummaryLabel != null && matrixCellsBadge != null)
            {
                float pct = poolSnap.CapacityWMin > 0.01f ? poolSnap.ChargeRatio * 100f : 0f;
                float flowW = Math.Abs(poolSnap.EmaNetFlowWatts) > 0.5f ? poolSnap.EmaNetFlowWatts : poolSnap.NetFlowWatts;
                string flowKwAbs = $"{Math.Abs(flowW) / 1000f:0.0}";
                if (poolSnap.CapacityWMin <= 0.01f)
                {
                    matrixFlowBadge.Tone = XeBadgeTone.Neutral;
                    matrixFlowBadge.Icon = XeIconId.Pause;
                    matrixFlowBadge.Text = TextManager.Get("xe.power.matrix.balanced").Fallback("Standby").Value;
                    matrixSummaryLabel.Text = $"0/0 W*min (0%)";
                    matrixSummaryLabel.TextColor = GUIStyle.TextColorDim;
                }
                else if (XeEnergyPoolService.DecomposeEta(poolSnap.EtaSeconds, out bool isCharging, out int etaMin, out int etaSec))
                {
                    string durStr = etaMin > 0
                        ? TextManager.GetWithVariables("xe.power.dur.ms", ("%1", etaMin.ToString()), ("%2", $"{etaSec:D2}"))
                            .Fallback($"{etaMin}m {etaSec:D2}s").Value
                        : TextManager.GetWithVariable("xe.power.dur.s", "%1", etaSec.ToString())
                            .Fallback($"{etaSec}s").Value;
                    matrixFlowBadge.Tone = isCharging ? XeBadgeTone.Ready : XeBadgeTone.Warning;
                    matrixFlowBadge.Icon = XeIconId.Bolt;
                    matrixFlowBadge.Text = $"{(isCharging ? "+" : "-")}{flowKwAbs} kW";
                    matrixSummaryLabel.Text = isCharging
                        ? TextManager.GetWithVariables("xe.power.matrix.charging", ("%1", flowKwAbs), ("%2", durStr))
                            .Fallback($"Charging {flowKwAbs} kW · full in ~{durStr}").Value
                        : TextManager.GetWithVariables("xe.power.matrix.discharging", ("%1", flowKwAbs), ("%2", durStr))
                            .Fallback($"Discharging {flowKwAbs} kW · empty in ~{durStr}").Value;
                    matrixSummaryLabel.TextColor = isCharging ? Color.LightGreen : GUIStyle.Orange;
                }
                else if (poolSnap.ChargeRatio >= 0.995f)
                {
                    matrixFlowBadge.Tone = XeBadgeTone.Ready;
                    matrixFlowBadge.Icon = XeIconId.Check;
                    matrixFlowBadge.Text = TextManager.Get("xe.power.matrix.full").Fallback("Full").Value;
                    matrixSummaryLabel.Text = $"{poolSnap.StoredWMin:0}/{poolSnap.CapacityWMin:0} W*min ({pct:0}%)";
                    matrixSummaryLabel.TextColor = Color.LightGreen;
                }
                else
                {
                    matrixFlowBadge.Tone = XeBadgeTone.Active;
                    matrixFlowBadge.Icon = XeIconId.Bolt;
                    matrixFlowBadge.Text = TextManager.Get("xe.power.matrix.balanced").Fallback("Balanced").Value;
                    matrixSummaryLabel.Text = $"{poolSnap.StoredWMin:0}/{poolSnap.CapacityWMin:0} W*min ({pct:0}%)";
                    matrixSummaryLabel.TextColor = Color.LightGreen;
                }

                matrixCellsBadge.Tone = poolSnap.MountedEnergyCellCount > 0 ? XeBadgeTone.Info : XeBadgeTone.Neutral;
                matrixCellsBadge.Text = TextManager.GetWithVariable("xe.power.cellcount", "%1", poolSnap.MountedEnergyCellCount.ToString())
                    .Fallback($"{poolSnap.MountedEnergyCellCount} cell(s)").Value;
            }

            if (trendStatusBadge != null)
            {
                bool docked = IsSubmarineDocked(subId);
                float netW = Math.Abs(poolSnap.EmaNetFlowWatts) > 0.5f ? poolSnap.EmaNetFlowWatts : poolSnap.NetFlowWatts;
                if (wpSnap.IsShedding)
                {
                    trendStatusBadge.Text = TextManager.Get("xe.power.status.shedding").Fallback("Wireless Shedding").Value;
                    trendStatusBadge.Tone = XeBadgeTone.Error;
                    trendStatusBadge.Icon = XeIconId.Warn;
                }
                else if (netW < -35f)
                {
                    trendStatusBadge.Text = TextManager.Get("xe.power.status.discharging").Fallback("Matrix Assisting").Value;
                    trendStatusBadge.Tone = XeBadgeTone.Updating;
                    trendStatusBadge.Icon = XeIconId.Bolt;
                }
                else if (docked)
                {
                    trendStatusBadge.Text = TextManager.Get("xe.power.status.shore").Fallback("Shore Power").Value;
                    trendStatusBadge.Tone = XeBadgeTone.Info;
                    trendStatusBadge.Icon = XeIconId.Bolt;
                }
                else
                {
                    trendStatusBadge.Text = TextManager.Get("xe.power.status.surplus").Fallback("Surplus Power").Value;
                    trendStatusBadge.Tone = XeBadgeTone.Ready;
                    trendStatusBadge.Icon = XeIconId.Check;
                }
            }

            var activeHubMode = ctrl != null ? ctrl.HubMode : poolSnap.Mode;
            if (hubModeXeBtn != null) { hubModeXeBtn.Selected = activeHubMode == XePowerHubMode.XeOnly; }
            if (hubModePeakBtn != null) { hubModePeakBtn.Selected = activeHubMode == XePowerHubMode.PeakShave; }
            if (hubModeFullBtn != null) { hubModeFullBtn.Selected = activeHubMode == XePowerHubMode.FullEmergency; }

            float curRes = ctrl != null ? Math.Clamp(ctrl.ReserveRatio, 0f, 0.80f) : poolSnap.ReserveRatio;
            float curCap = ctrl != null ? Math.Clamp(ctrl.ChargeRateLimitRatio, 0.10f, 1.0f) : poolSnap.ChargeRateLimitRatio;
            if (hubReserveValueLabel != null) { hubReserveValueLabel.Text = $"{curRes * 100f:0}%"; }
            if (hubChargeCapValueLabel != null) { hubChargeCapValueLabel.Text = $"{curCap * 100f:0}%"; }

            RefreshControllerSection(ctrl, wpSnap, forceSyncControls);

            if (wirelessHealthBadge != null && wirelessSummaryLabel != null && wirelessProfileBadge != null)
            {
                var (profName, profTone) = wpSnap.ActiveProfile switch
                {
                    XePowerGridProfile.SilentRunning => (TextManager.Get("xe.wpower.profile.silent").Fallback("Silent").Value, XeBadgeTone.Info),
                    XePowerGridProfile.Combat => (TextManager.Get("xe.wpower.profile.combat").Fallback("Combat").Value, XeBadgeTone.Gold),
                    XePowerGridProfile.EmergencyBattery => (TextManager.Get("xe.wpower.profile.eco").Fallback("Eco").Value, XeBadgeTone.Warning),
                    _ => (TextManager.Get("xe.wpower.profile.normal").Fallback("Normal").Value, XeBadgeTone.Active)
                };

                string healthText;
                XeBadgeTone healthTone;
                XeIconId healthIcon;
                if (wpSnap.EnrolledCount == 0)
                {
                    healthText = TextManager.Get("xe.power.health.empty").Fallback("No Devices").Value;
                    healthTone = XeBadgeTone.Neutral;
                    healthIcon = XeIconId.Pause;
                }
                else if (wpSnap.Tier0Voltage <= 0.05f && wpSnap.TotalDemandWatts > 1f)
                {
                    healthText = TextManager.Get("xe.power.health.offline").Fallback("Power Offline").Value;
                    healthTone = XeBadgeTone.Error;
                    healthIcon = XeIconId.Cross;
                }
                else if (wpSnap.IsShedding)
                {
                    healthText = TextManager.Get("xe.power.health.shedding").Fallback("Overload Shedding").Value;
                    healthTone = XeBadgeTone.Warning;
                    healthIcon = XeIconId.Warn;
                }
                else if (wpSnap.ActiveProfile == XePowerGridProfile.SilentRunning)
                {
                    healthText = TextManager.Get("xe.power.health.silent").Fallback("Silent Running").Value;
                    healthTone = XeBadgeTone.Info;
                    healthIcon = XeIconId.Wifi;
                }
                else if (wpSnap.ActiveProfile == XePowerGridProfile.EmergencyBattery)
                {
                    healthText = TextManager.Get("xe.power.health.criticalonly").Fallback("Critical Only").Value;
                    healthTone = XeBadgeTone.Info;
                    healthIcon = XeIconId.Shield;
                }
                else
                {
                    healthText = TextManager.Get("xe.power.health.healthy").Fallback("Power Healthy").Value;
                    healthTone = XeBadgeTone.Ready;
                    healthIcon = XeIconId.Check;
                }

                var tip = TextManager.GetWithVariables(
                    "xe.power.health.tip",
                    ("%1", $"{wpSnap.Tier0Voltage * 100f:0}"),
                    ("%2", $"{wpSnap.Tier1Voltage * 100f:0}"),
                    ("%3", $"{wpSnap.Tier2Voltage * 100f:0}"))
                    .Fallback($"Tier Power Delivery:\nCritical: {wpSnap.Tier0Voltage * 100f:0}% · Standard: {wpSnap.Tier1Voltage * 100f:0}% · Low: {wpSnap.Tier2Voltage * 100f:0}%");

                wirelessHealthBadge.Tone = healthTone;
                wirelessHealthBadge.Icon = healthIcon;
                wirelessHealthBadge.Text = healthText;
                wirelessHealthBadge.ToolTip = tip;

                wirelessSummaryLabel.Text = $"{wpSnap.EnrolledCount}  ·  {wpSnap.TotalDemandWatts / 1000f:0.0} kW";
                wirelessSummaryLabel.TextColor = wpSnap.IsShedding ? GUIStyle.Orange : Color.LightCyan;
                wirelessSummaryLabel.ToolTip = tip;

                wirelessProfileBadge.Tone = profTone;
                wirelessProfileBadge.Text = profName;
            }

            if (wirelessEmaLabel != null)
            {
                string emaTxt = TextManager.GetWithVariables(
                    "xe.wpower.ema",
                    ("%1", $"{wpSnap.Ema5sDemandWatts / 1000f:0.0}"),
                    ("%2", $"{wpSnap.Ema30sDemandWatts / 1000f:0.0}"))
                    .Fallback($"5s:{wpSnap.Ema5sDemandWatts / 1000f:0.0} / 30s:{wpSnap.Ema30sDemandWatts / 1000f:0.0}kW").Value;
                float supplyKw = (XePowerTrendHistory.TryGetLatest(subId, out var latest) ? latest.ReactorOutputWatts : 0f) / 1000f;
                string supplyKey = IsSubmarineDocked(subId) ? "xe.power.dockedline" : "xe.power.reactorline";
                string supplyTxt = TextManager.GetWithVariable(supplyKey, "%1", $"{supplyKw:0.0}")
                    .Fallback($"Supply: {supplyKw:0.0} kW").Value;
                wirelessEmaLabel.Text = $"{emaTxt}  ·  {supplyTxt}";
            }

            if (profNormalBtn != null) { profNormalBtn.Selected = wpSnap.ActiveProfile == XePowerGridProfile.Normal; }
            if (profSilentBtn != null) { profSilentBtn.Selected = wpSnap.ActiveProfile == XePowerGridProfile.SilentRunning; }
            if (profCombatBtn != null) { profCombatBtn.Selected = wpSnap.ActiveProfile == XePowerGridProfile.Combat; }
            if (profEcoBtn != null) { profEcoBtn.Selected = wpSnap.ActiveProfile == XePowerGridProfile.EmergencyBattery; }

            if (filterAllBtn != null) { filterAllBtn.Selected = tierFilter == -1; }
            if (filterCritBtn != null) { filterCritBtn.Selected = tierFilter == 0; }
            if (filterStdBtn != null) { filterStdBtn.Selected = tierFilter == 1; }
            if (filterLowBtn != null) { filterLowBtn.Selected = tierFilter == 2; }

            RebuildDeviceListIfChanged(subId, wpSnap);
        }

        private void RefreshControllerSection(XeControllerComponent? ctrl, XeSubPowerGridSnapshot wpSnap, bool forceSyncControls)
        {
            if (ctrl?.Item == null || ctrl.Item.Removed)
            {
                loadedCtrlId = 0;
            if (ctrlUpsBadge != null)
            {
                ctrlUpsBadge.Text = string.Empty;
                ctrlUpsBadge.Tone = XeBadgeTone.Neutral;
                ctrlUpsBadge.Icon = XeIconId.Pause;
            }
            if (ctrlTitleLabel != null)
            {
                ctrlTitleLabel.Text = TextManager.Get("xe.power.nocontroller").Fallback("No Controller").Value;
                ctrlTitleLabel.TextColor = GUIStyle.TextColorDim;
            }
            if (ctrlWirelessCapLabel != null) { ctrlWirelessCapLabel.Text = string.Empty; }
            return;
        }

            ushort ctrlId = ctrl.Item.ID;
            if (ctrlTitleLabel != null)
            {
                ctrlTitleLabel.Text = $"{ctrl.Item.Name} ({GetRoomName(ctrlId)})";
                ctrlTitleLabel.TextColor = Color.LightGoldenrodYellow;
            }

            if (ctrlWirelessCapLabel != null)
            {
                float capKw = (wpSnap.WirelessCapacityWatts > 0f ? wpSnap.WirelessCapacityWatts : ctrl.MaxWirelessWatts) / 1000f;
                float loadKw = wpSnap.TotalDemandWatts / 1000f;
                ctrlWirelessCapLabel.Text = TextManager.GetWithVariables("xe.power.wirelesscap", ("%1", $"{loadKw:0.0}"), ("%2", $"{capKw:0.0}"))
                    .Fallback($"Wireless: {loadKw:0.0}/{capKw:0.0} kW").Value;
                ctrlWirelessCapLabel.TextColor = (capKw > 0f && loadKw > capKw) ? GUIStyle.Orange : Color.LightCyan;
            }

            if (ctrlUpsBadge != null)
            {
                Item? bat = FindControllerBattery(ctrl.Item);
                if (bat == null)
                {
                    ctrlUpsBadge.Text = TextManager.Get("xe.power.ups.none").Fallback("No UPS Battery").Value;
                    ctrlUpsBadge.Tone = XeBadgeTone.Neutral;
                    ctrlUpsBadge.Icon = XeIconId.Pause;
                }
                else
                {
                    string pct = $"{Math.Clamp(bat.ConditionPercentage, 0f, 100f):0}";
                    if (ctrl.IsOnEmergencyUps)
                    {
                        ctrlUpsBadge.Text = TextManager.GetWithVariable("xe.power.ups.active", "%1", pct).Fallback($"UPS ACTIVE ({pct}%)").Value;
                        ctrlUpsBadge.Tone = XeBadgeTone.Updating;
                        ctrlUpsBadge.Icon = XeIconId.Bolt;
                    }
                    else
                    {
                        ctrlUpsBadge.Text = TextManager.GetWithVariable("xe.power.ups.ready", "%1", pct).Fallback($"UPS Ready ({pct}%)").Value;
                        ctrlUpsBadge.Tone = XeBadgeTone.Ready;
                        ctrlUpsBadge.Icon = XeIconId.Check;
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
            }

            if (adminPermSummaryLabel != null)
            {
                adminPermSummaryLabel.Text = FormatPermissionSummary(workingAdminTags);
                adminPermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingAdminTags) ? GUIStyle.TextColorDim : Color.LightCyan;
            }
            if (craftPermSummaryLabel != null)
            {
                craftPermSummaryLabel.Text = FormatPermissionSummary(workingCraftTags);
                craftPermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingCraftTags) ? GUIStyle.TextColorDim : Color.LightCyan;
            }

            if (activePermSlot != 0)
            {
                RebuildCrewChipsIfChanged();
                SyncPermissionPickerButtons(skipTextbox: isEditingTags);
            }
        }

        private string FormatPermissionSummary(string? csv)
        {
            var tokens = XePermissionGuard.ParseTagCsv(csv);
            if (tokens.Length == 0)
            {
                return TextManager.Get("xe.perm.summary.all").Fallback("All Crew").Value;
            }

            var display = new List<string>(tokens.Length);
            for (int i = 0; i < tokens.Length; i++)
            {
                string t = tokens[i];
                if (t.StartsWith(XePermissionGuard.CharacterTokenPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    display.Add(t.Substring(XePermissionGuard.CharacterTokenPrefix.Length));
                }
                else
                {
                    string jobKey = "jobname." + t.ToLowerInvariant();
                    string localized = TextManager.Get(jobKey).Value;
                    display.Add(!string.IsNullOrWhiteSpace(localized) && localized != jobKey ? localized : t);
                }
            }
            return string.Join(", ", display);
        }

        private void OpenPermissionPicker(int slot)
        {
            activePermSlot = slot;
            isEditingTags = false;
            if (permOverlayBackdrop != null) { permOverlayBackdrop.Visible = true; }
            if (permPickerTitleLabel != null)
            {
                permPickerTitleLabel.Text = slot == 1
                    ? TextManager.Get("xe.ui.controller.admintags").Fallback("Manage Auth")
                    : TextManager.Get("xe.ui.controller.crafttags").Fallback("Craft Auth");
            }
            lastCrewSignature = string.Empty;
            RebuildCrewChipsIfChanged();
            SyncPermissionPickerButtons(skipTextbox: false);
        }

        private void ClosePermissionPicker()
        {
            activePermSlot = 0;
            isEditingTags = false;
            if (permOverlayBackdrop != null) { permOverlayBackdrop.Visible = false; }
            RefreshLive(forceSyncControls: false);
        }

        private string GetActiveSlotTags() => activePermSlot == 1 ? workingAdminTags : workingCraftTags;

        private void SetActiveSlotTags(string value)
        {
            if (activePermSlot == 1)
            {
                workingAdminTags = value ?? string.Empty;
            }
            else if (activePermSlot == 2)
            {
                workingCraftTags = value ?? string.Empty;
            }
        }

        private void ToggleTokenInActiveSlot(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) { return; }
            var current = XePermissionGuard.ParseTagCsv(GetActiveSlotTags()).ToList();
            int existingIdx = current.FindIndex(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                current.RemoveAt(existingIdx);
            }
            else
            {
                current.Add(token);
            }
            SetActiveSlotTags(string.Join(", ", current));
        }

        private void RebuildCrewChipsIfChanged()
        {
            if (crewListBox == null) { return; }
            int subId = GetTerminalSubmarineId();
            CharacterTeamType team = Character.Controlled?.TeamID ?? CharacterTeamType.Team1;

            var crew = new List<Character>();
            if (Character.CharacterList != null)
            {
                foreach (var c in Character.CharacterList)
                {
                    if (c == null || c.Removed || c.IsDead || c.IsIncapacitated || !c.IsHuman) { continue; }
                    if (c.TeamID != CharacterTeamType.None && team != CharacterTeamType.None && c.TeamID != team) { continue; }
                    if (subId != 0 && c.Submarine != null && c.Submarine.ID != subId && c.TeamID != team) { continue; }
                    if (string.IsNullOrWhiteSpace(c.Name)) { continue; }
                    crew.Add(c);
                }
            }

            var sb = new StringBuilder();
            for (int i = 0; i < crew.Count; i++)
            {
                sb.Append(crew[i].Name).Append(':').Append(crew[i].Info?.Job?.Prefab?.Identifier.Value ?? string.Empty).Append('|');
            }
            string sig = sb.ToString();
            if (string.Equals(sig, lastCrewSignature, StringComparison.Ordinal)) { return; }
            lastCrewSignature = sig;

            crewListBox.ClearChildren();
            if (crew.Count == 0)
            {
                new GUITextBlock(new RectTransform(new Point(Math.Max(120, crewListBox.Content.Rect.Width), 26), crewListBox.Content.RectTransform), TextManager.Get("xe.ui.bus.nolinks").Fallback("None"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
                return;
            }

            int rowH = Math.Max(26, GUI.IntScale(28f));
            for (int i = 0; i < crew.Count; i++)
            {
                var member = crew[i];
                string charToken = XePermissionGuard.FormatCharacterToken(member.Name);
                string jobId = member.Info?.Job?.Prefab?.Identifier.Value ?? string.Empty;
                string jobName = string.IsNullOrWhiteSpace(jobId)
                    ? string.Empty
                    : TextManager.Get("jobname." + jobId.ToLowerInvariant()).Fallback(jobId).Value;
                string baseLabel = string.IsNullOrWhiteSpace(jobName) ? member.Name : $"{member.Name} ({jobName})";
                var cBtn = new XeChipButton(new RectTransform(new Point(Math.Max(140, crewListBox.Content.Rect.Width), rowH), crewListBox.Content.RectTransform), baseLabel, XeIconId.None, () =>
                {
                    ToggleTokenInActiveSlot(charToken);
                    SyncPermissionPickerButtons();
                    return true;
                })
                {
                    ShowCheckbox = true,
                    SelectedTone = XeBadgeTone.Ready,
                    TextAlign = Alignment.CenterLeft,
                    UserData = cBtnTagPlaceholder
                };
                cBtn.UserData = (charToken, cBtn);
            }
        }

        private static readonly object cBtnTagPlaceholder = new();

        private void SyncPermissionPickerButtons(bool skipTextbox = false)
        {
            string csv = GetActiveSlotTags();
            var parsed = XePermissionGuard.ParseTagCsv(csv);
            bool isOpenAll = parsed.Length == 0;
            if (permOpenAllBtn != null)
            {
                permOpenAllBtn.Selected = isOpenAll;
            }

            for (int i = 0; i < jobChipButtons.Count; i++)
            {
                var (jobId, btn) = jobChipButtons[i];
                btn.Selected = parsed.Any(t => string.Equals(t, jobId, StringComparison.OrdinalIgnoreCase));
            }

            if (crewListBox != null)
            {
                foreach (var child in crewListBox.Content.Children)
                {
                    if (child is GUIButton cBtn && cBtn.UserData is ValueTuple<string, XeChipButton> pair)
                    {
                        pair.Item2.Selected = parsed.Any(t => string.Equals(t, pair.Item1, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }

            if (!skipTextbox && customPermBox != null && !string.Equals(customPermBox.Text, csv, StringComparison.Ordinal))
            {
                customPermBox.Text = csv;
            }
        }

        private void RebuildDeviceListIfChanged(int subId, XeSubPowerGridSnapshot wpSnap)
        {
            if (deviceListBox == null) { return; }

            var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
            int c0 = 0, c1 = 0, c2 = 0;
            for (int i = 0; i < enrolled.Count; i++)
            {
                switch (enrolled[i].Tier)
                {
                    case XePowerPriorityTier.Critical: c0++; break;
                    case XePowerPriorityTier.Standard: c1++; break;
                    default: c2++; break;
                }
            }
            if (filterAllBtn != null) { filterAllBtn.CountBadge = enrolled.Count.ToString(); }
            if (filterCritBtn != null) { filterCritBtn.CountBadge = c0.ToString(); }
            if (filterStdBtn != null) { filterStdBtn.CountBadge = c1.ToString(); }
            if (filterLowBtn != null) { filterLowBtn.CountBadge = c2.ToString(); }

            var filtered = new List<(XeWirelessPowerEntry Entry, Item? DevItem, float Kw, bool Unwired)>(enrolled.Count);

            for (int i = 0; i < enrolled.Count; i++)
            {
                var entry = enrolled[i];
                if (tierFilter >= 0 && (int)entry.Tier != tierFilter) { continue; }
                var dev = Entity.FindEntityByID(entry.EntityId) as Item;
                float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev) / 1000f;
                bool unwired = XeWirelessPowerGridService.HasUnwiredSupply(dev);
                filtered.Add((entry, dev, kw, unwired));
            }

            // Sort: actively powered wireless (>0kW unwired) > standby unwired > still wired directly
            filtered.Sort((a, b) =>
            {
                int Rank((XeWirelessPowerEntry Entry, Item? DevItem, float Kw, bool Unwired) r)
                    => r.Unwired ? (r.Kw > 0.01f ? 0 : 1) : 2;
                int cmp = Rank(a).CompareTo(Rank(b));
                if (cmp != 0) { return cmp; }
                int tierCmp = ((int)a.Entry.Tier).CompareTo((int)b.Entry.Tier);
                if (tierCmp != 0) { return tierCmp; }
                return a.Entry.EntityId.CompareTo(b.Entry.EntityId);
            });

            var sigSb = new StringBuilder(filtered.Count * 16);
            sigSb.Append(subId).Append('|').Append(tierFilter).Append('|');
            for (int i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                sigSb.Append(r.Entry.EntityId).Append(':').Append((int)r.Entry.Tier)
                     .Append(':').Append(r.Kw.ToString("0.0"))
                     .Append(':').Append(r.Unwired ? 'U' : 'W').Append(';');
            }

            string sig = sigSb.ToString();
            if (string.Equals(sig, lastDeviceListSignature, StringComparison.Ordinal)) { return; }
            lastDeviceListSignature = sig;

            float prevScroll = deviceListBox.BarScroll;
            deviceListBox.ClearChildren();
            locateButtons.Clear();
            if (emptyDeviceLabel != null)
            {
                emptyDeviceLabel.Visible = filtered.Count == 0;
            }
            if (filtered.Count == 0) { return; }

            int rowH = Math.Max(28, GUI.IntScale(31f));
            for (int i = 0; i < filtered.Count; i++)
            {
                var (entry, devItem, kw, unwired) = filtered[i];
                ushort devId = entry.EntityId;
                string room = GetRoomName(devId);
                string devName = devItem != null && !devItem.Removed
                    ? devItem.Name
                    : TextManager.Get("xe.ui.unknownitem").Fallback("Device").Value;

                XeBadgeTone rowDotTone;
                string statusText;
                Color statusTextClr;
                LocalizedString? rowTooltip = null;
                if (!unwired)
                {
                    statusText = TextManager.Get("xe.power.dev.wiredpending").Fallback("Wired (Unplug)").Value;
                    rowDotTone = XeBadgeTone.Warning;
                    statusTextClr = XeUiPalette.GetTone(XeBadgeTone.Warning).Text;
                    rowTooltip = TextManager.Get("xe.power.dev.wiredpending.tip");
                }
                else if (kw > 0.01f)
                {
                    statusText = $"{kw:0.0}kW";
                    rowDotTone = entry.Tier switch
                    {
                        XePowerPriorityTier.Critical => XeBadgeTone.Gold,
                        XePowerPriorityTier.Low => XeBadgeTone.Info,
                        _ => XeBadgeTone.Ready
                    };
                    statusTextClr = XeUiPalette.GetTone(rowDotTone).Text;
                }
                else
                {
                    statusText = TextManager.Get("xe.power.dev.standby").Fallback("Standby").Value;
                    rowDotTone = XeBadgeTone.Neutral;
                    statusTextClr = XeUiPalette.TextDim;
                }

                var rowFrame = new GUIFrame(new RectTransform(new Point(deviceListBox.Content.Rect.Width, rowH), deviceListBox.Content.RectTransform), "ListBoxElement");
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.012f
                };

                XeBadgeTone tierTone = entry.Tier switch
                {
                    XePowerPriorityTier.Critical => XeBadgeTone.Gold,
                    XePowerPriorityTier.Low => XeBadgeTone.Info,
                    _ => XeBadgeTone.Active
                };
                Color dotColor = XeUiPalette.GetTone(rowDotTone).Icon;

                var infoCell = new GUICustomComponent(new RectTransform(new Vector2(0.54f, 1f), rowLayout.RectTransform), (sb, comp) =>
                {
                    var r = comp.Rect;
                    if (r.Width <= 10 || r.Height <= 6) { return; }
                    XeUiDraw.DrawStatusDot(sb, new Vector2(r.X + 7f, r.Center.Y), 3.4f, dotColor, halo: rowDotTone != XeBadgeTone.Neutral);

                    int leftX = r.X + 16;
                    var font = GUIStyle.SmallFont;
                    float kwW = font != null ? Math.Clamp(font.MeasureString(statusText).X + 12f, 38f, 76f) : 44f;
                    int kwPillW = (int)MathF.Ceiling(kwW);
                    var kwRect = new Rectangle(r.Right - kwPillW, r.Center.Y - 9, kwPillW, 18);
                    var stTone = XeUiPalette.GetTone(rowDotTone);
                    XeUiDraw.DrawPill(sb, kwRect, stTone.Fill, stTone.Border * 0.7f);
                    XeUiDraw.DrawFittedText(sb, font, statusText, kwRect, statusTextClr, Alignment.Center);

                    float roomRawW = font != null ? font.MeasureString(room).X + 10f : 44f;
                    int roomW = Math.Clamp((int)MathF.Ceiling(roomRawW), 28, Math.Max(28, (r.Width - kwPillW - 32) / 2));
                    var roomRect = new Rectangle(leftX, r.Center.Y - 9, roomW, 18);
                    XeUiDraw.DrawRoundedRect(sb, roomRect, XeUiPalette.SurfaceWell, XeUiPalette.BorderSubtle, 4);
                    XeUiDraw.DrawFittedText(sb, font, room, roomRect, XeUiPalette.TextDim, Alignment.Center);

                    int nameX = roomRect.Right + 5;
                    int nameW = Math.Max(12, kwRect.X - 4 - nameX);
                    XeUiDraw.DrawFittedText(sb, font, devName, new Rectangle(nameX, r.Y, nameW, r.Height), rowDotTone == XeBadgeTone.Neutral ? XeUiPalette.TextDim : XeUiPalette.TextBright, Alignment.CenterLeft);
                }, null)
                {
                    CanBeFocused = rowTooltip != null
                };
                if (rowTooltip != null)
                {
                    infoCell.ToolTip = rowTooltip;
                }

                string tierLbl = entry.Tier switch
                {
                    XePowerPriorityTier.Critical => TextManager.Get("xe.wpower.tier.critical").Fallback("CRIT").Value,
                    XePowerPriorityTier.Low => TextManager.Get("xe.wpower.tier.low").Fallback("LOW").Value,
                    _ => TextManager.Get("xe.wpower.tier.standard").Fallback("STD").Value
                };
                var tierBtn = new XeChipButton(new RectTransform(new Vector2(0.17f, 1f), rowLayout.RectTransform), tierLbl, XeIconId.None, () =>
                {
                    var next = (XePowerPriorityTier)(((int)entry.Tier + 1) % 3);
                    XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.CycleTier, next, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    return true;
                })
                {
                    BaseTone = tierTone
                };

                var locateChip = new XeChipButton(new RectTransform(new Vector2(0.18f, 1f), rowLayout.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate").Value, XeIconId.Eye, () =>
                {
                    LocateEntity(devId);
                    return true;
                })
                {
                    ToolTip = TextManager.Get("xe.tip.locate")
                };
                XeCabinetLocatorOverlay.AttachHoldPan(locateChip.Button, () => devId, () => $"{devName} ({room})");
                locateButtons.Add((locateChip.Button, devId));

                new XeChipButton(new RectTransform(new Vector2(0.11f, 1f), rowLayout.RectTransform), string.Empty, XeIconId.Cross, () =>
                {
                    XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.UnenrollDevice, entry.Tier, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    return true;
                })
                {
                    IconOnly = true,
                    BaseTone = XeBadgeTone.Neutral,
                    HoverTone = XeBadgeTone.Error,
                    IconColorOverride = XeUiPalette.GetTone(XeBadgeTone.Warning).Icon
                };
            }

            deviceListBox.BarScroll = prevScroll;
        }

        private void DrawMatrixProgressBar(SpriteBatch sb, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 4 || rect.Height <= 4) { return; }

            int subId = GetTerminalSubmarineId();
            var pool = XeEnergyPoolService.GetSnapshot(subId);
            float ratio = pool.CapacityWMin > 0.01f ? pool.ChargeRatio : 0f;
            float reserveRatio = Math.Clamp(pool.ReserveRatio, 0f, 0.80f);

            Color fillClr = ratio < Math.Max(0.16f, reserveRatio)
                ? XeUiPalette.MeterRed
                : (pool.EmaNetFlowWatts < -5f ? XeUiPalette.MeterAmber : XeUiPalette.MeterGreen);
            string barText = pool.CapacityWMin > 0.01f
                ? $"{pool.StoredWMin:0} / {pool.CapacityWMin:0} W*min ({ratio * 100f:0.0}%)"
                : TextManager.Get("xe.header.energyempty").Fallback("Energy: No Cells").Value;
            XeUiDraw.DrawStatMeter(
                sb,
                rect,
                ratio,
                fillClr,
                barText,
                pool.Mode == XePowerHubMode.PeakShave ? reserveRatio : -1f,
                XeUiPalette.ReserveCoral);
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

            for (int g = 0; g <= 4; g++)
            {
                float frac = g / 4f;
                float gy = plotPos.Y + plotSize.Y * (1f - frac);
                GUI.DrawLine(sb, new Vector2(plotPos.X, gy), new Vector2(plotPos.X + plotSize.X, gy), new Color(45, 65, 80, 140), width: 1f);
            }
            GUI.DrawRectangle(sb, plotPos, plotSize, new Color(75, 100, 120, 180), isFilled: false);

            GUI.DrawString(sb, new Vector2(outer.X + 3f, plotPos.Y - 4f), "100%", new Color(110, 225, 165, 220), font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(outer.X + 6f, plotPos.Y + plotSize.Y * 0.5f - 7f), "50%", GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(outer.X + 10f, plotPos.Y + plotSize.Y - 12f), "0%", GUIStyle.TextColorDim, font: GUIStyle.SmallFont);

            int subId = GetTerminalSubmarineId();
            int count = XePowerTrendHistory.CopySamples(subId, trendBuffer);
            var pool = XeEnergyPoolService.GetSnapshot(subId);

            float peakWatts = 1000f;
            for (int i = 0; i < count; i++)
            {
                if (trendBuffer[i].ReactorOutputWatts > peakWatts) { peakWatts = trendBuffer[i].ReactorOutputWatts; }
                if (trendBuffer[i].WirelessLoadWatts > peakWatts) { peakWatts = trendBuffer[i].WirelessLoadWatts; }
            }
            float maxKw = MathF.Max(1.0f, MathF.Ceiling((peakWatts / 1000f) * 1.15f));
            float maxWatts = maxKw * 1000f;

            string topKwLbl = $"{maxKw:0}kW";
            string midKwLbl = $"{maxKw * 0.5f:0.#}kW";
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y - 4f), topKwLbl, new Color(255, 210, 90, 220), font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y * 0.5f - 7f), midKwLbl, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y - 12f), "0kW", GUIStyle.TextColorDim, font: GUIStyle.SmallFont);

            if (pool.Mode == XePowerHubMode.PeakShave && pool.ReserveRatio > 0.01f)
            {
                float resY = plotPos.Y + plotSize.Y * (1f - Math.Clamp(pool.ReserveRatio, 0f, 0.90f));
                var resColor = new Color(255, 105, 138, 220);
                for (float dx = 0f; dx < plotSize.X; dx += 13f)
                {
                    float segEnd = Math.Min(plotSize.X, dx + 8f);
                    GUI.DrawLine(sb, new Vector2(plotPos.X + dx, resY), new Vector2(plotPos.X + segEnd, resY), resColor, width: 1.5f);
                }
                string resLbl = TextManager.GetWithVariable("xe.power.trend.reserveline", "%1", $"{pool.ReserveRatio * 100f:0}")
                    .Fallback($"Floor {pool.ReserveRatio * 100f:0}%").Value;
                Vector2 lblSz = GUIStyle.SmallFont.MeasureString(resLbl);
                GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X - lblSz.X - 4f, Math.Max(plotPos.Y + 2f, resY - lblSz.Y - 1f)), resLbl, resColor, font: GUIStyle.SmallFont);
            }

            if (count == 0)
            {
                string emptyMsg = TextManager.Get("xe.power.trend.empty").Fallback("Collecting power telemetry...").Value;
                Vector2 sz = GUIStyle.SmallFont.MeasureString(emptyMsg);
                GUI.DrawString(sb, new Vector2(plotPos.X + (plotSize.X - sz.X) * 0.5f, plotPos.Y + (plotSize.Y - sz.Y) * 0.5f), emptyMsg, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
                return;
            }

            float stepX = count > 1 ? plotSize.X / (count - 1) : plotSize.X;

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
                string readout = $"[-{secAgo}s] E:{hs.EnergyRatio * 100f:0}%  G:{hs.ReactorOutputWatts / 1000f:0.0}kW  W:{hs.WirelessLoadWatts / 1000f:0.0}kW  {hs.NetFlowWatts / 1000f:+0.0;-0.0;0.0}kW";
                GUI.DrawString(sb, new Vector2(plotPos.X + 4f, outer.Y + 2f), readout, Color.WhiteSmoke, new Color(8, 14, 20, 230), 2, GUIStyle.SmallFont);
            }
        }

        private XeChipButton MakeHubModeBtn(GUILayoutGroup row, XePowerHubMode mode, string key, string fallback, string tipKey)
        {
            return new XeChipButton(new RectTransform(new Vector2(0.33f, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback).Value, XeIconId.Bolt, () =>
            {
                var ctrl = FindPrimaryController();
                if (ctrl?.Item == null) { return false; }
                XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, mode, Character.Controlled, terminalId);
                RefreshLive(forceSyncControls: false);
                return true;
            })
            {
                SelectedTone = XeBadgeTone.Active,
                ToolTip = TextManager.Get(tipKey)
            };
        }

        private void MakeHubTuningBtn(GUILayoutGroup row, bool isReserve, float delta, string label, string tipKey)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(0.10f, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get(tipKey),
                OnClicked = (_, _) =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item == null) { return false; }
                    float nextReserve = isReserve ? Math.Clamp(ctrl.ReserveRatio + delta, 0f, 0.80f) : ctrl.ReserveRatio;
                    float nextCap = !isReserve ? Math.Clamp(ctrl.ChargeRateLimitRatio + delta, 0.10f, 1.0f) : ctrl.ChargeRateLimitRatio;
                    XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, ctrl.HubMode, Character.Controlled, terminalId, nextReserve, nextCap);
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
                ToolTip = TextManager.Get("xe.tip.restartdelay"),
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

        private XeChipButton MakeProfileBtn(GUILayoutGroup row, XePowerGridProfile profile, string key, string fallback, string tipKey)
        {
            return new XeChipButton(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback).Value, XeIconId.None, () =>
            {
                XeCommandBus.RequestSetWirelessPowerProfile(ResolveCommandSourceEntityId(), profile, Character.Controlled, terminalId);
                lastDeviceListSignature = string.Empty;
                RefreshLive(forceSyncControls: false);
                return true;
            })
            {
                SelectedTone = XeBadgeTone.Active,
                ToolTip = TextManager.Get(tipKey)
            };
        }

        private XeChipButton MakeTierFilterBtn(GUILayoutGroup row, int filterValue, string key, string fallback)
        {
            return new XeChipButton(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback).Value, XeIconId.None, () =>
            {
                tierFilter = filterValue;
                lastDeviceListSignature = string.Empty;
                RefreshLive(forceSyncControls: false);
                return true;
            })
            {
                SelectedTone = XeBadgeTone.Active
            };
        }

        private void SendControllerConfigUpdate()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item == null || ctrl.Item.Removed) { return; }

            XeCommandBus.RequestUpdateControllerConfig(
                ctrl.Item.ID,
                new XeControllerConfig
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

        private static bool IsSubmarineDocked(int subId)
        {
            if (subId == 0 || Submarine.Loaded == null) { return false; }
            foreach (var s in Submarine.Loaded)
            {
                if (s != null && s.ID == subId && s.DockedTo != null)
                {
                    foreach (var _ in s.DockedTo)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private ushort ResolveCommandSourceEntityId()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item != null && !ctrl.Item.Removed) { return ctrl.Item.ID; }
            return terminalId;
        }

        private XeControllerComponent? FindPrimaryController()
        {
            int subId = GetTerminalSubmarineId();
            if (subId == 0) { return null; }
            var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            XeControllerComponent? best = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n == null || n.Removed || n.ParentInventory != null || n.Submarine?.ID != subId) { continue; }
                var ctrl = n.GetComponent<XeControllerComponent>();
                if (ctrl == null) { continue; }
                if (best == null || n.ID < best.Item.ID)
                {
                    best = ctrl;
                }
            }
            return best;
        }

        private IReadOnlyList<ushort> FindEnergyCellDriveIds()
        {
            energyCellDriveIds.Clear();
            int subId = GetTerminalSubmarineId();

            if (currentDirectory.HasValue && currentDirectory.Value.Drives != null)
            {
                var drives = currentDirectory.Value.Drives;
                for (int i = 0; i < drives.Length; i++)
                {
                    if (DriveContainsEnergyCell(drives[i].DriveId))
                    {
                        energyCellDriveIds.Add(drives[i].DriveId);
                    }
                }
            }

            if (energyCellDriveIds.Count == 0 && subId != 0)
            {
                var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (n == null || n.Removed || n.ParentInventory != null || n.Submarine?.ID != subId) { continue; }
                    if (n.GetComponent<XeDriveComponent>() != null && DriveContainsEnergyCell(n.ID))
                    {
                        energyCellDriveIds.Add(n.ID);
                    }
                }
            }

            return energyCellDriveIds;
        }

        private static bool DriveContainsEnergyCell(ushort driveId)
        {
            if (Entity.FindEntityByID(driveId) is not Item driveItem || driveItem.Removed) { return false; }
            var inv = driveItem.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return false; }
            for (int s = 0; s < inv.Capacity; s++)
            {
                foreach (var it in inv.GetItemsAt(s))
                {
                    if (it != null && !it.Removed && it.GetComponent<XeEnergyCellComponent>() != null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void LocateEnergyCellDrives()
        {
            var ids = FindEnergyCellDriveIds();
            if (ids.Count == 0)
            {
                TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.power.matrix.nocells"));
                return;
            }
            string label = TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix").Value;
            XeCabinetLocatorOverlay.Highlight(ids, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(ids.Count, "xe.msg.located"));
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
                : GetRoomName(entityId);
            XeCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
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
            return TextManager.Get("xe.ui.roomunknown").Fallback("Unknown Room").Value;
        }
    }
}
#endif
