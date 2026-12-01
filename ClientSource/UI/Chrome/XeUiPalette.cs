#if CLIENT
using System;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI.Chrome
{
    public enum XeBadgeTone : byte
    {
        Ready = 0,
        Active = 1,
        Updating = 2,
        Warning = 3,
        Error = 4,
        Info = 5,
        Neutral = 6,
        Gold = 7
    }

    public readonly struct XeToneStyle
    {
        public readonly Color Fill;
        public readonly Color Border;
        public readonly Color Text;
        public readonly Color Icon;

        public XeToneStyle(Color fill, Color border, Color text, Color icon)
        {
            Fill = fill;
            Border = border;
            Text = text;
            Icon = icon;
        }
    }

    /// <summary>
    /// Barotrauma Submarine Deep-Teal Console semantic palette aligned with EmberUI visual hierarchy.
    /// Harmonizes with vanilla InnerFrameDark / GUIFrame while preserving high-contrast semantic pills.
    /// </summary>
    public static class XeUiPalette
    {
        // Surfaces
        public static readonly Color SurfaceWell = new(11, 18, 22, 235);
        public static readonly Color SurfaceCard = new(17, 27, 33, 225);
        public static readonly Color SurfaceControl = new(23, 37, 45, 235);
        public static readonly Color SurfaceHover = new(32, 52, 62, 245);
        public static readonly Color SurfacePressed = new(16, 28, 34, 245);
        public static readonly Color SurfaceSelected = new(22, 54, 68, 245);
        public static readonly Color SurfaceDisabled = new(18, 24, 27, 185);

        // Borders
        public static readonly Color BorderSubtle = new(40, 62, 72, 185);
        public static readonly Color BorderDefault = new(56, 88, 100, 215);
        public static readonly Color BorderHover = new(92, 165, 185, 235);
        public static readonly Color BorderSelected = new(78, 206, 222, 250);
        public static readonly Color BorderDisabled = new(42, 50, 54, 150);

        // Text
        public static readonly Color TextBright = new(232, 244, 246, 255);
        public static readonly Color TextNormal = new(196, 216, 222, 255);
        public static readonly Color TextDim = new(126, 152, 162, 255);
        public static readonly Color TextDisabled = new(92, 108, 114, 210);

        // ToggleSwitch
        public static readonly Color SwitchTrackOff = new(26, 38, 44, 245);
        public static readonly Color SwitchBorderOff = new(64, 90, 102, 220);
        public static readonly Color SwitchTrackOn = new(34, 138, 152, 250);
        public static readonly Color SwitchBorderOn = new(92, 220, 232, 255);
        public static readonly Color SwitchKnob = new(238, 248, 250, 255);
        public static readonly Color SwitchKnobOff = new(158, 180, 188, 255);

        // Chart & meter accents
        public static readonly Color ReserveCoral = new(255, 105, 138, 235);
        public static readonly Color MeterGreen = new(74, 206, 138, 255);
        public static readonly Color MeterAmber = new(238, 166, 62, 255);
        public static readonly Color MeterRed = new(226, 82, 82, 255);

        private static readonly XeToneStyle ToneReady = new(
            new Color(18, 52, 40, 235),
            new Color(62, 178, 128, 230),
            new Color(118, 238, 174, 255),
            new Color(118, 238, 174, 255));

        private static readonly XeToneStyle ToneActive = new(
            new Color(18, 48, 62, 235),
            new Color(64, 178, 204, 235),
            new Color(112, 226, 245, 255),
            new Color(112, 226, 245, 255));

        private static readonly XeToneStyle ToneUpdating = new(
            new Color(56, 44, 16, 235),
            new Color(184, 144, 48, 235),
            new Color(252, 204, 78, 255),
            new Color(252, 204, 78, 255));

        private static readonly XeToneStyle ToneWarning = new(
            new Color(62, 36, 16, 235),
            new Color(208, 122, 46, 235),
            new Color(255, 176, 76, 255),
            new Color(255, 176, 76, 255));

        private static readonly XeToneStyle ToneError = new(
            new Color(64, 22, 26, 235),
            new Color(204, 74, 78, 235),
            new Color(255, 120, 118, 255),
            new Color(255, 120, 118, 255));

        private static readonly XeToneStyle ToneInfo = new(
            new Color(22, 40, 62, 235),
            new Color(78, 136, 198, 230),
            new Color(136, 194, 252, 255),
            new Color(136, 194, 252, 255));

        private static readonly XeToneStyle ToneGold = new(
            new Color(56, 46, 18, 235),
            new Color(202, 164, 58, 235),
            new Color(255, 220, 104, 255),
            new Color(255, 220, 104, 255));

        private static readonly XeToneStyle ToneNeutral = new(
            new Color(24, 34, 40, 225),
            new Color(66, 86, 96, 200),
            new Color(154, 176, 184, 255),
            new Color(154, 176, 184, 255));

        public static XeToneStyle GetTone(XeBadgeTone tone) => tone switch
        {
            XeBadgeTone.Ready => ToneReady,
            XeBadgeTone.Active => ToneActive,
            XeBadgeTone.Updating => ToneUpdating,
            XeBadgeTone.Warning => ToneWarning,
            XeBadgeTone.Error => ToneError,
            XeBadgeTone.Info => ToneInfo,
            XeBadgeTone.Gold => ToneGold,
            _ => ToneNeutral
        };

        public static Color WithAlpha(Color c, float alphaScale)
        {
            byte a = (byte)Math.Clamp((int)MathF.Round(c.A * alphaScale), 0, 255);
            return new Color(c.R, c.G, c.B, a);
        }
    }
}
#endif
