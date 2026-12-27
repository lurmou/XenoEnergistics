using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;
using XenoEnergistics.Network;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Shared controller-blob persistence primitive eliminating duplicated primary-controller
    /// selection, secondary blob clearing, and corrupt-blob read-only preservation across
    /// controller-backed registries (e.g., VanillaDisplayService, WirelessPowerGridService).
    /// </summary>
    public static class XeControllerBlobStore
    {
        public static bool TrySelectControllers(
            Submarine? sub,
            out XeControllerComponent? primary,
            out List<XeControllerComponent>? secondaries)
        {
            primary = null;
            secondaries = null;
            if (sub == null) { return false; }

            XeNodeRegistry.EnsureSeeded();
            var nodes = XeNodeRegistry.GetNodes();
            for (int i = 0; i < nodes.Count; i++)
            {
                var item = nodes[i];
                if (item == null || item.Removed || item.Submarine != sub) { continue; }
                var ctrl = item.GetComponent<XeControllerComponent>();
                if (ctrl == null) { continue; }
                if (primary == null || item.ID < primary.Item.ID)
                {
                    if (primary != null)
                    {
                        secondaries ??= new List<XeControllerComponent>();
                        secondaries.Add(primary);
                    }
                    primary = ctrl;
                }
                else
                {
                    secondaries ??= new List<XeControllerComponent>();
                    secondaries.Add(ctrl);
                }
            }
            return primary != null;
        }

        /// <summary>
        /// Writes <paramref name="newBlob"/> to the lowest-ID controller on <paramref name="sub"/> and clears
        /// any secondary controllers' blobs. Preserves an existing unreadable/corrupt raw blob when
        /// <paramref name="isEmptyPayload"/> is true so data isn't silently wiped during migration/load failures.
        /// </summary>
        public static bool TryPersistBlob(
            Submarine? sub,
            bool isEmptyPayload,
            string newBlob,
            Func<XeControllerComponent, string> getter,
            Action<XeControllerComponent, string> setter,
            Func<string, bool> canParseExisting,
            Action<XeControllerComponent>? onPrimaryWritten = null)
        {
            if (sub == null || getter == null || setter == null || canParseExisting == null) { return false; }
            if (!XeSessionLifecycle.CanMutatePersistentState) { return false; }
            if (!TrySelectControllers(sub, out var primary, out var secondaries) || primary == null)
            {
                return false;
            }

            string existing = getter(primary);
            if (isEmptyPayload &&
                !string.IsNullOrWhiteSpace(existing) &&
                !canParseExisting(existing))
            {
                return false;
            }

            setter(primary, newBlob ?? string.Empty);
            onPrimaryWritten?.Invoke(primary);

            if (secondaries != null)
            {
                for (int i = 0; i < secondaries.Count; i++)
                {
                    setter(secondaries[i], string.Empty);
                }
            }
            return true;
        }

        public static bool HasSubNameMismatch(string? savedSubName, Submarine? currentSub)
        {
            if (string.IsNullOrWhiteSpace(savedSubName) || string.IsNullOrWhiteSpace(currentSub?.Info?.Name))
            {
                return false;
            }
            return !string.Equals(savedSubName.Trim(), currentSub.Info.Name.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
