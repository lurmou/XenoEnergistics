#if CLIENT
using Microsoft.Xna.Framework;
using XenoEnergistics.Display;
using XenoEnergistics.UI;
using Xunit;

namespace XenoEnergistics.ClientTests
{
    public sealed class UiPaletteAndHudLayoutTests
    {
        [Fact]
        public void XeUiPalette_WithAlpha_PreservesRgb_And_ReplacesAlpha()
        {
            var baseColor = new Color(12, 34, 56, 255);
            var faded = XeUiPalette.WithAlpha(baseColor, 128);
            Assert.Equal(12, faded.R);
            Assert.Equal(34, faded.G);
            Assert.Equal(56, faded.B);
            Assert.Equal(128, faded.A);
        }

        [Fact]
        public void XeUiPalette_HighlightNumbers_ColorsDigitsSeparately_WithoutNestedTags()
        {
            string formatted = XeUiPalette.HighlightNumbers("BW 12/32", "#8ba3ad", "#ebf4f6");
            Assert.Contains("‖color:#8ba3ad‖BW ‖color:end‖", formatted);
            Assert.Contains("‖color:#ebf4f6‖12‖color:end‖", formatted);
            Assert.Contains("‖color:#8ba3ad‖/‖color:end‖", formatted);
            Assert.Contains("‖color:#ebf4f6‖32‖color:end‖", formatted);
        }

        [Fact]
        public void XeUiPalette_FormatAndJoinMetrics_UsesConsistentSeparator()
        {
            string m1 = XeUiPalette.FormatMetric("Slots", "10/64");
            string m2 = XeUiPalette.FormatMetric("Power", "4.2kW", "#6ee898");
            string joined = XeUiPalette.JoinMetrics(m1, m2);
            Assert.Contains(XeUiPalette.MetricSep, joined);
            Assert.Contains("10/64", joined);
            Assert.Contains("4.2kW", joined);
        }

        [Fact]
        public void XeHudLayoutCore_RoundTrips_And_RecoversFromCorruptJson()
        {
            var original = XeHudLayoutCore.CreateDefault();
            string json = XeHudLayoutCore.Serialize(original);
            Assert.False(string.IsNullOrWhiteSpace(json));
            Assert.True(json.Length < XeHudLayoutCore.MaxSerializedLength);

            var restored = XeHudLayoutCore.Deserialize(json);
            Assert.NotNull(restored);
            Assert.Equal(original.Cards.Count, restored.Cards.Count);

            var fallback = XeHudLayoutCore.Deserialize("{not valid json");
            Assert.NotNull(fallback);
            Assert.NotEmpty(fallback.Cards);
        }

        [Theory]
        // Deconstructor: relativesize="0.25,0.37" minsize="320,266", inner vertical group 0.9x0.88, title height 0.07f
        [InlineData(17, 0.67f, 2, 288)]   // 720p
        [InlineData(25, 1.00f, 2, 432)]   // 1080p
        [InlineData(33, 1.33f, 2, 576)]   // 1440p
        // Fabricator: relativesize="0.4,0.6", inner vertical group 0.95x0.9, title height 0.05f
        [InlineData(19, 0.67f, 4, 486)]   // 720p
        [InlineData(29, 1.00f, 4, 730)]   // 1080p
        [InlineData(39, 1.33f, 4, 973)]   // 1440p
        public void XeVanillaMachineUiHelper_ComputeTitleStripMetrics_FitsRowAndLeavesCenteredTitleClearance(
            int hostHeightPx,
            float uiScale,
            int buttonCount,
            int titleWidthPx)
        {
            XeVanillaMachineUiHelper.ComputeTitleStripMetrics(
                hostHeightPx,
                uiScale,
                buttonCount,
                out int btnSz,
                out int iconSz,
                out int gap,
                out int totalWidth);

            Assert.True(btnSz >= 18);
            Assert.True(btnSz <= System.Math.Max(18, hostHeightPx - 2));
            Assert.True(iconSz >= 14 && iconSz < btnSz);
            Assert.True(gap >= 3);
            Assert.Equal(iconSz + btnSz * buttonCount + gap * buttonCount, totalWidth);
            Assert.True(titleWidthPx - 2 * (totalWidth + 12) >= 140);
        }

        [Fact]
        public void XePowerCoreTab_AggregateConsumerGroups_MergesIdenticalDevicesByTagTierAndRoom()
        {
            var inputs = new[]
            {
                new XePowerCoreTab.RawConsumerInput("Oxygen Tank Shelf", "Lower Deck", 30f, XeUiPalette.TierStandard, "WL"),
                new XePowerCoreTab.RawConsumerInput("Oxygen Tank Shelf", "Lower Deck", 30f, XeUiPalette.TierStandard, "WL"),
                new XePowerCoreTab.RawConsumerInput("Oxygen Tank Shelf", "Lower Deck", 30f, XeUiPalette.TierStandard, "WL"),
                new XePowerCoreTab.RawConsumerInput("Oxygen Tank Shelf", "Lower Deck", 30f, XeUiPalette.TierStandard, "WL"),
                new XePowerCoreTab.RawConsumerInput("Oxygen Tank Shelf", "Lower Deck", 50f, XeUiPalette.TierCritical, "WL"),
                new XePowerCoreTab.RawConsumerInput("Supercapacitor", "", 40f, XeUiPalette.ChartOtherWired, "Wired"),
                new XePowerCoreTab.RawConsumerInput("Supercapacitor", "", 40f, XeUiPalette.ChartOtherWired, "Wired")
            };

            var rows = new System.Collections.Generic.List<XePowerCoreTab.ConsumerRow>();
            int totalDevices = XePowerCoreTab.AggregateConsumerGroups(inputs, rows);

            Assert.Equal(7, totalDevices);
            Assert.Equal(3, rows.Count);

            Assert.Equal("Oxygen Tank Shelf \u00d74 (Lower Deck)", rows[0].Label);
            Assert.Equal(4, rows[0].Count);
            Assert.Equal(120f, rows[0].Kw, 1);

            Assert.Equal("Supercapacitor \u00d72", rows[1].Label);
            Assert.Equal(2, rows[1].Count);
            Assert.Equal(80f, rows[1].Kw, 1);

            Assert.Equal("Oxygen Tank Shelf (Lower Deck)", rows[2].Label);
            Assert.Equal(1, rows[2].Count);
            Assert.Equal(50f, rows[2].Kw, 1);
            Assert.DoesNotContain("\u00d71", rows[2].Label);
        }
    }
}
#endif
