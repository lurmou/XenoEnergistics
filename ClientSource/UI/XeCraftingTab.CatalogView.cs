#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Protocol;

namespace XenoEnergistics.UI
{
    public sealed partial class XeCraftingTab
    {
        private enum CatalogRowKind
        {
            CategoryHeader,
            CraftRecipe,
            DeconItem,
            AutoRule
        }

        private readonly struct CachedCraftSpec
        {
            public readonly XeRecipeSpec Spec;
            public readonly ItemPrefab Prefab;
            public readonly string Name;
            public readonly string DisplayLabel;
            public readonly int Tier;
            public readonly int StockCount;
            public readonly bool IsUnlocked;
            public readonly int CatOrder;
            public readonly MapEntityCategory Cat;
            public readonly float SkillSum;
            public readonly int Price;
            public readonly string BadgeText;
            public readonly Color BadgeColor;

            public CachedCraftSpec(
                XeRecipeSpec spec,
                ItemPrefab prefab,
                string name,
                string displayLabel,
                int tier,
                int stockCount,
                bool isUnlocked,
                int catOrder,
                MapEntityCategory cat,
                float skillSum,
                int price,
                string badgeText,
                Color badgeColor)
            {
                Spec = spec;
                Prefab = prefab;
                Name = name;
                DisplayLabel = displayLabel;
                Tier = tier;
                StockCount = stockCount;
                IsUnlocked = isUnlocked;
                CatOrder = catOrder;
                Cat = cat;
                SkillSum = skillSum;
                Price = price;
                BadgeText = badgeText;
                BadgeColor = badgeColor;
            }
        }

        private readonly struct CatalogRow
        {
            public readonly CatalogRowKind Kind;
            public readonly string GroupKey;
            public readonly string Title;
            public readonly int Count;
            public readonly Color AccentColor;
            public readonly bool IsCollapsed;
            public readonly bool ForceExpanded;
            public readonly bool IsFav;
            public readonly int CraftCacheIndex;
            public readonly XeAggregatedEntry? DeconEntry;
            public readonly ItemPrefab? Prefab;
            public readonly string RightText;
            public readonly Color RightColor;
            public readonly XeNetAutoRuleEntry AutoRule;

            private CatalogRow(
                CatalogRowKind kind,
                string groupKey,
                string title,
                int count,
                Color accentColor,
                bool isCollapsed,
                bool forceExpanded,
                bool isFav,
                int craftCacheIndex,
                XeAggregatedEntry? deconEntry,
                ItemPrefab? prefab,
                string rightText,
                Color rightColor,
                XeNetAutoRuleEntry autoRule)
            {
                Kind = kind;
                GroupKey = groupKey;
                Title = title;
                Count = count;
                AccentColor = accentColor;
                IsCollapsed = isCollapsed;
                ForceExpanded = forceExpanded;
                IsFav = isFav;
                CraftCacheIndex = craftCacheIndex;
                DeconEntry = deconEntry;
                Prefab = prefab;
                RightText = rightText;
                RightColor = rightColor;
                AutoRule = autoRule;
            }

            public static CatalogRow Header(string groupKey, string title, int count, Color accentColor, bool isCollapsed, bool forceExpanded)
                => new(CatalogRowKind.CategoryHeader, groupKey, title, count, accentColor, isCollapsed, forceExpanded, false, -1, null, null, count.ToString(), XeUiPalette.TextDim, default);

            public static CatalogRow Craft(int craftCacheIndex, bool isFav)
                => new(CatalogRowKind.CraftRecipe, string.Empty, string.Empty, 0, Color.Transparent, false, false, isFav, craftCacheIndex, null, null, string.Empty, Color.Transparent, default);

            public static CatalogRow Decon(XeAggregatedEntry entry, ItemPrefab prefab, string label, bool isFav)
                => new(CatalogRowKind.DeconItem, string.Empty, label, entry.TotalCount, Color.Transparent, false, false, isFav, -1, entry, prefab, $"\u00d7{entry.TotalCount}", Color.LightCyan, default);

            public static CatalogRow Rule(XeNetAutoRuleEntry rule, ItemPrefab? prefab, string label, bool isFav, string statusText, Color statusColor)
                => new(CatalogRowKind.AutoRule, string.Empty, label, 0, Color.Transparent, false, false, isFav, -1, null, prefab, statusText, statusColor, rule);
        }

