#if CLIENT
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using XenoEnergistics.Rendering;

namespace XenoEnergistics.UI
{
    public readonly struct XeMinimapBeacon
    {
        public ushort EntityId { get; init; }
        public Color Color { get; init; }
        public string Label { get; init; }
        public float FillRatio { get; init; }
    }

    /// <summary>
    /// Submarine room blueprint widget built directly on vanilla <see cref="MiniMap.CreateMiniMap"/>
    /// (native ScanLines / ScanLinesSeamless merged hull polygons, door bars, and optional BlueprintEffect
    /// submarine shell baking), extended with XE storage node beacons and click-to-filter room selection.
    /// </summary>
    public sealed class XeSubmarineMinimapWidget
    {
        private static readonly Color BlueprintTint = XeUiPalette.AccentBlue;
        private static readonly Color DoorIndicatorColor = XeUiPalette.WithAlpha(XeUiPalette.TextSage, 200);
        private static readonly Color FilteredRoomFill = XeUiPalette.WithAlpha(XeUiPalette.StatusAmber, 215);
        private static readonly Color FilteredRoomBorder = XeUiPalette.StatusGold;
        private static readonly Color ActiveNodeRoomBorder = XeUiPalette.WithAlpha(XeUiPalette.TextCyan, 240);

        private readonly ushort terminalId;
        private readonly List<XeMinimapBeacon> beacons = new();
        private readonly List<(Rectangle HitRect, XeMinimapBeacon Beacon)> drawnBeacons = new();
        private readonly Dictionary<string, int> roomNodeCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Rectangle> roomPrimaryRects = new(StringComparer.OrdinalIgnoreCase);

        private GUIFrame? containerFrame;
        private GUIFrame? mapViewport;
        private GUIFrame? miniMapHost;
        private GUIFrame? miniMapFrame;
        private ImmutableDictionary<MapEntity, MiniMapGUIComponent>? miniMapElements;
        private RenderTarget2D? blueprintTexture;

        private ushort builtSubId;
        private Point builtViewportSize;
        private int builtHullCount;
        private bool rebuildRequested = true;
        private int blueprintDrawFailures;
        private readonly Dictionary<(string Room, int Count), (string Label, string Tooltip)> roomTextCache = new();
        private LanguageIdentifier cachedRoomTextLang;

        private ushort selectedEntityId;
        private ushort pressedEntityId;
        private string hoveredRoomName = string.Empty;

        public Action<ushort>? OnBeaconClicked { get; set; }
        public Action<string>? OnRoomClicked { get; set; }
        public bool RoomSelectionMode { get; set; }
        public string SelectedRoomName { get; set; } = string.Empty;
        public string TooltipWithNodesKey { get; set; } = "xe.net.room.tipnodes";
        public string TooltipEmptyKey { get; set; } = "xe.net.room.tipempty";

        public bool Visible
        {
            get => containerFrame?.Visible ?? false;
            set
            {
                if (containerFrame != null)
                {
                    containerFrame.Visible = value;
                    if (value)
                    {
                        EnsureVanillaMiniMapBuilt();
                        SyncHullVisualStates();
                        XeUiKit.FlushLayout(containerFrame, commitVisible: true);
                    }
                }
            }
        }

        public XeSubmarineMinimapWidget(ushort terminalId)
        {
            this.terminalId = terminalId;
        }

        public static string ResolveHullRoomName(Hull? hull)
        {
            if (hull == null) { return string.Empty; }
            string? raw = hull.DisplayName?.Value;
            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = hull.RoomName;
            }
            if (string.IsNullOrWhiteSpace(raw)) { return string.Empty; }
            string trimmed = raw.Trim();
            if (trimmed.StartsWith("roomname.", StringComparison.OrdinalIgnoreCase))
            {
                return TextManager.Get(trimmed).Fallback(trimmed).Value;
            }
            return trimmed;
        }

