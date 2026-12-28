using XenoEnergistics.Core;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public sealed class GridLayoutMathTests
    {
        [Theory]
        [InlineData(0, "0")]
        [InlineData(42, "42")]
        [InlineData(999, "999")]
        [InlineData(1000, "1k")]
        [InlineData(1250, "1.3k")]
        [InlineData(15000, "15k")]
        [InlineData(1200000, "1.2M")]
        public void FormatCompactCount_FormatsThresholdsCleanly(int count, string expected)
        {
            Assert.Equal(expected, XeGridLayoutMath.FormatCompactCount(count));
        }

        [Fact]
        public void GridDimensionsAndScrollClamping_ComputeDeterministically()
        {
            // Width = 600, padding = 8 -> usable = 584 + gap 6 = 590; step = 64 + 6 = 70 => 8 cols
            int cols = XeGridLayoutMath.ComputeGridColumns(viewportWidth: 600, slotSize: 64, gap: 6, padding: 8);
            Assert.Equal(8, cols);

            Assert.Equal(0, XeGridLayoutMath.ComputeTotalRows(0, cols));
            Assert.Equal(1, XeGridLayoutMath.ComputeTotalRows(8, cols));
            Assert.Equal(2, XeGridLayoutMath.ComputeTotalRows(9, cols));
            Assert.Equal(4, XeGridLayoutMath.ComputeTotalRows(25, cols));

            int visibleRows = XeGridLayoutMath.ComputeVisibleRows(viewportHeight: 300, rowPitch: 70, padding: 8);
            Assert.Equal(4, visibleRows);

            // Boundary case: 4 rows of 64px + 3 gaps of 6px + 2*8px padding = 290px (no trailing gap needed)
            Assert.Equal(4, XeGridLayoutMath.ComputeVisibleRows(viewportHeight: 290, rowPitch: 70, padding: 8, gap: 6));
            Assert.Equal(3, XeGridLayoutMath.ComputeVisibleRows(viewportHeight: 290, rowPitch: 70, padding: 8, gap: 0));

            Assert.Equal(0, XeGridLayoutMath.ClampScrollRow(-3, totalRows: 10, visibleRows: 4));
            Assert.Equal(6, XeGridLayoutMath.ClampScrollRow(99, totalRows: 10, visibleRows: 4));
            Assert.Equal(0, XeGridLayoutMath.ClampScrollRow(3, totalRows: 2, visibleRows: 4));
        }

        [Fact]
        public void ComputeFittedSlotSize_EliminatesDeadBottomBand()
        {
            // 1080p case: 488px tall, usable = 472px, base 64px, gap 6px -> 7 rows fit at 62px (vs 6 rows leaving 58px gap)
            int slot1080 = XeGridLayoutMath.ComputeFittedSlotSize(viewportHeight: 488, baseSlotSize: 64, gap: 6, padding: 8);
            Assert.Equal(62, slot1080);
            Assert.Equal(7, XeGridLayoutMath.ComputeVisibleRows(488, slot1080 + 6, padding: 8, gap: 6));

            // Expand case: 460px tall, usable = 444px, base 64px, gap 6px -> 6 rows fit at 69px (0px remainder)
            int slotExpand = XeGridLayoutMath.ComputeFittedSlotSize(viewportHeight: 460, baseSlotSize: 64, gap: 6, padding: 8);
            Assert.Equal(69, slotExpand);
            Assert.Equal(6, XeGridLayoutMath.ComputeVisibleRows(460, slotExpand + 6, padding: 8, gap: 6));

            // 720p case: 310px tall, usable = 298px, base 48px, gap 4px -> 6 rows fit at 46px
            int slot720 = XeGridLayoutMath.ComputeFittedSlotSize(viewportHeight: 310, baseSlotSize: 48, gap: 4, padding: 6);
            Assert.Equal(46, slot720);
            Assert.Equal(6, XeGridLayoutMath.ComputeVisibleRows(310, slot720 + 4, padding: 6, gap: 4));

            // Degenerate tiny viewport safely returns base slot size
            Assert.Equal(64, XeGridLayoutMath.ComputeFittedSlotSize(viewportHeight: 10, baseSlotSize: 64, gap: 6, padding: 8));
        }

        [Fact]
        public void HitTestGridIndex_HandlesCellsGapsScrollAndBounds()
        {
            // padding=8, slot=64, gap=6 => col0: [8..71], gap: [72..77], col1: [78..141]
            int hit0 = XeGridLayoutMath.HitTestGridIndex(localX: 20, localY: 20, padding: 8, slotSize: 64, gap: 6, columns: 4, scrollRow: 0, itemCount: 10);
            Assert.Equal(0, hit0);

            int hitGapX = XeGridLayoutMath.HitTestGridIndex(localX: 74, localY: 20, padding: 8, slotSize: 64, gap: 6, columns: 4, scrollRow: 0, itemCount: 10);
            Assert.Equal(-1, hitGapX);

            int hitColOut = XeGridLayoutMath.HitTestGridIndex(localX: 350, localY: 20, padding: 8, slotSize: 64, gap: 6, columns: 4, scrollRow: 0, itemCount: 10);
            Assert.Equal(-1, hitColOut);

            int hitScrolled = XeGridLayoutMath.HitTestGridIndex(localX: 80, localY: 80, padding: 8, slotSize: 64, gap: 6, columns: 4, scrollRow: 1, itemCount: 10);
            // scrollRow 1 + row 1 = row 2 => 2*4 + col 1 = 9
            Assert.Equal(9, hitScrolled);

            int hitPastEnd = XeGridLayoutMath.HitTestGridIndex(localX: 160, localY: 80, padding: 8, slotSize: 64, gap: 6, columns: 4, scrollRow: 1, itemCount: 10);
            // 2*4 + col 2 = 10 >= itemCount(10) => -1
            Assert.Equal(-1, hitPastEnd);
        }

        [Fact]
        public void HitTestListIndex_HandlesRowsGapsAndScroll()
        {
            // padding=8, rowHeight=34, gap=3 => row0: [8..41], gap: [42..44], row1: [45..78]
            Assert.Equal(0, XeGridLayoutMath.HitTestListIndex(localY: 15, padding: 8, rowHeight: 34, gap: 3, scrollRow: 0, itemCount: 5));
            Assert.Equal(-1, XeGridLayoutMath.HitTestListIndex(localY: 43, padding: 8, rowHeight: 34, gap: 3, scrollRow: 0, itemCount: 5));
            Assert.Equal(3, XeGridLayoutMath.HitTestListIndex(localY: 50, padding: 8, rowHeight: 34, gap: 3, scrollRow: 2, itemCount: 5));
            Assert.Equal(-1, XeGridLayoutMath.HitTestListIndex(localY: 200, padding: 8, rowHeight: 34, gap: 3, scrollRow: 2, itemCount: 5));
        }
    }
}
