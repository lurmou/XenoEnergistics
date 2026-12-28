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
        private static IReadOnlyList<XeDisplayWidgetType> PaletteOrder => XeDisplayWidgetRegistry.PaletteOrder;

        public ushort PanelId { get; }

        private readonly XeDisplayUndoStack _undoStack = new(20);
        private readonly XeDisplaySyncGuard _syncGuard = new();
        private XeDisplayConfig _working = new();
        private string _selectedWidgetId = string.Empty;
        private string _savedPickerQuery = string.Empty;
        private float _savedPickerScroll;
        private XeDisplayWidgetType _activeToolType = XeDisplayWidgetType.ItemStock;
        private bool _previewOnly;
        private int _lastSeenVersion = -1;
        private int _lastSeenCompRevision = -1;
        private int _gridCols = 1;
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
        private int _pressedEmptyCol = -1;
        private int _pressedEmptyRow = -1;
        private GUICustomComponent? _canvasView;

        private GUIFrame? _rootFrame;
        private GUITextBox? _titleBox;
        private GUITextBlock? _sizeBadge;
        private GUIButton? _undoBtn;
        private GUIButton? _redoBtn;
        private GUIButton? _previewBtn;
        private GUILayoutGroup? _paletteRow;
        private readonly List<(XeDisplayWidgetType Type, GUIButton Btn)> _paletteButtons = new();
        private GUIFrame? _canvasHost;
        private GUIFrame? _stagedTrayFrame;
        private GUILayoutGroup? _stagedTrayRow;
        private GUILayoutGroup? _inspectorHost;
        private GUITextBlock? _feedbackLabel;
        private GUIFrame? _templatesOverlay;
        private GUIListBox? _cloneList;
        private XeItemPickerHelper? _activePicker;
        private double _feedbackUntil;
        private bool _isEditingTitle;
        private bool _suppressTitleEvents;
        private bool _subscribedDirectory;

        public XeDisplayEditorUiBuilder(ushort panelId)
        {
            PanelId = panelId;
        }

        public void Build(GUIFrame rootFrame)
        {
            _rootFrame = rootFrame;
            XeUiKit.ClearContentPreservingDragHandle(rootFrame);
            _activePicker = null;
            _paletteButtons.Clear();
            _syncGuard.Clear();

            LoadInitialConfig();
            ResolveClusterDimensions();

            if (!_subscribedDirectory)
            {
                XeCommandBus.OnDisplayDirectoryReady += OnDirectoryReady;
                _subscribedDirectory = true;
            }

            var outer = XeUiKit.CreateVanillaPaddedBody(rootFrame, 0.014f);

            // 1. Focused Top Toolbar (Title + Cluster Badge + Templates/Clone + Undo/Redo + Preview + Pin-to-HUD)
            var topBarFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.082f), outer.RectTransform), style: "InnerFrameDark");
            var topBar = new GUILayoutGroup(new RectTransform(new Vector2(0.985f, 0.78f), topBarFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.008f
            };

            _titleBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(0.24f, 1f), topBar.RectTransform), _working.DisplayName ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true), _w =>
            {
                _w.OverflowClip = true;
                _w.ToolTip = TextManager.Get("xe.display.title.tooltip").Fallback("Optional title (leave blank to hide header bar)");
            });
            _titleBox.OnTextChanged += (_, text) =>
            {
                if (_suppressTitleEvents) { return true; }
                _isEditingTitle = true;
                _working.DisplayName = text ?? string.Empty;
                return true;
            };
            _titleBox.OnEnterPressed += (_, text) =>
            {
                CommitTitleBox(text);
                return true;
            };
            _titleBox.OnDeselected += (_, _) =>
            {
                if (_isEditingTitle)
                {
                    CommitTitleBox(_titleBox?.Text);
                }
            };

            _sizeBadge = new GUITextBlock(new RectTransform(new Vector2(0.11f, 1f), topBar.RectTransform), string.Empty, XeUiPalette.AccentTeal, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            XeUiKit.SmallButton(topBar, 0.16f, TextManager.Get("xe.display.templates.btn").Fallback("Templates / Copy").Value, OpenTemplatesModal);
            _undoBtn = XeUiKit.SmallButton(topBar, 0.085f, TextManager.Get("xe.display.undo").Fallback("Undo").Value, PerformUndo);
            _redoBtn = XeUiKit.SmallButton(topBar, 0.085f, TextManager.Get("xe.display.redo").Fallback("Redo").Value, PerformRedo);
            _previewBtn = XeUiKit.SmallButton(topBar, 0.135f, TextManager.Get("xe.display.preview.btn").Fallback("Preview").Value, TogglePreviewMode);
            XeUiKit.SmallButton(topBar, 0.145f, TextManager.Get("xe.display.pintohud.btn").Fallback("Pin -> HUD").Value, PinCurrentToHud);

            // 2. Main Split Body (Left: Palette + Canvas + Staged Tray | Right: Smart Inspector)
            var body = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.855f), outer.RectTransform), isHorizontal: true, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            var leftCol = new GUILayoutGroup(new RectTransform(new Vector2(0.56f, 1f), body.RectTransform), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };

            // 2a. Directly visible Widget Palette Strip above canvas
            var paletteFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.082f), leftCol.RectTransform), style: "InnerFrameDark");
            _paletteRow = new GUILayoutGroup(new RectTransform(new Vector2(0.985f, 0.80f), paletteFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.006f
            };
            float palBtnW = 1f / PaletteOrder.Count;
            for (int i = 0; i < PaletteOrder.Count; i++)
            {
                XeDisplayWidgetType pType = PaletteOrder[i];
                var btn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(palBtnW, 1f), _paletteRow.RectTransform), GetWidgetPaletteShortName(pType), Alignment.Center, "GUIButtonSmall"), _w =>
                {
                    _w.ToolTip = TextManager.GetWithVariable("xe.display.palette.tip", "%1", GetWidgetTypeDisplayName(pType))
                        .Fallback($"Add {GetWidgetTypeDisplayName(pType)}");
                    _w.OnClicked = (_, _) =>
                    {
                        OnPaletteClicked(pType);
                        return true;
                    };
                });
                btn.TextBlock.AutoScaleHorizontal = true;
                _paletteButtons.Add((pType, btn));
            }

            // 2b. WYSIWYG 9-Slice Bezel Canvas
            _canvasHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.905f), leftCol.RectTransform), style: "InnerFrameDark");
            _canvasView = new GUICustomComponent(new RectTransform(Vector2.One, _canvasHost.RectTransform), DrawCanvas, UpdateCanvas)
            {
                CanBeFocused = true
            };

            // 2c. Conditional Staged Overflow Tray (visible only when widgets are displaced by detaching tiles)
            _stagedTrayFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.088f), leftCol.RectTransform), style: "InnerFrameDark")
            {
                Visible = false,
                IgnoreLayoutGroups = true
            };
            _stagedTrayRow = new GUILayoutGroup(new RectTransform(new Vector2(0.98f, 0.80f), _stagedTrayFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = false,
                RelativeSpacing = 0.01f
            };

            var rightFrame = new GUIFrame(new RectTransform(new Vector2(0.426f, 1f), body.RectTransform), style: "InnerFrameDark");
            _inspectorHost = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.95f), rightFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            // 3. Feedback footer
            _feedbackLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.048f), outer.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            BuildTemplatesModal(rootFrame);
            RebuildAllViews();
        }

        private void BuildTemplatesModal(GUIFrame rootFrame)
        {
            _templatesOverlay = new GUIFrame(new RectTransform(new Vector2(0.68f, 0.74f), rootFrame.RectTransform, Anchor.Center), style: "GUIFrame")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };
            // Solid dark matte backing plate inside vanilla GUIFrame bezel so underlying canvas/inspector do not bleed through
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.972f), _templatesOverlay.RectTransform, Anchor.Center), null)
            {
                Color = XeUiPalette.PanelDark,
                CanBeFocused = false
            };

            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.93f, 0.91f), _templatesOverlay.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.025f
            };
            var hdr = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.10f), layout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.90f, 1f), hdr.RectTransform), TextManager.Get("xe.display.templates.title").Fallback("Layout Templates & Copy Existing Screen"), XeUiPalette.AccentTeal, GUIStyle.SubHeadingFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.82f, 0.82f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton"), _w =>
            {
                _w.OnClicked = (_, _) => { if (_templatesOverlay != null) _templatesOverlay.Visible = false; return true; };
            });

            var presetRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), layout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            (string Id, string Key, string Fallback)[] templates =
            {
                ("stock_wall", "xe.display.tpl.stock", "Stock Matrix"),
                ("bridge_overview", "xe.display.tpl.bridge", "Bridge Overview"),
                ("engineering_control", "xe.display.tpl.engineering", "Engineering"),
                ("clear", "xe.display.tpl.clear", "Clear All")
            };
            for (int i = 0; i < templates.Length; i++)
            {
                var tpl = templates[i];
                var tplBtn = XeUiKit.SmallButton(presetRow, 0.24f, TextManager.Get(tpl.Key).Fallback(tpl.Fallback).Value, () =>
                {
                    ApplyPresetTemplate(tpl.Id);
                    if (_templatesOverlay != null) { _templatesOverlay.Visible = false; }
                });
                if (tpl.Id == "clear")
                {
                    XeUiKit.ApplyDangerButtonStyle(tplBtn);
                }
            }

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), layout.RectTransform), TextManager.Get("xe.display.clone.title").Fallback("Or Copy Existing Screen:"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var cloneHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.68f), layout.RectTransform), "InnerFrameDark");
            _cloneList = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.96f), cloneHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.KeepSpaceForScrollBar = true;
                _w.Spacing = 3;
                _w.OnSelected = (_, userData) =>
                {
                    if (userData is XeDisplayDirectoryEntry entry)
                    {
                        ApplyClonedDirectoryEntry(entry);
                        if (_templatesOverlay != null) _templatesOverlay.Visible = false;
                    }
                    return true;
                };
            });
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

            if (GUI.KeyboardDispatcher.Subscriber == null)
            {
                if (PlayerInput.KeyDown(Keys.LeftControl) || PlayerInput.KeyDown(Keys.RightControl))
                {
                    if (PlayerInput.KeyHit(Keys.Z)) { PerformUndo(); }
                    else if (PlayerInput.KeyHit(Keys.Y)) { PerformRedo(); }
                }
                else if (PlayerInput.KeyHit(Keys.Delete) && FindSelectedWidget() is { } selToDelete)
                {
                    CommitEdit(cfg =>
                    {
                        cfg.Widgets.Remove(selToDelete);
                        _selectedWidgetId = string.Empty;
                    });
                }
            }

            SyncConfigFromMaster();
            _activePicker?.UpdateTick();
        }

        /// <summary>
        /// Synchronizes this editor instance with the cluster master panel's latest authoritative config
        /// and cluster dimensions, without polling keyboard hotkeys. Safe to call on panel selection (frame 0)
        /// as well as every HUD update tick so merged left/right panels always stay in sync.
        /// </summary>
        public void SyncConfigFromMaster()
        {
            int prevCols = _gridCols;
            int prevRows = _gridRows;
            ResolveClusterDimensions();
            bool dimensionsChanged = prevCols != _gridCols || prevRows != _gridRows;

            int curCompRev = GetCurrentComponentRevision();
            int curNetVer = Authority.IsClientOnly ? ClientMessenger.GetDisplayConfigVersion(PanelId) : _lastSeenVersion;
            bool configChanged = curCompRev != _lastSeenCompRevision ||
                                 (Authority.IsClientOnly && curNetVer != _lastSeenVersion);

            if (configChanged)
            {
                XeDisplayConfig? incoming = ReadCurrentComponentConfig(out int latestCompRev);
                int latestNetVer = ClientMessenger.GetDisplayConfigVersion(PanelId);
                if (incoming != null)
                {
                    string beforeJson = XeDisplayConfigCodec.Serialize(_working);
                    string incomingJson = XeDisplayConfigCodec.Serialize(incoming);
                    var decision = _syncGuard.EvaluateIncomingSync(beforeJson, incomingJson, Timing.TotalTime);
                    _lastSeenCompRevision = latestCompRev;
                    _lastSeenVersion = latestNetVer;

                    if (decision == XeDisplaySyncDecision.AdoptRemote)
                    {
                        _working = incoming;
                        if (!string.IsNullOrEmpty(_selectedWidgetId) && FindSelectedWidget() == null)
                        {
                            _selectedWidgetId = string.Empty;
                        }
                        _isEditingTitle = false;
                        _undoStack.Clear();
                        RebuildAllViews();
                        return;
                    }
                }
                else
                {
                    _lastSeenCompRevision = latestCompRev;
                    _lastSeenVersion = latestNetVer;
                }
            }

            if (dimensionsChanged)
            {
                bool shrank = _gridCols < prevCols || _gridRows < prevRows;
                if (shrank)
                {
                    XeDisplayLayoutHelper.ClampLayoutToGrid(_working, _gridCols, _gridRows);
                    if (Authority.IsServerAuthority)
                    {
                        XeCommandBus.RequestUpdateDisplayConfig(PanelId, _working.Clone(), Character.Controlled);
                        _lastSeenCompRevision = GetCurrentComponentRevision();
                    }
                }
                RebuildAllViews();
            }
        }

        public void SetFeedback(XeCommandResult result)
        {
            if (_feedbackLabel == null) { return; }
            _feedbackLabel.Text = TerminalViewModel.FormatFeedback(result);
            _feedbackLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
            _feedbackUntil = Timing.TotalTime + 3.5;

            if (Authority.IsClientOnly &&
                !result.Success &&
                (result.Code == XeResultCode.Unauthorized ||
                 result.Code == XeResultCode.PermissionDenied ||
                 result.Code == XeResultCode.OutOfRange ||
                 result.Code == XeResultCode.CharacterIncapacitated))
            {
                _syncGuard.Clear();
                LoadInitialConfig();
                RebuildAllViews();
            }
        }

        private XeDisplayConfig? ReadCurrentComponentConfig(out int compRevision)
        {
            if (Entity.FindEntityByID(PanelId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeDisplayPanelComponent>() is { } comp)
            {
                compRevision = comp.ConfigRevision;
                return comp.GetConfigSnapshot();
            }
            compRevision = _lastSeenCompRevision;
            return null;
        }

        private void CommitTitleBox(string? text)
        {
            _isEditingTitle = false;
            string next = (text ?? string.Empty).Trim();
            CommitEdit(c => c.DisplayName = next);
        }

        private void LoadInitialConfig()
        {
            if (Entity.FindEntityByID(PanelId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeDisplayPanelComponent>() is { } comp)
            {
                _working = comp.GetConfigSnapshot();
                _lastSeenCompRevision = comp.ConfigRevision;
            }
            _lastSeenVersion = ClientMessenger.GetDisplayConfigVersion(PanelId);
            if (!string.IsNullOrEmpty(_selectedWidgetId) && FindSelectedWidget() == null)
            {
                _selectedWidgetId = string.Empty;
            }
        }

        private int GetCurrentComponentRevision()
        {
            if (Entity.FindEntityByID(PanelId) is Item item &&
                !item.Removed &&
                item.GetComponent<XeDisplayPanelComponent>() is { } comp)
            {
                return comp.ConfigRevision;
            }
            return _lastSeenCompRevision;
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
                _gridCols = 1;
                _gridRows = 1;
            }
        }

        private void CommitEdit(Action<XeDisplayConfig> mutator, bool clampAndSave = true, bool rebuildInspector = true)
        {
            _undoStack.PushSnapshot(_working);
            mutator(_working);
            if (clampAndSave)
            {
                bool prevStandalone = _working.Standalone;
                int prevGroup = _working.MergeGroup;
                ResolveClusterDimensions();
                if (prevStandalone != _working.Standalone)
                {
                    var cluster = XeDisplayClusterManager.GetClusterForPanel(PanelId);
                    if (prevStandalone && cluster != null && cluster.MemberEntityIds.Count > 1)
                    {
                        _gridCols = 2;
                        _gridRows = 2;
                    }
                }
                XeDisplayLayoutHelper.ClampLayoutToGrid(_working, _gridCols, _gridRows);
                if (Authority.IsClientOnly)
                {
                    _syncGuard.RecordLocalCommit(XeDisplayConfigCodec.Serialize(_working), Timing.TotalTime);
                }
                XeCommandBus.RequestUpdateDisplayConfig(PanelId, _working.Clone(), Character.Controlled);
                if (!Authority.IsClientOnly)
                {
                    _lastSeenCompRevision = GetCurrentComponentRevision();
                }
            }
            ResolveClusterDimensions();
            if (rebuildInspector)
            {
                RebuildAllViews();
            }
            else
            {
                RefreshToolbarLabels();
                RebuildCanvas();
                RebuildStagedTray();
            }
        }

        private void PerformUndo()
        {
            var prev = _undoStack.Undo(_working);
            if (prev == null) { return; }
            _working = prev;
            XeDisplayLayoutHelper.ClampLayoutToGrid(_working, _gridCols, _gridRows);
            if (Authority.IsClientOnly)
            {
                _syncGuard.RecordLocalCommit(XeDisplayConfigCodec.Serialize(_working), Timing.TotalTime);
            }
            XeCommandBus.RequestUpdateDisplayConfig(PanelId, _working.Clone(), Character.Controlled);
            if (!Authority.IsClientOnly)
            {
                _lastSeenCompRevision = GetCurrentComponentRevision();
            }
            ResolveClusterDimensions();
            RebuildAllViews();
        }

        private void PerformRedo()
        {
            var next = _undoStack.Redo(_working);
            if (next == null) { return; }
            _working = next;
            XeDisplayLayoutHelper.ClampLayoutToGrid(_working, _gridCols, _gridRows);
            if (Authority.IsClientOnly)
            {
                _syncGuard.RecordLocalCommit(XeDisplayConfigCodec.Serialize(_working), Timing.TotalTime);
            }
            XeCommandBus.RequestUpdateDisplayConfig(PanelId, _working.Clone(), Character.Controlled);
            if (!Authority.IsClientOnly)
            {
                _lastSeenCompRevision = GetCurrentComponentRevision();
            }
            ResolveClusterDimensions();
            RebuildAllViews();
        }

        private void TogglePreviewMode()
        {
            _previewOnly = !_previewOnly;
            RefreshToolbarLabels();
        }

        private void PinCurrentToHud()
        {
            var sel = FindSelectedWidget();
            if (sel == null)
            {
                for (int i = 0; i < _working.Widgets.Count; i++)
                {
                    if (_working.Widgets[i] != null && !_working.Widgets[i].Staged)
                    {
                        sel = _working.Widgets[i];
                        break;
                    }
                }
            }
            sel ??= new XeDisplayWidgetConfig { Type = XeDisplayWidgetType.NetworkPerf };
            string pinnedCardId = XeHudOverlayController.PinWidgetFromDisplay(sel);
            if (!string.IsNullOrEmpty(pinnedCardId))
            {
                SetFeedback(XeCommandResult.Ok(1, "xe.hud.pinned.toast"));
            }
        }

        private void ApplyPresetTemplate(string templateId)
        {
            CommitEdit(cfg =>
            {
                XeDisplayTemplateHelper.ApplyTemplate(cfg, templateId, _gridCols, _gridRows);
                _selectedWidgetId = cfg.Widgets.Count > 0 ? cfg.Widgets[0].Id : string.Empty;
            });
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

        private void OpenTemplatesModal()
        {
            if (_templatesOverlay == null) { return; }
            _templatesOverlay.Visible = !_templatesOverlay.Visible;
            if (_templatesOverlay.Visible)
            {
                XeUiKit.FlushLayout(_templatesOverlay, commitVisible: true);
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
                new GUITextBlock(new RectTransform(new Point(rowW, 28), _cloneList.Content.RectTransform, isFixedSize: true), TextManager.Get("xe.display.clone.empty").Fallback("No configured displays found on sub"), GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.Center)
                {
                    CanBeFocused = false
                };
                XeUiKit.FlushListBox(_cloneList, 0f);
                return;
            }

            ItemPrefab? panelPrefab = null;
            ItemPrefab? vanillaDispPrefab = null;
            if (ItemPrefab.Prefabs != null)
            {
                ItemPrefab.Prefabs.TryGet(new Identifier("xe_display_panel"), out panelPrefab);
                ItemPrefab.Prefabs.TryGet(new Identifier("textdisplay"), out vanillaDispPrefab);
            }

            int rowH = Math.Max(34, GUI.IntScale(36f));
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var rowFrame = new GUIFrame(new RectTransform(new Point(rowW, rowH), _cloneList.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                {
                    Color = XeUiPalette.BorderSubtle,
                    UserData = e
                };
                var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.84f), rowFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.02f
                };

                var iconPrefab = e.IsVanillaDisplay ? vanillaDispPrefab : panelPrefab;
                var sprite = iconPrefab?.InventoryIcon ?? iconPrefab?.Sprite;
                if (sprite != null)
                {
                    Color spClr = iconPrefab!.InventoryIcon != null ? iconPrefab.InventoryIconColor : iconPrefab.SpriteColor;
                    new GUIImage(new RectTransform(new Vector2(0.84f, 0.84f), rowLayout.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                    {
                        Color = spClr,
                        CanBeFocused = false
                    };
                }

                new GUITextBlock(
                    new RectTransform(new Vector2(0.56f, 1f), rowLayout.RectTransform),
                    e.Label,
                    e.IsVanillaDisplay ? Color.LightCyan : GUIStyle.TextColorBright,
                    GUIStyle.SmallFont,
                    Alignment.CenterLeft)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };

                new GUITextBlock(
                    new RectTransform(new Vector2(0.32f, 1f), rowLayout.RectTransform),
                    e.Summary ?? string.Empty,
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.CenterRight)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }
            XeUiKit.FlushListBox(_cloneList, 0f);
        }

        private void ApplyClonedDirectoryEntry(XeDisplayDirectoryEntry entry)
        {
            if (entry.IsVanillaDisplay)
            {
                var b = XeVanillaDisplayCodec.DeserializeBinding(entry.PayloadJson);
                if (string.IsNullOrWhiteSpace(b.TargetItemId)) { return; }
                if (!XeDisplayLayoutHelper.TryFindFirstEmptyCell(_working, _gridCols, _gridRows, 1, 1, out int c, out int r))
                {
                    SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
                    return;
                }

                CommitEdit(cfg =>
                {
                    var widget = new XeDisplayWidgetConfig
                    {
                        Id = Guid.NewGuid().ToString("N")[..8],
                        Type = XeDisplayWidgetType.ItemStock,
                        TargetItemId = b.TargetItemId,
                        OnlyCountUsable = b.OnlyCountUsable,
                        Threshold = b.LowThreshold,
                        Col = c,
                        Row = r,
                        ColSpan = 1,
                        RowSpan = 1,
                        Staged = false
                    };
                    cfg.Widgets.Add(widget);
                    _selectedWidgetId = widget.Id;
                });
                return;
            }

            CommitEdit(cfg =>
            {
                var src = XeDisplayConfigCodec.Deserialize(entry.PayloadJson);
                var cloned = XeDisplayLayoutHelper.CloneConfig(src, keepStandaloneAndGroup: false);
                cfg.Widgets = cloned.Widgets;
                if (!string.IsNullOrWhiteSpace(cloned.DisplayName))
                {
                    cfg.DisplayName = cloned.DisplayName;
                }
                _selectedWidgetId = cfg.Widgets.Count > 0 ? cfg.Widgets[0].Id : string.Empty;
            });
        }

        private void OnPaletteClicked(XeDisplayWidgetType type)
        {
            _activeToolType = type;
            if (XeDisplayLayoutHelper.TryFindFirstEmptyCell(_working, _gridCols, _gridRows, 1, 1, out int c, out int r))
            {
                AddWidgetAtCell(type, c, r);
            }
            else
            {
                RefreshToolbarLabels();
                SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
            }
        }

        private void AddWidgetAtCell(XeDisplayWidgetType type, int col, int row)
        {
            CommitEdit(cfg =>
            {
                var added = new XeDisplayWidgetConfig
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Type = type,
                    Col = col,
                    Row = row,
                    ColSpan = 1,
                    RowSpan = 1,
                    Staged = false,
                    OnlyCountUsable = true,
                    Threshold = 0
                };
                cfg.Widgets.Add(added);
                _selectedWidgetId = added.Id;
            });
        }

        private void RebuildAllViews()
        {
            RefreshToolbarLabels();
            RebuildCanvas();
            RebuildStagedTray();
            RebuildInspector();
        }

        private void RefreshToolbarLabels()
        {
            if (!_isEditingTitle && _titleBox != null && _titleBox.Text != (_working.DisplayName ?? string.Empty))
            {
                _suppressTitleEvents = true;
                try
                {
                    _titleBox.Text = _working.DisplayName ?? string.Empty;
                }
                finally
                {
                    _suppressTitleEvents = false;
                }
            }
            if (_sizeBadge != null)
            {
                int totalTiles = Math.Max(1, _tilesWide * _tilesHigh);
                _sizeBadge.Text = TextManager.GetWithVariables("xe.display.sizebadge", ("%1", $"{_tilesWide}x{_tilesHigh}"), ("%2", totalTiles.ToString()))
                    .Fallback($"{_tilesWide}x{_tilesHigh} ({totalTiles})").Value;
            }
            if (_undoBtn != null) _undoBtn.Enabled = _undoStack.CanUndo;
            if (_redoBtn != null) _redoBtn.Enabled = _undoStack.CanRedo;
            if (_previewBtn != null)
            {
                _previewBtn.Selected = _previewOnly;
                _previewBtn.TextColor = _previewOnly ? XeUiPalette.StatusGreen : GUIStyle.TextColorNormal;
            }
            for (int i = 0; i < _paletteButtons.Count; i++)
            {
                var (t, btn) = _paletteButtons[i];
                bool active = t == _activeToolType;
                btn.Selected = active;
                btn.TextColor = active ? Color.Cyan : GUIStyle.TextColorNormal;
            }
        }
    }
}
#endif
