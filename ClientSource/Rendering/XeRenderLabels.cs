#if CLIENT
using Barotrauma;

namespace XenoEnergistics.Rendering
{
    /// <summary>
    /// Cached localized strings for 60fps render loops (<see cref="XeDisplayWorldRenderer"/>,
    /// <see cref="XeHudOverlayRenderer"/>). Automatically refreshes only when <see cref="TextManager.Language"/>
    /// changes or <see cref="Invalidate"/> is called, eliminating per-frame TextManager dictionary lookups.
    /// </summary>
    internal static class XeRenderLabels
    {
        private static LanguageIdentifier _cachedLanguage;
        private static bool _valid;

        public static string Warn { get; private set; } = "Warn";
        public static string UsableOnly { get; private set; } = "Usable";
        public static string AllItems { get; private set; } = "All";
        public static string AutoReactor { get; private set; } = "Reactor";
        public static string FaultsTitle { get; private set; } = "Faults";
        public static string FaultsOk { get; private set; } = "OK";
        public static string FaultsMin { get; private set; } = "MIN";
        public static string PowerModeXe { get; private set; } = "XE";
        public static string PowerModeFull { get; private set; } = "FULL";
        public static string PowerModePeak { get; private set; } = "PEAK";
        public static string SheddingPipe { get; private set; } = " | SHED";
        public static string Shedding { get; private set; } = "SHED";
        public static string ProfileSilentPipe { get; private set; } = " | SIL";
        public static string ProfileCombatPipe { get; private set; } = " | CMB";
        public static string ProfileEcoPipe { get; private set; } = " | ECO";
        public static string EnergyLabel { get; private set; } = "Matrix";
        public static string Online { get; private set; } = "Online";
        public static string Offline { get; private set; } = "Offline";
        public static string EnergyEmpty { get; private set; } = "No Cells";
        public static string SlotsUpper { get; private set; } = "SLOTS";
        public static string CellsUpper { get; private set; } = "CELLS";
        public static string HudAutoTag { get; private set; } = "AUTO";
        public static string HudLockedTag { get; private set; } = "LOCK";
        public static string HudOutOfRange { get; private set; } = "Out of range";
        public static string HudStockEmpty { get; private set; } = "Add items in editor";
        public static string HudCraftIdle { get; private set; } = "No active craft jobs";
        public static string HudCardStock { get; private set; } = "Item Stock";
        public static string HudCardEnergy { get; private set; } = "XE Energy";
        public static string HudCardFaults { get; private set; } = "Submarine Faults";
        public static string HudCardCraft { get; private set; } = "Auto Craft";
        public static string HudCardNetwork { get; private set; } = "XE Network";
        public static string HudCardNote { get; private set; } = "Text Note";
        public static string SnapRect { get; private set; } = "Fill dashed corner to complete rectangle";
        public static string SnapStandalone { get; private set; } = "Standalone mode blocks merging";
        public static string SnapShiftFree { get; private set; } = "Shift held: snap disabled";
        public static string SnapHint { get; private set; } = "Snap near dashed slot to merge (Hold Shift for free)";
        public static string LinkerSelectPowerHub { get; private set; } = "Click Host Terminal to link cabinets or wireless devices";
        public static string VanillaDisplayPaste { get; private set; } = "LMB: Paste Binding / RMB: Copy";
        public static string VanillaDisplayBind { get; private set; } = "LMB: Wireless XE Config / RMB: Copy";
        public static string DisplayHintPaste { get; private set; } = "LMB: Paste Screen Layout / RMB: Copy";
        public static string DisplayHintCopy { get; private set; } = "RMB: Copy Screen Layout (E: Open Editor)";
        public static string LinkerAlreadyCoupled { get; private set; } = "Coupled (Click to decouple)";
        public static string LinkerCanCouple { get; private set; } = "Click to couple power";
        public static string LinkerAlreadyLinked { get; private set; } = "Linked (Click to unlink)";
        public static string LinkerCanLinkHost { get; private set; } = "Click to link directly to Host";
        public static string LinkerCanLink { get; private set; } = "Click to link";
        public static string LinkerNotContainer { get; private set; } = "Not a container";
        public static string TabPowerCore { get; private set; } = "Power";
        public static string WPowerHintEnroll { get; private set; } = "LMB: Wireless Power | Shift+LMB: Room";
        public static string WPowerHintNotConsumer { get; private set; } = "Not a Powered Device";
        public static string TierCritical { get; private set; } = "Critical";
        public static string TierStandard { get; private set; } = "Standard";
        public static string TierLow { get; private set; } = "Low";

