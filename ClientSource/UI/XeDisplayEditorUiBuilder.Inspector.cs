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
            var typeDrop = XeUiKit.CreateDropDown(new RectTransform(new Vector2(0.50f, 1f), hdrRow.RectTransform), elementCount: XeDisplayWidgetRegistry.All.Count);
            for (int i = 0; i < XeDisplayWidgetRegistry.All.Count; i++)
            {
                var d = XeDisplayWidgetRegistry.All[i];
                typeDrop.AddItem(TextManager.Get(d.LabelKey).Fallback(d.FallbackLabel).Value, d.Type);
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

            var delBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(0.15f, 1f), hdrRow.RectTransform), TextManager.Get("xe.display.mode.del").Fallback("Del"), Alignment.Center, "GUIButtonSmall"), _w =>
            {
                _w.TextColor = GUIStyle.Red;
                _w.OnClicked = (_, _) =>
                {
                    CommitEdit(cfg =>
                    {
                        var target = FindWidgetById(cfg, widgetId);
                        if (target != null) { cfg.Widgets.Remove(target); }
                        _selectedWidgetId = string.Empty;
                    });
                    return true;
                };
            });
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
                    var mList = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.96f), mHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
                    {
                        _w.ScrollBarVisible = true;
                        _w.KeepSpaceForScrollBar = true;
                        _w.Spacing = 3;
                        _w.OnSelected = (_, userData) =>
                        {
                            if (userData is ushort mId)
                            {
                                CommitEdit(cfg => { var target = FindWidgetById(cfg, widgetId); if (target != null) target.TargetMachineId = mId; });
                            }
                            return true;
                        };
                    });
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
                    if (sub != null)
                    {
                        var subSnap = XenoEnergistics.Network.SubmarineEntityIndex.GetSnapshot(sub);
                        var seenMachines = new HashSet<ushort>();
                        void AddMachineCandidate(Item? cand)
                        {
                            if (cand == null || !seenMachines.Add(cand.ID)) { return; }
                            if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(cand) || cand.Submarine != sub) { return; }
                            if (cand.GetComponent<Reactor>() == null &&
                                cand.GetComponent<Fabricator>() == null &&
                                !Barotrauma.Items.Components.XeLinkerComponent.IsVanillaDeconstructor(cand) &&
                                cand.GetComponent<Pump>() == null)
                            {
                                return;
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
                        for (int i = 0; i < subSnap.Reactors.Count; i++) { AddMachineCandidate(subSnap.Reactors[i].Item); }
                        for (int i = 0; i < subSnap.Fabricators.Count; i++) { AddMachineCandidate(subSnap.Fabricators[i]); }
                        for (int i = 0; i < subSnap.Deconstructors.Count; i++) { AddMachineCandidate(subSnap.Deconstructors[i]); }
                        for (int i = 0; i < subSnap.NonXeMachines.Count; i++) { AddMachineCandidate(subSnap.NonXeMachines[i]); }
                        XeUiKit.FlushListBox(mList, 0f);
                    }
                    break;
                }
                case XeDisplayWidgetType.FaultList:
                {
                    var fHost = new GUIFrame(new RectTransform(new Vector2(1f, 0.74f), _inspectorHost.RectTransform), "InnerFrameDark");
                    var fList = XeUiKit.Init(XeUiKit.CreateListBox(new RectTransform(new Vector2(0.98f, 0.96f), fHost.RectTransform, Anchor.Center), isHorizontal: false), _w =>
                    {
                        _w.ScrollBarVisible = true;
                        _w.KeepSpaceForScrollBar = true;
                        _w.Spacing = 3;
                        _w.OnSelected = (_, userData) =>
                        {
                            if (userData is XeDisplayFaultEntry f && f.EntityId != 0)
                            {
                                XeCabinetLocatorOverlay.Highlight(new[] { f.EntityId }, f.Name, 14.0);
                            }
                            return true;
                        };
                    });
                    var panelItem = Entity.FindEntityByID(PanelId) as Item;
                    var snap = ResolveSnapshot();
                    var faults = snap?.Faults ?? (Authority.IsServerAuthority
                        ? XeDisplayTelemetryService.ScanSubmarineFaults(panelItem?.Submarine, 8)
                        : new List<XeDisplayFaultEntry>());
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

                    var lblBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(1f, 0.09f), _inspectorHost.RectTransform), w.Text ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true), _w =>
                    {
                        _w.OverflowClip = true;
                    });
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
                    var txtBox = XeUiKit.Init(XeUiKit.CreateTextBox(new RectTransform(new Vector2(1f, 0.09f), _inspectorHost.RectTransform), w.Text ?? string.Empty, null, null, Alignment.Left, wrap: false, "", null, createClearButton: true), _w =>
                    {
                        _w.OverflowClip = true;
                    });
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
                    string barText = snap == null
                        ? TextManager.Get("xe.status.offline").Fallback("Offline").Value
                        : (cap > 0.01f ? $"{stored * 0.06f:0}/{cap * 0.06f:0} kJ ({pct:0}%)" : TextManager.Get("xe.header.energyempty").Fallback("Energy: No Cells").Value);
                    new GUITextBlock(new RectTransform(Vector2.One, bar.RectTransform, Anchor.Center), barText, Color.White, GUIStyle.SmallFont, Alignment.Center)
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

            var mergeBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(1f, 0.085f), _inspectorHost.RectTransform),
                _working.Standalone
                    ? TextManager.Get("xe.display.standalone.on").Fallback("Mode: Standalone (No Merge)").Value
                    : TextManager.Get("xe.display.standalone.off").Fallback("Mode: Auto-Merge Enabled").Value,
                Alignment.Center,
                "GUIButtonSmall"), _w =>
            {
                _w.Selected = _working.Standalone;
                _w.TextColor = _working.Standalone ? GUIStyle.Yellow : XeUiPalette.StatusGreen;
                _w.OnClicked = (_, _) =>
                {
                    CommitEdit(c => c.Standalone = !c.Standalone);
                    return true;
                };
            });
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

            var hudEditorBtn = XeUiKit.Init(XeUiKit.CreateButton(new RectTransform(new Vector2(1f, 0.095f), _inspectorHost.RectTransform),
                TextManager.Get("xe.hud.openeditor.btn").Fallback("Open Screen HUD Free Canvas (Alt+H)").Value,
                Alignment.Center,
                "GUIButtonSmall"), _w =>
            {
                _w.TextColor = XeUiPalette.AccentTeal;
                _w.OnClicked = (_, _) =>
                {
                    XeHudOverlayController.OpenEditMode();
                    return true;
                };
            });
            hudEditorBtn.TextBlock.AutoScaleHorizontal = true;
            XeUiKit.FlushLayout(_inspectorHost, commitVisible: true);
        }
    }
}
#endif
