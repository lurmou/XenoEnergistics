using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using ELN.Core;
using ELN.Network;
using Microsoft.Xna.Framework;

namespace ELN.Display
{
    /// <summary>
    /// Wireless ELN binding service for vanilla textdisplay and numberdisplay items (zero XML overrides).
    /// Persists bindings in submarine primary ElnControllerComponent and drives ItemLabel updates at 1Hz
    /// with grid-inventory-version caching so unchanged grids incur near-zero overhead.
    /// </summary>
    public static class ElnVanillaDisplayService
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

        private static readonly Dictionary<ushort, ElnVanillaDisplayBinding> Bindings = new();
        private static readonly Dictionary<ushort, EvalCache> EvalCaches = new();
        private static readonly List<ushort> PruneBuffer = new();
        private static float _accum;
        private static bool _hydratedFromControllers;

        public static event Action<ushort, bool, ElnVanillaDisplayBinding?>? OnVanillaDisplayBindSynced;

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

        public static bool TryGetBinding(ushort displayItemId, out ElnVanillaDisplayBinding binding)
        {
            if (Bindings.TryGetValue(displayItemId, out var existing))
            {
                binding = existing.Clone();
                return true;
            }
            binding = new ElnVanillaDisplayBinding();
            return false;
        }

        public static IReadOnlyList<ElnVanillaDisplayBinding> GetAllBindingsSnapshot()
        {
            var list = new List<ElnVanillaDisplayBinding>(Bindings.Count);
            foreach (var b in Bindings.Values)
            {
                list.Add(b.Clone());
            }
            return list;
        }

        public static void ApplySyncedBinding(ushort displayItemId, bool bound, ElnVanillaDisplayBinding? binding)
        {
            if (displayItemId == 0) { return; }
            if (!bound || binding == null || string.IsNullOrWhiteSpace(binding.TargetItemId))
            {
                Bindings.Remove(displayItemId);
                EvalCaches.Remove(displayItemId);
                OnVanillaDisplayBindSynced?.Invoke(displayItemId, false, null);
                return;
            }

            var norm = ElnVanillaDisplayCodec.Normalize(binding);
            norm.DisplayItemId = displayItemId;
            Bindings[displayItemId] = norm;
            EvalCaches.Remove(displayItemId);
            OnVanillaDisplayBindSynced?.Invoke(displayItemId, true, norm.Clone());
        }

        public static ElnCommandResult ExecuteBindOrUnbind(
            Character? actor,
            ushort displayItemId,
            bool unbind,
            ElnVanillaDisplayBinding? binding)
        {
            if (displayItemId == 0 || Entity.FindEntityByID(displayItemId) is not Item displayItem || !IsVanillaDisplay(displayItem))
            {
                return ElnCommandResult.Fail(ElnResultCode.InvalidTarget, "eln.result.invalidtarget");
            }

            if (actor != null)
            {
                if (actor.Removed || actor.IsDead || actor.IsIncapacitated)
                {
                    return ElnCommandResult.Fail(ElnResultCode.CharacterIncapacitated, "eln.result.characterincapacitated");
                }
                if (!ElnDebugMode.Enabled && ElnServices.Network != null && !ElnServices.Network.CanInteractWithEntity(actor, displayItemId))
                {
                    return ElnCommandResult.Fail(ElnResultCode.Unauthorized, "eln.result.unauthorized");
                }
            }

            if (unbind || binding == null || string.IsNullOrWhiteSpace(binding.TargetItemId))
            {
                Bindings.Remove(displayItemId);
                EvalCaches.Remove(displayItemId);
                PersistSubmarineBindings(displayItem.Submarine);
                OnVanillaDisplayBindSynced?.Invoke(displayItemId, false, null);
                return ElnCommandResult.Ok(1, "eln.vanilladisplay.msg.unbound");
            }

            var norm = ElnVanillaDisplayCodec.Normalize(binding);
            norm.DisplayItemId = displayItemId;
            Bindings[displayItemId] = norm;
            EvalCaches.Remove(displayItemId);
            PersistSubmarineBindings(displayItem.Submarine);
            EvaluateSingleDisplay(displayItem, norm, forceUpdate: true);
            OnVanillaDisplayBindSynced?.Invoke(displayItemId, true, norm.Clone());
            return ElnCommandResult.Ok(1, "eln.vanilladisplay.msg.bound");
        }

