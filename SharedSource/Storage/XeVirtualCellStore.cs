using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Storage
{
    public readonly struct XeVaultRecord
    {
        public XeItemKey Key { get; }
        public float ConditionPercentage { get; }
        public int SubItemCount { get; }
        public string PayloadBase64 { get; }
        public Identifier VariantItemId { get; }
        public int AmmoCount { get; }
        public int AmmoCapacity { get; }
        public float AmmoFillPct { get; }
        public string PayloadSummary { get; }
        public bool IsIgnoredByAi { get; }

        public XeVaultRecord(
            XeItemKey key,
            float conditionPercentage,
            int subItemCount,
            string payloadBase64,
            Identifier variantItemId = default,
            int ammoCount = -1,
            int ammoCapacity = 0,
            float ammoFillPct = -1f,
            string? payloadSummary = null,
            bool isIgnoredByAi = false)
        {
            Key = key;
            ConditionPercentage = Math.Clamp(conditionPercentage, 0f, 100f);
            SubItemCount = Math.Max(0, subItemCount);
            PayloadBase64 = payloadBase64 ?? string.Empty;
            VariantItemId = variantItemId;
            AmmoCount = ammoCount;
            AmmoCapacity = ammoCapacity;
            AmmoFillPct = ammoFillPct;
            PayloadSummary = payloadSummary ?? string.Empty;
            IsIgnoredByAi = isIgnoredByAi;
        }
    }

    /// <summary>
    /// Hybrid AE2-style digital storage cell engine:
    /// - L1: ultra-compact quantized count buckets for stackable/stateless items
    /// - L2: v3 template-pooled, count-folded Vault for lossless capture of stateful items
    ///       with whole-cell Deflate compression, inline display metadata (0 XML parses on load),
    ///       and cached sub-item counts.
    /// Unified capacity rule across all cells: 1 real item (root or sub-item) = 1 unit capacity.
    /// </summary>
    public sealed class XeVirtualCellStore
    {
        private const string PayloadV1Prefix = "v1;";
        private const string PayloadV2Prefix = "v2;";
        private const string PayloadV3Prefix = "v3;";
        private const byte BinaryFormatV3 = 3;

        private readonly struct VaultDedupeKey : IEquatable<VaultDedupeKey>
        {
            public readonly int Cond10;
            public readonly int SubItemCount;
            public readonly bool IsIgnoredByAi;
            public readonly string Payload;

            public VaultDedupeKey(int cond10, int subItemCount, bool isIgnoredByAi, string payload)
            {
                Cond10 = cond10;
                SubItemCount = subItemCount;
                IsIgnoredByAi = isIgnoredByAi;
                Payload = payload;
            }

            public bool Equals(VaultDedupeKey other) =>
                Cond10 == other.Cond10 &&
                SubItemCount == other.SubItemCount &&
                IsIgnoredByAi == other.IsIgnoredByAi &&
                string.Equals(Payload, other.Payload, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is VaultDedupeKey other && Equals(other);

            public override int GetHashCode()
            {
                return HashCode.Combine(Cond10, SubItemCount, IsIgnoredByAi, StringComparer.Ordinal.GetHashCode(Payload));
            }
        }

        private sealed class VaultBucket
        {
            public XeVaultRecord Template;
            public int Cond10;
            public int Count;
            public bool SubCountsComputed;
            public Dictionary<Identifier, int>? SubItemCounts;
        }

        private sealed class VaultKeyGroup
        {
            public readonly List<VaultBucket> Buckets = new();
            public readonly Dictionary<VaultDedupeKey, VaultBucket> ByDedupe = new();
            public int TotalCount;
            public int UsableCount;
            public int LowCount;
            public int CriticalCount;

            public void AdjustBandCount(int cond10, int delta)
            {
                if (cond10 >= 200) { UsableCount = Math.Max(0, UsableCount + delta); }
                else if (cond10 >= 100) { LowCount = Math.Max(0, LowCount + delta); }
                else { CriticalCount = Math.Max(0, CriticalCount + delta); }
            }
        }

        private static readonly Comparer<VaultBucket> VaultBucketPriorityComparer =
            Comparer<VaultBucket>.Create(static (a, b) => CompareVaultBucketPreference(a, b));

        private readonly Dictionary<XeItemKey, SortedDictionary<int, int>> _entries = new();
        private readonly Dictionary<XeItemKey, VaultKeyGroup> _vaultEntries = new();
        private int _l1ItemCount;

        public int MaxBytes { get; private set; } = 1024;
        public int MaxTypes { get; private set; } = 63;
        public int BytesPerType { get; private set; } = 8;
        public bool IsArmoryCell { get; private set; }

        public int VaultItemCount { get; private set; }
        public int VaultBytes { get; private set; }
        public bool IsCorruptReadOnly { get; private set; }
        public string? LastDeserializeError { get; private set; }
        private string? _preservedRawPayload;

        public int UsedTypes => _entries.Count + _vaultEntries.Count;

        public int StoredItemCount => _l1ItemCount + VaultItemCount;

        public int UsedBytes => ((_entries.Count + _vaultEntries.Count) * BytesPerType) + _l1ItemCount + VaultBytes;

        public int RemainingBytes => Math.Max(0, MaxBytes - UsedBytes);
        public bool IsEmpty => StoredItemCount == 0;

        public XeVirtualCellStore(int maxBytes = 1024, int maxTypes = 63, int bytesPerType = 8, bool isArmoryCell = false)
        {
            Configure(maxBytes, maxTypes, bytesPerType, isArmoryCell);
        }

        public void Configure(int maxBytes, int maxTypes, int bytesPerType, bool isArmoryCell = false)
        {
            MaxBytes = Math.Max(1, maxBytes);
            MaxTypes = Math.Max(1, maxTypes);
            BytesPerType = Math.Max(0, bytesPerType);
            IsArmoryCell = isArmoryCell;
            RecomputeVaultBytes();
        }

        public static int ComputeVaultRecordBytes(int subItemCount, bool isArmoryCell)
        {
            return 1 + Math.Max(0, subItemCount);
        }

        public bool HasKey(XeItemKey key) =>
            _entries.ContainsKey(key) || (_vaultEntries.TryGetValue(key, out var group) && group.TotalCount > 0);

        public int TryPurgeKey(XeItemKey key)
        {
            int removed = 0;
            if (_entries.TryGetValue(key, out var buckets))
            {
                foreach (int count in buckets.Values)
                {
                    if (count > 0) { removed += count; }
                }
                _entries.Remove(key);
                _l1ItemCount = Math.Max(0, _l1ItemCount - removed);
            }

            if (_vaultEntries.TryGetValue(key, out var group))
            {
                int vaultRemoved = group.TotalCount;
                int vaultBytesRemoved = 0;
                for (int i = 0; i < group.Buckets.Count; i++)
                {
                    var b = group.Buckets[i];
                    vaultBytesRemoved += ComputeVaultRecordBytes(b.Template.SubItemCount, IsArmoryCell) * b.Count;
                    ReleaseTemplateRef(b.Template.PayloadBase64);
                }
                _vaultEntries.Remove(key);
                removed += vaultRemoved;
                VaultItemCount = Math.Max(0, VaultItemCount - vaultRemoved);
                VaultBytes = Math.Max(0, VaultBytes - vaultBytesRemoved);
            }

            return removed;
        }

        public int PurgeMissingPrefabs(Func<Identifier, bool> prefabExists)
        {
            if (prefabExists == null) { return 0; }
            var toPurge = new List<XeItemKey>();
            foreach (var key in _entries.Keys)
            {
                if (!prefabExists(key.Identifier))
                {
                    toPurge.Add(key);
                }
            }
            foreach (var kvp in _vaultEntries)
            {
                if (kvp.Value.TotalCount > 0 && !prefabExists(kvp.Key.Identifier))
                {
                    toPurge.Add(kvp.Key);
                }
            }

            int total = 0;
            for (int i = 0; i < toPurge.Count; i++)
            {
                total += TryPurgeKey(toPurge[i]);
            }
            return total;
        }

        public void CollectAllKeys(List<XeItemKey> outKeys)
        {
            outKeys.Clear();
            var seen = new HashSet<XeItemKey>();
            foreach (var key in _entries.Keys)
            {
                if (seen.Add(key))
                {
                    outKeys.Add(key);
                }
            }
            foreach (var kvp in _vaultEntries)
            {
                if (kvp.Value.TotalCount > 0 && seen.Add(kvp.Key))
                {
                    outKeys.Add(kvp.Key);
                }
            }
        }

        public void CollectMatchingKeys(
            IReadOnlyList<Identifier> acceptedIdentifiers,
            int? exactQuality,
            List<XeItemKey> outKeys)
        {
            outKeys.Clear();
            if (acceptedIdentifiers == null || acceptedIdentifiers.Count == 0 || (_entries.Count == 0 && _vaultEntries.Count == 0))
            {
                return;
            }

            var seen = new HashSet<XeItemKey>();
            CollectMatchingFromKeys(_entries.Keys, acceptedIdentifiers, exactQuality, seen, outKeys);
            CollectMatchingFromKeys(_vaultEntries.Keys, acceptedIdentifiers, exactQuality, seen, outKeys);
        }

        private static void CollectMatchingFromKeys(
            IEnumerable<XeItemKey> keys,
            IReadOnlyList<Identifier> acceptedIdentifiers,
            int? exactQuality,
            HashSet<XeItemKey> seen,
            List<XeItemKey> outKeys)
        {
            foreach (var key in keys)
            {
                if (exactQuality.HasValue && key.Quality != exactQuality.Value)
                {
                    continue;
                }

                for (int i = 0; i < acceptedIdentifiers.Count; i++)
                {
                    if (key.Identifier == acceptedIdentifiers[i])
                    {
                        if (seen.Add(key))
                        {
                            outKeys.Add(key);
                        }
                        break;
                    }
                }
            }
        }

        public bool TryExtractBucket(XeItemKey key, float conditionPercentage)
        {
            if (!_entries.TryGetValue(key, out var buckets))
            {
                return false;
            }

            int cond10 = QuantizeCondition(conditionPercentage);
            if (!buckets.TryGetValue(cond10, out int avail) || avail <= 0)
            {
                return false;
            }

            if (avail == 1)
            {
                buckets.Remove(cond10);
            }
            else
            {
                buckets[cond10] = avail - 1;
            }

            if (buckets.Count == 0)
            {
                _entries.Remove(key);
            }

            _l1ItemCount = Math.Max(0, _l1ItemCount - 1);
            return true;
        }

        public static int QuantizeCondition(float conditionPercentage)
        {
            return Math.Clamp((int)MathF.Round(conditionPercentage * 10f), 0, 1000);
        }

        public int GetMaxInsertableCount(XeItemKey key)
        {
            if (IsCorruptReadOnly || IsArmoryCell || key.Identifier.IsEmpty)
            {
                return 0;
            }

            bool isNewType = !_entries.ContainsKey(key);
            if (isNewType && UsedTypes >= MaxTypes)
            {
                return 0;
            }

            int overhead = isNewType ? BytesPerType : 0;
            return Math.Max(0, MaxBytes - UsedBytes - overhead);
        }

        public bool CanInsert(XeItemKey key, int count = 1)
        {
            if (IsCorruptReadOnly || IsArmoryCell || count <= 0 || key.Identifier.IsEmpty)
            {
                return false;
            }

            bool isNewType = !_entries.ContainsKey(key);
            if (isNewType && UsedTypes >= MaxTypes)
            {
                return false;
            }

            int neededBytes = (isNewType ? BytesPerType : 0) + count;
            return UsedBytes + neededBytes <= MaxBytes;
        }

        public bool TryInsert(XeItemKey key, float conditionPercentage, int count = 1)
        {
            if (!CanInsert(key, count))
            {
                return false;
            }

            int cond10 = QuantizeCondition(conditionPercentage);
            if (!_entries.TryGetValue(key, out var buckets))
            {
                buckets = new SortedDictionary<int, int>();
                _entries[key] = buckets;
            }

            buckets.TryGetValue(cond10, out int existing);
            buckets[cond10] = existing + count;
            _l1ItemCount += count;
            return true;
        }

        public bool CanInsertVault(XeItemKey key, int subItemCount)
        {
            if (IsCorruptReadOnly || key.Identifier.IsEmpty || subItemCount < 0)
            {
                return false;
            }

            bool isNewType = !_vaultEntries.TryGetValue(key, out var existing) || existing.TotalCount == 0;
            if (isNewType && UsedTypes >= MaxTypes)
            {
                return false;
            }

            int neededBytes = (isNewType ? BytesPerType : 0) + ComputeVaultRecordBytes(subItemCount, IsArmoryCell);
            return UsedBytes + neededBytes <= MaxBytes;
        }

        private const long MaxEstimatedV3PayloadBytes = 56L * 1024 * 1024;
        private readonly Dictionary<string, int> _vaultTemplateRefCounts = new(StringComparer.Ordinal);
        private long _estimatedVaultPayloadBytes;

        private static long EstimateTemplateUtf8Bytes(string? payloadBase64) =>
            string.IsNullOrEmpty(payloadBase64) ? 0L : Encoding.UTF8.GetByteCount(payloadBase64) + 128L;

        private void ReleaseTemplateRef(string? tpl)
        {
            if (string.IsNullOrEmpty(tpl)) { return; }
            if (_vaultTemplateRefCounts.TryGetValue(tpl, out int tplRefs))
            {
                if (tplRefs <= 1)
                {
                    _vaultTemplateRefCounts.Remove(tpl);
                    _estimatedVaultPayloadBytes = Math.Max(0L, _estimatedVaultPayloadBytes - EstimateTemplateUtf8Bytes(tpl));
                }
                else
                {
                    _vaultTemplateRefCounts[tpl] = tplRefs - 1;
                }
            }
        }

        public bool CanFitEstimatedV3Payload(string? payloadBase64)
        {
            if (string.IsNullOrEmpty(payloadBase64)) { return true; }
            if (_vaultTemplateRefCounts.ContainsKey(payloadBase64)) { return true; }
            return _estimatedVaultPayloadBytes + EstimateTemplateUtf8Bytes(payloadBase64) <= MaxEstimatedV3PayloadBytes;
        }

        public bool TryInsertVault(XeVaultRecord record)
        {
            if (string.IsNullOrEmpty(record.PayloadBase64) ||
                !XeVaultSerializer.IsWithinPayloadSizeLimit(record.PayloadBase64) ||
                !CanFitEstimatedV3Payload(record.PayloadBase64) ||
                !CanInsertVault(record.Key, record.SubItemCount))
            {
                return false;
            }

            AddVaultBucketRaw(record, count: 1, subCountsComputed: false, precomputedSubCounts: null);
            return true;
        }

        private void AddVaultBucketRaw(
            XeVaultRecord record,
            int count,
            bool subCountsComputed,
            Dictionary<Identifier, int>? precomputedSubCounts)
        {
            if (count <= 0 || string.IsNullOrEmpty(record.PayloadBase64))
            {
                return;
            }

            int cond10 = QuantizeCondition(record.ConditionPercentage);
            var dedupeKey = new VaultDedupeKey(cond10, record.SubItemCount, record.IsIgnoredByAi, record.PayloadBase64);

            if (!_vaultEntries.TryGetValue(record.Key, out var group))
            {
                group = new VaultKeyGroup();
                _vaultEntries[record.Key] = group;
            }

            if (group.ByDedupe.TryGetValue(dedupeKey, out var existing))
            {
                existing.Count += count;
                if (subCountsComputed && !existing.SubCountsComputed)
                {
                    existing.SubCountsComputed = true;
                    existing.SubItemCounts = precomputedSubCounts;
                }
            }
            else
            {
                var bucket = new VaultBucket
                {
                    Template = record,
                    Cond10 = cond10,
                    Count = count,
                    SubCountsComputed = subCountsComputed,
                    SubItemCounts = precomputedSubCounts
                };

                int idx = group.Buckets.BinarySearch(bucket, VaultBucketPriorityComparer);
                if (idx < 0)
                {
                    idx = ~idx;
                }
                group.Buckets.Insert(idx, bucket);
                group.ByDedupe[dedupeKey] = bucket;

                string tpl = record.PayloadBase64;
                if (_vaultTemplateRefCounts.TryGetValue(tpl, out int tplRefs))
                {
                    _vaultTemplateRefCounts[tpl] = tplRefs + 1;
                }
                else
                {
                    _vaultTemplateRefCounts[tpl] = 1;
                    _estimatedVaultPayloadBytes += EstimateTemplateUtf8Bytes(tpl);
                }
            }

            group.TotalCount += count;
            group.AdjustBandCount(cond10, count);
            VaultItemCount += count;
            VaultBytes += ComputeVaultRecordBytes(record.SubItemCount, IsArmoryCell) * count;
        }

        private void DecrementVaultBucket(VaultKeyGroup group, int bucketIndex, int take, int unitBytes)
        {
            var bucket = group.Buckets[bucketIndex];
            bucket.Count -= take;
            group.TotalCount -= take;
            group.AdjustBandCount(bucket.Cond10, -take);
            if (bucket.Count <= 0)
            {
                string tpl = bucket.Template.PayloadBase64;
                var dedupeKey = new VaultDedupeKey(bucket.Cond10, bucket.Template.SubItemCount, bucket.Template.IsIgnoredByAi, tpl);
                group.ByDedupe.Remove(dedupeKey);
                group.Buckets.RemoveAt(bucketIndex);
                ReleaseTemplateRef(tpl);
            }
        }

        public List<(float ConditionPercentage, int SubItemCount)> PeekVaultExtractOrder(XeItemKey key, bool skipIgnoredByAi = false)
        {
            var result = new List<(float ConditionPercentage, int SubItemCount)>();
            if (!_vaultEntries.TryGetValue(key, out var group) || group.TotalCount == 0)
            {
                return result;
            }

            for (int i = 0; i < group.Buckets.Count; i++)
            {
                var bucket = group.Buckets[i];
                if (skipIgnoredByAi && bucket.Template.IsIgnoredByAi) { continue; }
                for (int c = 0; c < bucket.Count; c++)
                {
                    result.Add((bucket.Template.ConditionPercentage, bucket.Template.SubItemCount));
                }
            }
            return result;
        }

        public bool TryExtractVault(XeItemKey key, out XeVaultRecord record, bool skipIgnoredByAi = false) =>
            TryExtractVaultMatching(key, predicate: null, out record, skipIgnoredByAi);

        public bool TryExtractVaultMatching(
            XeItemKey key,
            Func<XeVaultRecord, bool>? predicate,
            out XeVaultRecord record,
            bool skipIgnoredByAi = false)
        {
            record = default;
            if (!_vaultEntries.TryGetValue(key, out var group) || group.TotalCount == 0)
            {
                return false;
            }

            int bestIdx = -1;
            for (int i = 0; i < group.Buckets.Count; i++)
            {
                var template = group.Buckets[i].Template;
                if (skipIgnoredByAi && template.IsIgnoredByAi) { continue; }
                if (predicate != null && !predicate(template)) { continue; }
                bestIdx = i;
                break;
            }
            if (bestIdx < 0)
            {
                return false;
            }

            var bucket = group.Buckets[bestIdx];
            record = bucket.Template;
            int unitBytes = ComputeVaultRecordBytes(record.SubItemCount, IsArmoryCell);
            DecrementVaultBucket(group, bestIdx, take: 1, unitBytes);

            if (group.TotalCount <= 0)
            {
                _vaultEntries.Remove(key);
            }

            VaultItemCount = Math.Max(0, VaultItemCount - 1);
            VaultBytes = Math.Max(0, VaultBytes - unitBytes);
            return true;
        }

        private static int CompareVaultBucketPreference(VaultBucket a, VaultBucket b)
        {
            bool aUsable = a.Template.ConditionPercentage >= ContainerAccounting.DegradedConditionThreshold;
            bool bUsable = b.Template.ConditionPercentage >= ContainerAccounting.DegradedConditionThreshold;
            int usableCmp = bUsable.CompareTo(aUsable);
            if (usableCmp != 0) { return usableCmp; }

            int condCmp = b.Template.ConditionPercentage.CompareTo(a.Template.ConditionPercentage);
            if (condCmp != 0) { return condCmp; }

            int subCmp = b.Template.SubItemCount.CompareTo(a.Template.SubItemCount);
            if (subCmp != 0) { return subCmp; }

            int ignCmp = a.Template.IsIgnoredByAi.CompareTo(b.Template.IsIgnoredByAi);
            if (ignCmp != 0) { return ignCmp; }

            return string.Compare(a.Template.PayloadBase64, b.Template.PayloadBase64, StringComparison.Ordinal);
        }

        public int PeekSafeEmptyVaultCount(XeItemKey key)
        {
            if (!_vaultEntries.TryGetValue(key, out var group) || group.TotalCount == 0)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < group.Buckets.Count; i++)
            {
                var bucket = group.Buckets[i];
                if (bucket.Template.SubItemCount == 0 && !bucket.Template.IsIgnoredByAi)
                {
                    total += bucket.Count;
                }
            }
            return total;
        }

        public bool TryExtractSafeEmptyVault(XeItemKey key, out XeVaultRecord record)
        {
            record = default;
            if (!_vaultEntries.TryGetValue(key, out var group) || group.TotalCount == 0)
            {
                return false;
            }

            int bestIdx = -1;
            for (int i = 0; i < group.Buckets.Count; i++)
            {
                var tmpl = group.Buckets[i].Template;
                if (tmpl.SubItemCount == 0 && !tmpl.IsIgnoredByAi)
                {
                    bestIdx = i;
                    break;
                }
            }
            if (bestIdx < 0)
            {
                return false;
            }

            var bucket = group.Buckets[bestIdx];
            record = bucket.Template;
            int unitBytes = ComputeVaultRecordBytes(record.SubItemCount, IsArmoryCell);
            DecrementVaultBucket(group, bestIdx, take: 1, unitBytes);

            if (group.TotalCount <= 0)
            {
                _vaultEntries.Remove(key);
            }

            VaultItemCount = Math.Max(0, VaultItemCount - 1);
            VaultBytes = Math.Max(0, VaultBytes - unitBytes);
            return true;
        }

        public int PeekL1AvailableCount(XeItemKey key)
        {
            if (!_entries.TryGetValue(key, out var buckets))
            {
                return 0;
            }

            int sum = 0;
            foreach (int c in buckets.Values)
            {
                sum += c;
            }
            return sum;
        }

        public int PeekAvailableCount(XeItemKey key)
        {
            int sum = PeekL1AvailableCount(key);
            if (_vaultEntries.TryGetValue(key, out var group))
            {
                sum += group.TotalCount;
            }
            return sum;
        }

        public List<(float ConditionPercentage, int Count)> PeekExtractOrder(XeItemKey key)
        {
            var result = new List<(float ConditionPercentage, int Count)>();
            if (!_entries.TryGetValue(key, out var buckets) || buckets.Count == 0)
            {
                return result;
            }

            var condKeys = new List<int>(buckets.Count);
            foreach (int k in buckets.Keys)
            {
                condKeys.Add(k);
            }

            for (int i = condKeys.Count - 1; i >= 0; i--)
            {
                int cond10 = condKeys[i];
                if (cond10 >= 200 && buckets[cond10] > 0)
                {
                    result.Add((cond10 / 10f, buckets[cond10]));
                }
            }
            for (int i = condKeys.Count - 1; i >= 0; i--)
            {
                int cond10 = condKeys[i];
                if (cond10 < 200 && buckets[cond10] > 0)
                {
                    result.Add((cond10 / 10f, buckets[cond10]));
                }
            }

            return result;
        }

        public int Extract(XeItemKey key, int requestedCount, List<(float ConditionPercentage, int Count)> outExtracted)
        {
            outExtracted.Clear();
            if (requestedCount <= 0 || !_entries.TryGetValue(key, out var buckets) || buckets.Count == 0)
            {
                return 0;
            }

            var condKeys = new List<int>(buckets.Count);
            foreach (int k in buckets.Keys)
            {
                condKeys.Add(k);
            }

            int remaining = requestedCount;
            int totalExtracted = 0;

            for (int i = condKeys.Count - 1; i >= 0 && remaining > 0; i--)
            {
                int cond10 = condKeys[i];
                if (cond10 < 200) { continue; }
                totalExtracted += TakeFromBucket(buckets, cond10, ref remaining, outExtracted);
            }

            for (int i = condKeys.Count - 1; i >= 0 && remaining > 0; i--)
            {
                int cond10 = condKeys[i];
                if (cond10 >= 200) { continue; }
                totalExtracted += TakeFromBucket(buckets, cond10, ref remaining, outExtracted);
            }

            if (buckets.Count == 0)
            {
                _entries.Remove(key);
            }

            _l1ItemCount = Math.Max(0, _l1ItemCount - totalExtracted);
            return totalExtracted;
        }

        public int CountTotalItemsForIdentifier(
            Identifier itemIdentifier,
            bool includeNestedVault = true,
            Func<XeItemKey, bool>? isKeyAllowed = null,
            bool emptyVaultOnly = false)
        {
            if (itemIdentifier.IsEmpty) { return 0; }

            int total = 0;
            foreach (var kvp in _entries)
            {
                if (!kvp.Key.Identifier.Equals(itemIdentifier)) { continue; }
                if (isKeyAllowed != null && !isKeyAllowed(kvp.Key)) { continue; }
                foreach (int bucketCount in kvp.Value.Values)
                {
                    total += bucketCount;
                }
            }

            foreach (var kvp in _vaultEntries)
            {
                var group = kvp.Value;
                if (group == null || group.TotalCount == 0) { continue; }
                if (kvp.Key.Identifier.Equals(itemIdentifier) && (isKeyAllowed == null || isKeyAllowed(kvp.Key)))
                {
                    if (!emptyVaultOnly)
                    {
                        total += group.TotalCount;
                    }
                    else
                    {
                        for (int bi = 0; bi < group.Buckets.Count; bi++)
                        {
                            var b = group.Buckets[bi];
                            if (b.Template.SubItemCount == 0 && !b.Template.IsIgnoredByAi)
                            {
                                total += b.Count;
                            }
                        }
                    }
                }

                if (!includeNestedVault) { continue; }
                for (int i = 0; i < group.Buckets.Count; i++)
                {
                    var bucket = group.Buckets[i];
                    if (bucket.Template.SubItemCount <= 0) { continue; }
                    if (!bucket.SubCountsComputed)
                    {
                        bucket.SubItemCounts = XeVaultSerializer.ExtractSubItemCounts(bucket.Template.PayloadBase64);
                        bucket.SubCountsComputed = true;
                    }
                    if (bucket.SubItemCounts != null && bucket.SubItemCounts.TryGetValue(itemIdentifier, out int perUnit))
                    {
                        total += perUnit * bucket.Count;
                    }
                }
            }

            return total;
        }

        public int TryConsumeForMission(
            Identifier itemIdentifier,
            int requestedCount,
            Func<XeItemKey, bool>? isKeyAllowed = null)
        {
            if (itemIdentifier.IsEmpty || requestedCount <= 0) { return 0; }

            int remaining = requestedCount;
            var l1Keys = new List<XeItemKey>();
            foreach (var key in _entries.Keys)
            {
                if (key.Identifier.Equals(itemIdentifier) && (isKeyAllowed == null || isKeyAllowed(key)))
                {
                    l1Keys.Add(key);
                }
            }

            var extractedBuckets = new List<(float ConditionPercentage, int Count)>();
            for (int i = 0; i < l1Keys.Count && remaining > 0; i++)
            {
                int took = Extract(l1Keys[i], remaining, extractedBuckets);
                remaining -= took;
            }

            if (remaining > 0 && _vaultEntries.Count > 0)
            {
                var vaultKeys = new List<XeItemKey>();
                foreach (var key in _vaultEntries.Keys)
                {
                    if (key.Identifier.Equals(itemIdentifier) && (isKeyAllowed == null || isKeyAllowed(key)))
                    {
                        vaultKeys.Add(key);
                    }
                }

                for (int i = 0; i < vaultKeys.Count && remaining > 0; i++)
                {
                    while (remaining > 0 &&
                           TryExtractVaultMatching(
                               vaultKeys[i],
                               static r => r.SubItemCount == 0 && !r.IsIgnoredByAi,
                               out _,
                               skipIgnoredByAi: true))
                    {
                        remaining--;
                    }
                }
            }

            return requestedCount - remaining;
        }

        public void AccumulateOwnedCounts(Dictionary<Identifier, (int NonEmpty, int Total)> dest)
        {
            if (dest == null) { return; }

            foreach (var kvp in _entries)
            {
                var id = kvp.Key.Identifier;
                if (id.IsEmpty) { continue; }
                int addTotal = 0;
                int addNonEmpty = 0;
                foreach (var bucket in kvp.Value)
                {
                    if (bucket.Value <= 0) { continue; }
                    addTotal += bucket.Value;
                    if (bucket.Key > 0) { addNonEmpty += bucket.Value; }
                }
                if (addTotal > 0)
                {
                    dest.TryGetValue(id, out var prev);
                    dest[id] = (prev.NonEmpty + addNonEmpty, prev.Total + addTotal);
                }
            }

            foreach (var kvp in _vaultEntries)
            {
                var id = kvp.Key.Identifier;
                var group = kvp.Value;
                if (id.IsEmpty || group == null || group.TotalCount == 0) { continue; }
                int addTotal = group.TotalCount;
                int addNonEmpty = 0;
                for (int i = 0; i < group.Buckets.Count; i++)
                {
                    var bucket = group.Buckets[i];
                    if (bucket.Template.ConditionPercentage > 0.05f) { addNonEmpty += bucket.Count; }
                }
                dest.TryGetValue(id, out var prev);
                dest[id] = (prev.NonEmpty + addNonEmpty, prev.Total + addTotal);
            }
        }

        public void CollectDiagnosticLocations(
            Func<Identifier, bool> matches,
            string cellLabel,
            List<string> details,
            ref int l1Usable,
            ref int l1Empty,
            ref int l2Clean,
            ref int l2Illicit)
        {
            if (matches == null || details == null) { return; }

            foreach (var kvp in _entries)
            {
                var key = kvp.Key;
                if (key.Identifier.IsEmpty || !matches(key.Identifier)) { continue; }
                int usable = 0;
                int empty = 0;
                foreach (var bucket in kvp.Value)
                {
                    if (bucket.Value <= 0) { continue; }
                    if (bucket.Key > 0) { usable += bucket.Value; }
                    else { empty += bucket.Value; }
                }
                if (usable > 0 || empty > 0)
                {
                    l1Usable += usable;
                    l1Empty += empty;
                    string qText = key.Quality > 0 ? $" Q{key.Quality}" : string.Empty;
                    details.Add($"  [L1] {cellLabel}: {key.Identifier.Value}{qText} usable={usable} empty={empty}");
                }
            }

            foreach (var kvp in _vaultEntries)
            {
                var key = kvp.Key;
                var group = kvp.Value;
                if (key.Identifier.IsEmpty || group == null || group.TotalCount == 0 || !matches(key.Identifier)) { continue; }
                var parsed = XeItemVariantHelper.ParseVariantKey(key.NormalizedVariantKey);
                int illicitCount = parsed.IsIllicit ? group.TotalCount : 0;
                int aiLockedCount = 0;
                for (int i = 0; i < group.Buckets.Count; i++)
                {
                    if (group.Buckets[i].Template.IsIgnoredByAi) { aiLockedCount += group.Buckets[i].Count; }
                }
                l2Illicit += illicitCount;
                l2Clean += group.TotalCount - illicitCount;
                string vk = string.IsNullOrEmpty(key.NormalizedVariantKey) ? "(none)" : key.NormalizedVariantKey;
                string qText = key.Quality > 0 ? $" Q{key.Quality}" : string.Empty;
                details.Add($"  [L2] {cellLabel}: {key.Identifier.Value}{qText} count={group.TotalCount} templates={group.Buckets.Count} variant={vk} aiLocked={aiLockedCount} stolenBadge={illicitCount}");
            }
        }

        public int CountL1Matching(Func<XeItemKey, bool> keyPredicate, bool usableOnly = true)
        {
            if (keyPredicate == null) { return 0; }
            int total = 0;
            foreach (var kvp in _entries)
            {
                if (!keyPredicate(kvp.Key)) { continue; }
                foreach (var bucket in kvp.Value)
                {
                    if (bucket.Value <= 0) { continue; }
                    if (usableOnly && bucket.Key <= 0) { continue; }
                    total += bucket.Value;
                }
            }
            return total;
        }

        public void CollectL1CountsByIdentifier(
            Dictionary<Identifier, int> dest,
            Func<XeItemKey, bool>? keyPredicate = null,
            bool usableOnly = true,
            Func<Identifier, int>? minCondition10ById = null)
        {
            if (dest == null) { return; }
            foreach (var kvp in _entries)
            {
                var key = kvp.Key;
                if (key.Identifier.IsEmpty) { continue; }
                if (keyPredicate != null && !keyPredicate(key)) { continue; }
                int minCond10 = minCondition10ById != null
                    ? Math.Max(0, minCondition10ById(key.Identifier))
                    : (usableOnly ? 1 : 0);
                int add = 0;
                foreach (var bucket in kvp.Value)
                {
                    if (bucket.Value <= 0) { continue; }
                    if (bucket.Key < minCond10) { continue; }
                    add += bucket.Value;
                }
                if (add > 0)
                {
                    dest.TryGetValue(key.Identifier, out int prev);
                    dest[key.Identifier] = prev + add;
                }
            }
        }

        public int TryConsumeL1Matching(
            Func<XeItemKey, bool> keyPredicate,
            int requestedCount,
            bool usableOnly = true,
            Func<Identifier, int>? minCondition10ById = null)
        {
            if (keyPredicate == null || requestedCount <= 0) { return 0; }

            var keys = new List<XeItemKey>();
            foreach (var key in _entries.Keys)
            {
                if (keyPredicate(key))
                {
                    keys.Add(key);
                }
            }

            keys.Sort(static (a, b) =>
            {
                int q = a.Quality.CompareTo(b.Quality);
                return q != 0 ? q : string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.Ordinal);
            });

            int remaining = requestedCount;
            var tmp = new List<(float ConditionPercentage, int Count)>();
            for (int i = 0; i < keys.Count && remaining > 0; i++)
            {
                var key = keys[i];
                if (!_entries.TryGetValue(key, out var buckets) || buckets.Count == 0) { continue; }

                int minCond10 = minCondition10ById != null
                    ? Math.Max(0, minCondition10ById(key.Identifier))
                    : (usableOnly ? 1 : 0);

                if (minCond10 <= 0)
                {
                    remaining -= Extract(key, remaining, tmp);
                    continue;
                }

                var condKeys = new List<int>(buckets.Count);
                foreach (int ck in buckets.Keys)
                {
                    if (ck >= minCond10) { condKeys.Add(ck); }
                }

                int takenForKey = 0;
                for (int j = condKeys.Count - 1; j >= 0 && remaining > 0; j--)
                {
                    takenForKey += TakeFromBucket(buckets, condKeys[j], ref remaining, tmp);
                }
                if (buckets.Count == 0)
                {
                    _entries.Remove(key);
                }
                _l1ItemCount = Math.Max(0, _l1ItemCount - takenForKey);
            }

            return requestedCount - remaining;
        }

        public int ExtractMigratableVaultRecords(string? currentLevelSeed, Func<XeVaultRecord, bool> tryAccept)
        {
            if (tryAccept == null || _vaultEntries.Count == 0) { return 0; }

            var keys = new List<XeItemKey>(_vaultEntries.Keys);
            int moved = 0;
            for (int k = 0; k < keys.Count; k++)
            {
                var key = keys[k];
                if (!_vaultEntries.TryGetValue(key, out var group) || group == null || group.TotalCount == 0) { continue; }

                for (int i = group.Buckets.Count - 1; i >= 0; i--)
                {
                    var bucket = group.Buckets[i];
                    if (!XeVaultSerializer.CanAutoMigrateVaultPayloadToL1(bucket.Template.PayloadBase64, bucket.Template.Key.Identifier, currentLevelSeed))
                    {
                        continue;
                    }

                    int accepted = 0;
                    int origCount = bucket.Count;
                    for (int c = 0; c < origCount; c++)
                    {
                        if (!tryAccept(bucket.Template)) { break; }
                        accepted++;
                    }
                    if (accepted <= 0) { continue; }

                    int unitBytes = ComputeVaultRecordBytes(bucket.Template.SubItemCount, IsArmoryCell);
                    DecrementVaultBucket(group, i, accepted, unitBytes);
                    VaultItemCount = Math.Max(0, VaultItemCount - accepted);
                    VaultBytes = Math.Max(0, VaultBytes - unitBytes * accepted);
                    moved += accepted;
                }

                if (group.TotalCount <= 0)
                {
                    _vaultEntries.Remove(key);
                }
            }

            return moved;
        }

        public void CollectSellableStatelessVaultCounts(
            Dictionary<Identifier, int> dest,
            Func<XeItemKey, bool>? keyPredicate,
            Func<Identifier, int> minCondition10ById,
            string? currentLevelSeed)
        {
            if (dest == null || minCondition10ById == null || _vaultEntries.Count == 0) { return; }

            foreach (var kvp in _vaultEntries)
            {
                var key = kvp.Key;
                var group = kvp.Value;
                if (key.Identifier.IsEmpty || group == null || group.TotalCount == 0) { continue; }
                if (keyPredicate != null && !keyPredicate(key)) { continue; }

                int minCond10 = Math.Max(0, minCondition10ById(key.Identifier));
                int add = 0;
                for (int i = 0; i < group.Buckets.Count; i++)
                {
                    var bucket = group.Buckets[i];
                    if (bucket.Template.IsIgnoredByAi) { continue; }
                    if (bucket.Cond10 < minCond10) { continue; }
                    if (!XeVaultSerializer.CanAutoMigrateVaultPayloadToL1(bucket.Template.PayloadBase64, bucket.Template.Key.Identifier, currentLevelSeed)) { continue; }
                    add += bucket.Count;
                }
                if (add > 0)
                {
                    dest.TryGetValue(key.Identifier, out int prev);
                    dest[key.Identifier] = prev + add;
                }
            }
        }

        public int TryConsumeSellableStatelessVaultMatching(
            Func<XeItemKey, bool> keyPredicate,
            int requestedCount,
            Func<Identifier, int> minCondition10ById,
            string? currentLevelSeed)
        {
            if (keyPredicate == null || minCondition10ById == null || requestedCount <= 0 || _vaultEntries.Count == 0)
            {
                return 0;
            }

            var keys = new List<XeItemKey>();
            foreach (var key in _vaultEntries.Keys)
            {
                if (!key.Identifier.IsEmpty && keyPredicate(key))
                {
                    keys.Add(key);
                }
            }

            keys.Sort(static (a, b) =>
            {
                int q = a.Quality.CompareTo(b.Quality);
                if (q != 0) { return q; }
                int idCmp = string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.Ordinal);
                return idCmp != 0 ? idCmp : string.Compare(a.NormalizedVariantKey, b.NormalizedVariantKey, StringComparison.Ordinal);
            });

            int remaining = requestedCount;
            for (int k = 0; k < keys.Count && remaining > 0; k++)
            {
                var key = keys[k];
                if (!_vaultEntries.TryGetValue(key, out var group) || group == null || group.TotalCount == 0) { continue; }
                int minCond10 = Math.Max(0, minCondition10ById(key.Identifier));

                var eligibleIndices = new List<(int Index, float Condition)>();
                for (int i = 0; i < group.Buckets.Count; i++)
                {
                    var bucket = group.Buckets[i];
                    if (bucket.Template.IsIgnoredByAi) { continue; }
                    if (bucket.Cond10 < minCond10) { continue; }
                    if (!XeVaultSerializer.CanAutoMigrateVaultPayloadToL1(bucket.Template.PayloadBase64, bucket.Template.Key.Identifier, currentLevelSeed)) { continue; }
                    eligibleIndices.Add((i, bucket.Template.ConditionPercentage));
                }
                if (eligibleIndices.Count == 0) { continue; }

                eligibleIndices.Sort(static (a, b) => b.Condition.CompareTo(a.Condition));

                var takes = new List<(int Index, int Take)>(eligibleIndices.Count);
                for (int e = 0; e < eligibleIndices.Count && remaining > 0; e++)
                {
                    int idx = eligibleIndices[e].Index;
                    int take = Math.Min(remaining, group.Buckets[idx].Count);
                    if (take > 0)
                    {
                        takes.Add((idx, take));
                        remaining -= take;
                    }
                }

                takes.Sort(static (a, b) => b.Index.CompareTo(a.Index));
                for (int t = 0; t < takes.Count; t++)
                {
                    int idx = takes[t].Index;
                    int take = takes[t].Take;
                    int unitBytes = ComputeVaultRecordBytes(group.Buckets[idx].Template.SubItemCount, IsArmoryCell);
                    DecrementVaultBucket(group, idx, take, unitBytes);
                    VaultItemCount = Math.Max(0, VaultItemCount - take);
                    VaultBytes = Math.Max(0, VaultBytes - unitBytes * take);
                }

                if (group.TotalCount <= 0)
                {
                    _vaultEntries.Remove(key);
                }
            }

            return requestedCount - remaining;
        }

        private static int TakeFromBucket(
            SortedDictionary<int, int> buckets,
            int cond10,
            ref int remaining,
            List<(float ConditionPercentage, int Count)> outExtracted)
        {
            if (!buckets.TryGetValue(cond10, out int avail) || avail <= 0)
            {
                return 0;
            }

            int take = Math.Min(remaining, avail);
            if (take <= 0) { return 0; }

            if (take == avail)
            {
                buckets.Remove(cond10);
            }
            else
            {
                buckets[cond10] = avail - take;
            }

            remaining -= take;
            outExtracted.Add((cond10 / 10f, take));
            return take;
        }

        public IReadOnlyList<ItemSnapshot> BuildItemSnapshots(Func<Identifier, int> getMaxStackSize)
        {
            if (_entries.Count == 0 && VaultItemCount == 0)
            {
                return Array.Empty<ItemSnapshot>();
            }

            var list = new List<ItemSnapshot>(Math.Max(4, _entries.Count + _vaultEntries.Count));

            foreach (var kvp in _entries)
            {
                var key = kvp.Key;
                int maxStack = Math.Max(1, getMaxStackSize(key.Identifier));
                foreach (var bucket in kvp.Value)
                {
                    if (bucket.Value <= 0) { continue; }
                    list.Add(new ItemSnapshot(key, bucket.Key / 10f, maxStack, bucket.Value));
                }
            }

            foreach (var kvp in _vaultEntries)
            {
                var group = kvp.Value;
                if (group.Buckets.Count == 0 || group.TotalCount <= 0) { continue; }
                int maxStack = Math.Max(1, getMaxStackSize(kvp.Key.Identifier));
                var top = group.Buckets[0].Template;
                if (group.UsableCount > 0)
                {
                    float repCond = top.ConditionPercentage >= 20f ? top.ConditionPercentage : 100f;
                    list.Add(new ItemSnapshot(
                        top.Key,
                        repCond,
                        maxStack,
                        group.UsableCount,
                        top.VariantItemId,
                        top.AmmoCount,
                        top.AmmoCapacity,
                        top.AmmoFillPct,
                        top.PayloadSummary));
                }
                if (group.LowCount > 0)
                {
                    list.Add(new ItemSnapshot(
                        top.Key,
                        15f,
                        maxStack,
                        group.LowCount,
                        top.VariantItemId,
                        top.AmmoCount,
                        top.AmmoCapacity,
                        top.AmmoFillPct,
                        top.PayloadSummary));
                }
                if (group.CriticalCount > 0)
                {
                    list.Add(new ItemSnapshot(
                        top.Key,
                        0f,
                        maxStack,
                        group.CriticalCount,
                        top.VariantItemId,
                        top.AmmoCount,
                        top.AmmoCapacity,
                        top.AmmoFillPct,
                        top.PayloadSummary));
                }
            }

            return list;
        }

        public string Serialize()
        {
            if (IsCorruptReadOnly && !string.IsNullOrEmpty(_preservedRawPayload))
            {
                return _preservedRawPayload;
            }

            if (_entries.Count == 0 && VaultItemCount == 0)
            {
                return string.Empty;
            }

            if (VaultItemCount == 0)
            {
                return SerializeV1();
            }

            return SerializeV3();
        }

        private string SerializeV1()
        {
            var sb = new StringBuilder(256);
            sb.Append(PayloadV1Prefix);

            var l1Keys = new List<XeItemKey>(_entries.Keys);
            l1Keys.Sort(static (a, b) =>
            {
                int cmp = string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.Ordinal);
                return cmp != 0 ? cmp : a.Quality.CompareTo(b.Quality);
            });

            for (int i = 0; i < l1Keys.Count; i++)
            {
                var key = l1Keys[i];
                var buckets = _entries[key];
                foreach (var bucket in buckets)
                {
                    if (bucket.Value <= 0) { continue; }
                    sb.Append(key.Identifier.Value)
                      .Append('|')
                      .Append(key.Quality.ToString(CultureInfo.InvariantCulture))
                      .Append('|')
                      .Append(bucket.Key.ToString(CultureInfo.InvariantCulture))
                      .Append('|')
                      .Append(bucket.Value.ToString(CultureInfo.InvariantCulture))
                      .Append(';');
                }
            }

            return sb.Length <= PayloadV1Prefix.Length ? string.Empty : sb.ToString();
        }

        private string SerializeV3()
        {
            var l1Keys = new List<XeItemKey>(_entries.Keys);
            l1Keys.Sort(static (a, b) =>
            {
                int cmp = string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.Ordinal);
                return cmp != 0 ? cmp : a.Quality.CompareTo(b.Quality);
            });

            var vaultKeys = new List<XeItemKey>(_vaultEntries.Keys);
            vaultKeys.Sort(static (a, b) =>
            {
                int cmp = string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.Ordinal);
                if (cmp != 0) { return cmp; }
                int qCmp = a.Quality.CompareTo(b.Quality);
                return qCmp != 0 ? qCmp : string.Compare(a.NormalizedVariantKey, b.NormalizedVariantKey, StringComparison.Ordinal);
            });

            var templateIndexMap = new Dictionary<string, int>(StringComparer.Ordinal);
            var templatePool = new List<string>();
            int totalBuckets = 0;

            for (int i = 0; i < vaultKeys.Count; i++)
            {
                var group = _vaultEntries[vaultKeys[i]];
                for (int r = 0; r < group.Buckets.Count; r++)
                {
                    var bucket = group.Buckets[r];
                    if (bucket.Count <= 0 || string.IsNullOrEmpty(bucket.Template.PayloadBase64)) { continue; }
                    totalBuckets++;
                    if (!templateIndexMap.ContainsKey(bucket.Template.PayloadBase64))
                    {
                        templateIndexMap[bucket.Template.PayloadBase64] = templatePool.Count;
                        templatePool.Add(bucket.Template.PayloadBase64);
                    }
                }
            }

            using var rawMs = new MemoryStream(Math.Max(256, templatePool.Count * 128 + totalBuckets * 48));
            using (var writer = new BinaryWriter(rawMs, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(BinaryFormatV3);

                // L1 section
                writer.Write(l1Keys.Count);
                for (int i = 0; i < l1Keys.Count; i++)
                {
                    var key = l1Keys[i];
                    var buckets = _entries[key];
                    writer.Write(key.Identifier.Value ?? string.Empty);
                    writer.Write((byte)Math.Clamp(key.Quality, 0, byte.MaxValue));
                    int validCount = 0;
                    foreach (var b in buckets)
                    {
                        if (b.Value > 0) { validCount++; }
                    }
                    writer.Write(validCount);
                    foreach (var b in buckets)
                    {
                        if (b.Value <= 0) { continue; }
                        writer.Write((short)Math.Clamp(b.Key, 0, 1000));
                        writer.Write(b.Value);
                    }
                }

                // L2 template pool (unique canonical XML or legacy base64 blobs)
                writer.Write(templatePool.Count);
                for (int i = 0; i < templatePool.Count; i++)
                {
                    writer.Write(templatePool[i]);
                }

                // L2 buckets with inline metadata & optional cached sub-item counts
                writer.Write(totalBuckets);
                for (int i = 0; i < vaultKeys.Count; i++)
                {
                    var key = vaultKeys[i];
                    var group = _vaultEntries[key];
                    for (int r = 0; r < group.Buckets.Count; r++)
                    {
                        var bucket = group.Buckets[r];
                        var rec = bucket.Template;
                        if (bucket.Count <= 0 || string.IsNullOrEmpty(rec.PayloadBase64)) { continue; }

                        writer.Write(key.Identifier.Value ?? string.Empty);
                        writer.Write((byte)Math.Clamp(key.Quality, 0, byte.MaxValue));
                        writer.Write(key.NormalizedVariantKey ?? string.Empty);
                        writer.Write((short)Math.Clamp(bucket.Cond10, 0, 1000));
                        writer.Write(rec.SubItemCount);
                        writer.Write(bucket.Count);
                        writer.Write(templateIndexMap[rec.PayloadBase64]);

                        writer.Write(rec.VariantItemId.Value ?? string.Empty);
                        writer.Write(rec.AmmoCount);
                        writer.Write(rec.AmmoCapacity);
                        writer.Write(rec.AmmoFillPct);
                        writer.Write(rec.PayloadSummary ?? string.Empty);
                        writer.Write(rec.IsIgnoredByAi);

                        if (!bucket.SubCountsComputed)
                        {
                            writer.Write(-1);
                        }
                        else if (bucket.SubItemCounts == null || bucket.SubItemCounts.Count == 0)
                        {
                            writer.Write(0);
                        }
                        else
                        {
                            writer.Write(bucket.SubItemCounts.Count);
                            foreach (var sub in bucket.SubItemCounts)
                            {
                                writer.Write(sub.Key.Value ?? string.Empty);
                                writer.Write(sub.Value);
                            }
                        }
                    }
                }
            }

            if (rawMs.Length > MaxDecompressedV3Bytes)
            {
                XeLog.Error($"Virtual cell v3 payload exceeded {MaxDecompressedV3Bytes} bytes ({rawMs.Length}); refusing to emit unloadable payload.");
                return _preservedRawPayload ?? string.Empty;
            }

            using var compMs = new MemoryStream(Math.Max(128, (int)(rawMs.Length / 2)));
            using (var deflate = new DeflateStream(compMs, CompressionLevel.Fastest, leaveOpen: true))
            {
                deflate.Write(rawMs.GetBuffer(), 0, (int)rawMs.Length);
            }

            return PayloadV3Prefix + Convert.ToBase64String(compMs.GetBuffer(), 0, (int)compMs.Length);
        }

        public void Deserialize(string? payload)
        {
            Clear();
            if (string.IsNullOrWhiteSpace(payload)) { return; }

            string raw = payload.Trim();
            if (raw.StartsWith(PayloadV3Prefix, StringComparison.Ordinal))
            {
                DeserializeV3(raw.Substring(PayloadV3Prefix.Length));
                return;
            }

            bool isV1 = raw.StartsWith(PayloadV1Prefix, StringComparison.Ordinal);
            bool isV2 = !isV1 && raw.StartsWith(PayloadV2Prefix, StringComparison.Ordinal);
            if (!isV1 && !isV2)
            {
                MarkCorruptPreserveRaw(raw, "Unknown virtual cell payload prefix");
                return;
            }

            var segments = raw.Split(';', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < segments.Length; i++)
            {
                var parts = segments[i].Split('|');
                if (isV1)
                {
                    if (parts.Length != 4) { continue; }
                    DeserializeL1Segment(parts[0], parts[1], parts[2], parts[3]);
                }
                else
                {
                    if (parts.Length == 5 && parts[0] == "L")
                    {
                        DeserializeL1Segment(parts[1], parts[2], parts[3], parts[4]);
                    }
                    else if (parts.Length == 6 && parts[0] == "V")
                    {
                        string idStr = parts[1].Trim();
                        if (string.IsNullOrEmpty(idStr)) { continue; }
                        if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int quality)) { continue; }
                        if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cond10)) { continue; }
                        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int subCount) || subCount < 0) { continue; }
                        string b64 = parts[5].Trim();
                        if (string.IsNullOrEmpty(b64) ||
                            !XeVaultSerializer.IsWithinPayloadSizeLimit(b64) ||
                            !CanFitEstimatedV3Payload(b64))
                        {
                            continue;
                        }

                        cond10 = Math.Clamp(cond10, 0, 1000);
                        Identifier rootId = idStr.ToIdentifier();
                        string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
                        if (!IsArmoryCell && XeVaultSerializer.CanAutoMigrateVaultPayloadToL1(b64, rootId, currentLevelSeed))
                        {
                            var l1Key = new XeItemKey(rootId, quality);
                            if (!_entries.TryGetValue(l1Key, out var buckets))
                            {
                                buckets = new SortedDictionary<int, int>();
                                _entries[l1Key] = buckets;
                            }
                            buckets.TryGetValue(cond10, out int existing);
                            buckets[cond10] = existing + 1;
                            _l1ItemCount++;
                            continue;
                        }

                        XeVaultSerializer.TryInspectPayloadMetadata(b64, rootId, out XeItemVariantInfo variantInfo, out bool isIgnoredByAi);
                        var key = new XeItemKey(rootId, quality, variantInfo.VariantKey);
                        var rec = new XeVaultRecord(
                            key,
                            cond10 / 10f,
                            subCount,
                            b64,
                            variantInfo.VariantItemId,
                            variantInfo.AmmoCount,
                            variantInfo.AmmoCapacity,
                            variantInfo.AmmoFillPct,
                            variantInfo.PayloadSummary,
                            isIgnoredByAi);
                        AddVaultBucketRaw(rec, count: 1, subCountsComputed: false, precomputedSubCounts: null);
                    }
                }
            }
        }

        private const int MaxDecompressedV3Bytes = 64 * 1024 * 1024;
        private const int MaxV3EntryCount = 1_000_000;

        private static bool IsValidV3Count(int count, long remainingBytes, int minBytesPerEntry = 1)
        {
            if (count < 0 || count > MaxV3EntryCount) { return false; }
            return (long)count * minBytesPerEntry <= remainingBytes;
        }

        private void DeserializeV3(string base64)
        {
            if (string.IsNullOrWhiteSpace(base64)) { return; }

            byte[] compressed;
            try
            {
                compressed = Convert.FromBase64String(base64);
            }
            catch (Exception ex)
            {
                MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Invalid v3 Base64 payload: {ex.Message}");
                return;
            }

            try
            {
                using var inMs = new MemoryStream(compressed);
                using var deflate = new DeflateStream(inMs, CompressionMode.Decompress);
                using var rawMs = new MemoryStream();
                XeVaultSerializer.CopyBounded(deflate, rawMs, MaxDecompressedV3Bytes, "Virtual cell v3 payload");
                rawMs.Position = 0;

                using var reader = new BinaryReader(rawMs, Encoding.UTF8, leaveOpen: true);
                byte version = reader.ReadByte();
                if (version != BinaryFormatV3)
                {
                    MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Unsupported v3 format byte: {version}");
                    return;
                }

                // L1 section
                int l1KeyCount = reader.ReadInt32();
                if (!IsValidV3Count(l1KeyCount, rawMs.Length - rawMs.Position, minBytesPerEntry: 6))
                {
                    MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Invalid v3 L1 key count: {l1KeyCount}");
                    return;
                }
                for (int i = 0; i < l1KeyCount; i++)
                {
                    string idStr = reader.ReadString();
                    int quality = reader.ReadByte();
                    int bucketCount = reader.ReadInt32();
                    if (!IsValidV3Count(bucketCount, rawMs.Length - rawMs.Position, minBytesPerEntry: 6))
                    {
                        MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Invalid v3 L1 bucket count: {bucketCount}");
                        return;
                    }
                    if (string.IsNullOrEmpty(idStr) || bucketCount == 0)
                    {
                        for (int skip = 0; skip < bucketCount; skip++)
                        {
                            _ = reader.ReadInt16();
                            _ = reader.ReadInt32();
                        }
                        continue;
                    }

                    var key = new XeItemKey(idStr.ToIdentifier(), quality);
                    if (!_entries.TryGetValue(key, out var buckets))
                    {
                        buckets = new SortedDictionary<int, int>();
                        _entries[key] = buckets;
                    }
                    for (int b = 0; b < bucketCount; b++)
                    {
                        int cond10 = Math.Clamp((int)reader.ReadInt16(), 0, 1000);
                        int count = reader.ReadInt32();
                        if (count <= 0) { continue; }
                        buckets.TryGetValue(cond10, out int existing);
                        buckets[cond10] = existing + count;
                        _l1ItemCount += count;
                    }
                }

                // L2 template pool
                int templateCount = reader.ReadInt32();
                if (!IsValidV3Count(templateCount, rawMs.Length - rawMs.Position, minBytesPerEntry: 1))
                {
                    MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Invalid v3 template count: {templateCount}");
                    return;
                }
                var templates = new string[templateCount];
                for (int i = 0; i < templateCount; i++)
                {
                    string tpl = reader.ReadString();
                    if (!XeVaultSerializer.IsWithinPayloadSizeLimit(tpl))
                    {
                        MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Oversized v3 template at index {i}");
                        return;
                    }
                    templates[i] = tpl;
                }

                // L2 buckets (ZERO XML parsing!)
                int bucketTotal = reader.ReadInt32();
                if (!IsValidV3Count(bucketTotal, rawMs.Length - rawMs.Position, minBytesPerEntry: 32))
                {
                    MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Invalid v3 bucket count: {bucketTotal}");
                    return;
                }
                for (int i = 0; i < bucketTotal; i++)
                {
                    string idStr = reader.ReadString();
                    int quality = reader.ReadByte();
                    string variantKey = reader.ReadString();
                    int cond10 = Math.Clamp((int)reader.ReadInt16(), 0, 1000);
                    int subCount = Math.Max(0, reader.ReadInt32());
                    int count = reader.ReadInt32();
                    int templateIdx = reader.ReadInt32();

                    string variantItemIdStr = reader.ReadString();
                    int ammoCount = reader.ReadInt32();
                    int ammoCapacity = reader.ReadInt32();
                    float ammoFillPct = reader.ReadSingle();
                    string payloadSummary = reader.ReadString();
                    bool isIgnoredByAi = reader.ReadBoolean();

                    int subMapState = reader.ReadInt32();
                    if (subMapState > 0 && !IsValidV3Count(subMapState, rawMs.Length - rawMs.Position, minBytesPerEntry: 5))
                    {
                        MarkCorruptPreserveRaw(PayloadV3Prefix + base64, $"Invalid v3 sub-item map count: {subMapState}");
                        return;
                    }
                    bool subComputed = subMapState >= 0;
                    Dictionary<Identifier, int>? subCounts = null;
                    if (subMapState > 0)
                    {
                        subCounts = new Dictionary<Identifier, int>(subMapState);
                        for (int s = 0; s < subMapState; s++)
                        {
                            string subIdStr = reader.ReadString();
                            int subQty = reader.ReadInt32();
                            if (!string.IsNullOrEmpty(subIdStr) && subQty > 0)
                            {
                                subCounts[subIdStr.ToIdentifier()] = subQty;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(idStr) || count <= 0 || templateIdx < 0 || templateIdx >= templates.Length)
                    {
                        continue;
                    }

                    var key = new XeItemKey(idStr.ToIdentifier(), quality, variantKey);
                    var variantItemId = string.IsNullOrEmpty(variantItemIdStr) ? Identifier.Empty : variantItemIdStr.ToIdentifier();
                    var rec = new XeVaultRecord(
                        key,
                        cond10 / 10f,
                        subCount,
                        templates[templateIdx],
                        variantItemId,
                        ammoCount,
                        ammoCapacity,
                        ammoFillPct,
                        payloadSummary,
                        isIgnoredByAi);
                    AddVaultBucketRaw(rec, count, subComputed, subCounts);
                }
            }
            catch (Exception ex)
            {
                MarkCorruptPreserveRaw(PayloadV3Prefix + base64, ex.Message, ex);
            }
        }

        private void MarkCorruptPreserveRaw(string rawPayload, string reason, Exception? ex = null)
        {
            IsCorruptReadOnly = true;
            LastDeserializeError = reason;
            _preservedRawPayload = rawPayload;
            if (ex != null)
            {
                XeLog.Error($"Failed to deserialize virtual cell v3 payload (preserving raw data read-only instead of clearing): {reason}", ex);
            }
            else
            {
                XeLog.Error($"Failed to deserialize virtual cell v3 payload (preserving raw data read-only instead of clearing): {reason}");
            }
        }

        private void DeserializeL1Segment(string idToken, string qualityToken, string condToken, string countToken)
        {
            string idStr = idToken.Trim();
            if (string.IsNullOrEmpty(idStr)) { return; }

            if (!int.TryParse(qualityToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int quality)) { return; }
            if (!int.TryParse(condToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cond10)) { return; }
            if (!int.TryParse(countToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count <= 0) { return; }

            cond10 = Math.Clamp(cond10, 0, 1000);
            var key = new XeItemKey(idStr.ToIdentifier(), quality);
            if (!_entries.TryGetValue(key, out var buckets))
            {
                buckets = new SortedDictionary<int, int>();
                _entries[key] = buckets;
            }

            buckets.TryGetValue(cond10, out int existing);
            buckets[cond10] = existing + count;
            _l1ItemCount += count;
        }

        private void RecomputeVaultBytes()
        {
            int sum = 0;
            foreach (var group in _vaultEntries.Values)
            {
                for (int i = 0; i < group.Buckets.Count; i++)
                {
                    var b = group.Buckets[i];
                    sum += ComputeVaultRecordBytes(b.Template.SubItemCount, IsArmoryCell) * b.Count;
                }
            }
            VaultBytes = sum;
        }

        public void Clear()
        {
            _entries.Clear();
            _vaultEntries.Clear();
            _vaultTemplateRefCounts.Clear();
            _estimatedVaultPayloadBytes = 0;
            _l1ItemCount = 0;
            VaultItemCount = 0;
            VaultBytes = 0;
            IsCorruptReadOnly = false;
            LastDeserializeError = null;
            _preservedRawPayload = null;
        }
    }
}
