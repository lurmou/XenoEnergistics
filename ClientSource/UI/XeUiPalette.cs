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
        public static readonly Color BackdropDim = new(8, 14, 16, 118);
        public static readonly Color BorderSubtle = new(210, 235, 240, 120);
        public static readonly Color BorderTealMuted = new(108, 158, 152, 180);
        public static readonly Color WarnBgDark = new(42, 34, 18, 240);

        // Text hierarchy
        public static readonly Color TextPanelLight = new(242, 252, 250, 255);
        public static readonly Color TextIceBright = new(240, 255, 252, 255);
        public static readonly Color TextMintBright = new(225, 255, 248, 255);
        public static readonly Color TextSlateCyan = new(168, 204, 210);
        public static readonly Color TextMutedGray = new(162, 178, 184, 255);

        // Accents & status
        public static readonly Color AccentTeal = new(126, 214, 198, 255);
        public static readonly Color TextCyan = new(135, 220, 235);
        public static readonly Color StatusGreen = new(110, 232, 165, 255);
        public static readonly Color TextSage = new(169, 212, 187, 255);
        public static readonly Color TextDangerSoft = new(255, 198, 190, 255);

        // Button states
        public static readonly Color PrimaryBtn = new(92, 182, 174, 255);
        public static readonly Color PrimaryBtnHover = new(118, 218, 210, 255);
        public static readonly Color PrimaryBtnPressed = new(68, 138, 132, 255);
        public static readonly Color PrimaryBtnSelected = new(112, 212, 204, 255);

        public static readonly Color DangerBtn = new(140, 78, 74, 235);
        public static readonly Color DangerBtnHover = new(188, 92, 86, 255);
        public static readonly Color DangerBtnPressed = new(115, 58, 56, 255);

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
            XeUiChromeHelper.FlushListBox(listBox, scroll);
        }
    }
}
#endif