        public static void HydrateFromControllers()
        {
            if (_hydratedFromControllers) { return; }
            _hydratedFromControllers = true;

            ElnNodeRegistry.EnsureSeeded();
            var nodes = ElnNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                var ctrl = item.GetComponent<ElnControllerComponent>();
                if (ctrl == null || string.IsNullOrWhiteSpace(ctrl.VanillaDisplayBindingsBlob))
                {
                    continue;
                }

                var list = ElnVanillaDisplayCodec.DeserializeList(ctrl.VanillaDisplayBindingsBlob);
                for (int b = 0; b < list.Count; b++)
                {
                    var binding = list[b];
                    if (Entity.FindEntityByID(binding.DisplayItemId) is Item disp && IsVanillaDisplay(disp))
                    {
                        Bindings[binding.DisplayItemId] = binding;
                    }
                }
            }
        }

        public static void OnItemRemoved(Item? item)
        {
            if (item == null || item.ID == 0) { return; }
            if (Bindings.Remove(item.ID))
            {
                EvalCaches.Remove(item.ID);
                if (Authority.IsServerAuthority)
                {
                    PersistSubmarineBindings(item.Submarine);
                    OnVanillaDisplayBindSynced?.Invoke(item.ID, false, null);
                }
            }
        }

        public static void Tick(float deltaTime)
        {
            if (!Authority.IsServerAuthority) { return; }

            if (!_hydratedFromControllers)
            {
                HydrateFromControllers();
            }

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

        private static void EvaluateSingleDisplay(Item disp, ElnVanillaDisplayBinding binding, bool forceUpdate)
        {
            var label = disp.GetComponent<ItemLabel>();
            if (label == null) { return; }

            var grid = ElnDisplayTelemetryService.ResolveGridForPanel(disp);
            var storage = ElnServices.Storage;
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
            string formatted = ElnVanillaDisplayCodec.FormatDisplayText(binding, resolvedName, count, online, isNumberDisplay);
            int alertLevel = ElnVanillaDisplayCodec.EvaluateAlertLevel(count, binding.LowThreshold, online);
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
                if (GameMain.Server != null)
                {
                    disp.CreateServerEvent(label);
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

        private static void PersistSubmarineBindings(Submarine? sub)
        {
            if (sub == null) { return; }

            var subBindings = new List<ElnVanillaDisplayBinding>();
            foreach (var kv in Bindings)
            {
                if (Entity.FindEntityByID(kv.Key) is Item disp && !disp.Removed && disp.Submarine == sub)
                {
                    subBindings.Add(kv.Value);
                }
            }

            string blob = ElnVanillaDisplayCodec.SerializeList(subBindings);
            var nodes = ElnNodeRegistry.GetNodes();
            Item? primaryController = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                var it = nodes[i];
                if (it.Submarine == sub && it.GetComponent<ElnControllerComponent>() != null)
                {
                    if (primaryController == null || it.ID < primaryController.ID)
                    {
                        primaryController = it;
                    }
                }
            }

            if (primaryController?.GetComponent<ElnControllerComponent>() is { } ctrlComp)
            {
                ctrlComp.VanillaDisplayBindingsBlob = blob;
            }
        }

        public static void Reset()
        {
            Bindings.Clear();
            EvalCaches.Clear();
            _accum = 0f;
            _hydratedFromControllers = false;
            OnVanillaDisplayBindSynced = null;
        }
    }
}
