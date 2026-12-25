#if CLIENT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.Storage;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Redesigned terminal tab for ME Drives and Linked Storage Buses / IO Boxes.
    /// Features grouped navigation, one-click ship container linking/unlinking,
    /// instant-apply rules with focus-loss auto-commit, visual cell gauges,
    /// and live cabinet item inspection.
    /// </summary>
    public sealed partial class XeNetworkManagerTab
    {

        private void LocateEntityById(ushort entityId)
        {
            if (entityId == 0) { return; }
            string label = $"{GetEntityName(entityId, "Device")} ({GetRoomName(entityId)})";
            XeCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.Instance.SetFeedback(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
        }

        private void RebuildDetailsPane(bool force)
        {
            if (detailsListBox == null || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;

            if (selectedKind == SourceKind.Drive && FindDriveEntry(dir, selectedEntityId, out var drive))
            {
                RebuildDriveDetails(drive, force);
            }
            else if (selectedKind == SourceKind.Bus && FindBusEntry(dir, selectedEntityId, out var bus))
            {
                RebuildBusDetails(bus, force);
            }
            else if (selectedKind == SourceKind.Virtual)
            {
                RebuildVirtualDetails(dir, force);
            }
            else
            {
                if (!force && lastDetailsSignature == "NONE") { return; }
                lastDetailsSignature = "NONE";
                lastDetailsStructureSignature = string.Empty;
                driveCellRowCache.Clear();
                busItemRowCache.Clear();
                if (detailsHeaderLabel != null)
                {
                    detailsHeaderLabel.Text = TextManager.Get("xe.ui.networkhint").Fallback("Real-Time Storage Details");
                }
                detailsListBox.ClearChildren();
            }
        }

        private void RebuildDriveDetails(XeNetDriveDirectoryEntry drive, bool force)
        {
            var cells = drive.Cells ?? Array.Empty<XeNetCellSummary>();
            var driveItem = Entity.FindEntityByID(drive.DriveId) as Item;
            var driveInv = driveItem != null && !driveItem.Removed ? driveItem.GetComponent<ItemContainer>()?.Inventory : null;
            int totalSlots = driveInv != null
                ? (driveItem!.GetComponent<XeTerminalComponent>() != null ? Math.Min(driveInv.Capacity, 6) : driveInv.Capacity)
                : 10;
            int width = Math.Max(220, detailsListBox!.Content.Rect.Width - 10);

            var summaryLookup = new Dictionary<ushort, XeNetCellSummary>();
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].CellId != 0) { summaryLookup[cells[i].CellId] = cells[i]; }
            }

            var rowModels = new List<(bool IsEnergy, int SlotNum, ushort CellId, string Name, ItemPrefab? Prefab, XeNetCellSummary Summary, float ChargeRatio, float StoredWMin, float CapWMin)>();
            int emptySlots = 0;

            var sigSb = new StringBuilder(128);
            var structSb = new StringBuilder(128);
            structSb.Append("DRV:").Append(drive.DriveId).Append(':').Append(totalSlots).Append(':').Append(width).Append('|');
            sigSb.Append("DRV:").Append(drive.DriveId).Append(':').Append(totalSlots).Append('|');

            if (driveInv != null)
            {
                for (int s = 0; s < totalSlots; s++)
                {
                    var item = driveInv.GetItemAt(s);
                    if (item == null || item.Removed)
                    {
                        emptySlots++;
                        sigSb.Append("E;");
                        structSb.Append("E;");
                        continue;
                    }
                    if (item.GetComponent<XeEnergyCellComponent>() is { } eCell)
                    {
                        sigSb.Append("P").Append(item.ID).Append(':').Append((int)MathF.Round(eCell.ChargeRatio * 100f)).Append(';');
                        structSb.Append("P").Append(item.ID).Append(';');
                        rowModels.Add((true, s + 1, item.ID, item.Name, item.Prefab, default, eCell.ChargeRatio, eCell.StoredWMin, eCell.CapacityWMin));
                    }
                    else if (summaryLookup.TryGetValue(item.ID, out var sum))
                    {
                        sigSb.Append("S").Append(sum.CellId).Append(':').Append(sum.UsedBytes).Append('/').Append(sum.MaxBytes).Append(':').Append(sum.StoredItemCount).Append(';');
                        structSb.Append("S").Append(sum.CellId).Append(';');
                        rowModels.Add((false, s + 1, item.ID, item.Name, item.Prefab, sum, 0f, 0f, 0f));
                    }
                    else if (item.GetComponent<XeStorageCellComponent>() is { } sCell)
                    {
                        var fallbackSum = new XeNetCellSummary
                        {
                            CellId = item.ID,
                            PrefabId = item.Prefab.Identifier,
                            UsedBytes = sCell.UsedBytes,
                            MaxBytes = sCell.MaxBytes,
                            UsedTypes = sCell.UsedTypes,
                            MaxTypes = sCell.MaxTypes,
                            StoredItemCount = sCell.StoredItemCount
                        };
                        sigSb.Append("S").Append(fallbackSum.CellId).Append(':').Append(fallbackSum.UsedBytes).Append('/').Append(fallbackSum.MaxBytes).Append(':').Append(fallbackSum.StoredItemCount).Append(';');
                        structSb.Append("S").Append(fallbackSum.CellId).Append(';');
                        rowModels.Add((false, s + 1, item.ID, item.Name, item.Prefab, fallbackSum, 0f, 0f, 0f));
                    }
                    else
                    {
                        sigSb.Append("U").Append(item.ID).Append(';');
                        structSb.Append("U").Append(item.ID).Append(';');
                    }
                }
            }
            else
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    var sum = cells[i];
                    ItemPrefab? cellPrefab = !sum.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(sum.PrefabId, out var prefab)
                        ? prefab
                        : null;
                    string name = cellPrefab != null ? cellPrefab.Name.Value : sum.PrefabId.Value;
                    if (sum.MaxBytes <= 0 && IsEnergyCellSummary(sum))
                    {
                        float ratio;
                        float storedWMin;
                        float capWMin;
                        string displayName = name;
                        ItemPrefab? displayPrefab = cellPrefab;
                        if (Entity.FindEntityByID(sum.CellId) is Item eItem && !eItem.Removed && eItem.GetComponent<XeEnergyCellComponent>() is { } eCell)
                        {
                            displayName = eItem.Name;
                            displayPrefab = eItem.Prefab;
                            ratio = eCell.ChargeRatio;
                            storedWMin = eCell.StoredWMin;
                            capWMin = eCell.CapacityWMin;
                        }
                        else
                        {
                            capWMin = ResolveEnergyCellCapacityWMin(sum.PrefabId);
                            var poolSnap = XeEnergyPoolService.GetSnapshot(GetTerminalSubmarineId());
                            ratio = poolSnap.CapacityWMin > 0.01f ? Math.Clamp(poolSnap.ChargeRatio, 0f, 1f) : 0f;
                            storedWMin = capWMin * ratio;
                        }
                        sigSb.Append("P").Append(sum.CellId).Append(':').Append((int)MathF.Round(ratio * 100f)).Append(';');
                        structSb.Append("P").Append(sum.CellId).Append(';');
                        rowModels.Add((true, i + 1, sum.CellId, displayName, displayPrefab, sum, ratio, storedWMin, capWMin));
                    }
                    else
                    {
                        sigSb.Append("C").Append(sum.CellId).Append(':').Append(sum.UsedBytes).Append('/').Append(sum.MaxBytes).Append(':').Append(sum.StoredItemCount).Append(';');
                        structSb.Append("C").Append(sum.CellId).Append(';');
                        rowModels.Add((false, i + 1, sum.CellId, name, cellPrefab, sum, 0f, 0f, 0f));
                    }
                }
                emptySlots = Math.Max(0, totalSlots - cells.Length);
            }

            string sig = sigSb.ToString();
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            GetDriveSlotUsage(drive, out int occupiedCount, out _);
            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = TextManager.GetWithVariables(
                    "xe.net.drivecells.header",
                    ("%1", occupiedCount.ToString(CultureInfo.InvariantCulture)),
                    ("%2", totalSlots.ToString(CultureInfo.InvariantCulture)))
                    .Fallback($"Inserted Cell Utilization ({occupiedCount} / {totalSlots} slots)");
            }

            string targetKey = $"DRV:{drive.DriveId}";
            bool sameTarget = string.Equals(targetKey, lastDetailsTargetKey, StringComparison.Ordinal);
            lastDetailsTargetKey = targetKey;

            string structSig = structSb.Append("|O").Append(occupiedCount).Append("|E").Append(emptySlots).ToString();
            if (!force &&
                sameTarget &&
                string.Equals(structSig, lastDetailsStructureSignature, StringComparison.Ordinal) &&
                driveCellRowCache.Count == rowModels.Count)
            {
                string typeTag = TextManager.Get("xe.ui.types").Fallback("Types").Value;
                for (int i = 0; i < rowModels.Count; i++)
                {
                    var rm = rowModels[i];
                    var rowRef = driveCellRowCache[i];
                    if (rm.IsEnergy)
                    {
                        Color barColor = rm.ChargeRatio > 0.25f ? GUIStyle.Green : GUIStyle.Orange;
                        rowRef.Bar.BarSize = Math.Clamp(rm.ChargeRatio, 0f, 1f);
                        rowRef.Bar.Color = barColor;
                        int pct = (int)MathF.Round(rm.ChargeRatio * 100f);
                        rowRef.BarLabel.Text = $"{rm.StoredWMin * 0.06f:0.#} / {rm.CapWMin * 0.06f:0.#} kJ ({pct}%)";
                    }
                    else
                    {
                        var sum = rm.Summary;
                        if (rowRef.MetaLabel != null)
                        {
                            rowRef.MetaLabel.Text = $"{typeTag} {sum.UsedTypes}/{sum.MaxTypes}, ×{sum.StoredItemCount}";
                        }
                        float ratio = sum.MaxBytes > 0 ? Math.Clamp((float)sum.UsedBytes / sum.MaxBytes, 0f, 1f) : 0f;
                        rowRef.Bar.BarSize = ratio;
                        rowRef.Bar.Color = GetUtilizationColor(ratio);
                        int pct = (int)MathF.Round(ratio * 100f);
                        rowRef.BarLabel.Text = $"{sum.UsedBytes:N0} / {sum.MaxBytes:N0} B ({pct}%)";
                    }
                }
                return;
            }

            float prevScroll = sameTarget ? detailsListBox!.BarScroll : 0f;
            lastDetailsStructureSignature = structSig;
            detailsListBox!.ClearChildren();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();

            for (int i = 0; i < rowModels.Count; i++)
            {
                var rm = rowModels[i];
                if (rm.IsEnergy)
                {
                    AddEnergyCellGaugeRow(rm.SlotNum, rm.Name, rm.Prefab, rm.ChargeRatio, rm.StoredWMin, rm.CapWMin, width);
                }
                else
                {
                    AddStorageCellGaugeRow(rm.SlotNum, rm.Name, rm.Prefab, rm.Summary, width);
                }
            }

            if (occupiedCount == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.net.drivecells.empty").Fallback("No ME storage cells inserted in this drive"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }

            if (emptySlots > 0)
            {
                int firstEmpty = Math.Max(1, totalSlots - emptySlots + 1);
                string rangeText = emptySlots == 1 ? $"{firstEmpty}" : $"{firstEmpty}–{totalSlots} (×{emptySlots})";
                new GUITextBlock(
                    new RectTransform(new Point(width, 26), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.GetWithVariable("xe.net.cell.emptyname", "%1", rangeText)
                        .Fallback($"Empty Cell Slot(s): {emptySlots}"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }

            XeUiChromeHelper.FlushListBox(detailsListBox, prevScroll);
        }

        private void AddStorageCellGaugeRow(int slotNum, string cellName, ItemPrefab? prefab, XeNetCellSummary sum, int width)
        {
            if (detailsListBox == null) { return; }
            var card = new GUIFrame(new RectTransform(new Point(width, 46), detailsListBox.Content.RectTransform, isFixedSize: true) { MinSize = new Point(0, 46), MaxSize = new Point(int.MaxValue, 46) }, "ListBoxElement")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.86f), card.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };

            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (sprite != null)
            {
                new GUIImage(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), sprite, scaleToFit: true)
                {
                    Color = prefab!.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor,
                    CanBeFocused = false
                };
            }
            else
            {
                new GUIFrame(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), null)
                {
                    Color = Color.Transparent,
                    CanBeFocused = false
                };
            }

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.90f, 1f), row.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f,
                CanBeFocused = false
            };

            var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.44f), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                CanBeFocused = false
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.58f, 1f), topRow.RectTransform),
                $"#{slotNum} {cellName}",
                Color.LightCyan,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            string typeTag = TextManager.Get("xe.ui.types").Fallback("Types").Value;
            string metaText = $"{typeTag} {sum.UsedTypes}/{sum.MaxTypes}, ×{sum.StoredItemCount}";
            var metaLbl = new GUITextBlock(
                new RectTransform(new Vector2(0.42f, 1f), topRow.RectTransform),
                metaText,
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            float ratio = sum.MaxBytes > 0 ? Math.Clamp((float)sum.UsedBytes / sum.MaxBytes, 0f, 1f) : 0f;
            Color barColor = GetUtilizationColor(ratio);
            var bar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.48f), col.RectTransform), ratio, barColor)
            {
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.98f, 0.84f), bar.RectTransform, Anchor.Center), style: null)
            {
                Color = XeUiPalette.BackdropDim,
                CanBeFocused = false
            };

            int pct = (int)MathF.Round(ratio * 100f);
            var barLbl = new GUITextBlock(
                new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center),
                $"{sum.UsedBytes:N0} / {sum.MaxBytes:N0} B ({pct}%)",
                XeUiPalette.TextPanelLight,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            driveCellRowCache.Add(new DriveCellRowRefs
            {
                IsEnergy = false,
                MetaLabel = metaLbl,
                Bar = bar,
                BarLabel = barLbl
            });
        }

        private void AddEnergyCellGaugeRow(int slotNum, string cellName, ItemPrefab? prefab, float chargeRatio, float storedWMin, float capWMin, int width)
        {
            if (detailsListBox == null) { return; }
            var card = new GUIFrame(new RectTransform(new Point(width, 46), detailsListBox.Content.RectTransform, isFixedSize: true) { MinSize = new Point(0, 46), MaxSize = new Point(int.MaxValue, 46) }, "ListBoxElement")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.86f), card.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };

            var sprite = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (sprite != null)
            {
                new GUIImage(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), sprite, scaleToFit: true)
                {
                    Color = prefab!.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor,
                    CanBeFocused = false
                };
            }
            else
            {
                new GUIFrame(new RectTransform(new Vector2(0.08f, 0.90f), row.RectTransform, Anchor.CenterLeft), null)
                {
                    Color = Color.Transparent,
                    CanBeFocused = false
                };
            }

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.90f, 1f), row.RectTransform), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.08f,
                CanBeFocused = false
            };

            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.44f), col.RectTransform),
                $"#{slotNum} {cellName}",
                Color.LightGreen,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            Color barColor = chargeRatio > 0.25f ? GUIStyle.Green : GUIStyle.Orange;
            var bar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.48f), col.RectTransform), chargeRatio, barColor)
            {
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.98f, 0.84f), bar.RectTransform, Anchor.Center), style: null)
            {
                Color = XeUiPalette.BackdropDim,
                CanBeFocused = false
            };
            int pct = (int)MathF.Round(chargeRatio * 100f);
            float storedKj = storedWMin * 0.06f;
            float capKj = capWMin * 0.06f;
            var barLbl = new GUITextBlock(
                new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center),
                $"{storedKj:0.#} / {capKj:0.#} kJ ({pct}%)",
                XeUiPalette.TextPanelLight,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                Shadow = true,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            driveCellRowCache.Add(new DriveCellRowRefs
            {
                IsEnergy = true,
                Bar = bar,
                BarLabel = barLbl
            });
        }

        private void RebuildBusDetails(XeNetBusDirectoryEntry bus, bool force)
        {
            ushort[] cabIds = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };

            int usedSlots;
            int totalSlots;
            int extraTypes;
            bool containerReachable;
            XeNetBusItemSummary[] items;

            bool hasServerSnapshot = bus.TotalSlots > 0 || (bus.PreviewItems != null && bus.PreviewItems.Length > 0);
            if (!Authority.IsServerAuthority && hasServerSnapshot)
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
                extraTypes = Math.Max(0, bus.ExtraItemTypeCount);
                items = bus.PreviewItems ?? Array.Empty<XeNetBusItemSummary>();
                containerReachable = true;
            }
            else
            {
                items = CollectLocalBusPreview(cabIds, out usedSlots, out totalSlots, out extraTypes, out int validCabs);
                containerReachable = validCabs > 0;
                if ((!containerReachable || (items.Length == 0 && totalSlots == 0)) && hasServerSnapshot)
                {
                    usedSlots = bus.UsedSlots;
                    totalSlots = bus.TotalSlots;
                    extraTypes = Math.Max(0, bus.ExtraItemTypeCount);
                    items = bus.PreviewItems ?? Array.Empty<XeNetBusItemSummary>();
                    containerReachable = true;
                }
            }

            int width = Math.Max(220, detailsListBox!.Content.Rect.Width - 10);
            bool showQuickAdd = configDrawerExpanded;
            bool isQuotaRole = workingBus.Role == XeBusRole.PickupOut;
            var sigSb = new StringBuilder(160);
            var structSb = new StringBuilder(160);
            structSb.Append("BUS:").Append(bus.BusId).Append(':').Append(containerReachable ? '1' : '0')
                    .Append(':').Append(showQuickAdd ? 'Q' : 'N').Append(isQuotaRole ? 'P' : 'K')
                    .Append(':').Append(items.Length).Append(':').Append(extraTypes).Append(':').Append(width).Append('|');
            sigSb.Append("BUS:").Append(bus.BusId).Append(':').Append(containerReachable ? '1' : '0')
                 .Append(':').Append(showQuickAdd ? 'Q' : 'N').Append(isQuotaRole ? 'P' : 'K')
                 .Append(':').Append(usedSlots).Append('/').Append(totalSlots)
                 .Append(':').Append(extraTypes).Append('|');

            for (int i = 0; i < items.Length; i++)
            {
                var it = items[i];
                structSb.Append(it.PrefabId.Value).Append(':').Append(it.Flags).Append(';');
                sigSb.Append(it.PrefabId.Value).Append(':').Append(it.Flags).Append(':').Append(it.Count).Append(';');
            }

            string sig = sigSb.ToString();
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = containerReachable
                    ? TextManager.GetWithVariables(
                        "xe.net.cabcontents.header",
                        ("%1", usedSlots.ToString(CultureInfo.InvariantCulture)),
                        ("%2", totalSlots.ToString(CultureInfo.InvariantCulture)))
                        .Fallback($"Live Container Contents ({usedSlots} / {totalSlots} slots)")
                    : TextManager.Get("xe.bus.linkedcabinets").Fallback("Linked Containers");
            }

            string targetKey = $"BUS:{bus.BusId}";
            bool sameTarget = string.Equals(targetKey, lastDetailsTargetKey, StringComparison.Ordinal);
            lastDetailsTargetKey = targetKey;

            string structSig = structSb.ToString();
            if (!force &&
                sameTarget &&
                containerReachable &&
                items.Length > 0 &&
                string.Equals(structSig, lastDetailsStructureSignature, StringComparison.Ordinal) &&
                busItemRowCache.Count == items.Length)
            {
                for (int i = 0; i < items.Length; i++)
                {
                    var entry = items[i];
                    var rowRef = busItemRowCache[i];
                    if (rowRef.IsIoOverflow && rowRef.OverflowText != null)
                    {
                        string itemName = ResolvePrefabDisplayName(entry.PrefabId);
                        string msg = TextManager.GetWithVariables(
                            "xe.net.cabcontents.iooverflow",
                            ("%1", entry.Count.ToString(CultureInfo.InvariantCulture)),
                            ("%2", itemName))
                            .Fallback($"[IO Overflow] +{entry.Count} stacked: {itemName}").Value;
                        rowRef.OverflowText.SetRichText(msg);
                    }
                    else if (rowRef.CountLabel != null)
                    {
                        rowRef.CountLabel.Text = $"×{entry.Count}";
                    }
                }
                return;
            }

            float prevScroll = sameTarget ? detailsListBox.BarScroll : 0f;
            lastDetailsStructureSignature = structSig;
            detailsListBox.ClearChildren();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();

            if (!containerReachable)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.net.cabcontents.offline").Fallback("(Container instance unavailable or unloaded)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
                XeUiChromeHelper.FlushListBox(detailsListBox, 0f);
                return;
            }

            if (items.Length == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 32), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.net.cabcontents.empty").Fallback("(Container is currently empty)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
                XeUiChromeHelper.FlushListBox(detailsListBox, 0f);
                return;
            }

            string degradedTag = TextManager.Get("xe.ui.degraded").Fallback("Low").Value;
            string nestedTag = TextManager.Get("xe.net.cabcontents.nested").Fallback("Inside").Value;
            int rowIdx = 0;

            for (int i = 0; i < items.Length; i++)
            {
                var entry = items[i];
                string itemName = ResolvePrefabDisplayName(entry.PrefabId);
                bool isIoOverflow = (entry.Flags & XeNetBusItemFlags.IoOverflow) != 0;
                bool isNested = (entry.Flags & XeNetBusItemFlags.Nested) != 0;
                bool isDegraded = (entry.Flags & XeNetBusItemFlags.Degraded) != 0;

                if (isIoOverflow)
                {
                    var tb = new GUITextBlock(
                        new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform, isFixedSize: true),
                        string.Empty,
                        GUIStyle.Orange,
                        GUIStyle.SmallFont,
                        Alignment.CenterLeft)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                    string msg = TextManager.GetWithVariables(
                        "xe.net.cabcontents.iooverflow",
                        ("%1", entry.Count.ToString(CultureInfo.InvariantCulture)),
                        ("%2", itemName))
                        .Fallback($"[IO Overflow] +{entry.Count} stacked: {itemName}").Value;
                    tb.SetRichText(msg);
                    busItemRowCache.Add(new BusItemRowRefs { IsIoOverflow = true, OverflowText = tb });
                    continue;
                }

                var rowFrame = new GUIFrame(new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    CanBeFocused = false
                };
                rowIdx++;
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.018f,
                    CanBeFocused = false
                };

                ItemPrefab? itemPrefab = !entry.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(entry.PrefabId, out var resolvedPrefab)
                    ? resolvedPrefab
                    : null;
                var itemSprite = itemPrefab?.InventoryIcon ?? itemPrefab?.Sprite;
                if (itemSprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.065f, 0.92f), rowLayout.RectTransform, Anchor.CenterLeft), itemSprite, scaleToFit: true)
                    {
                        Color = itemPrefab!.InventoryIcon != null ? itemPrefab.InventoryIconColor : itemPrefab.SpriteColor,
                        CanBeFocused = false
                    };
                }

                string itemLabel = isNested ? $"  > {itemName} ({nestedTag})" : itemName;
                if (isDegraded)
                {
                    itemLabel = $"{itemLabel} ({degradedTag})";
                }
                Color itemColor = isDegraded
                    ? ChipDenyColor
                    : (isNested ? new Color(165, 205, 215) : GUIStyle.TextColorNormal);

                bool rowQuickAdd = showQuickAdd && !entry.PrefabId.IsEmpty;
                float nameRelW = rowQuickAdd
                    ? (itemSprite != null ? 0.64f : 0.70f)
                    : (itemSprite != null ? 0.72f : 0.78f);
                float countRelW = rowQuickAdd ? 0.14f : 0.19f;

                new GUITextBlock(new RectTransform(new Vector2(nameRelW, 1f), rowLayout.RectTransform), itemLabel, itemColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var countLbl = new GUITextBlock(new RectTransform(new Vector2(countRelW, 1f), rowLayout.RectTransform), $"×{entry.Count}", isNested ? new Color(155, 210, 220) : Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                if (rowQuickAdd)
                {
                    Identifier capturedId = entry.PrefabId;
                    XeUiChromeHelper.CreateFramedIconButton(
                        new RectTransform(new Vector2(0.88f, 0.88f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                        XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionFilter),
                        TextManager.Get("xe.net.quickadd.filter.tip").Fallback("Add to storage filter above"),
                        () => OnItemDroppedToTagPicker(capturedId),
                        out _,
                        ChipAllowColor,
                        iconScale: 0.72f);

                    string ctxTipKey = isQuotaRole ? "xe.net.quickadd.quota.tip" : "xe.net.quickadd.keep.tip";
                    string ctxTipFallback = isQuotaRole ? "Add to stock quota above (+1)" : "Add to keep list above (+1)";
                    Color ctxColor = isQuotaRole ? XeRuleIconHelper.QuotaColor : XeRuleIconHelper.KeepColor;
                    XeUiChromeHelper.CreateFramedIconButton(
                        new RectTransform(new Vector2(0.88f, 0.88f), rowLayout.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                        XeRuleIconHelper.GetUiIconSprite(isQuotaRole ? XeUiIcon.ActionQuota : XeUiIcon.PinCorner),
                        TextManager.Get(ctxTipKey).Fallback(ctxTipFallback),
                        () => OnItemDroppedToContextStrip(capturedId),
                        out _,
                        ctxColor,
                        iconScale: 0.72f);
                }
                busItemRowCache.Add(new BusItemRowRefs { IsIoOverflow = false, CountLabel = countLbl });
            }

            if (extraTypes > 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(width, 26), detailsListBox.Content.RectTransform, isFixedSize: true),
                    TextManager.GetWithVariable("xe.net.cabcontents.more", "%1", extraTypes.ToString(CultureInfo.InvariantCulture))
                        .Fallback($"... +{extraTypes} more item type(s)"),
                    DimHintColor,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }

            XeUiChromeHelper.FlushListBox(detailsListBox, prevScroll);
        }

        private static XeNetBusItemSummary[] CollectLocalBusPreview(
            ushort[] cabIds,
            out int usedSlots,
            out int totalSlots,
            out int extraTypes,
            out int validCabs)
        {
            usedSlots = 0;
            totalSlots = 0;
            extraTypes = 0;
            validCabs = 0;

            if (cabIds.Length == 1)
            {
                if (Entity.FindEntityByID(cabIds[0]) is Item singleCab && !singleCab.Removed)
                {
                    validCabs = 1;
                    return XeCommandBus.BuildBusContentPreview(singleCab, out usedSlots, out totalSlots, out extraTypes, maxPreviewEntries: 40);
                }
                return Array.Empty<XeNetBusItemSummary>();
            }

            var merged = new Dictionary<(Identifier PrefabId, byte Flags), int>();
            for (int c = 0; c < cabIds.Length; c++)
            {
                if (Entity.FindEntityByID(cabIds[c]) is not Item cabItem || cabItem.Removed) { continue; }
                validCabs++;
                var part = XeCommandBus.BuildBusContentPreview(cabItem, out int u, out int t, out _, maxPreviewEntries: 128);
                usedSlots += u;
                totalSlots += t;
                for (int i = 0; i < part.Length; i++)
                {
                    var key = (part[i].PrefabId, part[i].Flags);
                    merged.TryGetValue(key, out int prev);
                    merged[key] = prev + part[i].Count;
                }
            }

            if (merged.Count == 0) { return Array.Empty<XeNetBusItemSummary>(); }

            var list = new List<XeNetBusItemSummary>(merged.Count);
            foreach (var kv in merged)
            {
                list.Add(new XeNetBusItemSummary { PrefabId = kv.Key.PrefabId, Flags = kv.Key.Flags, Count = kv.Value });
            }
            list.Sort((a, b) =>
            {
                static int Rank(byte f) => (f & XeNetBusItemFlags.IoOverflow) != 0 ? 0 : ((f & XeNetBusItemFlags.Nested) != 0 ? 2 : 1);
                int rCmp = Rank(a.Flags).CompareTo(Rank(b.Flags));
                if (rCmp != 0) { return rCmp; }
                int cCmp = b.Count.CompareTo(a.Count);
                return cCmp != 0 ? cCmp : string.Compare(a.PrefabId.Value, b.PrefabId.Value, StringComparison.OrdinalIgnoreCase);
            });

            if (list.Count <= 40) { return list.ToArray(); }
            extraTypes = list.Count - 40;
            return list.GetRange(0, 40).ToArray();
        }

        private static string ResolvePrefabDisplayName(Identifier prefabId)
        {
            if (!prefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) && !string.IsNullOrEmpty(prefab.Name?.Value))
            {
                return prefab.Name.Value;
            }
            return prefabId.Value;
        }

        private void RebuildVirtualDetails(XeNetGridDirectorySync dir, bool force)
        {
            var virt = dir.VirtualContainerIds ?? Array.Empty<ushort>();
            string sig = $"VIRT:{virt.Length}";
            if (!force && string.Equals(sig, lastDetailsSignature, StringComparison.Ordinal)) { return; }
            lastDetailsSignature = sig;

            if (detailsHeaderLabel != null)
            {
                detailsHeaderLabel.Text = $"{TextManager.Get("xe.ui.virtualcabs").Fallback("Auto-Mounted")} ({virt.Length})";
            }

            string targetKey = "VIRT";
            bool sameTarget = string.Equals(targetKey, lastDetailsTargetKey, StringComparison.Ordinal);
            float prevScroll = sameTarget ? detailsListBox!.BarScroll : 0f;
            lastDetailsTargetKey = targetKey;
            lastDetailsStructureSignature = string.Empty;

            detailsListBox!.ClearChildren();
            driveCellRowCache.Clear();
            busItemRowCache.Clear();
            int width = Math.Max(220, detailsListBox.Content.Rect.Width - 10);
            int limit = Math.Min(virt.Length, 48);
            for (int i = 0; i < limit; i++)
            {
                ushort cabId = virt[i];
                var row = new GUILayoutGroup(new RectTransform(new Point(width, 28), detailsListBox.Content.RectTransform, isFixedSize: true), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true
                };
                string label = $"[{GetRoomName(cabId)}] {GetEntityName(cabId, "Container")}";
                new GUITextBlock(new RectTransform(new Vector2(0.76f, 1f), row.RectTransform), label, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var locBtn = new GUIButton(new RectTransform(new Vector2(0.24f, 0.88f), row.RectTransform), TextManager.Get("xe.ui.locate").Fallback("Locate"), Alignment.Center, "GUIButtonSmallFreeScale")
                {
                    OnClicked = (_, _) =>
                    {
                        LocateEntityById(cabId);
                        return true;
                    }
                };
                locBtn.TextBlock.AutoScaleHorizontal = true;
                XeCabinetLocatorOverlay.AttachHoldPan(locBtn, () => cabId, () => label);
            }

            XeUiChromeHelper.FlushListBox(detailsListBox, prevScroll);
        }

        private void UpdateMinimapBeacons()
        {
            bool radarVisible = minimapWidget != null && minimapWidget.Visible;
            bool pickerVisible = roomPickerPopover != null && roomPickerPopover.Visible && roomPickerMap != null;
            if ((!radarVisible && !pickerVisible) || !currentDirectory.HasValue) { return; }
            var dir = currentDirectory.Value;
            var beacons = new List<XeMinimapBeacon>();

            if (dir.Drives != null)
            {
                for (int i = 0; i < dir.Drives.Length; i++)
                {
                    var d = dir.Drives[i];
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = d.DriveId,
                        Color = Color.Cyan,
                        Label = GetEntityName(d.DriveId, "Drive"),
                        FillRatio = 0.5f
                    });
                }
            }

            if (dir.Buses != null)
            {
                for (int i = 0; i < dir.Buses.Length; i++)
                {
                    var b = dir.Buses[i];
                    GetBusSlotSummary(b, out int used, out int cap);
                    beacons.Add(new XeMinimapBeacon
                    {
                        EntityId = b.BusId,
                        Color = b.Rule.Role == XeBusRole.PickupOut ? Color.LightGreen : (b.Rule.Role == XeBusRole.BufferIn ? Color.Yellow : Color.LightBlue),
                        Label = GetBusDisplayName(b),
                        FillRatio = cap > 0 ? Math.Clamp((float)used / cap, 0f, 1f) : 0f
                    });
                }
            }

            if (radarVisible)
            {
                minimapWidget!.SelectedRoomName = leftRoomFilter;
                minimapWidget.SetBeacons(beacons, selectedEntityId);
            }
            if (pickerVisible)
            {
                roomPickerMap!.SelectedRoomName = leftRoomFilter;
                roomPickerMap.SetBeacons(beacons, selectedEntityId);
            }
        }

        // Helpers

        private int GetTerminalSubmarineId()
        {
            return Entity.FindEntityByID(terminalId) is Item item && !item.Removed
                ? item.Submarine?.ID ?? 0
                : 0;
        }

        private static bool IsEnergyCellSummary(XeNetCellSummary sum)
        {
            return !sum.PrefabId.IsEmpty &&
                   sum.PrefabId.Value.Contains("energy", StringComparison.OrdinalIgnoreCase);
        }

        private static float ResolveEnergyCellCapacityWMin(Identifier prefabId)
        {
            if (!prefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(prefabId, out var prefab) && prefab?.ConfigElement != null)
            {
                foreach (var child in prefab.ConfigElement.Elements())
                {
                    if (string.Equals(child.Name.LocalName, "XeEnergyCellComponent", StringComparison.OrdinalIgnoreCase))
                    {
                        return child.GetAttributeFloat("CapacityWMin", 2500f);
                    }
                }
            }
            return 2500f;
        }

        private static Color GetUtilizationColor(float ratio)
        {
            if (ratio >= 0.90f) { return new Color(225, 85, 70); }
            if (ratio >= 0.70f) { return new Color(230, 175, 65); }
            return new Color(75, 195, 130);
        }

        private static void GetDriveSlotUsage(XeNetDriveDirectoryEntry drive, out int occupied, out int cap)
        {
            if (Entity.FindEntityByID(drive.DriveId) is Item driveItem && !driveItem.Removed &&
                driveItem.GetComponent<ItemContainer>()?.Inventory is { } inv)
            {
                cap = inv.Capacity;
                occupied = 0;
                for (int i = 0; i < inv.Capacity; i++)
                {
                    var it = inv.GetItemAt(i);
                    if (it != null && !it.Removed) { occupied++; }
                }
                return;
            }

            cap = 10;
            occupied = drive.Cells?.Length ?? 0;
        }

        private static void GetBusSlotSummary(XeNetBusDirectoryEntry bus, out int usedSlots, out int totalSlots)
        {
            if (!Authority.IsServerAuthority && (bus.TotalSlots > 0 || bus.UsedSlots > 0))
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
                return;
            }

            usedSlots = 0;
            totalSlots = 0;
            ushort[] ids = bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 0
                ? bus.LinkedContainerIds
                : new[] { bus.BusId };

            for (int i = 0; i < ids.Length; i++)
            {
                if (Entity.FindEntityByID(ids[i]) is not Item item || item.Removed) { continue; }
                foreach (var ic in item.GetComponents<ItemContainer>())
                {
                    var inv = ic?.Inventory;
                    if (inv == null) { continue; }
                    totalSlots += inv.Capacity;
                    for (int s = 0; s < inv.Capacity; s++)
                    {
                        if (inv.GetItemAt(s) != null) { usedSlots++; }
                    }
                }
            }

            if (totalSlots == 0 && (bus.TotalSlots > 0 || bus.UsedSlots > 0))
            {
                usedSlots = bus.UsedSlots;
                totalSlots = bus.TotalSlots;
            }
        }

        private static string GetBusDisplayName(XeNetBusDirectoryEntry bus)
        {
            if (bus.LinkedContainerIds != null && bus.LinkedContainerIds.Length > 1)
            {
                return $"{GetEntityName(bus.BusId, "Bus")} ({bus.LinkedContainerIds.Length})";
            }
            return GetEntityName(bus.BusId, "Cabinet");
        }

        private static string GetEntityName(ushort entityId, string fallback) => XeUiPalette.GetEntityName(entityId, fallback);

        private static string GetRoomName(ushort entityId) => XeUiPalette.GetRoomName(entityId);

        private static string FormatSignedPriority(int priority)
        {
            return priority > 0 ? $"+{priority}" : priority.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatPriorityBadge(int priority)
        {
            string val = FormatSignedPriority(priority);
            return TextManager.GetWithVariable("xe.net.priorityval", "%1", val).Fallback($"Pri {val}").Value;
        }

        private static string FormatAccessBadge(XeAccessMode mode)
        {
            return mode switch
            {
                XeAccessMode.ReadOnly => TextManager.Get("xe.net.badge.ro").Fallback("Read").Value,
                XeAccessMode.WriteOnly => TextManager.Get("xe.net.badge.wo").Fallback("Write").Value,
                _ => TextManager.Get("xe.net.badge.rw").Fallback("R/W").Value
            };
        }

        private static string FormatBusRoleBadge(XeNetBusDirectoryEntry bus)
        {
            return bus.Rule.Role switch
            {
                XeBusRole.BufferIn => TextManager.Get("xe.net.badge.buffer").Fallback("Buffer").Value,
                XeBusRole.PickupOut => TextManager.Get("xe.net.badge.pickup").Fallback("Restock").Value,
                _ => !string.IsNullOrWhiteSpace(bus.Rule.AllowTags) || !string.IsNullOrWhiteSpace(bus.Rule.DenyTags)
                    ? TextManager.Get("xe.net.badge.filtered").Fallback("Filter").Value
                    : TextManager.Get("xe.net.badge.storage").Fallback("Store").Value
            };
        }

        private static string FormatChannel(int channel)
        {
            string num = Math.Clamp(channel, 1, 99).ToString("D2", CultureInfo.InvariantCulture);
            return TextManager.GetWithVariable("xe.net.channel", "%1", num).Fallback($"CH {num}").Value;
        }

        private static string BuildDriveSummaryText(XeDriveConfig cfg)
        {
            if (cfg.AccessMode == XeAccessMode.ReadOnly)
            {
                return TextManager.Get("xe.drive.summary.ro").Value;
            }
            string priStr = FormatSignedPriority(cfg.Priority);
            if (cfg.Priority < 0)
            {
                return TextManager.GetWithVariable("xe.drive.summary.lockersfirst", "%1", priStr).Value;
            }
            if (cfg.Priority > 0)
            {
                return TextManager.GetWithVariable("xe.drive.summary.disksfirst", "%1", priStr).Value;
            }
            return TextManager.Get("xe.drive.summary.default").Value;
        }

        private static string BuildBusSummaryText(XeBusConfig cfg)
        {
            string priStr = FormatSignedPriority(cfg.Priority);
            if (cfg.Role == XeBusRole.BufferIn)
            {
                return TextManager.GetWithVariable("xe.bus.summary.bufferin", "%1", priStr).Value;
            }
            if (cfg.Role == XeBusRole.PickupOut)
            {
                return TextManager.GetWithVariable("xe.bus.summary.pickupout", "%1", priStr).Value;
            }

            string acc = FormatAccessBadge(cfg.AccessMode);
            bool hasFilter = !string.IsNullOrWhiteSpace(cfg.AllowTags) || !string.IsNullOrWhiteSpace(cfg.DenyTags);
            string key = hasFilter ? "xe.bus.summary.storagefiltered" : "xe.bus.summary.storage";
            return TextManager.GetWithVariables(key, ("%1", priStr), ("%2", acc)).Value;
        }

        private static bool FindDriveEntry(XeNetGridDirectorySync dir, ushort driveId, out XeNetDriveDirectoryEntry entry)
        {
            var arr = dir.Drives;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].DriveId == driveId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static bool FindBusEntry(XeNetGridDirectorySync dir, ushort busId, out XeNetBusDirectoryEntry entry)
        {
            var arr = dir.Buses;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].BusId == busId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static bool FindBridgeEntry(XeNetGridDirectorySync dir, ushort bridgeId, out XeNetWirelessBridgeEntry entry)
        {
            var arr = dir.WirelessBridges;
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i].BridgeId == bridgeId)
                    {
                        entry = arr[i];
                        return true;
                    }
                }
            }
            entry = default;
            return false;
        }

        private static void CreateRowLabel(GUILayoutGroup parent, float widthRatio, string key, string fallback)
        {
            new GUITextBlock(
                new RectTransform(new Vector2(widthRatio, 1f), parent.RectTransform),
                string.IsNullOrEmpty(key) ? fallback : TextManager.Get(key).Fallback(fallback),
                DimHintColor,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                Padding = new Vector4(2, 0, 2, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private static GUIButton CreateCompactButton(GUILayoutGroup parent, float widthRatio, string key, string fallback, Action onClick)
        {
            var text = string.IsNullOrEmpty(key) ? (LocalizedString)fallback : TextManager.Get(key).Fallback(fallback);
            var btn = new GUIButton(new RectTransform(new Vector2(widthRatio, 0.88f), parent.RectTransform), text, Alignment.Center, "GUIButtonSmallFreeScale")
            {
                OnClicked = (_, _) =>
                {
                    onClick();
                    return true;
                }
            };
            btn.TextBlock.Padding = new Vector4(3, 0, 3, 0);
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private GUITextBox CreateAutoCommitTextBox(GUILayoutGroup parent, float widthRatio, string tipKey, Action<string> onCommit)
        {
            var box = new GUITextBox(
                new RectTransform(new Vector2(widthRatio, 1f), parent.RectTransform),
                string.Empty,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = string.IsNullOrEmpty(tipKey) ? string.Empty : TextManager.Get(tipKey)
            };
            string textAtFocus = string.Empty;
            box.OnSelected += (_, _) =>
            {
                textAtFocus = box.Text ?? string.Empty;
            };
            box.OnEnterPressed += (_, text) =>
            {
                string next = text ?? string.Empty;
                textAtFocus = next;
                onCommit(next);
                return true;
            };
            box.OnTextChanged += (_, text) =>
            {
                if (!suppressControlEvents && string.IsNullOrEmpty(text))
                {
                    textAtFocus = string.Empty;
                    onCommit(string.Empty);
                }
                return true;
            };
            box.OnDeselected += (_, _) =>
            {
                string next = box.Text ?? string.Empty;
                if (!suppressControlEvents && !string.Equals(next, textAtFocus, StringComparison.Ordinal))
                {
                    textAtFocus = next;
                    onCommit(next);
                }
            };
            return box;
        }
    }
}
#endif