        private readonly List<CachedCraftSpec> cachedCraftSpecs = new();
        private readonly List<int> filteredCraftIndices = new();
        private readonly List<CatalogRow> catalogRows = new();
        private string lastCraftTierCacheKey = string.Empty;
        private string cachedEmptyNoItemsText = "No items";
        private string cachedEmptyRulesText = "No custom rules";
        private int catalogScrollRow;
        private float lastSyncedCatalogBarScroll;
        private int hoveredCatalogIndex = -1;
        private Rectangle hoveredCatalogRect = Rectangle.Empty;
        private int catalogRevision;
        private int lastTooltipCatalogIndex = -1;
        private int lastTooltipCatalogRevision = -1;
        private RichString currentCatalogTooltip = RichString.Rich(string.Empty);
        private bool hasCatalogTooltip;
        private bool pendingCatalogResetScroll;

        private void ResetCatalogViewState()
        {
            cachedCraftSpecs.Clear();
            filteredCraftIndices.Clear();
            catalogRows.Clear();
            lastCraftTierCacheKey = string.Empty;
            catalogScrollRow = 0;
            lastSyncedCatalogBarScroll = 0f;
            hoveredCatalogIndex = -1;
            hoveredCatalogRect = Rectangle.Empty;
            catalogRevision = 0;
            lastTooltipCatalogIndex = -1;
            lastTooltipCatalogRevision = -1;
            currentCatalogTooltip = RichString.Rich(string.Empty);
            hasCatalogTooltip = false;
            pendingCatalogResetScroll = false;
        }

        private static int ComputeCatalogScrollBarWidth(int height)
        {
            // Match vanilla GUIListBox.GetScrollBarSize so the 9-slice thumb never collapses on narrow columns.
            int w = Math.Max(20, (int)MathF.Round((25f + 25f * GUI.Scale) * 0.5f));
            return height > 0 ? Math.Min(w, Math.Max(18, height / 3)) : w;
        }

        private void LayoutCatalogChildren()
        {
            if (catalogHost == null || catalogCanvas == null || catalogScrollBar == null) { return; }
            int w = catalogHost.Rect.Width;
            int h = catalogHost.Rect.Height;
            if (w <= 0 || h <= 0) { return; }
            int sbW = ComputeCatalogScrollBarWidth(h);
            const int gap = 4;
            int canvasW = Math.Max(1, w - sbW - gap);
            if (catalogCanvas.RectTransform.NonScaledSize.X != canvasW || catalogCanvas.RectTransform.NonScaledSize.Y != h)
            {
                catalogCanvas.RectTransform.Resize(new Point(canvasW, h));
            }
            if (catalogScrollBar.RectTransform.NonScaledSize.X != sbW || catalogScrollBar.RectTransform.NonScaledSize.Y != h)
            {
                catalogScrollBar.RectTransform.Resize(new Point(sbW, h));
            }
        }

        private void BuildCatalogCanvas(GUIFrame hostFrame)
        {
            hostFrame.ClearChildren();
            int sbW = ComputeCatalogScrollBarWidth(hostFrame.Rect.Height);
            int initH = Math.Max(1, hostFrame.Rect.Height);
            int initCanvasW = Math.Max(1, hostFrame.Rect.Width - sbW - 4);
            catalogCanvas = new GUICustomComponent(
                new RectTransform(new Point(initCanvasW, initH), hostFrame.RectTransform, Anchor.TopLeft),
                DrawCatalogViewport,
                UpdateCatalogViewport)
            {
                CanBeFocused = true
            };
            catalogScrollBar = new GUIScrollBar(
                new RectTransform(new Point(sbW, initH), hostFrame.RectTransform, Anchor.TopRight),
                barSize: 1f,
                style: "GUIScrollBar",
                isHorizontal: false);
            hostFrame.RectTransform.SizeChanged += LayoutCatalogChildren;
            LayoutCatalogChildren();
        }

