using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;

namespace XenoEnergistics.AI
{
    /// <summary>
    /// Official Barotrauma plugin factory registering the standalone "Cleanup to XE Terminal" order.
    /// Does not override vanilla "cleanupitems".
    /// </summary>
    public sealed class XeCleanupOrderFactory : IOrderObjectiveFactory
    {
        public static readonly Identifier OrderId = "xe_cleanup_to_me".ToIdentifier();

        public AIObjective? CreateObjectiveFromOrder(
            AIObjectiveManager objectiveManager,
            Order order,
            Character character,
            float priorityModifier)
        {
            if (order == null || order.Identifier != OrderId || character == null)
            {
                return null;
            }

            return new AIObjectiveXeCleanupToMe(character, objectiveManager, priorityModifier);
        }
    }

    public sealed class AIObjectiveXeCleanupToMe : AIObjective
    {
        private const float TerminalDepositRange = 220f;
        private const float RescanIntervalSeconds = 1.5f;

        private readonly List<ushort> _pickedItemIds = new();
        private readonly HashSet<ushort> _ignoredItemIds = new();
        private Item? _currentTargetItem;
        private Item? _targetTerminal;
        private AIObjectiveGetItem? _getItemObj;
        private AIObjectiveGoTo? _goToTerminalObj;
        private float _rescanTimer;

        public override Identifier Identifier { get; set; } = XeCleanupOrderFactory.OrderId;
        public override bool KeepDivingGearOn => true;
        public override bool AllowAutomaticItemUnequipping => false;

        public AIObjectiveXeCleanupToMe(
            Character character,
            AIObjectiveManager objectiveManager,
            float priorityModifier)
            : base(character, objectiveManager, priorityModifier)
        {
        }

        public override bool IsDuplicate<T>(T otherObjective)
        {
            return otherObjective is AIObjectiveXeCleanupToMe;
        }

        protected override float GetPriority()
        {
            if (!IsAllowed || character == null || character.Removed || character.IsDead || character.IsIncapacitated)
            {
                return 0f;
            }
            if (FindNearestOnlineTerminal(character) == null)
            {
                return 0f;
            }
            return Math.Max(0f, PriorityModifier * AIObjectiveManager.HighestOrderPriority * 0.65f);
        }

        protected override void Act(float deltaTime)
        {
            if (character == null || character.Removed || character.Inventory == null)
            {
                Abandon = true;
                return;
            }

            PrunePickedIds();

            // Phase 2: if we already picked up an item for cleanup, walk to the nearest online terminal and deposit ONLY picked items.
            if (_pickedItemIds.Count > 0)
            {
                _targetTerminal = FindNearestOnlineTerminal(character);
                if (_targetTerminal == null)
                {
                    Abandon = true;
                    return;
                }

                float dist = Vector2.Distance(character.WorldPosition, _targetTerminal.WorldPosition);
                if (dist <= TerminalDepositRange)
                {
                    XeServices.Storage?.ExecuteDepositItems(character, _targetTerminal.ID, _pickedItemIds);
                    _pickedItemIds.Clear();
                    _targetTerminal = null;
                    _goToTerminalObj = null;
                    return;
                }

                TryAddSubObjective(
                    ref _goToTerminalObj,
                    () => new AIObjectiveGoTo(_targetTerminal, character, objectiveManager, repeat: false, getDivingGearIfNeeded: false, priorityModifier: PriorityModifier, minimumCloseEnoughDistance: 120f),
                    onCompleted: () =>
                    {
                        if (_targetTerminal != null && !_targetTerminal.Removed && _pickedItemIds.Count > 0)
                        {
                            XeServices.Storage?.ExecuteDepositItems(character, _targetTerminal.ID, _pickedItemIds);
                            _pickedItemIds.Clear();
                        }
                        _goToTerminalObj = null;
                    },
                    onAbandon: () =>
                    {
                        _goToTerminalObj = null;
                        _targetTerminal = null;
                    });
                return;
            }

            // Phase 1: locate a valid loose cleanup item on player sub and pick it up using vanilla AIObjectiveGetItem.
            if (_currentTargetItem == null || _currentTargetItem.Removed || !IsEligibleCleanupItem(_currentTargetItem, character))
            {
                _rescanTimer -= Math.Max(0f, deltaTime);
                if (_rescanTimer > 0f)
                {
                    return;
                }
                _rescanTimer = RescanIntervalSeconds;
                _currentTargetItem = FindNextCleanupTarget(character);
                if (_currentTargetItem == null)
                {
                    // Idle briefly when ship floor is clean; order stays active like vanilla cleanup.
                    return;
                }
            }

            Item captured = _currentTargetItem;
            TryAddSubObjective(
                ref _getItemObj,
                () => new AIObjectiveGetItem(character, captured, objectiveManager, equip: false, priorityModifier: PriorityModifier),
                onCompleted: () =>
                {
                    if (captured != null && !captured.Removed && character.Inventory.Contains(captured))
                    {
                        if (!_pickedItemIds.Contains(captured.ID))
                        {
                            _pickedItemIds.Add(captured.ID);
                        }
                    }
                    _currentTargetItem = null;
                    _getItemObj = null;
                },
                onAbandon: () =>
                {
                    if (captured != null)
                    {
                        _ignoredItemIds.Add(captured.ID);
                    }
                    _currentTargetItem = null;
                    _getItemObj = null;
                });
        }

