#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Lightweight floating configuration dialog opened when clicking a vanilla textdisplay/numberdisplay
    /// with the XE Linker. Supports item search, ghost-drop marking, and cloning from existing displays.
    /// </summary>
    public static class XeVanillaDisplayUiBuilder
    {
        private static ushort _activeDisplayId;
        private static GUIFrame? _rootFrame;
        private static XeVanillaDisplayBinding _working = new();
        private static XeItemPickerHelper? _picker;
        private static GUITextBox? _customLabelBox;
        private static GUITextBlock? _previewTextBlock;
        private static GUITextBox? _thresholdBox;
        private static bool _updatingThresholdBox;
        private static GUIButton? _formatCountBtn;
        private static GUIButton? _formatNameCountBtn;
        private static GUIButton? _formatAlertBtn;
        private static GUITickBox? _usableTick;
        private static GUIFrame? _cloneOverlay;
        private static GUIListBox? _cloneList;
        private static GUITextBlock? _feedbackLabel;
        private static double _feedbackUntil;
        private static int _lastGraphicsW;
        private static int _lastGraphicsH;
        private static bool _subscribed;

        public static bool IsOpen => _activeDisplayId != 0 && _rootFrame != null;

        public static void OpenForDisplay(ushort displayItemId)
        {
            if (displayItemId == 0 || Entity.FindEntityByID(displayItemId) is not Item item || !XeVanillaDisplayService.IsVanillaDisplay(item))
            {
                return;
            }

            _activeDisplayId = displayItemId;
            if (XeVanillaDisplayService.TryGetBinding(displayItemId, out var existing))
            {
                _working = existing.Clone();
            }
            else
            {
                _working = new XeVanillaDisplayBinding { DisplayItemId = displayItemId };
            }

            EnsureSubscribed();
            BuildFrame();
            XeCommandBus.RequestDisplayDirectory(displayItemId);
        }

        public static void ClosePopup()
        {
            _activeDisplayId = 0;
            if (_rootFrame != null)
            {
                _rootFrame.Visible = false;
                _rootFrame.Parent?.RemoveChild(_rootFrame);
                _rootFrame = null;
            }
            _cloneOverlay = null;
            _cloneList = null;
            _picker = null;
            _customLabelBox = null;
            _thresholdBox = null;
            _formatCountBtn = null;
            _formatNameCountBtn = null;
            _formatAlertBtn = null;
            _usableTick = null;
            _feedbackLabel = null;
            _previewTextBlock = null;
            _feedbackUntil = 0;
            if (_subscribed)
            {
                XeCommandBus.OnDisplayDirectoryReady -= OnDirectoryReady;
                XeCommandBus.OnCommandFeedback -= OnFeedback;
                _subscribed = false;
            }
        }

        public static void HandleUpdate(float deltaTime, Character? character)
        {
            if (!IsOpen) { return; }

            if (!XeRuntime.IsActiveGameplayContext() ||
                GUI.PauseMenuOpen ||
                GUI.DisableHUD ||
                character == null ||
                character != Character.Controlled ||
                character.Removed ||
                character.IsDead ||
                character.IsIncapacitated ||
                CharacterHUD.IsCampaignInterfaceOpen)
            {
                ClosePopup();
                return;
            }

            bool isTyping = GUI.KeyboardDispatcher.Subscriber != null;
            if (!isTyping && PlayerInput.KeyHit(Keys.Escape))
            {
                ClosePopup();
                return;
            }

            if (Entity.FindEntityByID(_activeDisplayId) is not Item item || !XeVanillaDisplayService.IsVanillaDisplay(item))
            {
                ClosePopup();
                return;
            }

            if (_lastGraphicsW != GameMain.GraphicsWidth || _lastGraphicsH != GameMain.GraphicsHeight)
            {
                BuildFrame();
            }

            if (_feedbackLabel != null && _feedbackUntil > 0 && Timing.TotalTime >= _feedbackUntil)
            {
                _feedbackLabel.Text = string.Empty;
                _feedbackUntil = 0;
            }

            _picker?.UpdateTick();
        }

        public static void HandleAddToGUIUpdateList(Character? character)
        {
            if (!IsOpen || GUI.DisableHUD || character == null || character != Character.Controlled)
            {
                return;
            }
            _rootFrame?.AddToGUIUpdateList();
        }

        public static void HandleDraw(SpriteBatch spriteBatch)
        {
            if (!IsOpen || GUI.DisableHUD || _rootFrame == null) { return; }
            _rootFrame.DrawManually(spriteBatch);
        }

        private static void EnsureSubscribed()
        {
            if (_subscribed) { return; }
            _subscribed = true;
            XeCommandBus.OnDisplayDirectoryReady += OnDirectoryReady;
            XeCommandBus.OnCommandFeedback += OnFeedback;
        }

        private static void OnFeedback(ushort entityId, XeCommandResult result)
        {
            if (!IsOpen || entityId != _activeDisplayId || _feedbackLabel == null) { return; }
            _feedbackLabel.Text = TerminalViewModel.FormatFeedback(result);
            _feedbackLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
            _feedbackUntil = Timing.TotalTime + 3.0;
        }

        private static void OnDirectoryReady(ushort reqId, List<XeDisplayDirectoryEntry> entries)
        {
            if (!IsOpen || reqId != _activeDisplayId || _cloneList == null) { return; }
            _cloneList.ClearChildren();
            int rowW = Math.Max(180, _cloneList.Content.Rect.Width - 2);
            int rowH = Math.Max(30, GUI.IntScale(32f));

            int added = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.IsVanillaDisplay)
                {
                    var b = XeVanillaDisplayCodec.DeserializeBinding(entry.PayloadJson);
                    if (string.IsNullOrWhiteSpace(b.TargetItemId)) { continue; }
                    ItemPrefab? targetPrefab = null;
                    ItemPrefab.Prefabs?.TryGet(new Identifier(b.TargetItemId), out targetPrefab);
                    var row = XeUiKit.CreateItemRow(
                        _cloneList.Content.RectTransform,
                        rowW,
                        rowH,
                        targetPrefab,
                        entry.Label,
                        Color.LightCyan,
                        targetPrefab?.Name?.Value ?? b.TargetItemId,
                        GUIStyle.TextColorDim,
                        b);
                    row.Color = XeUiPalette.BorderSubtle;
                    added++;
                }
                else
                {
                    var cfg = XeDisplayConfigCodec.Deserialize(entry.PayloadJson);
                    for (int w = 0; w < cfg.Widgets.Count; w++)
                    {
                        var wg = cfg.Widgets[w];
                        if (string.IsNullOrWhiteSpace(wg.TargetItemId)) { continue; }
                        var derived = new XeVanillaDisplayBinding
                        {
                            DisplayItemId = _activeDisplayId,
                            TargetItemId = wg.TargetItemId,
                            OnlyCountUsable = wg.OnlyCountUsable,
                            LowThreshold = wg.Threshold,
                            Format = XeVanillaDisplayFormat.NameAndCount
                        };
                        ItemPrefab? targetPrefab = null;
                        ItemPrefab.Prefabs?.TryGet(new Identifier(wg.TargetItemId), out targetPrefab);
                        string itemName = targetPrefab?.Name?.Value ?? wg.TargetItemId;
                        var row = XeUiKit.CreateItemRow(
                            _cloneList.Content.RectTransform,
                            rowW,
                            rowH,
                            targetPrefab,
                            entry.Label,
                            GUIStyle.TextColorBright,
                            itemName,
                            GUIStyle.TextColorDim,
                            derived);
                        row.Color = XeUiPalette.BorderSubtle;
                        added++;
                    }
                }
            }

            if (added == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(rowW, 26), _cloneList.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.display.clone.empty").Fallback("No configured displays found on sub"),
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.Center)
                {
                    CanBeFocused = false
                };
            }
            XeUiKit.FlushListBox(_cloneList, 0f);
        }

        private static void BuildFrame()
        {
            if (_rootFrame != null)
            {
                _rootFrame.Visible = false;
                _rootFrame.Parent?.RemoveChild(_rootFrame);
                _rootFrame = null;
            }
            _lastGraphicsW = GameMain.GraphicsWidth;
            _lastGraphicsH = GameMain.GraphicsHeight;

            int w = Math.Clamp((int)(_lastGraphicsW * 0.37f), 470, 640);
            int h = Math.Clamp((int)(_lastGraphicsH * 0.62f), 470, 620);
            _rootFrame = new GUIFrame(new RectTransform(new Point(w, h), GUI.Canvas, Anchor.Center), style: "GUIFrame")
            {
                CanBeFocused = true
            };
            // Solid dark matte backing plate inside vanilla GUIFrame bezel so world/HUD text does not bleed through
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.972f), _rootFrame.RectTransform, Anchor.Center), null)
            {
                Color = XeUiPalette.PanelDark,
                CanBeFocused = false
            };

            var outer = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.94f), _rootFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.014f
            };

            // Header bar
            var headerRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.075f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.62f, 1f), headerRow.RectTransform),
                TextManager.GetWithVariables("xe.vanilladisplay.title", ("%1", _activeDisplayId.ToString())).Fallback($"XE Wireless Display #{_activeDisplayId}"),
                Color.Cyan,
                GUIStyle.SubHeadingFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var cloneBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.26f, 1f), headerRow.RectTransform), TextManager.Get("xe.display.clone.btn").Fallback("Copy Screen"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    if (_cloneOverlay != null)
                    {
                        _cloneOverlay.Visible = !_cloneOverlay.Visible;
                        if (_cloneOverlay.Visible)
                        {
                            XeUiKit.FlushLayout(_cloneOverlay, commitVisible: true);
                            XeCommandBus.RequestDisplayDirectory(_activeDisplayId);
                        }
                    }
                    return true;
                };
            });
            cloneBtn.TextBlock.AutoScaleHorizontal = true;

            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.85f, 0.85f), headerRow.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton"), _w =>
            {
                _w.OnClicked = (_, _) => { ClosePopup(); return true; };
            });

            // Live Vanilla DigitalFrameDark Preview Bar
            var previewRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.115f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.24f, 1f), previewRow.RectTransform),
                TextManager.Get("xe.vanilladisplay.preview").Fallback("Live Preview"),
                GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var digitalScreen = new GUIFrame(new RectTransform(new Vector2(0.76f, 0.96f), previewRow.RectTransform), "DigitalFrameDark")
            {
                Color = XeUiPalette.WithAlpha(XeUiPalette.NeutralBtn, 255),
                CanBeFocused = false
            };
            _previewTextBlock = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.86f), digitalScreen.RectTransform, Anchor.Center),
                "--",
                XeUiPalette.AccentTealBright,
                GUIStyle.SubHeadingFont,
                Alignment.Center)
            {
                Padding = new Vector4(4, 0, 4, 0),
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Item picker (Search + Ghost Drop)
            _picker = new XeItemPickerHelper(_activeDisplayId, itemId =>
            {
                _working.TargetItemId = itemId;
                RefreshControls();
            });
            _picker.Build(outer, 0.38f, _working.TargetItemId);

            // Custom label row
            var lblRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.072f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), lblRow.RectTransform), TextManager.Get("xe.vanilladisplay.label").Fallback("Custom Label"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            _customLabelBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(0.72f, 1f), lblRow.RectTransform), _working.CustomLabel ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true), _w =>
            {
                _w.OverflowClip = true;
            });
            _customLabelBox.OnTextChanged += (_, txt) =>
            {
                _working.CustomLabel = txt ?? string.Empty;
                RefreshPreview();
                return true;
            };

            // Format row
            var fmtRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.072f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            _formatCountBtn = MakeFormatBtn(fmtRow, 0.22f, XeVanillaDisplayFormat.CountOnly, "xe.vanilladisplay.fmt.count", "Count");
            _formatNameCountBtn = MakeFormatBtn(fmtRow, 0.25f, XeVanillaDisplayFormat.NameAndCount, "xe.vanilladisplay.fmt.namecount", "Name: Count");
            _formatAlertBtn = MakeFormatBtn(fmtRow, 0.23f, XeVanillaDisplayFormat.CompactAlert, "xe.vanilladisplay.fmt.alert", "Alert");
            _usableTick = XeUiKit.Init(XeUiKit.CreateTickBox(new RectTransform(new Vector2(0.30f, 1f), fmtRow.RectTransform), TextManager.Get("xe.emitter.usableonly").Fallback("Usable Only"), GUIStyle.SmallFont), _w =>
            {
                _w.OnSelected = box =>
                {
                    _working.OnlyCountUsable = box.Selected;
                    RefreshControls();
                    return true;
                };
            });
            _usableTick.TextBlock.AutoScaleHorizontal = true;

            // Threshold row
            var thrRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.072f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), thrRow.RectTransform), TextManager.Get("xe.vanilladisplay.threshold").Fallback("Low Warn <="), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeDeltaBtn(thrRow, 0.13f, "-10", -10);
            MakeDeltaBtn(thrRow, 0.12f, "-1", -1);
            _thresholdBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(0.22f, 1f), thrRow.RectTransform), _working.LowThreshold.ToString(), null, null, Alignment.Center, wrap: false, "", null, createClearButton: false), _w =>
            {
                _w.OverflowClip = true;
            });
            _thresholdBox.OnTextChanged += (_, txt) =>
            {
                if (_updatingThresholdBox) { return true; }
                if (int.TryParse((txt ?? string.Empty).Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int val))
                {
                    _working.LowThreshold = Math.Clamp(val, 0, 999999);
                    RefreshPreview();
                }
                return true;
            };
            _thresholdBox.OnDeselected += (_, _) => SyncThresholdBox();
            _thresholdBox.OnEnterPressed += (tb, _) => { tb.Deselect(); return true; };
            MakeDeltaBtn(thrRow, 0.12f, "+1", 1);
            MakeDeltaBtn(thrRow, 0.13f, "+10", 10);

            // Action row
            var actRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.082f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var bindBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.40f, 1f), actRow.RectTransform), TextManager.Get("xe.vanilladisplay.save").Fallback("Save & Bind"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    if (_customLabelBox != null) _working.CustomLabel = _customLabelBox.Text ?? string.Empty;
                    _working.DisplayItemId = _activeDisplayId;
                    XeCommandBus.RequestVanillaDisplayBind(_activeDisplayId, unbind: false, _working.Clone(), Character.Controlled);
                    return true;
                };
            });
            bindBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyPrimaryButtonStyle(bindBtn);

            var unbindBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.32f, 1f), actRow.RectTransform), TextManager.Get("xe.vanilladisplay.unbind").Fallback("Unbind"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    var prev = _working.Clone();
                    ushort dispId = _activeDisplayId;
                    XeCommandBus.RequestVanillaDisplayBind(dispId, unbind: true, null, Character.Controlled);
                    XeToastOverlay.SuppressNextServerOkEcho();
                    XeToastOverlay.Show(
                        TextManager.Get("xe.vanilladisplay.unbound.toast").Fallback("Display unbound").Value,
                        XeToastTone.Undoable,
                        () => XeCommandBus.RequestVanillaDisplayBind(dispId, unbind: false, prev, Character.Controlled));
                    return true;
                };
            });
            unbindBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.ApplyDangerButtonStyle(unbindBtn);

            var doneBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.24f, 1f), actRow.RectTransform), TextManager.Get("xe.ui.close").Fallback("Close"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) => { ClosePopup(); return true; };
            });
            doneBtn.TextBlock.AutoScaleHorizontal = true;

            _feedbackLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.052f), outer.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Inline Clone-From-Existing overlay (initially hidden, solid dark matte backing)
            _cloneOverlay = new GUIFrame(new RectTransform(new Vector2(0.88f, 0.64f), _rootFrame.RectTransform, Anchor.Center), style: "GUIFrame")
            {
                Visible = false,
                IgnoreLayoutGroups = true,
                CanBeFocused = true
            };
            new GUIFrame(new RectTransform(new Vector2(0.984f, 0.972f), _cloneOverlay.RectTransform, Anchor.Center), null)
            {
                Color = XeUiPalette.PanelDark,
                CanBeFocused = false
            };
            var cloneLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.90f), _cloneOverlay.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            var cloneHeader = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), cloneLayout.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.88f, 1f), cloneHeader.RectTransform), TextManager.Get("xe.display.clone.title").Fallback("Select Existing Screen to Copy"), Color.Cyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.85f, 0.85f), cloneHeader.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight), Alignment.Center, "GUICancelButton"), _w =>
            {
                _w.OnClicked = (_, _) => { if (_cloneOverlay != null) _cloneOverlay.Visible = false; return true; };
            });

            var cloneHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.82f), cloneLayout.RectTransform), "InnerFrameDark");
            _cloneList = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.96f), cloneHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
            {
                _w.ScrollBarVisible = true;
                _w.KeepSpaceForScrollBar = true;
                _w.Spacing = 3;
                _w.OnSelected = (_, userData) =>
                {
                    if (userData is XeVanillaDisplayBinding b)
                    {
                        _working = b.Clone();
                        _working.DisplayItemId = _activeDisplayId;
                        _picker?.SetSelectedItem(_working.TargetItemId);
                        if (_customLabelBox != null) _customLabelBox.Text = _working.CustomLabel ?? string.Empty;
                        RefreshControls();
                        if (_cloneOverlay != null) _cloneOverlay.Visible = false;
                    }
                    return true;
                };
            });

            RefreshControls();
        }

        private static GUIButton MakeFormatBtn(GUILayoutGroup row, float w, XeVanillaDisplayFormat fmt, string key, string fallback)
        {
            var btn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(w, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    _working.Format = fmt;
                    RefreshControls();
                    return true;
                };
            });
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private static void MakeDeltaBtn(GUILayoutGroup row, float w, string label, int delta)
        {
            var btn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(w, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.OnClicked = (_, _) =>
                {
                    _working.LowThreshold = Math.Clamp(_working.LowThreshold + delta, 0, 999999);
                    RefreshControls();
                    return true;
                };
            });
            btn.TextBlock.AutoScaleHorizontal = true;
        }

        private static void ApplyFormatButtonVisual(GUIButton? btn, bool active)
        {
            XeUiKit.ApplyAccentToggleStyle(btn, active);
        }

        private static void SyncThresholdBox()
        {
            if (_thresholdBox == null) { return; }
            _updatingThresholdBox = true;
            try { _thresholdBox.Text = _working.LowThreshold.ToString(); }
            finally { _updatingThresholdBox = false; }
        }

        private static void RefreshControls()
        {
            SyncThresholdBox();
            ApplyFormatButtonVisual(_formatCountBtn, _working.Format == XeVanillaDisplayFormat.CountOnly);
            ApplyFormatButtonVisual(_formatNameCountBtn, _working.Format == XeVanillaDisplayFormat.NameAndCount);
            ApplyFormatButtonVisual(_formatAlertBtn, _working.Format == XeVanillaDisplayFormat.CompactAlert);
            if (_usableTick != null)
            {
                _usableTick.SetSelected(_working.OnlyCountUsable, callOnSelected: false);
            }
            RefreshPreview();
        }

        private static readonly Identifier NumberDisplayPrefabId = new("numberdisplay");

        private static void RefreshPreview()
        {
            if (_previewTextBlock == null) { return; }

            if (string.IsNullOrWhiteSpace(_working.TargetItemId))
            {
                _previewTextBlock.Font = GUIStyle.SmallFont;
                _previewTextBlock.Text = TextManager.Get("xe.vanilladisplay.preview.none").Fallback("Select an item to preview readout");
                _previewTextBlock.TextColor = GUIStyle.TextColorDim;
                return;
            }

            string targetId = _working.TargetItemId.Trim();
            string resolvedName = targetId;
            if (ItemPrefab.Prefabs != null &&
                ItemPrefab.Prefabs.TryGet(new Identifier(targetId), out var prefab) &&
                !string.IsNullOrWhiteSpace(prefab.Name?.Value))
            {
                resolvedName = prefab.Name.Value;
            }

            int count = _picker?.GetCachedStock(targetId) ?? 0;
            bool isNumberDisplay = Entity.FindEntityByID(_activeDisplayId) is Item dispItem &&
                                   dispItem.Prefab?.Identifier == NumberDisplayPrefabId;
            string formatted = XeVanillaDisplayCodec.FormatDisplayText(_working, resolvedName, count, gridOnline: true, isCompactNumberDisplay: isNumberDisplay);
            int alertLevel = XeVanillaDisplayCodec.EvaluateAlertLevel(count, _working.LowThreshold, gridOnline: true);

            _previewTextBlock.Font = IsSevenSegmentSafe(formatted) && GUIStyle.DigitalFont != null
                ? GUIStyle.DigitalFont
                : (GUIStyle.SubHeadingFont ?? GUIStyle.Font);
            _previewTextBlock.Text = string.IsNullOrEmpty(formatted) ? "--" : formatted;
            _previewTextBlock.TextColor = alertLevel switch
            {
                1 => GUIStyle.Red,
                2 => GUIStyle.Orange,
                _ => XeUiPalette.AccentTealBright
            };
        }

        private static bool IsSevenSegmentSafe(string? text)
        {
            if (string.IsNullOrEmpty(text)) { return false; }
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool ok = (c >= '0' && c <= '9') || c == '-' || c == '.' || c == ':' || c == ' ' || c == '/' || c == '%' || c == '!';
                if (!ok) { return false; }
            }
            return true;
        }
    }
}
#endif
