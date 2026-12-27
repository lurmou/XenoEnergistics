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
    /// <summary>
    /// WYSIWYG 1x1 modular wall-screen layout workbench:
    /// visible widget palette, 9-slice vanilla-gunmetal bezel canvas with tile seam indicators,
    /// drag-to-move/swap, bottom-right resize grip + W/H/Fill stepper, quick-delete corner button,
    /// staged overflow tray, adaptive layout templates + clone picker, and direct Pin-to-HUD integration.
    /// </summary>
    public sealed class XeDisplayEditorUiBuilder
    {
        private static readonly XeDisplayWidgetType[] PaletteOrder =
        {
            XeDisplayWidgetType.ItemStock,
            XeDisplayWidgetType.ProgressBar,
            XeDisplayWidgetType.StockChart,
            XeDisplayWidgetType.EnergyPool,
            XeDisplayWidgetType.FaultList,
            XeDisplayWidgetType.MachineStatus,
            XeDisplayWidgetType.RemoteSwitch,
            XeDisplayWidgetType.NetworkPerf,
            XeDisplayWidgetType.TextLabel
        };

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

            _titleBox = new GUITextBox(new RectTransform(new Vector2(0.24f, 1f), topBar.RectTransform), _working.DisplayName ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.display.title.tooltip").Fallback("Optional title (leave blank to hide header bar)")
            };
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
            float palBtnW = 1f / PaletteOrder.Length;
            for (int i = 0; i < PaletteOrder.Length; i++)
            {
                XeDisplayWidgetType pType = PaletteOrder[i];
                var btn = new GUIButton(new RectTransform(new Vector2(palBtnW, 1f), _paletteRow.RectTransform), GetWidgetPaletteShortName(pType), Alignment.Center, "GUIButtonSmall")
                {
                    ToolTip = TextManager.GetWithVariable("xe.display.palette.tip", "%1", GetWidgetTypeDisplayName(pType))
                        .Fallback($"Add {GetWidgetTypeDisplayName(pType)}"),
                    OnClicked = (_, _) =>
                    {
                        OnPaletteClicked(pType);
                        return true;
                    }
                };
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
            new GUIButton(new RectTransform(new Vector2(0.82f, 0.82f), hdr.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton")
            {
                OnClicked = (_, _) => { if (_templatesOverlay != null) _templatesOverlay.Visible = false; return true; }
            };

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
            _cloneList = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.96f), cloneHost.RectTransform, Anchor.Center), isHorizontal: false)
            {
                ScrollBarVisible = true,
                KeepSpaceForScrollBar = true,
                Spacing = 3,
                OnSelected = (_, userData) =>
                {
                    if (userData is XeDisplayDirectoryEntry entry)
                    {
                        ApplyClonedDirectoryEntry(entry);
                        if (_templatesOverlay != null) _templatesOverlay.Visible = false;
                    }
                    return true;
                }
            };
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
                var chip = new GUIButton(new RectTransform(new Vector2(chipW, 1f), _stagedTrayRow.RectTransform), lbl, Alignment.Center, "GUIButtonSmall")
                {
                    TextColor = Color.LightCyan,
                    OnClicked = (_, _) =>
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
                    }
                };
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
            GUI.DrawRectangle(sb, rect, new Color(10, 14, 14, 245), isFilled: true);
            Color gridLineClr = new Color(34, 46, 44, 46);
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
                        Color emptyBg = hoverEmpty ? new Color(26, 42, 40, 155) : new Color(13, 18, 18, 175);
                        Color emptyBorder = hoverEmpty ? new Color(236, 186, 72, 200) : borderClr * 0.35f;
                        XeDisplayChrome.DrawCellPanel(sb, new Vector2(cellBox.X, cellBox.Y), new Vector2(cellBox.Width, cellBox.Height), emptyBg, emptyBorder, 0.055f);

                        string addCue = $"+ {GetWidgetPaletteShortName(_activeToolType)}";
                        Vector2 gSz = GUIStyle.SmallFont.MeasureString(addCue);
                        string drawCue = gSz.X <= cellBox.Width - 8 ? addCue : "+";
                        Vector2 dSz = GUIStyle.SmallFont.MeasureString(drawCue);
                        GUIStyle.SmallFont.DrawString(sb, drawCue, new Vector2(cellBox.Center.X - dSz.X * 0.5f, cellBox.Center.Y - dSz.Y * 0.5f), hoverEmpty ? new Color(236, 186, 72, 235) : GUIStyle.TextColorDim);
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
                        XeDisplayChrome.DrawRectBorder(sb, new Vector2(box.X, box.Y), new Vector2(box.Width, box.Height), new Color(236, 186, 72, 235), 2f, 0.044f);
                    }
                    else
                    {
                        XeDisplayChrome.DrawRectBorder(sb, new Vector2(box.X, box.Y), new Vector2(box.Width, box.Height), borderClr * 0.90f, 1f, 0.044f);
                    }
                }

                if (isSel)
                {
                    bool gripHot = GetWidgetResizeGripRect(box).Contains(mouse);
                    Color gripClr = gripHot ? Color.Cyan : new Color(236, 186, 72, 220);
                    GUI.DrawLine(sb, new Vector2(box.Right - 9, box.Bottom - 2), new Vector2(box.Right - 2, box.Bottom - 9), gripClr, width: 1.8f);
                    GUI.DrawLine(sb, new Vector2(box.Right - 5, box.Bottom - 2), new Vector2(box.Right - 2, box.Bottom - 5), gripClr, width: 1.8f);
                }
            }

            // Bottom Signal Bus Status Strip (S1 / S2)
            var sigBarRect = new Rectangle(rect.X + 10, rect.Bottom - 26, Math.Max(40, rect.Width - 20), 20);
            XeDisplayChrome.DrawCellPanel(sb, new Vector2(sigBarRect.X, sigBarRect.Y), new Vector2(sigBarRect.Width, sigBarRect.Height), new Color(13, 18, 18, 225), borderClr * 0.55f, 0.06f);
            string s1Desc = DescribeSignalBinding(1);
            string s2Desc = DescribeSignalBinding(2);
            bool s1Active = !string.Equals(s1Desc, "-", StringComparison.Ordinal);
            bool s2Active = !string.Equals(s2Desc, "-", StringComparison.Ordinal);
            XeDisplayChrome.DrawIndicatorDot(sb, new Vector2(sigBarRect.X + 11f, sigBarRect.Center.Y), 3.0f, s1Active ? new Color(236, 186, 72, 255) : GUIStyle.TextColorDim, 0.04f);
            GUIStyle.SmallFont.DrawString(sb, $"S1: {s1Desc}", new Vector2(sigBarRect.X + 20f, sigBarRect.Center.Y - GUIStyle.SmallFont.LineHeight * 0.5f), s1Active ? new Color(236, 186, 72, 255) * 0.94f : GUIStyle.TextColorDim);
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

        private static string GetWidgetPaletteShortName(XeDisplayWidgetType type) => type switch
        {
            XeDisplayWidgetType.ItemStock => TextManager.Get("xe.display.w.stock.short").Fallback("Stock").Value,
            XeDisplayWidgetType.ProgressBar => TextManager.Get("xe.display.w.bar.short").Fallback("Bar").Value,
            XeDisplayWidgetType.StockChart => TextManager.Get("xe.display.w.chart.short").Fallback("Chart").Value,
            XeDisplayWidgetType.EnergyPool => TextManager.Get("xe.display.w.energy.short").Fallback("Energy").Value,
            XeDisplayWidgetType.FaultList => TextManager.Get("xe.display.w.faults.short").Fallback("Fault").Value,
            XeDisplayWidgetType.MachineStatus => TextManager.Get("xe.display.w.machine.short").Fallback("Mach").Value,
            XeDisplayWidgetType.RemoteSwitch => TextManager.Get("xe.display.w.switch.short").Fallback("Switch").Value,
            XeDisplayWidgetType.NetworkPerf => TextManager.Get("xe.display.w.perf.short").Fallback("Diag").Value,
            XeDisplayWidgetType.TextLabel => TextManager.Get("xe.display.w.text.short").Fallback("Text").Value,
            _ => type.ToString()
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

        private void OnEmptyCellClicked(int col, int row)
        {
            AddWidgetAtCell(_activeToolType, col, row);
        }

        private void RebuildInspector()
        {
            if (_inspectorHost == null) { return; }
            if (_activePicker != null)
            {
                _savedPickerQuery = _activePicker.CurrentQuery;
                _savedPickerScroll = _activePicker.CurrentScroll;
            }
            _inspectorHost.ClearChildren();
            _activePicker = null;

            var w = FindSelectedWidget();
            if (w == null)
            {
                BuildScreenMergeInspector();
                return;
            }

            string widgetId = w.Id;

            // Row 1: Widget Type dropdown + Copy + Screen Back + Delete
            var hdrRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.075f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.012f
            };
            var typeDrop = XeUiKit.CreateDropDown(new RectTransform(new Vector2(0.50f, 1f), hdrRow.RectTransform), elementCount: 9);
            foreach (XeDisplayWidgetType t in Enum.GetValues<XeDisplayWidgetType>())
            {
                typeDrop.AddItem(GetWidgetTypeDisplayName(t), t);
            }
            typeDrop.SelectItem(w.Type);
            typeDrop.OnSelected = (_, userData) =>
            {
                var cur = FindWidgetById(_working, widgetId);
                if (cur != null && userData is XeDisplayWidgetType nt && nt != cur.Type)
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null) { target.Type = nt; }
                    });
                }
                return true;
            };

            XeUiKit.SmallButton(hdrRow, 0.16f, TextManager.Get("xe.display.mode.copy").Fallback("Copy").Value, () =>
            {
                if (XeDisplayLayoutHelper.TryFindFirstEmptyCell(_working, _gridCols, _gridRows, 1, 1, out int c, out int r))
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target == null) { return; }
                        var dup = target.Clone(preserveId: false);
                        dup.Col = c;
                        dup.Row = r;
                        dup.ColSpan = 1;
                        dup.RowSpan = 1;
                        dup.Staged = false;
                        cfg.Widgets.Add(dup);
                        _selectedWidgetId = dup.Id;
                    });
                }
                else
                {
                    SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
                }
            }, false);

            XeUiKit.SmallButton(hdrRow, 0.16f, TextManager.Get("xe.display.mode.back").Fallback("Screen").Value, () =>
            {
                _selectedWidgetId = string.Empty;
                RebuildInspector();
            }, false);

            var delBtn = new GUIButton(new RectTransform(new Vector2(0.15f, 1f), hdrRow.RectTransform), TextManager.Get("xe.display.mode.del").Fallback("Del"), Alignment.Center, "GUIButtonSmall")
            {
                TextColor = GUIStyle.Red,
                OnClicked = (_, _) =>
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null) { cfg.Widgets.Remove(target); }
                        _selectedWidgetId = string.Empty;
                    });
                    return true;
                }
            };
            delBtn.TextBlock.AutoScaleHorizontal = true;

            // Row 2: Explicit Span / Fill Stepper Controls
            var spanRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.068f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };
            XeUiKit.SmallButton(spanRow, 0.13f, "W-", () =>
            {
                var cur = FindWidgetById(_working, widgetId);
                if (cur != null && cur.ColSpan > 1)
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null) { target.ColSpan = Math.Max(1, target.ColSpan - 1); }
                    });
                }
            }, false);
            XeUiKit.SmallButton(spanRow, 0.13f, "W+", () =>
            {
                var cur = FindWidgetById(_working, widgetId);
                if (cur != null && XeDisplayLayoutHelper.CanPlace(_working, _gridCols, _gridRows, cur.Id, cur.Col, cur.Row, cur.ColSpan + 1, cur.RowSpan))
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null) { target.ColSpan++; }
                    });
                }
                else
                {
                    SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
                }
            }, false);
            new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), spanRow.RectTransform), $"{w.ColSpan}x{w.RowSpan}", Color.LightCyan, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            XeUiKit.SmallButton(spanRow, 0.13f, "H-", () =>
            {
                var cur = FindWidgetById(_working, widgetId);
                if (cur != null && cur.RowSpan > 1)
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null) { target.RowSpan = Math.Max(1, target.RowSpan - 1); }
                    });
                }
            }, false);
            XeUiKit.SmallButton(spanRow, 0.13f, "H+", () =>
            {
                var cur = FindWidgetById(_working, widgetId);
                if (cur != null && XeDisplayLayoutHelper.CanPlace(_working, _gridCols, _gridRows, cur.Id, cur.Col, cur.Row, cur.ColSpan, cur.RowSpan + 1))
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null) { target.RowSpan++; }
                    });
                }
                else
                {
                    SetFeedback(XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.display.canvas.blocked"));
                }
            }, false);
            XeUiKit.SmallButton(spanRow, 0.25f, TextManager.Get("xe.display.span.fill").Fallback("Fill").Value, () =>
            {
                var probeCfg = _working.Clone();
                var probeTarget = FindWidgetById(probeCfg, widgetId);
                if (probeTarget != null && XeDisplayTemplateHelper.TryExpandToMax(probeCfg, probeTarget, _gridCols, _gridRows))
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null)
                        {
                            XeDisplayTemplateHelper.TryExpandToMax(cfg, target, _gridCols, _gridRows);
                        }
                    });
                }
            }, false);

            // Type-specific settings
            switch (w.Type)
            {
                case XeDisplayWidgetType.ItemStock:
                case XeDisplayWidgetType.StockChart:
                case XeDisplayWidgetType.ProgressBar:
                {
                    if (w.Type == XeDisplayWidgetType.ProgressBar)
                    {
                        var pmRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.068f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };
                        XeUiKit.SmallButton(pmRow, 0.34f, TextManager.Get("xe.display.pm.item").Fallback("Item Goal").Value, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.ProgressMode = XeProgressMode.ItemTarget; }), w.ProgressMode == XeProgressMode.ItemTarget, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(pmRow, 0.33f, TextManager.Get("xe.display.pm.slots").Fallback("Grid Slots").Value, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.ProgressMode = XeProgressMode.GridSlotUsage; }), w.ProgressMode == XeProgressMode.GridSlotUsage, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(pmRow, 0.33f, TextManager.Get("xe.display.pm.cells").Fallback("Cell Bytes").Value, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.ProgressMode = XeProgressMode.VirtualDriveUsage; }), w.ProgressMode == XeProgressMode.VirtualDriveUsage, activeTextColor: Color.Cyan);
                    }
                    else if (w.Type == XeDisplayWidgetType.StockChart)
                    {
                        var cmRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.068f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.02f };
                        XeUiKit.SmallButton(cmRow, 0.50f, TextManager.Get("xe.display.cm.history").Fallback("Stock History").Value, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.ChartMode = XeChartMode.StockHistory; }), w.ChartMode == XeChartMode.StockHistory, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(cmRow, 0.50f, TextManager.Get("xe.display.cm.throughput").Fallback("Throughput /min").Value, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.ChartMode = XeChartMode.ThroughputPerMin; }), w.ChartMode == XeChartMode.ThroughputPerMin, activeTextColor: Color.Cyan);
                    }

                    bool needsItemPicker = w.Type != XeDisplayWidgetType.ProgressBar || w.ProgressMode == XeProgressMode.ItemTarget;
                    if (needsItemPicker)
                    {
                        bool supportsSignalOut = w.Type == XeDisplayWidgetType.ItemStock ||
                                                 (w.Type == XeDisplayWidgetType.ProgressBar && w.ProgressMode == XeProgressMode.ItemTarget);
                        float pickerHeight = supportsSignalOut
                            ? (w.Type == XeDisplayWidgetType.ProgressBar ? 0.45f : 0.49f)
                            : 0.62f;
                        _activePicker = new XeItemPickerHelper(PanelId, id =>
                        {
                            if (_activePicker != null)
                            {
                                _savedPickerQuery = _activePicker.CurrentQuery;
                                _savedPickerScroll = _activePicker.CurrentScroll;
                            }
                            CommitEdit(cfg =>
                            {
                                var target = FindWidgetById(cfg, widgetId);
                                if (target != null) { target.TargetItemId = id; }
                            }, clampAndSave: true, rebuildInspector: false);
                        });
                        _activePicker.Build(_inspectorHost, pickerHeight, w.TargetItemId, _savedPickerQuery, _savedPickerScroll);

                        var optFrame = new GUIFrame(new RectTransform(new Vector2(1f, supportsSignalOut ? 0.21f : 0.095f), _inspectorHost.RectTransform), "InnerFrameDark");
                        var optCol = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), optFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter) { Stretch = true, RelativeSpacing = 0.08f };
                        var optRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, supportsSignalOut ? 0.46f : 1f), optCol.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };
                        XeUiKit.SmallButton(optRow, 0.26f, w.OnlyCountUsable ? TextManager.Get("xe.emitter.usableonly").Fallback("Usable").Value : TextManager.Get("xe.display.allitems").Fallback("All").Value,
                            () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.OnlyCountUsable = !target.OnlyCountUsable; }), w.OnlyCountUsable);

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
                        XeUiKit.SmallButton(optRow, 0.13f, "-10", () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target == null) return; if (isTargetGoal) target.TargetCount = Math.Max(1, target.TargetCount - 10); else target.Threshold = Math.Max(0, target.Threshold - 10); }), false);
                        XeUiKit.SmallButton(optRow, 0.12f, "-1", () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target == null) return; if (isTargetGoal) target.TargetCount = Math.Max(1, target.TargetCount - 1); else target.Threshold = Math.Max(0, target.Threshold - 1); }), false);
                        XeUiKit.SmallButton(optRow, 0.12f, "+1", () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target == null) return; if (isTargetGoal) target.TargetCount += 1; else target.Threshold += 1; }), false);
                        XeUiKit.SmallButton(optRow, 0.14f, "+10", () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target == null) return; if (isTargetGoal) target.TargetCount += 10; else target.Threshold += 10; }), false);

                        if (supportsSignalOut)
                        {
                            var sigRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.46f), optCol.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.01f };
                            string sigChLabel = w.SignalOutputChannel > 0
                                ? TextManager.GetWithVariable("xe.display.sig.ch", "%1", w.SignalOutputChannel.ToString()).Fallback($"Out {w.SignalOutputChannel}").Value
                                : TextManager.Get("xe.display.sig.off").Fallback("Sig: Off").Value;
                            XeUiKit.SmallButton(sigRow, 0.28f, sigChLabel, () => CommitEdit(cfg =>
                            {
                                var target = FindWidgetById(cfg, widgetId);
                                if (target == null) { return; }
                                int next = (target.SignalOutputChannel + 1) % 3;
                                target.SignalOutputChannel = next;
                                if (next > 0)
                                {
                                    for (int i = 0; i < cfg.Widgets.Count; i++)
                                    {
                                        if (!ReferenceEquals(cfg.Widgets[i], target) && cfg.Widgets[i].SignalOutputChannel == next)
                                        {
                                            cfg.Widgets[i].SignalOutputChannel = 0;
                                        }
                                    }
                                }
                            }), w.SignalOutputChannel > 0);

                            if (w.SignalOutputChannel > 0)
                            {
                                XeUiKit.SmallButton(sigRow, 0.24f, TextManager.Get("xe.emitter.mode.below").Fallback("< Warn").Value,
                                    () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.SignalOutputMode = XeEmitterOutputMode.BelowThreshold; }), w.SignalOutputMode == XeEmitterOutputMode.BelowThreshold);
                                XeUiKit.SmallButton(sigRow, 0.24f, TextManager.Get("xe.emitter.mode.above").Fallback(">= Warn").Value,
                                    () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.SignalOutputMode = XeEmitterOutputMode.AboveOrEqual; }), w.SignalOutputMode == XeEmitterOutputMode.AboveOrEqual);
                                XeUiKit.SmallButton(sigRow, 0.24f, TextManager.Get("xe.emitter.mode.exact").Fallback("Count").Value,
                                    () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.SignalOutputMode = XeEmitterOutputMode.ExactCount; }), w.SignalOutputMode == XeEmitterOutputMode.ExactCount);
                            }
                        }
                    }
                    break;
                }
                case XeDisplayWidgetType.MachineStatus:
                {
                    var mHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.74f), _inspectorHost.RectTransform), "InnerFrameDark");
                    var mList = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.96f), mHost.RectTransform, Anchor.Center), isHorizontal: false)
                    {
                        ScrollBarVisible = true,
                        KeepSpaceForScrollBar = true,
                        Spacing = 3,
                        OnSelected = (_, userData) =>
                        {
                            if (userData is ushort mId)
                            {
                                CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.TargetMachineId = mId; });
                            }
                            return true;
                        }
                    };
                    int rw = Math.Max(160, mList.Content.Rect.Width - 2);
                    int rh = Math.Max(32, GUI.IntScale(34f));

                    ItemPrefab? reactorPrefab = null;
                    ItemPrefab.Prefabs?.TryGet(new Identifier("reactor1"), out reactorPrefab);
                    var autoRow = XeUiKit.CreateItemRow(
                        mList.Content.RectTransform,
                        rw,
                        rh,
                        reactorPrefab,
                        TextManager.Get("xe.display.machine.autoreactor").Fallback("Auto Primary Reactor (#0)").Value,
                        w.TargetMachineId == 0 ? GUIStyle.Yellow : Color.LightCyan,
                        "#0",
                        GUIStyle.TextColorDim,
                        (ushort)0,
                        selected: w.TargetMachineId == 0);
                    autoRow.Color = XeUiPalette.BorderSubtle;

                    var panelItem = Entity.FindEntityByID(PanelId) as Item;
                    var sub = panelItem?.Submarine;
                    if (Item.ItemList != null)
                    {
                        for (int i = 0; i < Item.ItemList.Count; i++)
                        {
                            var cand = Item.ItemList[i];
                            if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(cand) || cand!.Submarine != sub) { continue; }
                            if (cand.GetComponent<Reactor>() == null &&
                                cand.GetComponent<Fabricator>() == null &&
                                !Barotrauma.Items.Components.XeLinkerComponent.IsVanillaDeconstructor(cand) &&
                                cand.GetComponent<Pump>() == null)
                            {
                                continue;
                            }
                            string room = XeSubmarineMinimapWidget.ResolveHullRoomName(cand.CurrentHull);
                            bool isSel = w.TargetMachineId == cand.ID;
                            var mRow = XeUiKit.CreateItemRow(
                                mList.Content.RectTransform,
                                rw,
                                rh,
                                cand.Prefab,
                                cand.Name,
                                isSel ? GUIStyle.Yellow : GUIStyle.TextColorBright,
                                room,
                                GUIStyle.TextColorDim,
                                cand.ID,
                                selected: isSel);
                            mRow.Color = XeUiPalette.BorderSubtle;
                        }
                        XeUiKit.FlushListBox(mList, 0f);
                    }
                    break;
                }
                case XeDisplayWidgetType.FaultList:
                {
                    var fHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.74f), _inspectorHost.RectTransform), "InnerFrameDark");
                    var fList = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.96f), fHost.RectTransform, Anchor.Center), isHorizontal: false)
                    {
                        ScrollBarVisible = true,
                        KeepSpaceForScrollBar = true,
                        Spacing = 3,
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
                    var snap = ResolveSnapshot();
                    var faults = snap?.Faults ?? XeDisplayTelemetryService.ScanSubmarineFaults(panelItem?.Submarine, 8);
                    int rw = Math.Max(160, fList.Content.Rect.Width - 2);
                    if (faults.Count == 0)
                    {
                        new GUITextBlock(new RectTransform(new Point(rw, 28), fList.Content.RectTransform, isFixedSize: true), TextManager.Get("xe.display.faults.none").Fallback("All submarine systems healthy"), GUIStyle.Green, GUIStyle.SmallFont, Alignment.Center)
                        {
                            CanBeFocused = false
                        };
                    }
                    else
                    {
                        int rh = Math.Max(38, GUI.IntScale(40f));
                        for (int i = 0; i < faults.Count; i++)
                        {
                            var f = faults[i];
                            var faultItem = f.EntityId != 0 ? Entity.FindEntityByID(f.EntityId) as Item : null;
                            string room = faultItem?.CurrentHull != null
                                ? XeSubmarineMinimapWidget.ResolveHullRoomName(faultItem.CurrentHull)
                                : (string.IsNullOrEmpty(f.RoomName)
                                    ? string.Empty
                                    : (f.RoomName.StartsWith("roomname.", StringComparison.OrdinalIgnoreCase)
                                        ? TextManager.Get(f.RoomName).Fallback(f.RoomName).Value
                                        : f.RoomName));
                            string reason = TextManager.Get(f.ReasonKey).Fallback(f.ReasonKey).Value;
                            Color sevClr = f.IsCritical ? GUIStyle.Red : GUIStyle.Orange;

                            var card = new GUIFrame(new RectTransform(new Point(rw, rh), fList.Content.RectTransform, isFixedSize: true), "ListBoxElement")
                            {
                                Color = XeUiPalette.BorderSubtle,
                                UserData = f
                            };
                            var cardRow = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), card.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.02f
                            };

                            var sprite = faultItem?.Prefab?.InventoryIcon ?? faultItem?.Prefab?.Sprite;
                            if (sprite != null)
                            {
                                Color spClr = faultItem!.Prefab.InventoryIcon != null ? faultItem.Prefab.InventoryIconColor : faultItem.Prefab.SpriteColor;
                                new GUIImage(new RectTransform(new Vector2(0.78f, 0.78f), cardRow.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight), sprite, scaleToFit: true)
                                {
                                    Color = spClr,
                                    CanBeFocused = false
                                };
                            }

                            var stack = new GUILayoutGroup(new RectTransform(new Vector2(0.84f, 1f), cardRow.RectTransform), isHorizontal: false, Anchor.TopLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.06f
                            };
                            var topLine = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.56f), stack.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.02f
                            };
                            string titleText = string.IsNullOrEmpty(room) ? f.Name : $"{f.Name}  {room}";
                            new GUITextBlock(new RectTransform(new Vector2(0.66f, 1f), topLine.RectTransform), titleText, sevClr, GUIStyle.SmallFont, Alignment.CenterLeft)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                            new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), topLine.RectTransform), reason, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterRight)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };

                            var barLine = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.38f), stack.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                            {
                                Stretch = true,
                                RelativeSpacing = 0.02f
                            };
                            new GUIProgressBar(new RectTransform(new Vector2(0.78f, 0.88f), barLine.RectTransform, Anchor.CenterLeft), Math.Clamp(f.ConditionPct / 100f, 0f, 1f), sevClr)
                            {
                                CanBeFocused = false
                            };
                            new GUITextBlock(new RectTransform(new Vector2(0.20f, 1f), barLine.RectTransform), $"{f.ConditionPct:0}%", sevClr, GUIStyle.SmallFont, Alignment.CenterRight)
                            {
                                Padding = Vector4.Zero,
                                AutoScaleHorizontal = true,
                                CanBeFocused = false
                            };
                        }
                        XeUiKit.FlushListBox(fList, 0f);
                    }
                    break;
                }
                case XeDisplayWidgetType.RemoteSwitch:
                {
                    var chRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.02f };
                    XeUiKit.SmallButton(chRow, 0.34f, TextManager.GetWithVariable("xe.display.sig.ch", "%1", "1").Fallback("Signal Out 1").Value, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.SwitchChannel = 1; }), w.SwitchChannel != 2, activeTextColor: Color.Cyan);
                    XeUiKit.SmallButton(chRow, 0.34f, TextManager.GetWithVariable("xe.display.sig.ch", "%1", "2").Fallback("Signal Out 2").Value, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.SwitchChannel = 2; }), w.SwitchChannel == 2, activeTextColor: Color.Cyan);
                    string stateText = w.SwitchState
                        ? TextManager.Get("xe.display.state.on").Fallback("STATE: ON").Value
                        : TextManager.Get("xe.display.state.off").Fallback("STATE: OFF").Value;
                    XeUiKit.SmallButton(chRow, 0.32f, stateText, () =>
                    {
                        var cur = FindWidgetById(_working, widgetId);
                        int ch = cur != null ? cur.SwitchChannel : 1;
                        XeCommandBus.RequestToggleDisplaySwitch(PanelId, ch, null, Character.Controlled);
                        if (!Authority.IsClientOnly)
                        {
                            LoadInitialConfig();
                            RebuildAllViews();
                        }
                    }, w.SwitchState);

                    var lblBox = new GUITextBox(new RectTransform(new Vector2(1f, 0.09f), _inspectorHost.RectTransform), w.Text ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
                    {
                        OverflowClip = true
                    };
                    lblBox.OnEnterPressed += (_, txt) => { CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.Text = txt ?? string.Empty; }); lblBox.Deselect(); return true; };
                    lblBox.OnDeselected += (_, _) =>
                    {
                        var cur = FindWidgetById(_working, widgetId);
                        string next = lblBox.Text ?? string.Empty;
                        if (cur != null && !string.Equals(next, cur.Text ?? string.Empty, StringComparison.Ordinal))
                        {
                            CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.Text = next; });
                        }
                    };
                    break;
                }
                case XeDisplayWidgetType.TextLabel:
                {
                    var txtBox = new GUITextBox(new RectTransform(new Vector2(1f, 0.09f), _inspectorHost.RectTransform), w.Text ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
                    {
                        OverflowClip = true
                    };
                    txtBox.OnEnterPressed += (_, txt) => { CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.Text = txt ?? string.Empty; }); txtBox.Deselect(); return true; };
                    txtBox.OnDeselected += (_, _) =>
                    {
                        var cur = FindWidgetById(_working, widgetId);
                        string next = txtBox.Text ?? string.Empty;
                        if (cur != null && !string.Equals(next, cur.Text ?? string.Empty, StringComparison.Ordinal))
                        {
                            CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.Text = next; });
                        }
                    };

                    var styleRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.015f };
                    string[] clrNames =
                    {
                        TextManager.Get("xe.display.color.cyan").Fallback("Cyan").Value,
                        TextManager.Get("xe.display.color.white").Fallback("White").Value,
                        TextManager.Get("xe.display.color.green").Fallback("Green").Value,
                        TextManager.Get("xe.display.color.amber").Fallback("Amber").Value,
                        TextManager.Get("xe.display.color.red").Fallback("Red").Value
                    };
                    string colorLabel = TextManager.GetWithVariable("xe.display.color.fmt", "%1", clrNames[Math.Clamp(w.ColorPreset, 0, 4)]).Fallback($"Color: {clrNames[Math.Clamp(w.ColorPreset, 0, 4)]}").Value;
                    XeUiKit.SmallButton(styleRow, 0.50f, colorLabel, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.ColorPreset = (target.ColorPreset + 1) % 5; }), false);
                    string[] szNames =
                    {
                        TextManager.Get("xe.display.size.small").Fallback("Small").Value,
                        TextManager.Get("xe.display.size.normal").Fallback("Normal").Value,
                        TextManager.Get("xe.display.size.large").Fallback("Large").Value
                    };
                    string sizeLabel = TextManager.GetWithVariable("xe.display.size.fmt", "%1", szNames[Math.Clamp(w.TextSize, 0, 2)]).Fallback($"Size: {szNames[Math.Clamp(w.TextSize, 0, 2)]}").Value;
                    XeUiKit.SmallButton(styleRow, 0.50f, sizeLabel, () => CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.TextSize = (target.TextSize + 1) % 3; }), false);
                    break;
                }
                case XeDisplayWidgetType.NetworkPerf:
                {
                    var snap = ResolveSnapshot();
                    string perfState = snap != null && snap.GridOnline
                        ? TextManager.Get("xe.status.online").Fallback("Online").Value
                        : TextManager.Get("xe.status.offline").Fallback("Offline").Value;
                    string perfText = snap == null
                        ? perfState
                        : $"{perfState}   BW: {snap.BandwidthUsed}/{snap.BandwidthMax}\nSlots: {snap.UsedSlots}/{snap.TotalSlots}   Cells: {snap.VirtualUsedBytes}/{snap.VirtualMaxBytes} B\nJobs: {snap.ActiveCraftJobs}   Avg Tick: {snap.AvgTickMicros:0.0} us";
                    new GUITextBlock(new RectTransform(new Vector2(1f, 0.36f), _inspectorHost.RectTransform), perfText, snap != null && snap.GridOnline ? GUIStyle.Green : GUIStyle.Orange, GUIStyle.SmallFont, Alignment.TopLeft, wrap: true)
                    {
                        CanBeFocused = false
                    };
                    break;
                }
                case XeDisplayWidgetType.EnergyPool:
                {
                    var panelItem = Entity.FindEntityByID(PanelId) as Item;
                    int subId = panelItem?.Submarine?.ID ?? 0;
                    var snap = ResolveSnapshot();
                    float stored = snap?.EnergyStoredWMin ?? 0f;
                    float cap = snap?.EnergyCapacityWMin ?? 0f;
                    float flowW = snap?.EnergyNetFlowWatts ?? 0f;
                    float etaSec = snap?.EnergyEtaSeconds ?? 0f;
                    int cells = snap?.EnergyCellCount ?? 0;
                    float capPct = (snap?.EnergyChargeLimitRatio ?? 1.0f) * 100f;
                    float wpInst = (snap?.WirelessDemandWatts ?? 0f) / 1000f;
                    float wp5 = (snap?.WirelessEma5sWatts ?? 0f) / 1000f;
                    float wp30 = (snap?.WirelessEma30sWatts ?? 0f) / 1000f;
                    bool wpShed = snap?.WirelessShedding ?? false;
                    float pct = cap > 0.01f ? (stored / cap) * 100f : 0f;
                    float ratio = cap > 0.01f ? Math.Clamp(stored / cap, 0f, 1f) : 0f;
                    float resRatio = Math.Clamp(snap?.EnergyReserveRatio ?? 0.15f, 0f, 0.80f);
                    bool lowWarn = cap > 0.01f && (ratio < Math.Max(0.16f, resRatio) || wpShed);
                    Color barClr = lowWarn ? GUIStyle.Red : (ratio < 0.35f || flowW < -5f ? GUIStyle.Orange : GUIStyle.ColorInventoryFull);

                    var bar = new GUIProgressBar(new RectTransform(new Vector2(1f, 0.10f), _inspectorHost.RectTransform), ratio, barClr);
                    new GUITextBlock(new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center), cap > 0.01f ? $"{stored * 0.06f:0}/{cap * 0.06f:0} kJ ({pct:0}%)" : TextManager.Get("xe.header.energyempty").Fallback("Energy: No Cells").Value, Color.White, GUIStyle.SmallFont, Alignment.Center)
                    {
                        AutoScaleHorizontal = true,
                        CanBeFocused = false
                    };

                    string eta = XenoEnergistics.Power.XeEnergyPoolService.FormatEtaLabel(etaSec);
                    string shedPart = wpShed ? $"   {TextManager.Get("xe.wpower.shedding").Fallback("SHED").Value}" : string.Empty;
                    string statsText = $"Cap:{capPct:0}%   Cells:{cells}\nFlow:{flowW / 1000f:+0.0;-0.0;0.0}kW   ETA:{eta}\nGrid:{wpInst:0.0}kW (5s:{wp5:0.0} / 30s:{wp30:0.0}){shedPart}";
                    new GUITextBlock(new RectTransform(new Vector2(1f, 0.22f), _inspectorHost.RectTransform), statsText, wpShed ? GUIStyle.Red : GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.TopLeft, wrap: true)
                    {
                        CanBeFocused = false
                    };

                    var hub = FindSubmarinePowerHub(subId);
                    if (hub != null && hub.Item != null && !hub.Item.Removed)
                    {
                        ushort hubId = hub.Item.ID;
                        var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.015f };
                        XeUiKit.SmallButton(modeRow, 0.33f, TextManager.Get("xe.powerhub.mode.xeonly").Fallback("XE Only").Value, () => { XeCommandBus.RequestUpdatePowerHubMode(hubId, XenoEnergistics.Power.XePowerHubMode.XeOnly, Character.Controlled, sourceTerminalId: PanelId); RebuildInspector(); }, hub.HubMode == XenoEnergistics.Power.XePowerHubMode.XeOnly, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(modeRow, 0.34f, TextManager.Get("xe.powerhub.mode.peakshave").Fallback("Peak Shave").Value, () => { XeCommandBus.RequestUpdatePowerHubMode(hubId, XenoEnergistics.Power.XePowerHubMode.PeakShave, Character.Controlled, sourceTerminalId: PanelId); RebuildInspector(); }, hub.HubMode == XenoEnergistics.Power.XePowerHubMode.PeakShave, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(modeRow, 0.33f, TextManager.Get("xe.powerhub.mode.fullemergency").Fallback("Full Backup").Value, () => { XeCommandBus.RequestUpdatePowerHubMode(hubId, XenoEnergistics.Power.XePowerHubMode.FullEmergency, Character.Controlled, sourceTerminalId: PanelId); RebuildInspector(); }, hub.HubMode == XenoEnergistics.Power.XePowerHubMode.FullEmergency, activeTextColor: Color.Cyan);

                        var activeProfile = XenoEnergistics.Power.XeWirelessPowerGridService.GetProfile(subId);
                        var profRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft) { Stretch = true, RelativeSpacing = 0.012f };
                        XeUiKit.SmallButton(profRow, 0.25f, TextManager.Get("xe.wpower.profile.normal").Fallback("Normal").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.Normal, Character.Controlled, sourceTerminalId: PanelId); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.Normal, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(profRow, 0.25f, TextManager.Get("xe.wpower.profile.silent").Fallback("Silent").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.SilentRunning, Character.Controlled, sourceTerminalId: PanelId); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.SilentRunning, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(profRow, 0.25f, TextManager.Get("xe.wpower.profile.combat").Fallback("Combat").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.Combat, Character.Controlled, sourceTerminalId: PanelId); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.Combat, activeTextColor: Color.Cyan);
                        XeUiKit.SmallButton(profRow, 0.25f, TextManager.Get("xe.wpower.profile.eco").Fallback("Eco").Value, () => { XeCommandBus.RequestSetWirelessPowerProfile(hubId, XenoEnergistics.Power.XePowerGridProfile.EmergencyBattery, Character.Controlled, sourceTerminalId: PanelId); RebuildInspector(); }, activeProfile == XenoEnergistics.Power.XePowerGridProfile.EmergencyBattery, activeTextColor: Color.Cyan);
                    }
                    break;
                }
            }
            XeUiKit.FlushLayout(_inspectorHost, commitVisible: true);
        }

        private void BuildScreenMergeInspector()
        {
            if (_inspectorHost == null) { return; }

            new GUITextBlock(
                new RectTransform(new Vector2(1f, 0.07f), _inspectorHost.RectTransform),
                TextManager.Get("xe.display.screen.settings").Fallback("Wall Screen & Merge Settings"),
                XeUiPalette.AccentTeal,
                GUIStyle.SubHeadingFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var mergeBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.085f), _inspectorHost.RectTransform),
                _working.Standalone
                    ? TextManager.Get("xe.display.standalone.on").Fallback("Mode: Standalone (No Merge)").Value
                    : TextManager.Get("xe.display.standalone.off").Fallback("Mode: Auto-Merge Enabled").Value,
                Alignment.Center,
                "GUIButtonSmall")
            {
                Selected = _working.Standalone,
                TextColor = _working.Standalone ? GUIStyle.Yellow : XeUiPalette.StatusGreen,
                OnClicked = (_, _) =>
                {
                    CommitEdit(c => c.Standalone = !c.Standalone);
                    return true;
                }
            };
            mergeBtn.TextBlock.AutoScaleHorizontal = true;

            var grpRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.075f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.32f, 1f), grpRow.RectTransform),
                TextManager.Get("xe.display.group.lbl").Fallback("Merge Group").Value,
                GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            for (int g = 0; g < 4; g++)
            {
                int capturedGroup = g;
                XeUiKit.SmallButton(grpRow, 0.16f, g.ToString(), () => CommitEdit(c => c.MergeGroup = capturedGroup), _working.MergeGroup == g, activeTextColor: Color.Cyan);
            }

            int activeWidgets = 0;
            for (int i = 0; i < _working.Widgets.Count; i++)
            {
                if (_working.Widgets[i] != null && !_working.Widgets[i].Staged) { activeWidgets++; }
            }
            int stagedCount = XeDisplayTemplateHelper.CountStaged(_working);
            string summary = TextManager.GetWithVariables(
                    "xe.display.screen.summary",
                    ("%1", $"{_tilesWide}x{_tilesHigh}"),
                    ("%2", $"{activeWidgets}/{_gridCols * _gridRows}"),
                    ("%3", stagedCount.ToString()))
                .Fallback($"Current Wall Screen: {_tilesWide}x{_tilesHigh} ({_gridCols * _gridRows} cells)\nActive Widgets: {activeWidgets}   Staged: {stagedCount}\n\nTip: Hold a 1x1 Display Panel and aim near the dashed slots around an installed panel to auto-snap & merge into 2x1, 2x2, or larger rectangles.\nClick a cell on the left canvas to edit a widget, or pick a template below.")
                .Value;

            var summaryFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.42f), _inspectorHost.RectTransform), "InnerFrameDark");
            new GUITextBlock(new RectTransform(new Vector2(0.94f, 0.90f), summaryFrame.RectTransform, Anchor.Center), summary, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.TopLeft, wrap: true)
            {
                CanBeFocused = false
            };

            var actRow1 = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.085f), _inspectorHost.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            XeUiKit.SmallButton(actRow1, 0.49f, TextManager.Get("xe.display.templates.btn").Fallback("Templates / Copy").Value, OpenTemplatesModal);
            XeUiKit.SmallButton(actRow1, 0.49f, TextManager.Get("xe.display.clearinvalid").Fallback("Clear Invalid").Value, ClearInvalidWidgets);

            var hudEditorBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.095f), _inspectorHost.RectTransform),
                TextManager.Get("xe.hud.openeditor.btn").Fallback("Open Screen HUD Free Canvas (Alt+H)").Value,
                Alignment.Center,
                "GUIButtonSmall")
            {
                TextColor = XeUiPalette.AccentTeal,
                OnClicked = (_, _) =>
                {
                    XeHudOverlayController.OpenEditMode();
                    return true;
                }
            };
            hudEditorBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.FlushLayout(_inspectorHost, commitVisible: true);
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
