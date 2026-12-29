#if CLIENT
using Barotrauma;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Shared terminal palette and lightweight UI entity/scroll helpers so tabs stay visually
    /// consistent without copy-pasting colors, room-name lookups, or scroll preservation code.
    /// </summary>
    internal static class XeUiPalette
    {
        // Surfaces & borders
        public static readonly Color PanelDark = new(11, 18, 22, 250);
        public static readonly Color PanelDeep = new(8, 12, 14, 240);
        public static readonly Color PanelCard = new(18, 26, 30, 232);
        public static readonly Color PanelCardAlt = new(24, 34, 38, 225);
        public static readonly Color PanelElevated = new(28, 40, 44, 240);
        public static readonly Color PanelChip = new(18, 32, 38, 185);
        public static readonly Color PanelOverlay = new(14, 22, 26, 235);
        public static readonly Color PanelScreen = new(10, 14, 16, 225);
        public static readonly Color BackdropDim = new(8, 14, 16, 118);
        public static readonly Color BackdropHeavy = new(6, 10, 12, 185);
        public static readonly Color ScrimSubtle = new(25, 34, 34, 72);
        public static readonly Color BorderSubtle = new(210, 235, 240, 120);
        public static readonly Color BorderMuted = new(120, 138, 140, 105);
        public static readonly Color BorderTealMuted = new(108, 158, 152, 180);
        public static readonly Color BorderTeal = new(96, 168, 174, 175);
        public static readonly Color BorderTealStrong = new(96, 134, 132, 185);
        public static readonly Color Divider = new(62, 92, 96, 175);
        public static readonly Color DividerFaint = new(56, 82, 80, 48);
        public static readonly Color WarnBgDark = new(42, 34, 18, 240);
        public static readonly Color DangerBgDark = new(54, 22, 22, 238);
        public static readonly Color SuccessBgDark = new(28, 78, 56, 242);
        public static readonly Color TealBgDark = new(20, 56, 62, 236);
        public static readonly Color InfoBgDark = new(14, 34, 48, 232);
        public static readonly Color ChartBg = new(12, 18, 22, 235);
        public static readonly Color ChartGrid = new(46, 64, 62, 110);

        // Text hierarchy
        public static readonly Color TextPanelLight = new(242, 252, 250, 255);
        public static readonly Color TextIceBright = new(240, 255, 252, 255);
        public static readonly Color TextMintBright = new(225, 255, 248, 255);
        public static readonly Color TextPrimary = new(224, 236, 232, 255);
        public static readonly Color TextSecondary = new(196, 218, 214, 235);
        public static readonly Color TextSlateCyan = new(168, 204, 210);
        public static readonly Color TextDim = new(165, 182, 186, 255);
        public static readonly Color TextMutedGray = new(162, 178, 184, 255);
        public static readonly Color TextSubtle = new(132, 152, 158, 225);

        // Accents & status
        public static readonly Color AccentTeal = new(126, 214, 198, 255);
        public static readonly Color AccentTealBright = new(135, 240, 215, 255);
        public static readonly Color AccentTealMid = new(86, 162, 156, 255);
        public static readonly Color TextCyan = new(135, 220, 235);
        public static readonly Color AccentCyanBright = new(76, 212, 240, 255);
        public static readonly Color AccentBlue = new(106, 158, 235, 255);
        public static readonly Color AccentBlueMuted = new(65, 130, 150, 185);
        public static readonly Color AccentBlueDeep = new(24, 48, 72, 235);
        public static readonly Color StatusGreen = new(110, 232, 165, 255);
        public static readonly Color StatusGreenBright = new(76, 230, 158, 255);
        public static readonly Color StatusGreenSoft = new(168, 224, 198, 235);
        public static readonly Color StatusGreenMuted = new(56, 112, 102, 255);
        public static readonly Color TextSage = new(169, 212, 187, 255);
        public static readonly Color StatusAmber = new(242, 196, 77, 255);
        public static readonly Color StatusGold = new(255, 208, 72, 255);
        public static readonly Color StatusOrange = new(255, 150, 90, 240);
        public static readonly Color StatusRed = new(235, 100, 92, 255);
        public static readonly Color StatusRedBorder = new(210, 90, 82, 235);
        public static readonly Color StatusRedDeep = new(168, 56, 52, 235);
        public static readonly Color StatusCoral = new(240, 118, 96, 255);
        public static readonly Color StatusPurple = new(184, 148, 238, 255);
        public static readonly Color TextDangerSoft = new(255, 198, 190, 255);

        // Power tiers & chart series (distinct hues: gold=supply, cyan=total load, indigo=wireless, green=matrix)
        public static readonly Color TierCritical = new(251, 146, 60, 255);
        public static readonly Color TierStandard = new(96, 165, 250, 255);
        public static readonly Color TierLow = new(192, 132, 252, 255);
        public static readonly Color ChartSupply = StatusGold;
        public static readonly Color ChartLoad = new(34, 211, 238, 255);
        public static readonly Color ChartWireless = new(129, 140, 248, 255);
        public static readonly Color ChartCharge = StatusGreenBright;
        public static readonly Color ChartShed = StatusRed;
        public static readonly Color ChartXeLoad = new(148, 163, 184, 255);
        public static readonly Color ChartOtherWired = new(186, 172, 148, 255);

        // Button states
        public static readonly Color PrimaryBtn = new(92, 182, 174, 255);
        public static readonly Color PrimaryBtnHover = new(118, 218, 210, 255);
        public static readonly Color PrimaryBtnPressed = new(68, 138, 132, 255);
        public static readonly Color PrimaryBtnSelected = new(112, 212, 204, 255);

        public static readonly Color DangerBtn = new(140, 78, 74, 235);
        public static readonly Color DangerBtnHover = new(188, 92, 86, 255);
        public static readonly Color DangerBtnPressed = new(115, 58, 56, 255);

        public static readonly Color NeutralBtn = new(36, 48, 52, 230);
        public static readonly Color NeutralBtnHover = new(54, 72, 76, 240);
        public static readonly Color NeutralBtnPressed = new(24, 34, 38, 240);

        /// <summary>Returns a copy of <paramref name="c"/> with explicit byte alpha (0–255).</summary>
        public static Color WithAlpha(Color c, byte alpha) => new(c.R, c.G, c.B, alpha);

        // Structured metric typography helpers (use with GUITextBlock.SetRichText / RichString.Rich)
        public const string MetricSep = "  ‖color:#415963‖│‖color:end‖  ";
        private const string MetricLabelHex = "#8ba3ad";

        public static string FormatMetric(string label, string value, string valueHex = "#ebf4f6")
            => $"‖color:{MetricLabelHex}‖{label}‖color:end‖ ‖color:{valueHex}‖{value}‖color:end‖";

        public static string FormatTitle(string title, string titleHex = "#9ce6f2")
            => $"‖color:{titleHex}‖{title}‖color:end‖";

        public static string JoinMetrics(params string[] segments)
            => string.Join(MetricSep, segments);

        /// <summary>Colors non-digit runs with labelHex and digit runs with valueHex without nested rich-text tags.</summary>
        public static string HighlightNumbers(string text, string labelHex, string valueHex)
        {
            if (string.IsNullOrEmpty(text)) { return string.Empty; }
            var sb = new System.Text.StringBuilder(text.Length + 48);
            int i = 0;
            while (i < text.Length)
            {
                bool isNum = char.IsDigit(text[i]);
                int start = i;
                while (i < text.Length && char.IsDigit(text[i]) == isNum) { i++; }
                sb.Append("‖color:").Append(isNum ? valueHex : labelHex).Append('‖')
                  .Append(text, start, i - start)
                  .Append("‖color:end‖");
            }
            return sb.ToString();
        }

        public static string GetEntityName(ushort entityId, string fallback)
        {
            if (entityId != 0 && Entity.FindEntityByID(entityId) is Item item && !item.Removed)
            {
                return item.Name;
            }
            return fallback;
        }

        public static string GetRoomName(ushort entityId)
        {
            if (entityId != 0 && Entity.FindEntityByID(entityId) is Item item && !item.Removed && item.CurrentHull != null)
            {
                string resolved = XeSubmarineMinimapWidget.ResolveHullRoomName(item.CurrentHull);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }
            }
            return TextManager.Get("xe.ui.roomunknown").Fallback("Unknown Room").Value;
        }

        public static float CaptureListScroll(GUIListBox? listBox)
        {
            return listBox?.BarScroll ?? 0f;
        }

        public static void RestoreListScroll(GUIListBox? listBox, float scroll)
        {
            if (listBox == null) { return; }
            XeUiKit.FlushListBox(listBox, scroll);
        }
    }
}
#endif
