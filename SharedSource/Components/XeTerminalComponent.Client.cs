#if CLIENT
using System;
using Barotrauma;
using Barotrauma.Plugins;
using XenoEnergistics;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using XenoEnergistics.Protocol;
using XenoEnergistics.Rendering;
using XenoEnergistics.UI;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Client-only GUI lifecycle for XeTerminalComponent.
    /// </summary>
    public partial class XeTerminalComponent
    {
        private static IGameScreen? cachedGameScreen;

        private XeTerminalUiBuilder? uiBuilder;
        private Identifier resolutionEventId;
        private bool eventsSubscribed;
        private double nextInterestRetryTime;
        private int interestRetryCount;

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
            if (XeCabinetLocatorOverlay.IsHoldPanActive)
            {
                return false;
            }

            if (!IsWireless)
            {
                return base.ShouldDrawHUDComponentSpecific(character);
            }

            if (!XePermissionGuard.IsCharacterInteractionEligible(character))
            {
                return false;
            }

            bool equipped = character.HasEquippedItem(item);
            if (equipped && XeWirelessHotkeyController.IsSuppressedWhileEquipped)
            {
                return false;
            }

            if (!equipped && !XeWirelessHotkeyController.IsHotkeyPinned(item.ID))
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

            if (resolutionEventId.IsEmpty && item.ID != 0)
            {
                resolutionEventId = $"xe_terminal_res_{item.ID}".ToIdentifier();
            }
            else if (resolutionEventId.IsEmpty)
            {
                resolutionEventId = $"xe_terminal_res_tmp_{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this)}".ToIdentifier();
            }

            uiBuilder ??= new XeTerminalUiBuilder(item.ID, TerminalViewModel.GetOrCreate(item.ID), isAccessPanel: IsAccessPanel);
            uiBuilder.Build(GuiFrame);

            if (!eventsSubscribed)
            {
                XeCommandBus.OnCommandFeedback += OnTerminalFeedback;
                XeCommandBus.OnGridDirectoryReady += OnGridDirectoryReady;
                XeCommandBus.OnLocateResult += OnLocateResultReceived;
                XeCommandBus.OnAutomationStateReady += OnAutomationStateReady;
                eventsSubscribed = true;
            }

            GameScreen?.RegisterResolutionChangeEvent(resolutionEventId, HandleResolutionChanged);
        }

        public override void AddToGUIUpdateList(int order = 0)
        {
            if (XeCabinetLocatorOverlay.IsHoldPanActive)
            {
                return;
            }
            base.AddToGUIUpdateList(order);
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            if (character == Character.Controlled)
            {
                var session = TerminalViewModel.GetOrCreate(item.ID);
                if (uiBuilder != null && !ReferenceEquals(uiBuilder.ViewModel, session) && GuiFrame != null)
                {
                    uiBuilder.Cleanup();
                    uiBuilder = new XeTerminalUiBuilder(item.ID, session, isAccessPanel: IsAccessPanel);
                    uiBuilder.Build(GuiFrame);
                }
                if (TerminalViewModel.CurrentActiveTerminalId != item.ID)
                {
                    ushort prevId = TerminalViewModel.CurrentActiveTerminalId;
                    if (prevId != 0)
                    {
                        XeCommandBus.SetTerminalViewing(prevId, false);
                    }
                    session.SetActiveTerminal(item.ID);
                    XeCommandBus.SetTerminalViewing(item.ID, true);
                    interestRetryCount = 0;
                    nextInterestRetryTime = Timing.TotalTime + 1.5;
                }
                else if (Authority.IsClientOnly &&
                         !session.HasReceivedServerHeader &&
                         !ClientMessenger.ProtocolMismatchDetected &&
                         !(session.FeedbackIsError && !string.IsNullOrEmpty(session.FeedbackText)) &&
                         Timing.TotalTime >= nextInterestRetryTime)
                {
                    interestRetryCount++;
                    nextInterestRetryTime = Timing.TotalTime + (interestRetryCount <= 2 ? 2.0 : 4.0);
                    XeCommandBus.SetTerminalViewing(item.ID, true);
                }

                if (Authority.IsServerAuthority)
                {
                    session.RefreshFromLocalAuthority(item.ID);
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
                XeCommandBus.OnCommandFeedback -= OnTerminalFeedback;
                XeCommandBus.OnGridDirectoryReady -= OnGridDirectoryReady;
                XeCommandBus.OnLocateResult -= OnLocateResultReceived;
                XeCommandBus.OnAutomationStateReady -= OnAutomationStateReady;
                eventsSubscribed = false;
            }

            if (TerminalViewModel.CurrentActiveTerminalId == item.ID)
            {
                XeDragDropBridge.Clear();
                XeCommandBus.SetTerminalViewing(item.ID, false);
            }
            TerminalViewModel.Release(item.ID);
            interestRetryCount = 0;
            nextInterestRetryTime = 0;

            uiBuilder?.Cleanup();
            uiBuilder = null;
        }

        private void HandleResolutionChanged()
        {
            if (GuiFrame != null && uiBuilder != null)
            {
                uiBuilder.Build(GuiFrame);
            }
        }

        private void OnTerminalFeedback(ushort entityId, XeCommandResult result)
        {
            if (entityId != item.ID)
            {
                return;
            }
            TerminalViewModel.SetFeedbackForTerminal(entityId, result);
            uiBuilder?.Refresh();
        }

        private void OnGridDirectoryReady(XeNetGridDirectorySync directory)
        {
            if (directory.TerminalId != item.ID)
            {
                return;
            }
            uiBuilder?.ApplyGridDirectory(directory);
        }

        private void OnAutomationStateReady(XeNetAutomationStateSync state)
        {
            if (state.TerminalId != item.ID)
            {
                return;
            }
            uiBuilder?.ApplyAutomationState(state);
        }

        private void OnLocateResultReceived(XeNetLocateResult result)
        {
            if (result.TerminalId != item.ID)
            {
                return;
            }

            if (result.TargetEntityIds == null || result.TargetEntityIds.Length == 0)
            {
                TerminalViewModel.SetFeedbackForTerminal(
                    item.ID,
                    XeCommandResult.Fail(XeResultCode.ItemNotFound, "xe.msg.locatenotfound"));
            }
            else
            {
                XeCabinetLocatorOverlay.Highlight(result.TargetEntityIds, result.Label);
                TerminalViewModel.SetFeedbackForTerminal(
                    item.ID,
                    XeCommandResult.Ok(result.TargetEntityIds.Length, "xe.msg.located"));
                XeCabinetLocatorOverlay.CloseActiveTerminalForLocate(item.ID);
            }
            uiBuilder?.Refresh();
        }
    }
}
#endif
