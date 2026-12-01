#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Net;
using XenoEnergistics.Rendering;
using XenoEnergistics.UI.Chrome;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// GTO-inspired visual grid layout editor for XeDisplayPanelComponent:
    /// proportional interactive cell canvas, staging tray, undo/redo, clone-from-existing screen,
    /// inline item searcher + ghost-drop marker, and live submarine fault locator.
    /// </summary>
    public sealed class XeDisplayEditorUiBuilder
    {
        public ushort PanelId { get; }

        private readonly XeDisplayUndoStack _undoStack = new(20);
        private XeDisplayConfig _working = new();
        private string _selectedWidgetId = string.Empty;
        private bool _moveMode;
        private int _lastSeenVersion = -1;
        private int _gridCols = 2;
        private int _gridRows = 1;
        private int _tilesWide = 1;
        private int _tilesHigh = 1;

        private string _dragWidgetId = string.Empty;
        private bool _dragStarted;
        private bool _dragResizing;
        private Vector2 _dragStartMouse;
        private int _dragHoverCol;
        private int _dragHoverRow;
        private int _dragPreviewSpanW;
        private int _dragPreviewSpanH;
        private bool _dragOverStaging;
        private int _pressedEmptyCol = -1;
        private int _pressedEmptyRow = -1;
        private GUICustomComponent? _canvasView;

        private GUIFrame? _rootFrame;
        private GUITextBox? _titleBox;
        private GUITextBlock? _sizeBadge;
        private GUIButton? _themeBtn;
        private GUIButton? _standaloneBtn;
        private GUIButton? _groupBtn;
        private GUIButton? _undoBtn;
        private GUIButton? _redoBtn;
        private GUIFrame? _canvasHost;
        private GUILayoutGroup? _stagingTray;
        private GUILayoutGroup? _inspectorHost;
        private GUITextBlock? _feedbackLabel;
        private GUIFrame? _cloneOverlay;
        private GUIListBox? _cloneList;
        private XeItemPickerHelper? _activePicker;
        private double _feedbackUntil;
        private bool _isEditingTitle;
        private bool _subscribedDirectory;

        public XeDisplayEditorUiBuilder(ushort panelId)
        {
            PanelId = panelId;
        }

        public void Build(GUIFrame rootFrame)
        {
            _rootFrame = rootFrame;
            XeUiChromeHelper.ClearContentPreservingDragHandle(rootFrame);
            _activePicker = null;

            LoadInitialConfig();
            ResolveClusterDimensions();

            if (!_subscribedDirectory)
            {
                XeCommandBus.OnDisplayDirectoryReady += OnDirectoryReady;
                _subscribedDirectory = true;
            }

            var outer = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.915f), rootFrame.RectTransform, Anchor.BottomCenter) { RelativeOffset = new Vector2(0f, 0.025f) }, isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            // 1. Top Toolbar
            var topBar = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };

            _titleBox = new GUITextBox(new RectTransform(new Vector2(0.18f, 1f), topBar.RectTransform), _working.DisplayName ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            _titleBox.OnTextChanged += (_, text) =>
            {
                _isEditingTitle = true;
                _working.DisplayName = text ?? string.Empty;
                return true;
            };
            _titleBox.OnEnterPressed += (_, text) =>
            {
                _isEditingTitle = false;
                CommitEdit(c => c.DisplayName = (text ?? string.Empty).Trim());
                return true;
            };

            _sizeBadge = new GUITextBlock(new RectTransform(new Vector2(0.10f, 1f), topBar.RectTransform), string.Empty, Color.Cyan, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            _themeBtn = MakeToolbarBtn(topBar, 0.10f, string.Empty, () =>
            {
                CommitEdit(c => c.Theme = (XeDisplayTheme)(((int)c.Theme + 1) % 3));
            });
            _standaloneBtn = MakeToolbarBtn(topBar, 0.11f, string.Empty, () =>
            {
                CommitEdit(c => c.Standalone = !c.Standalone);
            });
            _groupBtn = MakeToolbarBtn(topBar, 0.09f, string.Empty, () =>
            {
                CommitEdit(c => c.MergeGroup = (c.MergeGroup + 1) % 4);
            });
            _undoBtn = MakeToolbarBtn(topBar, 0.07f, TextManager.Get("xe.display.undo").Fallback("Undo").Value, PerformUndo);
            _redoBtn = MakeToolbarBtn(topBar, 0.07f, TextManager.Get("xe.display.redo").Fallback("Redo").Value, PerformRedo);
            MakeToolbarBtn(topBar, 0.10f, TextManager.Get("xe.display.clearinvalid").Fallback("Clear Invalid").Value, ClearInvalidWidgets);
            MakeToolbarBtn(topBar, 0.13f, TextManager.Get("xe.display.clone.btn").Fallback("Copy Screen").Value, OpenClonePicker);

            // 2. Main Split Body (Left Canvas+Staging | Right Inspector)
            var body = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.85f), outer.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            var leftCol = new GUILayoutGroup(new RectTransform(new Vector2(0.55f, 1f), body.RectTransform), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            _canvasHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.80f), leftCol.RectTransform), style: "InnerFrame")
            {
                Color = new Color(10, 18, 26, 235),
                OutlineColor = Color.Cyan * 0.6f
            };
            _canvasView = new GUICustomComponent(new RectTransform(Vector2.One, _canvasHost.RectTransform), DrawCanvas, UpdateCanvas)
            {
                CanBeFocused = true
            };

            var stagingFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.18f), leftCol.RectTransform), style: "InnerFrame")
            {
                Color = new Color(14, 22, 30, 220),
                OutlineColor = GUIStyle.TextColorDim * 0.5f
            };
            var stagingOuter = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), stagingFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.04f
            };
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.28f), stagingOuter.RectTransform), TextManager.Get("xe.display.canvas.hint").Fallback("Drag widget to move/swap · Drag bottom-right corner to resize · Drop below to stage"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            _stagingTray = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.68f), stagingOuter.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.015f
            };

            var rightFrame = new GUIFrame(new RectTransform(new Vector2(0.44f, 1f), body.RectTransform), style: "InnerFrame")
            {
                Color = new Color(14, 22, 30, 230),
                OutlineColor = Color.Cyan * 0.4f
            };
            _inspectorHost = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.94f), rightFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            // 3. Feedback footer
            _feedbackLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), outer.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Inline Clone-From-Existing Overlay
            _cloneOverlay = new GUIFrame(new RectTransform(new Vector2(0.62f, 0.68f), rootFrame.RectTransform, Anchor.Center), style: "GUIFrame")
            {
                Visible = false,
                CanBeFocused = true
            };
            var cloneLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.90f), _cloneOverlay.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            var cloneHdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.12f), cloneLayout.RectTransform), isHorizontal: true, Anchor.CenterLeft);
            new GUITextBlock(new RectTransform(new Vector2(0.84f, 1f), cloneHdr.RectTransform), TextManager.Get("xe.display.clone.title").Fallback("Select Existing Screen to Copy"), Color.Cyan, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            new XeChipButton(new RectTransform(new Vector2(0.14f, 1f), cloneHdr.RectTransform), string.Empty, XeIconId.Cross, () =>
            {
                if (_cloneOverlay != null) { _cloneOverlay.Visible = false; }
                return true;
            })
            {
                IconOnly = true,
                HoverTone = XeBadgeTone.Error
            };

            _cloneList = new GUIListBox(new RectTransform(new Vector2(1f, 0.85f), cloneLayout.RectTransform), isHorizontal: false)
            {
                ScrollBarVisible = true,
                OnSelected = (_, userData) =>
                {
                    if (userData is XeDisplayDirectoryEntry entry)
                    {
                        ApplyClonedDirectoryEntry(entry);
                        if (_cloneOverlay != null) _cloneOverlay.Visible = false;
                    }
                    return true;
                }
            };

            RebuildAllViews();
        }

        public void Cleanup()
        {
            if (_subscribedDirectory)
            {
                XeCommandBus.OnDisplayDirectoryReady -= OnDirectoryReady;
                _subscribedDirectory = false;
            }
            _activePicker = null;
        }

        public void SyncFromState()
        {
            if (_feedbackLabel != null && _feedbackUntil > 0 && Timing.TotalTime >= _feedbackUntil)
            {
                _feedbackLabel.Text = string.Empty;
                _feedbackUntil = 0;
            }

            // Ctrl+Z / Ctrl+Y shortcuts when not typing into a textbox
            if (GUI.KeyboardDispatcher.Subscriber == null &&
                (PlayerInput.KeyDown(Keys.LeftControl) || PlayerInput.KeyDown(Keys.RightControl)))
            {
                if (PlayerInput.KeyHit(Keys.Z)) { PerformUndo(); }
                else if (PlayerInput.KeyHit(Keys.Y)) { PerformRedo(); }
            }

            int prevCols = _gridCols;
            int prevRows = _gridRows;
            ResolveClusterDimensions();
            if (prevCols != _gridCols || prevRows != _gridRows)
            {
                RebuildCanvas();
                RefreshToolbarLabels();
            }

            if (Authority.IsClientOnly)
            {
                int curVer = ClientMessenger.GetDisplayConfigVersion(PanelId);
                if (curVer != _lastSeenVersion)
                {
                    _lastSeenVersion = curVer;
                    LoadInitialConfig();
                    RebuildAllViews();
                }
            }

            _activePicker?.UpdateTick();
        }

        public void SetFeedback(XeCommandResult result)
        {
            if (_feedbackLabel == null) { return; }
            _feedbackLabel.Text = TerminalViewModel.FormatFeedback(result);
            _feedbackLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
            _feedbackUntil = Timing.TotalTime + 3.5;
        }

        private void LoadInitialConfig()
        {
            if (Entity.FindEntityByID(PanelId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeDisplayPanelComponent>() is { } comp)
            {
                _working = comp.GetConfigSnapshot();
            }
        }

        private void ResolveClusterDimensions()
        {
            var cluster = XeDisplayClusterManager.GetClusterForPanel(PanelId);
            if (cluster != null)
            {
                _tilesWide = cluster.TilesWide;
                _tilesHigh = cluster.TilesHigh;
                _gridCols = cluster.LogicalCols;
                _gridRows = cluster.LogicalRows;
            }
            else
            {
                _tilesWide = 1;
                _tilesHigh = 1;
                _gridCols = 2;
                _gridRows = 1;
            }
        }

        private void CommitEdit(Action<XeDisplayConfig> mutator, bool clampAndSave = true)
        {
            _undoStack.PushSnapshot(_working);
            mutator(_working);
            if (clampAndSave)
            {
                XeDisplayLayoutHelper.ClampLayoutToGrid(_working, _gridCols, _gridRows);
                XeCommandBus.RequestUpdateDisplayConfig(PanelId, _working.Clone(), Character.Controlled);
            }
            RebuildAllViews();
        }

        private void PerformUndo()
        {
            var prev = _undoStack.Undo(_working);
            if (prev == null) { return; }
            _working = prev;
            XeDisplayLayoutHelper.ClampLayoutToGrid(_working, _gridCols, _gridRows);
            XeCommandBus.RequestUpdateDisplayConfig(PanelId, _working.Clone(), Character.Controlled);
            RebuildAllViews();
        }

        private void PerformRedo()
        {
            var next = _undoStack.Redo(_working);
            if (next == null) { return; }
            _working = next;
            XeDisplayLayoutHelper.ClampLayoutToGrid(_working, _gridCols, _gridRows);
            XeCommandBus.RequestUpdateDisplayConfig(PanelId, _working.Clone(), Character.Controlled);
            RebuildAllViews();
        }

        private void ClearInvalidWidgets()
        {
            CommitEdit(cfg =>
            {
                int removed = XeDisplayLayoutHelper.ClearInvalidWidgets(
                    cfg,
                    id => ItemPrefab.Prefabs != null && ItemPrefab.Prefabs.ContainsKey(new Identifier(id)),
                    mId => Entity.FindEntityByID(mId) is Item it && !it.Removed);
                if (removed > 0)
                {
                    SetFeedback(XeCommandResult.Ok(removed, "xe.display.msg.clearedinvalid"));
                }
            });
        }

        private void OpenClonePicker()
        {
            if (_cloneOverlay == null) { return; }
            _cloneOverlay.Visible = !_cloneOverlay.Visible;
            if (_cloneOverlay.Visible)
            {
                XeCommandBus.RequestDisplayDirectory(PanelId);
            }
        }

        private void OnDirectoryReady(ushort reqId, List<XeDisplayDirectoryEntry> entries)
        {
            if (reqId != PanelId || _cloneList == null) { return; }
            _cloneList.ClearChildren();
            int rowW = Math.Max(200, _cloneList.Content.Rect.Width - 18);

            if (entries == null || entries.Count == 0)
            {
                new GUITextBlock(new RectTransform(new Point(rowW, 28), _cloneList.Content.RectTransform), TextManager.Get("xe.display.clone.empty").Fallback("No configured displays found on sub"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                {
                    CanBeFocused = false
                };
                return;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                new GUITextBlock(new RectTransform(new Point(rowW, 26), _cloneList.Content.RectTransform), $"{e.Label}  [{e.Summary}]", e.IsVanillaDisplay ? Color.LightCyan : GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    UserData = e,
                    AutoScaleHorizontal = true
                };
            }
        }

        private void ApplyClonedDirectoryEntry(XeDisplayDirectoryEntry entry)
        {
            CommitEdit(cfg =>
            {
                if (!entry.IsVanillaDisplay)
                {
                    var src = XeDisplayConfigCodec.Deserialize(entry.PayloadJson);
                    var cloned = XeDisplayLayoutHelper.CloneConfig(src, keepStandaloneAndGroup: false);
                    cfg.Theme = cloned.Theme;
                    cfg.Widgets = cloned.Widgets;
                    if (!string.IsNullOrWhiteSpace(cloned.DisplayName))
                    {
                        cfg.DisplayName = cloned.DisplayName;
                    }
                }
                else
                {
                    var b = XeVanillaDisplayCodec.DeserializeBinding(entry.PayloadJson);
                    if (!string.IsNullOrWhiteSpace(b.TargetItemId))
                    {
                        var widget = new XeDisplayWidgetConfig
                        {
                            Id = Guid.NewGuid().ToString("N")[..8],
                            Type = XeDisplayWidgetType.ItemStock,
                            TargetItemId = b.TargetItemId,
                            OnlyCountUsable = b.OnlyCountUsable,
                            Threshold = b.LowThreshold,
                            ColSpan = 1,
                            RowSpan = 1
                        };
                        if (XeDisplayLayoutHelper.TryFindFirstEmptyCell(cfg, _gridCols, _gridRows, 1, 1, out int c, out int r))
                        {
                            widget.Col = c;
                            widget.Row = r;
                            widget.Staged = false;
                        }
                        else
                        {
                            widget.Staged = true;
                        }
                        cfg.Widgets.Add(widget);
                        _selectedWidgetId = widget.Id;
                    }
                }
            });
        }

        private void RebuildAllViews()
        {
            RefreshToolbarLabels();
            RebuildCanvas();
            RebuildStagingTray();
            RebuildInspector();
        }

        private void RefreshToolbarLabels()
        {
            if (!_isEditingTitle && _titleBox != null && _titleBox.Text != (_working.DisplayName ?? string.Empty))
            {
                _titleBox.Text = _working.DisplayName ?? string.Empty;
            }
            if (_sizeBadge != null)
            {
                _sizeBadge.Text = $"{_tilesWide}x{_tilesHigh} ({_gridCols}x{_gridRows})";
            }
            if (_themeBtn != null)
            {
                _themeBtn.Text = TextManager.Get($"xe.display.theme.{_working.Theme.ToString().ToLowerInvariant()}").Fallback(_working.Theme.ToString()).Value;
            }
            if (_standaloneBtn != null)
            {
                _standaloneBtn.Selected = _working.Standalone;
                _standaloneBtn.Text = _working.Standalone
                    ? TextManager.Get("xe.display.standalone.on").Fallback("Single: ON").Value
                    : TextManager.Get("xe.display.standalone.off").Fallback("Merge: ON").Value;
            }
            if (_groupBtn != null)
            {
                _groupBtn.Text = TextManager.GetWithVariables("xe.display.group", ("%1", _working.MergeGroup.ToString())).Fallback($"Grp {_working.MergeGroup}").Value;
            }
            if (_undoBtn != null) _undoBtn.Enabled = _undoStack.CanUndo;
            if (_redoBtn != null) _redoBtn.Enabled = _undoStack.CanRedo;
        }

        private void RebuildCanvas()
        {
            if (_canvasHost == null) { return; }
            if (!string.IsNullOrEmpty(_dragWidgetId) && FindWidgetById(_dragWidgetId) == null)
            {
                _dragWidgetId = string.Empty;
                _dragStarted = false;
                _dragResizing = false;
                _dragOverStaging = false;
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

        private void GetCanvasMetrics(Rectangle rect, out float pad, out float cellW, out float cellH)
        {
            pad = 8f;
            int cols = Math.Max(1, _gridCols);
            int rows = Math.Max(1, _gridRows);
            cellW = Math.Max(12f, (rect.Width - pad * 2f) / cols);
            cellH = Math.Max(12f, (rect.Height - pad * 2f) / rows);
        }

        private Rectangle GetWidgetCanvasRect(Rectangle canvasRect, float pad, float cellW, float cellH, XeDisplayWidgetConfig w)
        {
            int cSpan = Math.Clamp(w.ColSpan, 1, Math.Max(1, _gridCols - w.Col));
            int rSpan = Math.Clamp(w.RowSpan, 1, Math.Max(1, _gridRows - w.Row));
            float x = canvasRect.X + pad + w.Col * cellW + 3f;
            float y = canvasRect.Y + pad + w.Row * cellH + 3f;
            float width = Math.Max(10f, cSpan * cellW - 6f);
            float height = Math.Max(10f, rSpan * cellH - 6f);
            return new Rectangle((int)x, (int)y, (int)width, (int)height);
        }

        private void UpdateCanvas(float deltaTime, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 20 || rect.Height <= 20) { return; }

            GetCanvasMetrics(rect, out float pad, out float cellW, out float cellH);
            int cols = Math.Max(1, _gridCols);
            int rows = Math.Max(1, _gridRows);
            Vector2 mouse = PlayerInput.MousePosition;
            bool insideCanvas = rect.Contains(mouse);

            int pointerCol = Math.Clamp((int)MathF.Floor((mouse.X - (rect.X + pad)) / cellW), 0, cols - 1);
            int pointerRow = Math.Clamp((int)MathF.Floor((mouse.Y - (rect.Y + pad)) / cellH), 0, rows - 1);

            if (string.IsNullOrEmpty(_dragWidgetId))
            {
                if (insideCanvas && PlayerInput.PrimaryMouseButtonDown())
                {
                    XeDisplayWidgetConfig? hit = null;
                    for (int i = _working.Widgets.Count - 1; i >= 0; i--)
                    {
                        var cand = _working.Widgets[i];
                        if (cand == null || cand.Staged || cand.Col >= cols || cand.Row >= rows) { continue; }
                        if (GetWidgetCanvasRect(rect, pad, cellW, cellH, cand).Contains(mouse))
                        {
                            hit = cand;
                            break;
                        }
                    }

                    if (hit != null)
                    {
                        _pressedEmptyCol = -1;
                        _pressedEmptyRow = -1;
                        bool selectionChanged = !string.Equals(_selectedWidgetId, hit.Id, StringComparison.Ordinal);
                        _selectedWidgetId = hit.Id;
                        _moveMode = false;

                        Rectangle hitRect = GetWidgetCanvasRect(rect, pad, cellW, cellH, hit);
                        var gripRect = new Rectangle(hitRect.Right - 16, hitRect.Bottom - 16, 18, 18);
                        _dragWidgetId = hit.Id;
                        _dragStarted = false;
                        _dragResizing = gripRect.Contains(mouse);
                        _dragStartMouse = mouse;
                        _dragHoverCol = hit.Col;
                        _dragHoverRow = hit.Row;
                        _dragPreviewSpanW = hit.ColSpan;
                        _dragPreviewSpanH = hit.RowSpan;
                        _dragOverStaging = false;

                        if (selectionChanged)
                        {
                            RebuildInspector();
                            RebuildStagingTray();
                        }
                    }
                    else
                    {
                        _pressedEmptyCol = pointerCol;
                        _pressedEmptyRow = pointerRow;
                    }
                }
                else if (PlayerInput.PrimaryMouseButtonReleased() && _pressedEmptyCol >= 0 && _pressedEmptyRow >= 0)
                {
                    int c = _pressedEmptyCol;
                    int r = _pressedEmptyRow;
                    _pressedEmptyCol = -1;
                    _pressedEmptyRow = -1;
                    if (insideCanvas && pointerCol == c && pointerRow == r &&
                        XeDisplayLayoutHelper.FindWidgetAtCell(_working, c, r) == null)
                    {
                        OnEmptyCellClicked(c, r);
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
                _dragOverStaging = !_dragResizing && _stagingTray != null &&
                    new Rectangle(_stagingTray.Rect.X - 8, _stagingTray.Rect.Y - 26, _stagingTray.Rect.Width + 16, _stagingTray.Rect.Height + 34).Contains(mouse);

                if (_dragResizing)
                {
                    int rightCol = Math.Clamp((int)MathF.Floor((mouse.X - (rect.X + pad)) / cellW) + 1, dragged.Col + 1, cols);
                    int bottomRow = Math.Clamp((int)MathF.Floor((mouse.Y - (rect.Y + pad)) / cellH) + 1, dragged.Row + 1, rows);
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
                    if (_dragOverStaging && !_dragResizing)
                    {
                        CommitEdit(_ => { dragged.Staged = true; _moveMode = false; });
                    }
                    else if (_dragResizing)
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
                _dragOverStaging = false;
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
                    _moveMode = false;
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
                        _moveMode = false;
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

            // Check neither collides with any third placed widget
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

            // Ensure swapped A and B themselves don't overlap each other at their swapped positions
            return !RectsOverlap(bOldC, bOldR, a.ColSpan, a.RowSpan, aOldC, aOldR, b.ColSpan, b.RowSpan);
        }

        private static bool RectsOverlap(int x1, int y1, int w1, int h1, int x2, int y2, int w2, int h2)
            => x1 < x2 + w2 && x1 + w1 > x2 && y1 < y2 + h2 && y1 + h1 > y2;

        private void DrawCanvas(SpriteBatch sb, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 20 || rect.Height <= 20) { return; }

            GetCanvasMetrics(rect, out float pad, out float cellW, out float cellH);
            int cols = Math.Max(1, _gridCols);
            int rows = Math.Max(1, _gridRows);
            Vector2 mouse = PlayerInput.MousePosition;

            var selected = FindSelectedWidget();
            bool placingFromStageOrMove = selected != null && (selected.Staged || _moveMode);

            // Draw empty grid cell guides
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    var cellBox = new Rectangle(
                        (int)(rect.X + pad + c * cellW + 3f),
                        (int)(rect.Y + pad + r * cellH + 3f),
                        Math.Max(8, (int)(cellW - 6f)),
                        Math.Max(8, (int)(cellH - 6f)));

                    bool occupied = XeDisplayLayoutHelper.FindWidgetAtCell(_working, c, r) != null;
                    if (occupied) { continue; }

                    bool hoverEmpty = cellBox.Contains(mouse);
                    Color bg = placingFromStageOrMove
                        ? (hoverEmpty ? new Color(45, 130, 95, 195) : new Color(25, 72, 58, 165))
                        : (hoverEmpty ? new Color(32, 56, 78, 195) : new Color(16, 28, 40, 165));
                    GUI.DrawRectangle(sb, cellBox, bg, isFilled: true);
                    GUI.DrawRectangle(sb, cellBox, hoverEmpty ? Color.Cyan * 0.7f : new Color(50, 82, 105, 150), isFilled: false, thickness: 1f);

                    string glyph = placingFromStageOrMove ? ">" : "+";
                    Vector2 gSz = GUIStyle.Font.MeasureString(glyph);
                    GUIStyle.Font.DrawString(sb, glyph, new Vector2(cellBox.Center.X - gSz.X * 0.5f, cellBox.Center.Y - gSz.Y * 0.5f), GUIStyle.TextColorDim);
                }
            }

            // Draw placed widgets
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                var w = _working.Widgets[i];
                if (w == null || w.Staged || w.Col >= cols || w.Row >= rows) { continue; }

                Rectangle box = GetWidgetCanvasRect(rect, pad, cellW, cellH, w);
                bool isSel = string.Equals(w.Id, _selectedWidgetId, StringComparison.Ordinal);
                bool isHover = box.Contains(mouse);
                Color accent = GetWidgetTypeAccent(w.Type);

                Color cardBg = isSel
                    ? new Color(26, 70, 96, 240)
                    : (isHover ? new Color(24, 52, 74, 235) : new Color(18, 38, 54, 225));
                GUI.DrawRectangle(sb, box, cardBg, isFilled: true);
                GUI.DrawRectangle(sb, box, isSel ? Color.Gold : (isHover ? Color.Cyan : accent * 0.7f), isFilled: false, thickness: isSel ? 2f : 1.2f);

                // Top type accent stripe
                GUI.DrawRectangle(sb, new Rectangle(box.X + 1, box.Y + 1, Math.Max(4, box.Width - 2), 4), accent, isFilled: true);

                // Localized name + type subtitle + size tag
                string title = FormatCanvasCardLabel(w);
                string typeLabel = GetWidgetTypeDisplayName(w.Type);
                string sizeTag = $"{w.ColSpan}x{w.RowSpan}";

                Vector2 tSize = GUIStyle.SmallFont.MeasureString(sizeTag);
                GUIStyle.SmallFont.DrawString(sb, sizeTag, new Vector2(box.Right - tSize.X - 6f, box.Y + 7f), accent * 0.9f);
                GUIStyle.SmallFont.DrawString(sb, typeLabel, new Vector2(box.X + 6f, box.Y + 7f), GUIStyle.TextColorDim);

                Vector2 nameSz = GUIStyle.Font.MeasureString(title);
                var nameFont = nameSz.X <= box.Width - 14f ? GUIStyle.Font : GUIStyle.SmallFont;
                Vector2 mSz = nameFont.MeasureString(title);
                float nameX = Math.Max(box.X + 6f, box.Center.X - mSz.X * 0.5f);
                float nameY = box.Y + 20f + Math.Max(0f, (box.Height - 26f - mSz.Y) * 0.5f);
                nameFont.DrawString(sb, title, new Vector2(nameX, nameY), Color.WhiteSmoke);

                // Bottom-right resize grip on selected widget
                if (isSel)
                {
                    var grip = new Rectangle(box.Right - 13, box.Bottom - 13, 10, 10);
                    bool gripHot = new Rectangle(box.Right - 16, box.Bottom - 16, 18, 18).Contains(mouse);
                    GUI.DrawRectangle(sb, grip, gripHot ? Color.Cyan : Color.Gold, isFilled: true);
                }
            }

            // Draw drag / resize preview overlay (cyan valid vs red collision)
            if (_dragStarted && !string.IsNullOrEmpty(_dragWidgetId) && FindWidgetById(_dragWidgetId) is { } dragged)
            {
                if (_dragOverStaging && !_dragResizing)
                {
                    if (_stagingTray != null)
                    {
                        GUI.DrawRectangle(sb, _stagingTray.Rect, Color.Cyan * 0.35f, isFilled: true);
                        GUI.DrawRectangle(sb, _stagingTray.Rect, Color.Cyan, isFilled: false, thickness: 2f);
                    }
                }
                else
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
                        (int)(rect.X + pad + pCol * cellW + 2f),
                        (int)(rect.Y + pad + pRow * cellH + 2f),
                        Math.Max(10, (int)(visW * cellW - 4f)),
                        Math.Max(10, (int)(visH * cellH - 4f)));

                    Color pClr = valid ? Color.Cyan : GUIStyle.Red;
                    GUI.DrawRectangle(sb, previewRect, pClr * 0.28f, isFilled: true);
                    GUI.DrawRectangle(sb, previewRect, pClr, isFilled: false, thickness: 2.5f);
                }
            }
        }

        private static Color GetWidgetTypeAccent(XeDisplayWidgetType type) => type switch
        {
            XeDisplayWidgetType.ItemStock => new Color(80, 220, 255, 255),
            XeDisplayWidgetType.ProgressBar => new Color(95, 235, 160, 255),
            XeDisplayWidgetType.StockChart => new Color(65, 200, 220, 255),
            XeDisplayWidgetType.MachineStatus => new Color(255, 195, 85, 255),
            XeDisplayWidgetType.FaultList => new Color(255, 95, 95, 255),
            XeDisplayWidgetType.RemoteSwitch => new Color(90, 240, 150, 255),
            XeDisplayWidgetType.NetworkPerf => new Color(135, 180, 255, 255),
            XeDisplayWidgetType.EnergyPool => new Color(255, 220, 95, 255),
            _ => Color.LightGray
        };

        private static string GetWidgetTypeDisplayName(XeDisplayWidgetType type) => type switch
        {
            XeDisplayWidgetType.ItemStock => TextManager.Get("xe.display.w.stock").Fallback("Stock").Value,
            XeDisplayWidgetType.ProgressBar => TextManager.Get("xe.display.w.bar").Fallback("Bar").Value,
            XeDisplayWidgetType.StockChart => TextManager.Get("xe.display.w.chart").Fallback("Chart").Value,
            XeDisplayWidgetType.MachineStatus => TextManager.Get("xe.display.w.machine").Fallback("Machine").Value,
            XeDisplayWidgetType.FaultList => TextManager.Get("xe.display.w.faults").Fallback("Faults").Value,
            XeDisplayWidgetType.RemoteSwitch => TextManager.Get("xe.display.w.switch").Fallback("Switch").Value,
            XeDisplayWidgetType.TextLabel => TextManager.Get("xe.display.w.text").Fallback("Text").Value,
            XeDisplayWidgetType.NetworkPerf => TextManager.Get("xe.display.w.perf").Fallback("Diag").Value,
            XeDisplayWidgetType.EnergyPool => TextManager.Get("xe.display.w.energy").Fallback("Energy").Value,
            _ => type.ToString()
        };

        private static string ResolveItemName(string? itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) { return "-"; }
            if (ItemPrefab.Prefabs != null &&
                ItemPrefab.Prefabs.TryGet(new Identifier(itemId.Trim()), out var prefab) &&
                !string.IsNullOrWhiteSpace(prefab.Name?.Value))
            {
                return prefab.Name.Value;
            }
            return itemId.Trim();
        }

        private void OnEmptyCellClicked(int col, int row)
        {
            var selected = FindSelectedWidget();
            if (selected != null && (selected.Staged || _moveMode))
            {
                int spanW = Math.Min(selected.ColSpan, _gridCols - col);
                int spanH = Math.Min(selected.RowSpan, _gridRows - row);
                if (spanW >= 1 && spanH >= 1 && XeDisplayLayoutHelper.CanPlace(_working, _gridCols, _gridRows, selected.Id, col, row, spanW, spanH))
                {
                    CommitEdit(_ =>
                    {
                        selected.Col = col;
                        selected.Row = row;
                        selected.ColSpan = spanW;
                        selected.RowSpan = spanH;
                        selected.Staged = false;
                        _moveMode = false;
                    });
                    return;
                }
            }

            // Create new default ItemStock widget in empty cell
            CommitEdit(cfg =>
            {
                var added = new XeDisplayWidgetConfig
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Type = XeDisplayWidgetType.ItemStock,
                    Col = col,
                    Row = row,
                    ColSpan = 1,
                    RowSpan = 1,
                    Staged = false,
                    OnlyCountUsable = true,
                    Threshold = 4
                };
                cfg.Widgets.Add(added);
                _selectedWidgetId = added.Id;
                _moveMode = false;
            });
        }

        private void RebuildStagingTray()
        {
            if (_stagingTray == null) { return; }
            _stagingTray.ClearChildren();

            int count = 0;
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                var w = _working.Widgets[i];
                if (w == null || !w.Staged) { continue; }
                count++;
                bool isSel = string.Equals(w.Id, _selectedWidgetId, StringComparison.Ordinal);
                var pill = new GUIButton(new RectTransform(new Vector2(0.22f, 1f), _stagingTray.RectTransform), FormatCanvasCardLabel(w), Alignment.Center, "GUIButtonSmall")
                {
                    Selected = isSel,
                    OnClicked = (_, _) =>
                    {
                        _selectedWidgetId = w.Id;
                        _moveMode = false;
                        RebuildAllViews();
                        return true;
                    }
                };
                pill.TextBlock.AutoScaleHorizontal = true;
            }

            if (count == 0)
            {
                new GUITextBlock(new RectTransform(new Vector2(1f, 1f), _stagingTray.RectTransform), TextManager.Get("xe.display.staging.empty").Fallback("Empty"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }
        }

        private void RebuildInspector()
        {
            if (_inspectorHost == null) { return; }
            _inspectorHost.ClearChildren();
            _activePicker = null;

            var w = FindSelectedWidget();
            if (w == null)
            {
                new GUITextBlock(
                    new RectTransform(new Vector2(1f, 0.30f), _inspectorHost.RectTransform),
                    TextManager.Get("xe.display.inspector.empty").Fallback("Click '+' on the grid to add a card, or select an existing card to edit."),
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.Center,
                    wrap: true)
                {
                    CanBeFocused = false
                };
                return;
            }

            // Type selector (2 rows of 4)
            var typeRow1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };
            MakeTypeBtn(typeRow1, w, XeDisplayWidgetType.ItemStock, "xe.display.w.stock", "Stock");
            MakeTypeBtn(typeRow1, w, XeDisplayWidgetType.ProgressBar, "xe.display.w.bar", "Bar");
            MakeTypeBtn(typeRow1, w, XeDisplayWidgetType.StockChart, "xe.display.w.chart", "Chart");
            MakeTypeBtn(typeRow1, w, XeDisplayWidgetType.MachineStatus, "xe.display.w.machine", "Machine");

            var typeRow2 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };
            MakeTypeBtn(typeRow2, w, XeDisplayWidgetType.FaultList, "xe.display.w.faults", "Faults", 0.20f);
            MakeTypeBtn(typeRow2, w, XeDisplayWidgetType.RemoteSwitch, "xe.display.w.switch", "Switch", 0.20f);
            MakeTypeBtn(typeRow2, w, XeDisplayWidgetType.TextLabel, "xe.display.w.text", "Text", 0.20f);
            MakeTypeBtn(typeRow2, w, XeDisplayWidgetType.NetworkPerf, "xe.display.w.perf", "Diag", 0.20f);
            MakeTypeBtn(typeRow2, w, XeDisplayWidgetType.EnergyPool, "xe.display.w.energy", "Energy", 0.20f);

            // Position / Resize / Stage / Delete row
            var geomRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.008f };
            MakeSmallBtn(geomRow, 0.08f, "<", () => NudgeWidget(w, -1, 0), false);
            MakeSmallBtn(geomRow, 0.08f, "^", () => NudgeWidget(w, 0, -1), false);
            MakeSmallBtn(geomRow, 0.08f, "v", () => NudgeWidget(w, 0, 1), false);
            MakeSmallBtn(geomRow, 0.08f, ">", () => NudgeWidget(w, 1, 0), false);
            MakeSmallBtn(geomRow, 0.09f, "W-", () => ResizeWidget(w, -1, 0), false);
            MakeSmallBtn(geomRow, 0.09f, "W+", () => ResizeWidget(w, 1, 0), false);
            MakeSmallBtn(geomRow, 0.09f, "H-", () => ResizeWidget(w, 0, -1), false);
            MakeSmallBtn(geomRow, 0.09f, "H+", () => ResizeWidget(w, 0, 1), false);
            MakeSmallBtn(geomRow, 0.14f, _moveMode ? TextManager.Get("xe.display.placing").Fallback("Place").Value : TextManager.Get("xe.display.move").Fallback("Move").Value, () => { _moveMode = !_moveMode; RebuildAllViews(); }, _moveMode);
            MakeSmallBtn(geomRow, 0.09f, TextManager.Get("xe.display.stage").Fallback("Tray").Value, () => CommitEdit(_ => { w.Staged = !w.Staged; _moveMode = false; }), w.Staged);
            MakeSmallBtn(geomRow, 0.09f, TextManager.Get("xe.display.mode.del").Fallback("Del").Value, () => CommitEdit(cfg => { cfg.Widgets.Remove(w); _selectedWidgetId = string.Empty; _moveMode = false; }), false);

            // Type-specific settings
            switch (w.Type)
            {
                case XeDisplayWidgetType.ItemStock:
                case XeDisplayWidgetType.StockChart:
                case XeDisplayWidgetType.ProgressBar:
                {
                    if (w.Type == XeDisplayWidgetType.ProgressBar)
                    {
                        var pmRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };
                        MakeSmallBtn(pmRow, 0.34f, TextManager.Get("xe.display.pm.item").Fallback("Item Goal").Value, () => CommitEdit(_ => w.ProgressMode = XeProgressMode.ItemTarget), w.ProgressMode == XeProgressMode.ItemTarget);
                        MakeSmallBtn(pmRow, 0.33f, TextManager.Get("xe.display.pm.slots").Fallback("Grid Slots").Value, () => CommitEdit(_ => w.ProgressMode = XeProgressMode.GridSlotUsage), w.ProgressMode == XeProgressMode.GridSlotUsage);
                        MakeSmallBtn(pmRow, 0.33f, TextManager.Get("xe.display.pm.cells").Fallback("Cell Bytes").Value, () => CommitEdit(_ => w.ProgressMode = XeProgressMode.VirtualDriveUsage), w.ProgressMode == XeProgressMode.VirtualDriveUsage);
                    }
                    else if (w.Type == XeDisplayWidgetType.StockChart)
                    {
                        var cmRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.02f };
                        MakeSmallBtn(cmRow, 0.50f, TextManager.Get("xe.display.cm.history").Fallback("Stock History").Value, () => CommitEdit(_ => w.ChartMode = XeChartMode.StockHistory), w.ChartMode == XeChartMode.StockHistory);
                        MakeSmallBtn(cmRow, 0.50f, TextManager.Get("xe.display.cm.throughput").Fallback("Throughput /min").Value, () => CommitEdit(_ => w.ChartMode = XeChartMode.ThroughputPerMin), w.ChartMode == XeChartMode.ThroughputPerMin);
                    }

                    bool needsItemPicker = w.Type != XeDisplayWidgetType.ProgressBar || w.ProgressMode == XeProgressMode.ItemTarget;
                    if (needsItemPicker)
                    {
                        _activePicker = new XeItemPickerHelper(PanelId, id =>
                        {
                            CommitEdit(_ => w.TargetItemId = id);
                        });
                        _activePicker.Build(_inspectorHost, 0.54f, w.TargetItemId);

                        var optRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.075f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };
                        MakeSmallBtn(optRow, 0.24f, w.OnlyCountUsable ? TextManager.Get("xe.emitter.usableonly").Fallback("Usable").Value : TextManager.Get("xe.display.allitems").Fallback("All").Value,
                            () => CommitEdit(_ => w.OnlyCountUsable = !w.OnlyCountUsable), w.OnlyCountUsable);

                        bool isTargetGoal = w.Type == XeDisplayWidgetType.ProgressBar;
                        int val = isTargetGoal ? w.TargetCount : w.Threshold;
                        string modeLbl = isTargetGoal
                            ? TextManager.Get("xe.display.pm.item").Fallback("Goal").Value
                            : TextManager.Get("xe.display.mode.warn").Fallback("Warn").Value;
                        new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), optRow.RectTransform), $"{modeLbl}: {val}", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
                        {
                            AutoScaleHorizontal = true,
                            CanBeFocused = false
                        };
                        MakeSmallBtn(optRow, 0.14f, "-10", () => CommitEdit(_ => { if (isTargetGoal) w.TargetCount = Math.Max(1, w.TargetCount - 10); else w.Threshold = Math.Max(0, w.Threshold - 10); }), false);
                        MakeSmallBtn(optRow, 0.13f, "-1", () => CommitEdit(_ => { if (isTargetGoal) w.TargetCount = Math.Max(1, w.TargetCount - 1); else w.Threshold = Math.Max(0, w.Threshold - 1); }), false);
                        MakeSmallBtn(optRow, 0.13f, "+1", () => CommitEdit(_ => { if (isTargetGoal) w.TargetCount += 1; else w.Threshold += 1; }), false);
                        MakeSmallBtn(optRow, 0.14f, "+10", () => CommitEdit(_ => { if (isTargetGoal) w.TargetCount += 10; else w.Threshold += 10; }), false);
                    }
                    break;
                }
                case XeDisplayWidgetType.MachineStatus:
                {
                    var mList = new GUIListBox(new RectTransform(new Vector2(1f, 0.65f), _inspectorHost.RectTransform), isHorizontal: false)
                    {
                        ScrollBarVisible = true,
                        OnSelected = (_, userData) =>
                        {
                            if (userData is ushort mId)
                            {
                                CommitEdit(_ => w.TargetMachineId = mId);
                            }
                            return true;
                        }
                    };
                    int rw = Math.Max(160, mList.Content.Rect.Width - 18);
                    new GUITextBlock(new RectTransform(new Point(rw, 24), mList.Content.RectTransform), TextManager.Get("xe.display.machine.autoreactor").Fallback("Auto Primary Reactor (#0)"), w.TargetMachineId == 0 ? GUIStyle.Yellow : Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        UserData = (ushort)0,
                        AutoScaleHorizontal = true
                    };
                    var panelItem = Entity.FindEntityByID(PanelId) as Item;
                    var sub = panelItem?.Submarine;
                    if (Item.ItemList != null)
                    {
                        for (int i = 0; i < Item.ItemList.Count; i++)
                        {
                            var cand = Item.ItemList[i];
                            if (cand == null || cand.Removed || cand.Submarine != sub) { continue; }
                            if (cand.GetComponent<Reactor>() == null &&
                                cand.GetComponent<Fabricator>() == null &&
                                cand.GetComponent<Deconstructor>() == null &&
                                cand.GetComponent<Pump>() == null)
                            {
                                continue;
                            }
                            string room = cand.CurrentHull?.DisplayName?.Value ?? string.Empty;
                            string label = string.IsNullOrEmpty(room) ? cand.Name : $"{cand.Name} [{room}]";
                            new GUITextBlock(new RectTransform(new Point(rw, 24), mList.Content.RectTransform), label, w.TargetMachineId == cand.ID ? GUIStyle.Yellow : GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                UserData = cand.ID,
                                AutoScaleHorizontal = true
                            };
                        }
                    }
                    break;
                }
                case XeDisplayWidgetType.FaultList:
                {
                    new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), TextManager.Get("xe.display.faults.hint").Fallback("Click any fault below to highlight it in submarine:"), Color.Cyan, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };
                    var fList = new GUIListBox(new RectTransform(new Vector2(1f, 0.60f), _inspectorHost.RectTransform), isHorizontal: false)
                    {
                        ScrollBarVisible = true,
                        OnSelected = (_, userData) =>
                        {
                            if (userData is XeDisplayFaultEntry f && f.EntityId != 0)
                            {
                                XeCabinetLocatorOverlay.Highlight(new[] { f.EntityId }, f.Name, 14.0);
                            }
                            return true;
                        }
                    };
                    var panelItem = Entity.FindEntityByID(PanelId) as Item;
                    var snap = Authority.IsClientOnly
                        ? XeDisplayTelemetryService.GetCachedTelemetry(PanelId)
                        : (panelItem != null ? XeDisplayTelemetryService.BuildSnapshotForMasterPanel(panelItem) : null);
                    var faults = snap?.Faults ?? XeDisplayTelemetryService.ScanSubmarineFaults(panelItem?.Submarine, 8);
                    int rw = Math.Max(160, fList.Content.Rect.Width - 18);
                    if (faults.Count == 0)
                    {
                        new GUITextBlock(new RectTransform(new Point(rw, 26), fList.Content.RectTransform), TextManager.Get("xe.display.faults.none").Fallback("All submarine systems healthy"), GUIStyle.Green, GUIStyle.SmallFont, Alignment.Center)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        for (int i = 0; i < faults.Count; i++)
                        {
                            var f = faults[i];
                            string rgn = string.IsNullOrEmpty(f.RoomName) ? string.Empty : $" [{f.RoomName}]";
                            string reason = TextManager.Get(f.ReasonKey).Fallback(f.ReasonKey).Value;
                            new GUITextBlock(new RectTransform(new Point(rw, 26), fList.Content.RectTransform), $"{f.Name}{rgn} ({f.ConditionPct:0}%) - {reason}", f.IsCritical ? GUIStyle.Red : GUIStyle.Yellow, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                UserData = f,
                                AutoScaleHorizontal = true
                            };
                        }
                    }
                    break;
                }
                case XeDisplayWidgetType.RemoteSwitch:
                {
                    var chRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.02f };
                    MakeSmallBtn(chRow, 0.34f, "SIG OUT 1", () => CommitEdit(_ => w.SwitchChannel = 1), w.SwitchChannel != 2);
                    MakeSmallBtn(chRow, 0.34f, "SIG OUT 2", () => CommitEdit(_ => w.SwitchChannel = 2), w.SwitchChannel == 2);
                    MakeSmallBtn(chRow, 0.32f, w.SwitchState ? "STATE: ON" : "STATE: OFF", () =>
                    {
                        XeCommandBus.RequestToggleDisplaySwitch(PanelId, w.SwitchChannel, null, Character.Controlled);
                        if (!Authority.IsClientOnly)
                        {
                            LoadInitialConfig();
                            RebuildAllViews();
                        }
                    }, w.SwitchState);

                    var lblBox = new GUITextBox(new RectTransform(new Vector2(1f, 0.09f), _inspectorHost.RectTransform), w.Text ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true);
                    lblBox.OnEnterPressed += (_, txt) => { CommitEdit(_ => w.Text = txt ?? string.Empty); return true; };
                    break;
                }
                case XeDisplayWidgetType.TextLabel:
                {
                    var txtBox = new GUITextBox(new RectTransform(new Vector2(1f, 0.09f), _inspectorHost.RectTransform), w.Text ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true);
                    txtBox.OnEnterPressed += (_, txt) => { CommitEdit(_ => w.Text = txt ?? string.Empty); return true; };

                    var styleRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.015f };
                    string[] clrNames = { "Cyan", "White", "Green", "Amber", "Red" };
                    MakeSmallBtn(styleRow, 0.50f, $"Color: {clrNames[Math.Clamp(w.ColorPreset, 0, 4)]}", () => CommitEdit(_ => w.ColorPreset = (w.ColorPreset + 1) % 5), false);
                    string[] szNames = { "Small", "Normal", "Large" };
                    MakeSmallBtn(styleRow, 0.50f, $"Size: {szNames[Math.Clamp(w.TextSize, 0, 2)]}", () => CommitEdit(_ => w.TextSize = (w.TextSize + 1) % 3), false);
                    break;
                }
                case XeDisplayWidgetType.NetworkPerf:
                {
                    var panelItem = Entity.FindEntityByID(PanelId) as Item;
                    var snap = Authority.IsClientOnly
                        ? XeDisplayTelemetryService.GetCachedTelemetry(PanelId)
                        : (panelItem != null ? XeDisplayTelemetryService.BuildSnapshotForMasterPanel(panelItem) : null);
                    bool online = snap != null && snap.GridOnline;
                    new XeBadgeWidget(
                        new RectTransform(new Vector2(0.55f, 0.08f), _inspectorHost.RectTransform),
                        online ? XeBadgeTone.Ready : XeBadgeTone.Error,
                        online ? XeIconId.Check : XeIconId.Cross,
                        online ? TextManager.Get("xe.status.online").Fallback("Online").Value : TextManager.Get("xe.status.offline").Fallback("Offline").Value,
                        pill: true);
                    string perfText = snap == null
                        ? string.Empty
                        : $"BW: {snap.BandwidthUsed}/{snap.BandwidthMax}\nSlots: {snap.UsedSlots}/{snap.TotalSlots}  ·  Cells: {snap.VirtualUsedBytes}/{snap.VirtualMaxBytes} B\nJobs: {snap.ActiveCraftJobs}  ·  Avg Tick: {snap.AvgTickMicros:0.0} us";
                    if (!string.IsNullOrEmpty(perfText))
                    {
                        new GUITextBlock(new RectTransform(new Vector2(1f, 0.34f), _inspectorHost.RectTransform), perfText, Color.LightCyan, GUIStyle.SmallFont, Alignment.TopLeft, wrap: true)
                        {
                            CanBeFocused = false
                        };
                    }
                    break;
                }
                case XeDisplayWidgetType.EnergyPool:
                {
                    var panelItem = Entity.FindEntityByID(PanelId) as Item;
                    int subId = panelItem?.Submarine?.ID ?? 0;
                    var snap = Authority.IsClientOnly
                        ? XeDisplayTelemetryService.GetCachedTelemetry(PanelId)
                        : (panelItem != null ? XeDisplayTelemetryService.BuildSnapshotForMasterPanel(panelItem) : null);
                    float stored = snap?.EnergyStoredWMin ?? 0f;
                    float cap = snap?.EnergyCapacityWMin ?? 0f;
                    float flowW = snap?.EnergyNetFlowWatts ?? 0f;
                    float etaSec = snap?.EnergyEtaSeconds ?? 0f;
                    int cells = snap?.EnergyCellCount ?? 0;
                    float resPct = (snap?.EnergyReserveRatio ?? 0.15f) * 100f;
                    float capPct = (snap?.EnergyChargeLimitRatio ?? 1.0f) * 100f;
                    float wpInst = (snap?.WirelessDemandWatts ?? 0f) / 1000f;
                    float wp5 = (snap?.WirelessEma5sWatts ?? 0f) / 1000f;
                    float wp30 = (snap?.WirelessEma30sWatts ?? 0f) / 1000f;
                    bool wpShed = snap?.WirelessShedding ?? false;
                    float ratio = cap > 0.01f ? Math.Clamp(stored / cap, 0f, 1f) : 0f;
                    float pct = ratio * 100f;
                    string eta = XenoEnergistics.Power.XeEnergyPoolService.FormatEtaLabel(etaSec);

                    new XeBadgeWidget(
                        new RectTransform(new Vector2(0.65f, 0.075f), _inspectorHost.RectTransform),
                        wpShed ? XeBadgeTone.Warning : (cap > 0.01f ? XeBadgeTone.Ready : XeBadgeTone.Neutral),
                        wpShed ? XeIconId.Warn : XeIconId.Bolt,
                        wpShed
                            ? TextManager.Get("xe.power.health.shedding").Fallback("Overload Shedding").Value
                            : TextManager.Get("xe.power.health.healthy").Fallback("Power Healthy").Value,
                        pill: true);

                    new XeStatMeterWidget(new RectTransform(new Vector2(1f, 0.075f), _inspectorHost.RectTransform))
                    {
                        Ratio = ratio,
                        FillColor = ratio < Math.Max(0.16f, (snap?.EnergyReserveRatio ?? 0.15f)) ? XeUiPalette.MeterRed : (flowW < -5f ? XeUiPalette.MeterAmber : XeUiPalette.MeterGreen),
                        Label = $"{stored:0}/{cap:0} W*min ({pct:0}%)",
                        ReserveMarkerRatio = snap?.EnergyReserveRatio ?? 0.15f,
                        ReserveColor = XeUiPalette.ReserveCoral
                    };

                    string statsText = $"Reserve: {resPct:0}%  ·  Cap: {capPct:0}%  ·  Cells: {cells}\nFlow: {flowW / 1000f:+0.0;-0.0;0.0} kW  ·  ETA: {eta}\nWireless: {wpInst:0.0} kW (5s:{wp5:0.0} / 30s:{wp30:0.0})";
                    new GUITextBlock(new RectTransform(new Vector2(1f, 0.24f), _inspectorHost.RectTransform), statsText, wpShed ? GUIStyle.Orange : Color.LightCyan, GUIStyle.SmallFont, Alignment.TopLeft, wrap: true)
                    {
                        CanBeFocused = false
                    };

                    var hub = FindSubmarinePowerHub(subId);
                    if (hub != null && hub.Item != null && !hub.Item.Removed)
                    {
                        ushort hubId = hub.Item.ID;
                        var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.015f };
                        MakeSmallBtn(modeRow, 0.33f, TextManager.Get("xe.powerhub.mode.xeonly").Fallback("XE Only").Value, () => { XeCommandBus.RequestUpdatePowerHubMode(hubId, XenoEnergistics.Power.XePowerHubMode.XeOnly, Character.Controlled); RebuildInspector(); }, hub.HubMode == XenoEnergistics.Power.XePowerHubMode.XeOnly);
                        MakeSmallBtn(modeRow, 0.34f, TextManager.Get("xe.powerhub.mode.peakshave").Fallback("Peak Shave").Value, () => { XeCommandBus.RequestUpdatePowerHubMode(hubId, XenoEnergistics.Power.XePowerHubMode.PeakShave, Character.Controlled); RebuildInspector(); }, hub.HubMode == XenoEnergistics.Power.XePowerHubMode.PeakShave);
                        MakeSmallBtn(modeRow, 0.33f, TextManager.Get("xe.powerhub.mode.fullemergency").Fallback("Full Backup").Value, () => { XeCommandBus.RequestUpdatePowerHubMode(hubId, XenoEnergistics.Power.XePowerHubMode.FullEmergency, Character.Controlled); RebuildInspector(); }, hub.HubMode == XenoEnergistics.Power.XePowerHubMode.FullEmergency);

                        var activeProfile = XenoEnergistics.Power.XeWirelessPowerGridService.GetProfile(subId);
                        var profRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.012f };
                        MakeSmallBtn(profRow, 0.25f, TextManager.Get("xe.wpower.profile.normal").Fallback("Normal").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.Normal, Character.Controlled); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.Normal);
                        MakeSmallBtn(profRow, 0.25f, TextManager.Get("xe.wpower.profile.silent").Fallback("Silent").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.SilentRunning, Character.Controlled); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.SilentRunning);
                        MakeSmallBtn(profRow, 0.25f, TextManager.Get("xe.wpower.profile.combat").Fallback("Combat").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.Combat, Character.Controlled); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.Combat);
                        MakeSmallBtn(profRow, 0.25f, TextManager.Get("xe.wpower.profile.eco").Fallback("Eco").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.EmergencyBattery, Character.Controlled); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.EmergencyBattery);
                    }
                    break;
                }
            }
        }

        private void NudgeWidget(XeDisplayWidgetConfig w, int dCol, int dRow)
        {
            if (w.Staged) { return; }
            int nc = w.Col + dCol;
            int nr = w.Row + dRow;
            if (XeDisplayLayoutHelper.CanPlace(_working, _gridCols, _gridRows, w.Id, nc, nr, w.ColSpan, w.RowSpan))
            {
                CommitEdit(_ => { w.Col = nc; w.Row = nr; });
            }
            else
            {
                SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
            }
        }

        private void ResizeWidget(XeDisplayWidgetConfig w, int dW, int dH)
        {
            if (w.Staged) { return; }
            int nw = Math.Max(1, w.ColSpan + dW);
            int nh = Math.Max(1, w.RowSpan + dH);
            if (XeDisplayLayoutHelper.CanPlace(_working, _gridCols, _gridRows, w.Id, w.Col, w.Row, nw, nh))
            {
                CommitEdit(_ => { w.ColSpan = nw; w.RowSpan = nh; });
            }
            else
            {
                SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
            }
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

        private static GUIButton MakeToolbarBtn(GUILayoutGroup row, float w, string label, Action onClick)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(w, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) => { onClick(); return true; }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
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

        private void MakeTypeBtn(GUILayoutGroup row, XeDisplayWidgetConfig w, XeDisplayWidgetType type, string key, string fallback, float width = 0.25f)
        {
            MakeSmallBtn(row, width, TextManager.Get(key).Fallback(fallback).Value, () => CommitEdit(_ => w.Type = type), w.Type == type);
        }

        private static void MakeSmallBtn(GUILayoutGroup row, float width, string label, Action onClick, bool selected)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(width, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall")
            {
                Selected = selected,
                OnClicked = (_, _) => { onClick(); return true; }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
        }

        private static string FormatCanvasCardLabel(XeDisplayWidgetConfig w)
        {
            return w.Type switch
            {
                XeDisplayWidgetType.ItemStock => string.IsNullOrWhiteSpace(w.TargetItemId)
                    ? TextManager.Get("xe.display.w.stock").Fallback("Stock").Value
                    : ResolveItemName(w.TargetItemId),
                XeDisplayWidgetType.ProgressBar => w.ProgressMode switch
                {
                    XeProgressMode.GridSlotUsage => TextManager.Get("xe.display.pm.slots").Fallback("Slots").Value,
                    XeProgressMode.VirtualDriveUsage => TextManager.Get("xe.display.pm.cells").Fallback("Cells").Value,
                    _ => string.IsNullOrWhiteSpace(w.TargetItemId)
                        ? TextManager.Get("xe.display.mode.bar").Fallback("Bar").Value
                        : ResolveItemName(w.TargetItemId)
                },
                XeDisplayWidgetType.StockChart => string.IsNullOrWhiteSpace(w.TargetItemId)
                    ? TextManager.Get("xe.display.w.chart").Fallback("Chart").Value
                    : ResolveItemName(w.TargetItemId),
                XeDisplayWidgetType.MachineStatus => w.TargetMachineId == 0
                    ? TextManager.Get("xe.display.w.machine").Fallback("Machine").Value
                    : (Entity.FindEntityByID(w.TargetMachineId) is Item m && !m.Removed ? m.Name : TextManager.Get("xe.display.w.machine").Fallback("Machine").Value),
                XeDisplayWidgetType.FaultList => TextManager.Get("xe.display.w.faults").Fallback("Faults").Value,
                XeDisplayWidgetType.RemoteSwitch => string.IsNullOrWhiteSpace(w.Text)
                    ? $"{TextManager.Get("xe.display.w.switch").Fallback("Switch").Value} {(w.SwitchChannel == 2 ? 2 : 1)}"
                    : w.Text,
                XeDisplayWidgetType.TextLabel => string.IsNullOrWhiteSpace(w.Text)
                    ? TextManager.Get("xe.display.w.text").Fallback("Text").Value
                    : w.Text,
                XeDisplayWidgetType.NetworkPerf => TextManager.Get("xe.display.w.perf").Fallback("Diag").Value,
                XeDisplayWidgetType.EnergyPool => TextManager.Get("xe.display.w.energy").Fallback("Energy").Value,
                _ => GetWidgetTypeDisplayName(w.Type)
            };
        }
    }
}
#endif
