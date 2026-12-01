#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Plugins;
using ELN;
using ELN.Core;
using ELN.Protocol;
using ELN.Rendering;
using ELN.UI;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only GUI lifecycle for ElnTerminalComponent.
    /// </summary>
    public partial class ElnTerminalComponent
    {
        private static IGameScreen? cachedGameScreen;

        private ElnTerminalUiBuilder? uiBuilder;
        private Identifier resolutionEventId;
        private bool eventsSubscribed;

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

        protected override bool ShouldDrawHUDComponentSpecific(Character character)
        {
            if (!IsWireless)
            {
                return base.ShouldDrawHUDComponentSpecific(character);
            }

            if (character == null || character.IsIncapacitated)
            {
                return false;
            }

            if (!character.HasEquippedItem(item) && !ElnWirelessHotkeyController.IsHotkeyPinned(item.ID))
            {
                return false;
            }

            // Hide handheld overlay when player interacts with another wall machine/cabinet.
            return character.SelectedItem == null || character.SelectedItem == item;
        }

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
                resolutionEventId = $"eln_terminal_res_{item.ID}".ToIdentifier();
            }

            uiBuilder ??= new ElnTerminalUiBuilder(item.ID, TerminalViewModel.Instance);
            uiBuilder.Build(GuiFrame, DepositTray);

            if (!eventsSubscribed)
            {
                ElnCommandBus.OnCommandFeedback += OnTerminalFeedback;
                ElnCommandBus.OnGridDirectoryReady += OnGridDirectoryReady;
                ElnCommandBus.OnLocateResult += OnLocateResultReceived;
                ElnCommandBus.OnAutomationStateReady += OnAutomationStateReady;
                eventsSubscribed = true;
            }

            GameScreen?.RegisterResolutionChangeEvent(resolutionEventId, HandleResolutionChanged);
        }

        public override void AddToGUIUpdateList(int order = 0)
        {
            base.AddToGUIUpdateList(order);
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            if (character == Character.Controlled)
            {
                if (TerminalViewModel.Instance.ActiveTerminalId != item.ID)
                {
                    ushort prevId = TerminalViewModel.Instance.ActiveTerminalId;
                    if (prevId != 0)
                    {
                        ElnCommandBus.SetTerminalViewing(prevId, false);
                    }
                    TerminalViewModel.Instance.SetActiveTerminal(item.ID);
                    ElnCommandBus.SetTerminalViewing(item.ID, true);
                }

                if (Authority.IsServerAuthority)
                {
                    TerminalViewModel.Instance.RefreshFromLocalAuthority(item.ID);
                }
            }

            uiBuilder?.Refresh();
        }

        partial void OnClientRemoved()
        {
            if (!resolutionEventId.IsEmpty)
            {
                GameScreen?.DeregisterResolutionChangeEvent(resolutionEventId);
                resolutionEventId = Identifier.Empty;
            }

            if (eventsSubscribed)
            {
                ElnCommandBus.OnCommandFeedback -= OnTerminalFeedback;
                ElnCommandBus.OnGridDirectoryReady -= OnGridDirectoryReady;
                ElnCommandBus.OnLocateResult -= OnLocateResultReceived;
                ElnCommandBus.OnAutomationStateReady -= OnAutomationStateReady;
                eventsSubscribed = false;
            }

            if (TerminalViewModel.Instance.ActiveTerminalId == item.ID)
            {
                ElnDragDropBridge.Clear();
                ElnCommandBus.SetTerminalViewing(item.ID, false);
                TerminalViewModel.Instance.ClearActiveTerminal(item.ID);
            }

            uiBuilder = null;
        }

        private void HandleResolutionChanged()
        {
            if (GuiFrame != null && uiBuilder != null)
            {
                uiBuilder.Build(GuiFrame, DepositTray);
            }
        }

        private void OnTerminalFeedback(ushort entityId, ElnCommandResult result)
        {
            if (entityId != item.ID)
            {
                return;
            }
            TerminalViewModel.Instance.SetFeedback(entityId, result);
            uiBuilder?.Refresh();
        }

        private void OnGridDirectoryReady(ElnNetGridDirectorySync directory)
        {
            if (directory.TerminalId != item.ID)
            {
                return;
            }
            uiBuilder?.ApplyGridDirectory(directory);
        }

        private void OnAutomationStateReady(ElnNetAutomationStateSync state)
        {
            if (state.TerminalId != item.ID)
            {
                return;
            }
            uiBuilder?.ApplyAutomationState(state);
        }

        private void OnLocateResultReceived(ElnNetLocateResult result)
        {
            if (result.TerminalId != item.ID)
            {
                return;
            }

            if (result.TargetEntityIds == null || result.TargetEntityIds.Length == 0)
            {
                TerminalViewModel.Instance.SetFeedback(
                    item.ID,
                    ElnCommandResult.Fail(ElnResultCode.ItemNotFound, "eln.msg.locatenotfound"));
            }
            else
            {
                ElnCabinetLocatorOverlay.Highlight(result.TargetEntityIds, result.Label);
                TerminalViewModel.Instance.SetFeedback(
                    item.ID,
                    ElnCommandResult.Ok(result.TargetEntityIds.Length, "eln.msg.located"));
            }
            uiBuilder?.Refresh();
        }
    }
}
#endif
