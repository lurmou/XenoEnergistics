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
    /// <summary>
    /// AE2-inspired Crafting & Deconstruction Terminal tab for XeTerminalComponent:
    /// - Left: categorized, sortable & searchable Craftable Recipe catalog, Deconstructable Storage items & Auto Rules
    /// - Top-Right: recipe header, description, skills, recursive ingredient tree inspector, quantity stepper & dispatch button (0 XP, fixed Q0)
    /// - Bottom-Right: compact production monitor strip & full-width machine/job queue view
    /// </summary>
    public sealed partial class XeCraftingTab
    {

        private void NavigateRecipeBack()
        {
            while (recipeNavHistory.Count > 0)
            {
                uint prevHash = recipeNavHistory.Pop();
                if (!XeRecipeCatalog.TryGetSpec(prevHash, out var prevSpec)) { continue; }
                mode = CraftingMode.Craft;
                selectedRecipeHash = prevSpec.RecipeHash;
                selectedTargetId = prevSpec.TargetIdentifier;
                orderQuantity = Math.Max(1, prevSpec.OutputAmount);
                SyncQtyInputBoxText();
                RefreshCatalog(force: true);
                RefreshDetail(force: true);
                return;
            }
            RefreshDetail(force: true);
        }

        private void SetSelectedHeaderIcon(ItemPrefab? prefab)
        {
            if (selectedItemIcon == null) { return; }
            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            selectedItemIcon.Sprite = sprite;
            selectedItemIcon.Color = prefab != null
                ? (prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor)
                : Color.White;
            selectedItemIcon.Visible = sprite != null;
            if (selectedIconFrame != null)
            {
                selectedIconFrame.Visible = sprite != null;
                selectedIconFrame.IgnoreLayoutGroups = sprite == null;
            }
            (selectedIconFrame?.Parent as GUILayoutGroup)?.Recalculate();
        }

        private bool HasCraftableRecipeForItem(Identifier itemId)
        {
            if (itemId.IsEmpty) { return false; }
            var specs = XeRecipeCatalog.GetSpecsForTarget(itemId);
            for (int i = 0; i < specs.Count; i++)
            {
                var s = specs[i];
                if (!s.HideForNonTraitors && s.RequiredMoney <= 0 && IsSpecUnlocked(s))
                {
                    return true;
                }
            }
            return false;
        }

        private void JumpToCraftRecipe(Identifier itemId)
        {
            if (itemId.IsEmpty) { return; }
            var specs = XeRecipeCatalog.GetSpecsForTarget(itemId);
            XeRecipeSpec? chosen = null;
            for (int i = 0; i < specs.Count; i++)
            {
                var s = specs[i];
                if (s.HideForNonTraitors || s.RequiredMoney > 0 || !IsSpecUnlocked(s)) { continue; }
                if (!XeCraftingPlanner.IsRecycleOrSelfReferencingRecipe(s))
                {
                    chosen = s;
                    break;
                }
                chosen ??= s;
            }
            if (chosen == null) { return; }
            if (mode == CraftingMode.Craft && selectedRecipeHash != 0 && selectedRecipeHash != chosen.RecipeHash)
            {
                if (recipeNavHistory.Count == 0 || recipeNavHistory.Peek() != selectedRecipeHash)
                {
                    recipeNavHistory.Push(selectedRecipeHash);
                }
            }
            mode = CraftingMode.Craft;
            selectedRecipeHash = chosen.RecipeHash;
            selectedTargetId = chosen.TargetIdentifier;
            orderQuantity = Math.Max(1, chosen.OutputAmount);
            SyncQtyInputBoxText();
            UpdateModeButtons();
            RefreshCatalog(force: true);
            RefreshDetail(force: true);
        }

        private static string WrapLongTextForWidth(string raw, GUIFont? font, float maxWidth)
        {
            if (string.IsNullOrEmpty(raw) || font == null || maxWidth <= 40f) { return raw; }
            var sb = new StringBuilder(raw.Length + 16);
            string[] paragraphs = raw.Split('\n');
            for (int p = 0; p < paragraphs.Length; p++)
            {
                if (p > 0) { sb.Append('\n'); }
                string para = paragraphs[p];
                if (para.Length == 0 || font.MeasureString(para).X <= maxWidth)
                {
                    sb.Append(para);
                    continue;
                }
                int lineStart = 0;
                int lastBreak = -1;
                for (int i = 0; i < para.Length; i++)
                {
                    char c = para[i];
                    if (c == ' ' || c == '\t' || c == '，' || c == '。' || c == '、' || c == '；' || c == ',' || c == ';')
                    {
                        lastBreak = i;
                    }
                    string candidate = para.Substring(lineStart, i - lineStart + 1);
                    if (font.MeasureString(candidate).X > maxWidth && i > lineStart)
                    {
                        int cut = lastBreak > lineStart ? lastBreak + 1 : i;
                        sb.Append(para, lineStart, cut - lineStart).Append('\n');
                        lineStart = cut;
                        while (lineStart < para.Length && para[lineStart] == ' ') { lineStart++; }
                        i = Math.Max(lineStart - 1, i - 1);
                        lastBreak = -1;
                    }
                }
                if (lineStart < para.Length)
                {
                    sb.Append(para, lineStart, para.Length - lineStart);
                }
            }
            return sb.ToString();
        }

        private void AddDetailDescriptionBlock(int width, LocalizedString text, Color color)
        {
            int maxHeight = Math.Max(88, GUI.IntScale(120f));
            int textW = Math.Max(120, width - 20);
            string wrapped = WrapLongTextForWidth(text.Value, GUIStyle.SmallFont, textW - 8f);
            RichString richFull = RichString.Rich(text.Value);
            RichString richWrapped = RichString.Rich(wrapped);
            var host = new GUIFrame(new RectTransform(new Point(width, maxHeight), detailListBox!.Content.RectTransform, isFixedSize: true), style: null)
            {
                Color = new Color(14, 22, 26, 120),
                CanBeFocused = false,
                HoverCursor = CursorState.Default,
                UserData = null
            };
            var tb = new GUITextBlock(new RectTransform(new Point(textW, maxHeight - 4), host.RectTransform, Anchor.Center, isFixedSize: true), richWrapped, color, GUIStyle.SmallFont, Alignment.CenterLeft, wrap: false)
            {
                Padding = new Vector4(4, 2, 4, 2),
                CanBeFocused = false
            };
            tb.CalculateHeightFromText();
            bool truncated = tb.Rect.Height > maxHeight - 4;
            if (truncated)
            {
                host.CanBeFocused = true;
                XeUiKit.SetClippedRowToolTip(host, detailListBox, richFull);
                tb.RectTransform.NonScaledSize = new Point(textW, maxHeight - 4);
            }
            else
            {
                tb.RectTransform.NonScaledSize = new Point(textW, tb.Rect.Height);
            }
            int finalH = Math.Clamp(tb.Rect.Height + 6, Math.Max(22, GUI.IntScale(24f)), maxHeight);
            host.RectTransform.NonScaledSize = new Point(width, finalH);
            detailSlotCache.Add((DetailRowKind.DescriptionBlock, tb, null, host));
        }

        private void AddDetailSectionHeader(string key, int width, int height, LocalizedString text, Color color, bool isCollapsed)
        {
            var (bar, hdrLbl) = XeCollapsibleSection.AddHeader(
                detailListBox!,
                key,
                text,
                count: null,
                color,
                width,
                height,
                isCollapsed,
                () =>
                {
                    detailCollapsed.Toggle(key);
                    RefreshDetail(force: true);
                },
                new Color(16, 28, 34, 145));
            detailSlotCache.Add((DetailRowKind.SectionHeader, hdrLbl, null, bar));
        }

        private void AddDetailItemCardRow(
            int rowW,
            int tileH,
            int cols,
            List<DetailRowSpec> specs,
            int startIdx,
            int count)
        {
            int gap = Math.Max(4, GUI.IntScale(5f));
            int tileW = Math.Max(100, (rowW - gap * (cols - 1)) / cols);

            var rowHost = new GUIFrame(new RectTransform(new Point(rowW, tileH), detailListBox!.Content.RectTransform, isFixedSize: true), style: null)
            {
                CanBeFocused = false,
                UserData = null
            };

            for (int c = 0; c < count; c++)
            {
                var spec = specs[startIdx + c];
                var tileRect = new RectTransform(new Point(tileW, tileH), rowHost.RectTransform, Anchor.TopLeft, isFixedSize: true)
                {
                    AbsoluteOffset = new Point(c * (tileW + gap), 0)
                };

                string tipText = string.IsNullOrEmpty(spec.RightText)
                    ? spec.LeftText.Value
                    : $"{spec.LeftText.Value} ({spec.RightText})";

                GUIComponent tile;
                if (spec.JumpToRecipe && !spec.ItemId.IsEmpty)
                {
                    Identifier capturedId = spec.ItemId;
                    tile = new GUIButton(tileRect, string.Empty, Alignment.Center, "ListBoxElement")
                    {
                        Color = new Color(210, 235, 240, 128),
                        HoverColor = new Color(120, 200, 220, 195),
                        PressedColor = new Color(85, 165, 185, 225),
                        ToolTip = tipText,
                        OnClicked = (_, _) =>
                        {
                            JumpToCraftRecipe(capturedId);
                            return true;
                        }
                    };
                }
                else
                {
                    var staticColor = new Color(210, 235, 240, 108);
                    tile = new GUIFrame(tileRect, "ListBoxElement")
                    {
                        Color = staticColor,
                        HoverColor = staticColor,
                        SelectedColor = staticColor,
                        CanBeFocused = true,
                        ToolTip = tipText,
                        UserData = null
                    };
                }

                var inner = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.82f), tile.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.045f,
                    CanBeFocused = false
                };

                ItemPrefab? prefab = !spec.ItemId.IsEmpty && ItemPrefab.Prefabs.TryGet(spec.ItemId, out var p) ? p : null;
                var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
                if (sprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.88f, 0.88f), inner.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                    {
                        Color = prefab!.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor,
                        CanBeFocused = false
                    };
                }

                var textStack = new GUILayoutGroup(new RectTransform(new Vector2(sprite != null ? 0.76f : 1f, 1f), inner.RectTransform), isHorizontal: false, Anchor.TopLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.04f,
                    CanBeFocused = false
                };

                var leftLbl = new GUITextBlock(new RectTransform(new Vector2(1f, 0.54f), textStack.RectTransform), spec.LeftText, spec.LeftColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                var rightLbl = new GUITextBlock(new RectTransform(new Vector2(1f, 0.42f), textStack.RectTransform), spec.RightText, spec.RightColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                detailSlotCache.Add((DetailRowKind.ItemCard, leftLbl, rightLbl, tile));
            }
        }

        private GUITextBlock AddDetailTextLine(int width, int height, LocalizedString text, Color color)
        {
            var tb = new GUITextBlock(new RectTransform(new Point(width, height), detailListBox!.Content.RectTransform, isFixedSize: true), string.Empty, color, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                Padding = new Vector4(4, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false,
                UserData = null
            };
            tb.SetRichText(text);
            detailSlotCache.Add((DetailRowKind.TextLine, tb, null, tb));
            return tb;
        }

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
                                Selected = selectedMachineFilterId == m.EntityId,
                                ToolTip = $"{titleText}  {subText}"
                            };
                            var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.80f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.025f,
                                CanBeFocused = false
                            };

                            var lamp = new GUITickBox(new RectTransform(new Vector2(0.66f, 0.66f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), string.Empty, GUIStyle.SmallFont, lampStyle)
                            {
                                CanBeFocused = false
                            };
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
                                Color = isSub ? new Color(185, 225, 235, 100) : XeUiPalette.BorderSubtle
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
                            new GUIButton(new RectTransform(new Vector2(0.92f, 0.92f), topLine.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton")
                            {
                                ToolTip = TextManager.Get("xe.craft.cancel").Fallback("Cancel"),
                                OnClicked = (_, _) =>
                                {
                                    XeCommandBus.RequestCancelJob(terminalId, capturedJobId, Character.Controlled);
                                    return true;
                                }
                            };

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
                        XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitingpower" or "xe.job.machineoccupied" => 2,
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
                color = new Color(156, 174, 180, 255);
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
                XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitingpower" or "xe.job.machineoccupied" => GUIStyle.Orange,
                XeJobState.Running or XeJobState.Collecting => GUIStyle.Green,
                _ => GUIStyle.TextColorNormal
            };
            Color barColor = j.State switch
            {
                XeJobState.WaitingPower or XeJobState.WaitingStorage => GUIStyle.Orange,
                XeJobState.Queued when j.StatusKey is "xe.job.waitingmaterials" or "xe.job.waitingpower" or "xe.job.machineoccupied" => GUIStyle.Orange,
                XeJobState.Running or XeJobState.Collecting => GUIStyle.ColorInventoryFull,
                _ => GUIStyle.Blue
            };
            return ($"{subPrefix}{autoPrefix}{targetName} ({j.CompletedCycles}/{j.TotalCycles})", $"{stateText}{machinePart}{workersPart}{etaPart}", stateColor, progressRatio, barColor, $"{pct}%");
        }

        private static string ComputeMachinesStructureSignature(XeNetMachineSummary[] machines)
        {
            if (machines.Length == 0) { return "EMPTY"; }
            var sb = new StringBuilder(machines.Length * 8);
            for (int i = 0; i < machines.Length; i++)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(machines[i].EntityId);
            }
            return sb.ToString();
        }

        private static string ComputeJobsStructureSignature(List<XeNetJobSummary> jobs)
        {
            if (jobs.Count == 0) { return "EMPTY"; }
            var sb = new StringBuilder(jobs.Count * 14);
            for (int i = 0; i < jobs.Count; i++)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(jobs[i].JobId)
                  .Append(':').Append(jobs[i].TargetIdentifier.Value)
                  .Append(':').Append(jobs[i].OrderGroupId)
                  .Append(':').Append(jobs[i].IsPrerequisite ? 'P' : 'R')
                  .Append(':').Append(jobs[i].State == XeJobState.WaitingStorage ? 'W' : 'N');
            }
            return sb.ToString();
        }

        private void AddRuleFromCurrentSelection()
        {
            if (mode == CraftingMode.Craft)
            {
                if (selectedRecipeHash == 0 || !XeRecipeCatalog.TryGetSpec(selectedRecipeHash, out var spec)) { return; }
                bool isRecycle = XeCraftingPlanner.IsRecycleOrSelfReferencingRecipe(spec);
                int target = Math.Max(1, orderQuantity);
                XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                {
                    TerminalId = terminalId,
                    Action = XeAutoRuleAction.Upsert,
                    Kind = isRecycle ? XeAutoRuleKind.AutoRefill : XeAutoRuleKind.MaintainStock,
                    TargetIdentifier = spec.TargetIdentifier,
                    RecipeHash = spec.RecipeHash,
                    TargetCount = isRecycle ? 0 : target,
                    TriggerBelow = isRecycle ? 0 : target,
                    Enabled = true
                }, Character.Controlled);
            }
            else if (mode == CraftingMode.Deconstruct)
            {
                if (selectedDeconstructKey.Identifier.IsEmpty) { return; }
                // Safe non-destructive default: pass -1 sentinel so the server locks keep count to its exact safe deconstructable stock.
                XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
                {
                    TerminalId = terminalId,
                    Action = XeAutoRuleAction.Upsert,
                    Kind = XeAutoRuleKind.AutoDeconstruct,
                    TargetIdentifier = selectedDeconstructKey.Identifier,
                    RecipeHash = 0,
                    TargetCount = -1,
                    TriggerBelow = -1,
                    Enabled = true
                }, Character.Controlled);
            }
        }

        private void SaveSelectedRuleTarget()
        {
            if (!TryGetSelectedAutoRule(out var rule) || rule.Kind == XeAutoRuleKind.AutoRefill) { return; }
            int minTarget = rule.Kind == XeAutoRuleKind.MaintainStock ? 1 : 0;
            int target = Math.Clamp(orderQuantity, minTarget, 9999);
            XeCommandBus.RequestAutoRuleUpdate(new XeNetAutoRuleUpdateRequest
            {
                TerminalId = terminalId,
                Action = XeAutoRuleAction.Upsert,
                RuleId = rule.RuleId,
                Kind = rule.Kind,
                TargetIdentifier = rule.TargetIdentifier,
                RecipeHash = rule.RecipeHash,
                TargetCount = target,
                TriggerBelow = rule.Kind == XeAutoRuleKind.MaintainStock ? target : 0,
                Enabled = rule.Enabled
            }, Character.Controlled);
        }

        private bool TryGetSelectedAutoRule(out XeNetAutoRuleEntry rule)
        {
            var rules = currentState?.AutoRules;
            if (selectedRuleId > 0 && rules != null)
            {
                for (int i = 0; i < rules.Length; i++)
                {
                    if (rules[i].RuleId == selectedRuleId)
                    {
                        rule = rules[i];
                        return true;
                    }
                }
            }
            rule = default;
            return false;
        }

        private static string FormatAutoRuleKindTag(XeAutoRuleKind kind) => kind switch
        {
            XeAutoRuleKind.MaintainStock => TextManager.Get("xe.craft.badge.stock").Fallback("Stock").Value,
            XeAutoRuleKind.AutoRefill => TextManager.Get("xe.craft.badge.refill").Fallback("Refill").Value,
            _ => TextManager.Get("xe.craft.badge.decon").Fallback("Decon").Value
        };

        private static (string Text, Color Color) FormatAutoRuleStatus(XeAutoRuleStatus status, XeAutoRuleKind kind = XeAutoRuleKind.MaintainStock) => status switch
        {
            XeAutoRuleStatus.Satisfied when kind == XeAutoRuleKind.AutoDeconstruct =>
                (TextManager.Get("xe.craft.autorule.status.standby").Fallback("Standby").Value, GUIStyle.TextColorDim),
            XeAutoRuleStatus.Satisfied => (TextManager.Get("xe.craft.autorule.status.satisfied").Fallback("OK").Value, GUIStyle.Green),
            XeAutoRuleStatus.Active => (TextManager.Get("xe.craft.autorule.status.active").Fallback("Active").Value, Color.Cyan),
            XeAutoRuleStatus.MissingMaterials => (TextManager.Get("xe.craft.autorule.status.missing").Fallback("Missing").Value, GUIStyle.Orange),
            XeAutoRuleStatus.NoMachine => (TextManager.Get("xe.craft.autorule.status.nomachine").Fallback("No Machine").Value, GUIStyle.Red),
            XeAutoRuleStatus.Conflict => (TextManager.Get("xe.craft.autorule.status.conflict").Fallback("Conflict").Value, GUIStyle.Red),
            _ => (TextManager.Get("xe.craft.autorule.status.disabled").Fallback("Disabled").Value, GUIStyle.TextColorDim)
        };

        private static string ComputeAutoRulesSignature(XeNetAutoRuleEntry[]? rules)
        {
            if (rules == null || rules.Length == 0) { return "0"; }
            var sb = new StringBuilder(rules.Length * 24);
            sb.Append(rules.Length);
            for (int i = 0; i < rules.Length; i++)
            {
                var r = rules[i];
                sb.Append(';').Append(r.RuleId).Append(':').Append((int)r.Kind)
                  .Append(':').Append(r.TargetCount).Append(':').Append(r.Enabled)
                  .Append(':').Append(r.CurrentCount).Append(':').Append(r.InFlightCount)
                  .Append(':').Append((int)r.Status);
            }
            return sb.ToString();
        }

        private static string ComputeDeficitSignature(XeNetMissingMaterialSummary[]? deficits)
        {
            if (deficits == null || deficits.Length == 0) { return "0"; }
            var sb = new StringBuilder(deficits.Length * 16);
            sb.Append(deficits.Length);
            for (int i = 0; i < deficits.Length; i++)
            {
                sb.Append(';').Append(deficits[i].Identifier.Value).Append(':').Append(deficits[i].MissingCount);
            }
            return sb.ToString();
        }

        private int GetCurrentUsableForSelection()
        {
            if (mode == CraftingMode.Craft && !selectedTargetId.IsEmpty)
            {
                return stockByIdentifier.TryGetValue(selectedTargetId, out int u) ? u : 0;
            }
            if (mode == CraftingMode.Deconstruct && !selectedDeconstructKey.Identifier.IsEmpty)
            {
                return GetSelectedDeconstructStock();
            }
            if (mode == CraftingMode.AutoRules && TryGetSelectedAutoRule(out var rule))
            {
                return stockByIdentifier.TryGetValue(rule.TargetIdentifier, out int u) ? u : 0;
            }
            return 0;
        }

        private void SubmitCurrentOrder()
        {
            if (mode == CraftingMode.Craft)
            {
                if (selectedRecipeHash == 0) { return; }
                viewModel.PinRecentlyOrdered(selectedTargetId);
                XeCommandBus.RequestCraftOrder(
                    terminalId,
                    selectedRecipeHash,
                    selectedTargetId,
                    Math.Max(1, orderQuantity),
                    autoCraftSubItems: true,
                    Character.Controlled);
            }
            else
            {
                if (selectedDeconstructKey.Identifier.IsEmpty) { return; }
                XeCommandBus.RequestDeconstructOrder(
                    terminalId,
                    selectedDeconstructKey,
                    Math.Max(1, orderQuantity),
                    Character.Controlled);
            }
        }

        private int GetSelectedDeconstructStock()
        {
            viewModel.GetAllEntries(allEntriesBuffer);
            for (int i = 0; i < allEntriesBuffer.Count; i++)
            {
                if (allEntriesBuffer[i].Key == selectedDeconstructKey)
                {
                    return allEntriesBuffer[i].TotalCount;
                }
            }
            return 0;
        }

        private bool HasOnlineDeconstructor()
        {
            if (!currentState.HasValue || currentState.Value.Machines == null) { return false; }
            var machines = currentState.Value.Machines;
            for (int i = 0; i < machines.Length; i++)
            {
                if ((machines[i].Kind == XeMachineKind.VanillaDeconstructor || machines[i].Kind == XeMachineKind.AutoDeconstructor) && machines[i].HasPower)
                {
                    return true;
                }
            }
            return false;
        }

        private static string GetRecipeMachineTag(XeRecipeSpec spec)
        {
            string firstOtherId = string.Empty;
            bool hasMed = false;
            for (int i = 0; i < spec.SuitableFabricators.Count; i++)
            {
                string val = spec.SuitableFabricators[i].Value;
                if (val.Equals("medicalfabricator", StringComparison.OrdinalIgnoreCase))
                {
                    hasMed = true;
                }
                else if (val.Equals("fabricator", StringComparison.OrdinalIgnoreCase))
                {
                    return TextManager.Get("xe.craft.badge.fab").Fallback("Fabricator").Value;
                }
                else if (string.IsNullOrEmpty(firstOtherId) && !string.IsNullOrWhiteSpace(val))
                {
                    firstOtherId = val;
                }
            }

            if (hasMed)
            {
                return TextManager.Get("xe.craft.badge.med").Fallback("Medical").Value;
            }
            if (!string.IsNullOrEmpty(firstOtherId))
            {
                return GetMachineFilterDisplayName(firstOtherId);
            }
            return TextManager.Get("xe.craft.badge.asm").Fallback("Assembler").Value;
        }

        private static bool IsSpecUnlocked(XeRecipeSpec spec)
        {
            if (!spec.RequiresRecipe) { return true; }
            return ItemPrefab.Prefabs.TryGet(spec.TargetIdentifier, out var prefab) &&
                   prefab != null &&
                   VanillaFabricatorAdapter.AnyCrewHasRecipe(Character.Controlled, prefab);
        }

        private string GetRecipeDisplayName(XeRecipeSpec spec, ItemPrefab? prefab)
        {
            if (XeRecipeCatalog.TryGetVanillaRecipe(spec.RecipeHash, out var vanilla) &&
                !string.IsNullOrWhiteSpace(vanilla.DisplayName?.Value))
            {
                return vanilla.DisplayName.Value;
            }
            if (!string.IsNullOrWhiteSpace(spec.DisplayName))
            {
                return spec.DisplayName;
            }
            return viewModel.GetLocalizedName(spec.TargetIdentifier, prefab);
        }

        private int GetDisplayedIngredientCount(XeRecipeIngredient ing)
        {
            bool useCond = ing.HasConditionConstraint && (!ing.IsDefaultFullCondition || conditionStock.Count > 0);
            int Lookup(Identifier id)
            {
                if (id.IsEmpty) { return 0; }
                if (useCond)
                {
                    return conditionStock.TryGetValue((id, ing.MinCondPermille, ing.MaxCondPermille), out int c) ? c : 0;
                }
                if (ing.MinCondition > 0.0001f)
                {
                    return stockByIdentifier.TryGetValue(id, out int u) ? u : 0;
                }
                return totalStockByIdentifier.TryGetValue(id, out int t) ? t : 0;
            }

            int have = 0;
            if (!ing.DefaultItem.IsEmpty)
            {
                have += Lookup(ing.DefaultItem);
            }
            for (int a = 0; a < ing.AcceptedIdentifiers.Count; a++)
            {
                var alt = ing.AcceptedIdentifiers[a];
                if (alt.IsEmpty || alt == ing.DefaultItem) { continue; }
                have += Lookup(alt);
            }
            return have;
        }

        private static string FormatIngredientConditionHint(XeRecipeIngredient ing)
        {
            if (!ing.HasConditionConstraint || (ing.MinCondition >= 0.9999f && ing.MaxCondition >= 0.9999f))
            {
                return string.Empty;
            }

            float minPct = MathF.Round(Math.Clamp(ing.MinCondition, 0f, 1f) * 100f);
            float maxPct = MathF.Round(Math.Clamp(ing.MaxCondition, 0f, 1f) * 100f);

            if (ing.MinCondition <= 0.0001f && ing.MaxCondition <= 0.0001f)
            {
                return " (0%)";
            }
            if (ing.MinCondition <= 0.0001f && ing.MaxCondition < 0.9999f)
            {
                return $" (\u2264{maxPct:0}%)";
            }
            if (ing.MinCondition > 0.0001f && ing.MaxCondition >= 0.9999f)
            {
                return $" (\u2265{minPct:0}%)";
            }
            return $" ({minPct:0}%-{maxPct:0}%)";
        }

        private void UpdateConditionStock(XeNetConditionStockEntry[]? entries)
        {
            int incomingCount = 0;
            if (entries != null)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    if (!entries[i].Identifier.IsEmpty && entries[i].Count > 0)
                    {
                        incomingCount++;
                    }
                }
            }

            bool same = incomingCount == conditionStock.Count;
            if (same && entries != null)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    if (e.Identifier.IsEmpty || e.Count <= 0) { continue; }
                    if (!conditionStock.TryGetValue((e.Identifier, e.MinCondPermille, e.MaxCondPermille), out int cur) || cur != e.Count)
                    {
                        same = false;
                        break;
                    }
                }
            }

            if (same) { return; }

            conditionStock.Clear();
            if (entries != null)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    if (!e.Identifier.IsEmpty && e.Count > 0)
                    {
                        conditionStock[(e.Identifier, e.MinCondPermille, e.MaxCondPermille)] = e.Count;
                    }
                }
            }
            conditionStockVersion++;
        }

        private string ComputeCatalogSignature()
        {
            var sb = new StringBuilder(96);
            sb.Append((int)mode).Append('|')
              .Append(craftableOnly).Append('|')
              .Append(categoryFilter.HasValue ? categoryFilter.Value.ToString() : "ALL").Append('|')
              .Append(favoritesOnlyFilter).Append('|')
              .Append(machineFilterId).Append('|')
              .Append((int)craftSortMode).Append('|')
              .Append((int)deconSortMode).Append('|')
              .Append(searchQuery).Append('|')
              .Append(lastCatalogViewVersion).Append('|')
              .Append(conditionStockVersion).Append('|');
            catalogCollapsed.AppendSignature(sb);

            foreach (var id in supportedMachineIds)
            {
                sb.Append(id.Value).Append(',');
            }
            if (mode == CraftingMode.AutoRules)
            {
                sb.Append('|').Append(ComputeAutoRulesSignature(currentState?.AutoRules));
            }
            return sb.ToString();
        }

        private static string ComputeMachinesSignature(XeNetMachineSummary[] machines)
        {
            var sb = new StringBuilder(128);
            sb.Append(machines.Length);
            for (int i = 0; i < machines.Length; i++)
            {
                var m = machines[i];
                int pct = Math.Clamp((int)MathF.Round(m.Progress * 100f), 0, 100);
                sb.Append(';').Append(m.EntityId).Append(':').Append((int)m.Kind)
                  .Append(':').Append(m.HasPower).Append(':').Append(m.IsBusy)
                  .Append(':').Append(m.ActiveJobId).Append(':').Append(pct)
                  .Append(':').Append(m.ActiveTargetId.Value);
            }
            return sb.ToString();
        }

        private static string ComputeJobsSignature(IReadOnlyList<XeNetJobSummary> jobs)
        {
            var sb = new StringBuilder(128);
            sb.Append(jobs.Count);
            for (int i = 0; i < jobs.Count; i++)
            {
                var j = jobs[i];
                int pct = Math.Clamp((int)MathF.Round(j.Progress * 100f), 0, 100);
                sb.Append(';').Append(j.JobId).Append(':').Append((int)j.State)
                  .Append(':').Append(j.AssignedMachineId)
                  .Append(':').Append(j.CompletedCycles).Append('/').Append(j.TotalCycles)
                  .Append(':').Append(j.ActiveWorkerCount)
                  .Append(':').Append(pct).Append(':').Append(j.StatusKey)
                  .Append(':').Append(j.OrderGroupId).Append(':').Append(j.IsPrerequisite ? 'P' : 'R')
                  .Append(':').Append((int)MathF.Ceiling(j.EstimatedRemainingSeconds));
            }
            return sb.ToString();
        }
    }
}
#endif
