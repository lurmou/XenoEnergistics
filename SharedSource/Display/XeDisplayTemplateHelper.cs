using System;
using System.Collections.Generic;

namespace XenoEnergistics.Display
{
    /// <summary>
    /// Adaptive layout presets and grid manipulation helpers for 1x1-based wall display matrices.
    /// Zero dependency on client UI or rendering types.
    /// </summary>
    public static class XeDisplayTemplateHelper
    {
        public static void ApplyTemplate(XeDisplayConfig cfg, string templateId, int cols, int rows)
        {
            if (cfg == null) { return; }
            int c = Math.Max(1, cols);
            int r = Math.Max(1, rows);

            cfg.Widgets.Clear();
            switch (templateId)
            {
                case "clear":
                    return;

                case "stock_wall":
                {
                    string[] defaults = { "fuelrod", "weldingfueltank", "oxygentank", "antibleeding1", "steel", "copper", "plastic", "fpgacircuit" };
                    int idx = 0;
                    for (int row = 0; row < r; row++)
                    {
                        for (int col = 0; col < c; col++)
                        {
                            cfg.Widgets.Add(new XeDisplayWidgetConfig
                            {
                                Id = Guid.NewGuid().ToString("N")[..8],
                                Type = XeDisplayWidgetType.ItemStock,
                                Col = col,
                                Row = row,
                                ColSpan = 1,
                                RowSpan = 1,
                                TargetItemId = defaults[idx % defaults.Length],
                                OnlyCountUsable = true,
                                Threshold = 0
                            });
                            idx++;
                        }
                    }
                    return;
                }

                case "bridge_overview":
                {
                    if (c == 1 && r == 1)
                    {
                        cfg.Widgets.Add(Make(XeDisplayWidgetType.FaultList, 0, 0, 1, 1));
                        return;
                    }
                    if (c >= 2 && r == 1)
                    {
                        cfg.Widgets.Add(Make(XeDisplayWidgetType.FaultList, 0, 0, 1, 1));
                        cfg.Widgets.Add(Make(XeDisplayWidgetType.EnergyPool, 1, 0, c - 1, 1));
                        return;
                    }
                    if (c == 1 && r >= 2)
                    {
                        cfg.Widgets.Add(Make(XeDisplayWidgetType.FaultList, 0, 0, 1, r - 1));
                        cfg.Widgets.Add(Make(XeDisplayWidgetType.EnergyPool, 0, r - 1, 1, 1));
                        return;
                    }

                    // 2x2 or larger
                    int leftW = Math.Max(1, c / 2);
                    cfg.Widgets.Add(Make(XeDisplayWidgetType.FaultList, 0, 0, leftW, r));
                    cfg.Widgets.Add(Make(XeDisplayWidgetType.EnergyPool, leftW, 0, c - leftW, 1));
                    if (r >= 2)
                    {
                        var diag = Make(XeDisplayWidgetType.NetworkPerf, leftW, 1, c - leftW, 1);
                        cfg.Widgets.Add(diag);
                        for (int rr = 2; rr < r; rr++)
                        {
                            for (int cc = leftW; cc < c; cc++)
                            {
                                var st = Make(XeDisplayWidgetType.ItemStock, cc, rr, 1, 1);
                                st.TargetItemId = cc == leftW ? "fuelrod" : "oxygentank";
                                cfg.Widgets.Add(st);
                            }
                        }
                    }
                    return;
                }

                case "engineering_control":
                {
                    if (c == 1 && r == 1)
                    {
                        cfg.Widgets.Add(Make(XeDisplayWidgetType.EnergyPool, 0, 0, 1, 1));
                        return;
                    }
                    cfg.Widgets.Add(Make(XeDisplayWidgetType.MachineStatus, 0, 0, Math.Max(1, c - 1), 1));
                    var sw = Make(XeDisplayWidgetType.RemoteSwitch, c - 1, 0, 1, 1);
                    sw.SwitchChannel = 1;
                    sw.Text = "SIG 1";
                    cfg.Widgets.Add(sw);
                    if (r >= 2)
                    {
                        cfg.Widgets.Add(Make(XeDisplayWidgetType.EnergyPool, 0, 1, c, 1));
                    }
                    if (r >= 3)
                    {
                        var bar = Make(XeDisplayWidgetType.ProgressBar, 0, 2, c, r - 2);
                        bar.ProgressMode = XeProgressMode.GridSlotUsage;
                        cfg.Widgets.Add(bar);
                    }
                    return;
                }
            }
        }

        public static bool TryExpandToMax(XeDisplayConfig cfg, XeDisplayWidgetConfig w, int cols, int rows)
        {
            if (cfg == null || w == null || w.Staged) { return false; }
            int c = Math.Max(1, cols);
            int r = Math.Max(1, rows);

            int maxW = w.ColSpan;
            while (w.Col + maxW < c && XeDisplayLayoutHelper.CanPlace(cfg, c, r, w.Id, w.Col, w.Row, maxW + 1, w.RowSpan))
            {
                maxW++;
            }
            int maxH = w.RowSpan;
            while (w.Row + maxH < r && XeDisplayLayoutHelper.CanPlace(cfg, c, r, w.Id, w.Col, w.Row, maxW, maxH + 1))
            {
                maxH++;
            }

            if (maxW == w.ColSpan && maxH == w.RowSpan)
            {
                return false;
            }

            w.ColSpan = maxW;
            w.RowSpan = maxH;
            return true;
        }

        public static int CountStaged(XeDisplayConfig cfg)
        {
            if (cfg?.Widgets == null) { return 0; }
            int count = 0;
            for (int i = 0; i < cfg.Widgets.Count; i++)
            {
                if (cfg.Widgets[i]?.Staged == true) { count++; }
            }
            return count;
        }

        private static XeDisplayWidgetConfig Make(XeDisplayWidgetType type, int col, int row, int colSpan, int rowSpan) => new()
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Type = type,
            Col = col,
            Row = row,
            ColSpan = colSpan,
            RowSpan = rowSpan,
            OnlyCountUsable = true,
            Threshold = 0
        };
    }
}