        private static void GetCatalogMetrics(Rectangle rect, out int padding, out int rowHeight, out int gap, out int visibleRows)
        {
            padding = Math.Max(2, GUI.IntScale(2f));
            rowHeight = Math.Max(30, GUI.IntScale(33f));
            gap = 2;
            visibleRows = XeGridLayoutMath.ComputeVisibleRows(rect.Height, rowHeight + gap, padding, gap);
        }

        private void SyncCatalogScrollBar(int visibleRows)
        {
            int totalRows = catalogRows.Count;
            catalogScrollRow = XeGridLayoutMath.ClampScrollRow(catalogScrollRow, totalRows, visibleRows);
            int maxScroll = Math.Max(0, totalRows - visibleRows);
            if (catalogScrollBar == null) { return; }
            catalogScrollBar.BarSize = totalRows > 0 ? MathHelper.Clamp((float)visibleRows / totalRows, 0.08f, 1f) : 1f;
            catalogScrollBar.Enabled = maxScroll > 0;
            float target = maxScroll > 0 ? (float)catalogScrollRow / maxScroll : 0f;
            catalogScrollBar.BarScroll = target;
            lastSyncedCatalogBarScroll = target;
        }

        private void UpdateCatalogViewport(float deltaTime, GUICustomComponent _)
        {
            LayoutCatalogChildren();
            if (catalogCanvas == null || !catalogCanvas.Visible) { return; }
            var rect = catalogCanvas.Rect;
            if (rect.Width <= 10 || rect.Height <= 10) { return; }

            GetCatalogMetrics(rect, out int padding, out int rowHeight, out int gap, out int visibleRows);
            int maxScroll = Math.Max(0, catalogRows.Count - visibleRows);

            if (catalogScrollBar != null && maxScroll > 0 && Math.Abs(catalogScrollBar.BarScroll - lastSyncedCatalogBarScroll) > 0.001f)
            {
                catalogScrollRow = (int)Math.Round(catalogScrollBar.BarScroll * maxScroll);
            }
            else if (rect.Contains(PlayerInput.MousePosition) && maxScroll > 0)
            {
                int wheel = PlayerInput.ScrollWheelSpeed;
                if (wheel != 0)
                {
                    catalogScrollRow -= Math.Sign(wheel);
                }
            }

            SyncCatalogScrollBar(visibleRows);

            bool mouseOverCanvas = GUI.IsMouseOn(catalogCanvas);
            if (mouseOverCanvas)
            {
                int localY = (int)PlayerInput.MousePosition.Y - rect.Y;
                hoveredCatalogIndex = XeGridLayoutMath.HitTestListIndex(localY, padding, rowHeight, gap, catalogScrollRow, catalogRows.Count);
                if (hoveredCatalogIndex >= 0)
                {
                    int rowOffset = hoveredCatalogIndex - catalogScrollRow;
                    int rowY = rect.Y + padding + rowOffset * (rowHeight + gap);
                    int rowW = Math.Max(40, rect.Width - padding * 2);
                    if (rowY + rowHeight <= rect.Bottom - 1)
                    {
                        hoveredCatalogRect = new Rectangle(rect.X + padding, rowY, rowW, rowHeight);
                    }
                    else
                    {
                        hoveredCatalogIndex = -1;
                        hoveredCatalogRect = Rectangle.Empty;
                    }
                }
                else
                {
                    hoveredCatalogRect = Rectangle.Empty;
                }
            }
            else
            {
                hoveredCatalogIndex = -1;
                hoveredCatalogRect = Rectangle.Empty;
            }

            UpdateCatalogTooltip();

            if (mouseOverCanvas && hoveredCatalogIndex >= 0 && hoveredCatalogIndex < catalogRows.Count && PlayerInput.PrimaryMouseButtonClicked())
            {
                GetActiveSearchBox()?.Deselect();
                var row = catalogRows[hoveredCatalogIndex];
                if (row.Kind == CatalogRowKind.CategoryHeader)
                {
                    if (!row.ForceExpanded && !string.IsNullOrEmpty(row.GroupKey))
                    {
                        catalogCollapsed.Toggle(row.GroupKey);
                        RefreshCatalog(force: true);
                    }
                }
                else
                {
                    object? userData = row.Kind switch
                    {
                        CatalogRowKind.CraftRecipe when (uint)row.CraftCacheIndex < (uint)cachedCraftSpecs.Count => cachedCraftSpecs[row.CraftCacheIndex].Spec,
                        CatalogRowKind.DeconItem when row.DeconEntry != null => row.DeconEntry.Key,
                        CatalogRowKind.AutoRule => row.AutoRule,
                        _ => null
                    };
                    if (userData != null)
                    {
                        OnCatalogRowSelected(catalogCanvas, userData);
                    }
                }
            }
        }