        private static string _snapMergeTemplate = "Auto-Merge -> %1";
        private static string _snapGroupMismatchTemplate = "Group mismatch (%1 vs %2)";
        private static string _locateHoldPanTemplate = "Viewing: %1 (Release LMB to return)";
        private static string _wpowerEnrolledTemplate = "Enrolled [%1] (LMB: Unenroll | RMB: Tier)";
        private static readonly System.Collections.Generic.Dictionary<string, string> LinkFailCache = new(System.StringComparer.OrdinalIgnoreCase);

        public static string FormatSnapMerge(string sizeText) => _snapMergeTemplate.Replace("%1", sizeText);
        public static string FormatSnapGroupMismatch(int g1, int g2) => _snapGroupMismatchTemplate.Replace("%1", g1.ToString()).Replace("%2", g2.ToString());
        public static string FormatLocateHoldPan(string label) => _locateHoldPanTemplate.Replace("%1", label);
        public static string FormatWPowerEnrolled(string tierLbl) => _wpowerEnrolledTemplate.Replace("%1", tierLbl);

        public static string FormatTier(XenoEnergistics.Power.XePowerPriorityTier tier) => tier switch
        {
            XenoEnergistics.Power.XePowerPriorityTier.Critical => TierCritical,
            XenoEnergistics.Power.XePowerPriorityTier.Low => TierLow,
            _ => TierStandard
        };

        public static string FormatLinkFail(XenoEnergistics.Core.XeLinkFailReason reason)
        {
            EnsureFresh();
            string name = reason.ToString();
            if (LinkFailCache.TryGetValue(name, out string? cached))
            {
                return cached;
            }
            string key = $"xe.linkfail.{name.ToLowerInvariant()}";
            string val = TextManager.Get(key).Fallback(name).Value;
            LinkFailCache[name] = val;
            return val;
        }

