#if CLIENT
using System;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.UI.Chrome;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Terminal tab for viewing and managing all Storage Buses, ME Drives (and inserted virtual cells),
    /// and mounted cabinets across the grid, including remote priority/role/access/tag editing and Locate beacons.
    /// </summary>
    public sealed class XeNetworkManagerTab
    {
        private enum SourceKind
        {
            None = 0,
            Bus = 1,
            Drive = 2,
            VirtualDebug = 3,
            WirelessNodes = 4
        }

        private sealed class SourceSelection
        {
            public SourceKind Kind;
            public ushort EntityId;
        }

        private readonly ushort terminalId;

        private GUIListBox? sourceListBox;
        private GUIFrame? topPanelHolder;
        private GUIFrame? busEditorFrame;
        private XeSubmarineMinimapWidget? minimapWidget;
        private GUILayoutGroup? prioRow;
        private GUILayoutGroup? roleRow;
        private GUILayoutGroup? modeRow;
        private GUIButton? autoZoneBtn;
        private GUITextBlock? editorHeaderLabel;
        private GUITextBlock? detailListHeaderLabel;
        private GUITextBlock? priorityValueLabel;
        private XeChipButton? roleStorageBtn;
        private XeChipButton? roleBufferInBtn;
        private XeChipButton? rolePickupOutBtn;
        private XeChipButton? modeRwBtn;
        private XeChipButton? modeRoBtn;
        private XeChipButton? modeWoBtn;
        private GUILayoutGroup? allowRow;
        private GUILayoutGroup? denyRow;
        private GUILayoutGroup? quickTagsRow;
        private GUIButton? quickTagTargetBtn;
        private bool quickTagAddsToDeny;
        private readonly System.Collections.Generic.List<(string Tag, GUIButton Btn)> quickCategoryButtons = new();
        private GUIButton? applyActionBtn;
        private readonly System.Collections.Generic.List<(GUIButton Button, ushort EntityId)> locateButtons = new();
        private GUITextBlock? allowTagsLabel;
        private GUITextBlock? denyTagsLabel;
        private GUITextBox? allowTagsBox;
        private GUITextBox? denyTagsBox;
        private GUILayoutGroup? supplyRow;
        private XeToggleWidget? evictEmptyToggle;
        private XeToggleWidget? autoCraftMissingToggle;
        private GUITextBox? stockQuotaBox;
        private GUIListBox? cabinetListBox;
        private GUITextBlock? emptyDetailLabel;

        private XeNetGridDirectorySync? currentDirectory;
        private SourceKind selectedKind;
        private ushort selectedEntityId;
        private XeBusConfig workingConfig = new XeBusConfig();
        private bool isEditingTags;
        private string lastDirectorySignature = string.Empty;
        private string lastDetailSignature = string.Empty;
        private double nextDirectoryPollTime;
        private bool directoryRequested;

        public XeNetworkManagerTab(ushort terminalId)
        {
            this.terminalId = terminalId;
        }

        public void Build(GUIFrame root)
        {
            root.ClearChildren();
            locateButtons.Clear();
            lastDirectorySignature = string.Empty;
            lastDetailSignature = string.Empty;
            nextDirectoryPollTime = 0;
            directoryRequested = false;

            var split = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            BuildLeftDirectoryColumn(split);
            BuildRightDetailColumn(split);
        }

        public void OnTabActivated()
        {
            directoryRequested = true;
            nextDirectoryPollTime = Timing.TotalTime + 0.30;
            XeCommandBus.RequestGridDirectory(terminalId);
        }

        public void ApplyDirectory(XeNetGridDirectorySync sync)
        {
            if (sync.TerminalId != terminalId)
            {
                return;
            }
            currentDirectory = sync;
            EnsureValidSelection();
            RebuildSourceListIfChanged();
            RefreshRightPane(forceTagReset: !isEditingTags);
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
                        OpenOrManageEntity(targetId);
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
            if (Authority.IsServerAuthority && currentDirectory.HasValue && now >= nextDirectoryPollTime)
            {
                nextDirectoryPollTime = now + 0.30;
                var latest = XeCommandBus.BuildGridDirectory(terminalId);
                string sig = ComputeDirectorySignature(latest);
                if (!string.Equals(sig, lastDirectorySignature, StringComparison.Ordinal))
                {
                    ApplyDirectory(latest);
                }
            }
        }

        private void BuildLeftDirectoryColumn(GUILayoutGroup split)
        {
            var leftFrame = new GUIFrame(new RectTransform(new Vector2(0.36f, 1f), split.RectTransform), "InnerFrameDark");
            var leftLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.96f), leftFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            var topBar = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), leftLayout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.65f, 1f), topBar.RectTransform), TextManager.Get("xe.tab.network").Fallback("Network & Buses"), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var refreshBtn = new GUIButton(new RectTransform(new Vector2(0.35f, 1f), topBar.RectTransform), TextManager.Get("xe.ui.refresh").Fallback("Refresh"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestGridDirectory(terminalId);
                    return true;
                }
            };
            refreshBtn.TextBlock.AutoScaleHorizontal = true;

            sourceListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.83f), leftLayout.RectTransform), isHorizontal: false)
            {
                Spacing = 3,
                PlaySoundOnSelect = true,
                OnSelected = OnSourceSelected
            };

            var bottomActionRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), leftLayout.RectTransform), isHorizontal: true, Anchor.Center)
            {
                Stretch = true
            };

            var importDrivesBtn = new GUIButton(new RectTransform(Vector2.One, bottomActionRow.RectTransform), TextManager.Get("xe.ui.importtodrives").Fallback("Import -> Drives"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.ui.importtodrives.tip"),
                OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestImportCabinetsToDrives(terminalId, Character.Controlled);
                    return true;
                }
            };
            importDrivesBtn.TextBlock.AutoScaleHorizontal = true;
        }

        private void BuildRightDetailColumn(GUILayoutGroup split)
        {
            var rightFrame = new GUIFrame(new RectTransform(new Vector2(0.64f, 1f), split.RectTransform), "InnerFrameDark");
            var rightLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), rightFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            var titleRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), rightLayout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            editorHeaderLabel = new GUITextBlock(new RectTransform(new Vector2(0.75f, 1f), titleRow.RectTransform), TextManager.Get("xe.ui.selectbusprompt").Fallback("Select a storage bus, drive, or cabinet group on the left"), GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var locateSourceBtn = new XeChipButton(new RectTransform(new Vector2(0.25f, 1f), titleRow.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate").Value, XeIconId.Eye, () =>
            {
                LocateSelectedSource();
                return true;
            })
            {
                ToolTip = TextManager.Get("xe.tip.locate")
            };
            XeCabinetLocatorOverlay.AttachHoldPan(
                locateSourceBtn.Button,
                () =>
                {
                    if (selectedKind == SourceKind.VirtualDebug && currentDirectory.HasValue && (currentDirectory.Value.VirtualContainerIds?.Length ?? 0) > 0)
                    {
                        return currentDirectory.Value.VirtualContainerIds![0];
                    }
                    return selectedEntityId;
                },
                () => editorHeaderLabel?.Text?.SanitizedValue ?? string.Empty);

            topPanelHolder = new GUIFrame(new RectTransform(new Vector2(1f, 0.52f), rightLayout.RectTransform), null);
            busEditorFrame = new GUIFrame(new RectTransform(Vector2.One, topPanelHolder.RectTransform), null);
            BuildConfigEditorControls(busEditorFrame);

            minimapWidget = new XeSubmarineMinimapWidget(terminalId)
            {
                OnBeaconClicked = targetId =>
                {
                    if (targetId != 0)
                    {
                        selectedEntityId = selectedKind == SourceKind.Bus || selectedKind == SourceKind.Drive ? selectedEntityId : selectedEntityId;
                    }
                }
            };
            minimapWidget.Build(topPanelHolder, 1f);
            minimapWidget.Visible = false;

            detailListHeaderLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), rightLayout.RectTransform), TextManager.Get("xe.bus.linkedcabinets").Fallback("Linked Cabinets"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var cabHolder = new GUIFrame(new RectTransform(new Vector2(1f, 0.34f), rightLayout.RectTransform), "InnerFrameDark");
            cabinetListBox = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.94f), cabHolder.RectTransform, Anchor.Center), isHorizontal: false)
            {
                Spacing = 2
            };

            emptyDetailLabel = new GUITextBlock(new RectTransform(new Vector2(0.9f, 0.4f), cabHolder.RectTransform, Anchor.Center), TextManager.Get("xe.ui.bus.nolinks").Fallback("None"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
            {
                CanBeFocused = false,
                Visible = false
            };
        }

        private void BuildConfigEditorControls(GUIFrame parent)
        {
            var col = new GUILayoutGroup(new RectTransform(Vector2.One, parent.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            // Priority row
            prioRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), prioRow.RectTransform), TextManager.Get("xe.bus.priority").Fallback("Priority"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new GUIButton(new RectTransform(new Vector2(0.18f, 1f), prioRow.RectTransform), "-", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (selectedEntityId == 0) { return false; }
                    workingConfig.Priority -= 1;
                    SendConfigUpdate();
                    RefreshEditorButtons(updateTags: false);
                    return true;
                }
            };
            priorityValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), prioRow.RectTransform), "0", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                CanBeFocused = false
            };
            new GUIButton(new RectTransform(new Vector2(0.18f, 1f), prioRow.RectTransform), "+", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (selectedEntityId == 0) { return false; }
                    workingConfig.Priority += 1;
                    SendConfigUpdate();
                    RefreshEditorButtons(updateTags: false);
                    return true;
                }
            };

            // Role row (Bus only)
            roleRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), roleRow.RectTransform), TextManager.Get("xe.bus.role").Fallback("Role"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.busrole"),
                AutoScaleHorizontal = true
            };
            roleStorageBtn = MakeRoleButton(roleRow, XeBusRole.Storage, "xe.bus.role.storage", "STORAGE");
            roleBufferInBtn = MakeRoleButton(roleRow, XeBusRole.BufferIn, "xe.bus.role.bufferin", "BUFFER_IN");
            rolePickupOutBtn = MakeRoleButton(roleRow, XeBusRole.PickupOut, "xe.bus.role.pickupout", "PICKUP_OUT");

            // Access mode row
            modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), modeRow.RectTransform), TextManager.Get("xe.bus.access").Fallback("Access"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                ToolTip = TextManager.Get("xe.tip.busaccess"),
                AutoScaleHorizontal = true
            };
            modeRwBtn = MakeModeButton(modeRow, XeAccessMode.ReadWrite, "xe.bus.access.rw", "RW");
            modeRoBtn = MakeModeButton(modeRow, XeAccessMode.ReadOnly, "xe.bus.access.ro", "RO");
            modeWoBtn = MakeModeButton(modeRow, XeAccessMode.WriteOnly, "xe.bus.access.wo", "WO");

            // Allow Tags / Admin ID Tags
            allowRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            allowTagsLabel = new GUITextBlock(new RectTransform(new Vector2(0.26f, 1f), allowRow.RectTransform), TextManager.Get("xe.bus.allowtags").Fallback("Allow Tags"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            allowTagsBox = new GUITextBox(new RectTransform(new Vector2(0.74f, 1f), allowRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            allowTagsBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                workingConfig.AllowTags = text ?? string.Empty;
                RefreshQuickTagChips();
                return true;
            };
            allowTagsBox.OnEnterPressed += (_, text) =>
            {
                isEditingTags = false;
                workingConfig.AllowTags = text ?? string.Empty;
                SendConfigUpdate();
                RefreshQuickTagChips();
                return true;
            };

            // Deny Tags
            denyRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            denyTagsLabel = new GUITextBlock(new RectTransform(new Vector2(0.26f, 1f), denyRow.RectTransform), TextManager.Get("xe.bus.denytags").Fallback("Deny Tags"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            denyTagsBox = new GUITextBox(new RectTransform(new Vector2(0.74f, 1f), denyRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            denyTagsBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                workingConfig.DenyTags = text ?? string.Empty;
                RefreshQuickTagChips();
                return true;
            };
            denyTagsBox.OnEnterPressed += (_, text) =>
            {
                isEditingTags = false;
                workingConfig.DenyTags = text ?? string.Empty;
                SendConfigUpdate();
                RefreshQuickTagChips();
                return true;
            };

            // Chinese Category Quick-Tag Chips row
            quickCategoryButtons.Clear();
            quickTagsRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };
            quickTagTargetBtn = new GUIButton(new RectTransform(new Vector2(0.16f, 1f), quickTagsRow.RectTransform), TextManager.Get("xe.bus.allowtags").Fallback("Allow"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    quickTagAddsToDeny = !quickTagAddsToDeny;
                    RefreshQuickTagChips();
                    return true;
                }
            };
            quickTagTargetBtn.TextBlock.AutoScaleHorizontal = true;

            (string Tag, string Key, string Fallback)[] quickCats =
            {
                ("medical", "xe.cat.medical", "Medical"),
                ("ammobox", "xe.cat.ammobox", "Ammo"),
                ("fuel", "xe.cat.fuel", "Fuel"),
                ("material", "xe.cat.material", "Material"),
                ("diving", "xe.cat.diving", "Diving"),
                ("weapon", "xe.cat.weapon", "Weapon"),
                ("tool", "xe.cat.tool", "Tool"),
                ("electrical", "xe.cat.electrical", "Electrical")
            };
            float chipW = 0.84f / quickCats.Length;
            for (int c = 0; c < quickCats.Length; c++)
            {
                var cat = quickCats[c];
                var chipBtn = new GUIButton(new RectTransform(new Vector2(chipW, 1f), quickTagsRow.RectTransform), TextManager.Get(cat.Key).Fallback(cat.Fallback), Alignment.Center, "GUIButtonSmall")
                {
                    ToolTip = cat.Tag,
                    OnClicked = (_, _) =>
                    {
                        ToggleQuickCategoryTag(cat.Tag);
                        return true;
                    }
                };
                chipBtn.TextBlock.AutoScaleHorizontal = true;
                quickCategoryButtons.Add((cat.Tag, chipBtn));
            }

            // PickupOut Supply Quota + Copy From Cabinet + Evict Empty + Auto-Craft row (Bus only)
            supplyRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.16f, 1f), supplyRow.RectTransform), TextManager.Get("xe.bus.stockquota").Fallback("Supply Quota"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            stockQuotaBox = new GUITextBox(new RectTransform(new Vector2(0.26f, 1f), supplyRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            stockQuotaBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                workingConfig.StockQuota = text ?? string.Empty;
                return true;
            };
            stockQuotaBox.OnEnterPressed += (_, text) =>
            {
                isEditingTags = false;
                workingConfig.StockQuota = text ?? string.Empty;
                SendConfigUpdate();
                return true;
            };
            var copyQuotaBtn = new GUIButton(new RectTransform(new Vector2(0.14f, 1f), supplyRow.RectTransform), TextManager.Get("xe.bus.copyquota").Fallback("From Cab"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.bus.copyquota.tip"),
                OnClicked = (_, _) =>
                {
                    if (selectedKind != SourceKind.Bus || selectedEntityId == 0 || !currentDirectory.HasValue) { return false; }
                    if (!TryFindBus(currentDirectory.Value, selectedEntityId, out var bus)) { return false; }
                    string quota = XeStorageBusUiBuilder.BuildQuotaFromLinkedCabinets(bus.LinkedContainerIds);
                    if (!string.IsNullOrEmpty(quota))
                    {
                        isEditingTags = true;
                        workingConfig.StockQuota = quota;
                        if (stockQuotaBox != null)
                        {
                            stockQuotaBox.Text = quota;
                        }
                    }
                    return true;
                }
            };
            copyQuotaBtn.TextBlock.AutoScaleHorizontal = true;
            evictEmptyToggle = new XeToggleWidget(new RectTransform(new Vector2(0.22f, 1f), supplyRow.RectTransform), TextManager.Get("xe.bus.evictempty").Fallback("Evict 0%").Value, workingConfig.EvictEmptyItems, nextVal =>
            {
                if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
                workingConfig.EvictEmptyItems = nextVal;
                SendConfigUpdate();
                RefreshEditorButtons(updateTags: false);
            });
            autoCraftMissingToggle = new XeToggleWidget(new RectTransform(new Vector2(0.22f, 1f), supplyRow.RectTransform), TextManager.Get("xe.bus.autocraftmissing.label").Fallback("Auto-Craft").Value, workingConfig.AutoCraftMissing, nextVal =>
            {
                if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
                workingConfig.AutoCraftMissing = nextVal;
                SendConfigUpdate();
                RefreshEditorButtons(updateTags: false);
            })
            {
                ToolTip = TextManager.Get("xe.bus.autocraftmissing.tip")
            };

            // Apply + Auto-Zone
            var actionRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.125f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            applyActionBtn = new GUIButton(new RectTransform(new Vector2(0.5f, 1f), actionRow.RectTransform), TextManager.Get("xe.bus.apply").Fallback("Apply"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (selectedEntityId == 0) { return false; }
                    if (allowTagsBox != null) workingConfig.AllowTags = allowTagsBox.Text ?? string.Empty;
                    if (denyTagsBox != null) workingConfig.DenyTags = denyTagsBox.Text ?? string.Empty;
                    if (stockQuotaBox != null) workingConfig.StockQuota = stockQuotaBox.Text ?? string.Empty;
                    isEditingTags = false;
                    SendConfigUpdate();
                    return true;
                }
            };
            applyActionBtn.TextBlock.AutoScaleHorizontal = true;

            autoZoneBtn = new GUIButton(new RectTransform(new Vector2(0.5f, 1f), actionRow.RectTransform), TextManager.Get("xe.bus.autozone").Fallback("Auto-Zone"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.tip.busautozone"),
                OnClicked = (_, _) =>
                {
                    if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return false; }
                    XeCommandBus.RequestAutoZoneBus(selectedEntityId, Character.Controlled, terminalId);
                    nextDirectoryPollTime = 0;
                    XeCommandBus.RequestGridDirectory(terminalId);
                    return true;
                }
            };
            autoZoneBtn.TextBlock.AutoScaleHorizontal = true;
        }

        private XeChipButton MakeRoleButton(GUILayoutGroup row, XeBusRole role, string textKey, string fallback)
        {
            return new XeChipButton(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get(textKey).Fallback(fallback).Value, XeIconId.Box, () =>
            {
                if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return false; }
                workingConfig.Role = role;
                SendConfigUpdate();
                RefreshEditorButtons(updateTags: false);
                return true;
            })
            {
                SelectedTone = XeBadgeTone.Active,
                ToolTip = TextManager.Get("xe.tip.busrole")
            };
        }

        private XeChipButton MakeModeButton(GUILayoutGroup row, XeAccessMode mode, string textKey, string fallback)
        {
            return new XeChipButton(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get(textKey).Fallback(fallback).Value, XeIconId.Shield, () =>
            {
                if (selectedEntityId == 0) { return false; }
                workingConfig.AccessMode = mode;
                SendConfigUpdate();
                RefreshEditorButtons(updateTags: false);
                return true;
            })
            {
                SelectedTone = XeBadgeTone.Ready,
                ToolTip = TextManager.Get("xe.tip.busaccess")
            };
        }

        private static bool HasWirelessNodes(XeNetGridDirectorySync dir)
        {
            return (dir.WirelessApIds != null && dir.WirelessApIds.Length > 0) ||
                   (dir.WirelessBridgeIds != null && dir.WirelessBridgeIds.Length > 0) ||
                   (dir.WirelessBridges != null && dir.WirelessBridges.Length > 0);
        }

        private void EnsureValidSelection()
        {
            if (!currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;

            if (selectedKind == SourceKind.Drive && selectedEntityId != 0 && TryFindDrive(dir, selectedEntityId, out _))
            {
                return;
            }
            if (selectedKind == SourceKind.Bus && selectedEntityId != 0 && TryFindBus(dir, selectedEntityId, out _))
            {
                return;
            }
            if (selectedKind == SourceKind.VirtualDebug && dir.VirtualContainerIds != null && dir.VirtualContainerIds.Length > 0)
            {
                return;
            }
            if (selectedKind == SourceKind.WirelessNodes && HasWirelessNodes(dir))
            {
                return;
            }

            if (dir.Drives != null && dir.Drives.Length > 0)
            {
                selectedKind = SourceKind.Drive;
                selectedEntityId = dir.Drives[0].DriveId;
                return;
            }
            if (dir.Buses != null && dir.Buses.Length > 0)
            {
                selectedKind = SourceKind.Bus;
                selectedEntityId = dir.Buses[0].BusId;
                return;
            }
            if (dir.VirtualContainerIds != null && dir.VirtualContainerIds.Length > 0)
            {
                selectedKind = SourceKind.VirtualDebug;
                selectedEntityId = 0;
                return;
            }
            if (HasWirelessNodes(dir))
            {
                selectedKind = SourceKind.WirelessNodes;
                selectedEntityId = 0;
                return;
            }

            selectedKind = SourceKind.None;
            selectedEntityId = 0;
        }

        private void RebuildSourceListIfChanged()
        {
            if (sourceListBox == null || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;
            string sig = ComputeDirectorySignature(dir);
            if (string.Equals(sig, lastDirectorySignature, StringComparison.Ordinal)) { return; }
            lastDirectorySignature = sig;

            sourceListBox.ClearChildren();
            int rowH = Math.Max(34, GUI.IntScale(40f));

            bool hasDrives = dir.Drives != null && dir.Drives.Length > 0;
            bool hasBuses = dir.Buses != null && dir.Buses.Length > 0;
            bool hasVirtual = dir.VirtualContainerIds != null && dir.VirtualContainerIds.Length > 0;
            bool hasWireless = HasWirelessNodes(dir);

            if (!hasDrives && !hasBuses && !hasVirtual && !hasWireless)
            {
                new GUITextBlock(new RectTransform(new Point(sourceListBox.Content.Rect.Width, rowH), sourceListBox.Content.RectTransform), TextManager.Get("xe.ui.nobuses").Fallback("No storage buses or drives in this grid"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
                {
                    CanBeFocused = false
                };
                return;
            }

            if (hasDrives)
            {
                string driveShort = TextManager.Get("entityname.xe_drive").Fallback("ME Drive").Value;
                for (int i = 0; i < dir.Drives!.Length; i++)
                {
                    var d = dir.Drives[i];
                    var rowFrame = new GUIFrame(new RectTransform(new Point(sourceListBox.Content.Rect.Width, rowH), sourceListBox.Content.RectTransform), "ListBoxElement")
                    {
                        UserData = new SourceSelection { Kind = SourceKind.Drive, EntityId = d.DriveId },
                        Selected = selectedKind == SourceKind.Drive && selectedEntityId == d.DriveId
                    };

                    string room = GetRoomName(d.DriveId);
                    int cellCount = d.Cells?.Length ?? 0;
                    string prioStr = $"P{d.Priority}";
                    string cntStr = $"{cellCount}/10";
                    new GUICustomComponent(new RectTransform(Vector2.One, rowFrame.RectTransform), (sb, comp) =>
                    {
                        DrawSourceListRow(sb, comp.Rect, XeIconId.Disc, XeBadgeTone.Info, $"{driveShort} · {room}", prioStr, null, XeBadgeTone.Info, cntStr);
                    }, null)
                    {
                        CanBeFocused = false
                    };
                }
            }

            if (hasBuses)
            {
                for (int i = 0; i < dir.Buses!.Length; i++)
                {
                    var b = dir.Buses[i];
                    var rowFrame = new GUIFrame(new RectTransform(new Point(sourceListBox.Content.Rect.Width, rowH), sourceListBox.Content.RectTransform), "ListBoxElement")
                    {
                        UserData = new SourceSelection { Kind = SourceKind.Bus, EntityId = b.BusId },
                        Selected = selectedKind == SourceKind.Bus && selectedEntityId == b.BusId
                    };

                    string room = GetRoomName(b.BusId);
                    int cabCount = b.LinkedContainerIds?.Length ?? 0;
                    var (roleShort, roleTone) = b.Role switch
                    {
                        XeBusRole.BufferIn => (TextManager.Get("xe.bus.role.bufferin").Fallback("Buffer").Value, XeBadgeTone.Updating),
                        XeBusRole.PickupOut => (TextManager.Get("xe.bus.role.pickupout").Fallback("Restock").Value, XeBadgeTone.Ready),
                        _ => (TextManager.Get("xe.bus.role.storage").Fallback("Storage").Value, XeBadgeTone.Active)
                    };
                    string prioStr = $"P{b.Priority}";
                    string cntStr = cabCount.ToString();
                    new GUICustomComponent(new RectTransform(Vector2.One, rowFrame.RectTransform), (sb, comp) =>
                    {
                        DrawSourceListRow(sb, comp.Rect, XeIconId.Box, XeBadgeTone.Active, room, prioStr, roleShort, roleTone, cntStr);
                    }, null)
                    {
                        CanBeFocused = false
                    };
                }
            }

            if (hasVirtual)
            {
                var virtualFrame = new GUIFrame(new RectTransform(new Point(sourceListBox.Content.Rect.Width, rowH), sourceListBox.Content.RectTransform), "ListBoxElement")
                {
                    UserData = new SourceSelection { Kind = SourceKind.VirtualDebug, EntityId = 0 },
                    Selected = selectedKind == SourceKind.VirtualDebug
                };
                string vTitle = TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted Ship Cabinets").Value;
                string vCnt = (dir.VirtualContainerIds?.Length ?? 0).ToString();
                new GUICustomComponent(new RectTransform(Vector2.One, virtualFrame.RectTransform), (sb, comp) =>
                {
                    DrawSourceListRow(sb, comp.Rect, XeIconId.Box, XeBadgeTone.Ready, vTitle, null, null, XeBadgeTone.Ready, vCnt);
                }, null)
                {
                    CanBeFocused = false
                };
            }

            if (hasWireless)
            {
                var wirelessFrame = new GUIFrame(new RectTransform(new Point(sourceListBox.Content.Rect.Width, rowH), sourceListBox.Content.RectTransform), "ListBoxElement")
                {
                    UserData = new SourceSelection { Kind = SourceKind.WirelessNodes, EntityId = 0 },
                    Selected = selectedKind == SourceKind.WirelessNodes
                };
                int wCount = (dir.WirelessApIds?.Length ?? 0) + Math.Max(dir.WirelessBridges?.Length ?? 0, dir.WirelessBridgeIds?.Length ?? 0);
                string wTitle = TextManager.GetWithVariable("xe.ui.controller.wirelessheader", "%1", wCount.ToString()).Fallback($"Online Wireless Nodes ({wCount})").Value;
                string wCnt = wCount.ToString();
                new GUICustomComponent(new RectTransform(Vector2.One, wirelessFrame.RectTransform), (sb, comp) =>
                {
                    DrawSourceListRow(sb, comp.Rect, XeIconId.Wifi, XeBadgeTone.Gold, wTitle, null, null, XeBadgeTone.Gold, wCnt);
                }, null)
                {
                    CanBeFocused = false
                };
            }
        }

        private static void DrawSourceListRow(
            SpriteBatch sb,
            Rectangle r,
            XeIconId icon,
            XeBadgeTone iconTone,
            string title,
            string? prioTag,
            string? roleTag,
            XeBadgeTone roleTone,
            string countText)
        {
            if (r.Width <= 24 || r.Height <= 10) { return; }
            var font = GUIStyle.SmallFont;
            var it = XeUiPalette.GetTone(iconTone);
            XeUiDraw.DrawIcon(sb, icon, new Rectangle(r.X + 8, r.Center.Y - 7, 14, 14), it.Icon);

            int rightX = r.Right - 8;
            if (!string.IsNullOrEmpty(countText))
            {
                int cw = font != null ? Math.Clamp((int)MathF.Ceiling(font.MeasureString(countText).X) + 10, 24, 52) : 28;
                var cRect = new Rectangle(rightX - cw, r.Center.Y - 9, cw, 18);
                XeUiDraw.DrawCountPill(sb, cRect, countText, XeUiPalette.SurfaceWell, XeUiPalette.BorderSubtle, XeUiPalette.TextBright, font);
                rightX = cRect.X - 5;
            }

            if (!string.IsNullOrEmpty(roleTag))
            {
                int rw = Math.Clamp(XeUiDraw.MeasureBadgeWidth(roleTag, hasIcon: false, font, padX: 6, height: 18), 38, Math.Max(38, r.Width / 3));
                var rRect = new Rectangle(rightX - rw, r.Center.Y - 9, rw, 18);
                XeUiDraw.DrawSemanticBadge(sb, rRect, roleTone, XeIconId.None, roleTag, font, pill: false);
                rightX = rRect.X - 4;
            }

            if (!string.IsNullOrEmpty(prioTag))
            {
                int pw = font != null ? Math.Clamp((int)MathF.Ceiling(font.MeasureString(prioTag).X) + 8, 22, 42) : 26;
                var pRect = new Rectangle(rightX - pw, r.Center.Y - 9, pw, 18);
                XeUiDraw.DrawCountPill(sb, pRect, prioTag, XeUiPalette.SurfaceControl, XeUiPalette.BorderDefault, XeUiPalette.TextNormal, font);
                rightX = pRect.X - 5;
            }

            int titleX = r.X + 27;
            int titleW = Math.Max(12, rightX - titleX);
            XeUiDraw.DrawFittedText(sb, font, title, new Rectangle(titleX, r.Y, titleW, r.Height), XeUiPalette.TextBright, Alignment.CenterLeft);
        }

        private bool OnSourceSelected(GUIComponent comp, object userData)
        {
            if (userData is SourceSelection sel)
            {
                selectedKind = sel.Kind;
                selectedEntityId = sel.EntityId;
                isEditingTags = false;
                RefreshRightPane(forceTagReset: true);
                return true;
            }
            return false;
        }

        private void RefreshRightPane(bool forceTagReset)
        {
            if (!currentDirectory.HasValue)
            {
                if (busEditorFrame != null) busEditorFrame.Visible = false;
                if (minimapWidget != null) minimapWidget.Visible = false;
                return;
            }

            var dir = currentDirectory.Value;
            if (selectedKind == SourceKind.VirtualDebug)
            {
                if (busEditorFrame != null) busEditorFrame.Visible = false;
                if (minimapWidget != null)
                {
                    minimapWidget.Visible = true;
                    UpdateMinimapForIds(dir.VirtualContainerIds, Color.Cyan);
                }
                if (editorHeaderLabel != null)
                {
                    editorHeaderLabel.Text = $"{TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted Ship Cabinets").Value} ({dir.VirtualContainerIds?.Length ?? 0})";
                    editorHeaderLabel.TextColor = Color.Cyan;
                }
                if (detailListHeaderLabel != null)
                {
                    detailListHeaderLabel.Text = TextManager.Get("xe.bus.linkedcabinets").Fallback("Linked Cabinets").Value;
                }
                RebuildCabinetListIfChanged(dir.VirtualContainerIds ?? Array.Empty<ushort>());
                return;
            }

            if (selectedKind == SourceKind.WirelessNodes)
            {
                if (busEditorFrame != null) busEditorFrame.Visible = false;
                var apIds = dir.WirelessApIds ?? Array.Empty<ushort>();
                var bridgeIds = dir.WirelessBridgeIds ?? Array.Empty<ushort>();
                var bridges = dir.WirelessBridges ?? Array.Empty<XeNetWirelessBridgeEntry>();
                if (minimapWidget != null)
                {
                    minimapWidget.Visible = true;
                    var nodeIds = new System.Collections.Generic.List<ushort>(apIds.Length + bridgeIds.Length);
                    nodeIds.AddRange(apIds);
                    for (int i = 0; i < bridges.Length; i++) { nodeIds.Add(bridges[i].BridgeId); }
                    if (bridges.Length == 0) { nodeIds.AddRange(bridgeIds); }
                    UpdateMinimapForIds(nodeIds.ToArray(), Color.LightGoldenrodYellow);
                }
                int wCount = apIds.Length + Math.Max(bridges.Length, bridgeIds.Length);
                string hdr = TextManager.GetWithVariable("xe.ui.controller.wirelessheader", "%1", wCount.ToString())
                    .Fallback($"Online Wireless Nodes ({wCount})").Value;
                if (editorHeaderLabel != null)
                {
                    editorHeaderLabel.Text = hdr;
                    editorHeaderLabel.TextColor = Color.LightGoldenrodYellow;
                }
                if (detailListHeaderLabel != null)
                {
                    detailListHeaderLabel.Text = hdr;
                }
                RebuildWirelessNodeListIfChanged(0, apIds, bridges, bridgeIds);
                return;
            }

            if (selectedKind == SourceKind.Drive && selectedEntityId != 0 && TryFindDrive(dir, selectedEntityId, out var drive))
            {
                if (minimapWidget != null) minimapWidget.Visible = false;
                if (busEditorFrame != null) busEditorFrame.Visible = true;
                if (prioRow != null) prioRow.Visible = true;
                if (roleRow != null) roleRow.Visible = false;
                if (modeRow != null) modeRow.Visible = true;
                if (allowRow != null) allowRow.Visible = true;
                if (denyRow != null) denyRow.Visible = true;
                if (quickTagsRow != null) quickTagsRow.Visible = true;
                if (supplyRow != null) supplyRow.Visible = false;
                if (applyActionBtn != null) applyActionBtn.Visible = true;
                if (autoZoneBtn != null) autoZoneBtn.Visible = false;
                if (allowTagsLabel != null) allowTagsLabel.Text = TextManager.Get("xe.bus.allowtags").Fallback("Allow Tags");
                if (denyTagsLabel != null) denyTagsLabel.Text = TextManager.Get("xe.bus.denytags").Fallback("Deny Tags");

                if (editorHeaderLabel != null)
                {
                    editorHeaderLabel.Text = $"{TextManager.Get("entityname.xe_drive").Fallback("ME Drive").Value} ({GetRoomName(drive.DriveId)})";
                    editorHeaderLabel.TextColor = Color.LightCyan;
                }
                if (detailListHeaderLabel != null)
                {
                    int cCount = drive.Cells?.Length ?? 0;
                    detailListHeaderLabel.Text = TextManager.GetWithVariable("xe.ui.drive.cellsheader", "%1", cCount.ToString())
                        .Fallback($"Inserted Cells ({cCount}/10)").Value;
                }

                if (forceTagReset || !isEditingTags)
                {
                    workingConfig = new XeBusConfig
                    {
                        Priority = drive.Priority,
                        Role = XeBusRole.Storage,
                        AccessMode = drive.AccessMode,
                        AllowTags = drive.AllowTags ?? string.Empty,
                        DenyTags = drive.DenyTags ?? string.Empty
                    };
                }

                RefreshEditorButtons(updateTags: forceTagReset || !isEditingTags);
                RefreshQuickTagChips();
                RebuildCellListIfChanged(drive.DriveId, drive.Cells ?? Array.Empty<XeNetCellSummary>());
                return;
            }

            if (selectedKind == SourceKind.Bus && selectedEntityId != 0 && TryFindBus(dir, selectedEntityId, out var bus))
            {
                if (minimapWidget != null) minimapWidget.Visible = false;
                if (busEditorFrame != null) busEditorFrame.Visible = true;
                if (prioRow != null) prioRow.Visible = true;
                if (roleRow != null) roleRow.Visible = true;
                if (modeRow != null) modeRow.Visible = true;
                if (allowRow != null) allowRow.Visible = true;
                if (denyRow != null) denyRow.Visible = true;
                if (quickTagsRow != null) quickTagsRow.Visible = true;
                if (supplyRow != null) supplyRow.Visible = true;
                if (applyActionBtn != null) applyActionBtn.Visible = true;
                if (autoZoneBtn != null) autoZoneBtn.Visible = true;
                if (allowTagsLabel != null) allowTagsLabel.Text = TextManager.Get("xe.bus.allowtags").Fallback("Allow Tags");
                if (denyTagsLabel != null) denyTagsLabel.Text = TextManager.Get("xe.bus.denytags").Fallback("Deny Tags");

                if (editorHeaderLabel != null)
                {
                    editorHeaderLabel.Text = $"{TextManager.Get("entityname.xe_storage_bus").Fallback("Storage Bus").Value} ({GetRoomName(bus.BusId)})";
                    editorHeaderLabel.TextColor = GUIStyle.TextColorBright;
                }
                if (detailListHeaderLabel != null)
                {
                    detailListHeaderLabel.Text = TextManager.Get("xe.bus.linkedcabinets").Fallback("Linked Cabinets").Value;
                }

                if (forceTagReset || !isEditingTags)
                {
                    workingConfig = new XeBusConfig
                    {
                        Priority = bus.Priority,
                        Role = bus.Role,
                        AccessMode = bus.AccessMode,
                        AllowTags = bus.AllowTags ?? string.Empty,
                        DenyTags = bus.DenyTags ?? string.Empty,
                        EvictEmptyItems = bus.EvictEmptyItems,
                        AutoCraftMissing = bus.AutoCraftMissing,
                        StockQuota = bus.StockQuota ?? string.Empty
                    };
                }

                RefreshEditorButtons(updateTags: forceTagReset || !isEditingTags);
                RefreshQuickTagChips();
                RebuildCabinetListIfChanged(bus.LinkedContainerIds ?? Array.Empty<ushort>());
                return;
            }

            if (busEditorFrame != null) busEditorFrame.Visible = false;
            if (minimapWidget != null)
            {
                minimapWidget.Visible = true;
                UpdateMinimapForIds(dir.VirtualContainerIds, Color.Cyan);
            }
            if (editorHeaderLabel != null)
            {
                editorHeaderLabel.Text = TextManager.Get("xe.ui.selectbusprompt").Fallback("Select a storage bus, drive, or cabinet group on the left");
                editorHeaderLabel.TextColor = GUIStyle.TextColorDim;
            }
            RebuildCabinetListIfChanged(Array.Empty<ushort>());
        }

        private void RefreshEditorButtons(bool updateTags)
        {
            if (priorityValueLabel != null) priorityValueLabel.Text = workingConfig.Priority.ToString();
            if (roleStorageBtn != null) roleStorageBtn.Selected = workingConfig.Role == XeBusRole.Storage;
            if (roleBufferInBtn != null) roleBufferInBtn.Selected = workingConfig.Role == XeBusRole.BufferIn;
            if (rolePickupOutBtn != null) rolePickupOutBtn.Selected = workingConfig.Role == XeBusRole.PickupOut;
            if (modeRwBtn != null) modeRwBtn.Selected = workingConfig.AccessMode == XeAccessMode.ReadWrite;
            if (modeRoBtn != null) modeRoBtn.Selected = workingConfig.AccessMode == XeAccessMode.ReadOnly;
            if (modeWoBtn != null) modeWoBtn.Selected = workingConfig.AccessMode == XeAccessMode.WriteOnly;
            if (evictEmptyToggle != null)
            {
                evictEmptyToggle.IsOn = workingConfig.EvictEmptyItems;
            }
            if (autoCraftMissingToggle != null)
            {
                autoCraftMissingToggle.Visible = workingConfig.Role == XeBusRole.PickupOut;
                autoCraftMissingToggle.IsOn = workingConfig.AutoCraftMissing;
            }

            if (updateTags)
            {
                if (allowTagsBox != null && allowTagsBox.Text != (workingConfig.AllowTags ?? string.Empty))
                {
                    allowTagsBox.Text = workingConfig.AllowTags ?? string.Empty;
                }
                if (denyTagsBox != null && denyTagsBox.Text != (workingConfig.DenyTags ?? string.Empty))
                {
                    denyTagsBox.Text = workingConfig.DenyTags ?? string.Empty;
                }
                if (stockQuotaBox != null && stockQuotaBox.Text != (workingConfig.StockQuota ?? string.Empty))
                {
                    stockQuotaBox.Text = workingConfig.StockQuota ?? string.Empty;
                }
            }
        }

        private void RebuildCabinetListIfChanged(ushort[] cabIds)
        {
            if (cabinetListBox == null) { return; }
            string prefix = selectedKind == SourceKind.VirtualDebug ? "V:" : $"B{selectedEntityId}:";
            string sig = prefix + string.Join(",", cabIds);
            if (string.Equals(sig, lastDetailSignature, StringComparison.Ordinal)) { return; }
            lastDetailSignature = sig;

            cabinetListBox.ClearChildren();
            locateButtons.Clear();
            if (emptyDetailLabel != null)
            {
                emptyDetailLabel.Text = TextManager.Get("xe.ui.bus.nolinks").Fallback("None").Value;
                emptyDetailLabel.Visible = cabIds.Length == 0;
            }
            if (cabIds.Length == 0) { return; }

            int rowH = Math.Max(28, GUI.IntScale(32f));
            for (int i = 0; i < cabIds.Length; i++)
            {
                ushort cabId = cabIds[i];
                var rowFrame = new GUIFrame(new RectTransform(new Point(cabinetListBox.Content.Rect.Width, rowH), cabinetListBox.Content.RectTransform), "ListBoxElement");
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };

                string text = FormatCabinetDisplay(cabId);
                new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), rowLayout.RectTransform), text, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                var locateChip = new XeChipButton(new RectTransform(new Vector2(0.24f, 1f), rowLayout.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate").Value, XeIconId.Eye, () =>
                {
                    LocateEntity(cabId);
                    return true;
                })
                {
                    ToolTip = TextManager.Get("xe.tip.locate")
                };
                XeCabinetLocatorOverlay.AttachHoldPan(locateChip.Button, () => cabId, () => text);
                locateButtons.Add((locateChip.Button, cabId));
            }
        }

        private void RebuildCellListIfChanged(ushort driveId, XeNetCellSummary[] cells)
        {
            if (cabinetListBox == null) { return; }
            var sb = new StringBuilder();
            sb.Append("D").Append(driveId).Append(':');
            for (int i = 0; i < cells.Length; i++)
            {
                var c = cells[i];
                sb.Append(c.CellId).Append('/').Append(c.UsedBytes).Append('/').Append(c.UsedTypes).Append('/').Append(c.StoredItemCount).Append(';');
            }
            string sig = sb.ToString();
            if (string.Equals(sig, lastDetailSignature, StringComparison.Ordinal)) { return; }
            lastDetailSignature = sig;

            cabinetListBox.ClearChildren();
            locateButtons.Clear();
            if (emptyDetailLabel != null)
            {
                emptyDetailLabel.Text = TextManager.Get("xe.ui.drive.empty").Fallback("No storage cells inserted").Value;
                emptyDetailLabel.Visible = cells.Length == 0;
            }
            if (cells.Length == 0) { return; }

            string bytesLabel = TextManager.Get("xe.ui.bytes").Fallback("Bytes").Value;
            string typesLabel = TextManager.Get("xe.ui.types").Fallback("Types").Value;
            int rowH = Math.Max(28, GUI.IntScale(32f));

            for (int i = 0; i < cells.Length; i++)
            {
                var cell = cells[i];
                var rowFrame = new GUIFrame(new RectTransform(new Point(cabinetListBox.Content.Rect.Width, rowH), cabinetListBox.Content.RectTransform), "ListBoxElement");
                string cellName = TextManager.Get("entityname." + cell.PrefabId.Value).Fallback(cell.PrefabId.Value).Value;
                float byteRatio = cell.MaxBytes > 0 ? Math.Clamp((float)cell.UsedBytes / cell.MaxBytes, 0f, 1f) : 0f;
                string byteLabel = $"{cell.UsedBytes}/{cell.MaxBytes} B";
                string typeLabel = $"{typesLabel}: {cell.UsedTypes}/{cell.MaxTypes}";
                string countLabel = $"×{cell.StoredItemCount}";
                Color fillClr = byteRatio >= 0.95f ? XeUiPalette.MeterRed : (byteRatio >= 0.80f ? XeUiPalette.MeterAmber : XeUiPalette.MeterGreen);

                new GUICustomComponent(new RectTransform(Vector2.One, rowFrame.RectTransform), (sb, comp) =>
                {
                    var r = comp.Rect;
                    if (r.Width <= 30 || r.Height <= 8) { return; }
                    var font = GUIStyle.SmallFont;
                    XeUiDraw.DrawIcon(sb, XeIconId.Disc, new Rectangle(r.X + 8, r.Center.Y - 7, 14, 14), XeUiPalette.GetTone(XeBadgeTone.Info).Icon);

                    int rightX = r.Right - 8;
                    int cntW = font != null ? Math.Clamp((int)MathF.Ceiling(font.MeasureString(countLabel).X) + 10, 28, 56) : 34;
                    var cntRect = new Rectangle(rightX - cntW, r.Center.Y - 9, cntW, 18);
                    XeUiDraw.DrawCountPill(sb, cntRect, countLabel, XeUiPalette.SurfaceWell, XeUiPalette.BorderSubtle, XeUiPalette.TextBright, font);
                    rightX = cntRect.X - 5;

                    int typeW = font != null ? Math.Clamp((int)MathF.Ceiling(font.MeasureString(typeLabel).X) + 10, 50, 96) : 64;
                    var typeRect = new Rectangle(rightX - typeW, r.Center.Y - 9, typeW, 18);
                    XeUiDraw.DrawCountPill(sb, typeRect, typeLabel, XeUiPalette.SurfaceControl, XeUiPalette.BorderSubtle, XeUiPalette.TextNormal, font);
                    rightX = typeRect.X - 6;

                    int meterW = Math.Clamp(r.Width / 4, 68, 128);
                    var meterRect = new Rectangle(rightX - meterW, r.Center.Y - 9, meterW, 18);
                    XeUiDraw.DrawStatMeter(sb, meterRect, byteRatio, fillClr, byteLabel, font: font);

                    int nameX = r.X + 27;
                    int nameW = Math.Max(14, meterRect.X - 6 - nameX);
                    XeUiDraw.DrawFittedText(sb, font, cellName, new Rectangle(nameX, r.Y, nameW, r.Height), XeUiPalette.TextBright, Alignment.CenterLeft);
                }, null)
                {
                    CanBeFocused = false
                };
            }
        }

        private void RebuildWirelessNodeListIfChanged(ushort controllerId, ushort[] apIds, XeNetWirelessBridgeEntry[] bridges, ushort[] fallbackBridgeIds)
        {
            if (cabinetListBox == null) { return; }

            var resolvedBridges = bridges.Length > 0 ? bridges : BuildFallbackBridgeEntries(fallbackBridgeIds);
            var sigSb = new StringBuilder();
            sigSb.Append('C').Append(controllerId).Append(':').Append(string.Join(",", apIds)).Append('|');
            for (int i = 0; i < resolvedBridges.Length; i++)
            {
                sigSb.Append(resolvedBridges[i].BridgeId).Append('#').Append(resolvedBridges[i].Channel).Append(',');
            }
            string sig = sigSb.ToString();
            if (string.Equals(sig, lastDetailSignature, StringComparison.Ordinal)) { return; }
            lastDetailSignature = sig;

            cabinetListBox.ClearChildren();
            locateButtons.Clear();
            int total = apIds.Length + resolvedBridges.Length;
            if (emptyDetailLabel != null)
            {
                emptyDetailLabel.Text = TextManager.Get("xe.ui.controller.nowireless").Fallback("No wireless access points or bridges online").Value;
                emptyDetailLabel.Visible = total == 0;
            }
            if (total == 0) { return; }

            int rowH = Math.Max(28, GUI.IntScale(32f));
            string apTitle = TextManager.Get("entityname.xe_wireless_ap").Fallback("Wireless AP").Value;
            string bridgeTitle = TextManager.Get("entityname.xe_wireless_bridge").Fallback("Wireless Bridge").Value;

            for (int i = 0; i < apIds.Length; i++)
            {
                AddWirelessDetailRow(apIds[i], $"{apTitle} [{GetRoomName(apIds[i])}]", Color.LightCyan, rowH);
            }
            for (int i = 0; i < resolvedBridges.Length; i++)
            {
                AddWirelessBridgeDetailRow(resolvedBridges[i], $"{bridgeTitle} [{GetRoomName(resolvedBridges[i].BridgeId)}]", rowH);
            }
        }

        private static XeNetWirelessBridgeEntry[] BuildFallbackBridgeEntries(ushort[] bridgeIds)
        {
            if (bridgeIds == null || bridgeIds.Length == 0)
            {
                return Array.Empty<XeNetWirelessBridgeEntry>();
            }
            var result = new XeNetWirelessBridgeEntry[bridgeIds.Length];
            for (int i = 0; i < bridgeIds.Length; i++)
            {
                ushort bId = bridgeIds[i];
                var bItem = Entity.FindEntityByID(bId) as Item;
                var bComp = bItem?.GetComponent<XeWirelessBridgeComponent>();
                result[i] = new XeNetWirelessBridgeEntry
                {
                    BridgeId = bId,
                    Channel = bComp?.Channel ?? 1
                };
            }
            return result;
        }

        private void AddWirelessBridgeDetailRow(XeNetWirelessBridgeEntry entry, string text, int rowH)
        {
            if (cabinetListBox == null) { return; }
            var rowFrame = new GUIFrame(new RectTransform(new Point(cabinetListBox.Content.Rect.Width, rowH), cabinetListBox.Content.RectTransform), "ListBoxElement");
            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.50f, 1f), rowLayout.RectTransform), text, Color.LightGoldenrodYellow, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            ushort capturedId = entry.BridgeId;
            int currentCh = entry.Channel;

            new GUIButton(new RectTransform(new Vector2(0.10f, 1f), rowLayout.RectTransform), "-", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    int nextCh = Math.Clamp(currentCh - 1, 1, 99);
                    XeCommandBus.RequestUpdateWirelessBridgeConfig(capturedId, nextCh, Character.Controlled, terminalId);
                    nextDirectoryPollTime = 0;
                    XeCommandBus.RequestGridDirectory(terminalId);
                    return true;
                }
            };

            new GUITextBlock(new RectTransform(new Vector2(0.14f, 1f), rowLayout.RectTransform), $"CH:{currentCh}", Color.LightGoldenrodYellow, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            new GUIButton(new RectTransform(new Vector2(0.10f, 1f), rowLayout.RectTransform), "+", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    int nextCh = Math.Clamp(currentCh + 1, 1, 99);
                    XeCommandBus.RequestUpdateWirelessBridgeConfig(capturedId, nextCh, Character.Controlled, terminalId);
                    nextDirectoryPollTime = 0;
                    XeCommandBus.RequestGridDirectory(terminalId);
                    return true;
                }
            };

            var locateBtn = new XeChipButton(new RectTransform(new Vector2(0.16f, 1f), rowLayout.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate").Value, XeIconId.Eye, () =>
            {
                LocateEntity(capturedId);
                return true;
            })
            {
                ToolTip = TextManager.Get("xe.tip.locate")
            };
            XeCabinetLocatorOverlay.AttachHoldPan(locateBtn.Button, () => capturedId, () => text);
            locateButtons.Add((locateBtn.Button, capturedId));
        }

        private void AddWirelessDetailRow(ushort entityId, string text, Color color, int rowH)
        {
            if (cabinetListBox == null) { return; }
            var rowFrame = new GUIFrame(new RectTransform(new Point(cabinetListBox.Content.Rect.Width, rowH), cabinetListBox.Content.RectTransform), "ListBoxElement");
            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), rowLayout.RectTransform), text, color, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var locateBtn = new XeChipButton(new RectTransform(new Vector2(0.24f, 1f), rowLayout.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate").Value, XeIconId.Eye, () =>
            {
                LocateEntity(entityId);
                return true;
            })
            {
                ToolTip = TextManager.Get("xe.tip.locate")
            };
            XeCabinetLocatorOverlay.AttachHoldPan(locateBtn.Button, () => entityId, () => text);
            locateButtons.Add((locateBtn.Button, entityId));
        }

        private void OpenOrManageEntity(ushort targetId)
        {
            if (targetId == 0) { return; }

            if (currentDirectory.HasValue)
            {
                var dir = currentDirectory.Value;
                if (TryFindDrive(dir, targetId, out _))
                {
                    selectedKind = SourceKind.Drive;
                    selectedEntityId = targetId;
                    lastDirectorySignature = string.Empty;
                    RebuildSourceListIfChanged();
                    RefreshRightPane(forceTagReset: true);
                    return;
                }
                if (TryFindBus(dir, targetId, out _))
                {
                    selectedKind = SourceKind.Bus;
                    selectedEntityId = targetId;
                    lastDirectorySignature = string.Empty;
                    RebuildSourceListIfChanged();
                    RefreshRightPane(forceTagReset: true);
                    return;
                }
            }

            if (Entity.FindEntityByID(targetId) is Item targetItem && !targetItem.Removed &&
                Character.Controlled is { } actor && !actor.Removed)
            {
                if (actor.CanInteractWith(targetItem))
                {
                    actor.SelectedItem = targetItem;
                }
                else
                {
                    LocateEntity(targetId);
                    TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Fail(XeResultCode.OutOfRange, "xe.result.outofrange"));
                }
            }
        }

        private void SendConfigUpdate()
        {
            if (selectedEntityId == 0) { return; }
            if (selectedKind == SourceKind.Drive)
            {
                XeCommandBus.RequestUpdateDriveConfig(selectedEntityId, new XeDriveConfig
                {
                    Priority = workingConfig.Priority,
                    AccessMode = workingConfig.AccessMode,
                    AllowTags = workingConfig.AllowTags ?? string.Empty,
                    DenyTags = workingConfig.DenyTags ?? string.Empty
                }, Character.Controlled, terminalId);
                nextDirectoryPollTime = 0;
                XeCommandBus.RequestGridDirectory(terminalId);
            }
            else if (selectedKind == SourceKind.Bus)
            {
                XeCommandBus.RequestUpdateBusConfig(selectedEntityId, workingConfig.Clone(), Character.Controlled, terminalId);
                nextDirectoryPollTime = 0;
                XeCommandBus.RequestGridDirectory(terminalId);
            }
        }

        private void LocateSelectedSource()
        {
            if (selectedKind == SourceKind.VirtualDebug && currentDirectory.HasValue)
            {
                var ids = currentDirectory.Value.VirtualContainerIds ?? Array.Empty<ushort>();
                if (ids.Length > 0)
                {
                    int cap = Math.Min(ids.Length, 8);
                    var subset = new ushort[cap];
                    Array.Copy(ids, subset, cap);
                    XeCabinetLocatorOverlay.Highlight(subset, TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted").Value);
                    TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(cap, "xe.msg.located"));
                    XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
                }
            }
            else if (selectedEntityId != 0)
            {
                LocateEntity(selectedEntityId);
            }
        }

        private void LocateEntity(ushort entityId)
        {
            if (entityId == 0) { return; }
            string label = Entity.FindEntityByID(entityId) is Item item && !item.Removed
                ? $"{item.Name} ({GetRoomName(entityId)})"
                : GetRoomName(entityId);
            XeCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
        }

        private void UpdateMinimapForIds(ushort[]? entityIds, Color color)
        {
            if (minimapWidget == null) { return; }
            var list = new System.Collections.Generic.List<XeMinimapBeacon>();
            if (entityIds != null)
            {
                for (int i = 0; i < entityIds.Length; i++)
                {
                    ushort id = entityIds[i];
                    if (id == 0) { continue; }
                    list.Add(new XeMinimapBeacon
                    {
                        EntityId = id,
                        Color = color,
                        Label = FormatCabinetDisplay(id)
                    });
                }
            }
            minimapWidget.SetBeacons(list);
        }

        private void ToggleQuickCategoryTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag) || selectedEntityId == 0) { return; }
            string current = quickTagAddsToDeny ? (workingConfig.DenyTags ?? string.Empty) : (workingConfig.AllowTags ?? string.Empty);
            var list = new System.Collections.Generic.List<string>(XePermissionGuard.ParseTagCsv(current));
            int idx = list.FindIndex(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) { list.RemoveAt(idx); } else { list.Add(tag); }
            string nextCsv = string.Join(", ", list);

            if (quickTagAddsToDeny)
            {
                workingConfig.DenyTags = nextCsv;
                if (denyTagsBox != null) { denyTagsBox.Text = nextCsv; }
            }
            else
            {
                workingConfig.AllowTags = nextCsv;
                if (allowTagsBox != null) { allowTagsBox.Text = nextCsv; }
            }
            isEditingTags = false;
            SendConfigUpdate();
            RefreshQuickTagChips();
        }

        private void RefreshQuickTagChips()
        {
            if (quickTagTargetBtn != null)
            {
                quickTagTargetBtn.Text = quickTagAddsToDeny
                    ? TextManager.Get("xe.bus.denytags").Fallback("Deny Tags")
                    : TextManager.Get("xe.bus.allowtags").Fallback("Allow Tags");
                quickTagTargetBtn.TextColor = quickTagAddsToDeny ? GUIStyle.Orange : Color.LightGreen;
            }

            string csv = quickTagAddsToDeny ? (workingConfig.DenyTags ?? string.Empty) : (workingConfig.AllowTags ?? string.Empty);
            var active = XePermissionGuard.ParseTagCsv(csv);
            for (int i = 0; i < quickCategoryButtons.Count; i++)
            {
                var (tag, btn) = quickCategoryButtons[i];
                bool on = false;
                for (int a = 0; a < active.Length; a++)
                {
                    if (string.Equals(active[a], tag, StringComparison.OrdinalIgnoreCase))
                    {
                        on = true;
                        break;
                    }
                }
                btn.Selected = on;
            }
        }

        private static bool TryFindBus(XeNetGridDirectorySync dir, ushort busId, out XeNetBusDirectoryEntry bus)
        {
            if (dir.Buses != null)
            {
                for (int i = 0; i < dir.Buses.Length; i++)
                {
                    if (dir.Buses[i].BusId == busId)
                    {
                        bus = dir.Buses[i];
                        return true;
                    }
                }
            }
            bus = default;
            return false;
        }

        private static bool TryFindDrive(XeNetGridDirectorySync dir, ushort driveId, out XeNetDriveDirectoryEntry drive)
        {
            if (dir.Drives != null)
            {
                for (int i = 0; i < dir.Drives.Length; i++)
                {
                    if (dir.Drives[i].DriveId == driveId)
                    {
                        drive = dir.Drives[i];
                        return true;
                    }
                }
            }
            drive = default;
            return false;
        }

        private static string GetRoomName(ushort entityId)
        {
            if (Entity.FindEntityByID(entityId) is Item item && !item.Removed && item.CurrentHull?.DisplayName != null)
            {
                return item.CurrentHull.DisplayName.Value;
            }
            return TextManager.Get("xe.ui.roomunknown").Fallback("Unknown Room").Value;
        }

        private static string FormatCabinetDisplay(ushort cabId)
        {
            if (Entity.FindEntityByID(cabId) is Item item && !item.Removed)
            {
                string room = item.CurrentHull?.DisplayName?.Value ?? TextManager.Get("xe.ui.roomunknown").Fallback("Unknown Room").Value;
                var inv = item.GetComponent<ItemContainer>()?.Inventory;
                if (inv != null)
                {
                    int cap = inv.Capacity;
                    int used = XenoEnergistics.Storage.XeStorageService.CountUsedSlots(inv);
                    return $"[{room}] {item.Name} ({used}/{cap})";
                }
                return $"[{room}] {item.Name}";
            }
            return TextManager.Get("xe.ui.roomunknown").Fallback("Unknown").Value;
        }

        private string ComputeDirectorySignature(XeNetGridDirectorySync dir)
        {
            var sb = new StringBuilder(160);
            sb.Append(dir.GridId).Append('|').Append(dir.IsDebugMode).Append('|');
            if (dir.WirelessApIds != null)
            {
                for (int i = 0; i < dir.WirelessApIds.Length; i++) { sb.Append("A").Append(dir.WirelessApIds[i]).Append(','); }
            }
            if (dir.WirelessBridges != null && dir.WirelessBridges.Length > 0)
            {
                for (int i = 0; i < dir.WirelessBridges.Length; i++) { sb.Append("W").Append(dir.WirelessBridges[i].BridgeId).Append('#').Append(dir.WirelessBridges[i].Channel).Append(','); }
            }
            else if (dir.WirelessBridgeIds != null)
            {
                for (int i = 0; i < dir.WirelessBridgeIds.Length; i++) { sb.Append("W").Append(dir.WirelessBridgeIds[i]).Append(','); }
            }
            sb.Append('|');
            if (dir.Drives != null)
            {
                for (int i = 0; i < dir.Drives.Length; i++)
                {
                    var d = dir.Drives[i];
                    sb.Append("D").Append(d.DriveId).Append(':').Append(d.Priority)
                      .Append(':').Append((int)d.AccessMode).Append(':').Append(d.AllowTags ?? "").Append(':').Append(d.DenyTags ?? "").Append('[');
                    if (d.Cells != null)
                    {
                        for (int c = 0; c < d.Cells.Length; c++)
                        {
                            var cell = d.Cells[c];
                            sb.Append(cell.CellId).Append('/').Append(cell.UsedBytes).Append('/').Append(cell.UsedTypes).Append('/').Append(cell.StoredItemCount).Append(',');
                        }
                    }
                    sb.Append("];");
                }
            }
            sb.Append('|');
            if (dir.Buses != null)
            {
                for (int i = 0; i < dir.Buses.Length; i++)
                {
                    var b = dir.Buses[i];
                    sb.Append(b.BusId).Append(':').Append(b.Priority).Append(':').Append((int)b.Role)
                      .Append(':').Append((int)b.AccessMode).Append(':').Append(b.AllowTags ?? "").Append(':').Append(b.DenyTags ?? "")
                      .Append(':').Append(b.EvictEmptyItems).Append(':').Append(b.AutoCraftMissing).Append(':').Append(b.StockQuota ?? "").Append('[');
                    if (b.LinkedContainerIds != null)
                    {
                        for (int j = 0; j < b.LinkedContainerIds.Length; j++)
                        {
                            if (j > 0) sb.Append(',');
                            sb.Append(b.LinkedContainerIds[j]);
                        }
                    }
                    sb.Append("];");
                }
            }
            sb.Append('|');
            if (dir.VirtualContainerIds != null)
            {
                for (int i = 0; i < dir.VirtualContainerIds.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(dir.VirtualContainerIds[i]);
                }
            }
            return sb.ToString();
        }
    }
}
#endif
