using System.Collections.Generic;

namespace XenoEnergistics.Display
{
    public readonly record struct XeDisplayWidgetDescriptor(
        XeDisplayWidgetType Type,
        string LabelKey,
        string FallbackLabel,
        string ShortLabelKey,
        string FallbackShortLabel,
        int PaletteOrder,
        int DefaultColSpan,
        int DefaultRowSpan,
        bool SupportsItemFilter,
        bool SupportsSignalOutput,
        bool SupportsHudPin);

    /// <summary>
    /// Central descriptor table for all <see cref="XeDisplayWidgetType"/> entries so metadata,
    /// localization keys, default grid spans, palette ordering, and capabilities live in one place.
    /// </summary>
    public static class XeDisplayWidgetRegistry
    {
        private static readonly XeDisplayWidgetDescriptor[] Descriptors =
        {
            new(XeDisplayWidgetType.ItemStock, "xe.display.w.stock", "Stock", "xe.display.w.stock.short", "Stock", 0, 1, 1, SupportsItemFilter: true, SupportsSignalOutput: true, SupportsHudPin: true),
            new(XeDisplayWidgetType.ProgressBar, "xe.display.w.bar", "Bar", "xe.display.w.bar.short", "Bar", 1, 2, 1, SupportsItemFilter: true, SupportsSignalOutput: true, SupportsHudPin: true),
            new(XeDisplayWidgetType.StockChart, "xe.display.w.chart", "Chart", "xe.display.w.chart.short", "Chart", 2, 2, 2, SupportsItemFilter: true, SupportsSignalOutput: false, SupportsHudPin: true),
            new(XeDisplayWidgetType.EnergyPool, "xe.display.w.energy", "Energy", "xe.display.w.energy.short", "Energy", 3, 2, 1, SupportsItemFilter: false, SupportsSignalOutput: true, SupportsHudPin: true),
            new(XeDisplayWidgetType.FaultList, "xe.display.w.faults", "Faults", "xe.display.w.faults.short", "Fault", 4, 2, 2, SupportsItemFilter: false, SupportsSignalOutput: false, SupportsHudPin: true),
            new(XeDisplayWidgetType.MachineStatus, "xe.display.w.machine", "Machine", "xe.display.w.machine.short", "Mach", 5, 1, 1, SupportsItemFilter: false, SupportsSignalOutput: false, SupportsHudPin: false),
            new(XeDisplayWidgetType.RemoteSwitch, "xe.display.w.switch", "Switch", "xe.display.w.switch.short", "Switch", 6, 1, 1, SupportsItemFilter: false, SupportsSignalOutput: true, SupportsHudPin: false),
            new(XeDisplayWidgetType.NetworkPerf, "xe.display.w.perf", "Diag", "xe.display.w.perf.short", "Diag", 7, 2, 1, SupportsItemFilter: false, SupportsSignalOutput: false, SupportsHudPin: true),
            new(XeDisplayWidgetType.TextLabel, "xe.display.w.text", "Text", "xe.display.w.text.short", "Text", 8, 2, 1, SupportsItemFilter: false, SupportsSignalOutput: false, SupportsHudPin: true)
        };

        private static readonly XeDisplayWidgetType[] OrderedPalette = BuildPaletteOrder();
        private static readonly Dictionary<XeDisplayWidgetType, XeDisplayWidgetDescriptor> ByType = BuildMap();

        private static XeDisplayWidgetType[] BuildPaletteOrder()
        {
            var sorted = new XeDisplayWidgetDescriptor[Descriptors.Length];
            System.Array.Copy(Descriptors, sorted, Descriptors.Length);
            System.Array.Sort(sorted, static (a, b) => a.PaletteOrder.CompareTo(b.PaletteOrder));
            var ids = new XeDisplayWidgetType[sorted.Length];
            for (int i = 0; i < sorted.Length; i++)
            {
                ids[i] = sorted[i].Type;
            }
            return ids;
        }

        private static Dictionary<XeDisplayWidgetType, XeDisplayWidgetDescriptor> BuildMap()
        {
            var map = new Dictionary<XeDisplayWidgetType, XeDisplayWidgetDescriptor>(Descriptors.Length);
            for (int i = 0; i < Descriptors.Length; i++)
            {
                map[Descriptors[i].Type] = Descriptors[i];
            }
            return map;
        }

        public static IReadOnlyList<XeDisplayWidgetDescriptor> All => Descriptors;
        public static IReadOnlyList<XeDisplayWidgetType> PaletteOrder => OrderedPalette;

        public static bool TryGet(XeDisplayWidgetType type, out XeDisplayWidgetDescriptor descriptor) =>
            ByType.TryGetValue(type, out descriptor);

        public static XeDisplayWidgetDescriptor Get(XeDisplayWidgetType type) =>
            ByType.TryGetValue(type, out var d) ? d : Descriptors[0];
    }
}
