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
        private bool lastTooltipCraftable;
        private bool lastTooltipInProgress;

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

            canvas = new GUICustomComponent(new RectTransform(new Vector2(0.975f, 1f), row.RectTransform), DrawViewport, UpdateViewport)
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
            slotSize = Math.Max(48, GUI.IntScale(64f));
            gap = Math.Max(4, GUI.IntScale(6f));
            columns = XeGridLayoutMath.ComputeGridColumns(rect.Width, slotSize, gap, padding);
            visibleRows = XeGridLayoutMath.ComputeVisibleRows(rect.Height, slotSize + gap, padding);
        }

        private void GetListMetrics(Rectangle rect, out int padding, out int rowHeight, out int gap, out int visibleRows)
        {
            padding = Math.Max(6, GUI.IntScale(8f));
            rowHeight = Math.Max(28, GUI.IntScale(34f));
            gap = Math.Max(2, GUI.IntScale(3f));
            visibleRows = XeGridLayoutMath.ComputeVisibleRows(rect.Height, rowHeight + gap, padding);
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
                    hoveredIndex = XeGridLayoutMath.HitTestGridIndex(localX, localY, padding, slotSize, gap, columns, scrollRow, items.Count);
                    if (hoveredIndex >= 0)
                    {
                        int col = hoveredIndex % columns;
                        int row = (hoveredIndex / columns) - scrollRow;
                        int pitch = slotSize + gap;
                        int cellX = rect.X + padding + col * pitch;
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

                if (PlayerInput.IsAltDown() && PlayerInput.PrimaryMouseButtonClicked())
                {
                    if (item.IsCraftable)
                    {
                        OnRequestCraftItem?.Invoke(entry.Key.Identifier);
                    }
                }
                else if (PlayerInput.IsAltDown() && PlayerInput.SecondaryMouseButtonClicked())
                {
                    if (entry.TotalCount > 0)
                    {
                        string displayName = viewModel.GetLocalizedName(entry.Key.Identifier);
                        XeCommandBus.RequestLocateItem(terminalId, entry.Key, displayName);
                    }
                }
                else if ((shiftHeld && PlayerInput.SecondaryMouseButtonClicked()) ||
                         (GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(Keys.P)))
                {
                    viewModel.ToggleManualPin(entry.Key.Identifier);
                }
                else if (PlayerInput.PrimaryMouseButtonClicked())
                {
                    if ((entry.TotalCount == 0 && item.IsCraftable) ||
                        (viewModel.ContentFilter == TerminalContentFilter.CraftableOnly && item.IsCraftable && !shiftHeld))
                    {
                        OnRequestCraftItem?.Invoke(entry.Key.Identifier);
                    }
                    else if (entry.TotalCount > 0)
                    {
                        int count = shiftHeld ? Math.Max(1, entry.MaxStackSize) : 1;
                        XeCommandBus.RequestExtract(terminalId, entry.Key, count, Character.Controlled);
                    }
                }
                else if (PlayerInput.SecondaryMouseButtonClicked())
                {
                    if (entry.TotalCount > 0)
                    {
                        int count = Math.Max(1, entry.MaxStackSize);
                        XeCommandBus.RequestExtract(terminalId, entry.Key, count, Character.Controlled);
                    }
                    else if (item.IsCraftable)
                    {
                        OnRequestCraftItem?.Invoke(entry.Key.Identifier);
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
                    lastTooltipCraftable = false;
                    lastTooltipInProgress = false;
                    currentTooltip = RichString.Rich(string.Empty);
                    hasTooltip = false;
                }
                return;
            }

            var item = items[hoveredIndex];
            var entry = item.Entry;
            if (hasTooltip &&
                entry.Key == lastTooltipKey &&
                entry.UsableCount == lastTooltipUsable &&
                entry.DegradedCount == lastTooltipDegraded &&
                item.IsCraftable == lastTooltipCraftable &&
                item.IsInProgress == lastTooltipInProgress)
            {
                return;
            }

            lastTooltipKey = entry.Key;
            lastTooltipUsable = entry.UsableCount;
            lastTooltipDegraded = entry.DegradedCount;
            lastTooltipCraftable = item.IsCraftable;
            lastTooltipInProgress = item.IsInProgress;

            ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? prefab);
            string name = viewModel.GetLocalizedName(entry.Key.Identifier, prefab);
            string titleHex = entry.Key.Quality > 0
                ? XMLExtensions.ToStringHex(GUIStyle.GetQualityColor(entry.Key.Quality))
                : "#ffffff";
            string headerLine = entry.Key.Quality > 0
                ? TextManager.GetWithVariable($"itemname.quality{Math.Clamp(entry.Key.Quality, 1, 3)}", "[itemname]", name)
                    .Fallback($"‖color:{titleHex}‖{name}‖color:end‖").Value
                : $"‖color:{titleHex}‖{name}‖color:end‖";

            var statusParts = new List<string>(2);
            if (entry.DegradedCount > 0)
            {
                string degradedLabel = TextManager.Get("xe.ui.degraded").Fallback("Degraded").Value;
                statusParts.Add($"‖color:#ffd255‖{degradedLabel}: {entry.DegradedCount}‖color:end‖");
            }
            if (item.IsInProgress)
            {
                string activeLabel = TextManager.Get("xe.craft.autorule.status.active").Fallback("Crafting").Value;
                statusParts.Add($"‖color:#66e099‖{activeLabel}‖color:end‖");
            }
            else if (entry.UsableCount <= 0 && entry.DegradedCount <= 0 && item.IsCraftable)
            {
                string craftBadge = TextManager.Get("xe.ui.badge.craft").Fallback("Craft").Value;
                statusParts.Add($"‖color:#7fd8ff‖{craftBadge}‖color:end‖");
            }

            string desc = prefab?.Description?.Value?.Trim() ?? string.Empty;
            if (desc.Length > 180 && !desc.Contains('\u2016'))
            {
                desc = desc.Substring(0, 177) + "...";
            }

            var lines = new List<string>(3) { headerLine };
            if (statusParts.Count > 0)
            {
                lines.Add(string.Join("  ·  ", statusParts));
            }
            if (!string.IsNullOrWhiteSpace(desc))
            {
                lines.Add(desc);
            }

            currentTooltip = RichString.Rich(string.Join("\n", lines));
            hasTooltip = true;
        }

        public void DrawHoveredTooltip(SpriteBatch spriteBatch)
        {
            if (!hasTooltip || hoveredIndex < 0 || hoveredCellRect.IsEmpty || XeDragDropBridge.IsDraggingValidItem)
            {
                return;
            }
            if (canvas == null || !canvas.Visible)
            {
                return;
            }

            bool openUpward = hoveredCellRect.Bottom > GameMain.GraphicsHeight * 0.68f;
            var anchor = openUpward ? Anchor.TopLeft : Anchor.BottomLeft;
            var pivot = openUpward ? Pivot.BottomLeft : Pivot.TopLeft;
            GUIComponent.DrawToolTip(spriteBatch, currentTooltip, hoveredCellRect, anchor, pivot);
        }

        private void DrawViewport(SpriteBatch spriteBatch, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 0 || rect.Height <= 0) { return; }

            GUI.DrawRectangle(spriteBatch, rect, new Color(11, 17, 15, 240), isFilled: true);
            GUI.DrawRectangle(spriteBatch, rect, new Color(53, 69, 61, 220), isFilled: false, thickness: 1f);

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

            if (items.Count > 0 && (viewModel.IsLayoutFrozen || PlayerInput.IsShiftDown()))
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

                    int x = rect.X + padding + c * pitch;
                    var cellRect = new Rectangle(x, y, slotSize, slotSize);
                    DrawGridCell(spriteBatch, items[idx], cellRect, isHovered: idx == hoveredIndex);
                }
            }
        }

        private void DrawGridCell(SpriteBatch spriteBatch, XeTerminalGridItem item, Rectangle cellRect, bool isHovered)
        {
            var entry = item.Entry;
            Color bg = isHovered
                ? new Color(36, 52, 46, 250)
                : (item.IsInProgress ? new Color(42, 34, 18, 240) : (item.IsPinned ? new Color(24, 38, 34, 240) : new Color(18, 26, 23, 235)));
            GUI.DrawRectangle(spriteBatch, cellRect, bg, isFilled: true);

            Color border = isHovered
                ? new Color(169, 212, 187, 245)
                : (item.IsInProgress
                    ? GUIStyle.Orange * 0.9f
                    : (item.IsPinned
                        ? new Color(169, 212, 187, 200)
                        : (entry.Key.Quality > 0 ? GUIStyle.GetQualityColor(entry.Key.Quality) * 0.95f : new Color(58, 76, 68, 210))));
            float borderThickness = (isHovered || item.IsPinned) ? 2f : (entry.Key.Quality > 0 ? 1.5f : 1f);
            GUI.DrawRectangle(spriteBatch, cellRect, border, isFilled: false, thickness: borderThickness);

            ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? prefab);
            Sprite? icon = prefab?.InventoryIcon ?? prefab?.Sprite;
            if (icon != null && icon.size.X > 0f && icon.size.Y > 0f)
            {
                Color iconColor = prefab == null
                    ? Color.White
                    : (ReferenceEquals(icon, prefab.InventoryIcon) ? prefab.InventoryIconColor : prefab.SpriteColor);

                if (entry.TotalCount == 0 && item.IsCraftable)
                {
                    iconColor *= 0.72f;
                }
                else if (entry.UsableCount == 0 && entry.DegradedCount > 0)
                {
                    iconColor = Color.Lerp(iconColor, Color.Gray, 0.45f);
                }

                float maxIcon = cellRect.Width * 0.68f;
                float scale = Math.Min(maxIcon / icon.size.X, maxIcon / icon.size.Y);
                Vector2 center = new Vector2(cellRect.Center.X, cellRect.Center.Y - 2f);
                icon.Draw(spriteBatch, center, iconColor, icon.Origin, rotate: 0f, scale: scale);
            }

            bool manuallyPinned = viewModel.IsManuallyPinned(entry.Key.Identifier);
            if (item.IsCraftable && entry.TotalCount > 0)
            {
                Color plusColor = item.IsInProgress ? GUIStyle.Orange : GUIStyle.Blue;
                var plusFont = GUIStyle.SubHeadingFont ?? GUIStyle.Font;
                Vector2 plusSz = plusFont.MeasureString("+");
                var plusPos = new Vector2(cellRect.Right - plusSz.X - 4, cellRect.Y + 1);
                plusFont.DrawString(spriteBatch, "+", plusPos + new Vector2(1f, 1f), Color.Black * 0.9f);
                plusFont.DrawString(spriteBatch, "+", plusPos, plusColor);
            }

            if (manuallyPinned)
            {
                DrawPinStar(spriteBatch, new Vector2(cellRect.X + 9, cellRect.Bottom - 10), 11f);
            }

            string countStr = entry.TotalCount > 0
                ? XeGridLayoutMath.FormatCompactCount(entry.TotalCount)
                : (item.IsCraftable ? TextManager.Get("xe.ui.badge.craft").Fallback("Craft").Value : "0");
            Vector2 countSize = GUIStyle.SmallFont.MeasureString(countStr);
            Vector2 countPos = new Vector2(cellRect.Right - countSize.X - 4, cellRect.Bottom - countSize.Y - 4);
            Color countColor = entry.TotalCount == 0
                ? (item.IsCraftable ? (item.IsInProgress ? Color.Gold : Color.Cyan) : GUIStyle.TextColorDim)
                : (entry.UsableCount > 0 ? GUIStyle.TextColorBright : GUIStyle.Orange);
            GUIStyle.SmallFont.DrawString(spriteBatch, countStr, countPos + new Vector2(1f, 1f), Color.Black * 0.85f);
            GUIStyle.SmallFont.DrawString(spriteBatch, countStr, countPos, countColor);

            // Thin usable vs degraded health strip at bottom of cell
            int barWidth = cellRect.Width - 2;
            int barY = cellRect.Bottom - 3;
            if (entry.DegradedCount > 0 && entry.TotalCount > 0)
            {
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
                ? new Color(36, 52, 46, 245)
                : (item.IsInProgress
                    ? new Color(42, 34, 18, 230)
                    : (alternate ? new Color(20, 29, 25, 225) : new Color(15, 22, 19, 225)));
            GUI.DrawRectangle(spriteBatch, rowRect, bg, isFilled: true);
            if (isHovered || item.IsPinned)
            {
                Color border = isHovered ? new Color(169, 212, 187, 245) : (item.IsInProgress ? GUIStyle.Orange : new Color(169, 212, 187, 175));
                GUI.DrawRectangle(spriteBatch, rowRect, border, isFilled: false, thickness: 1.5f);
            }

            ItemPrefab.Prefabs.TryGet(entry.Key.Identifier, out ItemPrefab? prefab);
            Sprite? icon = prefab?.InventoryIcon ?? prefab?.Sprite;
            int iconBox = rowRect.Height - 6;
            if (icon != null && icon.size.X > 0f && icon.size.Y > 0f)
            {
                Color iconColor = prefab == null
                    ? Color.White
                    : (ReferenceEquals(icon, prefab.InventoryIcon) ? prefab.InventoryIconColor : prefab.SpriteColor);
                if (entry.TotalCount == 0 && item.IsCraftable)
                {
                    iconColor *= 0.72f;
                }
                float scale = Math.Min((float)iconBox / icon.size.X, (float)iconBox / icon.size.Y);
                Vector2 iconCenter = new Vector2(rowRect.X + 6 + iconBox * 0.5f, rowRect.Center.Y);
                icon.Draw(spriteBatch, iconCenter, iconColor, icon.Origin, rotate: 0f, scale: scale);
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
            GUIStyle.SmallFont.DrawString(spriteBatch, displayName, new Vector2(nameX, textY), GUIStyle.TextColorNormal);

            bool rowPinned = viewModel.IsManuallyPinned(entry.Key.Identifier);
            if (rowPinned)
            {
                DrawPinStar(spriteBatch, new Vector2(rowRect.Right - 11f, rowRect.Center.Y), 10f);
            }

            float rightEdge = rowRect.Right - 22;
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

            if (entry.Key.Quality > 0)
            {
                string qualityTag = GetLocalizedQualityTag(entry.Key.Quality);
                if (!string.IsNullOrEmpty(qualityTag))
                {
                    float qX = nameX + GUIStyle.SmallFont.MeasureString(displayName).X + 4f;
                    float qW = GUIStyle.SmallFont.MeasureString(qualityTag).X;
                    if (qX + qW < countLeftEdge - 8f)
                    {
                        GUIStyle.SmallFont.DrawString(spriteBatch, qualityTag, new Vector2(qX, textY), GUIStyle.GetQualityColor(entry.Key.Quality));
                    }
                }
            }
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

        private static void DrawPinStar(SpriteBatch sb, Vector2 center, float targetSize)
        {
            DrawTintedStar(sb, center, targetSize, Color.Gold);
        }

        private static void DrawTintedStar(SpriteBatch sb, Vector2 center, float targetSize, Color tint)
        {
            if (!_starSpriteResolved)
            {
                _starSpriteResolved = true;
                _starSprite = GUIStyle.GetComponentStyle("GUIStarIconBright")?.GetDefaultSprite();
            }

            if (_starSprite != null && _starSprite.size.X > 0f)
            {
                float scale = targetSize / Math.Max(_starSprite.size.X, _starSprite.size.Y);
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
    }
}
#endif
