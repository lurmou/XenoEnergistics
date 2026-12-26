using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XenoEnergistics.Display
{
    public enum XeHudAnchor
    {
        TopLeft = 0,
        TopRight = 1,
        BottomLeft = 2,
        BottomRight = 3
    }

    public enum XeHudCardKind
    {
        StockList = 0,
        EnergyPool = 1,
        FaultAlerts = 2,
        CraftJobs = 3,
        NetworkSummary = 4,
        TextNote = 5
    }

    public sealed class XeHudStockItemRule
    {
        public string ItemId { get; set; } = string.Empty;
        public int Threshold { get; set; } = 0;
        public bool UsableOnly { get; set; } = true;

        public XeHudStockItemRule Clone() => new()
        {
            ItemId = ItemId ?? string.Empty,
            Threshold = Math.Clamp(Threshold, 0, 999999),
            UsableOnly = UsableOnly
        };
    }

    public sealed class XeHudCardConfig
    {
        public string Id { get; set; } = string.Empty;
        public XeHudCardKind Kind { get; set; } = XeHudCardKind.StockList;
        public string Title { get; set; } = string.Empty;
        public XeHudAnchor Anchor { get; set; } = XeHudAnchor.TopRight;
        public float OffsetX { get; set; } = 16f;
        public float OffsetY { get; set; } = 72f;
        public float Width { get; set; } = 220f;
        public float Height { get; set; } = 128f;
        public float BgAlpha { get; set; } = 0.72f;
        public bool Compact { get; set; }
        public bool ShowHeader { get; set; } = true;
        public bool AutoHideWhenEmpty { get; set; }
        public bool Locked { get; set; }
        public bool HorizontalLayout { get; set; }
        public string Text { get; set; } = string.Empty;
        public List<XeHudStockItemRule> StockItems { get; set; } = new();

        public XeHudCardConfig Clone(bool preserveId = true)
        {
            var copy = new XeHudCardConfig
            {
                Id = preserveId ? (Id ?? string.Empty) : Guid.NewGuid().ToString("N")[..8],
                Kind = Kind,
                Title = Title ?? string.Empty,
                Anchor = Anchor,
                OffsetX = float.IsFinite(OffsetX) ? Math.Clamp(OffsetX, 0f, 3840f) : 16f,
                OffsetY = float.IsFinite(OffsetY) ? Math.Clamp(OffsetY, 0f, 2160f) : 72f,
                Width = float.IsFinite(Width) && Width > 0f ? Math.Clamp(Width, 1f, 3840f) : 220f,
                Height = float.IsFinite(Height) && Height > 0f ? Math.Clamp(Height, 1f, 2160f) : 128f,
                BgAlpha = float.IsFinite(BgAlpha) ? Math.Clamp(BgAlpha, 0f, 0.95f) : 0.72f,
                Compact = Compact,
                ShowHeader = ShowHeader,
                AutoHideWhenEmpty = AutoHideWhenEmpty,
                Locked = Locked,
                HorizontalLayout = HorizontalLayout,
                Text = Text ?? string.Empty,
                StockItems = new List<XeHudStockItemRule>(StockItems?.Count ?? 0)
            };
            if (StockItems != null)
            {
                for (int i = 0; i < Math.Min(StockItems.Count, 8); i++)
                {
                    if (StockItems[i] != null)
                    {
                        copy.StockItems.Add(StockItems[i].Clone());
                    }
                }
            }
            return copy;
        }
    }

    public sealed class XeHudLayoutConfig
    {
        public int Version { get; set; } = 1;
        public bool Enabled { get; set; } = true;
        public bool OnlyWhenGridOnline { get; set; } = true;
        public bool GridSnapEnabled { get; set; } = true;
        public int GridSnapPx { get; set; } = 8;
        public XeHudAnchor ToastAnchor { get; set; } = XeHudAnchor.BottomRight;
        public float ToastOffsetX { get; set; } = 22f;
        public float ToastOffsetY { get; set; } = 26f;
        public List<XeHudCardConfig> Cards { get; set; } = new();

        public XeHudLayoutConfig Clone()
        {
            var copy = new XeHudLayoutConfig
            {
                Version = Version,
                Enabled = Enabled,
                OnlyWhenGridOnline = OnlyWhenGridOnline,
                GridSnapEnabled = GridSnapEnabled,
                GridSnapPx = Math.Clamp(GridSnapPx, 2, 32),
                ToastAnchor = Enum.IsDefined(typeof(XeHudAnchor), ToastAnchor) ? ToastAnchor : XeHudAnchor.BottomRight,
                ToastOffsetX = float.IsFinite(ToastOffsetX) ? Math.Clamp(ToastOffsetX, 0f, 3840f) : 22f,
                ToastOffsetY = float.IsFinite(ToastOffsetY) ? Math.Clamp(ToastOffsetY, 0f, 2160f) : 26f,
                Cards = new List<XeHudCardConfig>(Cards?.Count ?? 0)
            };
            if (Cards != null)
            {
                for (int i = 0; i < Math.Min(Cards.Count, 24); i++)
                {
                    if (Cards[i] != null)
                    {
                        copy.Cards.Add(Cards[i].Clone());
                    }
                }
            }
            return copy;
        }
    }

    public readonly struct XeHudRect
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Width;
        public readonly float Height;

        public XeHudRect(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public float Right => X + Width;
        public float Bottom => Y + Height;
        public float CenterX => X + Width * 0.5f;
        public float CenterY => Y + Height * 0.5f;
    }

    public readonly struct XeHudGuideLine
    {
        public readonly bool IsVertical;
        public readonly float Coord;

        public XeHudGuideLine(bool isVertical, float coord)
        {
            IsVertical = isVertical;
            Coord = coord;
        }
    }

    /// <summary>
    /// Pure serialization, resolution-independent corner anchoring, grid/peer snap alignment,
    /// and preset factory for the decoupled player-screen HUD Free Canvas.
    /// Zero dependency on client XNA rendering or Barotrauma UI classes.
    /// </summary>
    public static class XeHudLayoutCore
    {
        public const float DefaultScreenEdgeMargin = 6f;
        public const float PeerSnapThresholdPx = 7f;
        public const int MaxSerializedLength = 64 * 1024;

        private static float FiniteOr(float value, float fallback) => float.IsFinite(value) ? value : fallback;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true
        };

        public static string Serialize(XeHudLayoutConfig? config)
        {
            return JsonSerializer.Serialize(Normalize(config), JsonOptions);
        }

        public static XeHudLayoutConfig Deserialize(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxSerializedLength)
            {
                return CreateDefault();
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<XeHudLayoutConfig>(json, JsonOptions);
                return Normalize(parsed);
            }
            catch
            {
                return CreateDefault();
            }
        }

        public static XeHudLayoutConfig CreateDefault()
        {
            return CreatePreset("compact_topright");
        }

        public static XeHudLayoutConfig Normalize(XeHudLayoutConfig? config)
        {
            if (config == null)
            {
                return CreateDefault();
            }

            var result = new XeHudLayoutConfig
            {
                Version = 1,
                Enabled = config.Enabled,
                OnlyWhenGridOnline = config.OnlyWhenGridOnline,
                GridSnapEnabled = config.GridSnapEnabled,
                GridSnapPx = Math.Clamp(config.GridSnapPx <= 0 ? 8 : config.GridSnapPx, 2, 32),
                ToastAnchor = Enum.IsDefined(typeof(XeHudAnchor), config.ToastAnchor) ? config.ToastAnchor : XeHudAnchor.BottomRight,
                ToastOffsetX = float.IsFinite(config.ToastOffsetX) ? Math.Clamp(config.ToastOffsetX, 0f, 3840f) : 22f,
                ToastOffsetY = float.IsFinite(config.ToastOffsetY) ? Math.Clamp(config.ToastOffsetY, 0f, 2160f) : 26f,
                Cards = new List<XeHudCardConfig>()
            };

            if (config.Cards != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                int max = Math.Min(config.Cards.Count, 24);
                for (int i = 0; i < max; i++)
                {
                    var raw = config.Cards[i];
                    if (raw == null) { continue; }
                    var c = NormalizeCard(raw);
                    while (string.IsNullOrWhiteSpace(c.Id) || !seen.Add(c.Id))
                    {
                        c.Id = Guid.NewGuid().ToString("N")[..8];
                    }
                    result.Cards.Add(c);
                }
            }

            return result;
        }

        public static XeHudCardConfig NormalizeCard(XeHudCardConfig raw)
        {
            var c = raw.Clone(preserveId: true);
            c.Kind = Enum.IsDefined(typeof(XeHudCardKind), c.Kind) ? c.Kind : XeHudCardKind.StockList;
            c.Anchor = Enum.IsDefined(typeof(XeHudAnchor), c.Anchor) ? c.Anchor : XeHudAnchor.TopRight;
            GetSizeBounds(c.Kind, out float minW, out float minH, out float maxW, out float maxH);
            c.Width = Math.Clamp(float.IsFinite(c.Width) ? c.Width : minW, minW, maxW);
            c.Height = Math.Clamp(float.IsFinite(c.Height) ? c.Height : minH, minH, maxH);
            c.OffsetX = float.IsFinite(c.OffsetX) ? Math.Clamp(c.OffsetX, 0f, 3840f) : 16f;
            c.OffsetY = float.IsFinite(c.OffsetY) ? Math.Clamp(c.OffsetY, 0f, 2160f) : 72f;
            c.BgAlpha = float.IsFinite(c.BgAlpha) ? Math.Clamp(c.BgAlpha, 0f, 0.95f) : 0.72f;

            c.Title = (c.Title ?? string.Empty).Trim();
            if (c.Title.Length > 36) { c.Title = c.Title[..36]; }
            c.Text = (c.Text ?? string.Empty).Trim();
            if (c.Text.Length > 120) { c.Text = c.Text[..120]; }

            if (c.StockItems != null)
            {
                for (int i = c.StockItems.Count - 1; i >= 0; i--)
                {
                    var rule = c.StockItems[i];
                    if (rule == null || string.IsNullOrWhiteSpace(rule.ItemId))
                    {
                        c.StockItems.RemoveAt(i);
                        continue;
                    }
                    rule.ItemId = rule.ItemId.Trim();
                    rule.Threshold = Math.Clamp(rule.Threshold, 0, 999999);
                }
            }

            return c;
        }

        public static void GetSizeBounds(XeHudCardKind kind, out float minW, out float minH, out float maxW, out float maxH)
        {
            switch (kind)
            {
                case XeHudCardKind.EnergyPool:
                    minW = 160f; minH = 56f; maxW = 520f; maxH = 180f;
                    break;
                case XeHudCardKind.FaultAlerts:
                    minW = 180f; minH = 62f; maxW = 560f; maxH = 360f;
                    break;
                case XeHudCardKind.CraftJobs:
                    minW = 175f; minH = 56f; maxW = 520f; maxH = 300f;
                    break;
                case XeHudCardKind.NetworkSummary:
                    minW = 160f; minH = 34f; maxW = 560f; maxH = 120f;
                    break;
                case XeHudCardKind.TextNote:
                    minW = 110f; minH = 32f; maxW = 640f; maxH = 260f;
                    break;
                default: // StockList
                    minW = 130f; minH = 56f; maxW = 720f; maxH = 420f;
                    break;
            }
        }

        public static XeHudCardConfig CreateCard(XeHudCardKind kind, XeHudAnchor anchor = XeHudAnchor.TopRight, float offsetX = 16f, float offsetY = 96f)
        {
            var card = new XeHudCardConfig
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Kind = kind,
                Anchor = anchor,
                OffsetX = offsetX,
                OffsetY = offsetY,
                BgAlpha = 0.72f,
                ShowHeader = kind != XeHudCardKind.NetworkSummary
            };

            switch (kind)
            {
                case XeHudCardKind.EnergyPool:
                    card.Width = 220f;
                    card.Height = 76f;
                    break;
                case XeHudCardKind.FaultAlerts:
                    card.Width = 240f;
                    card.Height = 118f;
                    card.AutoHideWhenEmpty = true;
                    break;
                case XeHudCardKind.CraftJobs:
                    card.Width = 220f;
                    card.Height = 96f;
                    card.AutoHideWhenEmpty = true;
                    break;
                case XeHudCardKind.NetworkSummary:
                    card.Width = 240f;
                    card.Height = 42f;
                    card.ShowHeader = false;
                    break;
                case XeHudCardKind.TextNote:
                    card.Width = 200f;
                    card.Height = 48f;
                    card.ShowHeader = false;
                    card.Text = "XE HUD";
                    break;
                default:
                    card.Width = 210f;
                    card.Height = 124f;
                    card.StockItems.Add(new XeHudStockItemRule { ItemId = "fuelrod", Threshold = 0, UsableOnly = true });
                    card.StockItems.Add(new XeHudStockItemRule { ItemId = "weldingfueltank", Threshold = 0, UsableOnly = true });
                    card.StockItems.Add(new XeHudStockItemRule { ItemId = "oxygentank", Threshold = 0, UsableOnly = true });
                    break;
            }

            return card;
        }

        public static XeHudRect ResolveScreenRect(XeHudCardConfig card, int screenW, int screenH)
        {
            float sw = Math.Max(320, screenW);
            float sh = Math.Max(240, screenH);
            GetSizeBounds(card.Kind, out float minW, out float minH, out float maxW, out float maxH);
            float safeMaxW = MathF.Max(minW, MathF.Min(maxW, sw - DefaultScreenEdgeMargin * 2f));
            float safeMaxH = MathF.Max(minH, MathF.Min(maxH, sh - DefaultScreenEdgeMargin * 2f));
            float w = Math.Clamp(FiniteOr(card.Width, minW), minW, safeMaxW);
            float h = Math.Clamp(FiniteOr(card.Height, minH), minH, safeMaxH);
            float ox = Math.Clamp(FiniteOr(card.OffsetX, 16f), 0f, sw);
            float oy = Math.Clamp(FiniteOr(card.OffsetY, 72f), 0f, sh);

            float x = card.Anchor switch
            {
                XeHudAnchor.TopRight or XeHudAnchor.BottomRight => sw - ox - w,
                _ => ox
            };
            float y = card.Anchor switch
            {
                XeHudAnchor.BottomLeft or XeHudAnchor.BottomRight => sh - oy - h,
                _ => oy
            };

            x = Math.Clamp(x, DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sw - w - DefaultScreenEdgeMargin));
            y = Math.Clamp(y, DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sh - h - DefaultScreenEdgeMargin));
            return new XeHudRect(MathF.Round(x), MathF.Round(y), MathF.Round(w), MathF.Round(h));
        }

        public static void UpdateAnchorFromScreenRect(
            XeHudCardConfig card,
            float rectX,
            float rectY,
            float rectW,
            float rectH,
            int screenW,
            int screenH)
        {
            float sw = Math.Max(320, screenW);
            float sh = Math.Max(240, screenH);
            GetSizeBounds(card.Kind, out float minW, out float minH, out float maxW, out float maxH);

            float safeMaxW = MathF.Max(minW, MathF.Min(maxW, sw - DefaultScreenEdgeMargin * 2f));
            float safeMaxH = MathF.Max(minH, MathF.Min(maxH, sh - DefaultScreenEdgeMargin * 2f));
            float w = Math.Clamp(FiniteOr(rectW, minW), minW, safeMaxW);
            float h = Math.Clamp(FiniteOr(rectH, minH), minH, safeMaxH);
            float x = Math.Clamp(FiniteOr(rectX, DefaultScreenEdgeMargin), DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sw - w - DefaultScreenEdgeMargin));
            float y = Math.Clamp(FiniteOr(rectY, DefaultScreenEdgeMargin), DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sh - h - DefaultScreenEdgeMargin));

            float cx = x + w * 0.5f;
            float cy = y + h * 0.5f;
            bool rightHalf = cx >= sw * 0.5f;
            bool bottomHalf = cy >= sh * 0.5f;

            card.Anchor = (rightHalf, bottomHalf) switch
            {
                (false, false) => XeHudAnchor.TopLeft,
                (true, false) => XeHudAnchor.TopRight,
                (false, true) => XeHudAnchor.BottomLeft,
                (true, true) => XeHudAnchor.BottomRight
            };

            card.Width = MathF.Round(w);
            card.Height = MathF.Round(h);
            card.OffsetX = MathF.Round(rightHalf ? Math.Max(DefaultScreenEdgeMargin, sw - (x + w)) : x);
            card.OffsetY = MathF.Round(bottomHalf ? Math.Max(DefaultScreenEdgeMargin, sh - (y + h)) : y);
        }

        public const int MaxCards = 24;

        public static void ComputeToastPreviewSize(float uiScale, out float width, out float height)
        {
            float s = float.IsFinite(uiScale) && uiScale > 0.25f ? uiScale : 1f;
            width = MathF.Round(Math.Clamp(220f * s, 180f, 360f));
            height = MathF.Round(Math.Max(34f, 40f * s));
        }

        public static XeHudRect ResolveToastRect(XeHudLayoutConfig? config, float width, float height, int screenW, int screenH)
        {
            float sw = Math.Max(320, screenW);
            float sh = Math.Max(240, screenH);
            float w = Math.Clamp(FiniteOr(width, 220f), 160f, Math.Max(160f, sw - DefaultScreenEdgeMargin * 2f));
            float h = Math.Clamp(FiniteOr(height, 40f), 40f, Math.Max(40f, sh - DefaultScreenEdgeMargin * 2f));
            var anchor = config != null && Enum.IsDefined(typeof(XeHudAnchor), config.ToastAnchor)
                ? config.ToastAnchor
                : XeHudAnchor.BottomRight;
            float ox = config != null && float.IsFinite(config.ToastOffsetX) ? Math.Clamp(config.ToastOffsetX, DefaultScreenEdgeMargin, sw) : 22f;
            float oy = config != null && float.IsFinite(config.ToastOffsetY) ? Math.Clamp(config.ToastOffsetY, DefaultScreenEdgeMargin, sh) : 26f;

            float x = anchor is XeHudAnchor.TopRight or XeHudAnchor.BottomRight ? sw - ox - w : ox;
            float y = anchor is XeHudAnchor.BottomLeft or XeHudAnchor.BottomRight ? sh - oy - h : oy;
            x = Math.Clamp(x, DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sw - w - DefaultScreenEdgeMargin));
            y = Math.Clamp(y, DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sh - h - DefaultScreenEdgeMargin));
            return new XeHudRect(MathF.Round(x), MathF.Round(y), MathF.Round(w), MathF.Round(h));
        }

        public static void UpdateToastAnchorFromScreenRect(
            XeHudLayoutConfig config,
            float rectX,
            float rectY,
            float rectW,
            float rectH,
            int screenW,
            int screenH)
        {
            float sw = Math.Max(320, screenW);
            float sh = Math.Max(240, screenH);
            float w = Math.Clamp(FiniteOr(rectW, 220f), 160f, Math.Max(160f, sw - DefaultScreenEdgeMargin * 2f));
            float h = Math.Clamp(FiniteOr(rectH, 40f), 40f, Math.Max(40f, sh - DefaultScreenEdgeMargin * 2f));
            float x = Math.Clamp(FiniteOr(rectX, DefaultScreenEdgeMargin), DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sw - w - DefaultScreenEdgeMargin));
            float y = Math.Clamp(FiniteOr(rectY, DefaultScreenEdgeMargin), DefaultScreenEdgeMargin, Math.Max(DefaultScreenEdgeMargin, sh - h - DefaultScreenEdgeMargin));

            bool rightHalf = x + w * 0.5f >= sw * 0.5f;
            bool bottomHalf = y + h * 0.5f >= sh * 0.5f;

            config.ToastAnchor = (rightHalf, bottomHalf) switch
            {
                (false, false) => XeHudAnchor.TopLeft,
                (true, false) => XeHudAnchor.TopRight,
                (false, true) => XeHudAnchor.BottomLeft,
                (true, true) => XeHudAnchor.BottomRight
            };
            config.ToastOffsetX = MathF.Round(rightHalf ? Math.Max(DefaultScreenEdgeMargin, sw - (x + w)) : x);
            config.ToastOffsetY = MathF.Round(bottomHalf ? Math.Max(DefaultScreenEdgeMargin, sh - (y + h)) : y);
        }

        public static void SnapRectToGridAndPeers(
            string movingCardId,
            float rawX,
            float rawY,
            float w,
            float h,
            IReadOnlyList<XeHudCardConfig> allCards,
            int screenW,
            int screenH,
            bool enableSnap,
            int gridSnapPx,
            out float snappedX,
            out float snappedY,
            List<XeHudGuideLine>? guidesOut = null)
        {
            guidesOut?.Clear();
            float sw = Math.Max(320, screenW);
            float sh = Math.Max(240, screenH);
            float safeW = MathF.Max(0f, FiniteOr(w, 0f));
            float safeH = MathF.Max(0f, FiniteOr(h, 0f));
            float maxX = Math.Max(DefaultScreenEdgeMargin, sw - safeW - DefaultScreenEdgeMargin);
            float maxY = Math.Max(DefaultScreenEdgeMargin, sh - safeH - DefaultScreenEdgeMargin);

            float x = Math.Clamp(FiniteOr(rawX, DefaultScreenEdgeMargin), DefaultScreenEdgeMargin, maxX);
            float y = Math.Clamp(FiniteOr(rawY, DefaultScreenEdgeMargin), DefaultScreenEdgeMargin, maxY);

            if (!enableSnap)
            {
                snappedX = MathF.Round(x);
                snappedY = MathF.Round(y);
                return;
            }

            int step = Math.Clamp(gridSnapPx, 2, 32);
            float gridX = MathF.Round(x / step) * step;
            float gridY = MathF.Round(y / step) * step;

            float bestDx = PeerSnapThresholdPx + 0.01f;
            float bestX = gridX;
            float? guideX = null;

            float bestDy = PeerSnapThresholdPx + 0.01f;
            float bestY = gridY;
            float? guideY = null;

            float mCx = x + w * 0.5f;
            float mCy = y + h * 0.5f;

            // Snap to horizontal/vertical viewport center lines too
            if (MathF.Abs(mCx - sw * 0.5f) < bestDx)
            {
                bestDx = MathF.Abs(mCx - sw * 0.5f);
                bestX = sw * 0.5f - w * 0.5f;
                guideX = sw * 0.5f;
            }
            if (MathF.Abs(mCy - sh * 0.5f) < bestDy)
            {
                bestDy = MathF.Abs(mCy - sh * 0.5f);
                bestY = sh * 0.5f - h * 0.5f;
                guideY = sh * 0.5f;
            }

            if (allCards != null)
            {
                for (int i = 0; i < allCards.Count; i++)
                {
                    var peer = allCards[i];
                    if (peer == null || string.Equals(peer.Id, movingCardId, StringComparison.Ordinal)) { continue; }
                    var pr = ResolveScreenRect(peer, screenW, screenH);

                    // Left-left, right-right, left-right(+6), right-left(-6), center-center
                    TryAlignX(x, pr.X, pr.X, pr.X, ref bestDx, ref bestX, ref guideX);
                    TryAlignX(x + w, pr.Right, pr.Right - w, pr.Right, ref bestDx, ref bestX, ref guideX);
                    TryAlignX(x, pr.Right + 6f, pr.Right + 6f, pr.Right + 6f, ref bestDx, ref bestX, ref guideX);
                    TryAlignX(x + w, pr.X - 6f, pr.X - 6f - w, pr.X - 6f, ref bestDx, ref bestX, ref guideX);
                    TryAlignX(mCx, pr.CenterX, pr.CenterX - w * 0.5f, pr.CenterX, ref bestDx, ref bestX, ref guideX);

                    TryAlignY(y, pr.Y, pr.Y, pr.Y, ref bestDy, ref bestY, ref guideY);
                    TryAlignY(y + h, pr.Bottom, pr.Bottom - h, pr.Bottom, ref bestDy, ref bestY, ref guideY);
                    TryAlignY(y, pr.Bottom + 6f, pr.Bottom + 6f, pr.Bottom + 6f, ref bestDy, ref bestY, ref guideY);
                    TryAlignY(y + h, pr.Y - 6f, pr.Y - 6f - h, pr.Y - 6f, ref bestDy, ref bestY, ref guideY);
                    TryAlignY(mCy, pr.CenterY, pr.CenterY - h * 0.5f, pr.CenterY, ref bestDy, ref bestY, ref guideY);
                }
            }

            snappedX = Math.Clamp(MathF.Round(bestX), DefaultScreenEdgeMargin, maxX);
            snappedY = Math.Clamp(MathF.Round(bestY), DefaultScreenEdgeMargin, maxY);

            if (guideX.HasValue) { guidesOut?.Add(new XeHudGuideLine(isVertical: true, guideX.Value)); }
            if (guideY.HasValue) { guidesOut?.Add(new XeHudGuideLine(isVertical: false, guideY.Value)); }
        }

        private static void TryAlignX(float mCoord, float pCoord, float candidateX, float guideCoord, ref float bestD, ref float bestX, ref float? guide)
        {
            float d = MathF.Abs(mCoord - pCoord);
            if (d < bestD)
            {
                bestD = d;
                bestX = candidateX;
                guide = guideCoord;
            }
        }

        private static void TryAlignY(float mCoord, float pCoord, float candidateY, float guideCoord, ref float bestD, ref float bestY, ref float? guide)
        {
            float d = MathF.Abs(mCoord - pCoord);
            if (d < bestD)
            {
                bestD = d;
                bestY = candidateY;
                guide = guideCoord;
            }
        }

        public static XeHudLayoutConfig CreatePreset(string presetId)
        {
            var cfg = new XeHudLayoutConfig
            {
                Version = 1,
                Enabled = true,
                OnlyWhenGridOnline = true,
                GridSnapEnabled = true,
                GridSnapPx = 8,
                Cards = new List<XeHudCardConfig>()
            };

            switch (presetId)
            {
                case "clear":
                    return cfg;

                case "captain_dashboard":
                    cfg.Cards.Add(new XeHudCardConfig
                    {
                        Id = "xe_net",
                        Kind = XeHudCardKind.NetworkSummary,
                        Anchor = XeHudAnchor.TopRight,
                        OffsetX = 18f,
                        OffsetY = 92f,
                        Width = 236f,
                        Height = 40f,
                        BgAlpha = 0.72f,
                        ShowHeader = false
                    });
                    cfg.Cards.Add(new XeHudCardConfig
                    {
                        Id = "xe_energy",
                        Kind = XeHudCardKind.EnergyPool,
                        Anchor = XeHudAnchor.TopRight,
                        OffsetX = 18f,
                        OffsetY = 138f,
                        Width = 236f,
                        Height = 74f,
                        BgAlpha = 0.72f,
                        ShowHeader = true
                    });
                    cfg.Cards.Add(new XeHudCardConfig
                    {
                        Id = "xe_stock",
                        Kind = XeHudCardKind.StockList,
                        Anchor = XeHudAnchor.TopRight,
                        OffsetX = 18f,
                        OffsetY = 218f,
                        Width = 236f,
                        Height = 132f,
                        BgAlpha = 0.72f,
                        ShowHeader = true,
                        StockItems = new List<XeHudStockItemRule>
                        {
                            new() { ItemId = "fuelrod", Threshold = 0, UsableOnly = true },
                            new() { ItemId = "weldingfueltank", Threshold = 0, UsableOnly = true },
                            new() { ItemId = "oxygentank", Threshold = 0, UsableOnly = true },
                            new() { ItemId = "antibleeding1", Threshold = 0, UsableOnly = true }
                        }
                    });
                    cfg.Cards.Add(new XeHudCardConfig
                    {
                        Id = "xe_faults",
                        Kind = XeHudCardKind.FaultAlerts,
                        Anchor = XeHudAnchor.TopRight,
                        OffsetX = 18f,
                        OffsetY = 356f,
                        Width = 236f,
                        Height = 112f,
                        BgAlpha = 0.78f,
                        ShowHeader = true,
                        AutoHideWhenEmpty = true
                    });
                    return cfg;

                default: // compact_topright
                    cfg.Cards.Add(new XeHudCardConfig
                    {
                        Id = "xe_energy",
                        Kind = XeHudCardKind.EnergyPool,
                        Anchor = XeHudAnchor.TopRight,
                        OffsetX = 18f,
                        OffsetY = 96f,
                        Width = 224f,
                        Height = 72f,
                        BgAlpha = 0.72f,
                        ShowHeader = true
                    });
                    cfg.Cards.Add(new XeHudCardConfig
                    {
                        Id = "xe_faults",
                        Kind = XeHudCardKind.FaultAlerts,
                        Anchor = XeHudAnchor.TopRight,
                        OffsetX = 18f,
                        OffsetY = 174f,
                        Width = 224f,
                        Height = 104f,
                        BgAlpha = 0.78f,
                        ShowHeader = true,
                        AutoHideWhenEmpty = true
                    });
                    return cfg;
            }
        }
    }
}
