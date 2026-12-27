#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Plugins;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Rendering;
using XenoEnergistics.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only world-screen renderer and editor GUI lifecycle for XeDisplayPanelComponent.
    /// </summary>
    public partial class XeDisplayPanelComponent : IDrawableComponent
    {
        private static IGameScreen? cachedGameScreen;

        private XeDisplayEditorUiBuilder? uiBuilder;
        private Identifier resolutionEventId;
        private bool feedbackSubscribed;

        private static IGameScreen? GameScreen
        {
            get
            {
                if (cachedGameScreen == null)
                {
                    try
                    {
                        cachedGameScreen = PluginServiceProvider.GetService<IGameScreen>();
                    }
                    catch
                    {
                        cachedGameScreen = null;
                    }
                }
                return cachedGameScreen;
            }
        }

        public override bool RecreateGUIOnResolutionChange => true;

        public Vector2 DrawSize
        {
            get
            {
                if (item == null || item.Removed) { return new Vector2(72f, 72f); }
                var cluster = XeDisplayClusterManager.GetClusterForPanel(item.ID);
                if (cluster != null && cluster.MasterEntityId == item.ID)
                {
                    return new Vector2(
                        Math.Max(72f, cluster.MaxWorldX - cluster.MinWorldX + 24f),
                        Math.Max(72f, cluster.MaxWorldY - cluster.MinWorldY + 24f));
                }
                return new Vector2(Math.Max(72f, item.RectWidth), Math.Max(72f, item.RectHeight));
            }
        }

        protected override bool ShouldDrawHUDComponentSpecific(Character character)
        {
            return IsMountedFast && base.ShouldDrawHUDComponentSpecific(character);
        }

        partial void OnClientInit()
        {
            item?.EnableDrawableComponent(this);
            if (GuiFrame != null)
            {
                CreateGUI();
            }
        }

        protected override void CreateGUI()
        {
            if (GuiFrame == null || item == null) { return; }

            if (resolutionEventId.IsEmpty && item.ID != 0)
            {
                resolutionEventId = $"xe_display_res_{item.ID}".ToIdentifier();
            }
            else if (resolutionEventId.IsEmpty)
            {
                resolutionEventId = $"xe_display_res_tmp_{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this)}".ToIdentifier();
            }

            ushort masterId = XeDisplayClusterManager.ResolveMasterPanelId(item.ID);
            if (uiBuilder == null || uiBuilder.PanelId != masterId)
            {
                uiBuilder?.Cleanup();
                uiBuilder = new XeDisplayEditorUiBuilder(masterId);
            }
            uiBuilder.Build(GuiFrame);

            if (!feedbackSubscribed)
            {
                XeCommandBus.OnCommandFeedback += OnDisplayFeedback;
                feedbackSubscribed = true;
            }

            GameScreen?.RegisterResolutionChangeEvent(resolutionEventId, HandleResolutionChanged);
        }

        partial void OnClientSelected()
        {
            EnsureBuilderMatchesClusterMaster();
            uiBuilder?.SyncConfigFromMaster();
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            EnsureBuilderMatchesClusterMaster();
            uiBuilder?.SyncFromState();
        }

        private void EnsureBuilderMatchesClusterMaster()
        {
            if (item == null) { return; }
            ushort masterId = XeDisplayClusterManager.ResolveMasterPanelId(item.ID);
            if (uiBuilder != null && uiBuilder.PanelId != masterId && GuiFrame != null)
            {
                uiBuilder.Cleanup();
                uiBuilder = new XeDisplayEditorUiBuilder(masterId);
                uiBuilder.Build(GuiFrame);
            }
        }

        public void Draw(SpriteBatch spriteBatch, bool editing, float itemDepth, Color? overrideColor = null)
        {
            if (!IsMountedFast) { return; }
            XeDisplayWorldRenderer.DrawPanel(spriteBatch, this, item!, itemDepth);
        }

        partial void OnClientRemoved()
        {
            uiBuilder?.Cleanup();
            uiBuilder = null;
            if (feedbackSubscribed)
            {
                XeCommandBus.OnCommandFeedback -= OnDisplayFeedback;
                feedbackSubscribed = false;
            }

            if (!resolutionEventId.IsEmpty)
            {
                GameScreen?.DeregisterResolutionChangeEvent(resolutionEventId);
                resolutionEventId = Identifier.Empty;
            }
        }

        private void HandleResolutionChanged()
        {
            CreateGUI();
        }

        private void OnDisplayFeedback(ushort entityId, XeCommandResult result)
        {
            if (item == null) { return; }
            ushort masterId = XeDisplayClusterManager.ResolveMasterPanelId(item.ID);
            if (entityId == item.ID || entityId == masterId)
            {
                uiBuilder?.SetFeedback(result);
            }
        }
    }
}
#endif