        public GUIFrame Build(GUIComponent parent, float heightRatio, bool showHeader = true)
        {
            DisposeBlueprintTexture();
            miniMapFrame = null;
            miniMapElements = null;
            builtSubId = 0;
            builtViewportSize = Point.Zero;
            builtHullCount = 0;
            rebuildRequested = true;

            containerFrame = new GUIFrame(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), "InnerFrameDark");
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.94f), containerFrame.RectTransform, Anchor.Center), isHorizontal: false, Anchor.TopLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.03f
            };

            if (showHeader)
            {
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.14f), layout.RectTransform), TextManager.Get("xe.minimap.title").Fallback("Submarine Spatial Radar"), Color.LightCyan, GUIStyle.SmallFont, Alignment.CenterLeft)
                {
                    AutoScaleHorizontal = true,
                    CanBeFocused = false
                };
            }

            mapViewport = new GUIFrame(new RectTransform(new Vector2(1f, showHeader ? 0.83f : 1f), layout.RectTransform), null)
            {
                CanBeFocused = false
            };

            // Layer 0: Dark sonar backdrop + vanilla BlueprintEffect baked submarine silhouette
            new GUICustomComponent(new RectTransform(Vector2.One, mapViewport.RectTransform, Anchor.Center), DrawBackdropAndBlueprint, UpdateInteraction)
            {
                CanBeFocused = false
            };

            // Layer 1: Genuine vanilla MiniMap.CreateMiniMap(...) ScanLines rooms & doors
            miniMapHost = new GUIFrame(new RectTransform(Vector2.One, mapViewport.RectTransform, Anchor.Center), null)
            {
                CanBeFocused = false
            };

            // Layer 2: Foreground XE storage node beacons, terminal marker, and room labels
            new GUICustomComponent(new RectTransform(Vector2.One, mapViewport.RectTransform, Anchor.Center), DrawForegroundOverlay)
            {
                CanBeFocused = false
            };

            return containerFrame;
        }

        public void SetBeacons(IReadOnlyList<XeMinimapBeacon> items, ushort selectedId = 0)
        {
            beacons.Clear();
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].EntityId != 0)
                    {
                        beacons.Add(items[i]);
                    }
                }
            }
            selectedEntityId = selectedId;

            if (Visible)
            {
                EnsureVanillaMiniMapBuilt();
                SyncHullVisualStates();
            }
        }

        public void Cleanup()
        {
            DisposeBlueprintTexture();
            miniMapHost?.ClearChildren();
            miniMapFrame = null;
            miniMapElements = null;
            drawnBeacons.Clear();
            roomNodeCounts.Clear();
            roomPrimaryRects.Clear();
            builtSubId = 0;
            builtViewportSize = Point.Zero;
            builtHullCount = 0;
            rebuildRequested = true;
        }

        private void DisposeBlueprintTexture()
        {
            if (blueprintTexture != null)
            {
                if (!blueprintTexture.IsDisposed)
                {
                    blueprintTexture.Dispose();
                }
                blueprintTexture = null;
            }
        }

        private Submarine? ResolveSubmarine(out Item? termItem)
        {
            termItem = Entity.FindEntityByID(terminalId) as Item;
            if (termItem == null || termItem.Removed) { return null; }
            return XeTerminalUiBuilder.ResolveTerminalSubmarine(terminalId) ?? termItem.Submarine;
        }

        private static string BuildDockedSignature(Submarine sub)
        {
            var borders = sub.GetDockedBorders(allowDifferentTeam: false);
            var connected = sub.GetConnectedSubs();
            var sb = new System.Text.StringBuilder(64);
            sb.Append((int)borders.X).Append(',').Append((int)borders.Y).Append(',')
              .Append((int)borders.Width).Append(',').Append((int)borders.Height).Append('|');
            foreach (var cs in connected)
            {
                if (cs != null) { sb.Append(cs.ID).Append(','); }
            }
            return sb.ToString();
        }

        private string builtDockedSignature = string.Empty;

        private void EnsureVanillaMiniMapBuilt()
        {
            if (mapViewport == null || miniMapHost == null) { return; }
            var vpRect = mapViewport.Rect;
            if (vpRect.Width <= 20 || vpRect.Height <= 20) { return; }

            var sub = ResolveSubmarine(out _);
            if (sub == null)
            {
                if (miniMapFrame != null)
                {
                    Cleanup();
                }
                return;
            }

            int hullCount = Hull.HullList.Count;
            string dockedSig = BuildDockedSignature(sub);
            bool needsRebuild = rebuildRequested ||
                                miniMapFrame == null ||
                                builtSubId != sub.ID ||
                                builtViewportSize != vpRect.Size ||
                                builtHullCount != hullCount ||
                                !string.Equals(builtDockedSignature, dockedSig, StringComparison.Ordinal);
            if (!needsRebuild)
            {
                return;
            }

            rebuildRequested = false;
            builtSubId = sub.ID;
            builtViewportSize = vpRect.Size;
            builtHullCount = hullCount;
            builtDockedSignature = dockedSig;

            DisposeBlueprintTexture();
            miniMapHost.ClearChildren();
            miniMapFrame = null;
            miniMapElements = null;

            // Collect vanilla status-monitor doors via shared SubmarineEntityIndex
            var doorItems = new List<MapEntity>();
            var subSnap = XenoEnergistics.Network.SubmarineEntityIndex.GetSnapshot(sub);
            for (int i = 0; i < subSnap.Doors.Count; i++)
            {
                var it = subSnap.Doors[i];
                if (!XenoEnergistics.Storage.XeItemPolicy.IsWorldEntityInteractable(it)) { continue; }
                if (it.Prefab == null || !it.Prefab.ShowInStatusMonitor) { continue; }
                doorItems.Add(it);
            }

            try
            {
                miniMapFrame = MiniMap.CreateMiniMap(
                    sub,
                    miniMapHost,
                    MiniMapSettings.Default,
                    doorItems.Count > 0 ? doorItems : null,
                    out var elements);
                miniMapElements = elements;
            }
            catch
            {
                miniMapFrame = null;
                miniMapElements = null;
                return;
            }

            // Decorate vanilla Door points-of-interest with vanilla ScanLines door bars (non-blocking)
            if (miniMapElements != null)
            {
                foreach (var kv in miniMapElements)
                {
                    if (kv.Key is Item doorItem && doorItem.GetComponent<Door>() != null)
                    {
                        Point size = kv.Value.BorderComponent.Rect.Size;
                        size.X = Math.Max(size.X, 6);
                        size.Y = Math.Max(size.Y, 6);
                        float thickness = Math.Min(2f, Math.Min(size.X, size.Y) / 8f);
                        new GUIFrame(new RectTransform(size, kv.Value.RectComponent.RectTransform, Anchor.Center), "ScanLines", DoorIndicatorColor)
                        {
                            OutlineColor = DoorIndicatorColor,
                            OutlineThickness = thickness,
                            CanBeFocused = false
                        };
                    }
                }
            }

            TryBakeSubmarineBlueprint(sub);
            SyncHullVisualStates();
            XeUiKit.FlushLayout(miniMapHost, commitVisible: containerFrame?.Visible ?? false);
        }

        private void TryBakeSubmarineBlueprint(Submarine sub)
        {
            if (miniMapFrame == null ||
                GameMain.Instance?.GraphicsDevice == null ||
                GameMain.GameScreen?.BlueprintEffect == null ||
                MapEntity.MapEntityList == null)
            {
                return;
            }

            Rectangle container = miniMapFrame.Rect;
            if (container.Width <= 16 || container.Height <= 16) { return; }

            var subEntities = new List<MapEntity>();
            for (int i = 0; i < MapEntity.MapEntityList.Count; i++)
            {
                var me = MapEntity.MapEntityList[i];
                if (me == null || me.IsHidden) { continue; }
                if (!sub.IsEntityFoundOnThisSub(me, includingConnectedSubs: true, allowDifferentType: true)) { continue; }
                if (me is Structure st && !st.IsPlatform && st.Sprite != null)
                {
                    subEntities.Add(st);
                }
                else if (me is Item it && !it.Removed && it.Sprite != null && it.ParentInventory == null && it.GetComponent<Pickable>() == null)
                {
                    subEntities.Add(it);
                }
            }

            if (subEntities.Count == 0) { return; }
            subEntities.Sort((a, b) => b.SpriteDepth.CompareTo(a.SpriteDepth));

            Rectangle dockedBorders = sub.GetDockedBorders(allowDifferentTeam: false);
            if (dockedBorders.Width <= 0 || dockedBorders.Height <= 0) { return; }
            dockedBorders.Location += sub.WorldPosition.ToPoint();

            const int inflate = 48;
            int rtW = Math.Clamp(container.Width + inflate * 2, 32, 2048);
            int rtH = Math.Clamp(container.Height + inflate * 2, 32, 2048);
            var gd = GameMain.Instance?.GraphicsDevice;
            if (gd == null || gd.IsDisposed) { return; }
            var prevTargets = gd.GetRenderTargets();
            RenderTarget2D? rt = null;
            try
            {
                rt = new RenderTarget2D(gd, rtW, rtH, mipMap: false, SurfaceFormat.Color, DepthFormat.None);
                using var sb = new SpriteBatch(gd);
                gd.SetRenderTarget(rt);
                gd.Clear(Color.Transparent);
                sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);

                RectangleF borderF = dockedBorders;
                RectangleF frameF = new RectangleF(0f, 0f, container.Width, container.Height);

                for (int i = 0; i < subEntities.Count; i++)
                {
                    var me = subEntities[i];
                    var rel = new RelativeEntityRect(borderF, me.WorldRect);
                    Vector2 loc = rel.PositionRelativeTo(frameF, skipOffset: true);
                    Vector2 size = rel.SizeRelativeTo(frameF);
                    if (size.X <= 0.5f || size.Y <= 0.5f) { continue; }

                    if (me is Structure s && s.Sprite != null && XeRuleIconHelper.IsSpriteDrawable(s.Sprite))
                    {
                        var sp = s.Sprite;
                        Vector2 texOffset = s.TextureOffset;
                        texOffset = new Vector2(
                            MathUtils.PositiveModulo(-texOffset.X, sp.SourceRect.Width * s.TextureScale.X * s.Scale),
                            MathUtils.PositiveModulo(-texOffset.Y, sp.SourceRect.Height * s.TextureScale.Y * s.Scale));
                        Vector2 ratio = new Vector2(size.X / Math.Max(1f, s.Rect.Width), size.Y / Math.Max(1f, s.Rect.Height));
                        sp.DrawTiled(
                            sb,
                            loc + size * 0.5f + new Vector2(inflate, inflate),
                            size,
                            rotation: MathHelper.ToRadians(s.Rotation),
                            origin: size * 0.5f,
                            color: s.SpriteColor,
                            startOffset: texOffset * ratio,
                            textureScale: s.TextureScale * s.Scale * ratio,
                            depth: s.SpriteDepth,
                            spriteEffects: sp.effects ^ s.SpriteEffects);
                    }
                    else if (me is Item item && item.Sprite != null && XeRuleIconHelper.IsSpriteDrawable(item.Sprite))
                    {
                        var sp = item.Sprite;
                        Vector2 scale = new Vector2(size.X / Math.Max(1f, sp.size.X), size.Y / Math.Max(1f, sp.size.Y));
                        Vector2 originOffset = new Vector2(sp.Origin.X * scale.X, sp.Origin.Y * scale.Y);
                        sp.Draw(sb, loc + originOffset + new Vector2(inflate, inflate), item.SpriteColor, sp.Origin, item.RotationRad, scale, item.SpriteEffects);
                    }
                }

                sb.End();
                blueprintTexture = rt;
                rt = null;
            }
            catch
            {
                rt?.Dispose();
            }
            finally
            {
                if (!gd.IsDisposed)
                {
                    gd.SetRenderTargets(prevTargets);
                }
            }
        }

        private void RecountNodesPerRoom(Submarine sub)
        {
            roomNodeCounts.Clear();
            for (int i = 0; i < beacons.Count; i++)
            {
                if (Entity.FindEntityByID(beacons[i].EntityId) is not Item bItem || bItem.Removed)
                {
                    continue;
                }
                if (!sub.IsEntityFoundOnThisSub(bItem, includingConnectedSubs: true, allowDifferentType: true))
                {
                    continue;
                }
                string rn = ResolveHullRoomName(bItem.CurrentHull);
                if (!string.IsNullOrEmpty(rn))
                {
                    roomNodeCounts.TryGetValue(rn, out int prev);
                    roomNodeCounts[rn] = prev + 1;
                }
            }
        }

        private void SyncHullVisualStates()
        {
            if (miniMapElements == null || mapViewport == null) { return; }
            var sub = ResolveSubmarine(out _);
            if (sub == null) { return; }

            RecountNodesPerRoom(sub);
            Vector2 mouse = PlayerInput.MousePosition;
            bool mouseInViewport = mapViewport.Rect.Contains(mouse);

            // Resolve hovered room from vanilla MiniMap hull components
            hoveredRoomName = string.Empty;
            if (mouseInViewport)
            {
                foreach (var kv in miniMapElements)
                {
                    if (kv.Key is not Hull hull) { continue; }
                    var rc = kv.Value.RectComponent;
                    if (!rc.Visible) { continue; }
                    if (GUI.MouseOn == rc || rc.Rect.Contains(mouse))
                    {
                        hoveredRoomName = ResolveHullRoomName(hull);
                        break;
                    }
                }
            }

            // Apply vanilla ScanLines fill + polygon outline colors per room state
            foreach (var kv in miniMapElements)
            {
                if (kv.Key is not Hull hull) { continue; }
                var (rectComp, borderComp) = kv.Value;
                if (!rectComp.Visible) { continue; }

                string rn = ResolveHullRoomName(hull);
                roomNodeCounts.TryGetValue(rn, out int cnt);
                bool isFiltered = !string.IsNullOrEmpty(SelectedRoomName) &&
                                  !string.IsNullOrEmpty(rn) &&
                                  string.Equals(rn, SelectedRoomName, StringComparison.OrdinalIgnoreCase);
                bool isHovered = !string.IsNullOrEmpty(hoveredRoomName) &&
                                 !string.IsNullOrEmpty(rn) &&
                                 string.Equals(rn, hoveredRoomName, StringComparison.OrdinalIgnoreCase);

                if (isFiltered)
                {
                    rectComp.Color = FilteredRoomFill;
                    borderComp.OutlineColor = FilteredRoomBorder;
                }
                else if (isHovered)
                {
                    rectComp.Color = Color.Lerp(MiniMap.MiniMapBaseColor, Color.White, 0.45f);
                    borderComp.OutlineColor = Color.White;
                }
                else if (cnt > 0)
                {
                    rectComp.Color = MiniMap.MiniMapBaseColor * 0.92f;
                    borderComp.OutlineColor = ActiveNodeRoomBorder;
                }
                else
                {
                    rectComp.Color = MiniMap.MiniMapBaseColor * 0.30f;
                    borderComp.OutlineColor = MiniMap.MiniMapBaseColor * 0.48f;
                }

                rectComp.ToolTip = !string.IsNullOrEmpty(rn) ? GetCachedRoomText(rn, cnt).Tooltip : string.Empty;
            }
        }

        private (string Label, string Tooltip) GetCachedRoomText(string roomName, int count)
        {
            var lang = GameSettings.CurrentConfig.Language;
            if (cachedRoomTextLang != lang)
            {
                cachedRoomTextLang = lang;
                roomTextCache.Clear();
            }
            var key = (roomName, count);
            if (!roomTextCache.TryGetValue(key, out var cached))
            {
                string label = count > 0 ? $"{roomName} ({count})" : roomName;
                string tooltip = FormatRoomTooltip(roomName, count);
                cached = (label, tooltip);
                if (roomTextCache.Count > 256) { roomTextCache.Clear(); }
                roomTextCache[key] = cached;
            }
            return cached;
        }

        private void UpdateInteraction(float deltaTime, GUICustomComponent component)
        {
            if (containerFrame == null || !containerFrame.Visible || mapViewport == null)
            {
                hoveredRoomName = string.Empty;
                return;
            }

            EnsureVanillaMiniMapBuilt();
            SyncHullVisualStates();

            Vector2 mouse = PlayerInput.MousePosition;
            if (!mapViewport.Rect.Contains(mouse))
            {
                if (PlayerInput.PrimaryMouseButtonReleased())
                {
                    pressedEntityId = 0;
                }
                return;
            }

            if (RoomSelectionMode)
            {
                if (!string.IsNullOrEmpty(hoveredRoomName) && PlayerInput.PrimaryMouseButtonClicked())
                {
                    OnRoomClicked?.Invoke(hoveredRoomName);
                }
                return;
            }

            // Embedded radar mode: prioritize clicking a node beacon, fallback to clicking a room
            XeMinimapBeacon? hoveredBeacon = null;
            float bestDistSq = 16f * 16f;
            for (int i = 0; i < drawnBeacons.Count; i++)
            {
                var (r, b) = drawnBeacons[i];
                float dx = mouse.X - r.Center.X;
                float dy = mouse.Y - r.Center.Y;
                float d2 = dx * dx + dy * dy;
                if (d2 <= bestDistSq)
                {
                    bestDistSq = d2;
                    hoveredBeacon = b;
                }
            }

            if (hoveredBeacon.HasValue)
            {
                var b = hoveredBeacon.Value;
                if (PlayerInput.PrimaryMouseButtonDown())
                {
                    pressedEntityId = b.EntityId;
                    XeCabinetLocatorOverlay.BeginHoldPan(b.EntityId, b.Label);
                }
                else if (PlayerInput.PrimaryMouseButtonClicked() || (pressedEntityId == b.EntityId && PlayerInput.PrimaryMouseButtonReleased()))
                {
                    pressedEntityId = 0;
                    // If the user just held to pan the camera, stay in the terminal instead of closing it on release.
                    if (XeCabinetLocatorOverlay.ConsumeSuppressedClick())
                    {
                        return;
                    }
                    selectedEntityId = b.EntityId;
                    XeCabinetLocatorOverlay.Highlight(new[] { b.EntityId }, b.Label);
                    TerminalViewModel.SetFeedbackForTerminal(terminalId, Core.XeCommandResult.Ok(1, "xe.msg.located"));
                    OnBeaconClicked?.Invoke(b.EntityId);
                }
            }
            else
            {
                if (PlayerInput.PrimaryMouseButtonReleased())
                {
                    pressedEntityId = 0;
                }

                if (!string.IsNullOrEmpty(hoveredRoomName) && PlayerInput.PrimaryMouseButtonClicked())
                {
                    OnRoomClicked?.Invoke(hoveredRoomName);
                }
            }
        }

        private void DrawBackdropAndBlueprint(SpriteBatch sb, GUICustomComponent component)
        {
            var rect = component.Rect;
            if (rect.Width <= 20 || rect.Height <= 20) { return; }
            if (sb.GraphicsDevice == null || sb.GraphicsDevice.IsDisposed) { return; }

            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), XeUiPalette.WithAlpha(XeUiPalette.BackdropDim, 245), isFilled: true);
            GUI.DrawRectangle(sb, new Vector2(rect.X, rect.Y), new Vector2(rect.Width, rect.Height), XeUiPalette.WithAlpha(XeUiPalette.Divider, 200), isFilled: false);

            var sub = ResolveSubmarine(out _);
            bool needsRebuild = sub == null
                ? miniMapFrame != null
                : (rebuildRequested ||
                   miniMapFrame == null ||
                   builtSubId != sub.ID ||
                   builtViewportSize != rect.Size ||
                   builtHullCount != Hull.HullList.Count ||
                   !string.Equals(builtDockedSignature, BuildDockedSignature(sub), StringComparison.Ordinal) ||
                   (blueprintTexture != null && blueprintTexture.IsDisposed));

            if (needsRebuild)
            {
                // Always end the outer SpriteBatch before switching RenderTarget2D or disposing old targets
                Rectangle prevScissor = sb.GraphicsDevice.ScissorRectangle;
                sb.End();
                try
                {
                    EnsureVanillaMiniMapBuilt();
                }
                finally
                {
                    if (!sb.GraphicsDevice.IsDisposed)
                    {
                        sb.GraphicsDevice.ScissorRectangle = prevScissor;
                        sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                    }
                }
            }

            if (blueprintTexture != null &&
                !blueprintTexture.IsDisposed &&
                miniMapFrame != null &&
                GameMain.GameScreen?.BlueprintEffect is { IsDisposed: false } fx)
            {
                Rectangle prevScissor = sb.GraphicsDevice.ScissorRectangle;
                sb.End();
                bool innerEnded = false;
                try
                {
                    fx.Parameters["width"]?.SetValue((float)blueprintTexture.Width);
                    fx.Parameters["height"]?.SetValue((float)blueprintTexture.Height);

                    sb.Begin(
                        sortMode: SpriteSortMode.Deferred,
                        blendState: BlendState.NonPremultiplied,
                        samplerState: GUI.SamplerState,
                        depthStencilState: null,
                        rasterizerState: GameMain.ScissorTestEnable,
                        effect: fx);
                    sb.GraphicsDevice.ScissorRectangle = rect;
                    Vector2 origin = new Vector2(blueprintTexture.Width * 0.5f, blueprintTexture.Height * 0.5f);
                    sb.Draw(blueprintTexture, miniMapFrame.Center, null, BlueprintTint * 0.22f, 0f, origin, 1f, SpriteEffects.None, 0f);
                    sb.End();
                    innerEnded = true;
                    blueprintDrawFailures = 0;
                }
                catch (Exception)
                {
                    if (!innerEnded)
                    {
                        try { sb.End(); } catch { }
                    }
                    DisposeBlueprintTexture();
                    if (++blueprintDrawFailures <= 2)
                    {
                        rebuildRequested = true;
                    }
                }
                finally
                {
                    if (!sb.GraphicsDevice.IsDisposed)
                    {
                        sb.GraphicsDevice.ScissorRectangle = prevScissor;
                        sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                    }
                }
            }
        }

        private void DrawForegroundOverlay(SpriteBatch sb, GUICustomComponent component)
        {
            drawnBeacons.Clear();
            roomPrimaryRects.Clear();

            var rect = component.Rect;
            if (rect.Width <= 20 || rect.Height <= 20) { return; }

            var sub = ResolveSubmarine(out var termItem);
            if (sub == null || miniMapFrame == null || miniMapElements == null || miniMapElements.Count == 0)
            {
                DrawCenteredEmpty(sb, rect);
                return;
            }

            RecountNodesPerRoom(sub);

            RectangleF worldBorders = sub.GetDockedBorders(allowDifferentTeam: false);
            worldBorders.Location += sub.WorldPosition;
            RectangleF mapRectF = miniMapFrame.Rect;

            Vector2 ProjectEntityCenter(MapEntity entity)
            {
                var rel = new RelativeEntityRect(worldBorders, entity.WorldRect);
                Vector2 local = rel.PositionRelativeTo(mapRectF, skipOffset: true) + rel.SizeRelativeTo(mapRectF) * 0.5f;
                return new Vector2(miniMapFrame.Rect.X + local.X, miniMapFrame.Rect.Y + local.Y);
            }

            // Draw terminal "you are here" indicator using vanilla YouAreHereCircle sprite when available
            if (termItem != null && !termItem.Removed && sub.IsEntityFoundOnThisSub(termItem, includingConnectedSubs: true, allowDifferentType: true))
            {
                Vector2 tp = ProjectEntityCenter(termItem);
                Sprite? hereSprite = GUIStyle.YouAreHereCircle.Value?.Sprite;
                if (XeRuleIconHelper.IsSpriteDrawable(hereSprite))
                {
                    float targetPx = Math.Clamp(rect.Width / 46f, 10f, 16f);
                    float scale = targetPx / hereSprite!.size.X;
                    hereSprite.Draw(sb, tp, GUIStyle.Red * 0.85f, hereSprite.Origin, 0f, scale);
                }
                else
                {
                    GUI.DrawRectangle(sb, new Rectangle((int)tp.X - 4, (int)tp.Y - 4, 8, 8), Color.White, isFilled: false, thickness: 1.5f);
                }
            }

            // Draw XE storage / drive beacons on top of vanilla ScanLines rooms
            float pulse = 0.65f + 0.35f * MathF.Sin((float)Timing.TotalTime * 5f);
            Vector2 mouse = PlayerInput.MousePosition;

            for (int i = 0; i < beacons.Count; i++)
            {
                var b = beacons[i];
                if (Entity.FindEntityByID(b.EntityId) is not Item item || item.Removed)
                {
                    continue;
                }
                if (!sub.IsEntityFoundOnThisSub(item, includingConnectedSubs: true, allowDifferentType: true))
                {
                    continue;
                }

                Vector2 sp = ProjectEntityCenter(item);
                bool isSel = b.EntityId == selectedEntityId;
                int size = isSel ? 9 : 7;
                var box = new Rectangle((int)(sp.X - size * 0.5f), (int)(sp.Y - size * 0.5f), size, size);
                bool hovered = !RoomSelectionMode && (box.Contains(mouse) || (Math.Abs(mouse.X - sp.X) <= 7f && Math.Abs(mouse.Y - sp.Y) <= 7f));

                Color c = isSel ? Color.Gold : (hovered ? Color.White : b.Color * pulse);
                GUI.DrawRectangle(sb, box, c, isFilled: true);
                if (isSel || hovered)
                {
                    GUI.DrawRectangle(sb, new Rectangle(box.X - 2, box.Y - 2, box.Width + 4, box.Height + 4), Color.Cyan, isFilled: false, thickness: 1.5f);
                }

                drawnBeacons.Add((box, b));
            }

            // Pick largest visible hull rect per localized room name for clean, non-overlapping labels
            foreach (var kv in miniMapElements)
            {
                if (kv.Key is not Hull hull) { continue; }
                var rc = kv.Value.RectComponent;
                if (!rc.Visible) { continue; }
                string rn = ResolveHullRoomName(hull);
                if (string.IsNullOrEmpty(rn)) { continue; }
                Rectangle r = rc.Rect;
                if (!roomPrimaryRects.TryGetValue(rn, out var best) ||
                    (long)r.Width * r.Height > (long)best.Width * best.Height)
                {
                    roomPrimaryRects[rn] = r;
                }
            }

            foreach (var kv in roomPrimaryRects)
            {
                string rn = kv.Key;
                Rectangle r = kv.Value;
                if (r.Width < 52 || r.Height < 24) { continue; }

                roomNodeCounts.TryGetValue(rn, out int cnt);
                string label = GetCachedRoomText(rn, cnt).Label;
                Vector2 sz = GUIStyle.SmallFont.MeasureString(label);
                if (sz.X > r.Width - 6)
                {
                    label = rn;
                    sz = GUIStyle.SmallFont.MeasureString(label);
                }
                if (sz.X > r.Width - 6 || sz.Y > r.Height - 4) { continue; }

                bool isFiltered = !string.IsNullOrEmpty(SelectedRoomName) &&
                                  string.Equals(rn, SelectedRoomName, StringComparison.OrdinalIgnoreCase);
                bool isHovered = !string.IsNullOrEmpty(hoveredRoomName) &&
                                 string.Equals(rn, hoveredRoomName, StringComparison.OrdinalIgnoreCase);
                Color textColor = isFiltered
                    ? Color.LightGoldenrodYellow
                    : (isHovered ? Color.White : (cnt > 0 ? XeUiPalette.WithAlpha(XeUiPalette.BorderSubtle, 240) : XeUiPalette.WithAlpha(XeUiPalette.TextSubtle, 185)));

                Vector2 pos = new Vector2(r.Center.X - sz.X * 0.5f, r.Y + 4f);
                GUI.DrawString(sb, pos + Vector2.One, label, XeUiPalette.WithAlpha(XeUiPalette.BackdropHeavy, 200), font: GUIStyle.SmallFont);
                GUI.DrawString(sb, pos, label, textColor, font: GUIStyle.SmallFont);
            }
        }

        private string FormatRoomTooltip(string roomName, int nodeCount)
        {
            if (nodeCount > 0)
            {
                return TextManager.GetWithVariables(TooltipWithNodesKey, ("%1", roomName), ("%2", nodeCount.ToString()))
                    .Fallback($"{roomName} ({nodeCount})").Value;
            }
            return TextManager.GetWithVariable(TooltipEmptyKey, "%1", roomName)
                .Fallback($"{roomName} (0)").Value;
        }

        private static void DrawCenteredEmpty(SpriteBatch sb, Rectangle rect)
        {
            string msg = TextManager.Get("xe.minimap.empty").Fallback("No submarine hull layout").Value;
            Vector2 sz = GUIStyle.SmallFont.MeasureString(msg);
            GUI.DrawString(sb, new Vector2(rect.Center.X - sz.X * 0.5f, rect.Center.Y - sz.Y * 0.5f), msg, GUIStyle.TextColorDim, font: GUIStyle.SmallFont);
        }
    }
}
#endif
