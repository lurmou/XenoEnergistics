using System;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Pure deterministic layout, compact number formatting, and hit-testing math
    /// for the virtualized AE2 Terminal grid and list views.
    /// </summary>
    public static class XeGridLayoutMath
    {
        public static string FormatCompactCount(int count)
        {
            if (count < 1000)
            {
                return count.ToString();
            }
            if (count < 10_000)
            {
                return $"{count / 1000f:0.#}k";
            }
            if (count < 1_000_000)
            {
                return $"{count / 1000}k";
            }
            return $"{count / 1_000_000f:0.#}M";
        }

        public static int ComputeGridColumns(int viewportWidth, int slotSize, int gap, int padding)
        {
            int usable = viewportWidth - padding * 2 + gap;
            int step = Math.Max(1, slotSize + gap);
            return Math.Max(1, usable / step);
        }

        public static int ComputeTotalRows(int itemCount, int columns)
        {
            if (itemCount <= 0) { return 0; }
            int cols = Math.Max(1, columns);
            return (itemCount + cols - 1) / cols;
        }

        public static int ComputeVisibleRows(int viewportHeight, int rowPitch, int padding, int gap = 0)
        {
            int usable = Math.Max(0, viewportHeight - padding * 2 + Math.Max(0, gap));
            return Math.Max(1, usable / Math.Max(1, rowPitch));
        }

        public static int ComputeFittedSlotSize(int viewportHeight, int baseSlotSize, int gap, int padding)
        {
            if (baseSlotSize <= 0) { return 1; }
            int usableH = viewportHeight - padding * 2;
            if (usableH <= 0) { return baseSlotSize; }

            int safeGap = Math.Max(0, gap);
            int step = Math.Max(1, baseSlotSize + safeGap);
            int floorRows = Math.Max(1, (usableH + safeGap) / step);
            int ceilRows = floorRows + 1;

            int slotForFloor = (usableH - (floorRows - 1) * safeGap) / floorRows;
            int slotForCeil = (usableH - (ceilRows - 1) * safeGap) / ceilRows;

            int minSlot = Math.Max(42, (int)(baseSlotSize * 0.85f));
            int maxSlot = (int)(baseSlotSize * 1.18f);

            bool ceilOk = slotForCeil >= minSlot && slotForCeil <= maxSlot;
            bool floorOk = slotForFloor >= minSlot && slotForFloor <= maxSlot;

            if (ceilOk && (!floorOk || Math.Abs(slotForCeil - baseSlotSize) <= Math.Abs(slotForFloor - baseSlotSize)))
            {
                return slotForCeil;
            }
            if (floorOk)
            {
                return slotForFloor;
            }
            return baseSlotSize;
        }

        public static int ClampScrollRow(int scrollRow, int totalRows, int visibleRows)
        {
            int maxScroll = Math.Max(0, totalRows - Math.Max(1, visibleRows));
            return Math.Clamp(scrollRow, 0, maxScroll);
        }

        public static int HitTestGridIndex(
            int localX,
            int localY,
            int padding,
            int slotSize,
            int gap,
            int columns,
            int scrollRow,
            int itemCount)
        {
            if (itemCount <= 0 || columns <= 0 || slotSize <= 0) { return -1; }
            int relX = localX - padding;
            int relY = localY - padding;
            if (relX < 0 || relY < 0) { return -1; }

            int pitch = slotSize + Math.Max(0, gap);
            int col = relX / pitch;
            if (col >= columns) { return -1; }

            int inCellX = relX % pitch;
            int inCellY = relY % pitch;
            if (inCellX >= slotSize || inCellY >= slotSize) { return -1; }

            int row = Math.Max(0, scrollRow) + (relY / pitch);
            int index = row * columns + col;
            return index >= 0 && index < itemCount ? index : -1;
        }

        public static int HitTestListIndex(
            int localY,
            int padding,
            int rowHeight,
            int gap,
            int scrollRow,
            int itemCount)
        {
            if (itemCount <= 0 || rowHeight <= 0) { return -1; }
            int relY = localY - padding;
            if (relY < 0) { return -1; }

            int pitch = rowHeight + Math.Max(0, gap);
            int inRowY = relY % pitch;
            if (inRowY >= rowHeight) { return -1; }

            int row = Math.Max(0, scrollRow) + (relY / pitch);
            return row >= 0 && row < itemCount ? row : -1;
        }

        public static int ComputeStepMultiply(int current, bool multiply, int min = 1, int max = 999)
        {
            int safeMin = Math.Max(1, min);
            int safeMax = Math.Max(safeMin, max);
            int safeCur = Math.Clamp(current, safeMin, safeMax);
            int next = multiply
                ? (safeCur > safeMax / 2 ? safeMax : safeCur * 2)
                : Math.Max(safeMin, safeCur / 2);
            return Math.Clamp(next, safeMin, safeMax);
        }
    }
}
