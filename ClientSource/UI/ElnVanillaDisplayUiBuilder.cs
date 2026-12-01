#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using ELN.Core;
using ELN.Display;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace ELN.UI
{
    /// <summary>
    /// Lightweight floating configuration dialog opened when clicking a vanilla textdisplay/numberdisplay
    /// with the ELN Linker. Supports item search, ghost-drop marking, and cloning from existing displays.
    /// </summary>
    public static class ElnVanillaDisplayUiBuilder
    {
        private static ushort _activeDisplayId;
        private static GUIFrame? _rootFrame;
        private static ElnVanillaDisplayBinding _working = new();
        private static ElnItemPickerHelper? _picker;
        private static GUITextBox? _customLabelBox;
        private static GUITextBlock? _thresholdLabel;
        private static GUIButton? _formatCountBtn;
        private static GUIButton? _formatNameCountBtn;
        private static GUIButton? _formatAlertBtn;
        private static GUIButton? _usableBtn;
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
            if (displayItemId == 0 || Entity.FindEntityByID(displayItemId) is not Item item || !ElnVanillaDisplayService.IsVanillaDisplay(item))
            {
                return;
            }

            _activeDisplayId = displayItemId;
            if (ElnVanillaDisplayService.TryGetBinding(displayItemId, out var existing))
            {
                _working = existing.Clone();
            }
            else
            {
                _working = new ElnVanillaDisplayBinding { DisplayItemId = displayItemId };
            }

            EnsureSubscribed();
            BuildFrame();
            ElnCommandBus.RequestDisplayDirectory(displayItemId);
        }

        public static void ClosePopup()
        {
            _activeDisplayId = 0;
            _rootFrame = null;
            _cloneOverlay = null;
            _cloneList = null;
            _picker = null;
            _feedbackUntil = 0;
            if (_subscribed)
            {
                ElnCommandBus.OnDisplayDirectoryReady -= OnDirectoryReady;
                ElnCommandBus.OnCommandFeedback -= OnFeedback;
                _subscribed = false;
            }
        }

        public static void HandleUpdate(float deltaTime, Character? character)
        {
            if (!IsOpen) { return; }

            if (GameMain.GameSession == null ||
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

            if (Entity.FindEntityByID(_activeDisplayId) is not Item item || !ElnVanillaDisplayService.IsVanillaDisplay(item))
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
            ElnCommandBus.OnDisplayDirectoryReady += OnDirectoryReady;
            ElnCommandBus.OnCommandFeedback += OnFeedback;
        }

        private static void OnFeedback(ushort entityId, ElnCommandResult result)
        {
            if (!IsOpen || entityId != _activeDisplayId || _feedbackLabel == null) { return; }
            _feedbackLabel.Text = TerminalViewModel.FormatFeedback(result);
            _feedbackLabel.TextColor = result.Success ? GUIStyle.Green : GUIStyle.Red;
            _feedbackUntil = Timing.TotalTime + 3.0;
        }

        private static void OnDirectoryReady(ushort reqId, List<ElnDisplayDirectoryEntry> entries)
        {
            if (!IsOpen || reqId != _activeDisplayId || _cloneList == null) { return; }
            _cloneList.ClearChildren();
            int rowW = Math.Max(180, _cloneList.Content.Rect.Width - 18);

            int added = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.IsVanillaDisplay)
                {
                    var b = ElnVanillaDisplayCodec.DeserializeBinding(entry.PayloadJson);
                    if (string.IsNullOrWhiteSpace(b.TargetItemId)) { continue; }
                    new GUITextBlock(new RectTransform(new Point(rowW, 24), _cloneList.Content.RectTransform), entry.Label, Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
                    {
                        UserData = b,
                        AutoScaleHorizontal = true
                    };
                    added++;
                }
                else
                {
                    var cfg = ElnDisplayConfigCodec.Deserialize(entry.PayloadJson);
                    for (int w = 0; w < cfg.Widgets.Count; w++)
                    {
                        var wg = cfg.Widgets[w];
                        if (string.IsNullOrWhiteSpace(wg.TargetItemId)) { continue; }
                        var derived = new ElnVanillaDisplayBinding
                        {
                            DisplayItemId = _activeDisplayId,
                            TargetItemId = wg.TargetItemId,
                            OnlyCountUsable = wg.OnlyCountUsable,
                            LowThreshold = wg.Threshold,
                            Format = ElnVanillaDisplayFormat.NameAndCount
                        };
                        string text = $"{entry.Label} -> {wg.TargetItemId}";
                        new GUITextBlock(new RectTransform(new Point(rowW, 24), _cloneList.Content.RectTransform), text, GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
                        {
                            UserData = derived,
                            AutoScaleHorizontal = true
                        };
                        added++;
                    }
                }
            }

            if (added == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(rowW, 26), _cloneList.Content.RectTransform),
                    TextManager.Get("eln.display.clone.empty").Fallback("No configured displays found on sub"),
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.Center)
                {
                    CanBeFocused = false
                };
            }
        }

        private static void BuildFrame()
        {
            _lastGraphicsW = GameMain.GraphicsWidth;
            _lastGraphicsH = GameMain.GraphicsHeight;

            int w = Math.Clamp((int)(_lastGraphicsW * 0.36f), 460, 620);
            int h = Math.Clamp((int)(_lastGraphicsH * 0.56f), 430, 580);
            _rootFrame = new GUIFrame(new RectTransform(new Point(w, h), GUI.Canvas, Anchor.Center), style: "GUIFrame")
            {
                CanBeFocused = true
            };

            var outer = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.94f), _rootFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };

            // Header bar
            var headerRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(
                new RectTransform(new Vector2(0.62f, 1f), headerRow.RectTransform),
                TextManager.GetWithVariables("eln.vanilladisplay.title", ("%1", _activeDisplayId.ToString())).Fallback($"ELN Wireless Display #{_activeDisplayId}"),
                Color.Cyan,
                GUIStyle.SubHeadingFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var cloneBtn = new GUIButton(new RectTransform(new Vector2(0.26f, 1f), headerRow.RectTransform), TextManager.Get("eln.display.clone.btn").Fallback("Copy Screen"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (_cloneOverlay != null)
                    {
                        _cloneOverlay.Visible = !_cloneOverlay.Visible;
                        if (_cloneOverlay.Visible)
                        {
                            ElnCommandBus.RequestDisplayDirectory(_activeDisplayId);
                        }
                    }
                    return true;
                }
            };
            cloneBtn.TextBlock.AutoScaleHorizontal = true;

            var closeX = new GUIButton(new RectTransform(new Vector2(0.10f, 1f), headerRow.RectTransform), "X", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) => { ClosePopup(); return true; }
            };
            closeX.TextBlock.AutoScaleHorizontal = true;

            // Item picker (Search + Ghost Drop)
            _picker = new ElnItemPickerHelper(_activeDisplayId, itemId =>
            {
                _working.TargetItemId = itemId;
            });
            _picker.Build(outer, 0.44f, _working.TargetItemId);

            // Custom label row
            var lblRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), lblRow.RectTransform), TextManager.Get("eln.vanilladisplay.label").Fallback("Custom Label"), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            _customLabelBox = new GUITextBox(new RectTransform(new Vector2(0.72f, 1f), lblRow.RectTransform), _working.CustomLabel ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true)
            {
                OverflowClip = true
            };
            _customLabelBox.OnTextChanged += (_, txt) =>
            {
                _working.CustomLabel = txt ?? string.Empty;
                return true;
            };

            // Format row
            var fmtRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            _formatCountBtn = MakeFormatBtn(fmtRow, 0.24f, ElnVanillaDisplayFormat.CountOnly, "eln.vanilladisplay.fmt.count", "Count");
            _formatNameCountBtn = MakeFormatBtn(fmtRow, 0.28f, ElnVanillaDisplayFormat.NameAndCount, "eln.vanilladisplay.fmt.namecount", "Name: Count");
            _formatAlertBtn = MakeFormatBtn(fmtRow, 0.26f, ElnVanillaDisplayFormat.CompactAlert, "eln.vanilladisplay.fmt.alert", "Alert");
            _usableBtn = new GUIButton(new RectTransform(new Vector2(0.22f, 1f), fmtRow.RectTransform), string.Empty, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    _working.OnlyCountUsable = !_working.OnlyCountUsable;
                    RefreshControls();
                    return true;
                }
            };
            _usableBtn.TextBlock.AutoScaleHorizontal = true;

            // Threshold row
            var thrRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.015f
            };
            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), thrRow.RectTransform), TextManager.Get("eln.vanilladisplay.threshold").Fallback("Low Warn <="), GUIStyle.TextColorNormal, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            MakeDeltaBtn(thrRow, 0.13f, "-10", -10);
            MakeDeltaBtn(thrRow, 0.12f, "-1", -1);
            _thresholdLabel = new GUITextBlock(new RectTransform(new Vector2(0.22f, 1f), thrRow.RectTransform), _working.LowThreshold.ToString(), GUIStyle.TextColorBright, GUIStyle.Font, Alignment.Center)
            {
                CanBeFocused = false
            };
            MakeDeltaBtn(thrRow, 0.12f, "+1", 1);
            MakeDeltaBtn(thrRow, 0.13f, "+10", 10);

            // Action row
            var actRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), outer.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };
            var bindBtn = new GUIButton(new RectTransform(new Vector2(0.40f, 1f), actRow.RectTransform), TextManager.Get("eln.vanilladisplay.save").Fallback("Save & Bind"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    if (_customLabelBox != null) _working.CustomLabel = _customLabelBox.Text ?? string.Empty;
                    _working.DisplayItemId = _activeDisplayId;
                    ElnCommandBus.RequestVanillaDisplayBind(_activeDisplayId, unbind: false, _working.Clone(), Character.Controlled);
                    return true;
                }
            };
            bindBtn.TextBlock.AutoScaleHorizontal = true;

            var unbindBtn = new GUIButton(new RectTransform(new Vector2(0.32f, 1f), actRow.RectTransform), TextManager.Get("eln.vanilladisplay.unbind").Fallback("Unbind"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    ElnCommandBus.RequestVanillaDisplayBind(_activeDisplayId, unbind: true, null, Character.Controlled);
                    return true;
                }
            };
            unbindBtn.TextBlock.AutoScaleHorizontal = true;

            var doneBtn = new GUIButton(new RectTransform(new Vector2(0.24f, 1f), actRow.RectTransform), TextManager.Get("eln.ui.close").Fallback("Close"), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) => { ClosePopup(); return true; }
            };
            doneBtn.TextBlock.AutoScaleHorizontal = true;

            _feedbackLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), outer.RectTransform), string.Empty, GUIStyle.TextColorDim, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Inline Clone-From-Existing overlay (initially hidden)
            _cloneOverlay = new GUIFrame(new RectTransform(new Vector2(0.88f, 0.62f), _rootFrame.RectTransform, Anchor.Center), style: "GUIFrame")
            {
                Visible = false,
                CanBeFocused = true
            };
            var cloneLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.90f), _cloneOverlay.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };
            var cloneHeader = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.14f), cloneLayout.RectTransform), isHorizontal: true, Anchor.CenterLeft);
            new GUITextBlock(new RectTransform(new Vector2(0.82f, 1f), cloneHeader.RectTransform), TextManager.Get("eln.display.clone.title").Fallback("Select Existing Screen to Copy"), Color.Cyan, GUIStyle.SmallFont, Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
            var closeCloneBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), cloneHeader.RectTransform), "X", Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) => { if (_cloneOverlay != null) _cloneOverlay.Visible = false; return true; }
            };
            closeCloneBtn.TextBlock.AutoScaleHorizontal = true;

            _cloneList = new GUIListBox(new RectTransform(new Vector2(1f, 0.82f), cloneLayout.RectTransform), isHorizontal: false)
            {
                ScrollBarVisible = true,
                OnSelected = (_, userData) =>
                {
                    if (userData is ElnVanillaDisplayBinding b)
                    {
                        _working = b.Clone();
                        _working.DisplayItemId = _activeDisplayId;
                        _picker?.SetSelectedItem(_working.TargetItemId);
                        if (_customLabelBox != null) _customLabelBox.Text = _working.CustomLabel ?? string.Empty;
                        RefreshControls();
                        if (_cloneOverlay != null) _cloneOverlay.Visible = false;
                    }
                    return true;
                }
            };

            RefreshControls();
        }

        private static GUIButton MakeFormatBtn(GUILayoutGroup row, float w, ElnVanillaDisplayFormat fmt, string key, string fallback)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(w, 1f), row.RectTransform), TextManager.Get(key).Fallback(fallback), Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    _working.Format = fmt;
                    RefreshControls();
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
            return btn;
        }

        private static void MakeDeltaBtn(GUILayoutGroup row, float w, string label, int delta)
        {
            var btn = new GUIButton(new RectTransform(new Vector2(w, 1f), row.RectTransform), label, Alignment.Center, "GUIButtonSmall")
            {
                OnClicked = (_, _) =>
                {
                    _working.LowThreshold = Math.Clamp(_working.LowThreshold + delta, 0, 999999);
                    RefreshControls();
                    return true;
                }
            };
            btn.TextBlock.AutoScaleHorizontal = true;
        }

        private static void RefreshControls()
        {
            if (_thresholdLabel != null) _thresholdLabel.Text = _working.LowThreshold.ToString();
            if (_formatCountBtn != null) _formatCountBtn.Selected = _working.Format == ElnVanillaDisplayFormat.CountOnly;
            if (_formatNameCountBtn != null) _formatNameCountBtn.Selected = _working.Format == ElnVanillaDisplayFormat.NameAndCount;
            if (_formatAlertBtn != null) _formatAlertBtn.Selected = _working.Format == ElnVanillaDisplayFormat.CompactAlert;
            if (_usableBtn != null)
            {
                _usableBtn.Selected = _working.OnlyCountUsable;
                _usableBtn.Text = _working.OnlyCountUsable
                    ? TextManager.Get("eln.emitter.usableonly").Fallback("Usable")
                    : TextManager.Get("eln.display.allitems").Fallback("All");
            }
        }
    }
}
#endif
