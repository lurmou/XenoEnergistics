#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Builds and synchronizes the Barotrauma GUI for XeStorageBusComponent.
    /// </summary>
    public sealed class XeStorageBusUiBuilder
    {
        private readonly ushort busId;
        private XeBusConfig workingConfig = new XeBusConfig();
        private ushort[] linkedContainerIds = Array.Empty<ushort>();

        private GUITextBlock? priorityValueLabel;
        private GUIButton? roleStorageBtn;
        private GUIButton? roleBufferInBtn;
        private GUIButton? rolePickupOutBtn;
        private GUIButton? modeRwBtn;
        private GUIButton? modeRoBtn;
        private GUIButton? modeWoBtn;
        private GUITextBox? allowTagsBox;
        private GUITextBox? denyTagsBox;
        private GUIButton? evictEmptyBtn;
        private GUIButton? autoCraftMissingBtn;
        private GUITextBox? stockQuotaBox;
        private GUITextBlock? linkedSummaryLabel;
        private GUITextBlock? feedbackLabel;
        private GUIFrame? ghostDropSlot;
        private GUITextBlock? ghostSlotLabel;
        private GUIButton? ghostTargetBtn;
        private GUILayoutGroup? ghostChipsRow;
        private bool ghostTargetDeny;
        private Identifier ghostPickedItemId = Identifier.Empty;

        private int lastSeenCacheVersion = -1;
        private bool isEditingTags;
        private double feedbackExpiresAt;

        public XeStorageBusUiBuilder(ushort busId)
        {
            this.busId = busId;
        }

        public void Build(GUIFrame rootFrame)
        {
            XeUiChromeHelper.ClearContentPreservingDragHandle(rootFrame);

            var outer = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.895f), rootFrame.RectTransform, Anchor.BottomCenter) { RelativeOffset = new Vector2(0f, 0.025f) }, isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.018f
            };

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), outer.RectTransform), TextManager.Get("xe.bus.title").Fallback("Storage Bus Configuration"), null, GUIStyle.SubHeadingFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            BuildPriorityRow(outer);
            BuildRoleRow(outer);
            BuildAccessModeRow(outer);
            BuildTagFilterRows(outer);
            BuildPickupSupplyRows(outer);
            BuildActionsAndSummary(outer);

            LoadInitialState();
            RefreshControls(updateTagTextBoxes: true);
        }

        private void BuildPriorityRow(GUILayoutGroup parent)
        {
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.1f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.35f, 1f), row.RectTransform), TextManager.Get("xe.bus.priority").Fallback("Priority"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            new GUIButton(new RectTransform(new Vector2(0.18f, 1f), row.RectTransform), "-", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    workingConfig.Priority -= 1;
                    SendConfigUpdate();
                    RefreshControls(updateTagTextBoxes: false);
                    return true;
                }
            };

            priorityValueLabel = new GUITextBlock(new RectTransform(new Vector2(0.29f, 1f), row.RectTransform), "0", GUIStyle.TextColorBright, GUIStyle.Font, Alignment.Center)
            {
                CanBeFocused = false
            };

            new GUIButton(new RectTransform(new Vector2(0.18f, 1f), row.RectTransform), "+", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    workingConfig.Priority += 1;
                    SendConfigUpdate();
                    RefreshControls(updateTagTextBoxes: false);
                    return true;
                }
            };
        }

        private void BuildRoleRow(GUILayoutGroup parent)
        {
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get("xe.bus.role").Fallback("Role"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            roleStorageBtn = MakeRoleButton(row, 0.25f, XeBusRole.Storage, "xe.bus.role.storage", "STORAGE");
            roleBufferInBtn = MakeRoleButton(row, 0.25f, XeBusRole.BufferIn, "xe.bus.role.bufferin", "BUFFER_IN");
            rolePickupOutBtn = MakeRoleButton(row, 0.25f, XeBusRole.PickupOut, "xe.bus.role.pickupout", "PICKUP_OUT");
        }

        private GUIButton MakeRoleButton(GUILayoutGroup row, float widthRatio, XeBusRole role, string textKey, string fallback)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(widthRatio, 1f), row.RectTransform), TextManager.Get(textKey).Fallback(fallback), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    workingConfig.Role = role;
                    SendConfigUpdate();
                    RefreshControls(updateTagTextBoxes: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private void BuildAccessModeRow(GUILayoutGroup parent)
        {
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), TextManager.Get("xe.bus.access").Fallback("Access"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            modeRwBtn = MakeModeButton(row, 0.25f, XeAccessMode.ReadWrite, "xe.bus.access.rw", "RW");
            modeRoBtn = MakeModeButton(row, 0.25f, XeAccessMode.ReadOnly, "xe.bus.access.ro", "RO");
            modeWoBtn = MakeModeButton(row, 0.25f, XeAccessMode.WriteOnly, "xe.bus.access.wo", "WO");
        }

        private GUIButton MakeModeButton(GUILayoutGroup row, float widthRatio, XeAccessMode mode, string textKey, string fallback)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(widthRatio, 1f), row.RectTransform), TextManager.Get(textKey).Fallback(fallback), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    workingConfig.AccessMode = mode;
                    SendConfigUpdate();
                    RefreshControls(updateTagTextBoxes: false);
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private void BuildTagFilterRows(GUILayoutGroup parent)
        {
            var allowRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), allowRow.RectTransform), TextManager.Get("xe.bus.allowtags").Fallback("Allow Tags"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            allowTagsBox = new GUITextBox(new RectTransform(new Vector2(0.72f, 1f), allowRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.bus.tagexpr.tip").Fallback("Supports comma/| (OR), & (AND), ! (NOT), parentheses")
            };
            allowTagsBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                workingConfig.AllowTags = text ?? string.Empty;
                return true;
            };
            allowTagsBox.OnEnterPressed += (_, text) =>
            {
                workingConfig.AllowTags = text ?? string.Empty;
                isEditingTags = false;
                SendConfigUpdate();
                return true;
            };

            var denyRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), denyRow.RectTransform), TextManager.Get("xe.bus.denytags").Fallback("Deny Tags"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            denyTagsBox = new GUITextBox(new RectTransform(new Vector2(0.72f, 1f), denyRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.bus.tagexpr.tip").Fallback("Supports comma/| (OR), & (AND), ! (NOT), parentheses")
            };
            denyTagsBox.OnTextChanged += (_, text) =>
            {
                isEditingTags = true;
                workingConfig.DenyTags = text ?? string.Empty;
                return true;
            };
            denyTagsBox.OnEnterPressed += (_, text) =>
            {
                workingConfig.DenyTags = text ?? string.Empty;
                isEditingTags = false;
                SendConfigUpdate();
                return true;
            };

            var ghostRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.085f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            ghostDropSlot = new GUIFrame(new RectTransform(new Vector2(0.30f, 1f), ghostRow.RectTransform), style: "InnerFrame")
            {
                Color = new Color(22, 36, 48, 210),
                OutlineColor = Color.Cyan * 0.6f
            };
            ghostSlotLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.90f), ghostDropSlot.RectTransform, Anchor.Center),
                TextManager.Get("xe.bus.ghosttags.hint").Fallback("Drop Item -> Pick Tag"),
                Color.LightCyan,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            ghostTargetBtn = new GUIButton(
                new RectTransform(new Vector2(0.14f, 1f), ghostRow.RectTransform),
                "+Allow",
                Alignment.Center,
                "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    ghostTargetDeny = !ghostTargetDeny;
                    if (ghostTargetBtn != null)
                    {
                        ghostTargetBtn.Text = ghostTargetDeny ? "+Deny" : "+Allow";
                    }
                    return true;
                }
            };
            ghostTargetBtn.TextBlock.AutoScaleHorizontal = true;

            ghostChipsRow = new GUILayoutGroup(new RectTransform(new Vector2(0.56f, 1f), ghostRow.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.015f
            };
        }

        private void BuildPickupSupplyRows(GUILayoutGroup parent)
        {
            var quotaRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.10f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), quotaRow.RectTransform), TextManager.Get("xe.bus.stockquota").Fallback("Supply Quota"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            stockQuotaBox = new GUITextBox(new RectTransform(new Vector2(0.54f, 1f), quotaRow.RectTransform), string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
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
                workingConfig.StockQuota = text ?? string.Empty;
                isEditingTags = false;
                SendConfigUpdate();
                return true;
            };

            var copyQuotaBtn = new GUIButton(new RectTransform(new Vector2(0.22f, 1f), quotaRow.RectTransform), TextManager.Get("xe.bus.copyquota").Fallback("From Cab"), Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.bus.copyquota.tip"),
                OnClicked = (_, _) =>
                {
                    string quota = BuildQuotaFromLinkedCabinets(linkedContainerIds);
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

            var evictRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.10f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            evictEmptyBtn = new GUIButton(new RectTransform(new Vector2(0.50f, 1f), evictRow.RectTransform), string.Empty, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    workingConfig.EvictEmptyItems = !workingConfig.EvictEmptyItems;
                    SendConfigUpdate();
                    RefreshControls(updateTagTextBoxes: false);
                    return true;
                }
            };
            evictEmptyBtn.TextBlock.AutoScaleHorizontal = true;

            autoCraftMissingBtn = new GUIButton(new RectTransform(new Vector2(0.50f, 1f), evictRow.RectTransform), string.Empty, Alignment.Center, "GUIButtonSmall")
            {
                ToolTip = TextManager.Get("xe.bus.autocraftmissing.tip"),
                OnClicked = (_, _) =>
                {
                    workingConfig.AutoCraftMissing = !workingConfig.AutoCraftMissing;
                    SendConfigUpdate();
                    RefreshControls(updateTagTextBoxes: false);
                    return true;
                }
            };
            autoCraftMissingBtn.TextBlock.AutoScaleHorizontal = true;
        }

        private void BuildActionsAndSummary(GUILayoutGroup parent)
        {
            var btnRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.10f), parent.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };

            var applyBtn = new GUIButton(new RectTransform(new Vector2(0.5f, 1f), btnRow.RectTransform), TextManager.Get("xe.bus.apply").Fallback("Apply"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (allowTagsBox != null) workingConfig.AllowTags = allowTagsBox.Text ?? string.Empty;
                    if (denyTagsBox != null) workingConfig.DenyTags = denyTagsBox.Text ?? string.Empty;
                    if (stockQuotaBox != null) workingConfig.StockQuota = stockQuotaBox.Text ?? string.Empty;
                    isEditingTags = false;
                    SendConfigUpdate();
                    return true;
                }
            };
            applyBtn.TextBlock.AutoScaleHorizontal = true;

            var autoZoneBtn = new GUIButton(new RectTransform(new Vector2(0.5f, 1f), btnRow.RectTransform), TextManager.Get("xe.bus.autozone").Fallback("Auto-Zone"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    XeCommandBus.RequestAutoZoneBus(busId, Character.Controlled);
                    return true;
                }
            };
            autoZoneBtn.TextBlock.AutoScaleHorizontal = true;

            linkedSummaryLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.16f), parent.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.TopLeft, wrap: true)
            {
                CanBeFocused = false
            };

            feedbackLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.09f), parent.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        public void SyncFromState()
        {
            UpdateGhostDropPicker();

            if (feedbackLabel != null && feedbackExpiresAt > 0 && Timing.TotalTime >= feedbackExpiresAt)
            {
                feedbackLabel.Text = string.Empty;
                feedbackExpiresAt = 0;
            }

            if (Authority.IsServerAuthority)
            {
                var cfg = XeServices.Storage?.GetBusConfig(busId);
                var links = XeServices.Network?.GetLinkedContainers(busId);
                bool changed = false;

                if (cfg != null && !isEditingTags && !ConfigsEqual(workingConfig, cfg))
                {
                    workingConfig = cfg.Clone();
                    changed = true;
                }

                if (links != null && !LinksEqual(linkedContainerIds, links))
                {
                    var arr = new ushort[links.Count];
                    for (int i = 0; i < links.Count; i++) arr[i] = links[i];
                    linkedContainerIds = arr;
                    changed = true;
                }

                if (changed)
                {
                    RefreshControls(updateTagTextBoxes: !isEditingTags);
                }
            }
            else if (ClientMessenger.TryGetCachedBusConfig(busId, out var cached) && cached.Version != lastSeenCacheVersion)
            {
                lastSeenCacheVersion = cached.Version;
                if (!isEditingTags)
                {
                    workingConfig = cached.Config.Clone();
                }
                linkedContainerIds = cached.LinkedContainerIds ?? Array.Empty<ushort>();
                RefreshControls(updateTagTextBoxes: !isEditingTags);
            }
        }

        public void SetFeedback(XeCommandResult result)
        {
            if (feedbackLabel == null)
            {
                return;
            }
            feedbackLabel.Text = TerminalViewModel.FormatFeedback(result);
            feedbackLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
            feedbackExpiresAt = Timing.TotalTime + 4.0;
        }

        private void LoadInitialState()
        {
            if (Authority.IsServerAuthority)
            {
                var cfg = XeServices.Storage?.GetBusConfig(busId);
                if (cfg != null)
                {
                    workingConfig = cfg.Clone();
                }
                var links = XeServices.Network?.GetLinkedContainers(busId);
                if (links != null)
                {
                    var arr = new ushort[links.Count];
                    for (int i = 0; i < links.Count; i++) arr[i] = links[i];
                    linkedContainerIds = arr;
                }
            }
            else if (ClientMessenger.TryGetCachedBusConfig(busId, out var cached))
            {
                lastSeenCacheVersion = cached.Version;
                workingConfig = cached.Config.Clone();
                linkedContainerIds = cached.LinkedContainerIds ?? Array.Empty<ushort>();
            }
            else
            {
                if (Entity.FindEntityByID(busId) is Item item &&
                    !item.Removed &&
                    item.GetComponent<XeStorageBusComponent>() is { } bus)
                {
                    workingConfig = bus.GetConfig();
                }

                var links = XeServices.Network?.GetLinkedContainers(busId);
                if (links != null && links.Count > 0)
                {
                    var arr = new ushort[links.Count];
                    for (int i = 0; i < links.Count; i++) arr[i] = links[i];
                    linkedContainerIds = arr;
                }
            }
        }

        private void SendConfigUpdate()
        {
            XeCommandBus.RequestUpdateBusConfig(busId, workingConfig.Clone(), Character.Controlled);
        }

        private void RefreshControls(bool updateTagTextBoxes)
        {
            if (priorityValueLabel != null)
            {
                priorityValueLabel.Text = workingConfig.Priority.ToString();
            }

            if (roleStorageBtn != null) roleStorageBtn.Selected = workingConfig.Role == XeBusRole.Storage;
            if (roleBufferInBtn != null) roleBufferInBtn.Selected = workingConfig.Role == XeBusRole.BufferIn;
            if (rolePickupOutBtn != null) rolePickupOutBtn.Selected = workingConfig.Role == XeBusRole.PickupOut;

            if (modeRwBtn != null) modeRwBtn.Selected = workingConfig.AccessMode == XeAccessMode.ReadWrite;
            if (modeRoBtn != null) modeRoBtn.Selected = workingConfig.AccessMode == XeAccessMode.ReadOnly;
            if (modeWoBtn != null) modeWoBtn.Selected = workingConfig.AccessMode == XeAccessMode.WriteOnly;

            if (evictEmptyBtn != null)
            {
                string state = workingConfig.EvictEmptyItems
                    ? TextManager.Get("xe.ui.on").Fallback("ON").Value
                    : TextManager.Get("xe.ui.off").Fallback("OFF").Value;
                evictEmptyBtn.Text = $"{TextManager.Get("xe.bus.evictempty").Fallback("Evict 0% Empty").Value}: {state}";
                evictEmptyBtn.Selected = workingConfig.EvictEmptyItems;
            }

            if (autoCraftMissingBtn != null)
            {
                autoCraftMissingBtn.Visible = workingConfig.Role == XeBusRole.PickupOut;
                autoCraftMissingBtn.Text = workingConfig.AutoCraftMissing
                    ? TextManager.Get("xe.bus.autocraftmissing.on").Fallback("Auto-Craft: ON").Value
                    : TextManager.Get("xe.bus.autocraftmissing.off").Fallback("Auto-Craft: OFF").Value;
                autoCraftMissingBtn.Selected = workingConfig.AutoCraftMissing;
            }

            if (updateTagTextBoxes)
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

            if (linkedSummaryLabel != null)
            {
                linkedSummaryLabel.Text = BuildLinkedSummaryText();
            }
        }

        private void UpdateGhostDropPicker()
        {
            if (ghostDropSlot == null || ghostDropSlot.Rect.Width <= 0 || ghostDropSlot.Rect.Height <= 0)
            {
                return;
            }

            if (XeDragDropBridge.IsDraggingValidItem)
            {
                XeDragDropBridge.SetActiveGhostDropZone(ghostDropSlot.Rect, OnGhostItemDropped);
                bool hover = XeDragDropBridge.IsMouseOverActiveGhostZone();
                ghostDropSlot.Color = hover ? new Color(35, 115, 130, 235) : new Color(25, 65, 85, 220);
                ghostDropSlot.OutlineColor = hover ? GUIStyle.Green : Color.Cyan;
                if (ghostSlotLabel != null)
                {
                    ghostSlotLabel.Text = hover
                        ? TextManager.Get("xe.display.picker.ghostrelease").Fallback("Release to Mark")
                        : TextManager.Get("xe.bus.ghosttags.hint").Fallback("Drop Item -> Pick Tag");
                }
            }
            else
            {
                ghostDropSlot.Color = new Color(22, 36, 48, 210);
                ghostDropSlot.OutlineColor = Color.Cyan * 0.55f;
                if (ghostSlotLabel != null && ghostPickedItemId.IsEmpty)
                {
                    ghostSlotLabel.Text = TextManager.Get("xe.bus.ghosttags.hint").Fallback("Drop Item -> Pick Tag");
                }
            }
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private void OnGhostItemDropped(Identifier itemId)
        {
            if (itemId.IsEmpty || ghostChipsRow == null) { return; }
            ghostPickedItemId = itemId;
            ghostChipsRow.ClearChildren();

            var chips = new List<string>(5) { itemId.Value };
            if (ItemPrefab.Prefabs.TryGet(itemId, out var prefab) && prefab != null)
            {
                if (ghostSlotLabel != null)
                {
                    ghostSlotLabel.Text = prefab.Name?.Value ?? itemId.Value;
                }

                string catStr = prefab.Category.ToString();
                if (!string.IsNullOrWhiteSpace(catStr))
                {
                    var catParts = catStr.Split(',', StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < catParts.Length && chips.Count < 4; i++)
                    {
                        string tok = catParts[i].Trim();
                        if (!string.IsNullOrEmpty(tok) && !ContainsIgnoreCase(chips, tok))
                        {
                            chips.Add(tok);
                        }
                    }
                }

                if (prefab.Tags != null)
                {
                    foreach (var tag in prefab.Tags)
                    {
                        if (chips.Count >= 5) { break; }
                        if (!tag.IsEmpty && !ContainsIgnoreCase(chips, tag.Value))
                        {
                            chips.Add(tag.Value);
                        }
                    }
                }
            }

            float w = 1f / Math.Max(1, chips.Count);
            for (int i = 0; i < chips.Count; i++)
            {
                string tok = chips[i];
                var btn = new GUIButton(new RectTransform(new Vector2(w, 1f), ghostChipsRow.RectTransform), tok, Alignment.Center, "GUIButtonSmall")
                {
                    ToolTip = tok,
                    OnClicked = (_, _) =>
                    {
                        AppendTokenToActiveTagBox(tok);
                        return true;
                    }
                };
                btn.TextBlock.AutoScaleHorizontal = true;
            }
        }

        private void AppendTokenToActiveTagBox(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) { return; }
            string current = (ghostTargetDeny ? workingConfig.DenyTags : workingConfig.AllowTags) ?? string.Empty;
            string trimmed = current.Trim();
            string updated = string.IsNullOrEmpty(trimmed) ? token : $"{trimmed}, {token}";
            if (ghostTargetDeny)
            {
                workingConfig.DenyTags = updated;
                if (denyTagsBox != null) { denyTagsBox.Text = updated; }
            }
            else
            {
                workingConfig.AllowTags = updated;
                if (allowTagsBox != null) { allowTagsBox.Text = updated; }
            }
            isEditingTags = false;
            SendConfigUpdate();
        }

        public static string BuildQuotaFromLinkedCabinets(IReadOnlyList<ushort>? containerIds)
        {
            if (containerIds == null || containerIds.Count == 0) { return string.Empty; }

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var fallbackAll = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < containerIds.Count; i++)
            {
                if (Entity.FindEntityByID(containerIds[i]) is not Item item || item.Removed) { continue; }
                var inv = item.GetComponent<ItemContainer>()?.Inventory;
                if (inv == null) { continue; }

                foreach (var it in inv.AllItems)
                {
                    if (it == null || it.Removed) { continue; }
                    string id = it.Prefab.Identifier.Value;
                    fallbackAll.TryGetValue(id, out int totalAll);
                    fallbackAll[id] = totalAll + 1;

                    if (it.MaxCondition > 0f && it.ConditionPercentage <= 0.01f) { continue; }
                    counts.TryGetValue(id, out int totalUsable);
                    counts[id] = totalUsable + 1;
                }
            }

            var source = counts.Count > 0 ? counts : fallbackAll;
            if (source.Count == 0) { return string.Empty; }

            var orderedKeys = new List<string>(source.Keys);
            orderedKeys.Sort(StringComparer.OrdinalIgnoreCase);

            var parts = new string[orderedKeys.Count];
            for (int i = 0; i < orderedKeys.Count; i++)
            {
                string key = orderedKeys[i];
                parts[i] = $"{key}:{source[key]}";
            }
            return string.Join(",", parts);
        }

        private string BuildLinkedSummaryText()
        {
            string header = TextManager.Get("xe.bus.linkedcabinets").Fallback("Linked Cabinets").Value;
            if (linkedContainerIds == null || linkedContainerIds.Length == 0)
            {
                string none = TextManager.Get("xe.ui.bus.nolinks").Fallback("None").Value;
                return $"{header}: 0 ({none})";
            }

            var names = new List<string>(Math.Min(4, linkedContainerIds.Length));
            for (int i = 0; i < linkedContainerIds.Length && i < 4; i++)
            {
                ushort id = linkedContainerIds[i];
                var entity = Entity.FindEntityByID(id) as Item;
                names.Add(entity != null ? $"{entity.Name}#{id}" : $"#{id}");
            }

            string suffix = linkedContainerIds.Length > 4 ? $", +{linkedContainerIds.Length - 4}" : string.Empty;
            return $"{header}: {linkedContainerIds.Length} [{string.Join(", ", names)}{suffix}]";
        }

        private static bool ConfigsEqual(XeBusConfig a, XeBusConfig b)
        {
            return a.Priority == b.Priority &&
                   a.Role == b.Role &&
                   a.AccessMode == b.AccessMode &&
                   a.EvictEmptyItems == b.EvictEmptyItems &&
                   a.AutoCraftMissing == b.AutoCraftMissing &&
                   string.Equals(a.AllowTags ?? string.Empty, b.AllowTags ?? string.Empty, StringComparison.Ordinal) &&
                   string.Equals(a.DenyTags ?? string.Empty, b.DenyTags ?? string.Empty, StringComparison.Ordinal) &&
                   string.Equals(a.StockQuota ?? string.Empty, b.StockQuota ?? string.Empty, StringComparison.Ordinal);
        }

        private static bool LinksEqual(ushort[] a, IReadOnlyList<ushort> b)
        {
            if (a.Length != b.Count)
            {
                return false;
            }
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }
            return true;
        }
    }
}
#endif
