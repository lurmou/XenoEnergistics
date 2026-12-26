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
            if (Character.CharacterList != null)
            {
                foreach (var c in Character.CharacterList)
                {
                    if (c == null || c.Removed || !c.IsOnPlayerTeam || c.TeamID == CharacterTeamType.FriendlyNPC) { continue; }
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

            ComputeSubXeSystemBreakdown(subId, out _, out _, out _, out _, out int xeNodeCount);
            float xeTotalW = ComputeSubXeSystemWatts(subId);
            sigSb.Append("|XN:").Append(xeNodesExpanded ? '1' : '0').Append(':').Append((int)xeTotalW);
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
                    row.TierBtn.Text = tierLbl;
                    row.TierBtn.TextColor = tierClr;
                }
                return;
            }

            lastDeviceStructureSignature = structSig;
            float prevScroll = deviceListBox.BarScroll;
            deviceListBox.ClearChildren();
            deviceRowCache.Clear();
            locateButtons.Clear();

            int rowH = Math.Max(36, GUI.IntScale(38f));
            for (int i = 0; i < filtered.Count; i++)
            {
                var (entry, devItem, room, kw, unwired) = filtered[i];
                ushort devId = entry.EntityId;
                string devName = devItem != null && !devItem.Removed
                    ? devItem.Name
                    : TextManager.Get("xe.ui.unknownitem").Fallback("Device").Value;

                ResolveDeviceRowVisuals(entry, room, kw, unwired, out string statusText, out Color nameColor, out Color subColor, out LocalizedString? rowTooltip, out string devLampStyle, out bool lampLit, out string tierLbl, out Color tierClr);

                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), deviceListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = XeUiPalette.BorderSubtle
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.014f
                };

                var devLamp = new GUITickBox(new RectTransform(new Vector2(0.56f, 0.56f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, devLampStyle)
                {
                    Selected = lampLit
                };
                XeUiKit.MakeReadOnlyLamp(devLamp);

                var devSprite = devItem?.Prefab?.InventoryIcon ?? devItem?.Prefab?.Sprite;
                if (devSprite != null)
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

                var infoCol = new GUILayoutGroup(new RectTransform(new Vector2(0.53f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };
                var titleBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), infoCol.RectTransform), devName, nameColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true
                };
                var subBlock = new GUITextBlock(new RectTransform(new Vector2(1f, 0.44f), infoCol.RectTransform), $"{room}  {statusText}", subColor, GUIStyle.SmallFont, Alignment.CenterLeft)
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

                var tierBtn = new GUIButton(new RectTransform(new Vector2(0.13f, 0.80f), rowLayout.RectTransform), tierLbl, Alignment.Center, "GUIButtonSmallFreeScale")
                {
                    TextColor = tierClr,
                    OnClicked = (_, _) =>
                    {
                        var next = (XePowerPriorityTier)(((int)rowRefs.CurrentTier + 1) % 3);
                        XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.CycleTier, next, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        return true;
                    }
                };
                tierBtn.TextBlock.AutoScaleHorizontal = true;
                rowRefs.TierBtn = tierBtn;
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

                new GUIButton(new RectTransform(new Vector2(0.68f, 0.68f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton")
                {
                    OnClicked = (_, _) =>
                    {
                        XeCommandBus.RequestWirelessPowerAction(ResolveCommandSourceEntityId(), devId, XeWirelessPowerAction.UnenrollDevice, rowRefs.CurrentTier, Character.Controlled, terminalId);
                        lastDeviceListSignature = string.Empty;
                        return true;
                    }
                };
            }

            // Read-only collapsible summary of XE built-in auto-powered nodes (host/drive/machines/displays).
            AppendXeBuiltInNodesSection(subId, rowW, rowH);

            XeUiKit.FlushListBox(deviceListBox, prevScroll);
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
                XenoEnergistics.Network.XeNodeRegistry.GetCachedPowerComponents(node, out var controller, out var powered);
                float w = 0f;
                if (controller != null)
                {
                    if (controller.IsHealthy) { w = Math.Max(0f, controller.PowerConsumption); }
                }
                else if (powered != null && node.ConditionPercentage > 0.01f)
                {
                    w = Math.Max(0f, powered.PowerConsumption);
                }
                totalW += w;
                xeNodes.Add((node, node.CurrentHull?.DisplayName?.Value ?? "-", w));
            }
            if (xeNodes.Count == 0) { return; }

            var hdrBtn = new GUIButton(
                new RectTransform(new Point(rowW, Math.Max(26, GUI.IntScale(28f))), deviceListBox.Content.RectTransform, isFixedSize: true),
                $"{(xeNodesExpanded ? "▾" : "▸")} {TextManager.Get("xe.power.nodes.header").Fallback("XE Built-in Nodes (Auto-Powered)").Value}  ({xeNodes.Count}  {totalW / 1000f:0.00} kW)",
                Alignment.CenterLeft,
                "GUIButtonSmall")
            {
                TextColor = new Color(126, 214, 198, 255),
                OnClicked = (_, _) =>
                {
                    xeNodesExpanded = !xeNodesExpanded;
                    lastDeviceListSignature = string.Empty;
                    lastDeviceStructureSignature = string.Empty;
                    RebuildDeviceListIfChanged(subId, default);
                    return true;
                }
            };
            if (hdrBtn.TextBlock != null)
            {
                hdrBtn.TextBlock.Padding = new Vector4(6, 0, 6, 0);
                hdrBtn.TextBlock.AutoScaleHorizontal = true;
            }

            if (!xeNodesExpanded) { return; }

            xeNodes.Sort(static (a, b) => b.Watts.CompareTo(a.Watts));
            for (int i = 0; i < xeNodes.Count; i++)
            {
                var (nodeItem, room, watts) = xeNodes[i];
                ushort nodeId = nodeItem.ID;
                string nodeName = nodeItem.Name;
                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, Math.Max(30, rowH - 6)), deviceListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = new Color(18, 28, 32, 165)
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.014f
                };
                var sp = nodeItem.Prefab?.InventoryIcon ?? nodeItem.Prefab?.Sprite;
                if (sp != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sp, scaleToFit: true)
                    {
                        Color = nodeItem.Prefab!.InventoryIcon != null ? nodeItem.Prefab.InventoryIconColor : nodeItem.Prefab.SpriteColor,
                        CanBeFocused = false
                    };
                }
                new GUITextBlock(new RectTransform(new Vector2(0.56f, 1f), rowLayout.RectTransform), nodeName, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), rowLayout.RectTransform), $"{room}  {watts:0}W", new Color(150, 210, 210), GUIStyle.SmallFont, Alignment.CenterRight)
                {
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
                subColor = GUIStyle.TextColorDim;
                lampStyle = "IndicatorLightGreen";
                lampLit = true;
            }
            else
            {
                statusText = TextManager.Get("xe.power.dev.standby").Fallback("Standby").Value;
                nameColor = GUIStyle.TextColorNormal;
                subColor = GUIStyle.TextColorDim;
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

        private static float ComputeSubXeSystemWatts(int subId)
        {
            ComputeSubXeSystemBreakdown(subId, out float ctrlW, out float driveW, out float machW, out float dispW, out _);
            return ctrlW + driveW + machW + dispW;
        }

        private static void ComputeSubXeSystemBreakdown(
            int subId,
            out float ctrlW,
            out float driveW,
            out float machW,
            out float dispW,
            out int count)
        {
            ctrlW = 0f;
            driveW = 0f;
            machW = 0f;
            dispW = 0f;
            count = 0;
            if (subId == 0) { return; }
            var nodes = XenoEnergistics.Network.XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null || node.Removed || node.ParentInventory != null || node.Submarine?.ID != subId)
                {
                    continue;
                }
                count++;
                XenoEnergistics.Network.XeNodeRegistry.GetCachedPowerComponents(node, out var controller, out var powered);
                float w = 0f;
                if (controller != null)
                {
                    if (controller.IsHealthy) { w = Math.Max(0f, controller.PowerConsumption); }
                    ctrlW += w;
                }
                else if (powered != null && node.ConditionPercentage > 0.01f)
                {
                    w = Math.Max(0f, powered.PowerConsumption);
                    if (node.GetComponent<XeDriveComponent>() != null) { driveW += w; }
                    else if (node.GetComponent<XeAutoAssemblerComponent>() != null) { machW += w; }
                    else { dispW += w; }
                }
            }
        }

        private static string BuildPowerBreakdownTooltip(
            int subId,
            XeGridEnergySnapshot poolSnap,
            XeSubPowerGridSnapshot wpSnap,
            float supplyWatts)
        {
            float safeSupplyW = Math.Max(0f, supplyWatts);
            float dischargeW = Math.Max(0f, -poolSnap.NetFlowWatts);
            float chargeW = Math.Max(0f, poolSnap.NetFlowWatts);
            float wirelessW = Math.Max(0f, wpSnap.TotalDemandWatts);
            ComputeSubXeSystemBreakdown(subId, out float ctrlW, out float driveW, out float machW, out float dispW, out _);
            float xeSelfW = ctrlW + driveW + machW + dispW;
            float totalDemandW = wirelessW + xeSelfW + chargeW;
            float balanceW = safeSupplyW + dischargeW - totalDemandW;

            var sb = new StringBuilder(256);
            sb.Append($"‖color:#f2c44d‖{TextManager.GetWithVariable("xe.power.breakdown.totaldemand", "%1", $"{totalDemandW / 1000f:0.00}").Fallback($"Total Demand: {totalDemandW / 1000f:0.00} kW").Value}‖color:end‖");
            sb.Append($"\n  ‖color:#4cd4f0‖{TextManager.GetWithVariable("xe.power.breakdown.supply", "%1", $"{safeSupplyW / 1000f:0.00}").Fallback($"Reactor Output: {safeSupplyW / 1000f:0.00} kW").Value}‖color:end‖");
            if (dischargeW > 1f)
            {
                sb.Append($"\n  ‖color:#4ce69e‖{TextManager.GetWithVariable("xe.power.breakdown.discharge", "%1", $"{dischargeW / 1000f:0.00}").Fallback($"Matrix Discharge: {dischargeW / 1000f:0.00} kW").Value}‖color:end‖");
            }
            sb.Append($"\n  ‖color:#4cd4f0‖T0 {wpSnap.Tier0DemandWatts / 1000f:0.00} / T1 {wpSnap.Tier1DemandWatts / 1000f:0.00} / T2 {wpSnap.Tier2DemandWatts / 1000f:0.00} kW ({wirelessW / 1000f:0.00} kW)‖color:end‖");
            sb.Append($"\n  ‖color:#c8d6dc‖{TextManager.GetWithVariables("xe.power.breakdown.xebreak", ("%1", $"{ctrlW / 1000f:0.00}"), ("%2", $"{driveW / 1000f:0.00}"), ("%3", $"{machW / 1000f:0.00}"), ("%4", $"{dispW / 1000f:0.00}")).Fallback($"Host {ctrlW / 1000f:0.00} / Drive {driveW / 1000f:0.00} / Machines {machW / 1000f:0.00} / Display {dispW / 1000f:0.00} kW").Value}‖color:end‖");
            if (chargeW > 1f)
            {
                sb.Append($"\n  ‖color:#4ce69e‖{TextManager.GetWithVariable("xe.power.breakdown.charge", "%1", $"{chargeW / 1000f:0.00}").Fallback($"Matrix Charging: {chargeW / 1000f:0.00} kW").Value}‖color:end‖");
            }
            if (balanceW >= -5f)
            {
                sb.Append($"\n  ‖color:#8da2ad‖{TextManager.GetWithVariable("xe.power.breakdown.other", "%1", $"{Math.Max(0f, balanceW) / 1000f:0.00}").Fallback($"Other Wired / Margin: {Math.Max(0f, balanceW) / 1000f:0.00} kW").Value}‖color:end‖");
            }
            else
            {
                sb.Append($"\n  ‖color:#eb6c62‖{TextManager.GetWithVariable("xe.power.breakdown.deficit", "%1", $"{balanceW / 1000f:0.00}").Fallback($"Deficit / Unmet: {balanceW / 1000f:0.00} kW").Value}‖color:end‖");
            }
            return sb.ToString();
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
            if (currentDirectory.HasValue &&
                currentDirectory.Value.Controllers != null &&
                currentDirectory.Value.Controllers.Length > 0 &&
                Entity.FindEntityByID(currentDirectory.Value.Controllers[0].ControllerId) is Item dirCtrl &&
                !dirCtrl.Removed &&
                dirCtrl.Submarine != null)
            {
                return dirCtrl.Submarine.ID;
            }
            return XeTerminalUiBuilder.ResolveTerminalSubmarine(terminalId)?.ID ?? 0;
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
            if (currentDirectory.HasValue && currentDirectory.Value.Controllers != null)
            {
                var ctrls = currentDirectory.Value.Controllers;
                for (int i = 0; i < ctrls.Length; i++)
                {
                    if (ctrls[i].ControllerId != 0 &&
                        Entity.FindEntityByID(ctrls[i].ControllerId) is Item dirCtrlItem &&
                        !dirCtrlItem.Removed &&
                        dirCtrlItem.GetComponent<XeControllerComponent>() is { } dirCtrl)
                    {
                        return dirCtrl;
                    }
                }
            }

            if (terminalId != 0 &&
                XeServices.Network?.ResolveGridForTerminal(terminalId, Character.Controlled) is { ControllerId: > 0 } termGrid &&
                Entity.FindEntityByID(termGrid.ControllerId) is Item gridCtrlItem &&
                !gridCtrlItem.Removed &&
                gridCtrlItem.GetComponent<XeControllerComponent>() is { } gridCtrl)
            {
                return gridCtrl;
            }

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
