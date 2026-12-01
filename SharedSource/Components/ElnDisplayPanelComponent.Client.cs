#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Plugins;
using ELN.Core;
using ELN.Display;
using ELN.Rendering;
using ELN.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only world-screen renderer and editor GUI lifecycle for ElnDisplayPanelComponent.
    /// </summary>
    public partial class ElnDisplayPanelComponent : IDrawableComponent
    {
        private static IGameScreen? cachedGameScreen;

        private ElnDisplayEditorUiBuilder? uiBuilder;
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
                if (item == null || item.Removed) { return new Vector2(96f, 40f); }
                var cluster = ElnDisplayClusterManager.GetClusterForPanel(item.ID);
                if (cluster != null && cluster.MasterEntityId == item.ID)
                {
                    return new Vector2(
                        Math.Max(96f, cluster.MaxWorldX - cluster.MinWorldX + 24f),
                        Math.Max(40f, cluster.MaxWorldY - cluster.MinWorldY + 24f));
                }
                return new Vector2(Math.Max(96f, item.RectWidth), Math.Max(40f, item.RectHeight));
            }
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

            if (resolutionEventId.IsEmpty)
            {
                resolutionEventId = $"eln_display_res_{item.ID}".ToIdentifier();
            }

            ushort masterId = ElnDisplayClusterManager.ResolveMasterPanelId(item.ID);
            if (uiBuilder == null || uiBuilder.PanelId != masterId)
            {
                uiBuilder = new ElnDisplayEditorUiBuilder(masterId);
            }
            uiBuilder.Build(GuiFrame);

            if (!feedbackSubscribed)
            {
                ElnCommandBus.OnCommandFeedback += OnDisplayFeedback;
                feedbackSubscribed = true;
            }

            GameScreen?.RegisterResolutionChangeEvent(resolutionEventId, HandleResolutionChanged);
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            if (item != null)
            {
                ushort masterId = ElnDisplayClusterManager.ResolveMasterPanelId(item.ID);
                if (uiBuilder != null && uiBuilder.PanelId != masterId && GuiFrame != null)
                {
                    uiBuilder = new ElnDisplayEditorUiBuilder(masterId);
                    uiBuilder.Build(GuiFrame);
                }
            }
            uiBuilder?.SyncFromState();
        }

        public void Draw(SpriteBatch spriteBatch, bool editing, float itemDepth, Color? overrideColor = null)
        {
            if (item == null || item.Removed || item.ParentInventory != null) { return; }
            ElnDisplayWorldRenderer.DrawPanel(spriteBatch, this, item, itemDepth);
        }

        partial void OnClientRemoved()
        {
            uiBuilder?.Cleanup();
            if (feedbackSubscribed)
            {
                ElnCommandBus.OnCommandFeedback -= OnDisplayFeedback;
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

        private void OnDisplayFeedback(ushort entityId, ElnCommandResult result)
        {
            if (item == null) { return; }
            ushort masterId = ElnDisplayClusterManager.ResolveMasterPanelId(item.ID);
            if (entityId == item.ID || entityId == masterId)
            {
                uiBuilder?.SetFeedback(result);
            }
        }
    }
}
#endif