        private void UpdateCatalogTooltip()
        {
            if (hoveredCatalogIndex < 0 || hoveredCatalogIndex >= catalogRows.Count)
            {
                if (hasCatalogTooltip || lastTooltipCatalogIndex != -1)
                {
                    lastTooltipCatalogIndex = -1;
                    lastTooltipCatalogRevision = catalogRevision;
                    currentCatalogTooltip = RichString.Rich(string.Empty);
                    hasCatalogTooltip = false;
                }
                return;
            }

            if (hoveredCatalogIndex == lastTooltipCatalogIndex && catalogRevision == lastTooltipCatalogRevision)
            {
                return;
            }
            lastTooltipCatalogIndex = hoveredCatalogIndex;
            lastTooltipCatalogRevision = catalogRevision;

            var row = catalogRows[hoveredCatalogIndex];
            LocalizedString tip = LocalizedString.EmptyString;
            if (row.Kind == CatalogRowKind.CraftRecipe && (uint)row.CraftCacheIndex < (uint)cachedCraftSpecs.Count)
            {
                var c = cachedCraftSpecs[row.CraftCacheIndex];
                tip = BuildCatalogRowTooltip(c.Prefab, c.Spec, c.IsUnlocked);
            }

            if (string.IsNullOrWhiteSpace(tip.Value))
            {
                currentCatalogTooltip = RichString.Rich(string.Empty);
                hasCatalogTooltip = false;
            }
            else
            {
                currentCatalogTooltip = RichString.Rich(tip.Value);
                hasCatalogTooltip = true;
            }
        }

        public void DrawHoveredTooltip(SpriteBatch spriteBatch)
        {
            if (!hasCatalogTooltip || monitorViewOpen || hoveredCatalogIndex < 0 || hoveredCatalogIndex >= catalogRows.Count || hoveredCatalogRect.IsEmpty)
            {
                return;
            }
            if (catalogCanvas == null || !catalogCanvas.Visible) { return; }

            bool openUpward = hoveredCatalogRect.Bottom > GameMain.GraphicsHeight * 0.68f;
            var anchor = openUpward ? Anchor.TopLeft : Anchor.BottomLeft;
            var pivot = openUpward ? Pivot.BottomLeft : Pivot.TopLeft;
            GUIComponent.DrawToolTip(spriteBatch, currentCatalogTooltip, hoveredCatalogRect, anchor, pivot);
        }

