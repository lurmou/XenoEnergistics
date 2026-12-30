#if CLIENT
using System;
using System.Collections.Generic;
using System.Text;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace XenoEnergistics.UI
{
    public sealed partial class XeCraftingTab
    {
        private void RefreshMachinesAndJobs(bool force)
        {
            if (machineListBox == null || jobListBox == null || machinesHeaderLabel == null || queueHeaderLabel == null)
            {
                return;
            }

            var machines = currentState?.Machines ?? Array.Empty<XeNetMachineSummary>();
            var jobs = currentState?.Jobs ?? Array.Empty<XeNetJobSummary>();

            XeNetMachineSummary? selectedMachine = null;
            if (selectedMachineFilterId != 0)
            {
                for (int i = 0; i < machines.Length; i++)
                {
                    if (machines[i].EntityId == selectedMachineFilterId)
                    {
                        selectedMachine = machines[i];
                        break;
                    }
                }
                if (!selectedMachine.HasValue)
                {
                    selectedMachineFilterId = 0;
                }
            }

            var machineNames = BuildMachineDisplayNames(machines);

            UpdateMonitorStrip(machines, jobs, machineNames, force);

            if (monitorViewTitleLabel != null)
            {
                string raw = TextManager.GetWithVariables(
                    "xe.craft.monitor.title",
                    ("%1", machines.Length.ToString()),
                    ("%2", jobs.Length.ToString()))
                    .Fallback($"Production Monitor  {machines.Length} Machines  {jobs.Length} Jobs").Value;
                string[] parts = raw.Split(new[] { "  " }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string seg = parts[i].Trim();
                    parts[i] = i == 0
                        ? $"‖color:#9ce6f2‖{seg}‖color:end‖"
                        : XeUiPalette.HighlightNumbers(seg, "#8ba3ad", i == parts.Length - 1 && jobs.Length > 0 ? "#6ee898" : "#ebf4f6");
                }
                monitorViewTitleLabel.SetRichText(XeUiPalette.JoinMetrics(parts));
            }

            machinesHeaderLabel.Text = TextManager.GetWithVariable("xe.craft.machinesheader", "%1", machines.Length.ToString())
                .Fallback($"Online Machines ({machines.Length})");

            int machineRowW = Math.Max(140, machineListBox.Content.Rect.Width - 6);
            string mSig = $"{selectedMachineFilterId}|{machineRowW}|{ComputeMachinesSignature(machines)}";
            if (force || !string.Equals(mSig, lastMachinesSig, StringComparison.Ordinal))
            {
                lastMachinesSig = mSig;
                string mStructSig = ComputeMachinesStructureSignature(machines);
                int expectedRows = machines.Length == 0 ? 0 : machines.Length + 1;
                bool canPatchMachines =
                    machines.Length > 0 &&
                    lastMachinesRowWidth == machineRowW &&
                    machineRowCache.Count == expectedRows &&
                    machineListBox.Content.CountChildren == machineRowCache.Count &&
                    string.Equals(mStructSig, lastMachinesStructureSig, StringComparison.Ordinal);

                if (canPatchMachines)
                {
                    var allCache = machineRowCache[0];
                    allCache.Frame.Selected = selectedMachineFilterId == 0;
                    if (allCache.TitleLabel != null)
                    {
                        allCache.TitleLabel.Text = TextManager.GetWithVariable("xe.craft.allmachines", "%1", machines.Length.ToString())
                            .Fallback($"All Machines ({machines.Length})");
                    }

                    for (int i = 0; i < machines.Length; i++)
                    {
                        var m = machines[i];
                        var (titleText, subText, color, lampStyle, lampLit) = FormatMachineRow(m, machineNames);
                        var entry = machineRowCache[i + 1];
                        entry.Frame.Selected = selectedMachineFilterId == m.EntityId;
                        if (entry.Lamp != null)
                        {
                            XeUiKit.ApplyLampStyle(entry.Lamp, lampStyle, lampLit);
                        }
                        if (entry.TitleLabel != null)
                        {
                            entry.TitleLabel.Text = titleText;
                        }
                        if (entry.StatusLabel != null)
                        {
                            entry.StatusLabel.Text = subText;
                            entry.StatusLabel.TextColor = color;
                        }
                    }
                }
                else
                {
                    lastMachinesStructureSig = mStructSig;
                    lastMachinesRowWidth = machineRowW;
                    machineRowCache.Clear();
                    float prevScroll = machineListBox.BarScroll;
                    machineListBox.ClearChildren();
                    int rowW = machineRowW;
                    int allRowH = Math.Max(26, GUI.IntScale(28f));
                    int rowH = Math.Max(38, GUI.IntScale(40f));

                    if (machines.Length == 0)
                    {
                        new GUITextBlock(new RectTransform(new Point(rowW, allRowH * 2), machineListBox.Content.RectTransform, isFixedSize: true), TextManager.Get("xe.craft.nomachines").Fallback("No assemblers, fabricators, or deconstructors online"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center, wrap: true)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        var allFrame = new GUIFrame(new RectTransform(new Point(rowW, allRowH), machineListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                        {
                            Color = XeUiPalette.BorderSubtle,
                            UserData = (ushort)0,
                            Selected = selectedMachineFilterId == 0
                        };
                        var allTb = new GUITextBlock(new RectTransform(new Vector2(0.92f, 0.90f), allFrame.RectTransform, Anchor.Center), TextManager.GetWithVariable("xe.craft.allmachines", "%1", machines.Length.ToString()).Fallback($"All Machines ({machines.Length})"), Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
                        {
                            Padding = Vector4.Zero,
                            AutoScaleHorizontal = true,
                            CanBeFocused = false
                        };
                        machineRowCache.Add((0, allFrame, null, allTb, null));

                        for (int i = 0; i < machines.Length; i++)
                        {
                            var m = machines[i];
                            var (titleText, subText, color, lampStyle, lampLit) = FormatMachineRow(m, machineNames);
                            var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), machineListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                            {
                                Color = XeUiPalette.BorderSubtle,
                                UserData = m.EntityId,
                                Selected = selectedMachineFilterId == m.EntityId
                            };
                            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.025f,
                                CanBeFocused = false
                            };

                            var lamp = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.66f, 0.66f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, lampStyle), _w =>
                            {
                                _w.CanBeFocused = false;
                            });
                            XeUiKit.ApplyLampStyle(lamp, lampStyle, lampLit);

                            var mPrefab = ResolveMachinePrefab(m);
                            var mSprite = mPrefab?.InventoryIcon ?? mPrefab?.Sprite;
                            if (mSprite != null)
                            {
                                new GUIImage(new RectTransform(new Vector2(0.86f, 0.86f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), mSprite, scaleToFit: true)
                                {
                                    Color = mPrefab!.InventoryIcon != null ? mPrefab.InventoryIconColor : mPrefab.SpriteColor,
                                    CanBeFocused = false
                                };
                            }

                            var textCol = new GUILayoutGroup(new RectTransform(new Vector2(mSprite != null ? 0.76f : 0.88f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                            {
                                Stretch = true,
                                CanBeFocused = false
                            };
                            var titleTb = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), textCol.RectTransform), titleText, GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            var statusTb = new GUITextBlock(new RectTransform(new Vector2(1f, 0.46f), textCol.RectTransform), subText, color, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            machineRowCache.Add((m.EntityId, rowFrame, lamp, titleTb, statusTb));
                        }
                    }
                    XeUiKit.FlushListBox(machineListBox, prevScroll);
                }
            }

            var filteredJobs = new List<XeNetJobSummary>(jobs.Length);
            if (selectedMachineFilterId == 0)
            {
                filteredJobs.AddRange(jobs);
            }
            else
            {
                int activeJobId = selectedMachine?.ActiveJobId ?? 0;
                for (int i = 0; i < jobs.Length; i++)
                {
                    var j = jobs[i];
                    if (j.AssignedMachineId == selectedMachineFilterId || (activeJobId > 0 && j.JobId == activeJobId))
                    {
                        filteredJobs.Add(j);
                    }
                }
            }

            // Order into clean OrderGroup dependency tree: root target first, its prerequisites indented right below
            if (filteredJobs.Count > 1)
            {
                filteredJobs.Sort(static (a, b) =>
                {
                    int ga = a.OrderGroupId > 0 ? a.OrderGroupId : a.JobId;
                    int gb = b.OrderGroupId > 0 ? b.OrderGroupId : b.JobId;
                    int gCmp = ga.CompareTo(gb);
                    if (gCmp != 0) { return gCmp; }
                    int pCmp = a.IsPrerequisite.CompareTo(b.IsPrerequisite);
                    if (pCmp != 0) { return pCmp; }
                    return a.JobId.CompareTo(b.JobId);
                });
            }

            if (clearQueueBtn != null)
            {
                clearQueueBtn.Enabled = jobs.Length > 0;
            }

            if (selectedMachineFilterId == 0)
            {
                queueHeaderLabel.Text = TextManager.GetWithVariable("xe.craft.queueheader", "%1", filteredJobs.Count.ToString())
                    .Fallback($"Production Progress ({filteredJobs.Count})");
            }
            else
            {
                string mLabel = machineNames.TryGetValue(selectedMachineFilterId, out var mn) ? mn : $"#{selectedMachineFilterId}";
                queueHeaderLabel.Text = TextManager.GetWithVariables("xe.craft.queueheader.filtered", ("%1", mLabel), ("%2", filteredJobs.Count.ToString()))
                    .Fallback($"Progress  {mLabel} ({filteredJobs.Count})");
            }

            int jobRowW = Math.Max(180, jobListBox.Content.Rect.Width - 2);
            string jSig = $"{selectedMachineFilterId}|{jobRowW}|{ComputeJobsSignature(filteredJobs)}";
            if (force || !string.Equals(jSig, lastJobsSig, StringComparison.Ordinal))
            {
                lastJobsSig = jSig;
                string jStructSig = $"{selectedMachineFilterId}|{ComputeJobsStructureSignature(filteredJobs)}";
                bool canPatchJobs =
                    filteredJobs.Count > 0 &&
                    lastJobsRowWidth == jobRowW &&
                    jobRowCache.Count == filteredJobs.Count &&
                    jobListBox.Content.CountChildren == jobRowCache.Count &&
                    string.Equals(jStructSig, lastJobsStructureSig, StringComparison.Ordinal);

                if (canPatchJobs)
                {
                    for (int i = 0; i < filteredJobs.Count; i++)
                    {
                        var (titleText, statusText, color, progressRatio, barColor, pctText) = FormatJobRow(filteredJobs[i], machineNames);
                        var (titleTb, statusTb, bar, pctTb) = jobRowCache[i];
                        titleTb.Text = titleText;
                        statusTb.Text = statusText;
                        statusTb.TextColor = color;
                        bar.BarSize = progressRatio;
                        bar.Color = barColor;
                        pctTb.Text = pctText;
                    }
                }
                else
                {
                    lastJobsStructureSig = jStructSig;
                    lastJobsRowWidth = jobRowW;
                    jobRowCache.Clear();
                    float prevScroll = jobListBox.BarScroll;
                    jobListBox.ClearChildren();
                    int rowW = jobRowW;
                    int rowH = Math.Max(52, GUI.IntScale(54f));

                    if (filteredJobs.Count == 0)
                    {
                        LocalizedString emptyMsg = selectedMachineFilterId == 0
                            ? TextManager.Get("xe.craft.nojobs").Fallback("No active automation jobs")
                            : TextManager.Get("xe.craft.nomachinejobs").Fallback("No active jobs on this machine");
                        new GUITextBlock(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform, isFixedSize: true), emptyMsg, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        for (int i = 0; i < filteredJobs.Count; i++)
                        {
                            var j = filteredJobs[i];
                            bool isSub = j.IsPrerequisite;
                            bool isWaitingStorage = j.State == XeJobState.WaitingStorage;
                            int rowIndent = isSub ? Math.Max(14, GUI.IntScale(16f)) : 0;

                            var rowHost = new GUIFrame(new RectTransform(new Point(rowW, rowH), jobListBox.Content.RectTransform, isFixedSize: true), style: null)
                            {
                                Color = Color.Transparent,
                                CanBeFocused = false
                            };
                            if (isSub)
                            {
                                // Subtle cyan tree branch guide bar on left edge for prerequisite sub-craft steps
                                new GUIFrame(new RectTransform(new Point(2, Math.Max(16, rowH - 8)), rowHost.RectTransform, Anchor.CenterLeft, isFixedSize: true)
                                {
                                    AbsoluteOffset = new Point(Math.Max(4, rowIndent / 2 - 2), 0)
                                }, null)
                                {
                                    Color = Color.Cyan * 0.55f,
                                    CanBeFocused = false
                                };
                            }

                            var rowFrame = new GUIFrame(new RectTransform(new Point(Math.Max(120, rowW - rowIndent), rowH), rowHost.RectTransform, Anchor.CenterRight, isFixedSize: true), "ListBoxElement")
                            {
                                Color = isSub ? XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 100) : XeUiPalette.BorderSubtle
                            };
                            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.965f, 0.84f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.02f
                            };

                            if (ItemPrefab.Prefabs.TryGet(j.TargetIdentifier, out var prefab) && prefab != null)
                            {
                                var sprite = prefab.InventoryIcon ?? prefab.Sprite;
                                if (sprite != null)
                                {
                                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                                    {
                                        CanBeFocused = false,
                                        Color = prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor
                                    };
                                }
                            }

                            var (titleText, statusText, stateColor, progressRatio, barColor, pctText) = FormatJobRow(j, machineNames);
                            var rightStack = new GUILayoutGroup(new RectTransform(new Vector2(0.90f, 1f), rowLayout.RectTransform), isHorizontal: false, Anchor.TopLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.06f
                            };

                            var topLine = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.46f), rightStack.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.015f
                            };
                            var titleTb = new GUITextBlock(new RectTransform(new Vector2(isWaitingStorage ? 0.68f : 0.92f, 1f), topLine.RectTransform), titleText, isSub ? Color.LightCyan : GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            int capturedJobId = j.JobId;
                            if (isWaitingStorage)
                            {
                                XeUiKit.IconButton(
                                    new RectTransform(new Vector2(0.92f, 0.92f), topLine.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                                    XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionEject),
                                    TextManager.Get("xe.craft.eject.tip").Fallback("Eject finished outputs waiting for storage space beside this terminal"),
                                    () => XeCommandBus.RequestEjectJobOutput(terminalId, capturedJobId, Character.Controlled),
                                    out _,
                                    GUIStyle.Orange,
                                    iconScale: 0.70f);
                            }
                            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.92f, 0.92f), topLine.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton"), _w =>
                            {
                                _w.ToolTip = TextManager.Get("xe.craft.cancel").Fallback("Cancel");
                                _w.OnClicked = (_, _) =>
                                {
                                    XeCommandBus.RequestCancelJob(terminalId, capturedJobId, Character.Controlled);
                                    return true;
                                };
                            });

                            var bottomLine = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.48f), rightStack.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.02f
                            };
                            var statusTb = new GUITextBlock(new RectTransform(new Vector2(0.56f, 1f), bottomLine.RectTransform), statusText, stateColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            var bar = new GUIProgressBar(new RectTransform(new Vector2(0.42f, 0.94f), bottomLine.RectTransform, Anchor.CenterRight), progressRatio, barColor);
                            var pctTb = new GUITextBlock(new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center), pctText, Color.White, GUIStyle.SmallFont, Alignment.Center)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                Shadow = true,
                                CanBeFocused = false
                            };
                            jobRowCache.Add((titleTb, statusTb, bar, pctTb));
                        }
                    }
                    XeUiKit.FlushListBox(jobListBox, prevScroll);
                }
            }
        }

        private void UpdateMonitorStrip(
            XeNetMachineSummary[] machines,
            XeNetJobSummary[] jobs,
            IReadOnlyDictionary<ushort, string> machineNames,
            bool force)
        {
            if (monitorStripSummaryLabel == null || openMonitorBtn == null || monitorStripLamp == null)
            {
                return;
            }

            string stripSig = $"{machines.Length}|{ComputeMachinesSignature(machines)}|{ComputeJobsSignature(jobs)}";
            if (!force && string.Equals(stripSig, lastMonitorStripSig, StringComparison.Ordinal))
            {
                return;
            }
            lastMonitorStripSig = stripSig;

            if (openMonitorLabel != null)
            {
                openMonitorLabel.Text = jobs.Length.ToString();
            }
            XeUiKit.SetIconLabelButtonColors(openMonitorBtn, openMonitorIcon, openMonitorLabel, jobs.Length > 0, Color.LightCyan, XeRuleIconHelper.VanillaIconNormal);

            bool anyNoPowerMachine = false;
            int busyMachineCount = 0;
            int idleMachineCount = 0;
            for (int i = 0; i < machines.Length; i++)
            {
                if (!machines[i].HasPower) { anyNoPowerMachine = true; }
                else if (machines[i].IsBusy) { busyMachineCount++; }
                else { idleMachineCount++; }
            }

            bool showBar = jobs.Length > 0;
            if (showBar)
            {
                // Pick the most informative representative job (running first, else stalled warning, else first queued)
                XeNetJobSummary primary = jobs[0];
                int bestRank = -1;
                for (int i = 0; i < jobs.Length; i++)
                {
                    var j = jobs[i];
                    int rank = j.State switch
                    {
                        XeJobState.Running or XeJobState.Collecting => 3,
                        XeJobState.WaitingPower or XeJobState.WaitingStorage => 2,
                        XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitinglocked" or "xe.job.waitingpower" or "xe.job.machineoccupied" => 2,
                        _ => 1
                    };
                    if (rank > bestRank)
                    {
                        bestRank = rank;
                        primary = j;
                    }
                }

                var (titleText, _, stateColor, progressRatio, barColor, pctText) = FormatJobRow(primary, machineNames);
                string stateText = TextManager.Get(primary.StatusKey).Fallback(primary.State.ToString()).Value;
                string moreSuffix = jobs.Length > 1 ? $"  +{jobs.Length - 1}" : string.Empty;
                monitorStripSummaryLabel.Text = $"{stateText}: {titleText}{moreSuffix}";
                monitorStripSummaryLabel.TextColor = stateColor == GUIStyle.Orange ? GUIStyle.Orange : GUIStyle.TextColorBright;

                bool isWarn = stateColor == GUIStyle.Orange;
                XeUiKit.ApplyLampStyle(
                    monitorStripLamp,
                    isWarn ? "IndicatorLightRed" : "IndicatorLightGreen",
                    lit: true);

                if (monitorStripProgressBar != null)
                {
                    monitorStripProgressBar.BarSize = progressRatio;
                    monitorStripProgressBar.Color = barColor;
                }
                if (monitorStripPctLabel != null)
                {
                    monitorStripPctLabel.Text = pctText;
                }
            }
            else if (machines.Length == 0)
            {
                monitorStripSummaryLabel.Text = TextManager.Get("xe.craft.monitor.strip.nomachines").Fallback("No Production Machines Online");
                monitorStripSummaryLabel.TextColor = GUIStyle.TextColorDim;
                XeUiKit.ApplyLampStyle(monitorStripLamp, "IndicatorLightRed", lit: false);
            }
            else
            {
                string idleRaw = TextManager.GetWithVariable("xe.craft.monitor.strip.idle", "%1", machines.Length.ToString())
                    .Fallback($"{machines.Length} Machines Online  Idle").Value;
                string[] idleParts = idleRaw.Split(new[] { "  " }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < idleParts.Length; i++)
                {
                    string seg = idleParts[i].Trim();
                    idleParts[i] = i == idleParts.Length - 1
                        ? $"‖color:{(anyNoPowerMachine ? "#ffa64d" : "#8ba3ad")}‖{seg}‖color:end‖"
                        : XeUiPalette.HighlightNumbers(seg, "#9cb4be", "#ebf4f6");
                }
                monitorStripSummaryLabel.SetRichText(XeUiPalette.JoinMetrics(idleParts));
                monitorStripSummaryLabel.TextColor = anyNoPowerMachine ? GUIStyle.Orange : GUIStyle.TextColorNormal;
                XeUiKit.ApplyLampStyle(
                    monitorStripLamp,
                    anyNoPowerMachine ? "IndicatorLightRed" : "IndicatorLightGreen",
                    lit: anyNoPowerMachine);
            }

            bool anyWaitingStorage = false;
            for (int i = 0; i < jobs.Length; i++)
            {
                if (jobs[i].State == XeJobState.WaitingStorage)
                {
                    anyWaitingStorage = true;
                    break;
                }
            }
            if (monitorStripEjectBtn != null)
            {
                bool ejectVisChanged = monitorStripEjectBtn.Visible != anyWaitingStorage;
                monitorStripEjectBtn.Visible = anyWaitingStorage;
                monitorStripEjectBtn.IgnoreLayoutGroups = !anyWaitingStorage;
                if (monitorStripClickArea != null)
                {
                    monitorStripClickArea.RectTransform.RelativeSize = new Vector2(anyWaitingStorage ? 0.74f : 0.83f, 1f);
                }
                if (ejectVisChanged && monitorBarLayout != null)
                {
                    XeUiKit.FlushLayout(monitorBarLayout, commitVisible: true);
                }
            }

            if (monitorStripBarHost != null)
            {
                bool barVisibilityChanged = monitorStripBarHost.Visible != showBar;
                monitorStripBarHost.Visible = showBar;
                monitorStripBarHost.IgnoreLayoutGroups = !showBar;
                if (barVisibilityChanged && monitorStripRow != null)
                {
                    XeUiKit.FlushLayout(monitorStripRow, commitVisible: true);
                }
            }

            string tip = BuildMonitorStripTooltip(machines.Length, busyMachineCount, idleMachineCount, jobs, machineNames);
            if (monitorStripClickArea != null) { monitorStripClickArea.ToolTip = tip; }
            openMonitorBtn.ToolTip = tip;
        }

        private string BuildMonitorStripTooltip(
            int totalMachines,
            int busyMachines,
            int idleMachines,
            XeNetJobSummary[] jobs,
            IReadOnlyDictionary<ushort, string> machineNames)
        {
            var sb = new StringBuilder(192);
            sb.Append(TextManager.GetWithVariables(
                "xe.craft.monitor.strip.tipheader",
                ("%1", totalMachines.ToString()),
                ("%2", busyMachines.ToString()),
                ("%3", idleMachines.ToString()))
                .Fallback($"Machines Online: {totalMachines} ({busyMachines} Active / {idleMachines} Idle)").Value);

            if (jobs.Length == 0)
            {
                sb.Append('\n').Append(TextManager.Get("xe.craft.nojobs").Fallback("No active automation jobs").Value);
            }
            else
            {
                int shown = Math.Min(6, jobs.Length);
                for (int i = 0; i < shown; i++)
                {
                    var (titleText, statusText, _, _, _, pctText) = FormatJobRow(jobs[i], machineNames);
                    sb.Append("\n- ").Append(titleText).Append(" - ").Append(pctText).Append(" (").Append(statusText).Append(')');
                }
                if (jobs.Length > shown)
                {
                    sb.Append('\n').Append(TextManager.GetWithVariable("xe.craft.monitor.strip.tipmore", "%1", (jobs.Length - shown).ToString())
                        .Fallback($"... and {jobs.Length - shown} more jobs").Value);
                }
            }

            sb.Append('\n').Append(TextManager.Get("xe.craft.monitor.strip.tiphint").Fallback("Click to open full Production Monitor").Value);
            return sb.ToString();
        }

        private static Dictionary<ushort, string> BuildMachineDisplayNames(XeNetMachineSummary[] machines)
        {
            static string ResolveMachineKindLabel(XeNetMachineSummary m)
            {
                if (m.Kind == XeMachineKind.AutoDeconstructor)
                {
                    return TextManager.Get("xe.machine.autodeconstructor").Fallback("Auto-Deconstructor").Value;
                }
                if (m.Kind == XeMachineKind.AutoAssembler)
                {
                    if (m.PrefabId == "xe_auto_medical_assembler")
                    {
                        return TextManager.Get("xe.machine.medassembler").Fallback("Medical Assembler").Value;
                    }
                    return TextManager.Get("xe.machine.assembler").Fallback("Assembler").Value;
                }
                if (m.Kind == XeMachineKind.VanillaDeconstructor)
                {
                    return TextManager.Get("xe.machine.deconstructor").Fallback("Deconstructor").Value;
                }
                return TextManager.Get("xe.machine.fabricator").Fallback("Fabricator").Value;
            }

            var totals = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < machines.Length; i++)
            {
                string lbl = ResolveMachineKindLabel(machines[i]);
                totals[lbl] = totals.GetValueOrDefault(lbl) + 1;
            }

            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var names = new Dictionary<ushort, string>(machines.Length);
            for (int i = 0; i < machines.Length; i++)
            {
                var m = machines[i];
                string kindText = ResolveMachineKindLabel(m);
                int idx = seen.GetValueOrDefault(kindText) + 1;
                seen[kindText] = idx;
                names[m.EntityId] = totals[kindText] > 1 ? $"{kindText} #{idx}" : kindText;
            }
            return names;
        }

        private static ItemPrefab? ResolveMachinePrefab(XeNetMachineSummary m)
        {
            if (m.EntityId != 0 && Entity.FindEntityByID(m.EntityId) is Item item && !item.Removed && item.Prefab != null)
            {
                return item.Prefab;
            }
            if (!m.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(m.PrefabId, out var byId) && byId != null)
            {
                return byId;
            }
            string fallbackId = m.Kind switch
            {
                XeMachineKind.AutoAssembler => "xe_auto_assembler",
                XeMachineKind.AutoDeconstructor => "xe_auto_deconstructor",
                XeMachineKind.VanillaDeconstructor => "deconstructor",
                _ => "fabricator"
            };
            return ItemPrefab.Prefabs.TryGet(new Identifier(fallbackId), out var prefab) ? prefab : null;
        }

        private static (string Title, string SubText, Color Color, string LampStyle, bool LampLit) FormatMachineRow(
            XeNetMachineSummary m,
            IReadOnlyDictionary<ushort, string> machineNames)
        {
            string name = machineNames.TryGetValue(m.EntityId, out var dn) ? dn : $"#{m.EntityId}";
            string room = string.Empty;
            if (m.EntityId != 0 && Entity.FindEntityByID(m.EntityId) is Item item && !item.Removed)
            {
                room = XeSubmarineMinimapWidget.ResolveHullRoomName(item.CurrentHull);
            }

            string statusText;
            Color color;
            string lampStyle;
            bool lampLit;
            if (!m.HasPower)
            {
                statusText = TextManager.Get("xe.machine.nopower").Fallback("No Power").Value;
                color = GUIStyle.Orange;
                lampStyle = "IndicatorLightRed";
                lampLit = true;
            }
            else if (m.IsBusy)
            {
                statusText = TextManager.Get("xe.machine.busy").Fallback("Active").Value;
                color = GUIStyle.Green;
                lampStyle = "IndicatorLightGreen";
                lampLit = true;
            }
            else
            {
                statusText = TextManager.Get("xe.machine.idle").Fallback("Idle").Value;
                color = XeUiPalette.TextMutedGray;
                lampStyle = "IndicatorLightGreen";
                lampLit = false;
            }

            string subText = string.IsNullOrEmpty(room) ? statusText : $"{room}  {statusText}";
            return (name, subText, color, lampStyle, lampLit);
        }

        private (string TitleText, string StatusText, Color Color, float Progress, Color BarColor, string PctText) FormatJobRow(
            XeNetJobSummary j,
            IReadOnlyDictionary<ushort, string> machineNames)
        {
            string autoPrefix = j.IsAutoRule
                ? TextManager.Get("xe.craft.badge.auto").Fallback("Auto").Value + "  "
                : string.Empty;
            string subPrefix = j.IsPrerequisite
                ? TextManager.Get("xe.craft.badge.prereq").Fallback("Sub").Value + "  "
                : string.Empty;
            string targetName = viewModel.GetLocalizedName(j.TargetIdentifier);
            string stateText = TextManager.Get(j.StatusKey).Fallback(j.State.ToString()).Value;
            string machinePart = j.AssignedMachineId != 0 && machineNames.TryGetValue(j.AssignedMachineId, out var mn)
                ? $"  {mn}"
                : string.Empty;
            string workersPart = j.ActiveWorkerCount > 1 ? $" ×{j.ActiveWorkerCount}" : string.Empty;
            string etaPart = j.EstimatedRemainingSeconds >= 1f && j.State != XeJobState.WaitingStorage
                ? "  " + TextManager.GetWithVariable("xe.craft.remtime", "%1", $"{MathF.Ceiling(j.EstimatedRemainingSeconds):0}").Fallback($"{MathF.Ceiling(j.EstimatedRemainingSeconds):0}s left").Value
                : string.Empty;
            float progressRatio = j.TotalCycles > 0
                ? Math.Clamp((j.CompletedCycles + Math.Clamp(j.Progress, 0f, 1f)) / j.TotalCycles, 0f, 1f)
                : Math.Clamp(j.Progress, 0f, 1f);
            int pct = Math.Clamp((int)MathF.Round(progressRatio * 100f), 0, 100);
            Color stateColor = j.State switch
            {
                XeJobState.WaitingPower or XeJobState.WaitingStorage => GUIStyle.Orange,
                XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitinglocked" or "xe.job.waitingpower" or "xe.job.machineoccupied" => GUIStyle.Orange,
                XeJobState.Running or XeJobState.Collecting => GUIStyle.Green,
                _ => GUIStyle.TextColorNormal
            };
            Color barColor = j.State switch
            {
                XeJobState.WaitingPower or XeJobState.WaitingStorage => GUIStyle.Orange,
                XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitinglocked" or "xe.job.waitingpower" or "xe.job.machineoccupied" => GUIStyle.Orange,
                XeJobState.Running or XeJobState.Collecting => GUIStyle.ColorInventoryFull,
                _ => GUIStyle.Blue
            };
            return ($"{subPrefix}{autoPrefix}{targetName} ({j.CompletedCycles}/{j.TotalCycles})", $"{stateText}{machinePart}{workersPart}{etaPart}", stateColor, progressRatio, barColor, $"{pct}%");
        }
    }
}
#endif
