#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Zero-flicker virtualized AE2 icon-grid and compact-list renderer backed by GUICustomComponent + GUIScrollBar.
    /// Draws directly via SpriteBatch from filtered entries without destroying or recreating child GUI controls.
    /// </summary>
    public sealed class XeStorageGridView
    {
        private readonly ushort terminalId;
        private readonly TerminalViewModel viewModel;

        private GUICustomComponent? canvas;
        private GUIScrollBar? scrollBar;
        private IReadOnlyList<XeTerminalGridItem> items = Array.Empty<XeTerminalGridItem>();

        public Action<Identifier>? OnRequestCraftItem { get; set; }

        private int scrollRow;
        private float lastSyncedBarScroll;
        private double nextScrollExtractTime;
        private int hoveredIndex = -1;
        private Rectangle hoveredCellRect;
        private RichString currentTooltip = RichString.Rich(string.Empty);
        private bool hasTooltip;
        private XeItemKey lastTooltipKey;
        private int lastTooltipUsable = -1;
        private int lastTooltipDegraded = -1;
        private int lastTooltipAmmoCount = -1;
        private int lastTooltipAmmoCap = -1;
        private int lastTooltipAmmoPct = -1;
        private string lastTooltipPayloadSummary = string.Empty;
        private bool lastTooltipShiftExpanded;
        private bool lastTooltipCraftable;
        private bool lastTooltipInProgress;
        private bool lastTooltipAiLocked;
        private bool lastTooltipFavorited;

        // Cached custom icon-tooltip payload data (populated only for loaded gear / non-empty containers)
        private readonly List<XenoEnergistics.Storage.XePayloadSummaryEntry> tooltipPayloadEntries = new(12);
        private int tooltipPayloadOverflow;
        private string tooltipHeaderPlain = string.Empty;
        private Color tooltipHeaderColor = Color.White;
        private string tooltipStatusPlain = string.Empty;
        private Color tooltipStatusColor = GUIStyle.Orange;
        private string tooltipDescPlain = string.Empty;
        private bool tooltipUsesPayloadCard;
        public bool DebugForceShiftExpand { get; set; }

        public XeStorageGridView(ushort terminalId, TerminalViewModel viewModel)
        {
            this.terminalId = terminalId;
            this.viewModel = viewModel;
        }

        public void Build(GUIFrame hostFrame)
        {
            hostFrame.ClearChildren();
            scrollRow = 0;
            lastSyncedBarScroll = 0f;
            hoveredIndex = -1;
            hoveredCellRect = Rectangle.Empty;
            currentTooltip = RichString.Rich(string.Empty);
            hasTooltip = false;
            lastTooltipKey = default;
            lastTooltipUsable = -1;
            lastTooltipDegraded = -1;

            var row = new GUILayoutGroup(new RectTransform(Vector2.One, hostFrame.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.005f
            };

            canvas = new GUICustomComponent(new RectTransform(new Vector2(0.970f, 1f), row.RectTransform), DrawViewport, UpdateViewport)
            {
                CanBeFocused = true
            };

            scrollBar = new GUIScrollBar(new RectTransform(new Vector2(0.025f, 1f), row.RectTransform), barSize: 1f, style: "GUIScrollBar", isHorizontal: false);
        }

        public void SetItems(IReadOnlyList<XeTerminalGridItem> newItems)
        {
            items = newItems ?? Array.Empty<XeTerminalGridItem>();
            ClampAndSyncScrollBar();
        }

        public void ResetScroll()
        {
            scrollRow = 0;
            lastSyncedBarScroll = 0f;
            if (scrollBar != null)
            {
                scrollBar.BarScroll = 0f;
            }
        }

        private void GetGridMetrics(Rectangle rect, out int padding, out int slotSize, out int gap, out int columns, out int visibleRows)
        {
            padding = Math.Max(6, GUI.IntScale(8f));
            int baseSlot = Math.Max(48, GUI.IntScale(64f));
            gap = Math.Max(4, GUI.IntScale(6f));
            slotSize = XeGridLayoutMath.ComputeFittedSlotSize(rect.Height, baseSlot, gap, padding);
            columns = XeGridLayoutMath.ComputeGridColumns(rect.Width, slotSize, gap, padding);
            visibleRows = XeGridLayoutMath.ComputeVisibleRows(rect.Height, slotSize + gap, padding, gap);
        }

        private static int ComputeGridPadX(int viewportWidth, int columns, int slotSize, int gap, int padding) =>
            Math.Max(padding, (viewportWidth - (columns * slotSize + Math.Max(0, columns - 1) * gap)) / 2);

        private void GetListMetrics(Rectangle rect, out int padding, out int rowHeight, out int gap, out int visibleRows)
        {
            padding = Math.Max(6, GUI.IntScale(8f));
            rowHeight = Math.Max(28, GUI.IntScale(34f));
            gap = Math.Max(2, GUI.IntScale(3f));
            visibleRows = XeGridLayoutMath.ComputeVisibleRows(rect.Height, rowHeight + gap, padding, gap);
        }

        private void ComputeScrollBounds(Rectangle rect, out int totalRows, out int visibleRows)
        {
            if (viewModel.ViewMode == TerminalViewMode.Grid)
            {
                GetGridMetrics(rect, out _, out _, out _, out int columns, out visibleRows);
                totalRows = XeGridLayoutMath.ComputeTotalRows(items.Count, columns);
            }
            else
            {
                GetListMetrics(rect, out _, out _, out _, out visibleRows);
                totalRows = items.Count;
            }
        }

        private void ClampAndSyncScrollBar()
        {
            if (canvas == null || scrollBar == null) { return; }
            var rect = canvas.Rect;
            if (rect.Width <= 0 || rect.Height <= 0) { return; }

            ComputeScrollBounds(rect, out int totalRows, out int visibleRows);
            int maxScroll = Math.Max(0, totalRows - visibleRows);
            scrollRow = XeGridLayoutMath.ClampScrollRow(scrollRow, totalRows, visibleRows);

            scrollBar.BarSize = totalRows > 0 ? MathHelper.Clamp((float)visibleRows / totalRows, 0.08f, 1f) : 1f;
            scrollBar.Enabled = maxScroll > 0;
            float target = maxScroll > 0 ? (float)scrollRow / maxScroll : 0f;
            scrollBar.BarScroll = target;
            lastSyncedBarScroll = target;
        }

        private void UpdateViewport(float deltaTime, GUICustomComponent component)
        {
            if (canvas == null) { return; }
            var rect = component.Rect;
            if (rect.Width <= 0 || rect.Height <= 0) { return; }

            if (canvas.Visible)
            {
                XeDragDropBridge.SetActiveDropZone(terminalId, rect);
            }

            ComputeScrollBounds(rect, out int totalRows, out int visibleRows);
            int maxScroll = Math.Max(0, totalRows - visibleRows);

            bool shiftHeld = PlayerInput.IsShiftDown();
            bool consumedWheelForExtract = false;
            bool mouseOverCanvas = GUI.IsMouseOn(canvas);

            if (scrollBar != null && maxScroll > 0 && Math.Abs(scrollBar.BarScroll - lastSyncedBarScroll) > 0.001f)
            {
                scrollRow = (int)Math.Round(scrollBar.BarScroll * maxScroll);
            }

            if (mouseOverCanvas && !XeDragDropBridge.IsDraggingValidItem)
            {
                var mouse = PlayerInput.MousePosition;
                int localX = (int)mouse.X - rect.X;
                int localY = (int)mouse.Y - rect.Y;

                if (viewModel.ViewMode == TerminalViewMode.Grid)
                {
                    GetGridMetrics(rect, out int padding, out int slotSize, out int gap, out int columns, out _);
                    int padX = ComputeGridPadX(rect.Width, columns, slotSize, gap, padding);
                    hoveredIndex = XeGridLayoutMath.HitTestGridIndex(localX - (padX - padding), localY, padding, slotSize, gap, columns, scrollRow, items.Count);
                    if (hoveredIndex >= 0)
                    {
                        int col = hoveredIndex % columns;
                        int row = (hoveredIndex / columns) - scrollRow;
                        int pitch = slotSize + gap;
                        int cellX = rect.X + padX + col * pitch;
                        int cellY = rect.Y + padding + row * pitch;
                        if (cellY + slotSize <= rect.Bottom - 2)
                        {
                            hoveredCellRect = new Rectangle(cellX, cellY, slotSize, slotSize + 4);
                        }
                        else
                        {
                            hoveredIndex = -1;
                        }
                    }
                }
                else
                {
                    GetListMetrics(rect, out int padding, out int rowHeight, out int gap, out _);
                    hoveredIndex = XeGridLayoutMath.HitTestListIndex(localY, padding, rowHeight, gap, scrollRow, items.Count);
                    if (hoveredIndex >= 0)
                    {
                        int row = hoveredIndex - scrollRow;
                        int pitch = rowHeight + gap;
                        int rowY = rect.Y + padding + row * pitch;
                        int rowW = Math.Max(40, rect.Width - padding * 2);
                        if (rowY + rowHeight <= rect.Bottom - 2)
                        {
                            hoveredCellRect = new Rectangle(rect.X + padding, rowY, rowW, rowHeight + 4);
                        }
                        else
                        {
                            hoveredIndex = -1;
                        }
                    }
                }
            }
            else
            {
                hoveredIndex = -1;
                hoveredCellRect = Rectangle.Empty;
            }

            // AE2 Shift+ScrollWheel: extract x1 per wheel notch without scrolling the grid
            if (mouseOverCanvas && shiftHeld && hoveredIndex >= 0 && hoveredIndex < items.Count && !XeDragDropBridge.IsDraggingValidItem)
            {
                int wheel = PlayerInput.ScrollWheelSpeed;
                if (wheel != 0)
                {
                    consumedWheelForExtract = true;
                    var item = items[hoveredIndex];
                    if (item.Entry.TotalCount > 0 && Timing.TotalTime >= nextScrollExtractTime)
                    {
                        nextScrollExtractTime = Timing.TotalTime + 0.06;
                        XeCommandBus.RequestExtract(terminalId, item.Entry.Key, 1, Character.Controlled);
                    }
                }
            }

            if (!consumedWheelForExtract && (scrollBar == null || Math.Abs(scrollBar.BarScroll - lastSyncedBarScroll) <= 0.001f) && rect.Contains(PlayerInput.MousePosition))
            {
                int wheel = PlayerInput.ScrollWheelSpeed;
                if (wheel != 0 && maxScroll > 0)
                {
                    scrollRow -= Math.Sign(wheel);
                }
            }

            scrollRow = XeGridLayoutMath.ClampScrollRow(scrollRow, totalRows, visibleRows);
            if (scrollBar != null)
            {
                scrollBar.BarSize = totalRows > 0 ? MathHelper.Clamp((float)visibleRows / totalRows, 0.08f, 1f) : 1f;
                scrollBar.Enabled = maxScroll > 0;
                float target = maxScroll > 0 ? (float)scrollRow / maxScroll : 0f;
                scrollBar.BarScroll = target;
                lastSyncedBarScroll = target;
            }

            UpdateHoveredTooltip();

            if (mouseOverCanvas && hoveredIndex >= 0 && hoveredIndex < items.Count &&
                !XeDragDropBridge.IsDraggingValidItem && !XeDragDropBridge.IsGridClickSuppressed)
            {
                var item = items[hoveredIndex];
                var entry = item.Entry;

                if (PlayerInput.PrimaryMouseButtonClicked() && GUI.KeyboardDispatcher.Subscriber is GUITextBox focusedBox)
                {
                    focusedBox.Deselect();
                }

                if (PlayerInput.IsAltDown() && PlayerInput.PrimaryMouseButtonClicked())
                {
                    if (item.IsCraftable)
                    {
                        OnRequestCraftItem?.Invoke(entry.Key.Identifier);
                    }
                }
                else if (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(Keys.F))
                {
                    if (entry.TotalCount > 0)
                    {
                        string displayName = viewModel.GetLocalizedName(entry.Key.Identifier);
                        XeCommandBus.RequestLocateItem(terminalId, entry.Key, displayName);
                    }
                }
                else if (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(Keys.P))
                {
                    viewModel.ToggleItemFavorite(terminalId, entry.Key.Identifier);
                }
                else if (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(Keys.L))
                {
                    if (entry.TotalCount > 0)
                    {
                        XeCommandBus.RequestToggleAiLock(terminalId, entry.Key, Character.Controlled);
                    }
                    else
                    {
                        viewModel.SetFeedback(terminalId, XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.result.itemnotfound"));
                    }
                }
                else if (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(Keys.Delete))
                {
                    if (entry.TotalCount > 0 && !ItemPrefab.Prefabs.ContainsKey(entry.Key.Identifier))
                    {
                        XeCommandBus.RequestPurgeMissingItem(terminalId, entry.Key, Character.Controlled);
                    }
                }
                else if (PlayerInput.PrimaryMouseButtonClicked())
                {
                    if (shiftHeld && entry.TotalCount > 0 && !ItemPrefab.Prefabs.ContainsKey(entry.Key.Identifier))
                    {
                        XeCommandBus.RequestPurgeMissingItem(terminalId, entry.Key, Character.Controlled);
                    }
                    else if ((entry.TotalCount == 0 && item.IsCraftable) ||
                             (viewModel.ContentFilter == TerminalContentFilter.CraftableOnly && item.IsCraftable && !shiftHeld))
                    {
                        OnRequestCraftItem?.Invoke(entry.Key.Identifier);
                    }
                    else if (entry.TotalCount > 0)
                    {
                        int count = 1;
                        if (shiftHeld)
                        {
                            if (Character.Controlled?.Inventory is Inventory actorInv &&
                                ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out var stackPrefab) &&
                                stackPrefab != null)
                            {
                                count = Math.Max(1, stackPrefab.GetMaxStackSize(actorInv));
                            }
                            else
                            {
                                count = Math.Max(1, entry.MaxStackSize);
                            }
                        }
                        XeCommandBus.RequestExtract(terminalId, entry.Key, count, Character.Controlled);
                    }
                }
            }
        }

        private void UpdateHoveredTooltip()
        {
            if (canvas == null) { return; }

            if (hoveredIndex < 0 || hoveredIndex >= items.Count || hoveredCellRect.IsEmpty)
            {
                if (hasTooltip || !lastTooltipKey.Identifier.IsEmpty)
                {
                    lastTooltipKey = default;
                    lastTooltipUsable = -1;
                    lastTooltipDegraded = -1;
                    lastTooltipAmmoCount = -1;
                    lastTooltipAmmoCap = -1;
                    lastTooltipAmmoPct = -1;
                    lastTooltipPayloadSummary = string.Empty;
                    lastTooltipShiftExpanded = false;
                    lastTooltipCraftable = false;
                    lastTooltipInProgress = false;
                    lastTooltipAiLocked = false;
                    lastTooltipFavorited = false;
                    tooltipPayloadEntries.Clear();
                    tooltipPayloadOverflow = 0;
                    tooltipUsesPayloadCard = false;
                    currentTooltip = RichString.Rich(string.Empty);
                    hasTooltip = false;
                }
                return;
            }

            var item = items[hoveredIndex];
            var entry = item.Entry;
            int ammoPctInt = entry.AmmoFillPct >= 0f ? (int)MathF.Round(entry.AmmoFillPct * 100f) : -1;
            string payloadSummary = entry.PayloadSummary ?? string.Empty;
            bool shiftExpanded = DebugForceShiftExpand || PlayerInput.IsShiftDown() || PlayerInput.KeyDown(InputType.ContextualCommand);
            bool isFavorited = viewModel.IsItemFavorited(entry.Key.Identifier);
            if (hasTooltip &&
                entry.Key == lastTooltipKey &&
                entry.UsableCount == lastTooltipUsable &&
                entry.DegradedCount == lastTooltipDegraded &&
                entry.AmmoCount == lastTooltipAmmoCount &&
                entry.AmmoCapacity == lastTooltipAmmoCap &&
                ammoPctInt == lastTooltipAmmoPct &&
                string.Equals(payloadSummary, lastTooltipPayloadSummary, StringComparison.Ordinal) &&
                shiftExpanded == lastTooltipShiftExpanded &&
                item.IsCraftable == lastTooltipCraftable &&
                item.IsInProgress == lastTooltipInProgress &&
                entry.IsAiLocked == lastTooltipAiLocked &&
                isFavorited == lastTooltipFavorited)
            {
                return;
            }

            lastTooltipKey = entry.Key;
            lastTooltipUsable = entry.UsableCount;
            lastTooltipDegraded = entry.DegradedCount;
            lastTooltipAmmoCount = entry.AmmoCount;
            lastTooltipAmmoCap = entry.AmmoCapacity;
            lastTooltipAmmoPct = ammoPctInt;
            lastTooltipPayloadSummary = payloadSummary;
            lastTooltipShiftExpanded = shiftExpanded;
            lastTooltipCraftable = item.IsCraftable;
            lastTooltipInProgress = item.IsInProgress;
            lastTooltipAiLocked = entry.IsAiLocked;
            lastTooltipFavorited = isFavorited;

            ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? prefab);
            string name = viewModel.GetLocalizedName(entry.Key.Identifier, prefab);
            Color titleColor = entry.Key.Quality > 0 ? GUIStyle.GetQualityColor(entry.Key.Quality) : Color.White;
            string titleHex = entry.Key.Quality > 0
                ? XMLExtensions.ToStringHex(titleColor)
                : "#ffffff";
            string headerLine = entry.Key.Quality > 0
                ? TextManager.GetWithVariable($"itemname.quality{Math.Clamp(entry.Key.Quality, 1, 3)}", "[itemname]", name)
                    .Fallback($"‖color:{titleHex}‖{name}‖color:end‖").Value
                : $"‖color:{titleHex}‖{name}‖color:end‖";
            tooltipHeaderPlain = RichString.Rich(headerLine).SanitizedValue;
            tooltipHeaderColor = titleColor;

            var parsedVariant = XenoEnergistics.Storage.XeItemVariantHelper.ParseVariantKey(entry.Key.NormalizedVariantKey);

            var statusParts = new List<string>(4);
            var statusPlainParts = new List<string>(4);
            tooltipStatusColor = GUIStyle.Orange;
            if (prefab == null && entry.TotalCount > 0)
            {
                string missingLabel = TextManager.Get("xe.ui.missingmod.tip")
                    .Fallback("Missing mod item (Shift+Click / Del to purge)").Value;
                statusParts.Add($"‖color:#ff8250‖{missingLabel}‖color:end‖");
                statusPlainParts.Add(missingLabel);
                tooltipStatusColor = XeUiPalette.StatusCoral;
            }
            if (parsedVariant.IsIllicit)
            {
                string illicitLabel = TextManager.Get("xe.ui.variant.illicit").Fallback("Restricted / Stolen").Value;
                statusParts.Add($"‖color:#ff7a5c‖{illicitLabel}‖color:end‖");
                statusPlainParts.Add(illicitLabel);
                tooltipStatusColor = XeUiPalette.StatusCoral;
            }
            if (isFavorited)
            {
                string favLabel = TextManager.Get("xe.ui.favorite.tip").Fallback("Favorited (Pinned to top)").Value;
                statusParts.Add($"‖color:#ebd080‖★ {favLabel}‖color:end‖");
                statusPlainParts.Add($"★ {favLabel}");
                if (!parsedVariant.IsIllicit && !entry.IsAiLocked) { tooltipStatusColor = XeUiPalette.StatusAmber; }
            }
            if (entry.IsAiLocked)
            {
                string aiLockLabel = TextManager.Get("xe.ui.ailocked.tip").Fallback("AI Locked (Ignored by bots & auto-decon)").Value;
                statusParts.Add($"‖color:#ffba42‖{aiLockLabel}‖color:end‖");
                statusPlainParts.Add(aiLockLabel);
                if (!parsedVariant.IsIllicit) { tooltipStatusColor = XeUiPalette.StatusAmber; }
            }
            if (entry.DegradedCount > 0)
            {
                bool isSupply = XenoEnergistics.Storage.XeItemPolicy.IsDepletableSupplyPrefab(prefab);
                string degradedLabel = isSupply
                    ? TextManager.Get("xe.ui.degraded.low").Fallback("Low Supply (<20%)").Value
                    : TextManager.Get("xe.ui.degraded.body").Fallback("Low Condition (<20%)").Value;
                statusParts.Add($"‖color:#ffd255‖{degradedLabel}: {entry.DegradedCount}‖color:end‖");
                statusPlainParts.Add($"{degradedLabel}: {entry.DegradedCount}");
            }
            if (item.IsInProgress)
            {
                string activeLabel = TextManager.Get("xe.craft.autorule.status.active").Fallback("Crafting").Value;
                statusParts.Add($"‖color:#66e099‖{activeLabel}‖color:end‖");
                statusPlainParts.Add(activeLabel);
                if (!parsedVariant.IsIllicit && !entry.IsAiLocked && entry.DegradedCount <= 0) { tooltipStatusColor = XeUiPalette.StatusGreen; }
            }
            else if (entry.UsableCount <= 0 && entry.DegradedCount <= 0 && item.IsCraftable)
            {
                string craftBadge = TextManager.Get("xe.ui.badge.craft").Fallback("Craft").Value;
                statusParts.Add($"‖color:#7fd8ff‖{craftBadge}‖color:end‖");
                statusPlainParts.Add(craftBadge);
                if (!parsedVariant.IsIllicit && !entry.IsAiLocked) { tooltipStatusColor = Color.LightCyan; }
            }
            tooltipStatusPlain = statusPlainParts.Count > 0 ? string.Join("  ", statusPlainParts) : string.Empty;

            string desc = prefab?.Description?.Value?.Trim() ?? string.Empty;
            if (desc.Length > 180 && !desc.Contains('\u2016'))
            {
                desc = desc.Substring(0, 177) + "...";
            }
            tooltipDescPlain = RichString.Rich(desc).SanitizedValue;

            PopulateTooltipPayloadEntries(entry);
            tooltipUsesPayloadCard = tooltipPayloadEntries.Count > 0;

            var lines = new List<string>(4) { headerLine };
            string variantLine = BuildVariantTooltipLine(entry);
            if (!string.IsNullOrEmpty(variantLine))
            {
                lines.Add(variantLine);
            }
            if (statusParts.Count > 0)
            {
                lines.Add(string.Join("  ", statusParts));
            }
            if (!string.IsNullOrWhiteSpace(desc))
            {
                lines.Add(desc);
            }
            if (ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out var tipPrefab) &&
                XenoEnergistics.Compat.XeExternalStorageRegistry.IsOpaqueExternalMediaPrefab(tipPrefab))
            {
                string mediaHint = TextManager.Get("xe.compat.iostorage.datacard.tip")
                    .Fallback("IO Storage item: insert into an IO Storage Fixed Terminal to unpack (not XE Terminal)").Value;
                lines.Add($"‖color:#f2c44d‖{mediaHint}‖color:end‖");
            }

            currentTooltip = RichString.Rich(string.Join("\n", lines));
            hasTooltip = true;
        }

        private void PopulateTooltipPayloadEntries(XeAggregatedEntry entry)
        {
            tooltipPayloadEntries.Clear();
            tooltipPayloadOverflow = 0;

            if (!string.IsNullOrEmpty(entry.PayloadSummary))
            {
                XenoEnergistics.Storage.XeItemVariantHelper.ParsePayloadSummary(
                    entry.PayloadSummary,
                    tooltipPayloadEntries,
                    out tooltipPayloadOverflow);
                if (tooltipPayloadEntries.Count > 0)
                {
                    return;
                }
            }

            // Fallback: reconstruct payload item IDs from parsed VariantKey ("load:id1+id2" / "pack:id1") or VariantItemId
            var parsed = XenoEnergistics.Storage.XeItemVariantHelper.ParseVariantKey(entry.Key.NormalizedVariantKey);
            if (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.None ||
                parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Owner ||
                parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Unknown)
            {
                return;
            }

            if (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Fixture)
            {
                Identifier fixId = !entry.VariantItemId.IsEmpty ? entry.VariantItemId : parsed.Body.ToIdentifier();
                if (!fixId.IsEmpty)
                {
                    tooltipPayloadEntries.Add(new XenoEnergistics.Storage.XePayloadSummaryEntry(fixId, 1, 100));
                }
                return;
            }

            if (parsed.Kind is XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Load or XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Pack)
            {
                int condFallback = entry.AmmoFillPct >= 0f ? Math.Clamp((int)MathF.Round(entry.AmmoFillPct * 100f), 0, 100) : 100;
                for (int i = 0; i < parsed.Parts.Length; i++)
                {
                    string token = parsed.Parts[i];
                    if (string.IsNullOrEmpty(token)) { continue; }
                    Identifier tokenId = token.ToIdentifier();
                    if (!ItemPrefab.Prefabs.ContainsKey(tokenId)) { continue; }
                    int cnt = parsed.Parts.Length == 1 && entry.AmmoCount > 0 ? entry.AmmoCount : 1;
                    tooltipPayloadEntries.Add(new XenoEnergistics.Storage.XePayloadSummaryEntry(tokenId, cnt, condFallback));
                }
                if (tooltipPayloadEntries.Count == 0 && !entry.VariantItemId.IsEmpty)
                {
                    tooltipPayloadEntries.Add(new XenoEnergistics.Storage.XePayloadSummaryEntry(
                        entry.VariantItemId,
                        entry.AmmoCount > 0 ? entry.AmmoCount : 1,
                        condFallback));
                }
            }
        }

        public void DrawHoveredTooltip(SpriteBatch spriteBatch)
        {
            if (!hasTooltip || hoveredIndex < 0 || hoveredIndex >= items.Count || hoveredCellRect.IsEmpty || XeDragDropBridge.IsDraggingValidItem)
            {
                return;
            }
            if (canvas == null || !canvas.Visible)
            {
                return;
            }

            if (tooltipUsesPayloadCard && tooltipPayloadEntries.Count > 0)
            {
                DrawRichPayloadTooltip(spriteBatch, items[hoveredIndex].Entry);
                return;
            }

            bool openUpward = hoveredCellRect.Bottom > GameMain.GraphicsHeight * 0.68f;
            var anchor = openUpward ? Anchor.TopLeft : Anchor.BottomLeft;
            var pivot = openUpward ? Pivot.BottomLeft : Pivot.TopLeft;
            GUIComponent.DrawToolTip(spriteBatch, currentTooltip, hoveredCellRect, anchor, pivot);
        }

        private void DrawRichPayloadTooltip(SpriteBatch spriteBatch, XeAggregatedEntry entry)
        {
            var font = GUIStyle.SmallFont;
            float lineH = Math.Max(16f, font.LineHeight);
            float padX = MathF.Round(10f * GUI.Scale);
            float padY = MathF.Round(8f * GUI.Scale);
            float rowGap = MathF.Round(4f * GUI.Scale);
            float iconSize = MathF.Round(18f * GUI.Scale);
            float detailIconSize = MathF.Round(20f * GUI.Scale);
            float maxContentW = MathF.Round(400f * GUI.Scale);

            var parsed = XenoEnergistics.Storage.XeItemVariantHelper.ParseVariantKey(entry.Key.NormalizedVariantKey);
            bool isPack = parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Pack;
            bool isFix = parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Fixture;
            bool shiftExpanded = DebugForceShiftExpand || PlayerInput.IsShiftDown() || PlayerInput.KeyDown(InputType.ContextualCommand);

            string badge = entry.HasAmmoTelemetry
                ? XenoEnergistics.Storage.XeItemVariantHelper.FormatCompactAmmoBadge(entry.AmmoCount, entry.AmmoCapacity, entry.AmmoFillPct)
                : string.Empty;
            Color accentColor = entry.HasAmmoTelemetry ? ResolveAmmoColor(entry.AmmoFillPct) : Color.LightCyan;

            // Measure card width & height dynamically
            float contentW = font.MeasureString(tooltipHeaderPlain).X;
            float contentH = lineH;

            string summaryRowText = string.Empty;
            Vector2 summarySize = Vector2.Zero;
            float inlineIconsW = 0f;
            int validInlineIconCount = 0;
            Identifier inlineIcon0 = Identifier.Empty, inlineIcon1 = Identifier.Empty, inlineIcon2 = Identifier.Empty;
            string shiftHintText = string.Empty;
            string detailHeaderText = string.Empty;
            string overflowText = string.Empty;

            if (!shiftExpanded)
            {
                for (int i = 0; i < tooltipPayloadEntries.Count && validInlineIconCount < 3; i++)
                {
                    Identifier cid = tooltipPayloadEntries[i].ItemId;
                    if (!TryGetItemIcon(cid, out _, out _)) { continue; }
                    if (validInlineIconCount == 0) { inlineIcon0 = cid; }
                    else if (validInlineIconCount == 1) { inlineIcon1 = cid; }
                    else { inlineIcon2 = cid; }
                    validInlineIconCount++;
                }

                inlineIconsW = validInlineIconCount > 0 ? validInlineIconCount * (iconSize + 3f) + 4f : 0f;
                string rawSummary = BuildConcisePayloadRowText(entry, isPack, isFix, badge);
                float maxSummaryW = Math.Max(140f * GUI.Scale, maxContentW - inlineIconsW);
                summaryRowText = ToolBox.WrapText((LocalizedString)rawSummary, maxSummaryW, font).Value;
                summarySize = font.MeasureString(summaryRowText);
                contentW = Math.Max(contentW, inlineIconsW + summarySize.X);
                contentH += rowGap + Math.Max(summarySize.Y, iconSize);

                if (!isFix)
                {
                    string hintKey = isPack ? "xe.ui.variant.shifthint.contents" : "xe.ui.variant.shifthint";
                    shiftHintText = TextManager.Get(hintKey)
                        .Fallback(isPack ? "Hold [Shift] for full contents" : "Hold [Shift] for full payload details").Value;
                    contentW = Math.Max(contentW, font.MeasureString(shiftHintText).X);
                    contentH += rowGap * 0.7f + lineH;
                }
            }
            else
            {
                string hdrKey = isPack ? "xe.ui.variant.detailheader.contents" : "xe.ui.variant.detailheader.loaded";
                string hdrBase = TextManager.Get(hdrKey).Fallback(isPack ? "Container Contents" : "Loaded Payload").Value;
                detailHeaderText = string.IsNullOrEmpty(badge) ? $"{hdrBase}:" : $"{hdrBase} ({badge}):";
                contentW = Math.Max(contentW, font.MeasureString(detailHeaderText).X);
                contentH += rowGap + lineH;

                float itemRowH = Math.Max(lineH, detailIconSize);
                for (int i = 0; i < tooltipPayloadEntries.Count; i++)
                {
                    var pe = tooltipPayloadEntries[i];
                    string qtyStr = $" ×{pe.Count}";
                    string condStr = $" ({pe.AvgConditionPct}%)";
                    float qtyW = font.MeasureString(qtyStr).X;
                    float condW = font.MeasureString(condStr).X;
                    float maxNameW = Math.Max(90f * GUI.Scale, maxContentW - detailIconSize - 6f - qtyW - condW);
                    string rawName = viewModel.GetLocalizedName(pe.ItemId);
                    string pName = font.MeasureString(rawName).X > maxNameW + 1f
                        ? ToolBox.LimitString((LocalizedString)rawName, font, (int)MathF.Ceiling(maxNameW)).Value
                        : rawName;
                    float rw = detailIconSize + 6f + font.MeasureString(pName).X + qtyW + condW;
                    contentW = Math.Max(contentW, rw);
                    contentH += 3f + itemRowH;
                }

                if (tooltipPayloadOverflow > 0)
                {
                    overflowText = TextManager.GetWithVariable("xe.ui.variant.moretypes", "%1", tooltipPayloadOverflow.ToString())
                        .Fallback($"... +{tooltipPayloadOverflow} more types").Value;
                    contentW = Math.Max(contentW, detailIconSize + 6f + font.MeasureString(overflowText).X);
                    contentH += 3f + lineH;
                }
            }

            if (!string.IsNullOrEmpty(tooltipStatusPlain))
            {
                contentW = Math.Max(contentW, font.MeasureString(tooltipStatusPlain).X);
                contentH += rowGap + lineH;
            }

            float clampedContentW = Math.Min(Math.Max(contentW, 180f * GUI.Scale), maxContentW);
            string wrappedDesc = string.Empty;
            if (!string.IsNullOrWhiteSpace(tooltipDescPlain))
            {
                wrappedDesc = PreventOrphanPunctuation(ToolBox.WrapText((LocalizedString)tooltipDescPlain, clampedContentW, font).Value);
                Vector2 descSize = font.MeasureString(wrappedDesc);
                clampedContentW = Math.Max(clampedContentW, Math.Min(descSize.X, maxContentW));
                contentH += rowGap + descSize.Y;
            }

            int boxW = (int)MathF.Ceiling(clampedContentW + padX * 2f);
            int boxH = (int)MathF.Ceiling(contentH + padY * 2f);

            int rightBound = canvas != null && canvas.Rect.Width > 0
                ? Math.Min(GameMain.GraphicsWidth - 8, canvas.Rect.Right)
                : GameMain.GraphicsWidth - 8;
            int leftBound = canvas != null && canvas.Rect.Width > 0
                ? Math.Max(8, canvas.Rect.Left)
                : 8;

            bool openUpward = hoveredCellRect.Bottom + boxH + 10 > GameMain.GraphicsHeight;
            int boxX = hoveredCellRect.Left + boxW > rightBound
                ? hoveredCellRect.Right - boxW
                : hoveredCellRect.Left;
            int boxY = openUpward ? hoveredCellRect.Top - boxH - 4 : hoveredCellRect.Bottom + 4;
            boxX = Math.Clamp(boxX, leftBound, Math.Max(leftBound, rightBound - boxW));
            boxX = Math.Clamp(boxX, 8, Math.Max(8, GameMain.GraphicsWidth - boxW - 8));
            boxY = Math.Clamp(boxY, 8, Math.Max(8, GameMain.GraphicsHeight - boxH - 8));
            var boxRect = new Rectangle(boxX, boxY, boxW, boxH);

            // Native-style dark tooltip frame
            GUI.DrawRectangle(spriteBatch, boxRect, XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 246), isFilled: true);
            GUI.DrawRectangle(spriteBatch, boxRect, XeUiPalette.WithAlpha(XeUiPalette.StatusGreenMuted, 225), isFilled: false, thickness: 1.5f);

            float x = boxRect.X + padX;
            float y = boxRect.Y + padY;

            // 1) Title
            font.DrawString(spriteBatch, tooltipHeaderPlain, new Vector2(x, y), tooltipHeaderColor);
            y += lineH + rowGap;

            // 2) Payload section (compact default OR full Shift-expanded icon list)
            if (!shiftExpanded)
            {
                float firstLineH = Math.Max(lineH, iconSize);
                float blockH = Math.Max(summarySize.Y, iconSize);
                float curX = x;
                for (int i = 0; i < validInlineIconCount; i++)
                {
                    Identifier cid = i == 0 ? inlineIcon0 : (i == 1 ? inlineIcon1 : inlineIcon2);
                    DrawMiniItemIcon(spriteBatch, cid, new Vector2(curX + iconSize * 0.5f, y + firstLineH * 0.5f), iconSize);
                    curX += iconSize + 3f;
                }
                float textX = x + inlineIconsW;
                float textY = summarySize.Y <= iconSize ? y + (iconSize - summarySize.Y) * 0.5f : y;
                font.DrawString(spriteBatch, summaryRowText, new Vector2(textX, textY), accentColor);
                y += blockH;

                if (!string.IsNullOrEmpty(shiftHintText))
                {
                    y += rowGap * 0.7f;
                    font.DrawString(spriteBatch, shiftHintText, new Vector2(x, y), XeUiPalette.WithAlpha(XeUiPalette.TextDim, 230));
                    y += lineH;
                }
            }
            else
            {
                font.DrawString(spriteBatch, detailHeaderText, new Vector2(x, y), accentColor);
                y += lineH;

                float itemRowH = Math.Max(lineH, detailIconSize);
                for (int i = 0; i < tooltipPayloadEntries.Count; i++)
                {
                    y += 3f;
                    var pe = tooltipPayloadEntries[i];
                    DrawMiniItemIcon(spriteBatch, pe.ItemId, new Vector2(x + detailIconSize * 0.5f, y + itemRowH * 0.5f), detailIconSize);

                    float tx = x + detailIconSize + 6f;
                    float ty = y + (itemRowH - lineH) * 0.5f;
                    string qtyStr = $" ×{pe.Count}";
                    string condStr = $" ({pe.AvgConditionPct}%)";
                    float qtyW = font.MeasureString(qtyStr).X;
                    float condW = font.MeasureString(condStr).X;
                    float maxNameW = Math.Max(90f * GUI.Scale, clampedContentW - detailIconSize - 6f - qtyW - condW);
                    string rawName = viewModel.GetLocalizedName(pe.ItemId);
                    string pName = font.MeasureString(rawName).X > maxNameW + 1f
                        ? ToolBox.LimitString((LocalizedString)rawName, font, (int)MathF.Ceiling(maxNameW)).Value
                        : rawName;
                    font.DrawString(spriteBatch, pName, new Vector2(tx, ty), GUIStyle.TextColorBright);
                    tx += font.MeasureString(pName).X;

                    font.DrawString(spriteBatch, qtyStr, new Vector2(tx, ty), Color.LightCyan);
                    tx += qtyW;

                    Color condClr = ResolveAmmoColor(pe.AvgConditionPct / 100f);
                    font.DrawString(spriteBatch, condStr, new Vector2(tx, ty), condClr);

                    y += itemRowH;
                }

                if (!string.IsNullOrEmpty(overflowText))
                {
                    y += 3f;
                    font.DrawString(spriteBatch, overflowText, new Vector2(x + detailIconSize + 6f, y), GUIStyle.TextColorDim);
                    y += lineH;
                }
            }

            // 3) Optional status row
            if (!string.IsNullOrEmpty(tooltipStatusPlain))
            {
                y += rowGap;
                font.DrawString(spriteBatch, tooltipStatusPlain, new Vector2(x, y), tooltipStatusColor);
                y += lineH;
            }

            // 4) Vanilla item description
            if (!string.IsNullOrEmpty(wrappedDesc))
            {
                y += rowGap;
                font.DrawString(spriteBatch, wrappedDesc, new Vector2(x, y), GUIStyle.TextColorNormal);
                y += font.MeasureString(wrappedDesc).Y;
            }
        }

        private string BuildConcisePayloadRowText(XeAggregatedEntry entry, bool isPack, bool isFix, string badge)
        {
            if (isFix && tooltipPayloadEntries.Count > 0)
            {
                string fixName = viewModel.GetLocalizedName(tooltipPayloadEntries[0].ItemId);
                return TextManager.GetWithVariable("xe.ui.variant.fixture", "%1", fixName)
                    .Fallback($"Packed: {fixName}").Value;
            }

            int showNames = Math.Min(2, tooltipPayloadEntries.Count);
            string payloadNames;
            if (showNames == 1)
            {
                payloadNames = viewModel.GetLocalizedName(tooltipPayloadEntries[0].ItemId);
            }
            else if (showNames == 2)
            {
                string n1 = viewModel.GetLocalizedName(tooltipPayloadEntries[0].ItemId);
                string n2 = viewModel.GetLocalizedName(tooltipPayloadEntries[1].ItemId);
                int extraTypes = (tooltipPayloadEntries.Count - 2) + tooltipPayloadOverflow;
                payloadNames = extraTypes > 0 ? $"{n1} + {n2} +{extraTypes}" : $"{n1} + {n2}";
            }
            else
            {
                payloadNames = TextManager.Get("xe.ui.variant.mixed").Fallback("Mixed").Value;
            }

            if (isPack)
            {
                string detail = string.IsNullOrEmpty(badge) ? payloadNames : $"{payloadNames} ({badge})";
                return TextManager.GetWithVariable("xe.ui.variant.contents", "%1", detail)
                    .Fallback($"Contents: {detail}").Value;
            }

            string loadedDetail = string.IsNullOrEmpty(badge) ? payloadNames : $"{payloadNames} ({badge})";
            return TextManager.GetWithVariable("xe.ui.variant.loaded", "%1", loadedDetail)
                .Fallback($"Loaded: {loadedDetail}").Value;
        }

        private static bool TryGetItemIcon(Identifier itemId, out Sprite? icon, out Color tint)
        {
            icon = null;
            tint = Color.White;
            if (itemId.IsEmpty || !ItemPrefab.Prefabs.TryGet(itemId, out ItemPrefab? prefab) || prefab == null)
            {
                return false;
            }
            icon = prefab.InventoryIcon ?? prefab.Sprite;
            if (!XeRuleIconHelper.IsSpriteDrawable(icon))
            {
                icon = null;
                return false;
            }
            tint = prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor;
            if (tint.A == 0) { tint = Color.White; }
            return true;
        }

        private static void DrawMiniItemIcon(SpriteBatch sb, Identifier itemId, Vector2 center, float boxSize)
        {
            if (!TryGetItemIcon(itemId, out Sprite? icon, out Color tint) || icon == null)
            {
                return;
            }
            float scale = Math.Min(boxSize / icon.size.X, boxSize / icon.size.Y);
            icon.Draw(sb, center, tint, icon.Origin, rotate: 0f, scale: scale);
        }

        private void DrawViewport(SpriteBatch spriteBatch, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 0 || rect.Height <= 0) { return; }

            GUI.DrawRectangle(spriteBatch, rect, XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 240), isFilled: true);
            GUI.DrawRectangle(spriteBatch, rect, XeUiPalette.WithAlpha(XeUiPalette.ChartGrid, 220), isFilled: false, thickness: 1f);

            if (items.Count == 0)
            {
                string emptyMsg = TextManager.Get("noitemsheader").Fallback("No items in network").Value;
                Vector2 textSize = GUIStyle.Font.MeasureString(emptyMsg);
                Vector2 pos = new Vector2(
                    rect.X + (rect.Width - textSize.X) * 0.5f,
                    rect.Y + (rect.Height - textSize.Y) * 0.5f);
                GUIStyle.Font.DrawString(spriteBatch, emptyMsg, pos, GUIStyle.TextColorDim);
            }
            else if (viewModel.ViewMode == TerminalViewMode.Grid)
            {
                DrawGrid(spriteBatch, rect);
            }
            else
            {
                DrawList(spriteBatch, rect);
            }

            if (items.Count > 0 && (viewModel.IsLayoutFrozen || PlayerInput.IsCtrlDown()))
            {
                string lockText = TextManager.Get("xe.ui.shiftlocked").Fallback("LAYOUT LOCKED").Value;
                Vector2 lockSize = GUIStyle.SmallFont.MeasureString(lockText);
                var lockRect = new Rectangle(rect.Right - (int)lockSize.X - 16, rect.Y + 4, (int)lockSize.X + 10, (int)lockSize.Y + 4);
                GUI.DrawRectangle(spriteBatch, lockRect, Color.Black * 0.78f, isFilled: true);
                GUI.DrawRectangle(spriteBatch, lockRect, Color.Gold * 0.85f, isFilled: false, thickness: 1f);
                GUIStyle.SmallFont.DrawString(spriteBatch, lockText, new Vector2(lockRect.X + 5, lockRect.Y + 2), Color.Gold);
            }

            if (XeDragDropBridge.IsDraggingValidItem && rect.Contains(PlayerInput.MousePosition))
            {
                if (XeDragDropBridge.DraggingHasNonEmptyContainer && rect.Width >= 80)
                {
                    int halfW = rect.Width / 2;
                    var leftRect = new Rectangle(rect.X + 2, rect.Y + 2, Math.Max(2, halfW - 4), Math.Max(2, rect.Height - 4));
                    var rightRect = new Rectangle(rect.X + halfW + 2, rect.Y + 2, Math.Max(2, rect.Width - halfW - 4), Math.Max(2, rect.Height - 4));
                    bool rightHovered = XeDragDropBridge.IsMouseOnRightDropHalf();

                    GUI.DrawRectangle(spriteBatch, leftRect, Color.Cyan * (!rightHovered ? 0.20f : 0.07f), isFilled: true);
                    GUI.DrawRectangle(spriteBatch, leftRect, Color.Cyan * (!rightHovered ? 0.95f : 0.45f), isFilled: false, thickness: !rightHovered ? 3f : 1.5f);

                    GUI.DrawRectangle(spriteBatch, rightRect, Color.Orange * (rightHovered ? 0.22f : 0.07f), isFilled: true);
                    GUI.DrawRectangle(spriteBatch, rightRect, Color.Orange * (rightHovered ? 0.95f : 0.45f), isFilled: false, thickness: rightHovered ? 3f : 1.5f);

                    string storeWholeText = TextManager.Get("xe.ui.dropstorewhole").Fallback("Drop Left: Store Whole").Value;
                    Vector2 lwSize = GUIStyle.Font.MeasureString(storeWholeText);
                    Vector2 lwPos = new Vector2(leftRect.Center.X - lwSize.X * 0.5f, leftRect.Center.Y - lwSize.Y * 0.5f);
                    GUI.DrawString(spriteBatch, lwPos, storeWholeText, !rightHovered ? Color.Cyan : Color.Cyan * 0.65f, Color.Black * 0.85f, 4, GUIStyle.Font);

                    string unpackText = TextManager.Get("xe.ui.dropunpack").Fallback("Drop Right: Unpack Contents").Value;
                    Vector2 upSize = GUIStyle.Font.MeasureString(unpackText);
                    Vector2 upPos = new Vector2(rightRect.Center.X - upSize.X * 0.5f, rightRect.Center.Y - upSize.Y * 0.5f);
                    GUI.DrawString(spriteBatch, upPos, unpackText, rightHovered ? Color.Orange : Color.Orange * 0.65f, Color.Black * 0.85f, 4, GUIStyle.Font);
                }
                else
                {
                    GUI.DrawRectangle(spriteBatch, rect, Color.Cyan * 0.14f, isFilled: true);
                    GUI.DrawRectangle(spriteBatch, new Rectangle(rect.X + 1, rect.Y + 1, Math.Max(2, rect.Width - 2), Math.Max(2, rect.Height - 2)), Color.Cyan, isFilled: false, thickness: 3f);

                    string dropText = TextManager.GetWithVariable("xe.ui.dropdeposit", "%1", XeDragDropBridge.DraggingCount.ToString())
                        .Fallback($"Drop to Deposit (x{XeDragDropBridge.DraggingCount})").Value;
                    Vector2 size = GUIStyle.Font.MeasureString(dropText);
                    Vector2 pos = new Vector2(rect.X + (rect.Width - size.X) * 0.5f, rect.Y + (rect.Height - size.Y) * 0.5f);
                    GUI.DrawString(spriteBatch, pos, dropText, Color.Cyan, Color.Black * 0.85f, 6, GUIStyle.Font);
                }
            }
        }

        private void DrawGrid(SpriteBatch spriteBatch, Rectangle rect)
        {
            GetGridMetrics(rect, out int padding, out int slotSize, out int gap, out int columns, out int visibleRows);
            int padX = ComputeGridPadX(rect.Width, columns, slotSize, gap, padding);
            int pitch = slotSize + gap;
            int totalRows = XeGridLayoutMath.ComputeTotalRows(items.Count, columns);
            int endRow = Math.Min(totalRows, scrollRow + visibleRows + 1);

            for (int r = scrollRow; r < endRow; r++)
            {
                int y = rect.Y + padding + (r - scrollRow) * pitch;
                if (y + slotSize > rect.Bottom - 2) { break; }

                for (int c = 0; c < columns; c++)
                {
                    int idx = r * columns + c;
                    if (idx >= items.Count) { break; }

                    int x = rect.X + padX + c * pitch;
                    var cellRect = new Rectangle(x, y, slotSize, slotSize);
                    DrawGridCell(spriteBatch, items[idx], cellRect, isHovered: idx == hoveredIndex);
                }
            }
        }

        private void DrawGridCell(SpriteBatch spriteBatch, XeTerminalGridItem item, Rectangle cellRect, bool isHovered)
        {
            var entry = item.Entry;
            Color bg = isHovered
                ? XeUiPalette.WithAlpha(XeUiPalette.NeutralBtn, 250)
                : (item.IsInProgress ? XeUiPalette.WarnBgDark : (item.IsPinned ? XeUiPalette.WithAlpha(XeUiPalette.ScrimSubtle, 240) : XeUiPalette.PanelOverlay));
            GUI.DrawRectangle(spriteBatch, cellRect, bg, isFilled: true);

            Color border = isHovered
                ? XeUiPalette.WithAlpha(XeUiPalette.TextSage, 245)
                : (entry.IsAiLocked
                    ? XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 235)
                    : (item.IsInProgress
                        ? GUIStyle.Orange * 0.9f
                        : (item.IsPinned
                            ? XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 205)
                            : (entry.Key.Quality > 0 ? GUIStyle.GetQualityColor(entry.Key.Quality) * 0.95f : XeUiPalette.WithAlpha(XeUiPalette.NeutralBtnHover, 210)))));
            float borderThickness = (isHovered || item.IsPinned || entry.IsAiLocked) ? 2f : (entry.Key.Quality > 0 ? 1.5f : 1f);
            GUI.DrawRectangle(spriteBatch, cellRect, border, isFilled: false, thickness: borderThickness);

            ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? prefab);
            Sprite? icon;
            if (XeRuleIconHelper.IsSpriteDrawable(prefab?.InventoryIcon))
            {
                icon = prefab!.InventoryIcon;
            }
            else if (XeRuleIconHelper.IsSpriteDrawable(prefab?.Sprite))
            {
                icon = prefab!.Sprite;
            }
            else if (prefab != null)
            {
                icon = XeRuleIconHelper.GetMiscFallbackSprite();
            }
            else
            {
                icon = null;
            }
            if (XeRuleIconHelper.IsSpriteDrawable(icon))
            {
                Color iconColor = prefab == null
                    ? Color.White
                    : (ReferenceEquals(icon, prefab.InventoryIcon)
                        ? prefab.InventoryIconColor
                        : (ReferenceEquals(icon, prefab.Sprite) ? prefab.SpriteColor : Color.White * 0.72f));

                if (entry.TotalCount == 0 && item.IsCraftable)
                {
                    iconColor *= 0.72f;
                }
                else if (entry.UsableCount == 0 && entry.DegradedCount > 0)
                {
                    iconColor = Color.Lerp(iconColor, Color.Gray, 0.45f);
                }

                float maxIcon = cellRect.Width * 0.68f;
                float scale = Math.Min(maxIcon / icon!.size.X, maxIcon / icon.size.Y);
                Vector2 center = new Vector2(cellRect.Center.X, cellRect.Center.Y - 2f);
                icon.Draw(spriteBatch, center, iconColor, icon.Origin, rotate: 0f, scale: scale);
            }
            else if (prefab == null)
            {
                var qFont = GUIStyle.LargeFont ?? GUIStyle.SubHeadingFont ?? GUIStyle.Font;
                Vector2 qSize = qFont.MeasureString("?");
                Vector2 qPos = new Vector2(cellRect.Center.X - qSize.X * 0.5f, cellRect.Center.Y - qSize.Y * 0.5f - 2f);
                qFont.DrawString(spriteBatch, "?", qPos + new Vector2(1f, 1f), Color.Black * 0.85f);
                qFont.DrawString(spriteBatch, "?", qPos, XeUiPalette.StatusOrange);
            }

            bool isFavorited = viewModel.IsItemFavorited(entry.Key.Identifier);
            if (item.IsCraftable && entry.TotalCount > 0)
            {
                Color plusColor = item.IsInProgress ? GUIStyle.Orange : GUIStyle.Blue;
                var plusFont = GUIStyle.SubHeadingFont ?? GUIStyle.Font;
                Vector2 plusSz = plusFont.MeasureString("+");
                var plusPos = new Vector2(cellRect.Right - plusSz.X - 4, cellRect.Y + 1);
                plusFont.DrawString(spriteBatch, "+", plusPos + new Vector2(1f, 1f), Color.Black * 0.9f);
                plusFont.DrawString(spriteBatch, "+", plusPos, plusColor);
            }

            float bottomIconY = entry.HasAmmoTelemetry ? cellRect.Bottom - 13f : cellRect.Bottom - 11f;
            if (isFavorited)
            {
                DrawPinStar(spriteBatch, new Vector2(cellRect.X + 9f, bottomIconY), 11f);
            }
            if (entry.IsAiLocked)
            {
                float lockX = isFavorited ? cellRect.X + 24f : cellRect.X + 10f;
                DrawAiLockBadge(spriteBatch, new Vector2(lockX, bottomIconY), 14f);
            }

            if (XenoEnergistics.Storage.XeItemVariantHelper.ParseVariantKey(entry.Key.NormalizedVariantKey).IsIllicit)
            {
                // Subtle coral-red outline + dot matching vanilla's restricted/illicit hand warning.
                GUI.DrawRectangle(spriteBatch, cellRect, XeUiPalette.WithAlpha(XeUiPalette.StatusRed, 220), isFilled: false);
                GUI.DrawRectangle(spriteBatch, new Rectangle(cellRect.X + 3, cellRect.Y + 3, 6, 6), XeUiPalette.WithAlpha(XeUiPalette.StatusRed, 240), isFilled: true);
            }

            string countStr = entry.TotalCount > 0
                ? XeGridLayoutMath.FormatCompactCount(entry.TotalCount)
                : (item.IsCraftable ? TextManager.Get("xe.ui.badge.craft").Fallback("Craft").Value : "0");
            Vector2 countSize = GUIStyle.SmallFont.MeasureString(countStr);
            int bottomPad = entry.HasAmmoTelemetry ? 6 : 4;
            Vector2 countPos = new Vector2(cellRect.Right - countSize.X - 4, cellRect.Bottom - countSize.Y - bottomPad);
            Color countColor = entry.TotalCount == 0
                ? (item.IsCraftable ? (item.IsInProgress ? Color.Gold : Color.Cyan) : GUIStyle.TextColorDim)
                : (entry.UsableCount > 0 ? GUIStyle.TextColorBright : GUIStyle.Orange);
            GUIStyle.SmallFont.DrawString(spriteBatch, countStr, countPos + new Vector2(1f, 1f), Color.Black * 0.85f);
            GUIStyle.SmallFont.DrawString(spriteBatch, countStr, countPos, countColor);

            // Bottom telemetry bar: ammo/charge fill bar (for loaded gear) or usable/degraded health strip
            int barWidth = cellRect.Width - 2;
            if (entry.TotalCount > 0 && entry.HasAmmoTelemetry)
            {
                int barY = cellRect.Bottom - 4;
                GUI.DrawRectangle(spriteBatch, new Rectangle(cellRect.X + 1, barY, barWidth, 3), XeUiPalette.PanelOverlay, isFilled: true);
                float fillRatio = MathHelper.Clamp(entry.AmmoFillPct >= 0f ? entry.AmmoFillPct : 0f, 0f, 1f);
                int fillW = (int)MathF.Round(barWidth * fillRatio);
                if (fillW > 0)
                {
                    GUI.DrawRectangle(spriteBatch, new Rectangle(cellRect.X + 1, barY, fillW, 3), ResolveAmmoColor(fillRatio), isFilled: true);
                }
            }
            else if (entry.DegradedCount > 0 && entry.TotalCount > 0)
            {
                int barY = cellRect.Bottom - 3;
                float usableRatio = MathHelper.Clamp((float)entry.UsableCount / entry.TotalCount, 0f, 1f);
                int greenW = (int)(barWidth * usableRatio);
                if (greenW > 0)
                {
                    GUI.DrawRectangle(spriteBatch, new Rectangle(cellRect.X + 1, barY, greenW, 2), GUIStyle.Green, isFilled: true);
                }
                if (barWidth - greenW > 0)
                {
                    GUI.DrawRectangle(spriteBatch, new Rectangle(cellRect.X + 1 + greenW, barY, barWidth - greenW, 2), GUIStyle.Orange, isFilled: true);
                }
            }
        }

        private void DrawList(SpriteBatch spriteBatch, Rectangle rect)
        {
            GetListMetrics(rect, out int padding, out int rowHeight, out int gap, out int visibleRows);
            int pitch = rowHeight + gap;
            int endRow = Math.Min(items.Count, scrollRow + visibleRows + 1);
            int rowWidth = Math.Max(40, rect.Width - padding * 2);

            for (int i = scrollRow; i < endRow; i++)
            {
                int y = rect.Y + padding + (i - scrollRow) * pitch;
                if (y + rowHeight > rect.Bottom - 2) { break; }

                var rowRect = new Rectangle(rect.X + padding, y, rowWidth, rowHeight);
                DrawListRow(spriteBatch, items[i], rowRect, isHovered: i == hoveredIndex, alternate: (i & 1) == 1);
            }
        }

        private void DrawListRow(SpriteBatch spriteBatch, XeTerminalGridItem item, Rectangle rowRect, bool isHovered, bool alternate)
        {
            var entry = item.Entry;
            Color bg = isHovered
                ? XeUiPalette.WithAlpha(XeUiPalette.NeutralBtn, 245)
                : (item.IsInProgress
                    ? XeUiPalette.WithAlpha(XeUiPalette.WarnBgDark, 230)
                    : (alternate ? XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 225) : XeUiPalette.WithAlpha(XeUiPalette.ChartBg, 225)));
            GUI.DrawRectangle(spriteBatch, rowRect, bg, isFilled: true);
            if (isHovered || item.IsPinned || entry.IsAiLocked)
            {
                Color border = isHovered
                    ? XeUiPalette.WithAlpha(XeUiPalette.TextSage, 245)
                    : (entry.IsAiLocked
                        ? XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 235)
                        : (item.IsInProgress ? GUIStyle.Orange : XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 195)));
                GUI.DrawRectangle(spriteBatch, rowRect, border, isFilled: false, thickness: 1.5f);
            }

            ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? prefab);
            Sprite? icon = XeRuleIconHelper.IsSpriteDrawable(prefab?.InventoryIcon)
                ? prefab!.InventoryIcon
                : (XeRuleIconHelper.IsSpriteDrawable(prefab?.Sprite)
                    ? prefab!.Sprite
                    : (prefab != null ? XeRuleIconHelper.GetMiscFallbackSprite() : null));
            int iconBox = rowRect.Height - 6;
            if (XeRuleIconHelper.IsSpriteDrawable(icon))
            {
                Color iconColor = prefab == null
                    ? Color.White
                    : (ReferenceEquals(icon, prefab.InventoryIcon)
                        ? prefab.InventoryIconColor
                        : (ReferenceEquals(icon, prefab.Sprite) ? prefab.SpriteColor : Color.White * 0.72f));
                if (entry.TotalCount == 0 && item.IsCraftable)
                {
                    iconColor *= 0.72f;
                }
                float scale = Math.Min((float)iconBox / icon!.size.X, (float)iconBox / icon.size.Y);
                Vector2 iconCenter = new Vector2(rowRect.X + 6 + iconBox * 0.5f, rowRect.Center.Y);
                icon.Draw(spriteBatch, iconCenter, iconColor, icon.Origin, rotate: 0f, scale: scale);
            }
            else if (prefab == null)
            {
                var qFont = GUIStyle.SubHeadingFont ?? GUIStyle.Font;
                Vector2 qSize = qFont.MeasureString("?");
                Vector2 qPos = new Vector2(rowRect.X + 6 + iconBox * 0.5f - qSize.X * 0.5f, rowRect.Center.Y - qSize.Y * 0.5f);
                qFont.DrawString(spriteBatch, "?", qPos + new Vector2(1f, 1f), Color.Black * 0.85f);
                qFont.DrawString(spriteBatch, "?", qPos, XeUiPalette.StatusOrange);
            }

            string displayName = viewModel.GetLocalizedName(entry.Key.Identifier, prefab);
            float textY = rowRect.Y + (rowRect.Height - GUIStyle.SmallFont.LineHeight) * 0.5f;
            float nameX = rowRect.X + iconBox + 14;
            if (item.IsCraftable && entry.TotalCount > 0)
            {
                Color plusColor = item.IsInProgress ? GUIStyle.Orange : GUIStyle.Blue;
                var plusPos = new Vector2(nameX, textY);
                GUIStyle.SmallFont.DrawString(spriteBatch, "+", plusPos + new Vector2(1f, 1f), Color.Black * 0.85f);
                GUIStyle.SmallFont.DrawString(spriteBatch, "+", plusPos, plusColor);
                nameX += GUIStyle.SmallFont.MeasureString("+ ").X;
            }
            bool rowFav = viewModel.IsItemFavorited(entry.Key.Identifier);
            float rightIconX = rowRect.Right - 11f;
            if (rowFav)
            {
                DrawPinStar(spriteBatch, new Vector2(rightIconX, rowRect.Center.Y), 10f);
                rightIconX -= 14f;
            }
            if (entry.IsAiLocked)
            {
                DrawAiLockBadge(spriteBatch, new Vector2(rightIconX, rowRect.Center.Y), 13f);
                rightIconX -= 16f;
            }

            float rightEdge = Math.Min(rowRect.Right - 22f, rightIconX - 4f);
            float countLeftEdge;
            if (entry.TotalCount == 0 && item.IsCraftable)
            {
                string craftBadge = TextManager.Get("xe.ui.badge.craft").Fallback("Craft").Value;
                Vector2 cSize = GUIStyle.SmallFont.MeasureString(craftBadge);
                countLeftEdge = rightEdge - cSize.X;
                GUIStyle.SmallFont.DrawString(spriteBatch, craftBadge, new Vector2(countLeftEdge, textY), item.IsInProgress ? Color.Gold : Color.Cyan);
            }
            else
            {
                string countStr = $"x{entry.UsableCount}";
                Vector2 countSize = GUIStyle.SmallFont.MeasureString(countStr);
                if (entry.DegradedCount > 0)
                {
                    string degStr = $"(~{entry.DegradedCount})";
                    Vector2 degSize = GUIStyle.SmallFont.MeasureString(degStr);
                    GUIStyle.SmallFont.DrawString(spriteBatch, degStr, new Vector2(rightEdge - degSize.X, textY), GUIStyle.Orange);
                    rightEdge -= degSize.X + 8;
                }
                countLeftEdge = rightEdge - countSize.X;
                GUIStyle.SmallFont.DrawString(spriteBatch, countStr, new Vector2(countLeftEdge, textY), GUIStyle.TextColorBright);
            }

            float maxNameWidth = Math.Max(40f, countLeftEdge - nameX - 8f);
            string fittedName = ToolBox.LimitString(displayName, GUIStyle.SmallFont, (int)maxNameWidth).Value;
            GUIStyle.SmallFont.DrawString(spriteBatch, fittedName, new Vector2(nameX, textY), GUIStyle.TextColorNormal);

            float metaX = nameX + GUIStyle.SmallFont.MeasureString(fittedName).X + 4f;
            if (entry.Key.Quality > 0)
            {
                string qualityTag = GetLocalizedQualityTag(entry.Key.Quality);
                if (!string.IsNullOrEmpty(qualityTag))
                {
                    float qW = GUIStyle.SmallFont.MeasureString(qualityTag).X;
                    if (metaX + qW < countLeftEdge - 8f)
                    {
                        GUIStyle.SmallFont.DrawString(spriteBatch, qualityTag, new Vector2(metaX, textY), GUIStyle.GetQualityColor(entry.Key.Quality));
                        metaX += qW + 6f;
                    }
                }
            }

            if (entry.Key.HasVariant)
            {
                string inlineTag = BuildVariantInlineTag(entry);
                if (!string.IsNullOrEmpty(inlineTag))
                {
                    float vW = GUIStyle.SmallFont.MeasureString(inlineTag).X;
                    if (metaX + vW < countLeftEdge - 8f)
                    {
                        Color vClr = entry.HasAmmoTelemetry ? ResolveAmmoColor(entry.AmmoFillPct) : Color.LightCyan;
                        GUIStyle.SmallFont.DrawString(spriteBatch, inlineTag, new Vector2(metaX, textY), vClr);
                    }
                }
            }
        }

        private static Color ResolveAmmoColor(float fillRatio)
        {
            if (fillRatio < 0f) { return Color.LightCyan; }
            if (fillRatio <= 0.01f) { return GUIStyle.Red; }
            if (fillRatio < 0.25f) { return GUIStyle.Red; }
            if (fillRatio < 0.55f) { return GUIStyle.Orange; }
            return XeUiPalette.StatusGreen;
        }

        private string BuildVariantInlineTag(XeAggregatedEntry entry)
        {
            string vk = entry.Key.NormalizedVariantKey;
            if (string.IsNullOrEmpty(vk)) { return string.Empty; }

            if (vk.StartsWith("id:", StringComparison.Ordinal))
            {
                return $"[{vk.Substring(3)}]";
            }

            string payloadName = ResolveLocalizedPayloadName(entry, vk);

            string badge = entry.HasAmmoTelemetry
                ? XenoEnergistics.Storage.XeItemVariantHelper.FormatCompactAmmoBadge(entry.AmmoCount, entry.AmmoCapacity, entry.AmmoFillPct)
                : string.Empty;

            if (!string.IsNullOrEmpty(payloadName) && !string.IsNullOrEmpty(badge))
            {
                return $"[{payloadName} {badge}]";
            }
            if (!string.IsNullOrEmpty(payloadName))
            {
                return $"[{payloadName}]";
            }
            return !string.IsNullOrEmpty(badge) ? $"[{badge}]" : string.Empty;
        }

        public static string PreventOrphanPunctuation(string wrapped)
        {
            if (string.IsNullOrEmpty(wrapped) || wrapped.Length < 3) { return wrapped; }
            int nl = wrapped.LastIndexOf('\n');
            if (nl <= 0 || nl >= wrapped.Length - 1) { return wrapped; }
            string tail = wrapped.Substring(nl + 1).Trim();
            if (tail.Length == 1 && (tail[0] is '。' or '.' or '！' or '!' or '？' or '?' or '，' or ',' or '；' or ';'))
            {
                return wrapped.Substring(0, nl) + tail;
            }
            return wrapped;
        }

        private string BuildVariantTooltipLine(XeAggregatedEntry entry)
        {
            var parsed = XenoEnergistics.Storage.XeItemVariantHelper.ParseVariantKey(entry.Key.NormalizedVariantKey);
            if (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.None ||
                parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Unknown)
            {
                return string.Empty;
            }

            if (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Owner)
            {
                string owner = parsed.Body;
                string txt = TextManager.GetWithVariable("xe.ui.variant.owner", "%1", owner)
                    .Fallback($"Owner: {owner}").Value;
                return $"‖color:#7fd8ff‖{txt}‖color:end‖";
            }

            if (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Fixture)
            {
                string fixName = !entry.VariantItemId.IsEmpty ? viewModel.GetLocalizedName(entry.VariantItemId) : parsed.Body;
                string txt = TextManager.GetWithVariable("xe.ui.variant.fixture", "%1", fixName)
                    .Fallback($"Packed: {fixName}").Value;
                return $"‖color:#7fd8ff‖{txt}‖color:end‖";
            }

            string payloadName = ResolveLocalizedPayloadName(entry, entry.Key.NormalizedVariantKey);
            if (string.IsNullOrEmpty(payloadName))
            {
                if (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Pack && parsed.IsMixed)
                {
                    payloadName = TextManager.Get("xe.ui.variant.mixed").Fallback("Mixed").Value;
                }
                else
                {
                    return string.Empty;
                }
            }

            string badge = entry.HasAmmoTelemetry
                ? XenoEnergistics.Storage.XeItemVariantHelper.FormatCompactAmmoBadge(entry.AmmoCount, entry.AmmoCapacity, entry.AmmoFillPct)
                : string.Empty;

            string colorHex = entry.HasAmmoTelemetry
                ? XMLExtensions.ToStringHex(ResolveAmmoColor(entry.AmmoFillPct))
                : "#7fd8ff";

            if (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Pack)
            {
                string detail = string.IsNullOrEmpty(badge) ? payloadName : $"{payloadName} ({badge})";
                string txt = TextManager.GetWithVariable("xe.ui.variant.contents", "%1", detail)
                    .Fallback($"Contents: {detail}").Value;
                return $"‖color:{colorHex}‖{txt}‖color:end‖";
            }

            string loadedDetail = string.IsNullOrEmpty(badge) ? payloadName : $"{payloadName} ({badge})";
            string loadedTxt = TextManager.GetWithVariable("xe.ui.variant.loaded", "%1", loadedDetail)
                .Fallback($"Loaded: {loadedDetail}").Value;
            return $"‖color:{colorHex}‖{loadedTxt}‖color:end‖";
        }

        private string ResolveLocalizedPayloadName(XeAggregatedEntry entry, string vk)
        {
            var parsed = XenoEnergistics.Storage.XeItemVariantHelper.ParseVariantKey(vk);
            if (parsed.Kind is XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Load or XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Pack)
            {
                if (parsed.Parts.Length == 1)
                {
                    Identifier pid = parsed.Parts[0].ToIdentifier();
                    if (ItemPrefab.Prefabs.ContainsKey(pid))
                    {
                        return viewModel.GetLocalizedName(pid);
                    }
                }
                else if (parsed.Parts.Length > 1)
                {
                    var names = new List<string>(Math.Min(3, parsed.Parts.Length));
                    for (int i = 0; i < parsed.Parts.Length && names.Count < 3; i++)
                    {
                        Identifier pid = parsed.Parts[i].ToIdentifier();
                        if (ItemPrefab.Prefabs.ContainsKey(pid))
                        {
                            names.Add(viewModel.GetLocalizedName(pid));
                        }
                    }
                    if (names.Count > 0)
                    {
                        return string.Join(" + ", names);
                    }
                }
            }

            if (!entry.VariantItemId.IsEmpty && ItemPrefab.Prefabs.ContainsKey(entry.VariantItemId))
            {
                return viewModel.GetLocalizedName(entry.VariantItemId);
            }
            return (parsed.Kind == XenoEnergistics.Storage.XeItemVariantHelper.XeVariantKind.Pack && parsed.IsMixed)
                ? TextManager.Get("xe.ui.variant.mixed").Fallback("Mixed").Value
                : string.Empty;
        }

        private static string GetLocalizedQualityTag(int quality)
        {
            int q = Math.Clamp(quality, 1, 3);
            string raw = TextManager.GetWithVariable($"itemname.quality{q}", "[itemname]", string.Empty).Value;
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("itemname.quality", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
            return RichString.Rich(raw).SanitizedValue.Trim();
        }

        private static Sprite? _starSprite;
        private static bool _starSpriteResolved;

        public static void ResetStaticCache()
        {
            _starSprite = null;
            _starSpriteResolved = false;
        }

        private static void DrawPinStar(SpriteBatch sb, Vector2 center, float targetSize)
        {
            DrawTintedStar(sb, center, targetSize, Color.Gold);
        }

        private static void DrawTintedStar(SpriteBatch sb, Vector2 center, float targetSize, Color tint)
        {
            if (!_starSpriteResolved || (_starSprite != null && !XeRuleIconHelper.IsSpriteDrawable(_starSprite)))
            {
                _starSpriteResolved = true;
                _starSprite = GUIStyle.GetComponentStyle("GUIStarIconBright")?.GetDefaultSprite();
            }

            if (XeRuleIconHelper.IsSpriteDrawable(_starSprite))
            {
                float scale = targetSize / Math.Max(_starSprite!.size.X, _starSprite.size.Y);
                _starSprite.Draw(sb, center + new Vector2(1f, 1f), Color.Black * 0.75f, _starSprite.Origin, 0f, scale);
                _starSprite.Draw(sb, center, tint, _starSprite.Origin, 0f, scale);
                return;
            }

            var font = GUIStyle.SmallFont;
            Vector2 sz = font.MeasureString("★");
            Vector2 pos = new Vector2(center.X - sz.X * 0.5f, center.Y - sz.Y * 0.5f);
            font.DrawString(sb, "★", pos + new Vector2(1f, 1f), Color.Black * 0.8f);
            font.DrawString(sb, "★", pos, tint);
        }

        private static void DrawAiLockBadge(SpriteBatch sb, Vector2 center, float targetSize)
        {
            int box = Math.Max(11, (int)MathF.Round(targetSize) + 2);
            int bx = (int)MathF.Round(center.X - box * 0.5f);
            int by = (int)MathF.Round(center.Y - box * 0.5f);
            var bgRect = new Rectangle(bx, by, box, box);
            Color amber = XeUiPalette.StatusAmber;
            Color shackle = XeUiPalette.StatusGold;

            // High-contrast backing pill so padlock stays legible over bright or dark item icons
            GUI.DrawRectangle(sb, bgRect, XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 228), isFilled: true);
            GUI.DrawRectangle(sb, bgRect, amber * 0.72f, isFilled: false, thickness: 1f);

            int bodyW = Math.Max(7, box - 5);
            int bodyH = Math.Max(5, (box - 4) * 55 / 100);
            int bodyX = bx + (box - bodyW) / 2;
            int bodyY = by + box - bodyH - 2;

            int shackleW = Math.Max(5, bodyW - 2);
            int shackleH = Math.Max(3, bodyY - (by + 2));
            int shackleX = bx + (box - shackleW) / 2;
            int shackleY = bodyY - shackleH;

            // Padlock shackle (top U-arch)
            GUI.DrawRectangle(sb, new Rectangle(shackleX + 1, shackleY, Math.Max(1, shackleW - 2), 1), shackle, isFilled: true);
            GUI.DrawRectangle(sb, new Rectangle(shackleX, shackleY + 1, 1, Math.Max(1, shackleH)), shackle, isFilled: true);
            GUI.DrawRectangle(sb, new Rectangle(shackleX + shackleW - 1, shackleY + 1, 1, Math.Max(1, shackleH)), shackle, isFilled: true);

            // Padlock body + dark keyhole cutout
            GUI.DrawRectangle(sb, new Rectangle(bodyX, bodyY, bodyW, bodyH), amber, isFilled: true);
            int khW = bodyW >= 8 ? 2 : 1;
            int khH = Math.Max(2, bodyH - 2);
            int khX = bodyX + (bodyW - khW) / 2;
            int khY = bodyY + 1;
            GUI.DrawRectangle(sb, new Rectangle(khX, khY, khW, khH), XeUiPalette.WithAlpha(XeUiPalette.ChartBg, 245), isFilled: true);
        }
    }
}
#endif
