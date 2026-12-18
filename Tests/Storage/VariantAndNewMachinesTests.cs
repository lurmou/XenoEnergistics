using System.Collections.Generic;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Storage
{
    public sealed class VariantAndNewMachinesTests
    {
        [Fact]
        public void XeItemKey_VariantKey_DistinguishesLoadedVsEmptyAndNormalizesNull()
        {
            var emptyA = new XeItemKey("smg".ToIdentifier(), 0);
            var emptyB = new XeItemKey("smg".ToIdentifier(), 0, null);
            var emptyC = new XeItemKey("smg".ToIdentifier(), 0, "");
            var stdMag = new XeItemKey("smg".ToIdentifier(), 0, "load:smgmagazine");
            var apMag = new XeItemKey("smg".ToIdentifier(), 0, "load:smgmagazinedepletedfuel");

            Assert.Equal(emptyA, emptyB);
            Assert.Equal(emptyA, emptyC);
            Assert.Equal(emptyA.GetHashCode(), emptyB.GetHashCode());
            Assert.False(emptyA.HasVariant);

            Assert.True(stdMag.HasVariant);
            Assert.NotEqual(emptyA, stdMag);
            Assert.NotEqual(stdMag, apMag);

            var dict = new Dictionary<XeItemKey, int>
            {
                [emptyA] = 2,
                [stdMag] = 3,
                [apMag] = 1
            };
            Assert.Equal(3, dict.Count);
            Assert.Equal(2, dict[emptyC]);
            Assert.Equal(3, dict[new XeItemKey("smg".ToIdentifier(), 0, "load:smgmagazine")]);
        }

        [Fact]
        public void VariantHelper_InspectVaultXml_SplitsWeaponLoadoutsSuitsAndIdCards()
        {
            // 1. Empty shotgun -> no variant
            var emptyShotgun = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "shotgun"),
                    new XElement("RangedWeapon")));
            var emptyInfo = XeItemVariantHelper.InspectVaultXml(emptyShotgun, "shotgun".ToIdentifier());
            Assert.False(emptyInfo.HasVariant);
            Assert.False(emptyInfo.HasAmmoTelemetry);

            // 2. Shotgun loaded with 4 shells -> load:shotgunshell, 4/4+
            var loadedShotgun = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "shotgun"),
                    new XElement("RangedWeapon")),
                MakeSub("shotgunshell"),
                MakeSub("shotgunshell"),
                MakeSub("shotgunshell"),
                MakeSub("shotgunshell"));
            var loadedInfo = XeItemVariantHelper.InspectVaultXml(loadedShotgun, "shotgun".ToIdentifier());
            Assert.Equal("load:shotgunshell", loadedInfo.VariantKey);
            Assert.Equal("shotgunshell".ToIdentifier(), loadedInfo.VariantItemId);
            Assert.Equal(4, loadedInfo.AmmoCount);
            Assert.True(loadedInfo.AmmoCapacity >= 4);
            Assert.True(loadedInfo.AmmoFillPct > 0f);

            // 3. SMG with standard mag (12 rounds) vs depleted fuel mag (24 rounds)
            var smgStd = MakeMagazineWeaponXml("smg", "smgmagazine", "smground", 12);
            var smgAp = MakeMagazineWeaponXml("smg", "smgmagazinedepletedfuel", "smground", 24);
            var stdInfo = XeItemVariantHelper.InspectVaultXml(smgStd, "smg".ToIdentifier());
            var apInfo = XeItemVariantHelper.InspectVaultXml(smgAp, "smg".ToIdentifier());
            Assert.Equal("load:smgmagazine", stdInfo.VariantKey);
            Assert.Equal(12, stdInfo.AmmoCount);
            Assert.Equal("load:smgmagazinedepletedfuel", apInfo.VariantKey);
            Assert.Equal(24, apInfo.AmmoCount);
            Assert.NotEqual(stdInfo.VariantKey, apInfo.VariantKey);

            // 4. Diving suit with full O2 tank vs 0% empty O2 tank
            var suitFull = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "divingsuit"),
                    new XElement("Wearable")),
                MakeSub("oxygentank", condition: 85f));
            var suitEmpty = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "divingsuit"),
                    new XElement("Wearable")),
                MakeSub("oxygentank", condition: 0f));
            var suitFullInfo = XeItemVariantHelper.InspectVaultXml(suitFull, "divingsuit".ToIdentifier());
            var suitEmptyInfo = XeItemVariantHelper.InspectVaultXml(suitEmpty, "divingsuit".ToIdentifier());
            Assert.Equal("load:oxygentank", suitFullInfo.VariantKey);
            Assert.Equal("load:oxygentank:empty", suitEmptyInfo.VariantKey);
            Assert.True(suitFullInfo.AmmoFillPct > 0.80f);
            Assert.Equal(0f, suitEmptyInfo.AmmoFillPct);

            // 5. ID card owner separation
            var cardCap = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "idcard"),
                    new XElement("IdCard", new XAttribute("ownername", "Dawn Chapman"))));
            var cardEng = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "idcard"),
                    new XElement("IdCard", new XAttribute("ownername", "Scott Voss"))));
            Assert.Equal("id:Dawn Chapman", XeItemVariantHelper.InspectVaultXml(cardCap, "idcard".ToIdentifier()).VariantKey);
            Assert.Equal("id:Scott Voss", XeItemVariantHelper.InspectVaultXml(cardEng, "idcard".ToIdentifier()).VariantKey);
        }

        [Fact]
        public void VariantHelper_FormatCompactAmmoBadge_FormatsCountAndPctCleanly()
        {
            Assert.Equal("4/6", XeItemVariantHelper.FormatCompactAmmoBadge(4, 6, 4f / 6f));
            Assert.Equal("0/24", XeItemVariantHelper.FormatCompactAmmoBadge(0, 24, 0f));
            Assert.Equal("85%", XeItemVariantHelper.FormatCompactAmmoBadge(-1, 0, 0.85f));
            Assert.Equal("0%", XeItemVariantHelper.FormatCompactAmmoBadge(-1, 0, 0f));
            Assert.Equal(string.Empty, XeItemVariantHelper.FormatCompactAmmoBadge(-1, 0, -1f));
        }

        [Fact]
        public void ContainerAccounting_TracksSeparateWeaponVariantsAndRefreshesTelemetryOnRemove()
        {
            var acc = new ContainerAccounting();
            var emptyKey = new XeItemKey("shotgun".ToIdentifier(), 0);
            var loadedKey = new XeItemKey("shotgun".ToIdentifier(), 0, "load:shotgunshell");

            // Container 1: 1 empty shotgun + 1 full shotgun (6/6)
            acc.UpdateContainer(new ContainerSnapshot(10, 1, 2, 10, new[]
            {
                new ItemSnapshot(emptyKey, 100f, 1, 1),
                new ItemSnapshot(loadedKey, 100f, 1, 1, "shotgunshell".ToIdentifier(), ammoCount: 6, ammoCapacity: 6, ammoFillPct: 1f)
            }));

            // Container 2: 1 half-loaded shotgun (3/6)
            acc.UpdateContainer(new ContainerSnapshot(11, 1, 1, 10, new[]
            {
                new ItemSnapshot(loadedKey, 100f, 1, 1, "shotgunshell".ToIdentifier(), ammoCount: 3, ammoCapacity: 6, ammoFillPct: 0.5f)
            }));

            var entries = acc.GetAggregatedEntries(1);
            Assert.Equal(2, entries.Count);

            var emptyEntry = Assert.Single(entries, e => e.Key == emptyKey);
            Assert.Equal(1, emptyEntry.TotalCount);
            Assert.False(emptyEntry.HasAmmoTelemetry);

            var loadedEntry = Assert.Single(entries, e => e.Key == loadedKey);
            Assert.Equal(2, loadedEntry.TotalCount);
            Assert.Equal(6, loadedEntry.AmmoCount);
            Assert.Equal(6, loadedEntry.AmmoCapacity);

            // Unmount Container 1 (6/6) -> Container 2 (3/6) remains and telemetry refreshes to 3/6!
            acc.UnmountContainer(10);
            var afterEntries = acc.GetAggregatedEntries(1);
            var remainingLoaded = Assert.Single(afterEntries);
            Assert.Equal(loadedKey, remainingLoaded.Key);
            Assert.Equal(1, remainingLoaded.TotalCount);
            Assert.Equal(3, remainingLoaded.AmmoCount);
            Assert.Equal(0.5f, remainingLoaded.AmmoFillPct, 2);
        }

        [Theory]
        [InlineData(0f, 1f)]
        [InlineData(600f, 1f)]
        [InlineData(1400f, 2f)]
        [InlineData(3500f, 5f)]
        [InlineData(7200f, 10f)]
        [InlineData(14000f, 20f)]
        [InlineData(85000f, 100f)]
        [InlineData(120000f, 150f)]
        [InlineData(450000f, 750f)]
        [InlineData(1200000f, 1500f)]
        public void PowerTrendHistory_ComputeNicePowerCeilingKw_ScalesCleanlyForAllSubmarineSizes(float peakWatts, float expectedCeilingKw)
        {
            float actual = XePowerTrendHistory.ComputeNicePowerCeilingKw(peakWatts);
            Assert.Equal(expectedCeilingKw, actual);
            Assert.True(actual * 1000f >= peakWatts);
        }

        [Fact]
        public void AutomationStateHash_DetectsJobGroupPrereqAndEtaChanges()
        {
            var baseSync = new XeNetAutomationStateSync
            {
                GridId = 1,
                Jobs = new[]
                {
                    new XeNetJobSummary
                    {
                        JobId = 10,
                        OrderGroupId = 1,
                        IsPrerequisite = false,
                        EstimatedRemainingSeconds = 12f,
                        TargetIdentifier = "wificomponent".ToIdentifier(),
                        State = XeJobState.Running,
                        TotalCycles = 1,
                        StatusKey = "xe.job.running"
                    }
                }
            };

            var subSync = baseSync;
            subSync.Jobs = new[]
            {
                new XeNetJobSummary
                {
                    JobId = 10,
                    OrderGroupId = 1,
                    IsPrerequisite = true,
                    EstimatedRemainingSeconds = 6f,
                    TargetIdentifier = "wificomponent".ToIdentifier(),
                    State = XeJobState.Running,
                    TotalCycles = 1,
                    StatusKey = "xe.job.running"
                }
            };

            Assert.NotEqual(
                XeAutomationService.ComputeAutomationStateHash(baseSync),
                XeAutomationService.ComputeAutomationStateHash(subSync));
        }

        [Fact]
        public void PayloadSummary_MixedRevolverAndOverflow_ParsesExactCountsAndConditions()
        {
            var revXml = new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", "revolver"),
                    new XElement("RangedWeapon")),
                MakeSub("revolverround", 100f),
                MakeSub("revolverround", 100f),
                MakeSub("revolverround", 100f),
                MakeSub("revolverrounddepleted", 50f),
                MakeSub("revolverrounddepleted", 70f));

            var info = XeItemVariantHelper.InspectVaultXml(revXml, "revolver".ToIdentifier());
            Assert.Equal("load:revolverround+revolverrounddepleted", info.VariantKey);
            Assert.Equal(5, info.AmmoCount);
            Assert.False(string.IsNullOrEmpty(info.PayloadSummary));

            var parsed = new List<XePayloadSummaryEntry>();
            XeItemVariantHelper.ParsePayloadSummary(info.PayloadSummary, parsed, out int overflow);
            Assert.Equal(0, overflow);
            Assert.Equal(2, parsed.Count);
            Assert.Equal("revolverround".ToIdentifier(), parsed[0].ItemId);
            Assert.Equal(3, parsed[0].Count);
            Assert.Equal(100, parsed[0].AvgConditionPct);
            Assert.Equal("revolverrounddepleted".ToIdentifier(), parsed[1].ItemId);
            Assert.Equal(2, parsed[1].Count);
            Assert.Equal(60, parsed[1].AvgConditionPct);

            // >12 distinct types in a crate should emit "+2" overflow marker
            var crateXml = new XElement("V", new XElement("Item", new XAttribute("identifier", "metalcrate")));
            for (int i = 1; i <= 14; i++)
            {
                crateXml.Add(MakeSub($"item_type_{i:00}", 80f));
            }
            var crateInfo = XeItemVariantHelper.InspectVaultXml(crateXml, "metalcrate".ToIdentifier());
            Assert.Equal("pack:mixed", crateInfo.VariantKey);
            XeItemVariantHelper.ParsePayloadSummary(crateInfo.PayloadSummary, parsed, out overflow);
            Assert.Equal(12, parsed.Count);
            Assert.Equal(2, overflow);
        }

        [Fact]
        public void ContainerAccounting_PropagatesPayloadSummaryThroughAggregationAndUnmount()
        {
            var acc = new ContainerAccounting();
            var revKey = new XeItemKey("revolver".ToIdentifier(), 0, "load:revolverround");
            acc.UpdateContainer(new ContainerSnapshot(10, 1, 1, 10, new[]
            {
                new ItemSnapshot(revKey, 100f, 1, 1, "revolverround".ToIdentifier(), 6, 6, 1.0f, "revolverround:6:100")
            }));
            acc.UpdateContainer(new ContainerSnapshot(11, 1, 1, 10, new[]
            {
                new ItemSnapshot(revKey, 100f, 1, 1, "revolverround".ToIdentifier(), 2, 6, 0.33f, "revolverround:2:100")
            }));

            var entry = Assert.Single(acc.GetAggregatedEntries(1));
            Assert.Equal("revolverround:6:100", entry.PayloadSummary);

            acc.UnmountContainer(10);
            var remaining = Assert.Single(acc.GetAggregatedEntries(1));
            Assert.Equal("revolverround:2:100", remaining.PayloadSummary);
        }

        [Fact]
        public void HiddenSyntheticContainerXml_MatchesFuelRodsMagazinesAmmoBoxes_AndExcludesCircuitBoxesAndCrates()
        {
            // Vanilla fuel rod (spawns hidden nucleargunbolt) -> TRUE
            var fuelRodXml = XElement.Parse(
                "<Item identifier=\"fuelrod\"><ItemContainer hideitems=\"true\" capacity=\"1\" drawinventory=\"false\" canbeselected=\"false\" SpawnWithId=\"nucleargunbolt\" removecontaineditemsondeconstruct=\"true\" showcontainedstateindicator=\"false\" /></Item>");
            Assert.True(XeItemVariantHelper.IsHiddenSyntheticContainerXml(fuelRodXml));

            // Vanilla SMG magazine (condition-based ammo + hidden smground) -> TRUE
            var smgMagXml = XElement.Parse(
                "<Item identifier=\"smgmagazine\"><ItemContainer hideitems=\"true\" capacity=\"1\" drawinventory=\"false\" canbeselected=\"false\" ShowConditionInContainedStateIndicator=\"true\" SpawnWithId=\"smground\" removecontaineditemsondeconstruct=\"true\" /></Item>");
            Assert.True(XeItemVariantHelper.IsHiddenSyntheticContainerXml(smgMagXml));

            // Vanilla coilgun ammo box -> TRUE
            var coilBoxXml = XElement.Parse(
                "<Item identifier=\"coilgunammobox\"><ItemContainer hideitems=\"true\" capacity=\"2\" drawinventory=\"false\" canbeselected=\"false\" ShowConditionInContainedStateIndicator=\"true\" removecontaineditemsondeconstruct=\"true\" /></Item>");
            Assert.True(XeItemVariantHelper.IsHiddenSyntheticContainerXml(coilBoxXml));

            // Vanilla circuit box (drawinventory=false, holds player components & wires, NO removeOnDecon/showCond) -> FALSE
            var circuitBoxXml = XElement.Parse(
                "<Item identifier=\"circuitbox\"><ItemContainer capacity=\"64\" maxstacksize=\"1\" canbeselected=\"false\" drawinventory=\"false\" /><ItemContainer capacity=\"10\" maxstacksize=\"32\" canbeselected=\"false\" drawinventory=\"false\" /></Item>");
            Assert.False(XeItemVariantHelper.IsHiddenSyntheticContainerXml(circuitBoxXml));

            // Vanilla metal crate & revolver -> FALSE
            var crateXml = XElement.Parse("<Item identifier=\"metalcrate\"><ItemContainer capacity=\"12\" /></Item>");
            var revolverXml = XElement.Parse("<Item identifier=\"revolver\"><ItemContainer capacity=\"6\" maxstacksize=\"1\" hideitems=\"false\" /></Item>");
            Assert.False(XeItemVariantHelper.IsHiddenSyntheticContainerXml(crateXml));
            Assert.False(XeItemVariantHelper.IsHiddenSyntheticContainerXml(revolverXml));
        }

        private static XElement MakeSub(string identifier, float? condition = null)
        {
            var el = new XElement("Item", new XAttribute("identifier", identifier));
            if (condition.HasValue)
            {
                el.Add(new XAttribute("condition", condition.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            return new XElement("Sub", new XAttribute("slot", "0"), new XElement("V", el));
        }

        private static XElement MakeMagazineWeaponXml(string weaponId, string magId, string bulletId, int bulletCount)
        {
            var magV = new XElement("V", new XElement("Item", new XAttribute("identifier", magId)));
            for (int i = 0; i < bulletCount; i++)
            {
                magV.Add(MakeSub(bulletId));
            }
            return new XElement("V",
                new XElement("Item",
                    new XAttribute("identifier", weaponId),
                    new XElement("RangedWeapon")),
                new XElement("Sub", new XAttribute("slot", "0"), magV));
        }
    }
}
