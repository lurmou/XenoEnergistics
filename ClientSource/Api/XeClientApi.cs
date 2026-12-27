#if CLIENT
using Barotrauma;
using XenoEnergistics.UI;

namespace XenoEnergistics.Api
{
    public static partial class XeApi
    {
        /// <summary>
        /// Entity ID of the XE terminal currently open on the local client, or 0 if none.
        /// Works identically in singleplayer, listen host, and pure MP clients.
        /// </summary>
        public static ushort ActiveTerminalId => TerminalViewModel.CurrentActiveTerminalId;

        /// <summary>
        /// Zero-allocation lookup of synced stock counts in the currently active local terminal UI.
        /// Safe to call from tooltips and hover callbacks on pure MP clients.
        /// </summary>
        public static bool TryGetActiveTerminalItemCount(
            Identifier itemIdentifier,
            out int totalCount,
            out int usableCount)
        {
            totalCount = 0;
            usableCount = 0;
            if (itemIdentifier.IsEmpty)
            {
                return false;
            }
            ushort terminalId = TerminalViewModel.CurrentActiveTerminalId;
            if (terminalId == 0 || !TerminalViewModel.TryGetSession(terminalId, out var vm))
            {
                return false;
            }
            return vm.TryGetCountsForIdentifier(itemIdentifier, out totalCount, out usableCount);
        }

        /// <summary>
        /// Switches the currently open terminal to the Storage tab and populates its search box.
        /// Returns false if no local XE terminal window is currently open.
        /// </summary>
        public static bool SearchInActiveTerminal(string query)
        {
            ushort terminalId = TerminalViewModel.CurrentActiveTerminalId;
            if (terminalId == 0 || !XeTerminalUiBuilder.TryGetOpenBuilder(terminalId, out var builder))
            {
                return false;
            }
            return builder.ApplyExternalSearch(query ?? string.Empty);
        }

        /// <summary>
        /// Switches the currently open terminal to the Crafting tab and selects the best matching recipe
        /// for <paramref name="targetIdentifier"/>. Returns false if no crafting-capable terminal is open.
        /// </summary>
        public static bool OpenCraftingForItem(Identifier targetIdentifier)
        {
            if (targetIdentifier.IsEmpty)
            {
                return false;
            }
            ushort terminalId = TerminalViewModel.CurrentActiveTerminalId;
            if (terminalId == 0 || !XeTerminalUiBuilder.TryGetOpenBuilder(terminalId, out var builder))
            {
                return false;
            }
            return builder.TryOpenCraftingForItem(targetIdentifier);
        }
    }
}
#endif
