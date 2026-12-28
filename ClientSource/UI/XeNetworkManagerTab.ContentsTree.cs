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
        private void LocateEntityById(ushort entityId)
        {
            if (entityId == 0) { return; }
            string label = $"{GetEntityName(entityId, "Device")} ({GetRoomName(entityId)})";
            XeCabinetLocatorOverlay.Highlight(new[] { entityId }, label);
            XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(terminalId);
            TerminalViewModel.SetFeedbackForTerminal(terminalId, XeCommandResult.Ok(1, "xe.msg.located"));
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
                ? GetEffectiveDriveCapacity(driveItem!, driveInv)
                : 10;
            int width = Math.Max(220, detailsListBox!.Content.Rect.Width - 10);

            var summaryLookup = new Dictionary<ushort, XeNetCellSummary>();
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].CellId != 0) { summaryLookup[cells[i].CellId] = cells[i]; }
            }

            var rowModels = new List<(bool IsEnergy, int SlotNum, ushort CellId, string Name, ItemPrefab? Prefab, XeNetCellSummary Summary, float ChargeRatio, float StoredWMin, float CapWMin)>();
            var emptySlotNumbers = new List<int>();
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
                        emptySlotNumbers.Add(s + 1);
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
                            if (Authority.IsClientOnly)
                            {
                                // On ClientOnly, an out-of-PVS energy cell cannot be queried from a local pool cache.
                                ratio = -1f;
                                storedWMin = 0f;
                            }
                            else
                            {
                                var poolSnap = XeEnergyPoolService.GetSnapshot(GetTerminalSubmarineId());
                                ratio = poolSnap.CapacityWMin > 0.01f ? Math.Clamp(poolSnap.ChargeRatio, 0f, 1f) : 0f;
                                storedWMin = capWMin * ratio;
                            }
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
                        if (rm.ChargeRatio < 0f)
                        {
                            rowRef.Bar.BarSize = 0f;
                            rowRef.Bar.Color = GUIStyle.TextColorDim;
                            rowRef.BarLabel.Text = rm.CapWMin > 0.01f ? $"{rm.CapWMin * 0.06f:0.#} kJ (--)" : "--";
                        }
                        else
                        {
                            Color barColor = rm.ChargeRatio > 0.25f ? GUIStyle.Green : GUIStyle.Orange;
                            rowRef.Bar.BarSize = Math.Clamp(rm.ChargeRatio, 0f, 1f);
                            rowRef.Bar.Color = barColor;
                            int pct = (int)MathF.Round(rm.ChargeRatio * 100f);
                            rowRef.BarLabel.Text = $"{rm.StoredWMin * 0.06f:0.#} / {rm.CapWMin * 0.06f:0.#} kJ ({pct}%)";
                        }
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
                string rangeText;
                if (emptySlotNumbers.Count == emptySlots)
                {
                    bool contiguous = emptySlots > 1 && emptySlotNumbers[^1] - emptySlotNumbers[0] == emptySlots - 1;
                    rangeText = emptySlots == 1
                        ? $"{emptySlotNumbers[0]}"
                        : (contiguous
                            ? $"{emptySlotNumbers[0]}–{emptySlotNumbers[^1]} (×{emptySlots})"
                            : $"{string.Join(", ", emptySlotNumbers)}");
                }
                else
                {
                    int firstEmpty = Math.Max(1, totalSlots - emptySlots + 1);
                    rangeText = emptySlots == 1 ? $"{firstEmpty}" : $"{firstEmpty}–{totalSlots} (×{emptySlots})";
                }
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

            XeUiKit.FlushListBox(detailsListBox, prevScroll);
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

            bool unknownCharge = chargeRatio < 0f;
            Color barColor = unknownCharge
                ? GUIStyle.TextColorDim
                : (chargeRatio > 0.25f ? GUIStyle.Green : GUIStyle.Orange);
            var bar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.48f), col.RectTransform), unknownCharge ? 0f : Math.Clamp(chargeRatio, 0f, 1f), barColor)
            {
                CanBeFocused = false
            };
            new GUIFrame(new RectTransform(new Vector2(0.98f, 0.84f), bar.RectTransform, Anchor.Center), style: null)
            {
                Color = XeUiPalette.BackdropDim,
                CanBeFocused = false
            };
            float storedKj = storedWMin * 0.06f;
            float capKj = capWMin * 0.06f;
            string barText = unknownCharge
                ? (capWMin > 0.01f ? $"{capKj:0.#} kJ (--)" : "--")
                : $"{storedKj:0.#} / {capKj:0.#} kJ ({(int)MathF.Round(chargeRatio * 100f)}%)";
            var barLbl = new GUITextBlock(
                new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center),
                barText,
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
            int visibleH = Math.Max(0, detailsListBox.Rect.Height - (int)Math.Ceiling(detailsListBox.Padding.Y + detailsListBox.Padding.W) - 4);
            int rowH = Math.Max(30, GUI.IntScale(32f));
            int childRowH = Math.Max(26, rowH - 4);
            int rowGap = Math.Max(0, detailsListBox.Spacing);
            bool showQuickAdd = configDrawerExpanded;
            bool isQuotaRole = workingBus.Role == XeBusRole.PickupOut;
            var sigSb = new StringBuilder(160);
            var structSb = new StringBuilder(160);
            structSb.Append("BUS:").Append(bus.BusId).Append(':').Append(containerReachable ? '1' : '0')
                    .Append(':').Append(showQuickAdd ? 'Q' : 'N').Append(isQuotaRole ? 'P' : 'K')
                    .Append(':').Append(items.Length).Append(':').Append(extraTypes).Append(':').Append(width)
                    .Append(":H").Append(visibleH).Append('|');
            sigSb.Append("BUS:").Append(bus.BusId).Append(':').Append(containerReachable ? '1' : '0')
                 .Append(':').Append(showQuickAdd ? 'Q' : 'N').Append(isQuotaRole ? 'P' : 'K')
                 .Append(':').Append(usedSlots).Append('/').Append(totalSlots)
                 .Append(':').Append(extraTypes).Append(":H").Append(visibleH).Append('|');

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
            // Fold third-party virtual overflow counts (e.g. IO Storage) natively into matching physical item rows.
            var ioOverflowById = new Dictionary<Identifier, int>();
            var hasPhysicalTopRow = new HashSet<Identifier>();
            for (int i = 0; i < items.Length; i++)
            {
                var entry = items[i];
                if (entry.PrefabId.IsEmpty) { continue; }
                bool isOv = (entry.Flags & XeNetBusItemFlags.IoOverflow) != 0;
                bool isNest = (entry.Flags & XeNetBusItemFlags.Nested) != 0;
                if (isOv)
                {
                    ioOverflowById.TryGetValue(entry.PrefabId, out int prev);
                    ioOverflowById[entry.PrefabId] = prev + entry.Count;
                }
                else if (!isNest)
                {
                    hasPhysicalTopRow.Add(entry.PrefabId);
                }
            }

            // Group consecutive Nested entries under their preceding parent container item for a clean collapsible tree.
            var treeGroups = new List<(XeNetBusItemSummary Entry, string NodeKey, List<XeNetBusItemSummary> Children)>(items.Length);
            for (int i = 0; i < items.Length; i++)
            {
                var entry = items[i];
                bool isIoOverflow = (entry.Flags & XeNetBusItemFlags.IoOverflow) != 0;
                bool isNested = (entry.Flags & XeNetBusItemFlags.Nested) != 0;
                if (isIoOverflow && hasPhysicalTopRow.Contains(entry.PrefabId))
                {
                    continue;
                }
                if (isNested && treeGroups.Count > 0)
                {
                    treeGroups[treeGroups.Count - 1].Children.Add(entry);
                }
                else
                {
                    treeGroups.Add((entry, $"{bus.BusId}:{entry.PrefabId}:{treeGroups.Count}", new List<XeNetBusItemSummary>()));
                }
            }

            bool[] isGroupExpanded = ResolveNestedGroupExpansion(treeGroups, extraTypes, rowH, childRowH, rowGap, visibleH);

            if (!force &&
                sameTarget &&
                containerReachable &&
                items.Length > 0 &&
                string.Equals(structSig, lastDetailsStructureSignature, StringComparison.Ordinal))
            {
                int rowPtr = 0;
                for (int g = 0; g < treeGroups.Count && rowPtr < busItemRowCache.Count; g++)
                {
                    var grp = treeGroups[g];
                    var entry = grp.Entry;
                    bool isOv = (entry.Flags & XeNetBusItemFlags.IoOverflow) != 0;
                    bool isNest = (entry.Flags & XeNetBusItemFlags.Nested) != 0;
                    int mergedCount = entry.Count;
                    if (!isOv && !isNest && ioOverflowById.TryGetValue(entry.PrefabId, out int extra))
                    {
                        mergedCount += extra;
                    }
                    if (busItemRowCache[rowPtr++].CountLabel is { } pLbl)
                    {
                        pLbl.Text = $"×{mergedCount}";
                    }
                    if (grp.Children.Count > 0 && isGroupExpanded[g])
                    {
                        for (int c = 0; c < grp.Children.Count && rowPtr < busItemRowCache.Count; c++)
                        {
                            if (busItemRowCache[rowPtr++].CountLabel is { } cLbl)
                            {
                                cLbl.Text = $"×{grp.Children[c].Count}";
                            }
                        }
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
                XeUiKit.FlushListBox(detailsListBox, 0f);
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
                XeUiKit.FlushListBox(detailsListBox, 0f);
                return;
            }

            string degradedTag = TextManager.Get("xe.ui.degraded").Fallback("Low").Value;
            string protectedTag = TextManager.Get("xe.net.cabcontents.protected").Fallback("Protected").Value;
            string protectedTip = TextManager.Get("xe.net.cabcontents.protected.tip").Fallback("Mission or protected item: excluded from automatic extraction.").Value;

            void RenderBusContentRow(XeNetBusItemSummary entry, bool isChild, bool hasChildren, bool isExpanded, int childCount, string nodeKey)
            {
                string itemName = ResolvePrefabDisplayName(entry.PrefabId);
                bool isIoOverflow = (entry.Flags & XeNetBusItemFlags.IoOverflow) != 0;
                bool isDegraded = (entry.Flags & XeNetBusItemFlags.Degraded) != 0;
                bool isProtected = (entry.Flags & XeNetBusItemFlags.Protected) != 0;

                int mergedCount = entry.Count;
                string rowTooltip = string.Empty;
                if (isIoOverflow)
                {
                    rowTooltip = $"{itemName} (×{entry.Count} IO)";
                }
                else if (!isChild && ioOverflowById.TryGetValue(entry.PrefabId, out int ioExtra) && ioExtra > 0)
                {
                    mergedCount += ioExtra;
                    rowTooltip = $"{itemName}: {entry.Count} + {ioExtra} (IO)";
                }
                if (isProtected)
                {
                    rowTooltip = string.IsNullOrEmpty(rowTooltip) ? protectedTip : $"{rowTooltip}\n{protectedTip}";
                }

                var rowFrame = new GUIFrame(new RectTransform(new Point(width, isChild ? Math.Max(26, rowH - 4) : rowH), detailsListBox.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = isChild ? XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 165) : XeUiPalette.WithAlpha(XeUiPalette.PanelElevated, 195),
                    CanBeFocused = !string.IsNullOrEmpty(rowTooltip) || hasChildren
                };
                if (!string.IsNullOrEmpty(rowTooltip))
                {
                    XeUiKit.SetClippedRowToolTip(rowFrame, detailsListBox, rowTooltip);
                }
                if (hasChildren)
                {
                    rowFrame.UserData = nodeKey;
                    var clickOverlay = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.72f, 1f), rowFrame.RectTransform, Anchor.CenterLeft), string.Empty, Alignment.CenterLeft, style: null), _w =>
                    {
                        _w.Color = Color.Transparent;
                        _w.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.AccentTeal, 18);
                        _w.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.AccentTeal, 32);
                        _w.OnClicked = (_, _) =>
                        {
                            nestedExpandOverrides[nodeKey] = !isExpanded;
                            lastDetailsStructureSignature = string.Empty;
                            RebuildBusDetails(bus, force: true);
                            return true;
                        };
                    });
                    if (!string.IsNullOrEmpty(rowTooltip))
                    {
                        XeUiKit.SetClippedRowToolTip(clickOverlay, detailsListBox, rowTooltip);
                    }
                    clickOverlay.TextBlock.Visible = false;
                }

                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.016f,
                    CanBeFocused = false
                };

                if (isChild)
                {
                    var indent = new GUIFrame(new RectTransform(new Point(Math.Max(18, GUI.IntScale(22f)), rowH - 4), rowLayout.RectTransform, Anchor.CenterLeft, isFixedSize: true), style: null)
                    {
                        Color = Color.Transparent,
                        CanBeFocused = false
                    };
                    new GUIFrame(new RectTransform(new Point(1, Math.Max(18, rowH - 4)), indent.RectTransform, Anchor.Center, isFixedSize: true), style: null)
                    {
                        Color = XeUiPalette.WithAlpha(XeUiPalette.BorderTeal, 150),
                        CanBeFocused = false
                    };
                    new GUIFrame(new RectTransform(new Point(Math.Max(7, GUI.IntScale(9f)), 1), indent.RectTransform, Anchor.CenterRight, isFixedSize: true), style: null)
                    {
                        Color = XeUiPalette.WithAlpha(XeUiPalette.BorderTeal, 150),
                        CanBeFocused = false
                    };
                }
                else if (hasChildren)
                {
                    new GUIImage(
                        new RectTransform(new Point(Math.Max(12, GUI.IntScale(14f)), Math.Max(12, GUI.IntScale(14f))), rowLayout.RectTransform, Anchor.CenterLeft, isFixedSize: true),
                        XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ChevronDown),
                        scaleToFit: true)
                    {
                        Color = XeUiPalette.AccentTeal,
                        Rotation = isExpanded ? 0f : -MathHelper.PiOver2,
                        CanBeFocused = false
                    };
                }

                ItemPrefab? itemPrefab = !entry.PrefabId.IsEmpty && ItemPrefab.Prefabs.TryGet(entry.PrefabId, out var resolvedPrefab)
                    ? resolvedPrefab
                    : null;
                var rawItemSprite = itemPrefab?.InventoryIcon ?? itemPrefab?.Sprite;
                var itemSprite = XeRuleIconHelper.IsSpriteDrawable(rawItemSprite) ? rawItemSprite : null;
                if (itemSprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.062f, 0.90f), rowLayout.RectTransform, Anchor.CenterLeft), itemSprite, scaleToFit: true)
                    {
                        Color = itemPrefab!.InventoryIcon != null ? itemPrefab.InventoryIconColor : itemPrefab.SpriteColor,
                        CanBeFocused = false
                    };
                }

                string itemLabel = isDegraded ? $"{itemName} ({degradedTag})" : itemName;
                if (isProtected)
                {
                    itemLabel = $"{itemLabel} [{protectedTag}]";
                }
                if (hasChildren && !isExpanded)
                {
                    itemLabel = $"{itemLabel}  [+{childCount}]";
                }
                Color itemColor = isProtected
                    ? XeUiPalette.StatusCoral
                    : (isDegraded
                        ? ChipDenyColor
                        : (isChild ? XeUiPalette.TextSlateCyan : GUIStyle.TextColorNormal));

                bool rowQuickAdd = showQuickAdd && !entry.PrefabId.IsEmpty;
                float nameRelW = rowQuickAdd
                    ? (itemSprite != null ? (isChild ? 0.57f : 0.62f) : (isChild ? 0.63f : 0.68f))
                    : (itemSprite != null ? (isChild ? 0.65f : 0.70f) : (isChild ? 0.71f : 0.76f));
                float countRelW = rowQuickAdd ? 0.13f : 0.18f;

                new GUITextBlock(new RectTransform(new Vector2(nameRelW, 1f), rowLayout.RectTransform), itemLabel, itemColor, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                var countLbl = new GUITextBlock(new RectTransform(new Vector2(countRelW, 1f), rowLayout.RectTransform), $"×{mergedCount}", isChild ? XeUiPalette.TextSlateCyan : Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                if (rowQuickAdd)
                {
                    Identifier capturedId = entry.PrefabId;
                    XeUiKit.SquareIconButton(
                        rowLayout.RectTransform,
                        XeUiKit.BtnSm,
                        XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ActionFilter),
                        TextManager.Get("xe.net.quickadd.filter.tip").Fallback("Add to storage filter above"),
                        () => OnItemDroppedToTagPicker(capturedId),
                        out _,
                        ChipAllowColor,
                        iconScale: 0.72f,
                        anchor: Anchor.CenterLeft);

                    string ctxTipKey = isQuotaRole ? "xe.net.quickadd.quota.tip" : "xe.net.quickadd.keep.tip";
                    string ctxTipFallback = isQuotaRole ? "Add to stock quota above (+1)" : "Add to keep list above (+1)";
                    Color ctxColor = isQuotaRole ? XeRuleIconHelper.QuotaColor : XeRuleIconHelper.KeepColor;
                    XeUiKit.SquareIconButton(
                        rowLayout.RectTransform,
                        XeUiKit.BtnSm,
                        XeRuleIconHelper.GetUiIconSprite(isQuotaRole ? XeUiIcon.ActionQuota : XeUiIcon.PinCorner),
                        TextManager.Get(ctxTipKey).Fallback(ctxTipFallback),
                        () => OnItemDroppedToContextStrip(capturedId),
                        out _,
                        ctxColor,
                        iconScale: 0.72f,
                        anchor: Anchor.CenterLeft);
                }
                busItemRowCache.Add(new BusItemRowRefs { CountLabel = countLbl });
            }

            for (int g = 0; g < treeGroups.Count; g++)
            {
                var grp = treeGroups[g];
                bool hasChildren = grp.Children.Count > 0;
                bool isExpanded = hasChildren && isGroupExpanded[g];
                RenderBusContentRow(grp.Entry, isChild: false, hasChildren, isExpanded, grp.Children.Count, grp.NodeKey);
                if (isExpanded)
                {
                    for (int c = 0; c < grp.Children.Count; c++)
                    {
                        RenderBusContentRow(grp.Children[c], isChild: true, hasChildren: false, isExpanded: false, childCount: 0, nodeKey: string.Empty);
                    }
                }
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

            XeUiKit.FlushListBox(detailsListBox, prevScroll);
        }
    }
}
#endif
