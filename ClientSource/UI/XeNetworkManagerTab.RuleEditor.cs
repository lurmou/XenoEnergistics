#if CLIENT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.Storage;

namespace XenoEnergistics.UI
{
    public sealed partial class XeNetworkManagerTab
    {
        private void SyncDriveUiFromWorking()
        {
            suppressControlEvents = true;
            try
            {
                if (drivePriorityLabel != null)
                {
                    drivePriorityLabel.Text = FormatPriorityBadge(workingDrive.Priority);
                }

                XeUiKit.SetIconButtonState(driveLockersFirstBtn, driveLockersFirstIcon, workingDrive.Priority < 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(driveBalancedBtn, driveBalancedIcon, workingDrive.Priority == 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(driveDisksFirstBtn, driveDisksFirstIcon, workingDrive.Priority > 0 && workingDrive.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);

                XeUiKit.SetIconButtonState(driveRwBtn, driveRwIcon, workingDrive.AccessMode != XeAccessMode.ReadOnly, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(driveRoBtn, driveRoIcon, workingDrive.AccessMode == XeAccessMode.ReadOnly, XeRuleIconHelper.GoldActive, XeRuleIconHelper.VanillaFramedIconNormal);

                if (driveAllowBox != null && !driveAllowBox.Selected)
                {
                    driveAllowBox.Text = workingDrive.AllowTags ?? string.Empty;
                }
                if (driveDenyBox != null && !driveDenyBox.Selected)
                {
                    driveDenyBox.Text = workingDrive.DenyTags ?? string.Empty;
                }

                UpdateChipHighlights(driveChips, workingDrive.AllowTags, workingDrive.DenyTags);
                RebuildFilterChipStrip(driveChipStrip, driveDropHintLabel, workingDrive.AllowTags, workingDrive.DenyTags, isBus: false, ref lastDriveChipSig);
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText(BuildDriveSummaryText(workingDrive));
                }
            }
            finally
            {
                suppressControlEvents = false;
            }
        }

        private void SyncBusUiFromWorking()
        {
            suppressControlEvents = true;
            try
            {
                XeUiKit.SetIconButtonState(busRoleStorageBtn, busRoleStorageIcon, workingBus.Role == XeBusRole.Storage, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busRoleBufferBtn, busRoleBufferIcon, workingBus.Role == XeBusRole.BufferIn, XeRuleIconHelper.AllowColor, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busRolePickupBtn, busRolePickupIcon, workingBus.Role == XeBusRole.PickupOut, XeRuleIconHelper.QuotaColor, XeRuleIconHelper.VanillaFramedIconNormal);

                if (busPriorityLabel != null)
                {
                    busPriorityLabel.Text = FormatPriorityBadge(workingBus.Priority);
                }

                bool showAccess = workingBus.Role == XeBusRole.Storage;
                if (busAccessDivider != null) { busAccessDivider.Visible = showAccess; busAccessDivider.IgnoreLayoutGroups = !showAccess; }
                if (busAccessLabel != null) { busAccessLabel.Visible = showAccess; busAccessLabel.IgnoreLayoutGroups = !showAccess; }
                if (busRwBtn != null) { busRwBtn.Visible = showAccess; busRwBtn.IgnoreLayoutGroups = !showAccess; }
                if (busRoBtn != null) { busRoBtn.Visible = showAccess; busRoBtn.IgnoreLayoutGroups = !showAccess; }
                if (busWoBtn != null) { busWoBtn.Visible = showAccess; busWoBtn.IgnoreLayoutGroups = !showAccess; }
                if (busAllowLockedBtn != null)
                {
                    var cabIc = !Authority.IsSingleplayer && selectedKind == SourceKind.Bus && selectedEntityId != 0
                        ? (Entity.FindEntityByID(selectedEntityId) as Item)?.GetComponent<ItemContainer>() : null;
                    bool showLock = cabIc != null && XePermissionGuard.HasJobOrNonPlainIdCardLock(cabIc);
                    busAllowLockedBtn.Visible = showLock;
                    busAllowLockedBtn.IgnoreLayoutGroups = !showLock;
                    if (showLock)
                    {
                        bool allowed = workingBus.AllowLockedAutomation;
                        bool canToggle = XePermissionGuard.CanAccessContainer(cabIc, Character.Controlled);
                        busAllowLockedBtn.Enabled = canToggle;
                        if (busAllowLockedIcon != null) { busAllowLockedIcon.Sprite = XeRuleIconHelper.GetLockIconSprite(!allowed); }
                        XeUiKit.SetIconButtonState(busAllowLockedBtn, busAllowLockedIcon, allowed, XeRuleIconHelper.AllowColor, XeUiPalette.StatusOrange);
                        string stateTxt = TextManager.Get(allowed ? "xe.bus.allowlocked.on" : "xe.bus.allowlocked.off").Fallback(allowed ? "Locked Auto: ON" : "Locked Auto: OFF").Value;
                        string tipTxt = TextManager.Get(canToggle ? "xe.bus.allowlocked.tip" : "xe.bus.allowlocked.denied").Fallback("Multiplayer only: allow automation on this job-locked cabinet").Value;
                        busAllowLockedBtn.ToolTip = $"{stateTxt}\n{tipTxt}";
                    }
                }
                busRoleRow?.Recalculate();

                XeUiKit.SetIconButtonState(busRwBtn, busRwIcon, workingBus.AccessMode == XeAccessMode.ReadWrite, XeRuleIconHelper.CyanActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busRoBtn, busRoIcon, workingBus.AccessMode == XeAccessMode.ReadOnly, XeRuleIconHelper.GoldActive, XeRuleIconHelper.VanillaFramedIconNormal);
                XeUiKit.SetIconButtonState(busWoBtn, busWoIcon, workingBus.AccessMode == XeAccessMode.WriteOnly, XeRuleIconHelper.AllowColor, XeRuleIconHelper.VanillaFramedIconNormal);
                if (busAutoReclaimTick != null) { busAutoReclaimTick.Selected = workingBus.AutoReclaimExcess; }
                if (busReclaimUnlistedTick != null) { busReclaimUnlistedTick.Selected = workingBus.ReclaimUnlisted; }
                if (busCellsOnlyTick != null) { busCellsOnlyTick.Selected = workingBus.RestockFromCellsOnly; }
                if (busAutoCraftTick != null) { busAutoCraftTick.Selected = workingBus.AutoCraftMissing; }

                bool isPickup = workingBus.Role == XeBusRole.PickupOut;
                if (busPickupFlagsRow != null)
                {
                    busPickupFlagsRow.Visible = isPickup;
                    busPickupFlagsRow.IgnoreLayoutGroups = !isPickup;
                }
                if (busAutoReclaimTick != null)
                {
                    busAutoReclaimTick.Enabled = isPickup;
                    busAutoReclaimTick.Visible = isPickup;
                    busAutoReclaimTick.IgnoreLayoutGroups = !isPickup;
                }
                if (busReclaimUnlistedTick != null)
                {
                    busReclaimUnlistedTick.Enabled = isPickup;
                    busReclaimUnlistedTick.Visible = isPickup;
                    busReclaimUnlistedTick.IgnoreLayoutGroups = !isPickup;
                }
                if (busCellsOnlyTick != null) { busCellsOnlyTick.Enabled = isPickup; }
                if (busPickupRow != null)
                {
                    busPickupRow.Visible = isPickup;
                    busPickupRow.IgnoreLayoutGroups = !isPickup;
                }
                if (busNonPickupHintRow != null)
                {
                    busNonPickupHintRow.Visible = !isPickup;
                    busNonPickupHintRow.IgnoreLayoutGroups = isPickup;
                }
                NormalizeConfigGroupRowSizes(isPickup);

                if (busAllowBox != null && !busAllowBox.Selected)
                {
                    busAllowBox.Text = workingBus.AllowTags ?? string.Empty;
                }
                if (busDenyBox != null && !busDenyBox.Selected)
                {
                    busDenyBox.Text = workingBus.DenyTags ?? string.Empty;
                }
                if (busStockQuotaBox != null && !busStockQuotaBox.Selected)
                {
                    busStockQuotaBox.Text = workingBus.StockQuota ?? string.Empty;
                }
                if (busKeepListBox != null && !busKeepListBox.Selected)
                {
                    busKeepListBox.Text = workingBus.KeepList ?? string.Empty;
                }
                if (busInvertKeepTick != null)
                {
                    busInvertKeepTick.Selected = workingBus.InvertKeepList;
                }

                UpdateChipHighlights(busChips, workingBus.AllowTags, workingBus.DenyTags);
                RebuildFilterChipStrip(busChipStrip, busDropHintLabel, workingBus.AllowTags, workingBus.DenyTags, isBus: true, ref lastBusChipSig);
                RebuildQuotaChipStrip(busContextChipStrip, busQuotaHintLabel, workingBus.StockQuota, ref lastBusContextChipSig);
                RebuildKeepChipStrip(busKeepChipStrip, busKeepHintLabel, workingBus.KeepList, ref lastBusKeepChipSig);
                if (configSummaryLabel != null)
                {
                    configSummaryLabel.SetRichText(BuildBusSummaryText(workingBus));
                }
                UpdateBusTagSourceBadge();
            }
            finally
            {
                suppressControlEvents = false;
            }
        }

        private void UpdateBusTagSourceBadge()
        {
            if (busTagSourceLabel == null) { return; }
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0)
            {
                busTagSourceLabel.Visible = false;
                busTagSourceLabel.IgnoreLayoutGroups = true;
                return;
            }

            string derived = Entity.FindEntityByID(selectedEntityId) is Item cabItem && !cabItem.Removed && cabItem.GetComponent<Barotrauma.Items.Components.ItemContainer>() is { } cont
                ? AutoZoningService.ComputeTagsFromVanillaContainerTags(cont) : string.Empty;
            string preview = XeRuleIconHelper.FormatTokenListLocalized(derived);
            bool hasPreview = !string.IsNullOrWhiteSpace(preview), hasCustomFilter = !string.IsNullOrWhiteSpace(workingBus.AllowTags) || !string.IsNullOrWhiteSpace(workingBus.DenyTags);
            string tip = hasPreview ? TextManager.GetWithVariable("xe.bus.tagsrc.tip", "%1", preview).Fallback($"Vanilla rules: {preview}").Value : string.Empty;

            if (hasCustomFilter)
            {
                busTagSourceLabel.Text = TextManager.Get("xe.bus.tagsrc.custom").Fallback("Custom").Value;
                busTagSourceLabel.TextColor = XeRuleIconHelper.GoldActive;
                busTagSourceLabel.ToolTip = tip;
            }
            else if (hasPreview)
            {
                busTagSourceLabel.Text = TextManager.Get("xe.bus.tagsrc.vanilla").Fallback("Vanilla").Value;
                busTagSourceLabel.TextColor = XeUiPalette.WithAlpha(XeUiPalette.AccentTeal, 235);
                busTagSourceLabel.ToolTip = tip;
            }
            else
            {
                busTagSourceLabel.Text = TextManager.Get("xe.bus.tagsrc.any").Fallback("Accept All").Value;
                busTagSourceLabel.TextColor = GUIStyle.TextColorDim;
                busTagSourceLabel.ToolTip = string.Empty;
            }
            if (busDropHintLabel != null)
            {
                busDropHintLabel.Text = TextManager.Get(hasPreview ? "xe.bus.filter.vanillahint" : "xe.bus.filter.vanillaany")
                    .Fallback(hasPreview ? "Following vanilla rules (click category or drop item to customize)" : "Generic fallback locker (click category or drop item to customize)").Value;
                busDropHintLabel.ToolTip = tip;
            }

            busTagSourceLabel.Visible = true;
            busTagSourceLabel.IgnoreLayoutGroups = false;
        }

        private static void UpdateChipHighlights(List<ChipControl> chips, string? allowRaw, string? denyRaw)
        {
            var allowSet = new HashSet<string>(XeTagFilter.ParseTokens(allowRaw), StringComparer.OrdinalIgnoreCase);
            var denySet = new HashSet<string>(XeTagFilter.ParseTokens(denyRaw), StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < chips.Count; i++)
            {
                var chip = chips[i];
                bool inAllow = allowSet.Contains(chip.Def.Tag);
                bool inDeny = denySet.Contains(chip.Def.Tag);
                int state = inDeny ? 2 : (inAllow ? 1 : 0);

                chip.Button.ToolTip = XeRuleIconHelper.FormatCategoryTooltip(chip.Def, state);
                if (state == 1)
                {
                    chip.Frame.OutlineColor = ChipAllowColor;
                    chip.Frame.Color = XeUiPalette.WithAlpha(XeUiPalette.SuccessBgDark, 238);
                    chip.Icon.Color = Color.White;
                }
                else if (state == 2)
                {
                    chip.Frame.OutlineColor = ChipDenyColor;
                    chip.Frame.Color = XeUiPalette.DangerBgDark;
                    chip.Icon.Color = XeUiPalette.TextDangerSoft;
                }
                else
                {
                    chip.Frame.OutlineColor = XeUiPalette.BorderTealStrong;
                    chip.Frame.Color = XeUiPalette.PanelElevated;
                    chip.Icon.Color = XeUiPalette.WithAlpha(XeUiPalette.TextSecondary, 232);
                }
            }
        }

        private void RebuildFilterChipStrip(GUIListBox? strip, GUITextBlock? hintLabel, string? allowRaw, string? denyRaw, bool isBus, ref string lastSig)
        {
            if (strip == null) { return; }
            string sig = $"{isBus}|{allowRaw ?? ""}|{denyRaw ?? ""}";
            if (string.Equals(sig, lastSig, StringComparison.Ordinal)) { return; }
            lastSig = sig;

            strip.ClearChildren();
            var allowTokens = XeTagFilter.ParseTokens(allowRaw);
            var denyTokens = XeTagFilter.ParseTokens(denyRaw);
            bool empty = allowTokens.Length == 0 && denyTokens.Length == 0;
            if (hintLabel != null) { hintLabel.Visible = empty; }
            if (empty) { return; }

            strip.UpdateDimensions();
            int size = XeRuleChipStrip.ComputeChipSize(strip, minPx: 32, maxPx: 44, verticalInsetPx: 6);
            for (int i = 0; i < allowTokens.Length; i++)
            {
                AddFilterChip(strip, size, allowTokens[i], isDeny: false, isBus);
            }
            for (int i = 0; i < denyTokens.Length; i++)
            {
                AddFilterChip(strip, size, denyTokens[i], isDeny: true, isBus);
            }
            XeUiKit.FlushListBox(strip, 0f);
        }

        private void AddFilterChip(GUIListBox strip, int size, string token, bool isDeny, bool isBus)
        {
            XeRuleChipStrip.AddFilterChip(
                strip,
                size,
                token,
                isDeny,
                isDeny ? ChipDenyColor : ChipAllowColor,
                onPrimaryClick: isExactPrefab =>
                {
                    if (PlayerInput.IsShiftDown())
                    {
                        RemoveFilterToken(token, isBus, isDeny);
                    }
                    else if (PlayerInput.IsCtrlDown())
                    {
                        if (isExactPrefab)
                        {
                            OpenTagSwapPopover(token, isBus, isDeny, PlayerInput.MousePosition);
                        }
                        else
                        {
                            RemoveFilterToken(token, isBus, isDeny);
                        }
                    }
                    else
                    {
                        FlipFilterToken(token, isBus, isDeny);
                    }
                });
        }

        private void RebuildQuotaChipStrip(GUIListBox? strip, GUITextBlock? hintLabel, string? quotaRaw, ref string lastSig)
        {
            if (strip == null) { return; }
            string sig = quotaRaw ?? string.Empty;
            if (string.Equals(sig, lastSig, StringComparison.Ordinal)) { return; }
            lastSig = sig;

            strip.ClearChildren();
            var parsed = XeTagFilter.ParseStockQuota(quotaRaw);
            bool empty = parsed.Length == 0;
            if (hintLabel != null) { hintLabel.Visible = empty; }
            if (empty) { return; }

            strip.UpdateDimensions();
            int size = XeRuleChipStrip.ComputeChipSize(strip, minPx: 32, maxPx: 44, verticalInsetPx: 6);
            for (int i = 0; i < parsed.Length; i++)
            {
                string id = parsed[i].Identifier.Value;
                int count = parsed[i].TargetCount;
                AddCountChip(strip, size, id, count, isQuota: true);
            }
            XeUiKit.FlushListBox(strip, 0f);
        }

        private void RebuildKeepChipStrip(GUIListBox? strip, GUITextBlock? hintLabel, string? keepRaw, ref string lastSig)
        {
            if (strip == null) { return; }
            string sig = keepRaw ?? string.Empty;
            if (string.Equals(sig, lastSig, StringComparison.Ordinal)) { return; }
            lastSig = sig;

            strip.ClearChildren();
            var parsed = XeTagFilter.ParseKeepList(keepRaw);
            bool empty = parsed.Length == 0;
            if (hintLabel != null) { hintLabel.Visible = empty; }
            if (empty) { return; }

            strip.UpdateDimensions();
            int size = XeRuleChipStrip.ComputeChipSize(strip, minPx: 32, maxPx: 44, verticalInsetPx: 6);
            for (int i = 0; i < parsed.Length; i++)
            {
                string token = parsed[i].Token;
                int maxCount = parsed[i].MaxCount;
                AddCountChip(strip, size, token, maxCount, isQuota: false);
            }
            XeUiKit.FlushListBox(strip, 0f);
        }

        private void AddCountChip(GUIListBox strip, int size, string token, int count, bool isQuota)
        {
            XeRuleChipStrip.AddCountChip(
                strip,
                size,
                token,
                count,
                isQuota,
                onPrimaryClick: () =>
                {
                    if (PlayerInput.IsShiftDown())
                    {
                        AdjustContextCount(token, 0, isQuota, remove: true);
                    }
                    else if (PlayerInput.IsCtrlDown())
                    {
                        AdjustContextCount(token, -1, isQuota, remove: false);
                    }
                    else
                    {
                        AdjustContextCount(token, 1, isQuota, remove: false);
                    }
                });
        }

        private void AdjustContextCount(string token, int delta, bool isQuota, bool remove)
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
            if (isQuota)
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseStockQuota(workingBus.StockQuota);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Identifier.Value, token, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].TargetCount; break; }
                }
                int next = remove ? 0 : Math.Max(0, cur + delta);
                workingBus.StockQuota = XeTagFilter.SetQuotaCount(workingBus.StockQuota, token, next);
            }
            else
            {
                int cur = 1;
                var parsed = XeTagFilter.ParseKeepList(workingBus.KeepList);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Token, token, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].MaxCount; break; }
                }
                int next = remove ? 0 : (cur == int.MaxValue ? (delta < 0 ? 1 : int.MaxValue) : Math.Max(0, cur + delta));
                workingBus.KeepList = XeTagFilter.SetKeepRuleCount(workingBus.KeepList, token, next);
            }
            CommitBusConfig();
        }

        private void ToggleQuickCategoryTag(string tag, bool isBus)
        {
            if (string.IsNullOrWhiteSpace(tag)) { return; }
            if (isBus)
            {
                XeTagFilter.CycleTokenThreeState(workingBus.AllowTags, workingBus.DenyTags, tag, out string newAllow, out string newDeny);
                workingBus.AllowTags = newAllow;
                workingBus.DenyTags = newDeny;
                CommitBusConfig();
            }
            else
            {
                XeTagFilter.CycleTokenThreeState(workingDrive.AllowTags, workingDrive.DenyTags, tag, out string newAllow, out string newDeny);
                workingDrive.AllowTags = newAllow;
                workingDrive.DenyTags = newDeny;
                CommitDriveConfig();
            }
        }

        private void FlipFilterToken(string token, bool isBus, bool currentlyDeny)
        {
            var allowList = new List<string>(XeTagFilter.ParseTokens(isBus ? workingBus.AllowTags : workingDrive.AllowTags));
            var denyList = new List<string>(XeTagFilter.ParseTokens(isBus ? workingBus.DenyTags : workingDrive.DenyTags));
            ApplyTagToggle(token, addToDeny: !currentlyDeny, allowList, denyList);
            if (isBus)
            {
                workingBus.AllowTags = string.Join(", ", allowList);
                workingBus.DenyTags = string.Join(", ", denyList);
                CommitBusConfig();
            }
            else
            {
                workingDrive.AllowTags = string.Join(", ", allowList);
                workingDrive.DenyTags = string.Join(", ", denyList);
                CommitDriveConfig();
            }
        }

        private void RemoveFilterToken(string token, bool isBus, bool fromDeny)
        {
            var list = new List<string>(XeTagFilter.ParseTokens(isBus ? (fromDeny ? workingBus.DenyTags : workingBus.AllowTags) : (fromDeny ? workingDrive.DenyTags : workingDrive.AllowTags)));
            int idx = FindTokenIndex(list, token);
            if (idx >= 0) { list.RemoveAt(idx); }
            string updated = string.Join(", ", list);
            if (isBus)
            {
                if (fromDeny) { workingBus.DenyTags = updated; } else { workingBus.AllowTags = updated; }
                CommitBusConfig();
            }
            else
            {
                if (fromDeny) { workingDrive.DenyTags = updated; } else { workingDrive.AllowTags = updated; }
                CommitDriveConfig();
            }
        }

        private void ReplaceFilterToken(string oldToken, string newToken, bool isBus, bool inDeny)
        {
            var list = new List<string>(XeTagFilter.ParseTokens(isBus ? (inDeny ? workingBus.DenyTags : workingBus.AllowTags) : (inDeny ? workingDrive.DenyTags : workingDrive.AllowTags)));
            int idx = FindTokenIndex(list, oldToken);
            if (idx >= 0) { list.RemoveAt(idx); }
            if (FindTokenIndex(list, newToken) < 0) { list.Add(newToken); }
            string updated = string.Join(", ", list);
            if (isBus)
            {
                if (inDeny) { workingBus.DenyTags = updated; } else { workingBus.AllowTags = updated; }
                CommitBusConfig();
            }
            else
            {
                if (inDeny) { workingDrive.DenyTags = updated; } else { workingDrive.AllowTags = updated; }
                CommitDriveConfig();
            }
        }

        private static void ApplyTagToggle(string tag, bool addToDeny, List<string> allowList, List<string> denyList)
        {
            var target = addToDeny ? denyList : allowList;
            var opposite = addToDeny ? allowList : denyList;

            int idx = FindTokenIndex(target, tag);
            if (idx >= 0)
            {
                target.RemoveAt(idx);
                return;
            }

            int oppIdx = FindTokenIndex(opposite, tag);
            if (oppIdx >= 0)
            {
                opposite.RemoveAt(oppIdx);
            }
            target.Add(tag);
        }

        private static int FindTokenIndex(List<string> tokens, string tag)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                if (string.Equals(tokens[i], tag, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        private void OnItemDroppedToTagPicker(Identifier itemId)
        {
            if (itemId.IsEmpty || !ItemPrefab.Prefabs.TryGet(itemId, out var prefab) || prefab == null)
            {
                return;
            }

            // Default to exact item ID match (user can Ctrl+Click chip anytime to swap to a broad tag)
            string exactId = prefab.Identifier.Value;
            if (selectedKind == SourceKind.Drive && selectedEntityId != 0)
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingDrive.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingDrive.DenyTags));
                int denyIdx = FindTokenIndex(denyList, exactId);
                if (denyIdx >= 0) { denyList.RemoveAt(denyIdx); }
                if (FindTokenIndex(allowList, exactId) < 0) { allowList.Add(exactId); }
                workingDrive.AllowTags = string.Join(", ", allowList);
                workingDrive.DenyTags = string.Join(", ", denyList);
                CommitDriveConfig();
            }
            else if (selectedKind == SourceKind.Bus && selectedEntityId != 0)
            {
                var allowList = new List<string>(XeTagFilter.ParseTokens(workingBus.AllowTags));
                var denyList = new List<string>(XeTagFilter.ParseTokens(workingBus.DenyTags));
                int denyIdx = FindTokenIndex(denyList, exactId);
                if (denyIdx >= 0) { denyList.RemoveAt(denyIdx); }
                if (FindTokenIndex(allowList, exactId) < 0) { allowList.Add(exactId); }
                workingBus.AllowTags = string.Join(", ", allowList);
                workingBus.DenyTags = string.Join(", ", denyList);
                CommitBusConfig();
            }
        }

        private void OnItemDroppedToContextStrip(Identifier itemId)
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0 || itemId.IsEmpty) { return; }
            string exactId = itemId.Value;
            if (workingBus.Role == XeBusRole.PickupOut)
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseStockQuota(workingBus.StockQuota);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Identifier.Value, exactId, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].TargetCount; break; }
                }
                workingBus.StockQuota = XeTagFilter.SetQuotaCount(workingBus.StockQuota, exactId, cur + 1);
            }
            else
            {
                int cur = 0;
                var parsed = XeTagFilter.ParseKeepList(workingBus.KeepList);
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (string.Equals(parsed[i].Token, exactId, StringComparison.OrdinalIgnoreCase)) { cur = parsed[i].MaxCount == int.MaxValue ? 1 : parsed[i].MaxCount; break; }
                }
                workingBus.KeepList = XeTagFilter.SetKeepRuleCount(workingBus.KeepList, exactId, cur + 1);
            }
            CommitBusConfig();
        }

        private void AdjustDrivePriority(int delta)
        {
            workingDrive.Priority = Math.Clamp(workingDrive.Priority + delta, -99, 99);
            CommitDriveConfig();
        }

        private void AdjustBusPriority(int delta)
        {
            workingBus.Priority = Math.Clamp(workingBus.Priority + delta, -99, 99);
            CommitBusConfig();
        }

        private void SetBusRole(XeBusRole role)
        {
            workingBus.Role = role;
            CommitBusConfig();
            if (configDrawerExpanded)
            {
                SyncConfigDrawerLayout();
                lastDetailsSignature = string.Empty;
                RebuildDetailsPane(force: true);
            }
        }

        private void SetBusAccess(XeAccessMode mode)
        {
            workingBus.AccessMode = mode;
            CommitBusConfig();
        }

        private void AdjustBridgeChannel(int delta)
        {
            if (selectedKind != SourceKind.WirelessBridge || selectedEntityId == 0) { return; }
            workingBridgeChannel = Math.Clamp(workingBridgeChannel + delta, 1, 99);
            if (bridgeChannelLabel != null) { bridgeChannelLabel.Text = FormatChannel(workingBridgeChannel); }
            XeCommandBus.RequestUpdateWirelessBridgeConfig(selectedEntityId, workingBridgeChannel, Character.Controlled, terminalId);
        }

        private void CommitDriveConfig(bool allowUndoToast = true)
        {
            if (selectedKind != SourceKind.Drive || selectedEntityId == 0) { return; }
            ushort targetDriveId = selectedEntityId;
            var prevDrive = committedDrive.Clone();
            SyncDriveUiFromWorking();
            committedDrive = workingDrive.Clone();
            XeCommandBus.RequestUpdateDriveConfig(targetDriveId, committedDrive, Character.Controlled, terminalId);
            RebuildLeftList(force: false);

            if (allowUndoToast && !string.Equals(prevDrive.ToSignature(), committedDrive.ToSignature(), StringComparison.Ordinal))
            {
                XeToastOverlay.Show(
                    TextManager.Get("xe.msg.driveupdated").Fallback("Drive rule updated").Value,
                    XeToastTone.Undoable,
                    undoAction: () =>
                    {
                        XeCommandBus.RequestUpdateDriveConfig(targetDriveId, prevDrive.Clone(), Character.Controlled, terminalId);
                        if (selectedKind == SourceKind.Drive && selectedEntityId == targetDriveId)
                        {
                            workingDrive = prevDrive.Clone();
                            committedDrive = prevDrive.Clone();
                            SyncDriveUiFromWorking();
                            RebuildLeftList(force: false);
                        }
                    });
            }
        }

        private void CommitBusConfig(bool allowUndoToast = true)
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
            ushort targetBusId = selectedEntityId;
            var prevBus = committedBus.Clone();
            SyncBusUiFromWorking();
            committedBus = workingBus.Clone();
            XeCommandBus.RequestUpdateBusConfig(targetBusId, committedBus, Character.Controlled, terminalId);
            RebuildLeftList(force: false);

            if (allowUndoToast && !string.Equals(prevBus.ToSignature(), committedBus.ToSignature(), StringComparison.Ordinal))
            {
                XeToastOverlay.Show(
                    TextManager.Get("xe.msg.busupdated").Fallback("Container rule updated").Value,
                    XeToastTone.Undoable,
                    undoAction: () =>
                    {
                        XeCommandBus.RequestUpdateBusConfig(targetBusId, prevBus.Clone(), Character.Controlled, terminalId);
                        if (selectedKind == SourceKind.Bus && selectedEntityId == targetBusId)
                        {
                            workingBus = prevBus.Clone();
                            committedBus = prevBus.Clone();
                            SyncBusUiFromWorking();
                            SyncConfigDrawerLayout();
                            RebuildLeftList(force: false);
                        }
                    });
            }
        }

        private void CopyQuotaFromSelectedBus()
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0 || !currentDirectory.HasValue) { return; }
            if (!FindBusEntry(currentDirectory.Value, selectedEntityId, out var bus)) { return; }
            ushort[] ids = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };
            string quota = XeTagFilter.BuildQuotaFromContainers(ids);
            workingBus.StockQuota = quota;
            if (busStockQuotaBox != null)
            {
                suppressControlEvents = true;
                busStockQuotaBox.Text = quota;
                suppressControlEvents = false;
            }
            CommitBusConfig();
        }

        private void UnlinkSelectedBus()
        {
            if (selectedKind != SourceKind.Bus || selectedEntityId == 0) { return; }
            ushort hostId = 0;
            if (Authority.IsServerAuthority && XeServices.Network != null && XeServices.Network.TryGetPrimaryHostForContainer(selectedEntityId, out ushort primaryHost))
            {
                hostId = primaryHost;
            }
            if (hostId == 0 && Authority.IsServerAuthority)
            {
                var hosts = XeServices.Network?.GetBusesForContainer(selectedEntityId);
                if (hosts != null && hosts.Count > 0) { hostId = hosts[0]; }
            }
            if (hostId == 0 && currentDirectory.HasValue && currentDirectory.Value.Controllers != null && currentDirectory.Value.Controllers.Length == 1)
            {
                hostId = currentDirectory.Value.Controllers[0].ControllerId;
            }
            if (hostId == 0) { return; }

            ushort unlinkedBusId = selectedEntityId;
            ushort capturedHostId = hostId;
            var prevBusCfg = committedBus.Clone();
            XeCommandBus.RequestUnlinkBus(capturedHostId, unlinkedBusId, Character.Controlled, terminalId);
            selectedKind = SourceKind.None;
            selectedEntityId = 0;
            lastAppliedControlSignature = string.Empty;
            SyncEditorVisibility();
            RebuildDetailsPane(force: true);
            RequestDirectory();

            XeToastOverlay.Show(
                TextManager.Get("xe.msg.unlinked").Fallback("Container unlinked").Value,
                XeToastTone.Undoable,
                undoAction: () =>
                {
                    XeCommandBus.RequestLinkBus(capturedHostId, unlinkedBusId, Character.Controlled, terminalId);
                    XeCommandBus.RequestUpdateBusConfig(unlinkedBusId, prevBusCfg.Clone(), Character.Controlled, terminalId);
                    RequestDirectory();
                });
        }

        private void LocateSelectedEntity()
        {
            if (selectedKind == SourceKind.Virtual && currentDirectory.HasValue)
            {
                var ids = currentDirectory.Value.VirtualContainerIds;
                if (ids != null && ids.Length > 0)
                {
                    int take = Math.Min(ids.Length, 16);
                    var subset = new ushort[take];
                    Array.Copy(ids, subset, take);
                    XeCabinetLocatorOverlay.Highlight(subset, TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted").Value);
                    XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
                }
                return;
            }

            if (selectedEntityId != 0)
            {
                LocateEntityById(selectedEntityId);
            }
        }
    }
}
#endif