        public static void EnsureFresh()
        {
            var lang = GameSettings.CurrentConfig.Language;
            if (_valid && _cachedLanguage == lang) { return; }
            _cachedLanguage = lang;
            _valid = true;

            Warn = TextManager.Get("xe.display.mode.warn").Fallback("Warn").Value;
            UsableOnly = TextManager.Get("xe.emitter.usableonly").Fallback("Usable").Value;
            AllItems = TextManager.Get("xe.display.allitems").Fallback("All").Value;
            AutoReactor = TextManager.Get("xe.display.machine.autoreactor").Fallback("Reactor").Value;
            FaultsTitle = TextManager.Get("xe.display.w.faults").Fallback("Faults").Value;
            FaultsOk = TextManager.Get("xe.display.faults.none").Fallback("OK").Value;
            FaultsMin = TextManager.Get("xe.display.faults.min").Fallback("MIN").Value;
            PowerModeXe = TextManager.Get("xe.powerhub.mode.xeonly").Fallback("XE").Value;
            PowerModeFull = TextManager.Get("xe.powerhub.mode.fullemergency").Fallback("FULL").Value;
            PowerModePeak = TextManager.Get("xe.display.energy.peak").Fallback("PEAK").Value;
            Shedding = TextManager.Get("xe.wpower.shedding").Fallback("SHED").Value;
            SheddingPipe = " | " + Shedding;
            ProfileSilentPipe = " | " + TextManager.Get("xe.wpower.profile.silent").Fallback("SIL").Value;
            ProfileCombatPipe = " | " + TextManager.Get("xe.wpower.profile.combat").Fallback("CMB").Value;
            ProfileEcoPipe = " | " + TextManager.Get("xe.wpower.profile.eco").Fallback("ECO").Value;
            EnergyLabel = TextManager.Get("xe.display.energy.label").Fallback("Matrix").Value;
            Online = TextManager.Get("xe.status.online").Fallback("Online").Value;
            Offline = TextManager.Get("xe.status.offline").Fallback("Offline").Value;
            EnergyEmpty = TextManager.Get("xe.header.energyempty").Fallback("No Cells").Value;
            SlotsUpper = TextManager.Get("xe.ui.slots").Fallback("SLOTS").Value;
            CellsUpper = TextManager.Get("xe.ui.cells").Fallback("CELLS").Value;
            HudAutoTag = TextManager.Get("xe.hud.autohide.tag").Fallback("AUTO").Value;
            HudLockedTag = TextManager.Get("xe.hud.locked.tag").Fallback("LOCK").Value;
            HudOutOfRange = TextManager.Get("xe.hud.outofrange").Fallback("Out of range").Value;
            HudStockEmpty = TextManager.Get("xe.hud.stock.empty").Fallback("Add items in editor").Value;
            HudCraftIdle = TextManager.Get("xe.hud.craft.idle").Fallback("No active craft jobs").Value;
            HudCardStock = TextManager.Get("xe.hud.card.stock").Fallback("Item Stock").Value;
            HudCardEnergy = TextManager.Get("xe.hud.card.energy").Fallback("XE Energy").Value;
            HudCardFaults = TextManager.Get("xe.hud.card.faults").Fallback("Submarine Faults").Value;
            HudCardCraft = TextManager.Get("xe.hud.card.craft").Fallback("Auto Craft").Value;
            HudCardNetwork = TextManager.Get("xe.hud.card.network").Fallback("XE Network").Value;
            HudCardNote = TextManager.Get("xe.hud.card.note").Fallback("Text Note").Value;
            SnapRect = TextManager.Get("xe.display.snap.rect").Fallback("Fill dashed corner to complete rectangle").Value;
            SnapStandalone = TextManager.Get("xe.display.snap.standalone").Fallback("Standalone mode blocks merging").Value;
            SnapShiftFree = TextManager.Get("xe.display.snap.shiftfree").Fallback("Shift held: snap disabled").Value;
            SnapHint = TextManager.Get("xe.display.snap.hint").Fallback("Snap near dashed slot to merge (Hold Shift for free)").Value;
            LinkerSelectPowerHub = TextManager.Get("xe.linker.selectpowerhub").Fallback("Click Host Terminal to link cabinets or wireless devices").Value;
            VanillaDisplayPaste = TextManager.Get("xe.vanilladisplay.hint.paste").Fallback("LMB: Paste Binding / RMB: Copy").Value;
            VanillaDisplayBind = TextManager.Get("xe.vanilladisplay.hint.bind").Fallback("LMB: Wireless XE Config / RMB: Copy").Value;
            DisplayHintPaste = TextManager.Get("xe.display.hint.paste").Fallback("LMB: Paste Screen Layout / RMB: Copy").Value;
            DisplayHintCopy = TextManager.Get("xe.display.hint.copy").Fallback("RMB: Copy Screen Layout (E: Open Editor)").Value;
            LinkerAlreadyCoupled = TextManager.Get("xe.ui.linker.alreadycoupled").Fallback("Coupled (Click to decouple)").Value;
            LinkerCanCouple = TextManager.Get("xe.ui.linker.cancouple").Fallback("Click to couple power").Value;
            LinkerAlreadyLinked = TextManager.Get("xe.ui.linker.alreadylinked").Fallback("Linked (Click to unlink)").Value;
            LinkerCanLinkHost = TextManager.Get("xe.ui.linker.canlinkhost").Fallback("Click to link directly to Host").Value;
            LinkerCanLink = TextManager.Get("xe.ui.linker.canlink").Fallback("Click to link").Value;
            LinkerNotContainer = TextManager.Get("xe.linkfail.noitemcontainer").Fallback("Not a container").Value;
            TabPowerCore = TextManager.Get("xe.tab.powercore").Fallback("Power").Value;
            WPowerHintEnroll = TextManager.Get("xe.wpower.hint.enroll").Fallback("LMB: Wireless Power | Shift+LMB: Room").Value;
            WPowerHintNotConsumer = TextManager.Get("xe.wpower.hint.notconsumer").Fallback("Not a Powered Device").Value;
            TierCritical = TextManager.Get("xe.wpower.tier.critical").Fallback("Critical").Value;
            TierStandard = TextManager.Get("xe.wpower.tier.standard").Fallback("Standard").Value;
            TierLow = TextManager.Get("xe.wpower.tier.low").Fallback("Low").Value;
            _snapMergeTemplate = TextManager.Get("xe.display.snap.merge").Fallback("Auto-Merge -> %1").Value;
            _snapGroupMismatchTemplate = TextManager.Get("xe.display.snap.groupmismatch").Fallback("Group mismatch (%1 vs %2)").Value;
            _locateHoldPanTemplate = TextManager.Get("xe.locate.holdpan").Fallback("Viewing: %1 (Release LMB to return)").Value;
            _wpowerEnrolledTemplate = TextManager.Get("xe.wpower.hint.enrolled").Fallback("Enrolled [%1] (LMB: Unenroll | RMB: Tier)").Value;
            LinkFailCache.Clear();
        }

        public static void Invalidate()
        {
            _valid = false;
            LinkFailCache.Clear();
        }
    }
}
#endif
