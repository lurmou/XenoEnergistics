using System;
using System.IO;
using System.IO.Compression;
using Barotrauma;
using XenoEnergistics.Automation;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using XenoEnergistics.Protocol;
using XenoEnergistics.Storage;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    public class V044AuditInvariantTests
    {
        [Fact]
        public void VaultPayloadSizeLimit_RejectsOversizedRecordBeforeInsertion()
        {
            string okPayload = "<V><Item identifier=\"divingmask\"/></V>";
            string oversizedPayload = new string('a', XeVaultSerializer.MaxDecompressedXmlBytes + 1);

            Assert.True(XeVaultSerializer.IsWithinPayloadSizeLimit(okPayload));
            Assert.False(XeVaultSerializer.IsWithinPayloadSizeLimit(oversizedPayload));

            var store = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 63, bytesPerType: 8);
            var key = new XeItemKey("divingmask".ToIdentifier(), 0);
            Assert.False(store.TryInsertVault(new XeVaultRecord(key, 100f, 0, oversizedPayload)));
            Assert.Equal(0, store.VaultItemCount);

            Assert.True(store.TryInsertVault(new XeVaultRecord(key, 100f, 0, okPayload)));
            Assert.Equal(1, store.VaultItemCount);
        }

        [Fact]
        public void VirtualCellStore_CorruptV3Payload_PreservesRawPayloadReadOnlyInsteadOfClearing()
        {
            byte[] raw;
            using (var rawMs = new MemoryStream())
            {
                using (var writer = new BinaryWriter(rawMs, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write((byte)3); // BinaryFormatV3
                    writer.Write(1);       // 1 L1 key
                    writer.Write("steel");
                    writer.Write((byte)0);
                    writer.Write(1);       // 1 bucket
                    writer.Write((short)1000);
                    writer.Write(7);
                    writer.Write(999_999); // invalid template count triggers corruption path
                }
                raw = rawMs.ToArray();
            }

            byte[] compressed;
            using (var compMs = new MemoryStream())
            {
                using (var deflate = new DeflateStream(compMs, CompressionLevel.Fastest, leaveOpen: true))
                {
                    deflate.Write(raw, 0, raw.Length);
                }
                compressed = compMs.ToArray();
            }

            string payload = "v3;" + Convert.ToBase64String(compressed);
            var store = new XeVirtualCellStore(maxBytes: 1024, maxTypes: 63, bytesPerType: 8);
            store.Deserialize(payload);

            Assert.True(store.IsCorruptReadOnly);
            Assert.False(string.IsNullOrEmpty(store.LastDeserializeError));
            Assert.Equal(7, store.StoredItemCount);
            Assert.Equal(payload, store.Serialize());
            Assert.False(store.CanInsert(new XeItemKey("iron".ToIdentifier(), 0), 1));
            Assert.False(store.CanInsertVault(new XeItemKey("divingmask".ToIdentifier(), 0), 0));
        }

        [Fact]
        public void ComputeEffectiveRefillRange_PreservesZeroMaxAndEmptyInvertedRange()
        {
            XeAutomationService.ComputeEffectiveRefillRange(
                recipeMinCond: 0f,
                recipeMaxCond: 0f,
                hasStrictEmptyRecipeCap: true,
                userThresholdPct: 99,
                out float zeroMin,
                out float zeroMax);
            Assert.Equal(0f, zeroMin);
            Assert.Equal(0f, zeroMax);

            XeAutomationService.ComputeEffectiveRefillRange(
                recipeMinCond: 0.50f,
                recipeMaxCond: 0.80f,
                hasStrictEmptyRecipeCap: true,
                userThresholdPct: 20,
                out float invMin,
                out float invMax);
            Assert.True(invMin > invMax);

            XeAutomationService.ComputeEffectiveRefillRange(
                recipeMinCond: 0f,
                recipeMaxCond: 0.90f,
                hasStrictEmptyRecipeCap: true,
                userThresholdPct: 99,
                out float shieldMin,
                out float shieldMax);
            Assert.Equal(0f, shieldMin);
            Assert.Equal(0.90f, shieldMax, 3);
        }

        [Fact]
        public void HudLayoutCore_ToastSizeScalesMonotonicallyAndMaxCardsIs24()
        {
            Assert.Equal(24, XeHudLayoutCore.MaxCards);
            XeHudLayoutCore.ComputeToastPreviewSize(0.75f, out float w720, out float h720);
            XeHudLayoutCore.ComputeToastPreviewSize(1.0f, out float w1080, out float h1080);
            XeHudLayoutCore.ComputeToastPreviewSize(2.0f, out float w4k, out float h4k);
            Assert.True(w720 <= w1080 && w1080 <= w4k);
            Assert.True(h720 <= h1080 && h1080 <= h4k);
        }

        [Fact]
        public void NetProtocol_IncludesDriveConfigSync()
        {
            Assert.True(Enum.IsDefined(typeof(XeNetHeader), XeNetHeader.DriveConfigSync));
            Assert.Equal(XeNetProtocol.SchemaVersion, XeNetProtocol.ComputeSchemaVersion());
        }
    }
}
