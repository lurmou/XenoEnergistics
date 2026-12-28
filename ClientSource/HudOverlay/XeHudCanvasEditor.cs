#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Rendering;
using XenoEnergistics.UI;

namespace XenoEnergistics.HudOverlay
{
    /// <summary>
    /// Full-screen interactive HUD free-canvas editor:
    /// drag cards anywhere across the viewport with 8px grid + peer alignment guides,
    /// resize from bottom-right corner grip, preview vanilla HUD safe zones from HUDLayoutSettings,
    /// and configure card opacity, layout, and watched items cleanly in a contextual floating panel.
    /// </summary>
    public sealed class XeHudCanvasEditor
    {
        private readonly IXeHudDataProvider _dataProvider;
        private readonly Action<XeHudLayoutConfig> _onSave;
        private readonly Action _onCloseRequested;
        private readonly List<XeHudGuideLine> _activeGuides = new();

        private XeHudLayoutConfig _layout = new();
        private string _selectedCardId = string.Empty;
        private string _dragCardId = string.Empty;
        private bool _dragStarted;
        private bool _dragResizing;
        private bool _draggingToast;
        private Vector2 _dragStartMouse;
        private XeHudRect _dragStartRect;
        private XeHudRect _dragLiveRect;

        private GUIFrame? _rootFrame;
        private GUIFrame? _toolbarFrame;
        private GUIButton? _snapBtn;
        private GUIButton? _visibleBtn;
        private GUIButton? _onlineOnlyBtn;
        private GUIFrame? _addMenuFrame;
        private GUIFrame? _presetMenuFrame;
        private GUIFrame? _inspectorFrame;
        private bool _inspectorOnLeft;

        private GUITextBox? _cardTitleBox;
        private GUITextBox? _cardNoteBox;
        private GUITextBox? _itemSearchBox;
        private GUIListBox? _itemPickList;
        private string _selectedStockRuleIndexId = string.Empty;
        private int _selectedRuleIdx;
        private string _savedItemSearchQuery = string.Empty;
        private float _savedItemPickerScroll;
        private string _lastSearchQuery = "\0";
        private double _nextSearchTime;
        private int _lastScreenW;
        private int _lastScreenH;

        public XeHudCanvasEditor(
            IXeHudDataProvider dataProvider,
            Action<XeHudLayoutConfig> onSave,
            Action onCloseRequested)
        {
            _dataProvider = dataProvider;
            _onSave = onSave;
            _onCloseRequested = onCloseRequested;
        }

        public bool IsBuilt => _rootFrame != null;

        public void Open(XeHudLayoutConfig layout, string? initialSelectId = null)
        {
            _layout = layout;
            if (!string.IsNullOrEmpty(initialSelectId))
            {
                _selectedCardId = initialSelectId;
            }
            else if (string.IsNullOrEmpty(_selectedCardId) && _layout.Cards.Count > 0)
            {
                _selectedCardId = _layout.Cards[0].Id;
            }
            _dragCardId = string.Empty;
            _dragStarted = false;
            _dragResizing = false;
            _draggingToast = false;
            _activeGuides.Clear();
            BuildGui();
        }

        public void Close()
        {
            FlushTextBoxes();
            _dragCardId = string.Empty;
            _dragStarted = false;
            _dragResizing = false;
            _draggingToast = false;
            _activeGuides.Clear();
            _rootFrame?.Parent?.RemoveChild(_rootFrame);
            _rootFrame = null;
            _toolbarFrame = null;
            _addMenuFrame = null;
            _presetMenuFrame = null;
            _inspectorFrame = null;
            _cardTitleBox = null;
            _cardNoteBox = null;
            _itemSearchBox = null;
            _itemPickList = null;
            _snapBtn = null;
            _visibleBtn = null;
            _onlineOnlyBtn = null;
        }

        public void Update(float deltaTime, Character? character)
        {
            if (_rootFrame == null) { return; }

            if (_lastScreenW != GameMain.GraphicsWidth || _lastScreenH != GameMain.GraphicsHeight)
            {
                BuildGui();
                return;
            }

            bool isTyping = GUI.KeyboardDispatcher.Subscriber != null;
            if (!isTyping && PlayerInput.KeyHit(Keys.Delete) && FindSelectedCard() is { } sel)
            {
                DeleteCard(sel);
                return;
            }

            if (_itemSearchBox != null && _itemPickList != null && Timing.TotalTime >= _nextSearchTime)
            {
                string q = (_itemSearchBox.Text ?? string.Empty).Trim();
                if (!string.Equals(q, _lastSearchQuery, StringComparison.Ordinal))
                {
                    _nextSearchTime = Timing.TotalTime + 0.12;
                    PopulateItemPickerList(q);
                }
            }
        }

        public void AddToGUIUpdateList()
        {
            _rootFrame?.AddToGUIUpdateList();
        }

        public void Draw(SpriteBatch sb)
        {
            _rootFrame?.DrawManually(sb);
        }

        private void BuildGui()
        {
            _lastScreenW = Math.Max(320, GameMain.GraphicsWidth);
            _lastScreenH = Math.Max(240, GameMain.GraphicsHeight);

            _rootFrame = new GUIFrame(new RectTransform(Vector2.One, GUI.Canvas), style: null, color: Color.Transparent)
            {
                CanBeFocused = false
            };

            // Layer 0: Full-screen canvas backdrop handling grid, HUD cards, dragging & resizing
            new GUICustomComponent(new RectTransform(Vector2.One, _rootFrame.RectTransform), DrawBackdrop, UpdateBackdrop)
            {
                CanBeFocused = true
            };

            // Layer 1: Top-center compact canvas toolbar
            int tbW = Math.Clamp((int)(_lastScreenW * 0.66f), 640, 860);
            _toolbarFrame = new GUIFrame(new RectTransform(new Point(tbW, 44), _rootFrame.RectTransform, Anchor.TopCenter)
            {
                AbsoluteOffset = new Point(0, 10)
            }, "GUIFrame")
            {
                CanBeFocused = true
            };

            var tbRow = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.78f), _toolbarFrame.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.01f
            };

