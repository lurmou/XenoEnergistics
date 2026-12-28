#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.HudOverlay;
using XenoEnergistics.Net;
using XenoEnergistics.Rendering;

namespace XenoEnergistics.UI
{
    public sealed partial class XeDisplayEditorUiBuilder
    {
        private void RebuildStagedTray()
        {
            if (_stagedTrayFrame == null || _stagedTrayRow == null || _canvasHost == null) { return; }
            _stagedTrayRow.ClearChildren();

            var staged = new List<XeDisplayWidgetConfig>();
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                var w = _working.Widgets[i];
                if (w != null && w.Staged)
                {
                    staged.Add(w);
                }
            }

            bool hasStaged = staged.Count > 0;
            _stagedTrayFrame.Visible = hasStaged;
            _stagedTrayFrame.IgnoreLayoutGroups = !hasStaged;
            _canvasHost.RectTransform.RelativeSize = new Vector2(1f, hasStaged ? 0.805f : 0.905f);
            (_canvasHost.Parent as GUILayoutGroup)?.Recalculate();

            if (!hasStaged) { return; }

            new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), _stagedTrayRow.RectTransform),
                TextManager.GetWithVariable("xe.display.staged.lbl", "%1", staged.Count.ToString()).Fallback($"Staged ({staged.Count}):").Value,
                GUIStyle.Yellow,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            int maxChips = Math.Min(4, staged.Count);
            float chipW = 0.72f / Math.Max(1, maxChips);
            for (int i = 0; i < maxChips; i++)
            {
                XeDisplayWidgetConfig item = staged[i];
                string stagedId = item.Id;
                string lbl = $"+ {GetWidgetTypeDisplayName(item.Type)}";
                var chip = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(chipW, 1f), _stagedTrayRow.RectTransform), lbl, Alignment.Center, "GUIButtonSmall"), _w =>
                {
                    _w.TextColor = Color.LightCyan;
                    _w.OnClicked = (_, _) =>
                    {
                        if (XeDisplayLayoutHelper.TryFindFirstEmptyCell(_working, _gridCols, _gridRows, 1, 1, out int c, out int r))
                        {
                            CommitEdit(cfg =>
                            {
                                var target = FindWidgetById(cfg, stagedId);
                                if (target == null) { return; }
                                target.Col = c;
                                target.Row = r;
                                target.ColSpan = 1;
                                target.RowSpan = 1;
                                target.Staged = false;
                                _selectedWidgetId = target.Id;
                            });
                        }
                        else
                        {
                            SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
                        }
                        return true;
                    };
                });
                chip.TextBlock.AutoScaleHorizontal = true;
            }
            XeUiKit.FlushLayout(_stagedTrayFrame, commitVisible: true);
        }

        private void RebuildCanvas()
        {
            if (_canvasHost == null) { return; }
            if (!string.IsNullOrEmpty(_dragWidgetId) && FindWidgetById(_dragWidgetId) == null)
            {
                _dragWidgetId = string.Empty;
                _dragStarted = false;
                _dragResizing = false;
            }
        }

        private XeDisplayWidgetConfig? FindWidgetById(string id)
        {
            if (string.IsNullOrEmpty(id)) { return null; }
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                if (string.Equals(_working.Widgets[i].Id, id, StringComparison.Ordinal))
                {
                    return _working.Widgets[i];
                }
            }
            return null;
        }

        private Rectangle GetScreenBezelRect(Rectangle canvasRect)
        {
            const int matte = 14;
            float availW = Math.Max(40f, canvasRect.Width - matte * 2f);
            float availH = Math.Max(40f, canvasRect.Height - matte * 2f - 28f);
            float targetAspect = Math.Clamp((float)_tilesWide / Math.Max(1, _tilesHigh), 0.55f, 2.40f);

            float drawW = availW;
            float drawH = drawW / targetAspect;
            if (drawH > availH)
            {
                drawH = availH;
                drawW = drawH * targetAspect;
            }

            int bw = Math.Max(48, (int)MathF.Round(drawW));
            int bh = Math.Max(48, (int)MathF.Round(drawH));
            int bx = canvasRect.X + (canvasRect.Width - bw) / 2;
            int by = canvasRect.Y + Math.Max(8, (int)MathF.Round((canvasRect.Height - 28f - bh) * 0.5f));
            return new Rectangle(bx, by, bw, bh);
        }

        private void GetCanvasMetrics(Rectangle canvasRect, out Rectangle bezelRect, out float padX, out float topY, out float cellW, out float cellH)
        {
            bezelRect = GetScreenBezelRect(canvasRect);
            padX = Math.Clamp(MathF.Min(bezelRect.Width, bezelRect.Height) * 0.045f, 8f, 12f);
            float headerH = !string.IsNullOrWhiteSpace(_working.DisplayName) ? 22f : 0f;
            float bottomPad = padX;
            topY = padX + headerH;
            int cols = Math.Max(1, _gridCols);
            int rows = Math.Max(1, _gridRows);
            cellW = Math.Max(14f, (bezelRect.Width - padX * 2f) / cols);
            cellH = Math.Max(14f, (bezelRect.Height - topY - bottomPad) / rows);
        }

        private Rectangle GetWidgetCanvasRect(Rectangle bezelRect, float padX, float topY, float cellW, float cellH, XeDisplayWidgetConfig w)
        {
            int cSpan = Math.Clamp(w.ColSpan, 1, Math.Max(1, _gridCols - w.Col));
            int rSpan = Math.Clamp(w.RowSpan, 1, Math.Max(1, _gridRows - w.Row));
            float x = bezelRect.X + padX + w.Col * cellW + 3f;
            float y = bezelRect.Y + topY + w.Row * cellH + 3f;
            float width = Math.Max(12f, cSpan * cellW - 6f);
            float height = Math.Max(12f, rSpan * cellH - 6f);
            return new Rectangle((int)x, (int)y, (int)width, (int)height);
        }

        private static Rectangle GetWidgetResizeGripRect(Rectangle box) => new(box.Right - 14, box.Bottom - 14, 16, 16);

        private void UpdateCanvas(float deltaTime, GUICustomComponent component)
        {
            if (_templatesOverlay != null && _templatesOverlay.Visible) { return; }
            var rect = component.Rect;
            if (rect.Width <= 20 || rect.Height <= 20) { return; }

            GetCanvasMetrics(rect, out Rectangle bezelRect, out float padX, out float topY, out float cellW, out float cellH);
            int cols = Math.Max(1, _gridCols);
            int rows = Math.Max(1, _gridRows);
            Vector2 mouse = PlayerInput.MousePosition;
            bool insideCanvas = mouse.X >= bezelRect.X + padX && mouse.X <= bezelRect.Right - padX &&
                mouse.Y >= bezelRect.Y + topY && mouse.Y <= bezelRect.Bottom - padX;

            int pointerCol = Math.Clamp((int)MathF.Floor((mouse.X - (bezelRect.X + padX)) / cellW), 0, cols - 1);
            int pointerRow = Math.Clamp((int)MathF.Floor((mouse.Y - (bezelRect.Y + topY)) / cellH), 0, rows - 1);

            if (string.IsNullOrEmpty(_dragWidgetId))
            {
                if (insideCanvas && PlayerInput.PrimaryMouseButtonDown())
                {
                    XeDisplayWidgetConfig? hit = null;
                    for (int i = _working.Widgets.Count - 1; i >= 0; i--)
                    {
                        var cand = _working.Widgets[i];
                        if (cand == null || cand.Staged || cand.Col >= cols || cand.Row >= rows) { continue; }
                        if (GetWidgetCanvasRect(bezelRect, padX, topY, cellW, cellH, cand).Contains(mouse))
                        {
                            hit = cand;
                            break;
                        }
                    }

                    if (hit != null)
                    {
                        _pressedEmptyCol = -1;
                        _pressedEmptyRow = -1;
                        Rectangle hitRect = GetWidgetCanvasRect(bezelRect, padX, topY, cellW, cellH, hit);

                        bool selectionChanged = !string.Equals(_selectedWidgetId, hit.Id, StringComparison.Ordinal);
                        _selectedWidgetId = hit.Id;

                        _dragWidgetId = hit.Id;
                        _dragStarted = false;
                        _dragResizing = !_previewOnly && GetWidgetResizeGripRect(hitRect).Contains(mouse);
                        _dragStartMouse = mouse;
                        _dragHoverCol = hit.Col;
                        _dragHoverRow = hit.Row;
                        _dragPreviewSpanW = hit.ColSpan;
                        _dragPreviewSpanH = hit.RowSpan;

                        if (selectionChanged)
                        {
                            RebuildInspector();
                        }
                    }
                    else
                    {
                        _pressedEmptyCol = pointerCol;
                        _pressedEmptyRow = pointerRow;
                    }
                }
                else if (PlayerInput.PrimaryMouseButtonReleased())
                {
                    if (_pressedEmptyCol >= 0 && _pressedEmptyRow >= 0)
                    {
                        int c = _pressedEmptyCol;
                        int r = _pressedEmptyRow;
                        _pressedEmptyCol = -1;
                        _pressedEmptyRow = -1;
                        if (!_previewOnly && insideCanvas && pointerCol == c && pointerRow == r &&
                            XeDisplayLayoutHelper.FindWidgetAtCell(_working, c, r) == null)
                        {
                            OnEmptyCellClicked(c, r);
                        }
                    }
                }
                return;
            }

            var dragged = FindWidgetById(_dragWidgetId);
            if (dragged == null || dragged.Staged)
            {
                _dragWidgetId = string.Empty;
                _dragStarted = false;
                _dragResizing = false;
                return;
            }

            if (!_dragStarted && Vector2.Distance(mouse, _dragStartMouse) >= 6f)
            {
                _dragStarted = true;
            }

            if (_dragStarted)
            {
                if (_dragResizing)
                {
                    int rightCol = Math.Clamp((int)MathF.Floor((mouse.X - (bezelRect.X + padX)) / cellW) + 1, dragged.Col + 1, cols);
                    int bottomRow = Math.Clamp((int)MathF.Floor((mouse.Y - (bezelRect.Y + topY)) / cellH) + 1, dragged.Row + 1, rows);
                    _dragPreviewSpanW = Math.Max(1, rightCol - dragged.Col);
                    _dragPreviewSpanH = Math.Max(1, bottomRow - dragged.Row);
                }
                else if (insideCanvas)
                {
                    _dragHoverCol = pointerCol;
                    _dragHoverRow = pointerRow;
                }
            }

            if (PlayerInput.PrimaryMouseButtonReleased() || !PlayerInput.PrimaryMouseButtonHeld())
            {
                if (_dragStarted)
                {
                    if (_dragResizing)
                    {
                        if (_dragPreviewSpanW != dragged.ColSpan || _dragPreviewSpanH != dragged.RowSpan)
                        {
                            if (XeDisplayLayoutHelper.CanPlace(_working, cols, rows, dragged.Id, dragged.Col, dragged.Row, _dragPreviewSpanW, _dragPreviewSpanH))
                            {
                                CommitEdit(_ => { dragged.ColSpan = _dragPreviewSpanW; dragged.RowSpan = _dragPreviewSpanH; });
                            }
                            else
                            {
                                SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
                            }
                        }
                    }
                    else if (insideCanvas && (_dragHoverCol != dragged.Col || _dragHoverRow != dragged.Row))
                    {
                        TryDropOrSwapWidget(dragged, _dragHoverCol, _dragHoverRow, cols, rows);
                    }
                }

                _dragWidgetId = string.Empty;
                _dragStarted = false;
                _dragResizing = false;
            }
        }

        private void TryDropOrSwapWidget(XeDisplayWidgetConfig dragged, int targetCol, int targetRow, int cols, int rows)
        {
            if (XeDisplayLayoutHelper.CanPlace(_working, cols, rows, dragged.Id, targetCol, targetRow, dragged.ColSpan, dragged.RowSpan))
            {
                CommitEdit(_ =>
                {
                    dragged.Col = targetCol;
                    dragged.Row = targetRow;
                });
                return;
            }

            var other = XeDisplayLayoutHelper.FindWidgetAtCell(_working, targetCol, targetRow);
            if (other != null && !string.Equals(other.Id, dragged.Id, StringComparison.Ordinal))
            {
                int oldCol = dragged.Col;
                int oldRow = dragged.Row;
                if (CanSwapWidgets(dragged, other, oldCol, oldRow, other.Col, other.Row, cols, rows))
                {
                    CommitEdit(_ =>
                    {
                        int oc = other.Col;
                        int or = other.Row;
                        dragged.Col = oc;
                        dragged.Row = or;
                        other.Col = oldCol;
                        other.Row = oldRow;
                    });
                    return;
                }
            }

            SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
        }

        private bool CanSwapWidgets(XeDisplayWidgetConfig a, XeDisplayWidgetConfig b, int aOldC, int aOldR, int bOldC, int bOldR, int cols, int rows)
        {
            if (bOldC + a.ColSpan > cols || bOldR + a.RowSpan > rows ||
                aOldC + b.ColSpan > cols || aOldR + b.RowSpan > rows)
            {
                return false;
            }

            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                var w = _working.Widgets[i];
                if (w == null || w.Staged || w.Id == a.Id || w.Id == b.Id) { continue; }
                if (RectsOverlap(bOldC, bOldR, a.ColSpan, a.RowSpan, w.Col, w.Row, w.ColSpan, w.RowSpan) ||
                    RectsOverlap(aOldC, aOldR, b.ColSpan, b.RowSpan, w.Col, w.Row, w.ColSpan, w.RowSpan))
                {
                    return false;
                }
            }

            return !RectsOverlap(bOldC, bOldR, a.ColSpan, a.RowSpan, aOldC, aOldR, b.ColSpan, b.RowSpan);
        }

        private static bool RectsOverlap(int x1, int y1, int w1, int h1, int x2, int y2, int w2, int h2)
            => x1 < x2 + w2 && x1 + w1 > x2 && y1 < y2 + h2 && y1 + h1 > y2;

        private void DrawCanvas(SpriteBatch sb, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 20 || rect.Height <= 20) { return; }

            GetCanvasMetrics(rect, out Rectangle bezelRect, out float padX, out float topY, out float cellW, out float cellH);
            int cols = Math.Max(1, _gridCols);
            int rows = Math.Max(1, _gridRows);
            Vector2 mouse = PlayerInput.MousePosition;

            XeDisplayWorldRenderer.GetThemeColors(_working.Theme, out _, out _, out Color borderClr, out Color accentClr);

            var snap = ResolveSnapshot();
            bool online = snap?.GridOnline ?? true;

            // Subtle dark engineering workbench backdrop behind the aspect-locked 9-slice monitor bezel
            GUI.DrawRectangle(sb, rect, XeUiPalette.WithAlpha(XeUiPalette.PanelScreen, 245), isFilled: true);
            Color gridLineClr = XeUiPalette.WithAlpha(XeUiPalette.PanelElevated, 46);
            const int bgStep = 24;
            for (int gx = rect.X + bgStep; gx < rect.Right; gx += bgStep)
            {
                GUI.DrawLine(sb, new Vector2(gx, rect.Y), new Vector2(gx, rect.Bottom), gridLineClr);
            }
            for (int gy = rect.Y + bgStep; gy < rect.Bottom; gy += bgStep)
            {
                GUI.DrawLine(sb, new Vector2(rect.X, gy), new Vector2(rect.Right, gy), gridLineClr);
            }

            string title = (_working.DisplayName ?? string.Empty).Trim();
            string bezelSize = $"{_tilesWide}x{_tilesHigh}";

            XeDisplayWorldRenderer.DrawMonitorShell(
                sb,
                new Vector2(bezelRect.X, bezelRect.Y),
                new Vector2(bezelRect.Width, bezelRect.Height),
                title,
                bezelSize,
                online,
                _working.Theme,
                bgDepth: 0.08f,
                fgDepth: 0.05f,
                out _,
                out _,
                isEditor: true,
                tilesWide: _tilesWide,
                tilesHigh: _tilesHigh,
                showTileSeams: !_previewOnly);

            // Empty grid cell slots (hidden in 1:1 preview mode)
            if (!_previewOnly)
            {
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        var cellBox = new Rectangle(
                            (int)(bezelRect.X + padX + c * cellW + 3f),
                            (int)(bezelRect.Y + topY + r * cellH + 3f),
                            Math.Max(8, (int)(cellW - 6f)),
                            Math.Max(8, (int)(cellH - 6f)));

                        bool occupied = XeDisplayLayoutHelper.FindWidgetAtCell(_working, c, r) != null;
                        if (occupied) { continue; }

                        bool hoverEmpty = cellBox.Contains(mouse);
                        Color emptyBg = hoverEmpty ? XeUiPalette.WithAlpha(XeUiPalette.PanelElevated, 155) : XeUiPalette.WithAlpha(XeUiPalette.ChartBg, 175);
                        Color emptyBorder = hoverEmpty ? XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 200) : borderClr * 0.35f;
                        XeDisplayChrome.DrawCellPanel(sb, new Vector2(cellBox.X, cellBox.Y), new Vector2(cellBox.Width, cellBox.Height), emptyBg, emptyBorder, 0.055f);

                        string addCue = $"+ {GetWidgetPaletteShortName(_activeToolType)}";
                        Vector2 gSz = GUIStyle.SmallFont.MeasureString(addCue);
                        string drawCue = gSz.X <= cellBox.Width - 8 ? addCue : "+";
                        Vector2 dSz = GUIStyle.SmallFont.MeasureString(drawCue);
                        GUIStyle.SmallFont.DrawString(sb, drawCue, new Vector2(cellBox.Center.X - dSz.X * 0.5f, cellBox.Center.Y - dSz.Y * 0.5f), hoverEmpty ? XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 235) : GUIStyle.TextColorDim);
                    }
                }
            }

            // Placed live WYSIWYG widgets
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                var w = _working.Widgets[i];
                if (w == null || w.Staged || w.Col >= cols || w.Row >= rows) { continue; }

                Rectangle box = GetWidgetCanvasRect(bezelRect, padX, topY, cellW, cellH, w);
                bool isSel = string.Equals(w.Id, _selectedWidgetId, StringComparison.Ordinal);
                bool isHover = box.Contains(mouse);

                XeDisplayWorldRenderer.DrawWidgetPreview(
                    sb,
                    PanelId,
                    w,
                    new Vector2(box.X, box.Y),
                    new Vector2(box.Width, box.Height),
                    snap,
                    online,
                    _working.Theme,
                    depth: 0.05f);

                if (_previewOnly) { continue; }

                if (isSel || isHover)
                {
                    if (isSel)
                    {
                        XeDisplayChrome.DrawRectBorder(sb, new Vector2(box.X, box.Y), new Vector2(box.Width, box.Height), XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 235), 2f, 0.044f);
                    }
                    else
                    {
                        XeDisplayChrome.DrawRectBorder(sb, new Vector2(box.X, box.Y), new Vector2(box.Width, box.Height), borderClr * 0.90f, 1f, 0.044f);
                    }
                }

                if (isSel)
                {
                    bool gripHot = GetWidgetResizeGripRect(box).Contains(mouse);
                    Color gripClr = gripHot ? Color.Cyan : XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 220);
                    GUI.DrawLine(sb, new Vector2(box.Right - 9, box.Bottom - 2), new Vector2(box.Right - 2, box.Bottom - 9), gripClr, width: 1.8f);
                    GUI.DrawLine(sb, new Vector2(box.Right - 5, box.Bottom - 2), new Vector2(box.Right - 2, box.Bottom - 5), gripClr, width: 1.8f);
                }
            }

            // Bottom Signal Bus Status Strip (S1 / S2)
            var sigBarRect = new Rectangle(rect.X + 10, rect.Bottom - 26, Math.Max(40, rect.Width - 20), 20);
            XeDisplayChrome.DrawCellPanel(sb, new Vector2(sigBarRect.X, sigBarRect.Y), new Vector2(sigBarRect.Width, sigBarRect.Height), XeUiPalette.WithAlpha(XeUiPalette.ChartBg, 225), borderClr * 0.55f, 0.06f);
            string s1Desc = DescribeSignalBinding(1);
            string s2Desc = DescribeSignalBinding(2);
            bool s1Active = !string.Equals(s1Desc, "-", StringComparison.Ordinal);
            bool s2Active = !string.Equals(s2Desc, "-", StringComparison.Ordinal);
            XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(sigBarRect.X + 11f, sigBarRect.Center.Y), 3.0f, s1Active ? XeUiPalette.StatusAmber : GUIStyle.TextColorDim, 0.04f);
            GUIStyle.SmallFont.DrawString(sb, $"S1: {s1Desc}", new Vector2(sigBarRect.X + 20f, sigBarRect.Center.Y - GUIStyle.SmallFont.LineHeight * 0.5f), s1Active ? XeUiPalette.StatusAmber * 0.94f : GUIStyle.TextColorDim);
            float midX = sigBarRect.X + sigBarRect.Width * 0.52f;
            XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(midX, sigBarRect.Center.Y), 3.0f, s2Active ? accentClr : GUIStyle.TextColorDim, 0.04f);
            GUIStyle.SmallFont.DrawString(sb, $"S2: {s2Desc}", new Vector2(midX + 9f, sigBarRect.Center.Y - GUIStyle.SmallFont.LineHeight * 0.5f), s2Active ? accentClr * 0.94f : GUIStyle.TextColorDim);

            // Drag / resize preview overlay (cyan valid vs red collision)
            if (_dragStarted && !string.IsNullOrEmpty(_dragWidgetId) && FindWidgetById(_dragWidgetId) is { } dragged)
            {
                int pCol = _dragResizing ? dragged.Col : _dragHoverCol;
                int pRow = _dragResizing ? dragged.Row : _dragHoverRow;
                int pW = _dragResizing ? _dragPreviewSpanW : dragged.ColSpan;
                int pH = _dragResizing ? _dragPreviewSpanH : dragged.RowSpan;

                bool valid = XeDisplayLayoutHelper.CanPlace(_working, cols, rows, dragged.Id, pCol, pRow, pW, pH);
                if (!valid && !_dragResizing)
                {
                    var other = XeDisplayLayoutHelper.FindWidgetAtCell(_working, pCol, pRow);
                    if (other != null && other.Id != dragged.Id)
                    {
                        valid = CanSwapWidgets(dragged, other, dragged.Col, dragged.Row, other.Col, other.Row, cols, rows);
                    }
                }

                int visW = Math.Max(1, Math.Min(pW, cols - pCol));
                int visH = Math.Max(1, Math.Min(pH, rows - pRow));
                var previewRect = new Rectangle(
                    (int)(bezelRect.X + padX + pCol * cellW + 2f),
                    (int)(bezelRect.Y + topY + pRow * cellH + 2f),
                    Math.Max(10, (int)(visW * cellW - 4f)),
                    Math.Max(10, (int)(visH * cellH - 4f)));

                Color pClr = valid ? Color.Cyan : GUIStyle.Red;
                GUI.DrawRectangle(sb, previewRect, pClr * 0.28f, isFilled: true);
                GUI.DrawRectangle(sb, previewRect, pClr, isFilled: false, thickness: 2.5f);
            }
        }

        private static string GetWidgetPaletteShortName(XeDisplayWidgetType type)
        {
            var d = XeDisplayWidgetRegistry.Get(type);
            return TextManager.Get(d.ShortLabelKey).Fallback(d.FallbackShortLabel).Value;
        }

        private static string GetWidgetTypeDisplayName(XeDisplayWidgetType type)
        {
            var d = XeDisplayWidgetRegistry.Get(type);
            return TextManager.Get(d.LabelKey).Fallback(d.FallbackLabel).Value;
        }

        private void OnEmptyCellClicked(int col, int row)
        {
            AddWidgetAtCell(_activeToolType, col, row);
        }

        private static XeDisplayWidgetConfig? FindWidgetById(XeDisplayConfig cfg, string widgetId)
        {
            if (cfg?.Widgets == null || string.IsNullOrEmpty(widgetId)) { return null; }
            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                if (string.Equals(cfg.Widgets[i].Id, widgetId, StringComparison.Ordinal))
                {
                    return cfg.Widgets[i];
                }
            }
            return null;
        }

        private XeDisplayTelemetrySnapshot? _cachedSpSnapshot;
        private double _cachedSpSnapshotUntil;

        private XeDisplayTelemetrySnapshot? ResolveSnapshot()
        {
            if (!Authority.IsClientOnly && XeServices.Network != null && Entity.FindEntityByID(PanelId) is Item panelItem)
            {
                double now = Timing.TotalTime;
                if (_cachedSpSnapshot != null && now < _cachedSpSnapshotUntil)
                {
                    return _cachedSpSnapshot;
                }
                _cachedSpSnapshot = XeDisplayTelemetryService.BuildSnapshotForMasterPanel(panelItem);
                _cachedSpSnapshotUntil = now + 0.5;
                return _cachedSpSnapshot;
            }
            return XeDisplayTelemetryService.GetCachedTelemetry(PanelId);
        }

        private XeDisplayWidgetConfig? FindSelectedWidget()
        {
            if (string.IsNullOrEmpty(_selectedWidgetId)) { return null; }
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                if (string.Equals(_working.Widgets[i].Id, _selectedWidgetId, StringComparison.Ordinal))
                {
                    return _working.Widgets[i];
                }
            }
            return null;
        }


        private static Barotrauma.Items.Components.XeControllerComponent? FindSubmarinePowerHub(int submarineId)
        {
            if (submarineId == 0) { return null; }
            var hubs = XenoEnergistics.Network.XeNodeRegistry.GetControllers();
            for (int i = 0; i < hubs.Count; i++)
            {
                var h = hubs[i];
                if (h != null && !h.Removed && h.ParentInventory == null && h.Submarine?.ID == submarineId)
                {
                    var comp = h.GetComponent<Barotrauma.Items.Components.XeControllerComponent>();
                    if (comp != null) { return comp; }
                }
            }
            return null;
        }

        private string DescribeSignalBinding(int channel)
        {
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                var w = _working.Widgets[i];
                if (w == null || w.Staged) { continue; }
                bool isStock = (w.Type == XeDisplayWidgetType.ItemStock || (w.Type == XeDisplayWidgetType.ProgressBar && w.ProgressMode == XeProgressMode.ItemTarget))
                               && w.SignalOutputChannel == channel && !string.IsNullOrWhiteSpace(w.TargetItemId);
                if (isStock)
                {
                    string name = w.TargetItemId;
                    if (ItemPrefab.Prefabs != null && ItemPrefab.Prefabs.TryGet(new Identifier(w.TargetItemId.Trim()), out var p) && !string.IsNullOrWhiteSpace(p.Name?.Value))
                    {
                        name = p.Name.Value;
                    }
                    int th = w.Type == XeDisplayWidgetType.ProgressBar ? w.TargetCount : w.Threshold;
                    string op = w.SignalOutputMode switch
                    {
                        XeEmitterOutputMode.BelowThreshold => $"<{th}",
                        XeEmitterOutputMode.AboveOrEqual => $">={th}",
                        _ => "#"
                    };
                    return $"{name} ({op})";
                }
            }
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                var w = _working.Widgets[i];
                if (w != null && !w.Staged && w.Type == XeDisplayWidgetType.RemoteSwitch && (w.SwitchChannel == 2 ? 2 : 1) == channel)
                {
                    return string.IsNullOrWhiteSpace(w.Text) ? (w.SwitchState ? "ON" : "OFF") : $"{w.Text} ({(w.SwitchState ? "ON" : "OFF")})";
                }
            }
            return "-";
        }
    }
}
#endif