        protected override bool CheckObjectiveState()
        {
            return false;
        }

        public override void Reset()
        {
            base.Reset();
            _pickedItemIds.Clear();
            _ignoredItemIds.Clear();
            _currentTargetItem = null;
            _targetTerminal = null;
            _getItemObj = null;
            _goToTerminalObj = null;
            _rescanTimer = 0f;
        }

        private void PrunePickedIds()
        {
            for (int i = _pickedItemIds.Count - 1; i >= 0; i--)
            {
                if (Entity.FindEntityByID(_pickedItemIds[i]) is not Item it ||
                    it.Removed ||
                    character?.Inventory == null ||
                    !character.Inventory.Contains(it))
                {
                    _pickedItemIds.RemoveAt(i);
                }
            }
        }

        private Item? FindNextCleanupTarget(Character actor)
        {
            if (Item.ItemList == null || actor.Submarine == null) { return null; }

            Item? best = null;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var item = Item.ItemList[i];
                if (!IsEligibleCleanupItem(item, actor)) { continue; }
                float dSq = Vector2.DistanceSquared(actor.WorldPosition, item.WorldPosition);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = item;
                }
            }
            return best;
        }

        private bool IsEligibleCleanupItem(Item? item, Character actor)
        {
            if (item == null || item.Removed || _ignoredItemIds.Contains(item.ID)) { return false; }
            if (item.Submarine == null || item.Submarine.Info?.Type != SubmarineType.Player) { return false; }
            if (item.OrderedToBeIgnored || item.HasTag(Tags.IgnoredByAI)) { return false; }
            if (XeMissionBridge.IsProtectedMissionItem(item)) { return false; }
            if (XeLinkerComponent.IsController(item) ||
                XeLinkerComponent.IsDrive(item) ||
                XeLinkerComponent.IsAutoAssembler(item) ||
                XeLinkerComponent.IsDisplayPanel(item) ||
                item.GetComponent<XeStorageCellComponent>() != null ||
                item.GetComponent<XeEnergyCellComponent>() != null)
            {
                return false;
            }

            if (!AIObjectiveCleanupItems.IsValidTarget(item, actor, checkInventory: false, allowUnloading: false, requireValidContainer: false, ignoreItemsMarkedForDeconstruction: true))
            {
                return false;
            }

            if (XeServices.Network != null &&
                item.Submarine != null &&
                XeServices.Storage != null &&
                FindNearestOnlineTerminal(actor) is Item term)
            {
                var grid = XeServices.Network.ResolveGridForTerminal(term.ID);
                if (grid != null && XeServices.Storage.IsKeyAiLocked(grid.GridId, XenoEnergistics.Storage.XeItemVariantHelper.BuildItemKey(item, out _)))
                {
                    return false;
                }
            }

            return true;
        }

        private static Item? FindNearestOnlineTerminal(Character actor)
        {
            if (Item.ItemList == null || XeServices.Network == null) { return null; }

            Item? best = null;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var item = Item.ItemList[i];
                if (item == null || item.Removed) { continue; }
                if (item.Submarine == null || item.Submarine.Info?.Type != SubmarineType.Player) { continue; }
                if (item.GetComponent<XeTerminalComponent>() == null) { continue; }
                if (XeServices.Network.ResolveGridForTerminal(item.ID) is not { IsOnline: true }) { continue; }

                float dSq = Vector2.DistanceSquared(actor.WorldPosition, item.WorldPosition);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = item;
                }
            }
            return best;
        }
    }
}
