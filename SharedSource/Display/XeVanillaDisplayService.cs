using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Core;
using XenoEnergistics.Network;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.Display
{
    /// <summary>
    /// Wireless XE binding service for vanilla textdisplay and numberdisplay items (zero XML overrides).
    /// Persists bindings in submarine primary XeControllerComponent and drives ItemLabel updates at 1Hz
    /// with grid-inventory-version caching so unchanged grids incur near-zero overhead.
    /// </summary>
    public static class XeVanillaDisplayService
    {
        private const float UpdateIntervalSeconds = 1.0f;

        private static readonly Identifier TextDisplayId = new("textdisplay");
        private static readonly Identifier NumberDisplayId = new("numberdisplay");

        private sealed class EvalCache
        {
            public ushort GridId;
            public int InventoryVersion = -1;
            public bool WasOnline;
            public string LastSignature = string.Empty;
        }

        private static readonly Dictionary<ushort, XeVanillaDisplayBinding> Bindings = new();
        private static readonly Dictionary<ushort, EvalCache> EvalCaches = new();
        private static readonly List<ushort> PruneBuffer = new();
        private static float _accum;
        private static readonly HashSet<int> HydratedSubIds = new();

        public static event Action<ushort, bool, XeVanillaDisplayBinding?>? OnVanillaDisplayBindSynced;
#if SERVER
        public static event Action<ushort, Color, bool>? OnVanillaDisplayVisualSynced;
#endif

        public static bool IsVanillaDisplay(Item? item)
        {
            if (item == null || item.Removed || item.ParentInventory != null)
            {
                return false;
            }
            if (item.Prefab.Identifier != TextDisplayId && item.Prefab.Identifier != NumberDisplayId)
            {
                return false;
            }
            return item.GetComponent<ItemLabel>() != null;
        }

        public static bool TryGetBinding(ushort displayItemId, out XeVanillaDisplayBinding binding)
        {
            if (Bindings.TryGetValue(displayItemId, out var existing))
            {
                binding = existing.Clone();
                return true;
            }
            binding = new XeVanillaDisplayBinding();
            return false;
        }

        public static IReadOnlyList<XeVanillaDisplayBinding> GetAllBindingsSnapshot()
        {
            var list = new List<XeVanillaDisplayBinding>(Bindings.Count);
            foreach (var b in Bindings.Values)
            {
                list.Add(b.Clone());
            }
            return list;
        }

        public static void ApplySyncedBinding(ushort displayItemId, bool bound, XeVanillaDisplayBinding? binding)
        {
            if (displayItemId == 0) { return; }
            if (!bound || binding == null || string.IsNullOrWhiteSpace(binding.TargetItemId))
            {
                Bindings.Remove(displayItemId);
                EvalCaches.Remove(displayItemId);
                OnVanillaDisplayBindSynced?.Invoke(displayItemId, false, null);
                return;
            }

            var norm = XeVanillaDisplayCodec.Normalize(binding);
            norm.DisplayItemId = displayItemId;
            Bindings[displayItemId] = norm;
            EvalCaches.Remove(displayItemId);
            OnVanillaDisplayBindSynced?.Invoke(displayItemId, true, norm.Clone());
        }

        public static XeCommandResult ExecuteBindOrUnbind(
            Character? actor,
            ushort displayItemId,
            bool unbind,
            XeVanillaDisplayBinding? binding)
        {
            if (displayItemId == 0 || Entity.FindEntityByID(displayItemId) is not Item displayItem || !IsVanillaDisplay(displayItem))
            {
                return XeCommandResult.Fail(XeResultCode.InvalidTarget, "xe.result.invalidtarget");
            }

            if (actor != null)
            {
                if (!XePermissionGuard.IsCharacterInteractionEligible(actor))
                {
                    return XeCommandResult.Fail(XeResultCode.CharacterIncapacitated, "xe.result.characterincapacitated");
                }
                if (!XeDebugMode.Enabled && XeServices.Network != null)
                {
                    if (!XeServices.Network.CanInteractWithEntity(actor, displayItemId))
                    {
                        return XeCommandResult.Fail(XeResultCode.Unauthorized, "xe.result.unauthorized");
                    }
                    var grids = XeServices.Network.GetAllGrids();
                    for (int i = 0; i < grids.Count; i++)
                    {
                        var g = grids[i];
                        if (displayItem.Submarine != null &&
                            Entity.FindEntityByID(g.ControllerId) is Item ctrl &&
                            ctrl.Submarine != null &&
                            (ctrl.Submarine.ID == displayItem.Submarine.ID ||
                             XenoEnergistics.Network.SubmarineBoundaryGuard.AreSubmarinesConnected(displayItem.Submarine, ctrl.Submarine)) &&
                            !XeServices.Network.HasAdminPermission(actor, g.GridId))
                        {
                            return XeCommandResult.Fail(XeResultCode.PermissionDenied, "xe.result.permissiondenied");
                        }
                    }
                }
            }

            if (unbind || binding == null || string.IsNullOrWhiteSpace(binding.TargetItemId))
            {
                Bindings.Remove(displayItemId);
                EvalCaches.Remove(displayItemId);
                PersistSubmarineBindings(displayItem.Submarine);
                OnVanillaDisplayBindSynced?.Invoke(displayItemId, false, null);
                return XeCommandResult.Ok(1, "xe.vanilladisplay.msg.unbound");
            }

            var norm = XeVanillaDisplayCodec.Normalize(binding);
            norm.DisplayItemId = displayItemId;
            var dispAnchor = XeEntityAnchor.Capture(displayItem);
            if (dispAnchor.IsValid)
            {
                norm.PrefabId = dispAnchor.PrefabId;
                norm.SubName = string.IsNullOrEmpty(dispAnchor.SubName) ? null : dispAnchor.SubName;
                norm.LocalX = dispAnchor.LocalX;
                norm.LocalY = dispAnchor.LocalY;
            }
            Bindings[displayItemId] = norm;
            EvalCaches.Remove(displayItemId);
            PersistSubmarineBindings(displayItem.Submarine);
            EvaluateSingleDisplay(displayItem, norm, forceUpdate: true);
            OnVanillaDisplayBindSynced?.Invoke(displayItemId, true, norm.Clone());
            return XeCommandResult.Ok(1, "xe.vanilladisplay.msg.bound");
        }

        public static void HydrateFromControllers()
        {
            if (!XeSessionLifecycle.CanCommitCacheFresh) { return; }

            XeNodeRegistry.EnsureSeeded();
            var nodes = XeNodeRegistry.GetNodes();
            HashSet<Submarine>? reboundSubs = null;
            HashSet<int>? newlyHydratedSubs = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                var ctrl = item.GetComponent<XeControllerComponent>();
                if (ctrl == null || item.Submarine == null) { continue; }
                int subId = item.Submarine.ID;
                if (HydratedSubIds.Contains(subId)) { continue; }

                newlyHydratedSubs ??= new HashSet<int>();
                newlyHydratedSubs.Add(subId);

                if (string.IsNullOrWhiteSpace(ctrl.VanillaDisplayBindingsBlob))
                {
                    continue;
                }

                if (!XeVanillaDisplayCodec.TryDeserializeList(ctrl.VanillaDisplayBindingsBlob, out var list))
                {
                    // Preserve corrupt/oversized raw blob read-only instead of wiping on save
                    continue;
                }
                bool anyRebound = false;
                for (int b = 0; b < list.Count; b++)
                {
                    var binding = list[b];
                    bool subNameMismatch = XeControllerBlobStore.HasSubNameMismatch(binding.SubName, item.Submarine);
                    if (!subNameMismatch &&
                        binding.DisplayItemId != 0 &&
                        Entity.FindEntityByID(binding.DisplayItemId) is Item disp &&
                        disp.Submarine == item.Submarine &&
                        IsVanillaDisplay(disp) &&
                        (string.IsNullOrWhiteSpace(binding.PrefabId) ||
                         string.Equals(disp.Prefab?.Identifier.Value, binding.PrefabId, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (string.IsNullOrWhiteSpace(binding.PrefabId) && disp.Prefab != null)
                        {
                            binding.PrefabId = disp.Prefab.Identifier.Value;
                            binding.SubName = disp.Submarine?.Info?.Name;
                            binding.LocalX = disp.Position.X;
                            binding.LocalY = disp.Position.Y;
                            anyRebound = true;
                        }
                        Bindings[binding.DisplayItemId] = binding;
                    }
                    else if (!subNameMismatch &&
                             XeEntityAnchor.TryFromNullable(binding.PrefabId, binding.SubName, binding.LocalX, binding.LocalY, out var anchor) &&
                             item.Submarine != null)
                    {
                        Item? matched = anchor.ResolveBestMatch(
                            item.Submarine,
                            cand => cand.Submarine == item.Submarine && IsVanillaDisplay(cand) && !Bindings.ContainsKey(cand.ID),
                            alsoFromConnectedSubs: false,
                            requireSubNameMatch: true);
                        if (matched != null)
                        {
                            binding.DisplayItemId = matched.ID;
                            binding.SubName = matched.Submarine?.Info?.Name;
                            binding.LocalX = matched.Position.X;
                            binding.LocalY = matched.Position.Y;
                            Bindings[matched.ID] = binding;
                            anyRebound = true;
                        }
                    }
                }
                if (anyRebound && Authority.IsServerAuthority && item.Submarine != null)
                {
                    reboundSubs ??= new HashSet<Submarine>();
                    reboundSubs.Add(item.Submarine);
                }
            }
            if (newlyHydratedSubs != null)
            {
                foreach (int subId in newlyHydratedSubs)
                {
                    HydratedSubIds.Add(subId);
                }
            }
            if (reboundSubs != null && Authority.IsServerAuthority)
            {
                foreach (var sub in reboundSubs)
                {
                    PersistSubmarineBindings(sub);
                }
            }
        }

        public static void OnItemRemoved(Item? item)
        {
            if (item == null || item.ID == 0 || !XeRuntime.IsMainThread) { return; }
            if (Bindings.Remove(item.ID))
            {
                EvalCaches.Remove(item.ID);
                if (Authority.IsServerAuthority && !XeRuntime.IsItemRemovalBlocked())
                {
                    PersistSubmarineBindings(item.Submarine);
                    OnVanillaDisplayBindSynced?.Invoke(item.ID, false, null);
                }
            }
        }

        public static void Tick(float deltaTime)
        {
            if (!Authority.IsServerAuthority) { return; }

            HydrateFromControllers();

            if (Bindings.Count == 0) { return; }

            _accum += Math.Max(0f, deltaTime);
            if (_accum < UpdateIntervalSeconds)
            {
                return;
            }
            _accum = 0f;

            PruneBuffer.Clear();
            foreach (var kv in Bindings)
            {
                if (Entity.FindEntityByID(kv.Key) is not Item disp || !IsVanillaDisplay(disp))
                {
                    PruneBuffer.Add(kv.Key);
                    continue;
                }

                EvaluateSingleDisplay(disp, kv.Value, forceUpdate: false);
            }

            for (int i = 0; i < PruneBuffer.Count; i++)
            {
                ushort id = PruneBuffer[i];
                Bindings.Remove(id);
                EvalCaches.Remove(id);
            }
        }

        private static void EvaluateSingleDisplay(Item disp, XeVanillaDisplayBinding binding, bool forceUpdate)
        {
            var label = disp.GetComponent<ItemLabel>();
            if (label == null) { return; }

            var grid = XeDisplayTelemetryService.ResolveGridForPanel(disp);
            var storage = XeServices.Storage;
            bool online = grid != null && grid.IsOnline && storage != null;
            int version = online ? storage!.GetGridInventoryVersion(grid!.GridId) : -1;

            string sig = $"{binding.TargetItemId}|{binding.Format}|{binding.OnlyCountUsable}|{binding.LowThreshold}|{binding.CustomLabel}";
            if (!forceUpdate &&
                EvalCaches.TryGetValue(disp.ID, out var cache) &&
                cache.WasOnline == online &&
                (!online || (cache.GridId == grid!.GridId && cache.InventoryVersion == version)) &&
                string.Equals(cache.LastSignature, sig, StringComparison.Ordinal))
            {
                return;
            }

            int count = 0;
            if (online)
            {
                var counts = binding.OnlyCountUsable
                    ? storage!.GetUsableItemCountsByIdentifier(grid!.GridId)
                    : storage!.GetTotalItemCountsByIdentifier(grid!.GridId);
                counts.TryGetValue(new Identifier(binding.TargetItemId), out count);
            }

            string resolvedName = binding.TargetItemId;
            if (ItemPrefab.Prefabs.TryGet(new Identifier(binding.TargetItemId), out var prefab))
            {
                resolvedName = prefab.Name?.Value ?? binding.TargetItemId;
            }

            bool isNumberDisplay = disp.Prefab.Identifier == NumberDisplayId;
            string formatted = XeVanillaDisplayCodec.FormatDisplayText(binding, resolvedName, count, online, isNumberDisplay);
            int alertLevel = XeVanillaDisplayCodec.EvaluateAlertLevel(count, binding.LowThreshold, online);
            Color targetColor = alertLevel switch
            {
                0 => new Color(180, 90, 90, 255),
                1 => new Color(255, 85, 85, 255),
                2 => new Color(255, 195, 75, 255),
                _ => new Color(120, 235, 255, 255)
            };

            bool changed = !string.Equals(label.Text, formatted, StringComparison.Ordinal) ||
                           label.TextColor != targetColor;
            if (changed)
            {
                label.IgnoreLocalization = true;
                label.TextColor = targetColor;
                label.Text = formatted;
#if SERVER
                if (Authority.IsMultiplayerServer)
                {
                    disp.CreateServerEvent(label);
                    OnVanillaDisplayVisualSynced?.Invoke(disp.ID, targetColor, true);
                }
#endif
            }

            EvalCaches[disp.ID] = new EvalCache
            {
                GridId = grid?.GridId ?? 0,
                InventoryVersion = version,
                WasOnline = online,
                LastSignature = sig
            };
        }

        public static void PersistSubmarineBindings(Submarine? sub)
        {
            if (sub == null || !XeSessionLifecycle.CanMutatePersistentState) { return; }
            if (!HydratedSubIds.Contains(sub.ID))
            {
                HydrateFromControllers();
                if (!HydratedSubIds.Contains(sub.ID))
                {
                    if (!XeControllerBlobStore.TrySelectControllers(sub, out _, out _)) { return; }
                    HydratedSubIds.Add(sub.ID);
                }
            }

            var subBindings = new List<XeVanillaDisplayBinding>();
            foreach (var kv in Bindings)
            {
                if (Entity.FindEntityByID(kv.Key) is Item disp && !disp.Removed && disp.Submarine == sub)
                {
                    subBindings.Add(kv.Value);
                }
            }

            string blob = XeVanillaDisplayCodec.SerializeList(subBindings);
            XeControllerBlobStore.TryPersistBlob(
                sub,
                isEmptyPayload: subBindings.Count == 0,
                newBlob: blob,
                getter: static c => c.VanillaDisplayBindingsBlob,
                setter: static (c, val) => c.VanillaDisplayBindingsBlob = val,
                canParseExisting: static raw => XeVanillaDisplayCodec.TryDeserializeList(raw, out _));
        }

        public static void Reset()
        {
            Bindings.Clear();
            EvalCaches.Clear();
            PruneBuffer.Clear();
            _accum = 0f;
            HydratedSubIds.Clear();
        }

        public static void ClearEventHandlers()
        {
            OnVanillaDisplayBindSynced = null;
#if SERVER
            OnVanillaDisplayVisualSynced = null;
#endif
        }
    }
}
