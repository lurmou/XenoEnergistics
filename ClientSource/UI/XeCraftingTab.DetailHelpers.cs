#if CLIENT
using System;
using System.Collections.Generic;
using System.Text;
using Barotrauma;
using XenoEnergistics.Automation;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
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
                Color = XeUiPalette.WithAlpha(XeUiPalette.PanelOverlay, 120),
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
                XeUiPalette.WithAlpha(XeUiPalette.PanelCard, 145));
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
                    tile = XeUiKit.Init(XeUiKit.CreateButton(tileRect, string.Empty, Alignment.Center, "ListBoxElement"), _w =>
                    {
                        _w.Color = XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 128);
                        _w.HoverColor = XeUiPalette.WithAlpha(XeUiPalette.PrimaryBtnSelected, 195);
                        _w.PressedColor = XeUiPalette.WithAlpha(XeUiPalette.BorderTeal, 225);
                        _w.OnClicked = (_, _) =>
                        {
                            JumpToCraftRecipe(capturedId);
                            return true;
                        };
                    });
                }
                else
                {
                    var staticColor = XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 108);
                    tile = new GUIFrame(tileRect, "ListBoxElement")
                    {
                        Color = staticColor,
                        HoverColor = staticColor,
                        SelectedColor = staticColor,
                        CanBeFocused = true,
                        UserData = null
                    };
                }
                XeUiKit.SetClippedRowToolTip(tile, detailListBox, tipText);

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
    }
}
#endif