            new GUITextBlock(new RectTransform(new Vector2(0.16f, 1f), tbRow.RectTransform),
                TextManager.Get("xe.hud.editor.title").Fallback("HUD Canvas"),
                XeUiPalette.AccentTeal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            XeUiKit.SmallButton(tbRow, 0.13f, TextManager.Get("xe.hud.editor.add").Fallback("+ Add Card").Value, () =>
            {
                if (_addMenuFrame != null) { _addMenuFrame.Visible = !_addMenuFrame.Visible; }
                if (_presetMenuFrame != null) { _presetMenuFrame.Visible = false; }
            });
            _snapBtn = XeUiKit.SmallButton(tbRow, 0.13f, string.Empty, () =>
            {
                _layout.GridSnapEnabled = !_layout.GridSnapEnabled;
                RefreshToolbarLabels();
                SaveLayout();
            });
            XeUiKit.SmallButton(tbRow, 0.12f, TextManager.Get("xe.hud.editor.presets").Fallback("Presets").Value, () =>
            {
                if (_presetMenuFrame != null) { _presetMenuFrame.Visible = !_presetMenuFrame.Visible; }
                if (_addMenuFrame != null) { _addMenuFrame.Visible = false; }
            });
            _visibleBtn = XeUiKit.SmallButton(tbRow, 0.13f, string.Empty, () =>
            {
                _layout.Enabled = !_layout.Enabled;
                RefreshToolbarLabels();
                SaveLayout();
            });
            _onlineOnlyBtn = XeUiKit.SmallButton(tbRow, 0.14f, string.Empty, () =>
            {
                _layout.OnlyWhenGridOnline = !_layout.OnlyWhenGridOnline;
                RefreshToolbarLabels();
                SaveLayout();
            });
            XeUiKit.SmallButton(tbRow, 0.12f, TextManager.Get("xe.hud.editor.done").Fallback("Done (Esc)").Value, () => _onCloseRequested());

            BuildAddCardMenu(tbW);
            BuildPresetMenu(tbW);
            RefreshToolbarLabels();
            RebuildInspector();
        }

        private void BuildAddCardMenu(int tbW)
        {
            if (_rootFrame == null) { return; }
            _addMenuFrame = new GUIFrame(new RectTransform(new Point(220, 216), _rootFrame.RectTransform, Anchor.TopCenter)
            {
                AbsoluteOffset = new Point(-tbW / 4, 58)
            }, "GUIFrame")
            {
                Visible = false,
                CanBeFocused = true
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.90f), _addMenuFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };

            XeHudCardKind[] kinds =
            {
                XeHudCardKind.StockList,
                XeHudCardKind.EnergyPool,
                XeHudCardKind.FaultAlerts,
                XeHudCardKind.CraftJobs,
                XeHudCardKind.NetworkSummary,
                XeHudCardKind.TextNote
            };

