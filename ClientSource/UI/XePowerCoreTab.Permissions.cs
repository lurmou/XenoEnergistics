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
                RefreshPowerGridRow(null);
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
                    float capKw = wpSnap.WirelessCapacityWatts > 0f ? wpSnap.WirelessCapacityWatts : ctrl.EffectiveMaxWirelessWatts;
                    float loadKw = wpSnap.TotalDemandWatts;
                    ctrlWirelessCapLabel.Text = TextManager.GetWithVariables("xe.power.wirelesscap", ("%1", $"{loadKw:0}"), ("%2", $"{capKw:0}"))
                        .Fallback($"Wireless: {loadKw:0}/{capKw:0} kW").Value;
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
                    ctrlUpsLabel.TextColor = XeUiPalette.TextDim;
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
                workingPowerGridAnchorId = ctrl.PowerGridAnchorId;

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
            RefreshPowerGridRow(ctrl);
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
                        Color = XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 110),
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
                    var jTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.80f, 1f), chipLayout.RectTransform), displayName, GUIStyle.SmallFont), _w =>
                    {
                        _w.OnSelected = _ =>
                        {
                            ToggleTokenInActiveSlot(jobId);
                            SyncPermissionPickerButtons();
                            return true;
                        };
                    });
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
            CloseGridPickerOverlay();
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
                    Color = XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 110),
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
                var cTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.90f, 1f), crewLayout.RectTransform), baseLabel, GUIStyle.SmallFont), _w =>
                {
                    _w.UserData = charToken;
                    _w.OnSelected = _ =>
                    {
                        ToggleTokenInActiveSlot(charToken);
                        SyncPermissionPickerButtons();
                        return true;
                    };
                });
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
    }
}
#endif