        private Identifier GetHoveredFavoriteIdentifier()
        {
            if (hoveredCatalogIndex < 0 || hoveredCatalogIndex >= catalogRows.Count)
            {
                return Identifier.Empty;
            }
            var row = catalogRows[hoveredCatalogIndex];
            return row.Kind switch
            {
                CatalogRowKind.CraftRecipe when (uint)row.CraftCacheIndex < (uint)cachedCraftSpecs.Count => cachedCraftSpecs[row.CraftCacheIndex].Spec.TargetIdentifier,
                CatalogRowKind.DeconItem when row.DeconEntry != null => row.DeconEntry.Key.Identifier,
                CatalogRowKind.AutoRule => row.AutoRule.TargetIdentifier,
                _ => Identifier.Empty
            };
        }

        private void DrawCatalogViewport(SpriteBatch spriteBatch, GUICustomComponent _)
        {
            if (catalogCanvas == null) { return; }
            var rect = catalogCanvas.Rect;
            if (rect.Width <= 10 || rect.Height <= 10) { return; }

            var font = GUIStyle.SmallFont;
            if (catalogRows.Count == 0)
            {
                string emptyText = mode == CraftingMode.AutoRules ? cachedEmptyRulesText : cachedEmptyNoItemsText;
                Vector2 sz = font.MeasureString(emptyText);
                Vector2 pos = new Vector2(rect.X + (rect.Width - sz.X) * 0.5f, rect.Y + (rect.Height - sz.Y) * 0.5f);
                font.DrawString(spriteBatch, emptyText, pos, GUIStyle.TextColorDim);
                return;
            }

            GetCatalogMetrics(rect, out int padding, out int rowHeight, out int gap, out int visibleRows);
            int pitch = rowHeight + gap;
            int rowW = Math.Max(40, rect.Width - padding * 2);
            int endIndex = Math.Min(catalogRows.Count, catalogScrollRow + visibleRows + 1);
            int dotSize = Math.Max(7, GUI.IntScale(8f));
            Sprite? chevronSprite = XeRuleIconHelper.GetUiIconSprite(XeUiIcon.ChevronDown);
            Sprite? starSprite = XeRuleIconHelper.GetStarIconSprite();
            Sprite? storageSprite = XeRuleIconHelper.GetUiIconSprite(XeUiIcon.RoleStorage);

            for (int i = catalogScrollRow; i < endIndex; i++)
            {
                int y = rect.Y + padding + (i - catalogScrollRow) * pitch;
                if (y + rowHeight > rect.Bottom - 1) { break; }

                var rowRect = new Rectangle(rect.X + padding, y, rowW, rowHeight);
                var row = catalogRows[i];
                bool isHovered = i == hoveredCatalogIndex;

                if (row.Kind == CatalogRowKind.CategoryHeader)
                {
                    DrawCatalogHeaderRow(spriteBatch, font, rowRect, row, isHovered, chevronSprite);
                    continue;
                }

                bool alternate = (i & 1) == 1;
                if (row.Kind == CatalogRowKind.CraftRecipe && (uint)row.CraftCacheIndex < (uint)cachedCraftSpecs.Count)
                {
                    var c = cachedCraftSpecs[row.CraftCacheIndex];
                    bool isSelected = selectedRecipeHash == c.Spec.RecipeHash;
                    DrawRowChrome(spriteBatch, rowRect, isSelected, isHovered, alternate);
                    DrawCatalogDataRow(
                        spriteBatch,
                        font,
                        rowRect,
                        c.Prefab,
                        c.DisplayLabel,
                        c.Tier == -2 ? GUIStyle.TextColorDim : GUIStyle.TextColorNormal,
                        row.IsFav,
                        c.StockCount > 0 ? c.StockCount.ToString() : string.Empty,
                        c.Tier != 2 ? c.BadgeText : string.Empty,
                        c.BadgeColor,
                        showStatusDot: true,
                        dotSize,
                        starSprite,
                        storageSprite);
                }
                else if (row.Kind == CatalogRowKind.DeconItem && row.DeconEntry != null)
                {
                    bool isSelected = selectedDeconstructKey == row.DeconEntry.Key;
                    DrawRowChrome(spriteBatch, rowRect, isSelected, isHovered, alternate);
                    DrawCatalogDataRow(
                        spriteBatch,
                        font,
                        rowRect,
                        row.Prefab,
                        row.Title,
                        GUIStyle.TextColorNormal,
                        row.IsFav,
                        string.Empty,
                        row.RightText,
                        row.RightColor,
                        showStatusDot: false,
                        dotSize,
                        starSprite,
                        storageSprite);
                }
                else if (row.Kind == CatalogRowKind.AutoRule)
                {
                    bool isSelected = selectedRuleId == row.AutoRule.RuleId;
                    DrawRowChrome(spriteBatch, rowRect, isSelected, isHovered, alternate);
                    DrawCatalogDataRow(
                        spriteBatch,
                        font,
                        rowRect,
                        row.Prefab,
                        row.Title,
                        GUIStyle.TextColorNormal,
                        row.IsFav,
                        string.Empty,
                        row.RightText,
                        row.RightColor,
                        showStatusDot: true,
                        dotSize,
                        starSprite,
                        storageSprite);
                }
            }
        }