            for (int i = 0; i < kinds.Length; i++)
            {
                XeHudCardKind kind = kinds[i];
                var btn = new GUIButton(new RectTransform(new Vector2(1f, 0.14f), col.RectTransform), XeHudOverlayRenderer.GetDefaultCardTitle(kind), Alignment.CenterLeft, "GUIButtonSmall")
                {
                    OnClicked = (_, _) =>
                    {
                        AddNewCard(kind);
                        if (_addMenuFrame != null) { _addMenuFrame.Visible = false; }
                        return true;
                    }
                };
                btn.TextBlock.AutoScaleHorizontal = true;
            }
        }

        private void BuildPresetMenu(int tbW)
        {
            if (_rootFrame == null) { return; }
            _presetMenuFrame = new GUIFrame(new RectTransform(new Point(210, 118), _rootFrame.RectTransform, Anchor.TopCenter)
            {
                AbsoluteOffset = new Point(20, 58)
            }, "GUIFrame")
            {
                Visible = false,
                CanBeFocused = true
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.88f), _presetMenuFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.06f
            };

            (string Id, string Key, string Fallback)[] presets =
            {
                ("compact_topright", "xe.hud.preset.compact", "Top-Right Compact"),
                ("captain_dashboard", "xe.hud.preset.dashboard", "Captain Dashboard"),
                ("clear", "xe.hud.preset.clear", "Clear All Cards")
            };

            for (int i = 0; i < presets.Length; i++)
            {
                var p = presets[i];
                var btn = new GUIButton(new RectTransform(new Vector2(1f, 0.29f), col.RectTransform), TextManager.Get(p.Key).Fallback(p.Fallback).Value, Alignment.CenterLeft, "GUIButtonSmall")
                {
                    OnClicked = (_, _) =>
                    {
                        ApplyPreset(p.Id);
                        if (_presetMenuFrame != null) { _presetMenuFrame.Visible = false; }
                        return true;
                    }
                };
                btn.TextBlock.AutoScaleHorizontal = true;
            }
        }

        private void RefreshToolbarLabels()
        {
            if (_snapBtn != null)
            {
                _snapBtn.Selected = _layout.GridSnapEnabled;
                _snapBtn.Text = _layout.GridSnapEnabled
                    ? TextManager.Get("xe.hud.snap.on").Fallback("Snap: ON").Value
                    : TextManager.Get("xe.hud.snap.off").Fallback("Snap: OFF").Value;
            }
            if (_visibleBtn != null)
            {
                _visibleBtn.Selected = _layout.Enabled;
                _visibleBtn.Text = _layout.Enabled
                    ? TextManager.Get("xe.hud.vis.on").Fallback("HUD: ON").Value
                    : TextManager.Get("xe.hud.vis.off").Fallback("HUD: OFF").Value;
                _visibleBtn.TextColor = _layout.Enabled ? XeUiPalette.StatusGreen : GUIStyle.Orange;
            }
            if (_onlineOnlyBtn != null)
            {
                _onlineOnlyBtn.Selected = _layout.OnlyWhenGridOnline;
                _onlineOnlyBtn.Text = _layout.OnlyWhenGridOnline
                    ? TextManager.Get("xe.hud.onlineonly.on").Fallback("Online Only").Value
                    : TextManager.Get("xe.hud.onlineonly.off").Fallback("Always Show").Value;
            }
        }

        private void AddNewCard(XeHudCardKind kind)
        {
            if (_layout.Cards.Count >= 24) { return; }
            int idx = _layout.Cards.Count;
            float ox = 24f + (idx % 4) * 26f;
            float oy = 96f + (idx % 5) * 28f;
            var card = XeHudLayoutCore.CreateCard(kind, XeHudAnchor.TopLeft, ox, oy);
            _layout.Cards.Add(card);
            _selectedCardId = card.Id;
            SaveLayout();
            RebuildInspector();
        }

        private void ApplyPreset(string presetId)
        {
            bool enabled = _layout.Enabled;
            bool snap = _layout.GridSnapEnabled;
            bool onlineOnly = _layout.OnlyWhenGridOnline;
            var prevCards = new List<XeHudCardConfig>(_layout.Cards);
            string prevSelected = _selectedCardId;
            var fresh = XeHudLayoutCore.CreatePreset(presetId);
            _layout.Cards = fresh.Cards;
            _layout.Enabled = enabled;
            _layout.GridSnapEnabled = snap;
            _layout.OnlyWhenGridOnline = onlineOnly;
            _selectedCardId = _layout.Cards.Count > 0 ? _layout.Cards[0].Id : string.Empty;
            SaveLayout();
            RefreshToolbarLabels();
            RebuildInspector();
            if (prevCards.Count > 0)
            {
                XenoEnergistics.UI.XeToastOverlay.Show(
                    TextManager.Get("xe.hud.preset.applied").Fallback("HUD layout updated").Value,
                    XenoEnergistics.UI.XeToastTone.Undoable,
                    () =>
                    {
                        _layout.Cards = prevCards;
                        _selectedCardId = prevSelected;
                        SaveLayout();
                        RefreshToolbarLabels();
                        RebuildInspector();
                    });
            }
        }

        private void DeleteCard(XeHudCardConfig card)
        {
            int idx = _layout.Cards.IndexOf(card);
            if (idx < 0) { return; }
            var snapshot = card;
            _layout.Cards.RemoveAt(idx);
            if (string.Equals(_selectedCardId, card.Id, StringComparison.Ordinal))
            {
                _selectedCardId = _layout.Cards.Count > 0 ? _layout.Cards[0].Id : string.Empty;
            }
            SaveLayout();
            RebuildInspector();
            XenoEnergistics.UI.XeToastOverlay.Show(
                TextManager.Get("xe.hud.card.deleted").Fallback("HUD card removed").Value,
                XenoEnergistics.UI.XeToastTone.Undoable,
                () =>
                {
                    int insertAt = Math.Clamp(idx, 0, _layout.Cards.Count);
                    _layout.Cards.Insert(insertAt, snapshot);
                    _selectedCardId = snapshot.Id;
                    SaveLayout();
                    RebuildInspector();
                });
        }

        private void RebuildInspector()
        {
            if (_rootFrame == null) { return; }
            FlushTextBoxes();
            if (_itemSearchBox != null)
            {
                _savedItemSearchQuery = _itemSearchBox.Text ?? string.Empty;
            }
            if (_itemPickList != null)
            {
                _savedItemPickerScroll = _itemPickList.BarScroll;
            }
            if (_inspectorFrame != null)
            {
                _inspectorFrame.RectTransform.Parent = null;
                _inspectorFrame = null;
            }
            _cardTitleBox = null;
            _cardNoteBox = null;
            _itemSearchBox = null;
            _itemPickList = null;

            var card = FindSelectedCard();
            if (card == null) { return; }

            var cardRect = XeHudLayoutCore.ResolveScreenRect(card, _lastScreenW, _lastScreenH);
            _inspectorOnLeft = cardRect.CenterX >= _lastScreenW * 0.5f;

            int inspW = XeUiKit.SafeClamp(GUI.IntScale(344f), 300, _lastScreenW - 32);
            int inspH = card.Kind == XeHudCardKind.StockList
                ? XeUiKit.SafeClamp(GUI.IntScale(436f), 416, _lastScreenH - 96)
                : (card.Kind == XeHudCardKind.TextNote ? Math.Max(226, GUI.IntScale(236f)) : Math.Max(196, GUI.IntScale(204f)));
            _inspectorFrame = new GUIFrame(new RectTransform(new Point(inspW, inspH), _rootFrame.RectTransform, _inspectorOnLeft ? Anchor.BottomLeft : Anchor.BottomRight)
            {
                AbsoluteOffset = new Point(16, 18)
            }, "GUIFrame")
            {
                CanBeFocused = true
            };

            var col = new GUILayoutGroup(new RectTransform(new Vector2(0.93f, 0.94f), _inspectorFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = false,
                AbsoluteSpacing = Math.Max(6, GUI.IntScale(7f))
            };

            int rw = Math.Max(220, (int)MathF.Round(inspW * 0.93f));
            int row1H = Math.Max(26, GUI.IntScale(28f));
            int row2H = Math.Max(24, GUI.IntScale(26f));

            // Row 1: Title + Delete
            var row1 = new GUILayoutGroup(new RectTransform(new Point(rw, row1H), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            _cardTitleBox = new GUITextBox(new RectTransform(new Vector2(0.74f, 1f), row1.RectTransform), card.Title ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            _cardTitleBox.OnTextChanged += (_, txt) => { card.Title = txt ?? string.Empty; return true; };
            _cardTitleBox.OnEnterPressed += (_, txt) => { card.Title = (txt ?? string.Empty).Trim(); SaveLayout(); return true; };
            _cardTitleBox.OnDeselected += (_, _) => { card.Title = (_cardTitleBox?.Text ?? string.Empty).Trim(); SaveLayout(); };

            var delBtn = new GUIButton(new RectTransform(new Vector2(0.24f, 1f), row1.RectTransform), TextManager.Get("xe.display.mode.del").Fallback("Delete"), Alignment.Center, "GUIButtonSmall")
            {
                TextColor = GUIStyle.Red,
                OnClicked = (_, _) => { DeleteCard(card); return true; }
            };
            delBtn.TextBlock.AutoScaleHorizontal = true;

            // Row 2: Opacity + Size
            var row2 = new GUILayoutGroup(new RectTransform(new Point(rw, row2H), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.26f, 1f), row2.RectTransform),
                TextManager.Get("xe.hud.opacity").Fallback("Alpha"),
                GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft) { AutoScaleHorizontal = true, CanBeFocused = false };
            XeUiKit.SmallButton(row2, 0.12f, "-", () =>
            {
                card.BgAlpha = Math.Clamp(card.BgAlpha - 0.12f, 0f, 0.95f);
                SaveLayout();
                RebuildInspector();
            }, false);
            new GUITextBlock(new RectTransform(new Vector2(0.18f, 1f), row2.RectTransform), $"{card.BgAlpha * 100f:0}%", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            XeUiKit.SmallButton(row2, 0.12f, "+", () =>
            {
                card.BgAlpha = Math.Clamp(card.BgAlpha + 0.12f, 0f, 0.95f);
                SaveLayout();
                RebuildInspector();
            }, false);
            new GUITextBlock(new RectTransform(new Vector2(0.30f, 1f), row2.RectTransform), $"{cardRect.Width:0}x{cardRect.Height:0}", Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Row 3: Toggles
            var row3 = new GUILayoutGroup(new RectTransform(new Point(rw, 26), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            XeUiKit.SmallButton(row3, 0.24f, TextManager.Get("xe.hud.opt.header").Fallback("Header").Value, () => { card.ShowHeader = !card.ShowHeader; SaveLayout(); RebuildInspector(); }, card.ShowHeader);
            XeUiKit.SmallButton(row3, 0.24f, TextManager.Get("xe.hud.opt.compact").Fallback("Compact").Value, () => { card.Compact = !card.Compact; SaveLayout(); RebuildInspector(); }, card.Compact);
            XeUiKit.SmallButton(row3, 0.26f, TextManager.Get("xe.hud.opt.autohide").Fallback("AutoHide").Value, () => { card.AutoHideWhenEmpty = !card.AutoHideWhenEmpty; SaveLayout(); RebuildInspector(); }, card.AutoHideWhenEmpty);
            XeUiKit.SmallButton(row3, 0.24f, TextManager.Get("xe.hud.opt.lock").Fallback("Lock").Value, () => { card.Locked = !card.Locked; SaveLayout(); RebuildInspector(); }, card.Locked);

            if (card.Kind == XeHudCardKind.TextNote)
            {
                _cardNoteBox = new GUITextBox(new RectTransform(new Point(rw, 30), col.RectTransform), card.Text ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
                {
                    OverflowClip = true
                };
                _cardNoteBox.OnTextChanged += (_, txt) => { card.Text = txt ?? string.Empty; return true; };
                _cardNoteBox.OnEnterPressed += (_, txt) => { card.Text = (txt ?? string.Empty).Trim(); SaveLayout(); return true; };
                _cardNoteBox.OnDeselected += (_, _) => { card.Text = (_cardNoteBox?.Text ?? string.Empty).Trim(); SaveLayout(); };
            }
            else if (card.Kind == XeHudCardKind.StockList)
            {
                BuildStockListControls(col, card, rw);
            }
            else
            {
                new GUITextBlock(
                    new RectTransform(new Point(rw, 44), col.RectTransform),
                    TextManager.Get("xe.hud.draghint").Fallback("Drag card to move (Shift: free)  Drag bottom-right corner to resize").Value,
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.TopLeft,
                    wrap: true) { CanBeFocused = false };
            }
            XeUiKit.FlushLayout(_inspectorFrame, commitVisible: true);
        }

        private void BuildStockListControls(GUILayoutGroup col, XeHudCardConfig card, int rw)
        {
            var modeRow = new GUILayoutGroup(new RectTransform(new Point(rw, 24), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            XeUiKit.SmallButton(modeRow, 0.48f, card.HorizontalLayout
                ? TextManager.Get("xe.hud.stock.horiz").Fallback("Layout: Row").Value
                : TextManager.Get("xe.hud.stock.vert").Fallback("Layout: List").Value, () =>
            {
                card.HorizontalLayout = !card.HorizontalLayout;
                SaveLayout();
                RebuildInspector();
            }, card.HorizontalLayout);

            new GUITextBlock(new RectTransform(new Vector2(0.50f, 1f), modeRow.RectTransform),
                $"{card.StockItems.Count}/8",
                GUIStyle.TextColorDim,
                GUIStyle.SmallFont,
                Alignment.CenterRight) { CanBeFocused = false };

            // Existing watched items list
            var ruleList = new GUIListBox(new RectTransform(new Point(rw, 86), col.RectTransform), isHorizontal: false)
            {
                ScrollBarVisible = true,
                OnSelected = (_, ud) =>
                {
                    if (ud is int idx)
                    {
                        _selectedStockRuleIndexId = card.Id;
                        _selectedRuleIdx = idx;
                        RebuildInspector();
                    }
                    return true;
                }
            };

            if (_selectedStockRuleIndexId != card.Id || _selectedRuleIdx < 0 || _selectedRuleIdx >= card.StockItems.Count)
            {
                _selectedStockRuleIndexId = card.Id;
                _selectedRuleIdx = card.StockItems.Count > 0 ? 0 : -1;
            }

            int rWidth = Math.Max(140, rw - 18);
            for (int i = 0; i < card.StockItems.Count; i++)
            {
                var r = card.StockItems[i];
                bool isSel = i == _selectedRuleIdx;
                string itemTitle = _dataProvider.ResolveItemName(r.ItemId);
                string warnTxt = r.Threshold > 0 ? $"<{r.Threshold}" : "-";
                var rowBtn = new GUIFrame(new RectTransform(new Point(rWidth, 24), ruleList.Content.RectTransform), "ListBoxElement")
                {
                    UserData = i,
                    Selected = isSel
                };
                var rowG = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.88f), rowBtn.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true
                };
                new GUITextBlock(new RectTransform(new Vector2(0.62f, 1f), rowG.RectTransform), itemTitle, isSel ? GUIStyle.Yellow : GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), rowG.RectTransform), warnTxt, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterRight)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                int capturedIdx = i;
                new GUIButton(new RectTransform(new Vector2(0.14f, 1f), rowG.RectTransform), "x", Alignment.Center, "GUIButtonSmall")
                {
                    TextColor = GUIStyle.Red,
                    OnClicked = (_, _) =>
                    {
                        if (capturedIdx >= 0 && capturedIdx < card.StockItems.Count)
                        {
                            card.StockItems.RemoveAt(capturedIdx);
                            SaveLayout();
                            RebuildInspector();
                        }
                        return true;
                    }
                };
            }
            XeUiKit.FlushListBox(ruleList, 0f);

            // Threshold adjuster for selected watched item (defaults to 0 = off)
            if (_selectedRuleIdx >= 0 && _selectedRuleIdx < card.StockItems.Count)
            {
                var selRule = card.StockItems[_selectedRuleIdx];
                var thrRow = new GUILayoutGroup(new RectTransform(new Point(rw, 24), col.RectTransform), isHorizontal: true, Anchor.CenterLeft)
                {
                    Stretch = true,
                    RelativeSpacing = 0.01f
                };
                XeUiKit.SmallButton(thrRow, 0.24f, selRule.UsableOnly
                    ? TextManager.Get("xe.emitter.usableonly").Fallback("Usable").Value
                    : TextManager.Get("xe.display.allitems").Fallback("All").Value, () =>
                {
                    selRule.UsableOnly = !selRule.UsableOnly;
                    SaveLayout();
                    RebuildInspector();
                }, selRule.UsableOnly);

                new GUITextBlock(new RectTransform(new Vector2(0.24f, 1f), thrRow.RectTransform), $"{selRule.Threshold}", GUIStyle.TextColorBright, GUIStyle.SmallFont, Alignment.Center)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
                XeUiKit.SmallButton(thrRow, 0.13f, "-10", () => { selRule.Threshold = Math.Max(0, selRule.Threshold - 10); SaveLayout(); RebuildInspector(); }, false);
                XeUiKit.SmallButton(thrRow, 0.12f, "-1", () => { selRule.Threshold = Math.Max(0, selRule.Threshold - 1); SaveLayout(); RebuildInspector(); }, false);
                XeUiKit.SmallButton(thrRow, 0.12f, "+1", () => { selRule.Threshold = Math.Min(999999, selRule.Threshold + 1); SaveLayout(); RebuildInspector(); }, false);
                XeUiKit.SmallButton(thrRow, 0.15f, "+10", () => { selRule.Threshold = Math.Min(999999, selRule.Threshold + 10); SaveLayout(); RebuildInspector(); }, false);
            }

            // Search box + add item list
            _itemSearchBox = XeUiKit.CreateSearchBox(
                new RectTransform(new Point(rw, 24), col.RectTransform),
                _savedItemSearchQuery,
                tooltip: null,
                onTextChanged: txt =>
                {
                    _savedItemSearchQuery = txt;
                    _nextSearchTime = Timing.TotalTime + 0.08;
                });

            _itemPickList = new GUIListBox(new RectTransform(new Point(rw, 96), col.RectTransform), isHorizontal: false)
            {
                ScrollBarVisible = true,
                OnSelected = (_, ud) =>
                {
                    if (ud is string pickedId && !string.IsNullOrWhiteSpace(pickedId) && card.StockItems.Count < 8)
                    {
                        _savedItemSearchQuery = _itemSearchBox?.Text ?? _savedItemSearchQuery;
                        _savedItemPickerScroll = _itemPickList?.BarScroll ?? _savedItemPickerScroll;
                        for (int k = 0; k < card.StockItems.Count; k++)
                        {
                            if (string.Equals(card.StockItems[k].ItemId, pickedId, StringComparison.OrdinalIgnoreCase))
                            {
                                _selectedRuleIdx = k;
                                RebuildInspector();
                                return true;
                            }
                        }
                        card.StockItems.Add(new XeHudStockItemRule { ItemId = pickedId, Threshold = 0, UsableOnly = true });
                        _selectedRuleIdx = card.StockItems.Count - 1;
                        SaveLayout();
                        RebuildInspector();
                    }
                    return true;
                }
            };
            _lastSearchQuery = "\0";
            PopulateItemPickerList(_savedItemSearchQuery.Trim(), _savedItemPickerScroll);
        }

        private void PopulateItemPickerList(string query, float preserveScroll = 0f)
        {
            if (_itemPickList == null) { return; }
            _lastSearchQuery = query;
            _itemPickList.ClearChildren();
            if (ItemPrefab.Prefabs == null) { return; }

            var results = new List<(string Id, string Name)>();
            foreach (var prefab in ItemPrefab.Prefabs)
            {
                if (prefab == null || prefab.HideInMenus) { continue; }
                string id = prefab.Identifier.Value;
                string name = prefab.Name?.Value ?? id;
                if (string.IsNullOrEmpty(query) ||
                    XeSearchMatcher.Matches(query, name, id))
                {
                    results.Add((id, name));
                    if (results.Count >= 40) { break; }
                }
            }

            int rw = Math.Max(140, _itemPickList.Rect.Width - 18);
            int pickRowH = Math.Max(22, GUI.IntScale(24f));
            for (int i = 0; i < results.Count; i++)
            {
                var (id, name) = results[i];
                var row = new GUILayoutGroup(new RectTransform(new Point(rw, pickRowH), _itemPickList.Content.RectTransform, isFixedSize: true), isHorizontal: true, Anchor.CenterLeft)
                {
                    UserData = id,
                    Stretch = true,
                    RelativeSpacing = 0.03f
                };
                if (ItemPrefab.Prefabs.TryGet(new Identifier(id), out var pf) && pf != null)
                {
                    var rawSp = pf.InventoryIcon ?? pf.Sprite;
                    if (XenoEnergistics.UI.XeRuleIconHelper.IsSpriteDrawable(rawSp))
                    {
                        new GUIImage(new RectTransform(new Point(pickRowH - 4, pickRowH - 4), row.RectTransform, Anchor.CenterLeft, isFixedSize: true), rawSp, scaleToFit: true)
                        {
                            Color = pf.InventoryIcon != null ? pf.InventoryIconColor : pf.SpriteColor,
                            CanBeFocused = false
                        };
                    }
                }
                new GUITextBlock(new RectTransform(new Vector2(0.84f, 1f), row.RectTransform), $"+ {name}", GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    UserData = id,
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }
            XeUiKit.FlushListBox(_itemPickList, Math.Clamp(preserveScroll, 0f, 1f));
        }

        private void UpdateBackdrop(float deltaTime, GUICustomComponent component)
        {
            if (_rootFrame == null) { return; }
            int sw = Math.Max(320, GameMain.GraphicsWidth);
            int sh = Math.Max(240, GameMain.GraphicsHeight);
            Vector2 mouse = PlayerInput.MousePosition;

            bool pointerOverFloatingPanel =
                (_toolbarFrame != null && _toolbarFrame.Rect.Contains(mouse)) ||
                (_addMenuFrame != null && _addMenuFrame.Visible && _addMenuFrame.Rect.Contains(mouse)) ||
                (_presetMenuFrame != null && _presetMenuFrame.Visible && _presetMenuFrame.Rect.Contains(mouse)) ||
                (_inspectorFrame != null && _inspectorFrame.Rect.Contains(mouse));

            if (string.IsNullOrEmpty(_dragCardId) && !_draggingToast)
            {
                if (!pointerOverFloatingPanel && PlayerInput.PrimaryMouseButtonDown())
                {
                    XeHudCardConfig? hit = null;
                    XeHudRect hitRect = default;
                    for (int i = _layout.Cards.Count - 1; i >= 0; i--)
                    {
                        var c = _layout.Cards[i];
                        if (c == null) { continue; }
                        var r = XeHudLayoutCore.ResolveScreenRect(c, sw, sh);
                        if (mouse.X >= r.X && mouse.X <= r.Right && mouse.Y >= r.Y && mouse.Y <= r.Bottom)
                        {
                            hit = c;
                            hitRect = r;
                            break;
                        }
                    }

                    if (_addMenuFrame != null) { _addMenuFrame.Visible = false; }
                    if (_presetMenuFrame != null) { _presetMenuFrame.Visible = false; }

                    if (hit != null)
                    {
                        bool selChanged = !string.Equals(_selectedCardId, hit.Id, StringComparison.Ordinal);
                        _selectedCardId = hit.Id;
                        if (selChanged) { RebuildInspector(); }

                        if (!hit.Locked)
                        {
                            bool inGrip = mouse.X >= hitRect.Right - 16f && mouse.Y >= hitRect.Bottom - 16f;
                            _dragCardId = hit.Id;
                            _dragStarted = false;
                            _dragResizing = inGrip;
                            _dragStartMouse = mouse;
                            _dragStartRect = hitRect;
                            _dragLiveRect = hitRect;
                        }
                    }
                    else
                    {
                        var toastPreview = GetToastPreviewRect(sw, sh);
                        if (mouse.X >= toastPreview.X && mouse.X <= toastPreview.Right &&
                            mouse.Y >= toastPreview.Y && mouse.Y <= toastPreview.Bottom)
                        {
                            if (!string.IsNullOrEmpty(_selectedCardId))
                            {
                                _selectedCardId = string.Empty;
                                RebuildInspector();
                            }
                            _draggingToast = true;
                            _dragStarted = false;
                            _dragStartMouse = mouse;
                            _dragStartRect = toastPreview;
                            _dragLiveRect = toastPreview;
                        }
                        else if (!string.IsNullOrEmpty(_selectedCardId))
                        {
                            _selectedCardId = string.Empty;
                            RebuildInspector();
                        }
                    }
                }
                return;
            }

            if (_draggingToast)
            {
                if (!_dragStarted && Vector2.Distance(mouse, _dragStartMouse) >= 4f)
                {
                    _dragStarted = true;
                }
                if (_dragStarted)
                {
                    bool shiftFree = PlayerInput.KeyDown(Keys.LeftShift) || PlayerInput.KeyDown(Keys.RightShift);
                    bool snap = _layout.GridSnapEnabled && !shiftFree;
                    Vector2 delta = mouse - _dragStartMouse;
                    XeHudLayoutCore.SnapRectToGridAndPeers(
                        "__xe_toast__",
                        _dragStartRect.X + delta.X,
                        _dragStartRect.Y + delta.Y,
                        _dragStartRect.Width,
                        _dragStartRect.Height,
                        _layout.Cards,
                        sw,
                        sh,
                        snap,
                        _layout.GridSnapPx,
                        out float sx,
                        out float sy,
                        _activeGuides);
                    _dragLiveRect = new XeHudRect(sx, sy, _dragStartRect.Width, _dragStartRect.Height);
                    XeHudLayoutCore.UpdateToastAnchorFromScreenRect(
                        _layout,
                        _dragLiveRect.X,
                        _dragLiveRect.Y,
                        _dragLiveRect.Width,
                        _dragLiveRect.Height,
                        sw,
                        sh);
                }
                if (PlayerInput.PrimaryMouseButtonReleased() || !PlayerInput.PrimaryMouseButtonHeld())
                {
                    if (_dragStarted)
                    {
                        SaveLayout();
                    }
                    _draggingToast = false;
                    _dragStarted = false;
                    _activeGuides.Clear();
                }
                return;
            }

            var dragged = FindCardById(_dragCardId);
            if (dragged == null)
            {
                _dragCardId = string.Empty;
                _dragStarted = false;
                _dragResizing = false;
                _activeGuides.Clear();
                return;
            }

            if (!_dragStarted && Vector2.Distance(mouse, _dragStartMouse) >= 4f)
            {
                _dragStarted = true;
            }

            if (_dragStarted)
            {
                bool shiftFree = PlayerInput.KeyDown(Keys.LeftShift) || PlayerInput.KeyDown(Keys.RightShift);
                bool snap = _layout.GridSnapEnabled && !shiftFree;
                Vector2 delta = mouse - _dragStartMouse;

                if (_dragResizing)
                {
                    XeHudLayoutCore.GetSizeBounds(dragged.Kind, out float minW, out float minH, out float maxW, out float maxH);
                    float rawW = _dragStartRect.Width + delta.X;
                    float rawH = _dragStartRect.Height + delta.Y;
                    if (snap)
                    {
                        int step = Math.Clamp(_layout.GridSnapPx, 2, 32);
                        rawW = MathF.Round(rawW / step) * step;
                        rawH = MathF.Round(rawH / step) * step;
                    }
                    float maxAllowedW = MathF.Max(minW, MathF.Min(maxW, sw - _dragStartRect.X - 6f));
                    float maxAllowedH = MathF.Max(minH, MathF.Min(maxH, sh - _dragStartRect.Y - 6f));
                    float nw = Math.Clamp(rawW, minW, maxAllowedW);
                    float nh = Math.Clamp(rawH, minH, maxAllowedH);
                    _dragLiveRect = new XeHudRect(_dragStartRect.X, _dragStartRect.Y, MathF.Round(nw), MathF.Round(nh));
                    _activeGuides.Clear();
                }
                else
                {
                    XeHudLayoutCore.SnapRectToGridAndPeers(
                        dragged.Id,
                        _dragStartRect.X + delta.X,
                        _dragStartRect.Y + delta.Y,
                        _dragStartRect.Width,
                        _dragStartRect.Height,
                        _layout.Cards,
                        sw,
                        sh,
                        snap,
                        _layout.GridSnapPx,
                        out float sx,
                        out float sy,
                        _activeGuides);
                    _dragLiveRect = new XeHudRect(sx, sy, _dragStartRect.Width, _dragStartRect.Height);
                }

                XeHudLayoutCore.UpdateAnchorFromScreenRect(
                    dragged,
                    _dragLiveRect.X,
                    _dragLiveRect.Y,
                    _dragLiveRect.Width,
                    _dragLiveRect.Height,
                    sw,
                    sh);
            }

            if (PlayerInput.PrimaryMouseButtonReleased() || !PlayerInput.PrimaryMouseButtonHeld())
            {
                if (_dragStarted)
                {
                    SaveLayout();
                    RebuildInspector();
                }
                _dragCardId = string.Empty;
                _dragStarted = false;
                _dragResizing = false;
                _activeGuides.Clear();
            }
        }

        private void DrawBackdrop(SpriteBatch sb, GUICustomComponent component)
        {
            int sw = Math.Max(320, GameMain.GraphicsWidth);
            int sh = Math.Max(240, GameMain.GraphicsHeight);
            Vector2 mouse = PlayerInput.MousePosition;

            // Subtle viewport engineering grid
            GUI.DrawRectangle(sb, new Rectangle(0, 0, sw, sh), XeUiPalette.WithAlpha(XeUiPalette.PanelDeep, 145), isFilled: true);
            Color gridClr = XeUiPalette.WithAlpha(XeUiPalette.DividerFaint, 42);
            const int step = 32;
            for (int x = step; x < sw; x += step)
            {
                GUI.DrawLine(sb, new Vector2(x, 0), new Vector2(x, sh), gridClr);
            }
            for (int y = step; y < sh; y += step)
            {
                GUI.DrawLine(sb, new Vector2(0, y), new Vector2(sw, y), gridClr);
            }

            // Read-only reference outlines for Vanilla Barotrauma HUD areas (non-intrusive placement guide)
            DrawSafeZoneRef(sb, HUDLayoutSettings.CrewArea, TextManager.Get("xe.hud.safezone.crew").Fallback("Vanilla Crew HUD").Value);
            DrawSafeZoneRef(sb, HUDLayoutSettings.ChatBoxArea, TextManager.Get("xe.hud.safezone.chat").Fallback("Vanilla Chat").Value);
            DrawSafeZoneRef(sb, HUDLayoutSettings.InventoryAreaLower, TextManager.Get("xe.hud.safezone.inv").Fallback("Vanilla Hotbar").Value);
            DrawSafeZoneRef(sb, HUDLayoutSettings.HealthBarArea, TextManager.Get("xe.hud.safezone.health").Fallback("Vanilla Health").Value);

            var snap = _dataProvider.GetSnapshot(Character.Controlled, _layout);
            for (int i = 0; i < _layout.Cards.Count; i++)
            {
                var card = _layout.Cards[i];
                if (card == null) { continue; }
                var r = XeHudLayoutCore.ResolveScreenRect(card, sw, sh);
                bool isSel = string.Equals(card.Id, _selectedCardId, StringComparison.Ordinal);
                bool isHov = mouse.X >= r.X && mouse.X <= r.Right && mouse.Y >= r.Y && mouse.Y <= r.Bottom;
                XeHudOverlayRenderer.DrawCard(sb, card, r, snap, _dataProvider, isEditMode: true, isSel, isHov);
            }

            var toastRect = GetToastPreviewRect(sw, sh);
            bool toastHov = _draggingToast || (mouse.X >= toastRect.X && mouse.X <= toastRect.Right && mouse.Y >= toastRect.Y && mouse.Y <= toastRect.Bottom);
            DrawToastAnchorPreview(sb, toastRect, toastHov);

            // Cyan alignment guides while dragging
            for (int i = 0; i < _activeGuides.Count; i++)
            {
                var g = _activeGuides[i];
                if (g.IsVertical)
                {
                    GUI.DrawLine(sb, new Vector2(g.Coord, 0f), new Vector2(g.Coord, sh), Color.Cyan * 0.78f, width: 1.5f);
                }
                else
                {
                    GUI.DrawLine(sb, new Vector2(0f, g.Coord), new Vector2(sw, g.Coord), Color.Cyan * 0.78f, width: 1.5f);
                }
            }
        }

        private XeHudRect GetToastPreviewRect(int sw, int sh)
        {
            XeHudLayoutCore.ComputeToastPreviewSize(GUI.Scale, out float w, out float h);
            return XeHudLayoutCore.ResolveToastRect(_layout, w, h, sw, sh);
        }

        private void DrawToastAnchorPreview(SpriteBatch sb, XeHudRect r, bool highlighted)
        {
            var box = new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
            Color border = highlighted ? XeUiPalette.StatusGreenSoft : XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 165);
            GUI.DrawRectangle(sb, box, XeUiPalette.WithAlpha(XeUiPalette.PanelCard, (byte)(highlighted ? 220 : 175)), isFilled: true);
            GUI.DrawRectangle(sb, box, border, isFilled: false, thickness: highlighted ? 1.5f : 1f);

            if (GUIStyle.SmallFont != null)
            {
                string label = TextManager.Get("xe.hud.toast.anchor").Fallback("Toast Notifications").Value;
                string corner = _layout.ToastAnchor switch
                {
                    XeHudAnchor.TopLeft => "TL",
                    XeHudAnchor.TopRight => "TR",
                    XeHudAnchor.BottomLeft => "BL",
                    _ => "BR"
                };
                string txt = $"{label} ({corner} {_layout.ToastOffsetX:0},{_layout.ToastOffsetY:0})";
                float maxTextW = Math.Max(40f, box.Width - 16f);
                Vector2 sz = GUIStyle.SmallFont.MeasureString(txt);
                float textScale = sz.X > maxTextW ? Math.Max(0.65f, maxTextW / sz.X) : 1f;
                if (sz.X * textScale > maxTextW && txt.Length > 6)
                {
                    while (txt.Length > 6 && GUIStyle.SmallFont.MeasureString(txt + "...").X * textScale > maxTextW)
                    {
                        txt = txt.Substring(0, txt.Length - 1);
                    }
                    txt += "...";
                    sz = GUIStyle.SmallFont.MeasureString(txt);
                }
                float tx = box.X + MathF.Max(8f, (box.Width - sz.X * textScale) * 0.5f);
                float ty = box.Y + MathF.Max(4f, (box.Height - sz.Y * textScale) * 0.5f);
                GUIStyle.SmallFont.DrawString(sb, txt, new Vector2(tx, ty), XeUiPalette.WithAlpha(XeUiPalette.TextPrimary, 235), 0f, Vector2.Zero, textScale, SpriteEffects.None, 0f);
            }
        }

        private static void DrawSafeZoneRef(SpriteBatch sb, Rectangle rect, string label)
        {
            if (rect.Width <= 8 || rect.Height <= 8) { return; }
            Color clr = XeUiPalette.WithAlpha(XeUiPalette.TextMutedGray, 58);
            GUI.DrawRectangle(sb, rect, clr, isFilled: false, thickness: 1f);
            if (GUIStyle.SmallFont != null && rect.Width >= 60)
            {
                GUIStyle.SmallFont.DrawString(sb, label, new Vector2(rect.X + 4, rect.Y + 2), XeUiPalette.WithAlpha(XeUiPalette.TextSlateCyan, 95));
            }
        }

        private XeHudCardConfig? FindSelectedCard() => FindCardById(_selectedCardId);

        private XeHudCardConfig? FindCardById(string id)
        {
            if (string.IsNullOrEmpty(id)) { return null; }
            for (int i = 0; i < _layout.Cards.Count; i++)
            {
                if (string.Equals(_layout.Cards[i].Id, id, StringComparison.Ordinal))
                {
                    return _layout.Cards[i];
                }
            }
            return null;
        }

        private void FlushTextBoxes()
        {
            if (FindSelectedCard() is { } card)
            {
                if (_cardTitleBox != null) { card.Title = (_cardTitleBox.Text ?? string.Empty).Trim(); }
                if (_cardNoteBox != null && card.Kind == XeHudCardKind.TextNote) { card.Text = (_cardNoteBox.Text ?? string.Empty).Trim(); }
            }
        }

        private void SaveLayout()
        {
            _onSave(_layout);
        }


    }
}
#endif
