#if CLIENT
using Barotrauma;
using Barotrauma.Plugins;
using ELN.Core;
using ELN.UI;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only GUI lifecycle for ElnLevelEmitterComponent.
    /// </summary>
    public partial class ElnLevelEmitterComponent
    {
        private static IGameScreen? cachedGameScreen;

        private ElnLevelEmitterUiBuilder? uiBuilder;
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

        partial void OnClientInit()
        {
            if (GuiFrame != null)
            {
                CreateGUI();
            }
        }

        protected override void CreateGUI()
        {
            if (GuiFrame == null) { return; }

            if (resolutionEventId.IsEmpty)
            {
                resolutionEventId = $"eln_emitter_res_{item.ID}".ToIdentifier();
            }

            uiBuilder ??= new ElnLevelEmitterUiBuilder(item.ID);
            uiBuilder.Build(GuiFrame);

            if (!feedbackSubscribed)
            {
                ElnCommandBus.OnCommandFeedback += OnEmitterFeedback;
                feedbackSubscribed = true;
            }

            GameScreen?.RegisterResolutionChangeEvent(resolutionEventId, HandleResolutionChanged);
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            uiBuilder?.SyncFromState();
        }

        partial void OnClientRemoved()
        {
            if (feedbackSubscribed)
            {
                ElnCommandBus.OnCommandFeedback -= OnEmitterFeedback;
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

        private void OnEmitterFeedback(ushort entityId, ElnCommandResult result)
        {
            if (entityId == item.ID)
            {
                uiBuilder?.SetFeedback(result);
            }
        }
    }
}
#endif