        private static void DrawRowChrome(SpriteBatch spriteBatch, Rectangle rowRect, bool isSelected, bool isHovered, bool alternate)
        {
            Color bg = isSelected
                ? XeUiPalette.WithAlpha(XeUiPalette.TealBgDark, 238)
                : (isHovered
                    ? XeUiPalette.WithAlpha(XeUiPalette.NeutralBtn, 240)
                    : (alternate ? XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 210) : XeUiPalette.WithAlpha(XeUiPalette.ChartBg, 210)));
            GUI.DrawRectangle(spriteBatch, rowRect, bg, isFilled: true);

            if (isSelected || isHovered)
            {
                Color border = isSelected
                    ? XeUiPalette.WithAlpha(XeUiPalette.BorderTealStrong, 235)
                    : XeUiPalette.WithAlpha(XeUiPalette.TextSage, 210);
                GUI.DrawRectangle(spriteBatch, rowRect, border, isFilled: false, thickness: 1f);
            }
        }

        private static void DrawCatalogHeaderRow(
            SpriteBatch spriteBatch,
            GUIFont font,
            Rectangle rowRect,
            in CatalogRow row,
            bool isHovered,
            Sprite? chevronSprite)
        {
            Color bg = isHovered && !row.ForceExpanded
                ? XeUiPalette.WithAlpha(XeUiPalette.TealBgDark, 205)
                : XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 170);
            GUI.DrawRectangle(spriteBatch, rowRect, bg, isFilled: true);

            float padX = Math.Max(6f, rowRect.Height * 0.22f);
            float x = rowRect.X + padX;
            if (!row.ForceExpanded && XeRuleIconHelper.IsSpriteDrawable(chevronSprite))
            {
                float chevBox = Math.Max(12f, rowRect.Height * 0.50f);
                float scale = chevBox / Math.Max(chevronSprite!.size.X, chevronSprite.size.Y);
                float rot = row.IsCollapsed ? -MathHelper.PiOver2 : 0f;
                chevronSprite.Draw(spriteBatch, new Vector2(x + chevBox * 0.5f, rowRect.Center.Y), row.AccentColor, chevronSprite.Origin, rot, scale);
                x += chevBox + 6f;
            }

            Vector2 countSize = font.MeasureString(row.RightText);
            float countX = rowRect.Right - padX - countSize.X;
            float textY = rowRect.Y + (rowRect.Height - font.LineHeight) * 0.5f;
            font.DrawString(spriteBatch, row.RightText, new Vector2(countX, textY), row.AccentColor == GUIStyle.Red ? GUIStyle.Red : XeUiPalette.TextDim);

            float maxTitleW = Math.Max(40f, countX - x - 18f);
            string fittedTitle = ToolBox.LimitString(row.Title, font, (int)maxTitleW).Value;
            font.DrawString(spriteBatch, fittedTitle, new Vector2(x, textY), row.AccentColor);

