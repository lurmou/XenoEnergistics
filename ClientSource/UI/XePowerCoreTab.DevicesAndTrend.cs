#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Dedicated terminal tab ("Power &amp; Core") combining:
    /// - Energy Matrix gauge &amp; drive-containing-cell locator (Click + Hold-to-Pan)
    /// - Native 90s 3-curve oscilloscope trend graph with status headline
    /// - Unified Core &amp; Wireless Power Card (Mk tier, wireless load/cap, UPS, mode/reserve/charge/delay, visual Crew &amp; Job permissions)
    /// - Filterable Wireless Ship Power Grid device manager with wired-pending detection &amp; Hold-to-Pan locate
    /// </summary>
    public sealed partial class XePowerCoreTab
    {

        private void RefreshControllerSection(XeControllerComponent? ctrl, XeSubPowerGridSnapshot wpSnap, bool forceSyncControls)
        {
            if (ctrl?.Item == null || ctrl.Item.Removed)
            {
                loadedCtrlId = 0;
                if (ctrlTitleLabel != null)
                {
                    ctrlTitleLabel.Text = TextManager.Get("xe.power.nocontroller").Fallback("No Controller").Value;
                    ctrlTitleLabel.TextColor = GUIStyle.TextColorDim;
                }
                if (ctrlWirelessCapLabel != null) { ctrlWirelessCapLabel.Text = string.Empty; }
                if (ctrlUpsLabel != null) { ctrlUpsLabel.Text = string.Empty; }
                return;
            }

            ushort ctrlId = ctrl.Item.ID;
            if (ctrlTitleLabel != null)
            {
                string tierText = TextManager.GetWithVariable("xe.power.tier", "%1", ctrl.EffectiveCoreTier.ToString())
                    .Fallback($"Core Mk.{ctrl.EffectiveCoreTier}").Value;
                var modules = new System.Collections.Generic.List<string>(3);
                if (ctrl.HasWirelessPowerModule) { modules.Add(TextManager.Get("xe.power.modules.power").Fallback("Power Card").Value); }
                if (ctrl.HasWirelessApModule) { modules.Add(TextManager.Get("xe.power.modules.ap").Fallback("Access Card").Value); }
                if (ctrl.HasWirelessBridgeModule) { modules.Add(TextManager.Get("xe.power.modules.bridge").Fallback("Bridge Card").Value); }
                string modBadge = modules.Count > 0 ? $"  {string.Join("/", modules)}" : string.Empty;
                ctrlTitleLabel.Text = $"{tierText} ({GetRoomName(ctrlId)}){modBadge}";
                ctrlTitleLabel.TextColor = Color.LightGoldenrodYellow;
            }

            if (ctrlWirelessCapLabel != null)
            {
                if (!ctrl.IsWirelessPowerUnlocked)
                {
                    ctrlWirelessCapLabel.Text = TextManager.Get("xe.power.modules.powermissing").Fallback("Power Card Missing (XE-only)").Value;
                    ctrlWirelessCapLabel.TextColor = GUIStyle.Orange;
                    ctrlWirelessCapLabel.ToolTip = TextManager.Get("xe.msg.needwirelesspowercard");
                }
                else
                {
                    float capKw = (wpSnap.WirelessCapacityWatts > 0f ? wpSnap.WirelessCapacityWatts : ctrl.EffectiveMaxWirelessWatts) / 1000f;
                    float loadKw = wpSnap.TotalDemandWatts / 1000f;
                    ctrlWirelessCapLabel.Text = TextManager.GetWithVariables("xe.power.wirelesscap", ("%1", $"{loadKw:0.0}"), ("%2", $"{capKw:0.0}"))
                        .Fallback($"Wireless: {loadKw:0.0}/{capKw:0.0} kW").Value;
                    ctrlWirelessCapLabel.TextColor = (capKw > 0f && loadKw > capKw) ? GUIStyle.Orange : Color.LightCyan;
                    ctrlWirelessCapLabel.ToolTip = string.Empty;
                }
            }

            if (ctrlUpsLabel != null)
            {
                Item? bat = FindControllerBattery(ctrl.Item);
                if (bat == null)
                {
                    ctrlUpsLabel.Text = TextManager.Get("xe.power.ups.none").Fallback("No UPS Battery").Value;
                    ctrlUpsLabel.TextColor = new Color(165, 182, 188, 255);
                }
                else
                {
                    string pct = $"{Math.Clamp(bat.ConditionPercentage, 0f, 100f):0}";
                    if (ctrl.IsOnEmergencyUps)
                    {
                        ctrlUpsLabel.Text = TextManager.GetWithVariable("xe.power.ups.active", "%1", pct).Fallback($"UPS ACTIVE ({pct}%)").Value;
                        ctrlUpsLabel.TextColor = GUIStyle.Orange;
                    }
                    else
                    {
                        ctrlUpsLabel.Text = TextManager.GetWithVariable("xe.power.ups.ready", "%1", pct).Fallback($"UPS Ready ({pct}%)").Value;
                        ctrlUpsLabel.TextColor = GUIStyle.Green;
                    }
                }
            }

            bool ctrlChanged = loadedCtrlId != ctrlId;
            if (ctrlChanged || forceSyncControls)
            {
                loadedCtrlId = ctrlId;
                workingRestartDelay = Math.Clamp(ctrl.RestartDelaySeconds, 0f, 30f);
                workingStorageTags = ctrl.StorageIdTags ?? string.Empty;
                workingAdminTags = ctrl.AdminIdTags ?? string.Empty;
                workingCraftTags = ctrl.CraftIdTags ?? string.Empty;

                if (Authority.IsServerAuthority && currentDirectory.HasValue && currentDirectory.Value.Controllers != null)
                {
                    for (int i = 0; i < currentDirectory.Value.Controllers.Length; i++)
                    {
                        if (currentDirectory.Value.Controllers[i].ControllerId == ctrlId)
                        {
                            var dirEntry = currentDirectory.Value.Controllers[i];
                            workingRestartDelay = Math.Clamp(dirEntry.RestartDelaySeconds, 0f, 30f);
                            workingStorageTags = dirEntry.StorageIdTags ?? string.Empty;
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

            if (storagePermSummaryLabel != null)
            {
                storagePermSummaryLabel.Text = FormatPermissionSummary(workingStorageTags);
                storagePermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingStorageTags) ? XeUiPalette.TextMutedGray : Color.LightCyan;
            }
            if (adminPermSummaryLabel != null)
            {
                adminPermSummaryLabel.Text = FormatPermissionSummary(workingAdminTags);
                adminPermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingAdminTags) ? XeUiPalette.TextMutedGray : Color.LightCyan;
            }
            if (craftPermSummaryLabel != null)
            {
                craftPermSummaryLabel.Text = FormatPermissionSummary(workingCraftTags);
                craftPermSummaryLabel.TextColor = string.IsNullOrWhiteSpace(workingCraftTags) ? XeUiPalette.TextMutedGray : Color.LightCyan;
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
                    display.Add(ResolveJobDisplayName(t));
                }
            }
            return string.Join(", ", display);
        }

        private static string ResolveJobDisplayName(string jobId)
        {
            if (string.IsNullOrWhiteSpace(jobId)) { return string.Empty; }
            if (JobPrefab.Prefabs.TryGet(new Identifier(jobId), out var jp) && !string.IsNullOrWhiteSpace(jp.Name.Value))
            {
                return jp.Name.Value;
            }
            string jobKey = "jobname." + jobId.ToLowerInvariant();
            string localized = TextManager.Get(jobKey).Value;
            return !string.IsNullOrWhiteSpace(localized) && localized != jobKey ? localized : jobId;
        }

        private void RebuildJobChipsIfChanged()
        {
            if (jobListBox == null) { return; }

            var discovered = new List<(string JobId, JobPrefab? Prefab, string DisplayName)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Canonical vanilla 6 jobs first
            for (int i = 0; i < PreferredVanillaJobOrder.Length; i++)
            {
                string id = PreferredVanillaJobOrder[i];
                if (JobPrefab.Prefabs.TryGet(new Identifier(id), out var jp))
                {
                    if (seen.Add(jp.Identifier.Value))
                    {
                        discovered.Add((jp.Identifier.Value, jp, ResolveJobDisplayName(jp.Identifier.Value)));
                    }
                }
                else if (seen.Add(id))
                {
                    discovered.Add((id, null, ResolveJobDisplayName(id)));
                }
            }

            // 2. All non-hidden modded jobs registered in JobPrefab.Prefabs
            var extraJobs = new List<(string JobId, JobPrefab Prefab, string DisplayName)>();
            foreach (var jp in JobPrefab.Prefabs)
            {
                if (jp == null || jp.Identifier.IsEmpty || jp.HiddenJob) { continue; }
                string id = jp.Identifier.Value;
                if (seen.Add(id))
                {
                    extraJobs.Add((id, jp, ResolveJobDisplayName(id)));
                }
            }
            extraJobs.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            for (int i = 0; i < extraJobs.Count; i++)
            {
                discovered.Add(extraJobs[i]);
            }

            // 3. Any live player-team crew job (even if marked hidden by a custom mod), excluding outpost/NPC jobs
            CharacterTeamType effectiveTeam = SubmarineBoundaryGuard.ResolveEffectivePlayerTeam(Character.Controlled);
            if (Character.CharacterList != null)
            {
                foreach (var c in Character.CharacterList)
                {
                    if (c == null || c.Removed || !c.IsOnPlayerTeam || !XePermissionGuard.IsSameTeamForGridAccess(c.TeamID, effectiveTeam)) { continue; }
                    var jp = c.Info?.Job?.Prefab;
                    if (jp == null || jp.Identifier.IsEmpty) { continue; }
                    if (seen.Add(jp.Identifier.Value))
                    {
                        discovered.Add((jp.Identifier.Value, jp, ResolveJobDisplayName(jp.Identifier.Value)));
                    }
                }
            }

            var sigSb = new StringBuilder(discovered.Count * 16);
            for (int i = 0; i < discovered.Count; i++)
            {
                sigSb.Append(discovered[i].JobId).Append('|');
            }
            string sig = sigSb.ToString();
            if (string.Equals(sig, lastJobsSignature, StringComparison.Ordinal)) { return; }
            lastJobsSignature = sig;

            jobListBox.ClearChildren();
            jobChipTicks.Clear();

            int rowW = Math.Max(180, jobListBox.Content.Rect.Width - 2);
            int rowH = Math.Max(32, GUI.IntScale(34f));
            const int cols = 3;
            for (int rowStart = 0; rowStart < discovered.Count; rowStart += cols)
            {
                var rowGroup = new GUILayoutGroup(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform, isFixedSize: true), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.015f
                };
                for (int col = 0; col < cols; col++)
                {
                    int idx = rowStart + col;
                    if (idx >= discovered.Count)
                    {
                        new GUIFrame(new RectTransform(new Vector2(1f / cols, 1f), rowGroup.RectTransform), style: null)
                        {
                            Color = Color.Transparent,
                            CanBeFocused = false
                        };
                        continue;
                    }

                    var (jobId, jobPrefab, displayName) = discovered[idx];
                    var chipCard = new GUIFrame(new RectTransform(new Vector2(1f / cols, 1f), rowGroup.RectTransform), "ListBoxElement")
                    {
                        Color = new Color(210, 235, 240, 110),
                        CanBeFocused = false
                    };
                    var chipLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.84f), chipCard.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                    {
                        Stretch = true,
                        RelativeSpacing = 0.04f
                    };
                    var jobSprite = jobPrefab?.Icon ?? jobPrefab?.IconSmall;
                    if (jobSprite != null)
                    {
                        new GUIImage(new RectTransform(new Vector2(0.82f, 0.82f), chipLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), jobSprite, scaleToFit: true)
                        {
                            Color = jobPrefab!.UIColor,
                            CanBeFocused = false
                        };
                    }
                    var jTick = new GUITickBox(new RectTransform(new Vector2(0.80f, 1f), chipLayout.RectTransform), displayName, GUIStyle.SmallFont)
                    {
                        OnSelected = _ =>
                        {
                            ToggleTokenInActiveSlot(jobId);
                            SyncPermissionPickerButtons();
                            return true;
                        }
                    };
                    jTick.TextBlock.AutoScaleHorizontal = true;
                    jobChipTicks.Add((jobId, jTick));
                }
            }
            XeUiKit.FlushListBox(jobListBox, 0f);
        }

        private void OpenPermissionPicker(int slot)
        {
            CloseRoomPickerPopover();
            CloseCoreSettingsOverlay();
            CloseBulkActionPopover();
            activePermSlot = slot;
            isEditingTags = false;
            if (permOverlayBackdrop != null) { permOverlayBackdrop.Visible = true; }
            if (permPickerTitleLabel != null)
            {
                permPickerTitleLabel.Text = slot switch
                {
                    1 => TextManager.Get("xe.ui.controller.admintags").Fallback("Manage Auth"),
                    3 => TextManager.Get("xe.ui.controller.storagetags").Fallback("Storage Auth"),
                    _ => TextManager.Get("xe.ui.controller.crafttags").Fallback("Craft Auth")
                };
            }
            lastJobsSignature = string.Empty;
            lastCrewSignature = string.Empty;
            RebuildJobChipsIfChanged();
            RebuildCrewChipsIfChanged();
            SyncPermissionPickerButtons(skipTextbox: false);
            XeUiKit.FlushLayout(permOverlayBackdrop, commitVisible: true);
        }

        private void ClosePermissionPicker()
        {
            activePermSlot = 0;
            isEditingTags = false;
            if (permOverlayBackdrop != null) { permOverlayBackdrop.Visible = false; }
            RefreshLive(forceSyncControls: false);
        }

        private string GetActiveSlotTags() => activePermSlot switch
        {
            1 => workingAdminTags,
            3 => workingStorageTags,
            _ => workingCraftTags
        };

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
            else if (activePermSlot == 3)
            {
                workingStorageTags = value ?? string.Empty;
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
                    if (c.TeamID == CharacterTeamType.None || (team != CharacterTeamType.None && c.TeamID != team)) { continue; }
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
            string sig = crew.Count == 0 ? "__EMPTY__" : sb.ToString();
            if (string.Equals(sig, lastCrewSignature, StringComparison.Ordinal)) { return; }
            lastCrewSignature = sig;

            crewListBox.ClearChildren();
            if (crewEmptyLabel != null)
            {
                crewEmptyLabel.Visible = crew.Count == 0;
            }
            if (crew.Count == 0)
            {
                return;
            }

            int rowH = Math.Max(30, GUI.IntScale(32f));
            for (int i = 0; i < crew.Count; i++)
            {
                var member = crew[i];
                string charToken = XePermissionGuard.FormatCharacterToken(member.Name);
                var jobPrefab = member.Info?.Job?.Prefab;
                string jobId = jobPrefab?.Identifier.Value ?? string.Empty;
                string jobName = ResolveJobDisplayName(jobId);
                string baseLabel = string.IsNullOrWhiteSpace(jobName) ? member.Name : $"{member.Name} ({jobName})";

                var crewRow = new GUIFrame(new RectTransform(new Point(Math.Max(140, crewListBox.Content.Rect.Width), rowH), crewListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = new Color(210, 235, 240, 110),
                    UserData = charToken,
                    CanBeFocused = false
                };
                var crewLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.84f), crewRow.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.025f
                };
                var jobSprite = jobPrefab?.Icon ?? jobPrefab?.IconSmall;
                if (jobSprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.82f, 0.82f), crewLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), jobSprite, scaleToFit: true)
                    {
                        Color = jobPrefab!.UIColor,
                        CanBeFocused = false
                    };
                }
                var cTick = new GUITickBox(new RectTransform(new Vector2(0.90f, 1f), crewLayout.RectTransform), baseLabel, GUIStyle.SmallFont)
                {
                    UserData = charToken,
                    OnSelected = _ =>
                    {
                        ToggleTokenInActiveSlot(charToken);
                        SyncPermissionPickerButtons();
                        return true;
                    }
                };
                cTick.TextBlock.AutoScaleHorizontal = true;
            }
            XeUiKit.FlushListBox(crewListBox, 0f);
        }

        private void SyncPermissionPickerButtons(bool skipTextbox = false)
        {
            string csv = GetActiveSlotTags();
            var parsed = XePermissionGuard.ParseTagCsv(csv);
            bool isOpenAll = parsed.Length == 0;
            if (permOpenAllTick != null)
            {
                permOpenAllTick.SetSelected(isOpenAll, callOnSelected: false);
                permOpenAllTick.TextBlock.OverrideTextColor(isOpenAll ? GUIStyle.Green : GUIStyle.TextColorNormal);
            }

            for (int i = 0; i < jobChipTicks.Count; i++)
            {
                var (jobId, tick) = jobChipTicks[i];
                bool selected = parsed.Any(t => string.Equals(t, jobId, StringComparison.OrdinalIgnoreCase));
                tick.SetSelected(selected, callOnSelected: false);
                tick.TextBlock.OverrideTextColor(selected ? GUIStyle.Green : GUIStyle.TextColorNormal);
            }

            if (crewListBox != null)
            {
                foreach (var child in crewListBox.Content.Children)
                {
                    GUITickBox? cTick = child as GUITickBox
                        ?? child.FindChild(c => c is GUITickBox, recursive: true) as GUITickBox;
                    if (cTick != null && cTick.UserData is string charToken)
                    {
                        bool selected = parsed.Any(t => string.Equals(t, charToken, StringComparison.OrdinalIgnoreCase));
                        cTick.SetSelected(selected, callOnSelected: false);
                        cTick.TextBlock.OverrideTextColor(selected ? GUIStyle.Green : GUIStyle.TextColorNormal);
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
            UpdateRoomPickerBeacons(subId);

            var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
            var filtered = new List<(XeWirelessPowerEntry Entry, Item? DevItem, string RoomName, float Kw, bool Unwired)>(enrolled.Count);

            bool hasQuery = !string.IsNullOrEmpty(deviceSearchQuery);
            bool hasRoomFilter = !string.IsNullOrEmpty(deviceRoomFilter);

            for (int i = 0; i < enrolled.Count; i++)
            {
                var entry = enrolled[i];
                if (tierFilter >= 0 && (int)entry.Tier != tierFilter) { continue; }
                var dev = Entity.FindEntityByID(entry.EntityId) as Item;
                string roomName = GetRoomName(entry.EntityId);
                if (hasRoomFilter && !string.Equals(roomName, deviceRoomFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (hasQuery)
                {
                    string name = dev != null && !dev.Removed ? dev.Name : string.Empty;
                    string idStr = dev?.Prefab?.Identifier.Value ?? string.Empty;
                    string combinedName = string.IsNullOrEmpty(roomName) ? name : $"{name} {roomName}";
                    bool matches = XeSearchMatcher.Matches(deviceSearchQuery, combinedName, idStr);
                    if (!matches) { continue; }
                }
                float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev) / 1000f;
                bool unwired = XeWirelessPowerGridService.HasUnwiredSupply(dev);
                filtered.Add((entry, dev, roomName, kw, unwired));
            }

            // Stable sort: unwired (wireless active/standby) > still wired directly, then tier, then EntityId.
            // Keeps rows stationary even when pumps/engines toggle on and off so hover & clicks never jump.
            filtered.Sort((a, b) =>
            {
                int unwiredCmp = (a.Unwired ? 0 : 1).CompareTo(b.Unwired ? 0 : 1);
                if (unwiredCmp != 0) { return unwiredCmp; }
                int tierCmp = ((int)a.Entry.Tier).CompareTo((int)b.Entry.Tier);
                if (tierCmp != 0) { return tierCmp; }
                return a.Entry.EntityId.CompareTo(b.Entry.EntityId);
            });

            int rowW = Math.Max(180, deviceListBox.Content.Rect.Width - 2);
            var structSb = new StringBuilder(filtered.Count * 10 + 32);
            structSb.Append(subId).Append('|').Append(tierFilter)
                    .Append('|').Append(deviceSearchQuery)
                    .Append('|').Append(deviceRoomFilter)
                    .Append('|').Append(rowW).Append('|');

            var sigSb = new StringBuilder(filtered.Count * 16 + 32);
            sigSb.Append(structSb);
            for (int i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                structSb.Append(r.Entry.EntityId).Append(':').Append((int)r.Entry.Tier).Append(';');
                sigSb.Append(r.Entry.EntityId).Append(':').Append((int)r.Entry.Tier)
                     .Append(':').Append(r.Kw.ToString("0.0"))
                     .Append(':').Append(r.Unwired ? 'U' : 'W').Append(';');
            }

            XePowerTelemetry.ComputeSubFixedXeNodeBreakdown(subId, out float cW, out float dW, out float mW, out float dpW, out float apW, out int xeNodeCount);
            float xeTotalW = cW + dW + mW + dpW + apW;
            sigSb.Append("|XN:").Append(xeNodesExpanded ? '1' : '0').Append(':').Append(xeNodeCount).Append(':').Append((int)xeTotalW);
            structSb.Append("|XN:").Append(xeNodesExpanded ? '1' : '0').Append(':').Append(xeNodeCount > 0 ? '1' : '0');
            string sig = sigSb.ToString();
            if (string.Equals(sig, lastDeviceListSignature, StringComparison.Ordinal)) { return; }
            lastDeviceListSignature = sig;

            if (emptyDeviceLabel != null)
            {
                emptyDeviceLabel.Visible = filtered.Count == 0 && xeNodeCount == 0;
            }

            string structSig = structSb.ToString();
            if (string.Equals(structSig, lastDeviceStructureSignature, StringComparison.Ordinal) &&
                deviceRowCache.Count == filtered.Count)
            {
                for (int i = 0; i < filtered.Count; i++)
                {
                    var (entry, _, room, kw, unwired) = filtered[i];
                    var row = deviceRowCache[i];
                    ResolveDeviceRowVisuals(entry, room, kw, unwired, out string statusText, out Color nameColor, out Color subColor, out LocalizedString? rowTooltip, out string lampStyle, out bool lampLit, out string tierLbl, out Color tierClr);
                    row.CurrentTier = entry.Tier;
                    XeUiKit.ApplyLampStyle(row.Lamp, lampStyle, lampLit);
                    row.TitleBlock.TextColor = nameColor;
                    row.SubBlock.Text = $"{room}  {statusText}";
                    row.SubBlock.TextColor = subColor;
                    LocalizedString rowTip = rowTooltip ?? string.Empty;
                    XeUiKit.SetClippedRowToolTip(row.TitleBlock, deviceListBox, rowTip);
                    XeUiKit.SetClippedRowToolTip(row.SubBlock, deviceListBox, rowTip);
                    XeUiKit.SetClippedRowToolTip(row.Lamp, deviceListBox, rowTip);
                    ApplyPrioritySegmentVisuals(row, entry.Tier);
                }
                return;
            }

            lastDeviceStructureSignature = structSig;
            float prevScroll = deviceListBox.BarScroll;
            deviceListBox.ClearChildren();
            deviceRowCache.Clear();
            locateButtons.Clear();

            int rowH = Math.Max(42, GUI.IntScale(44f));
            for (int i = 0; i < filtered.Count; i++)
            {
                var (entry, devItem, room, kw, unwired) = filtered[i];
                ushort devId = entry.EntityId;
                string devName = devItem != null && !devItem.Removed
                    ? devItem.Name
                    : TextManager.Get("xe.ui.unknownitem").Fallback("Device").Value;

                ResolveDeviceRowVisuals(entry, room, kw, unwired, out string statusText, out Color nameColor, out Color subColor, out LocalizedString? rowTooltip, out string devLampStyle, out bool lampLit, out _, out _);

                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), deviceListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = XeUiPalette.BorderSubtle
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.012f
                };

                var devLamp = new GUITickBox(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, devLampStyle)
                {
                    Selected = lampLit
                };
                XeUiKit.MakeReadOnlyLamp(devLamp);

                var devSprite = devItem?.Prefab?.InventoryIcon ?? devItem?.Prefab?.Sprite;
                if (devSprite != null && XeRuleIconHelper.IsSpriteDrawable(devSprite))
                {
                    Color spriteClr = devItem!.Prefab.InventoryIcon != null
                        ? devItem.Prefab.InventoryIconColor
                        : devItem.Prefab.SpriteColor;
                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), devSprite, scaleToFit: true)
                    {
                        Color = spriteClr,
                        CanBeFocused = false
                    };
                }

                var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(0.39f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };
                var titleBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.56f), infoCol.RectTransform), devName, nameColor, GUIStyle.Font, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true
                };
                var subBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.42f), infoCol.RectTransform), $"{room}  {statusText}", subColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true
                };
                if (rowTooltip != null)
                {
                    XeUiKit.SetClippedRowToolTip(titleBlock, deviceListBox, rowTooltip);
                    XeUiKit.SetClippedRowToolTip(subBlock, deviceListBox, rowTooltip);
                    XeUiKit.SetClippedRowToolTip(devLamp, deviceListBox, rowTooltip);
                }

                var rowRefs = new DeviceRowRefs
                {
                    EntityId = devId,
                    Lamp = devLamp,
                    TitleBlock = titleBlock,
                    SubBlock = subBlock,
                    CurrentTier = entry.Tier
                };

                var segGroup = new GUILayoutGroup(new RectTransform(new Vector2(0.30f, 0.78f), rowLayout.RectTransform, Anchor.CenterLeft), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    AbsoluteSpacing = 2
                };
                rowRefs.CritBtn = CreatePrioritySegmentButton(segGroup, XePowerPriorityTier.Critical, "xe.wpower.tier.critical", "CRIT", "xe.wpower.tier.critical.tip", "Load-sheds LAST", devId, rowRefs);
                rowRefs.StdBtn = CreatePrioritySegmentButton(segGroup, XePowerPriorityTier.Standard, "xe.wpower.tier.standard", "STD", "xe.wpower.tier.standard.tip", "Load-sheds second", devId, rowRefs);
                rowRefs.LowBtn = CreatePrioritySegmentButton(segGroup, XePowerPriorityTier.Low, "xe.wpower.tier.low", "LOW", "xe.wpower.tier.low.tip", "Load-sheds FIRST to save power", devId, rowRefs);
                ApplyPrioritySegmentVisuals(rowRefs, entry.Tier);
                deviceRowCache.Add(rowRefs);

                var locateBtn = XeUiKit.IconButton(
                    new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                    TextManager.Get("xe.tip.locate"),
                    () => LocateEntity(devId),
                    out _,
                    XeRuleIconHelper.VanillaIconNormal,
                    iconScale: 0.76f);
                XeCabinetLocatorOverlay.AttachHoldPan(locateBtn, () => devId, () => $"{devName} ({room})");
                locateButtons.Add((locateBtn, devId));

                var unenrollBtn = new GUIButton(new RectTransform(new Vector2(0.68f, 0.68f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton")
                {
                    OnClicked = (_, _) =>
                    {
                        ushort srcId = ResolveCommandSourceEntityId();
                        XePowerPriorityTier prevTier = rowRefs.CurrentTier;
                        XeCommandBus.RequestWirelessPowerAction(srcId, devId, XeWirelessPowerAction.UnenrollDevice, prevTier, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        XeToastOverlay.SuppressNextServerOkEcho();
                        XeToastOverlay.Show(
                            TextManager.GetWithVariable("xe.power.dev.unenrolled.toast", "%1", devName)
                                .Fallback($"Removed {devName}").Value,
                            XeToastTone.Undoable,
                            () =>
                            {
                                XeCommandBus.RequestWirelessPowerAction(srcId, devId, XeWirelessPowerAction.EnrollDevice, prevTier, Character.Controlled, terminalId);
                                lastDeviceListSignature = string.Empty;
                            });
                        return true;
                    }
                };
                XeUiKit.SetClippedRowToolTip(unenrollBtn, deviceListBox, TextManager.Get("xe.power.dev.unenroll.tip").Fallback("Remove from wireless power"));
            }

            // Read-only collapsible summary of XE built-in auto-powered nodes (host/drive/machines/displays).
            AppendXeBuiltInNodesSection(subId, rowW, rowH);

            XeUiKit.FlushListBox(deviceListBox, prevScroll);
        }

        private GUIButton CreatePrioritySegmentButton(
            GUILayoutGroup parent,
            XePowerPriorityTier tier,
            string labelKey,
            string labelFallback,
            string tipKey,
            string tipFallback,
            ushort devId,
            DeviceRowRefs rowRefs)
        {
            var btn = new GUIButton(
                new RectTransform(new Vector2(0.32f, 1f), parent.RectTransform),
                TextManager.Get(labelKey).Fallback(labelFallback),
                Alignment.Center,
                "GUIButtonSmallFreeScale")
            {
                OnClicked = (_, _) =>
                {
                    if (rowRefs.CurrentTier == tier) { return true; }
                    rowRefs.CurrentTier = tier;
                    ApplyPrioritySegmentVisuals(rowRefs, tier);
                    XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.CycleTier, tier, Character.Controlled, terminalId);
                    lastDeviceListSignature = string.Empty;
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            btn.TextBlock.Padding = Vector4.Zero;
            if (deviceListBox != null)
            {
                XeUiKit.SetClippedRowToolTip(btn, deviceListBox, TextManager.Get(tipKey).Fallback(tipFallback));
            }
            return btn;
        }

        private static void ApplyPrioritySegmentVisuals(DeviceRowRefs row, XePowerPriorityTier activeTier)
        {
            SetSegStyle(row.CritBtn, activeTier == XePowerPriorityTier.Critical, new Color(110, 88, 28, 240), GUIStyle.Yellow);
            SetSegStyle(row.StdBtn, activeTier == XePowerPriorityTier.Standard, new Color(46, 86, 92, 240), new Color(210, 242, 245, 255));
            SetSegStyle(row.LowBtn, activeTier == XePowerPriorityTier.Low, new Color(36, 62, 98, 240), new Color(150, 200, 255, 255));
        }

        private static void SetSegStyle(GUIButton btn, bool active, Color activeBg, Color activeFg)
        {
            if (btn == null) { return; }
            btn.Color = active ? activeBg : new Color(24, 34, 38, 185);
            btn.HoverColor = active ? activeBg * 1.15f : new Color(48, 66, 72, 225);
            btn.PressedColor = activeBg;
            btn.TextColor = active ? activeFg : new Color(132, 148, 152, 195);
            btn.TextBlock?.OverrideTextColor(btn.TextColor);
        }

        private void AppendXeBuiltInNodesSection(int subId, int rowW, int rowH)
        {
            if (deviceListBox == null || subId == 0) { return; }
            var xeNodes = new List<(Item Item, string Room, float Watts)>();
            float totalW = 0f;
            var allNodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            for (int i = 0; i < allNodes.Count; i++)
            {
                var node = allNodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId) { continue; }
                if (!XePowerTelemetry.IsFixedPoweredXeNode(node)) { continue; }
                float w = XePowerTelemetry.GetActiveXeNodeWatts(node, out _, out _);
                totalW += w;
                xeNodes.Add((node, XeSubmarineMinimapWidget.ResolveHullRoomName(node.CurrentHull), w));
            }
            if (xeNodes.Count == 0) { return; }

            XeCollapsibleSection.AddHeader(
                deviceListBox,
                "sec:xenodes",
                TextManager.Get("xe.power.nodes.header").Fallback("XE Built-in Nodes (Auto-Powered)").Value,
                null,
                new Color(126, 214, 198, 255),
                rowW,
                Math.Max(24, GUI.IntScale(26f)),
                !xeNodesExpanded,
                () =>
                {
                    xeNodesExpanded = !xeNodesExpanded;
                    lastDeviceListSignature = string.Empty;
                    lastDeviceStructureSignature = string.Empty;
                    RebuildDeviceListIfChanged(subId, default);
                },
                new Color(18, 32, 38, 175),
                countTextOverride: $"{xeNodes.Count}  {totalW / 1000f:0.00}kW");

            if (!xeNodesExpanded) { return; }

            string standbyLabel = TextManager.Get("xe.power.dev.standby").Fallback("Standby").Value;
            xeNodes.Sort(static (a, b) => b.Watts.CompareTo(a.Watts));
            for (int i = 0; i < xeNodes.Count; i++)
            {
                var (nodeItem, room, watts) = xeNodes[i];
                ushort nodeId = nodeItem.ID;
                string nodeName = nodeItem.Name;
                bool active = watts > 0.01f;
                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), deviceListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = new Color(18, 28, 32, 165)
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.012f
                };
                var lamp = new GUITickBox(
                    new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                    string.Empty,
                    GUIStyle.SmallFont,
                    active ? "IndicatorLightGreen" : "IndicatorLightYellow")
                {
                    Selected = active
                };
                XeUiKit.MakeReadOnlyLamp(lamp);

                var sp = nodeItem.Prefab?.InventoryIcon ?? nodeItem.Prefab?.Sprite;
                if (sp != null && XeRuleIconHelper.IsSpriteDrawable(sp))
                {
                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sp, scaleToFit: true)
                    {
                        Color = nodeItem.Prefab!.InventoryIcon != null ? nodeItem.Prefab.InventoryIconColor : nodeItem.Prefab.SpriteColor,
                        CanBeFocused = false
                    };
                }

                var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(0.70f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.56f), infoCol.RectTransform), nodeName, active ? Color.LightCyan : GUIStyle.TextColorNormal, GUIStyle.Font, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.42f), infoCol.RectTransform), active ? $"{room}  {watts:0}W" : $"{room}  {standbyLabel}", new Color(172, 194, 200, 235), GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                var locBtn = XeUiKit.IconButton(
                    new RectTransform(new Vector2(0.82f, 0.82f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.LocateTarget),
                    TextManager.Get("xe.tip.locate"),
                    () => LocateEntity(nodeId),
                    out _,
                    XeRuleIconHelper.VanillaIconNormal,
                    iconScale: 0.74f);
                XeCabinetLocatorOverlay.AttachHoldPan(locBtn, () => nodeId, () => $"{nodeName} ({room})");
                locateButtons.Add((locBtn, nodeId));
            }
        }

        private static void ResolveDeviceRowVisuals(
            XeWirelessPowerEntry entry,
            string room,
            float kw,
            bool unwired,
            out string statusText,
            out Color nameColor,
            out Color subColor,
            out LocalizedString? rowTooltip,
            out string lampStyle,
            out bool lampLit,
            out string tierLbl,
            out Color tierClr)
        {
            rowTooltip = null;
            if (!unwired)
            {
                statusText = TextManager.Get("xe.power.dev.wiredpending").Fallback("Wired (Unplug)").Value;
                nameColor = GUIStyle.Orange;
                subColor = GUIStyle.Orange;
                rowTooltip = TextManager.Get("xe.power.dev.wiredpending.tip");
                lampStyle = "IndicatorLightYellow";
                lampLit = true;
            }
            else if (kw > 0.01f)
            {
                statusText = $"{kw:0.0}kW";
                nameColor = entry.Tier switch
                {
                    XePowerPriorityTier.Critical => GUIStyle.Yellow,
                    XePowerPriorityTier.Low => new Color(130, 180, 255, 255),
                    _ => Color.LightCyan
                };
                subColor = new Color(176, 198, 204, 240);
                lampStyle = "IndicatorLightGreen";
                lampLit = true;
            }
            else
            {
                statusText = TextManager.Get("xe.power.dev.standby").Fallback("Standby").Value;
                nameColor = GUIStyle.TextColorBright;
                subColor = new Color(152, 174, 180, 225);
                lampStyle = "IndicatorLightYellow";
                lampLit = false;
            }

            tierClr = entry.Tier switch
            {
                XePowerPriorityTier.Critical => GUIStyle.Yellow,
                XePowerPriorityTier.Low => GUIStyle.Blue,
                _ => GUIStyle.TextColorBright
            };
            tierLbl = entry.Tier switch
            {
                XePowerPriorityTier.Critical => TextManager.Get("xe.wpower.tier.critical").Fallback("CRIT").Value,
                XePowerPriorityTier.Low => TextManager.Get("xe.wpower.tier.low").Fallback("LOW").Value,
                _ => TextManager.Get("xe.wpower.tier.standard").Fallback("STD").Value
            };
        }

        public void DrawHoveredTooltip(SpriteBatch sb)
        {
            if (!hasPowerBalanceSnapshot) { return; }
            if (bulkActionPopover != null && bulkActionPopover.Visible) { return; }
            if (roomPickerPopover != null && roomPickerPopover.Visible) { return; }
            if (permOverlayBackdrop != null && permOverlayBackdrop.Visible) { return; }
            if (coreSettingsBackdrop != null && coreSettingsBackdrop.Visible) { return; }

            Vector2 mouse = PlayerInput.MousePosition;
            bool hoverTrend = (trendGraphComp != null && trendGraphComp.Rect.Contains(mouse)) ||
                              (trendLegendComp != null && trendLegendComp.Rect.Contains(mouse));
            bool hoverEma = wirelessEmaLabel != null && wirelessEmaLabel.Rect.Contains(mouse);
            if (!DebugForceShowBreakdownCard && !hoverTrend && !hoverEma) { return; }

            var b = lastPowerBalance;
            float t0Kw = Math.Max(0f, lastTier0W) / 1000f;
            float t1Kw = Math.Max(0f, lastTier1W) / 1000f;
            float t2Kw = Math.Max(0f, lastTier2W) / 1000f;
            float wirelessKw = Math.Max(0f, b.WirelessW) / 1000f;
            float ctrlKw = Math.Max(0f, b.CtrlW) / 1000f;
            float driveKw = Math.Max(0f, b.DriveW) / 1000f;
            float machKw = Math.Max(0f, b.MachW) / 1000f;
            float dispKw = Math.Max(0f, b.DispW + b.AccessPanelW) / 1000f;
            float xeKw = ctrlKw + driveKw + machKw + dispKw;
            float chargeKw = Math.Max(0f, b.ChargeW) / 1000f;
            float supplyKw = Math.Max(0f, b.SupplyW) / 1000f;
            float shipBatKw = Math.Max(0f, b.VanillaBatteryW) / 1000f;
            float dischargeKw = Math.Max(0f, b.DischargeW) / 1000f;
            float totalSupplyKw = supplyKw + shipBatKw + dischargeKw;
            float totalLoadKw = wirelessKw + xeKw + chargeKw;
            float balanceKw = b.BalanceW / 1000f;
            bool isDeficit = b.BalanceW < -5f;

            var titleFont = GUIStyle.Font;
            var font = GUIStyle.SmallFont;
            float scale = Math.Max(0.85f, GUI.Scale);
            float padX = MathF.Round(12f * scale);
            float padY = MathF.Round(10f * scale);
            float cardW = MathF.Round(376f * scale);
            float barH = MathF.Round(12f * scale);
            float lineH = Math.Max(17f, font.LineHeight + 2f);
            float titleH = Math.Max(20f, titleFont.LineHeight + 2f);
            float gapSm = MathF.Round(4f * scale);
            float gapMd = MathF.Round(8f * scale);
            float innerW = cardW - padX * 2f;

            // Colors
            Color bgClr = new(11, 18, 22, 245);
            Color borderClr = isDeficit ? new Color(210, 90, 82, 235) : new Color(78, 128, 130, 230);
            Color dividerClr = new(62, 92, 96, 175);
            Color cCrit = new(242, 196, 77, 255);
            Color cStd = new(76, 212, 240, 255);
            Color cLow = new(106, 158, 235, 255);
            Color cXe = new(184, 206, 212, 255);
            Color cCharge = new(76, 230, 158, 255);
            Color cMargin = new(56, 112, 102, 255);
            Color cDeficit = new(235, 100, 92, 255);
            Color cSupply = new(255, 210, 85, 255);
            Color cDim = new(168, 188, 194, 235);

            // Localized labels
            string hdrTitle = TextManager.Get("xe.power.card.title").Fallback("Power Breakdown").Value;
            string supplyTotalLbl = TextManager.Get("xe.power.card.supplytotal").Fallback("Total Supply").Value;
            string loadTotalLbl = TextManager.Get("xe.power.card.loadtotal").Fallback("Total Load").Value;
            string mainSupplyLbl = b.IsShorePower
                ? TextManager.Get("xe.power.shore").Fallback("Shore Power").Value
                : TextManager.Get("xe.power.reactor").Fallback("Reactor").Value;
            string shipBatLbl = TextManager.Get("xe.power.breakdown.shipbat.short").Fallback("Ship Battery").Value;
            string dischargeLbl = TextManager.Get("xe.power.breakdown.discharge.short").Fallback("Matrix Discharge").Value;
            string wirelessLbl = TextManager.Get("xe.power.legend.load").Fallback("Wireless").Value;
            string tCritLbl = TextManager.Get("xe.wpower.tier.critical").Fallback("CRIT").Value;
            string tStdLbl = TextManager.Get("xe.wpower.tier.standard").Fallback("STD").Value;
            string tLowLbl = TextManager.Get("xe.wpower.tier.low").Fallback("LOW").Value;
            string xeLbl = TextManager.Get("xe.power.breakdown.xeheader.short").Fallback("XE Devices").Value;
            string chargeLbl = TextManager.Get("xe.power.breakdown.charge.short").Fallback("Matrix Charge").Value;
            string balanceLbl = isDeficit
                ? TextManager.Get("xe.power.card.deficit").Fallback("Deficit").Value
                : TextManager.Get("xe.power.card.margin").Fallback("Margin").Value;
            string balanceVal = isDeficit ? $"{balanceKw:0.00} kW" : $"+{Math.Max(0f, balanceKw):0.00} kW";
            Color balanceClr = isDeficit ? cDeficit : cCharge;

            // Optional sub-rows
            var xeParts = new List<string>(4);
            if (ctrlKw > 0.005f) { xeParts.Add($"{TextManager.Get("xe.power.node.host").Fallback("Host").Value} {ctrlKw:0.00}"); }
            if (driveKw > 0.005f) { xeParts.Add($"{TextManager.Get("xe.power.node.drive").Fallback("Drives").Value} {driveKw:0.00}"); }
            if (machKw > 0.005f) { xeParts.Add($"{TextManager.Get("xe.power.node.machine").Fallback("Machines").Value} {machKw:0.00}"); }
            if (dispKw > 0.005f) { xeParts.Add($"{TextManager.Get("xe.power.node.display").Fallback("Displays").Value} {dispKw:0.00}"); }
            bool showShipBat = b.VanillaBatteryW > 1f;
            bool showDischarge = b.DischargeW > 1f;
            bool showCharge = b.ChargeW > 1f;
            bool showLegend = DebugForceShowBreakdownCard || hoverTrend;

            // Top active power consumers on this submarine (wireless devices + built-in XE nodes + matrix charging)
            var topConsumers = new List<(string Label, float Kw, Color Swatch)>(16);
            int subId = GetTerminalSubmarineId();
            if (subId != 0)
            {
                var enrolled = XeWirelessPowerGridService.GetEnrolledForSubmarine(subId);
                for (int i = 0; i < enrolled.Count; i++)
                {
                    var e = enrolled[i];
                    var dev = Entity.FindEntityByID(e.EntityId) as Item;
                    if (dev == null || dev.Removed) { continue; }
                    float kw = XeWirelessPowerGridService.GetItemInstantWatts(dev) / 1000f;
                    if (kw <= 0.005f) { continue; }
                    string room = GetRoomName(e.EntityId);
                    string lbl = string.IsNullOrEmpty(room) || room == "-" ? dev.Name : $"{dev.Name} ({room})";
                    Color sw = e.Tier switch
                    {
                        XePowerPriorityTier.Critical => cCrit,
                        XePowerPriorityTier.Low => cLow,
                        _ => cStd
                    };
                    topConsumers.Add((lbl, kw, sw));
                }
                var allNodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
                for (int i = 0; i < allNodes.Count; i++)
                {
                    var node = allNodes[i];
                    if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId) { continue; }
                    if (!XePowerTelemetry.IsFixedPoweredXeNode(node)) { continue; }
                    float kw = XePowerTelemetry.GetActiveXeNodeWatts(node, out _, out _) / 1000f;
                    if (kw <= 0.005f) { continue; }
                    string room = GetRoomName(node.ID);
                    string lbl = string.IsNullOrEmpty(room) || room == "-" ? node.Name : $"{node.Name} ({room})";
                    topConsumers.Add((lbl, kw, cXe));
                }
            }
            if (showCharge)
            {
                topConsumers.Add((chargeLbl, chargeKw, cCharge));
            }
            topConsumers.Sort(static (a, b2) => b2.Kw.CompareTo(a.Kw));
            const int maxTopConsumers = 5;
            int shownTopCount = Math.Min(maxTopConsumers, topConsumers.Count);
            int extraConsumerCount = Math.Max(0, topConsumers.Count - shownTopCount);
            string topHeaderLbl = TextManager.Get("xe.power.card.top").Fallback("Top Consumers").Value;

            // Precompute exact card height
            float cardH = padY;
            cardH += titleH + gapSm;             // Header
            cardH += barH + gapMd;               // Stacked bar
            cardH += lineH + gapSm * 0.5f;       // Supply total
            cardH += lineH;                      // Main supply
            if (showShipBat) { cardH += lineH; }
            if (showDischarge) { cardH += lineH; }
            cardH += gapMd;
            cardH += lineH + gapSm * 0.5f;       // Load total
            cardH += lineH;                      // Wireless total
            cardH += lineH;                      // Wireless tier chips
            cardH += lineH;                      // XE devices total
            if (xeParts.Count > 0) { cardH += lineH; }
            if (showCharge) { cardH += lineH; }
            if (shownTopCount > 0)
            {
                cardH += gapSm + 1f + gapSm;     // Divider before top consumers
                cardH += lineH;                  // Section header
                cardH += shownTopCount * lineH;
                if (extraConsumerCount > 0) { cardH += lineH; }
            }
            cardH += gapSm + 1f + gapSm;         // Divider
            cardH += lineH + 2f;                 // Balance row
            if (showLegend) { cardH += gapSm + lineH; }
            cardH += padY;

            // Anchor card cleanly over the trend graph or cursor, clamped to viewport
            float anchorX;
            float anchorY;
            if (DebugForceShowBreakdownCard && trendGraphComp != null)
            {
                anchorX = trendGraphComp.Rect.X + 18f * scale;
                anchorY = trendGraphComp.Rect.Bottom - 8f * scale;
            }
            else if (hoverEma && wirelessEmaLabel != null)
            {
                anchorX = wirelessEmaLabel.Rect.X;
                anchorY = wirelessEmaLabel.Rect.Bottom + 6f;
            }
            else
            {
                anchorX = mouse.X + 14f;
                anchorY = mouse.Y + 18f;
            }
            float cardX = Math.Clamp(anchorX, 10f, Math.Max(10f, GameMain.GraphicsWidth - cardW - 10f));
            float cardY = Math.Clamp(anchorY, 10f, Math.Max(10f, GameMain.GraphicsHeight - cardH - 10f));
            var cardRect = new Rectangle((int)MathF.Round(cardX), (int)MathF.Round(cardY), (int)MathF.Round(cardW), (int)MathF.Round(cardH));

            // Frame + shadow
            GUI.DrawRectangle(sb, new Rectangle(cardRect.X + 2, cardRect.Y + 3, cardRect.Width, cardRect.Height), Color.Black * 0.50f, isFilled: true);
            GUI.DrawRectangle(sb, cardRect, bgClr, isFilled: true);
            GUI.DrawRectangle(sb, cardRect, borderClr, isFilled: false);

            float x = cardRect.X + padX;
            float y = cardRect.Y + padY;

            void DrawLedgerRow(string left, string right, Color leftClr, Color rightClr, GUIFont useFont, float indent = 0f, Color? swatch = null)
            {
                float lx = x + indent;
                if (swatch.HasValue)
                {
                    int sq = Math.Max(6, (int)MathF.Round(7f * scale));
                    GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(lx), (int)MathF.Round(y + (lineH - sq) * 0.5f), sq, sq), swatch.Value, isFilled: true);
                    lx += sq + 6f;
                }
                useFont.DrawString(sb, left, new Vector2(MathF.Round(lx), MathF.Round(y + (lineH - useFont.LineHeight) * 0.5f)), leftClr);
                float rw = useFont.MeasureString(right).X;
                useFont.DrawString(sb, right, new Vector2(MathF.Round(x + innerW - rw), MathF.Round(y + (lineH - useFont.LineHeight) * 0.5f)), rightClr);
            }

            // 1) Header
            titleFont.DrawString(sb, hdrTitle, new Vector2(MathF.Round(x), MathF.Round(y)), Color.WhiteSmoke);
            float bw = font.MeasureString(balanceVal).X;
            font.DrawString(sb, balanceVal, new Vector2(MathF.Round(x + innerW - bw), MathF.Round(y + (titleH - font.LineHeight) * 0.5f)), balanceClr);
            y += titleH + gapSm;

            // 2) Stacked Allocation Bar
            var barRect = new Rectangle((int)MathF.Round(x), (int)MathF.Round(y), (int)MathF.Round(innerW), (int)MathF.Round(barH));
            GUI.DrawRectangle(sb, barRect, new Color(22, 32, 38, 255), isFilled: true);
            float denom = Math.Max(0.05f, Math.Max(totalSupplyKw, totalLoadKw));
            float bx = barRect.X;
            void DrawBarSeg(float kw, Color clr)
            {
                if (kw <= 0.001f) { return; }
                float sw = innerW * (kw / denom);
                int ix = (int)MathF.Round(bx);
                int iw = Math.Max(2, (int)MathF.Round(Math.Min(barRect.Right - ix, sw)));
                if (iw <= 0 || ix >= barRect.Right) { return; }
                GUI.DrawRectangle(sb, new Rectangle(ix, barRect.Y + 1, iw, barRect.Height - 2), clr, isFilled: true);
                bx += sw;
            }
            DrawBarSeg(t0Kw, cCrit);
            DrawBarSeg(t1Kw, cStd);
            DrawBarSeg(t2Kw, cLow);
            DrawBarSeg(xeKw, cXe);
            DrawBarSeg(chargeKw, cCharge);
            if (!isDeficit && balanceKw > 0.005f)
            {
                DrawBarSeg(balanceKw, cMargin);
            }
            else if (isDeficit)
            {
                float supX = barRect.X + innerW * Math.Clamp(totalSupplyKw / denom, 0f, 1f);
                GUI.DrawLine(sb, new Vector2(supX, barRect.Y - 1), new Vector2(supX, barRect.Bottom + 1), cDeficit, width: 2f);
            }
            GUI.DrawRectangle(sb, barRect, new Color(68, 98, 102, 180), isFilled: false);
            y += barH + gapMd;

            // 3) Supply section
            DrawLedgerRow(supplyTotalLbl, $"{totalSupplyKw:0.00} kW", Color.WhiteSmoke, cSupply, font);
            y += lineH + gapSm * 0.5f;
            DrawLedgerRow(mainSupplyLbl, $"{supplyKw:0.00} kW", cDim, cSupply * 0.9f, font, indent: 10f * scale, swatch: cSupply);
            y += lineH;
            if (showShipBat)
            {
                DrawLedgerRow(shipBatLbl, $"{shipBatKw:0.00} kW", cDim, cCrit, font, indent: 10f * scale, swatch: cCrit);
                y += lineH;
            }
            if (showDischarge)
            {
                DrawLedgerRow(dischargeLbl, $"{dischargeKw:0.00} kW", cDim, cCharge, font, indent: 10f * scale, swatch: cCharge);
                y += lineH;
            }
            y += gapMd;

            // 4) Load section
            DrawLedgerRow(loadTotalLbl, $"{totalLoadKw:0.00} kW", Color.WhiteSmoke, cStd, font);
            y += lineH + gapSm * 0.5f;
            DrawLedgerRow(wirelessLbl, $"{wirelessKw:0.00} kW", cDim, Color.WhiteSmoke, font, indent: 10f * scale, swatch: cStd);
            y += lineH;

            // Compact inline tier chips with swatches
            float cx = x + 22f * scale;
            void DrawChip(string lbl, float kw, Color clr)
            {
                int sq = Math.Max(5, (int)MathF.Round(6f * scale));
                GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(cx), (int)MathF.Round(y + (lineH - sq) * 0.5f), sq, sq), clr, isFilled: true);
                cx += sq + 4f;
                string txt = $"{lbl} {kw:0.00}";
                font.DrawString(sb, txt, new Vector2(MathF.Round(cx), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), cDim);
                cx += font.MeasureString(txt).X + 12f * scale;
            }
            DrawChip(tCritLbl, t0Kw, cCrit);
            DrawChip(tStdLbl, t1Kw, cStd);
            DrawChip(tLowLbl, t2Kw, cLow);
            y += lineH;

            DrawLedgerRow(xeLbl, $"{xeKw:0.00} kW", cDim, cXe, font, indent: 10f * scale, swatch: cXe);
            y += lineH;
            if (xeParts.Count > 0)
            {
                font.DrawString(sb, string.Join("   ", xeParts), new Vector2(MathF.Round(x + 22f * scale), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), new Color(148, 170, 176, 225));
                y += lineH;
            }
            if (showCharge)
            {
                DrawLedgerRow(chargeLbl, $"{chargeKw:0.00} kW", cDim, cCharge, font, indent: 10f * scale, swatch: cCharge);
                y += lineH;
            }

            // 4b) Top Consumers
            if (shownTopCount > 0)
            {
                y += gapSm;
                GUI.DrawLine(sb, new Vector2(x, y), new Vector2(x + innerW, y), dividerClr, width: 1f);
                y += 1f + gapSm;
                font.DrawString(sb, topHeaderLbl, new Vector2(MathF.Round(x), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), Color.WhiteSmoke);
                y += lineH;

                float shareDenom = Math.Max(0.01f, totalLoadKw);
                for (int i = 0; i < shownTopCount; i++)
                {
                    var tc = topConsumers[i];
                    int pct = Math.Clamp((int)MathF.Round(tc.Kw / shareDenom * 100f), 0, 100);
                    string rightStr = $"{tc.Kw:0.00} kW  {pct,2}%";
                    float rw = font.MeasureString(rightStr).X;
                    float maxNameW = Math.Max(80f, innerW - 24f * scale - rw - 8f * scale);
                    string displayLbl = font.MeasureString(tc.Label).X > maxNameW
                        ? ToolBox.LimitString((LocalizedString)tc.Label, font, (int)MathF.Floor(maxNameW)).Value
                        : tc.Label;
                    DrawLedgerRow(displayLbl, rightStr, cDim, tc.Swatch, font, indent: 10f * scale, swatch: tc.Swatch);
                    y += lineH;
                }
                if (extraConsumerCount > 0)
                {
                    string moreTxt = TextManager.GetWithVariable("xe.power.card.topmore", "%1", extraConsumerCount.ToString())
                        .Fallback($"+{extraConsumerCount} more active devices").Value;
                    font.DrawString(sb, moreTxt, new Vector2(MathF.Round(x + 22f * scale), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), new Color(148, 170, 176, 215));
                    y += lineH;
                }
            }

            // 5) Divider + Balance
            y += gapSm;
            GUI.DrawLine(sb, new Vector2(x, y), new Vector2(x + innerW, y), dividerClr, width: 1f);
            y += 1f + gapSm;
            DrawLedgerRow(balanceLbl, balanceVal, balanceClr, balanceClr, font);
            y += lineH + 2f;

            // 6) Legend swatches (only for trend graph/legend)
            if (showLegend)
            {
                y += gapSm;
                float lx = x;
                void DrawLegendSwatch(Color clr, string txt)
                {
                    int sq = Math.Max(5, (int)MathF.Round(6f * scale));
                    GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(lx), (int)MathF.Round(y + (lineH - sq) * 0.5f), sq, sq), clr, isFilled: true);
                    lx += sq + 4f;
                    font.DrawString(sb, txt, new Vector2(MathF.Round(lx), MathF.Round(y + (lineH - font.LineHeight) * 0.5f)), new Color(152, 172, 178, 225));
                    lx += font.MeasureString(txt).X + 12f * scale;
                }
                DrawLegendSwatch(cCharge, TextManager.Get("xe.power.legend.charge").Fallback("Charge").Value + "%");
                DrawLegendSwatch(cSupply, TextManager.Get("xe.power.legend.gen").Fallback("Total").Value);
                DrawLegendSwatch(cStd, TextManager.Get("xe.power.legend.load").Fallback("Wireless").Value);
                DrawLegendSwatch(new Color(215, 65, 60, 220), TextManager.Get("xe.power.card.shed").Fallback("Shedding").Value);
            }
        }

        private void DrawTrendLegend(SpriteBatch sb, GUICustomComponent component)
        {
            var r = component.Rect;
            if (r.Width <= 40 || r.Height <= 8) { return; }

            var font = GUIStyle.SmallFont;
            string chargeBase = TextManager.Get("xe.power.legend.charge").Fallback("Charge").Value;
            string genBase = TextManager.Get("xe.power.legend.gen").Fallback("Total").Value;
            string loadBase = TextManager.Get("xe.power.legend.load").Fallback("Wireless").Value;

            bool hasLatest = XePowerTrendHistory.TryGetLatest(GetTerminalSubmarineId(), out var latest);
            string l1 = hasLatest ? $"{chargeBase} {latest.EnergyRatio * 100f:0}%" : chargeBase;
            string l2 = hasLatest ? $"{genBase} {latest.ReactorOutputWatts / 1000f:0.0}kW" : genBase;
            string l3 = hasLatest ? $"{loadBase} {latest.WirelessLoadWatts / 1000f:0.0}kW" : loadBase;

            Color c1 = new(85, 235, 155, 255);
            Color c2 = new(255, 210, 85, 255);
            Color c3 = new(80, 225, 255, 255);

            const float swatchW = 10f;
            const float gapAfterSwatch = 4f;
            const float gapBetween = 10f;
            float w1 = font.MeasureString(l1).X;
            float w2 = font.MeasureString(l2).X;
            float w3 = font.MeasureString(l3).X;
            float totalW = (swatchW + gapAfterSwatch) * 3f + w1 + w2 + w3 + gapBetween * 2f;
            float scale = totalW > r.Width ? Math.Max(0.60f, r.Width / totalW) : 1f;
            float x = Math.Max(r.X, r.Right - totalW * scale);
            float cy = r.Y + r.Height * 0.5f;

            void DrawItem(Color c, string text, float textW)
            {
                int sw = Math.Max(4, (int)MathF.Round(swatchW * scale));
                int sy = (int)MathF.Round(cy - 2f);
                GUI.DrawRectangle(sb, new Rectangle((int)MathF.Round(x), sy, sw, 4), c, isFilled: true);
                x += (swatchW + gapAfterSwatch) * scale;
                font.DrawString(sb, text, new Vector2(MathF.Round(x), MathF.Round(cy - font.LineHeight * scale * 0.5f)), GUIStyle.TextColorDim, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
                x += (textW + gapBetween) * scale;
            }

            DrawItem(c1, l1, w1);
            DrawItem(c2, l2, w2);
            DrawItem(c3, l3, w3);
        }

        private void DrawTrendGraph(SpriteBatch sb, GUICustomComponent component)
        {
            var outer = component.Rect;
            if (outer.Width <= 20 || outer.Height <= 20) { return; }

            GUI.DrawRectangle(sb, new Vector2(outer.X, outer.Y), new Vector2(outer.Width, outer.Height), new Color(8, 13, 19, 245), isFilled: true);

            var font = GUIStyle.SmallFont;
            int subId = GetTerminalSubmarineId();
            int count = XePowerTrendHistory.CopySamples(subId, trendBuffer);

            float peakWatts = 1000f;
            for (int i = 0; i < count; i++)
            {
                if (trendBuffer[i].ReactorOutputWatts > peakWatts) { peakWatts = trendBuffer[i].ReactorOutputWatts; }
                if (trendBuffer[i].WirelessLoadWatts > peakWatts) { peakWatts = trendBuffer[i].WirelessLoadWatts; }
            }
            float maxKw = XePowerTrendHistory.ComputeNicePowerCeilingKw(peakWatts);
            float maxWatts = maxKw * 1000f;
            string topKwLbl = $"{maxKw:0}kW";
            string midKwLbl = $"{maxKw * 0.5f:0.#}kW";

            float padL = 36f;
            float maxRightLblW = Math.Max(font.MeasureString(topKwLbl).X, font.MeasureString(midKwLbl).X);
            float padR = Math.Max(44f, maxRightLblW + 10f);
            float padT = 22f;
            float padB = 18f;
            Vector2 plotPos = new Vector2(outer.X + padL, outer.Y + padT);
            Vector2 plotSize = new Vector2(Math.Max(24f, outer.Width - padL - padR), Math.Max(24f, outer.Height - padT - padB));

            const float axisTitleScale = 0.85f;
            string leftAxisTitle = TextManager.Get("xe.power.axis.charge").Fallback("Charge%").Value;
            string rightAxisTitle = TextManager.Get("xe.power.axis.power").Fallback("Power kW").Value;
            font.DrawString(sb, leftAxisTitle, new Vector2(outer.X + 3f, outer.Y + 2f), new Color(110, 225, 165, 235), 0f, Vector2.Zero, axisTitleScale, SpriteEffects.None, 0f);
            float rightTitleW = font.MeasureString(rightAxisTitle).X * axisTitleScale;
            font.DrawString(sb, rightAxisTitle, new Vector2(Math.Max(plotPos.X, outer.Right - rightTitleW - 3f), outer.Y + 2f), new Color(255, 210, 90, 235), 0f, Vector2.Zero, axisTitleScale, SpriteEffects.None, 0f);

            for (int g = 0; g <= 4; g++)
            {
                float frac = g / 4f;
                float gy = plotPos.Y + plotSize.Y * (1f - frac);
                GUI.DrawLine(sb, new Vector2(plotPos.X, gy), new Vector2(plotPos.X + plotSize.X, gy), new Color(45, 65, 80, 140), width: 1f);
            }
            GUI.DrawRectangle(sb, plotPos, plotSize, new Color(75, 100, 120, 180), isFilled: false);

            GUI.DrawString(sb, new Vector2(outer.X + 3f, plotPos.Y - 4f), "100%", new Color(110, 225, 165, 220), font: font);
            GUI.DrawString(sb, new Vector2(outer.X + 6f, plotPos.Y + plotSize.Y * 0.5f - 7f), "50%", GUIStyle.TextColorDim, font: font);
            GUI.DrawString(sb, new Vector2(outer.X + 10f, plotPos.Y + plotSize.Y - 12f), "0%", GUIStyle.TextColorDim, font: font);

            float xLblY = plotPos.Y + plotSize.Y + 2f;
            const float xTickScale = 0.85f;
            string nowLabel = TextManager.Get("xe.power.axis.now").Fallback("Now").Value;
            font.DrawString(sb, "-90s", new Vector2(plotPos.X, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);
            float midW = font.MeasureString("-45s").X * xTickScale;
            font.DrawString(sb, "-45s", new Vector2(plotPos.X + (plotSize.X - midW) * 0.5f, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);
            float nowW = font.MeasureString(nowLabel).X * xTickScale;
            font.DrawString(sb, nowLabel, new Vector2(plotPos.X + plotSize.X - nowW, xLblY), GUIStyle.TextColorDim, 0f, Vector2.Zero, xTickScale, SpriteEffects.None, 0f);

            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y - 4f), topKwLbl, new Color(255, 210, 90, 220), font: font);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y * 0.5f - 7f), midKwLbl, GUIStyle.TextColorDim, font: font);
            GUI.DrawString(sb, new Vector2(plotPos.X + plotSize.X + 4f, plotPos.Y + plotSize.Y - 12f), "0kW", GUIStyle.TextColorDim, font: font);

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
                string batSeg = hs.VanillaBatteryWatts > 10f ? $"  B:{hs.VanillaBatteryWatts / 1000f:0.0}kW" : string.Empty;
                string readout = $"[-{secAgo}s] E:{hs.EnergyRatio * 100f:0}%  G:{hs.ReactorOutputWatts / 1000f:0.0}kW{batSeg}  W:{hs.WirelessLoadWatts / 1000f:0.0}kW  {hs.NetFlowWatts / 1000f:+0.0;-0.0;0.0}kW";
                float rW = font.MeasureString(readout).X;
                float rx = plotPos.X + Math.Max(0f, (plotSize.X - rW) * 0.5f);
                GUI.DrawString(sb, new Vector2(rx, outer.Y + 2f), readout, Color.WhiteSmoke, new Color(8, 14, 20, 235), 2, font);
            }
        }

        private GUIButton MakeHubModeBtn(GUILayoutGroup row, XePowerHubMode mode, XeUiIcon icon, string key, string fallback, string tipKey, out GUIImage iconImg, out GUITextBlock textBlock)
        {
            return XeUiKit.CreateIconLabelButton(
                new RectTransform(new Vector2(0.325f, 1f), row.RectTransform),
                XeRuleIconHelper.GetUiIconSprite(icon),
                TextManager.Get(key).Fallback(fallback),
                TextManager.Get(tipKey),
                () =>
                {
                    var ctrl = FindPrimaryController();
                    if (ctrl?.Item == null) { return; }
                    XeCommandBus.RequestUpdatePowerHubMode(ctrl.Item.ID, mode, Character.Controlled, terminalId);
                    RefreshLive(forceSyncControls: false);
                },
                out iconImg,
                out textBlock,
                style: "GUIButtonSmall",
                iconRatio: 0.25f,
                iconScale: 0.78f);
        }

        private void SendControllerConfigUpdate()
        {
            var ctrl = FindPrimaryController();
            if (ctrl?.Item == null || ctrl.Item.Removed) { return; }

            XeCommandBus.RequestUpdateControllerConfig(
                ctrl.Item.ID,
                new XeControllerConfig
                {
                    StorageIdTags = workingStorageTags ?? string.Empty,
                    AdminIdTags = workingAdminTags ?? string.Empty,
                    CraftIdTags = workingCraftTags ?? string.Empty,
                    RestartDelaySeconds = Math.Clamp(workingRestartDelay, 0f, 30f)
                },
                Character.Controlled,
                terminalId);
        }

        private int GetTerminalSubmarineId()
        {
            return XeGridAnchor.ResolveForTerminal(terminalId, Character.Controlled?.TeamID ?? CharacterTeamType.None).ControllerSubmarine?.ID ?? 0;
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
            var primary = XeEnergyPoolService.ResolvePrimaryController(subId);
            if (primary != null)
            {
                return primary;
            }
            if (Authority.IsServerAuthority &&
                terminalId != 0 &&
                XeServices.Network?.ResolveGridForTerminal(terminalId, Character.Controlled) is { ControllerId: > 0 } termGrid &&
                Entity.FindEntityByID(termGrid.ControllerId) is Item gridCtrlItem &&
                !gridCtrlItem.Removed &&
                (subId == 0 || gridCtrlItem.Submarine?.ID == subId) &&
                gridCtrlItem.GetComponent<XeControllerComponent>() is { } gridCtrl)
            {
                return gridCtrl;
            }
            return null;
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
            if (driveItem.ConditionPercentage < XeGridBuilder.MinConditionPercentage) { return false; }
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
                TerminalViewModel.SetFeedbackForTerminal(terminalId, XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.power.matrix.nocells"));
                return;
            }
            string label = TextManager.Get("xe.power.matrix").Fallback("XE Energy Matrix").Value;
            XeCabinetLocatorOverlay.Highlight(ids, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.SetFeedbackForTerminal(terminalId, XeCommandResult.Ok(ids.Count, "xe.msg.located"));
        }

        private static readonly Identifier MobileBatteryTag = new("mobilebattery");

        private static Item? FindControllerBattery(Item controllerItem)
        {
            var inv = controllerItem.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return null; }
            for (int i = 0; i < inv.Capacity; i++)
            {
                foreach (var it in inv.GetItemsAt(i))
                {
                    if (it != null && !it.Removed && it.HasTag(MobileBatteryTag)) { return it; }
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
            TerminalViewModel.SetFeedbackForTerminal(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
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

        private static string GetRoomName(ushort entityId) => XeUiPalette.GetRoomName(entityId);
    }
}
#endif
