#if CLIENT
using Barotrauma;
using Barotrauma.Plugins;
using ELN.Core;
using ELN.UI;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only GUI lifecycle for ElnStorageBusComponent.
    /// </summary>
    public partial class ElnStorageBusComponent
    {
        private static IGameScreen? cachedGameScreen;

        private ElnStorageBusUiBuilder? uiBuilder;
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
            if (GuiFrame == null)
            {
                return;
            }

            if (resolutionEventId.IsEmpty)
            {
                resolutionEventId = $"eln_bus_res_{item.ID}".ToIdentifier();
            }

            uiBuilder ??= new ElnStorageBusUiBuilder(item.ID);
            uiBuilder.Build(GuiFrame);

            if (!feedbackSubscribed)
            {
                ElnCommandBus.OnCommandFeedback += OnBusFeedback;
                feedbackSubscribed = true;
            }

            GameScreen?.RegisterResolutionChangeEvent(resolutionEventId, HandleResolutionChanged);
        }

        public override void AddToGUIUpdateList(int order = 0)
        {
            base.AddToGUIUpdateList(order);
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            uiBuilder?.SyncFromState();
        }

        partial void OnClientRemoved()
        {
            if (!resolutionEventId.IsEmpty)
            {
                GameScreen?.DeregisterResolutionChangeEvent(resolutionEventId);
                resolutionEventId = Identifier.Empty;
            }

            if (feedbackSubscribed)
            {
                ElnCommandBus.OnCommandFeedback -= OnBusFeedback;
                feedbackSubscribed = false;
            }

            uiBuilder = null;
        }

        private void HandleResolutionChanged()
        {
            if (GuiFrame != null && uiBuilder != null)
            {
                uiBuilder.Build(GuiFrame);
            }
        }

        private void OnBusFeedback(ushort entityId, ElnCommandResult result)
        {
            if (entityId != item.ID)
            {
                return;
            }
            uiBuilder?.SetFeedback(result);
        }
    }
}
#endif