            float lineStart = x + font.MeasureString(fittedTitle).X + 8f;
            float lineEnd = countX - 8f;
            if (lineEnd > lineStart + 6f)
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle((int)lineStart, rowRect.Center.Y, (int)(lineEnd - lineStart), 1), row.AccentColor * 0.45f, isFilled: true);
            }
        }

        private static void DrawCatalogDataRow(
            SpriteBatch spriteBatch,
            GUIFont font,
            Rectangle rowRect,
            ItemPrefab? prefab,
            string label,
            Color labelColor,
            bool isFav,
            string stockText,
            string rightText,
            Color rightColor,
            bool showStatusDot,
            int dotSize,
            Sprite? starSprite,
            Sprite? storageSprite)
        {
            float padX = Math.Max(6f, rowRect.Height * 0.18f);
            float gapX = 5f;
            float iconBox = Math.Max(18f, rowRect.Height - 6f);
            float x = rowRect.X + padX;
            float centerY = rowRect.Center.Y;

            Sprite? itemSprite = XeRuleIconHelper.IsSpriteDrawable(prefab?.InventoryIcon)
                ? prefab!.InventoryIcon
                : (XeRuleIconHelper.IsSpriteDrawable(prefab?.Sprite) ? prefab!.Sprite : null);
            if (XeRuleIconHelper.IsSpriteDrawable(itemSprite))
            {
                Color tint = ReferenceEquals(itemSprite, prefab!.InventoryIcon) ? prefab.InventoryIconColor : prefab.SpriteColor;
                float scale = Math.Min(iconBox / itemSprite!.size.X, iconBox / itemSprite.size.Y);
                itemSprite.Draw(spriteBatch, new Vector2(x + iconBox * 0.5f, centerY), tint, itemSprite.Origin, 0f, scale);
            }
            x += iconBox + gapX;

            if (isFav && XeRuleIconHelper.IsSpriteDrawable(starSprite))
            {
                float starBox = Math.Max(11f, rowRect.Height * 0.42f);
                float scale = starBox / Math.Max(starSprite!.size.X, starSprite.size.Y);
                starSprite.Draw(spriteBatch, new Vector2(x + starBox * 0.5f, centerY), XeRuleIconHelper.GoldActive, starSprite.Origin, 0f, scale);
                x += starBox + gapX;
            }

            float rightCursor = rowRect.Right - padX;
            float textY = rowRect.Y + (rowRect.Height - font.LineHeight) * 0.5f;
            if (showStatusDot)
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle((int)(rightCursor - dotSize), (int)(centerY - dotSize * 0.5f), dotSize, dotSize), rightColor, isFilled: true);
                rightCursor -= dotSize + gapX;
            }
            if (!string.IsNullOrEmpty(rightText))
            {
                Vector2 rSize = font.MeasureString(rightText);
                font.DrawString(spriteBatch, rightText, new Vector2(rightCursor - rSize.X, textY), rightColor);
                rightCursor -= rSize.X + gapX + 2f;
            }
            if (!string.IsNullOrEmpty(stockText))
            {
                Vector2 sSize = font.MeasureString(stockText);
                font.DrawString(spriteBatch, stockText, new Vector2(rightCursor - sSize.X, textY), XeUiPalette.TextMutedGray);
                rightCursor -= sSize.X + 3f;
                if (XeRuleIconHelper.IsSpriteDrawable(storageSprite))
                {
                    float stBox = Math.Max(10f, rowRect.Height * 0.38f);
                    float scale = stBox / Math.Max(storageSprite!.size.X, storageSprite.size.Y);
                    storageSprite.Draw(spriteBatch, new Vector2(rightCursor - stBox * 0.5f, centerY), XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 255), storageSprite.Origin, 0f, scale);
                    rightCursor -= stBox + gapX;
                }
            }

            float maxNameW = Math.Max(32f, rightCursor - x - gapX);
            string fittedName = ToolBox.LimitString(label, font, (int)maxNameW).Value;
            font.DrawString(spriteBatch, fittedName, new Vector2(x, textY), labelColor);
        }
    }
}
#endif
