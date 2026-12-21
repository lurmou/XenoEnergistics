using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// - L2: Stateful Vault for lossless XML capture of items with internal inventories/NBT state
    /// Supports both Standard Cells (1k..64k) and specialized Armory Cells (high-density L2 storage).
    /// </summary>
    public sealed class XeVirtualCellStore
    {
        private const string PayloadV1Prefix = "v1;";
        private const string PayloadV2Prefix = "v2;";

        private readonly Dictionary<XeItemKey, SortedDictionary<int, int>> _entries = new();
        private readonly Dictionary<XeItemKey, List<XeVaultRecord>> _vaultEntries = new();
        private int _l1ItemCount;

        public int MaxBytes { get; private set; } = 1024;
        public int MaxTypes { get; private set; } = 63;
        public int BytesPerType { get; private set; } = 8;
        public bool IsArmoryCell { get; private set; }

        public int VaultItemCount { get; private set; }
        public int VaultBytes { get; private set; }

        public int UsedTypes => IsArmoryCell
            ? _vaultEntries.Count
            : _entries.Count + VaultItemCount;

        public int StoredItemCount => _l1ItemCount + VaultItemCount;

        public int UsedBytes => (_entries.Count * BytesPerType + _l1ItemCount) + VaultBytes;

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
            BytesPerType = Math.Max(1, bytesPerType);
            IsArmoryCell = isArmoryCell;
            RecomputeVaultBytes();
        }

        public static int ComputeVaultRecordBytes(int subItemCount, bool isArmoryCell)
        {
            int subs = Math.Max(0, subItemCount);
            return isArmoryCell ? (4 + subs * 2) : (16 + subs * 8);
        }

        public bool HasKey(XeItemKey key) =>
            _entries.ContainsKey(key) || (_vaultEntries.TryGetValue(key, out var list) && list.Count > 0);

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

            if (_vaultEntries.TryGetValue(key, out var vaultList))
            {
                int vaultRemoved = vaultList.Count;
                int vaultBytesRemoved = 0;
                for (int i = 0; i < vaultList.Count; i++)
                {
                    vaultBytesRemoved += ComputeVaultRecordBytes(vaultList[i].SubItemCount, IsArmoryCell);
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
                if (kvp.Value.Count > 0 && !prefabExists(kvp.Key.Identifier))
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
                if (kvp.Value.Count > 0 && seen.Add(kvp.Key))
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

        public bool CanInsert(XeItemKey key, int count = 1)
        {
            if (IsArmoryCell || count <= 0 || key.Identifier.IsEmpty)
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
            if (key.Identifier.IsEmpty || subItemCount < 0)
            {
                return false;
            }

            if (IsArmoryCell)
            {
                bool isNewType = !_vaultEntries.TryGetValue(key, out var existing) || existing.Count == 0;
                if (isNewType && _vaultEntries.Count >= MaxTypes)
                {
                    return false;
                }
            }
            else
            {
                if (UsedTypes >= MaxTypes)
                {
                    return false;
                }
            }

            int neededBytes = ComputeVaultRecordBytes(subItemCount, IsArmoryCell);
            return UsedBytes + neededBytes <= MaxBytes;
        }

        public bool TryInsertVault(XeVaultRecord record)
        {
            if (string.IsNullOrEmpty(record.PayloadBase64) || !CanInsertVault(record.Key, record.SubItemCount))
            {
                return false;
            }

            if (!_vaultEntries.TryGetValue(record.Key, out var list))
            {
                list = new List<XeVaultRecord>();
                _vaultEntries[record.Key] = list;
            }

            list.Add(record);
            VaultItemCount++;
            VaultBytes += ComputeVaultRecordBytes(record.SubItemCount, IsArmoryCell);
            return true;
        }

        public List<(float ConditionPercentage, int SubItemCount)> PeekVaultExtractOrder(XeItemKey key, bool skipIgnoredByAi = false)
        {
            var result = new List<(float ConditionPercentage, int SubItemCount)>();
            if (!_vaultEntries.TryGetValue(key, out var list) || list.Count == 0)
            {
                return result;
            }

            var indices = BuildSortedVaultIndices(list);
            for (int i = 0; i < indices.Count; i++)
            {
                var rec = list[indices[i]];
                if (skipIgnoredByAi && rec.IsIgnoredByAi) { continue; }
                result.Add((rec.ConditionPercentage, rec.SubItemCount));
            }
            return result;
        }

        public bool TryExtractVault(XeItemKey key, out XeVaultRecord record, bool skipIgnoredByAi = false)
        {
            record = default;
            if (!_vaultEntries.TryGetValue(key, out var list) || list.Count == 0)
            {
                return false;
            }

            int bestIdx = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (skipIgnoredByAi && list[i].IsIgnoredByAi) { continue; }
                if (bestIdx < 0 || CompareVaultPreference(list[i], list[bestIdx]) < 0)
                {
                    bestIdx = i;
                }
            }
            if (bestIdx < 0)
            {
                return false;
            }

            record = list[bestIdx];
            list.RemoveAt(bestIdx);
            if (list.Count == 0)
            {
                _vaultEntries.Remove(key);
            }

            VaultItemCount = Math.Max(0, VaultItemCount - 1);
            VaultBytes = Math.Max(0, VaultBytes - ComputeVaultRecordBytes(record.SubItemCount, IsArmoryCell));
            return true;
        }

        private static List<int> BuildSortedVaultIndices(List<XeVaultRecord> list)
        {
            var indices = new List<int>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                indices.Add(i);
            }

            indices.Sort((a, b) => CompareVaultPreference(list[a], list[b]));
            return indices;
        }

        private static int CompareVaultPreference(XeVaultRecord a, XeVaultRecord b)
        {
            bool aUsable = a.ConditionPercentage >= ContainerAccounting.DegradedConditionThreshold;
            bool bUsable = b.ConditionPercentage >= ContainerAccounting.DegradedConditionThreshold;
            int usableCmp = bUsable.CompareTo(aUsable);
            if (usableCmp != 0) { return usableCmp; }

            int condCmp = b.ConditionPercentage.CompareTo(a.ConditionPercentage);
            if (condCmp != 0) { return condCmp; }

            return b.SubItemCount.CompareTo(a.SubItemCount);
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
            if (_vaultEntries.TryGetValue(key, out var vaultList))
            {
                sum += vaultList.Count;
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

            // Collect ordered keys descending: usable (>= 20% => cond10 >= 200) first, then degraded (< 200)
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

            // Pass 1: usable items (>= 20.0%), highest condition first
            for (int i = condKeys.Count - 1; i >= 0 && remaining > 0; i--)
            {
                int cond10 = condKeys[i];
                if (cond10 < 200) { continue; }
                totalExtracted += TakeFromBucket(buckets, cond10, ref remaining, outExtracted);
            }

            // Pass 2: degraded items (< 20.0%), highest condition first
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

        public int CountTotalItemsForIdentifier(Identifier itemIdentifier)
        {
            if (itemIdentifier.IsEmpty) { return 0; }

            int total = 0;
            foreach (var kvp in _entries)
            {
                if (!kvp.Key.Identifier.Equals(itemIdentifier)) { continue; }
                foreach (int bucketCount in kvp.Value.Values)
                {
                    total += bucketCount;
                }
            }

            foreach (var kvp in _vaultEntries)
            {
                var list = kvp.Value;
                if (list == null || list.Count == 0) { continue; }
                if (kvp.Key.Identifier.Equals(itemIdentifier))
                {
                    total += list.Count;
                }

                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].SubItemCount > 0)
                    {
                        total += XeVaultSerializer.CountSubItemsMatchingIdentifier(list[i].PayloadBase64, itemIdentifier);
                    }
                }
            }

            return total;
        }

        public int TryConsumeForMission(Identifier itemIdentifier, int requestedCount)
        {
            if (itemIdentifier.IsEmpty || requestedCount <= 0) { return 0; }

            int remaining = requestedCount;
            var l1Keys = new List<XeItemKey>();
            foreach (var key in _entries.Keys)
            {
                if (key.Identifier.Equals(itemIdentifier))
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
                    if (key.Identifier.Equals(itemIdentifier))
                    {
                        vaultKeys.Add(key);
                    }
                }

                for (int i = 0; i < vaultKeys.Count && remaining > 0; i++)
                {
                    while (remaining > 0 && TryExtractVault(vaultKeys[i], out _))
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
                var list = kvp.Value;
                if (id.IsEmpty || list == null || list.Count == 0) { continue; }
                int addTotal = list.Count;
                int addNonEmpty = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].ConditionPercentage > 0.05f) { addNonEmpty++; }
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
                var list = kvp.Value;
                if (key.Identifier.IsEmpty || list == null || list.Count == 0 || !matches(key.Identifier)) { continue; }
                var parsed = XeItemVariantHelper.ParseVariantKey(key.NormalizedVariantKey);
                int illicitCount = 0;
                int aiLockedCount = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if (parsed.IsIllicit) { illicitCount++; }
                    if (list[i].IsIgnoredByAi) { aiLockedCount++; }
                }
                l2Illicit += illicitCount;
                l2Clean += list.Count - illicitCount;
                string vk = string.IsNullOrEmpty(key.NormalizedVariantKey) ? "(none)" : key.NormalizedVariantKey;
                string qText = key.Quality > 0 ? $" Q{key.Quality}" : string.Empty;
                details.Add($"  [L2] {cellLabel}: {key.Identifier.Value}{qText} count={list.Count} variant={vk} aiLocked={aiLockedCount} stolenBadge={illicitCount}");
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

            // Always consume lower quality first (Q0 Normal -> Q3 Masterwork).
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
                if (!_vaultEntries.TryGetValue(key, out var list) || list == null || list.Count == 0) { continue; }

                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var rec = list[i];
                    if (!XeVaultSerializer.CanAutoMigrateVaultPayloadToL1(rec.PayloadBase64, rec.Key.Identifier, currentLevelSeed))
                    {
                        continue;
                    }
                    if (!tryAccept(rec))
                    {
                        continue;
                    }

                    list.RemoveAt(i);
                    VaultItemCount = Math.Max(0, VaultItemCount - 1);
                    VaultBytes = Math.Max(0, VaultBytes - ComputeVaultRecordBytes(rec.SubItemCount, IsArmoryCell));
                    moved++;
                }

                if (list.Count == 0)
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
                var list = kvp.Value;
                if (key.Identifier.IsEmpty || list == null || list.Count == 0) { continue; }
                if (keyPredicate != null && !keyPredicate(key)) { continue; }

                int minCond10 = Math.Max(0, minCondition10ById(key.Identifier));
                int add = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var rec = list[i];
                    if (rec.IsIgnoredByAi) { continue; }
                    if (QuantizeCondition(rec.ConditionPercentage) < minCond10) { continue; }
                    if (!XeVaultSerializer.CanAutoMigrateVaultPayloadToL1(rec.PayloadBase64, rec.Key.Identifier, currentLevelSeed)) { continue; }
                    add++;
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

            // Consume lower quality first (Q0 Normal -> Q3 Masterwork).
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
                if (!_vaultEntries.TryGetValue(key, out var list) || list == null || list.Count == 0) { continue; }
                int minCond10 = Math.Max(0, minCondition10ById(key.Identifier));

                var eligible = new List<(int Index, float Condition)>();
                for (int i = 0; i < list.Count; i++)
                {
                    var rec = list[i];
                    if (rec.IsIgnoredByAi) { continue; }
                    if (QuantizeCondition(rec.ConditionPercentage) < minCond10) { continue; }
                    if (!XeVaultSerializer.CanAutoMigrateVaultPayloadToL1(rec.PayloadBase64, rec.Key.Identifier, currentLevelSeed)) { continue; }
                    eligible.Add((i, rec.ConditionPercentage));
                }
                if (eligible.Count == 0) { continue; }

                // Within the same quality, consume highest condition first (matching vanilla L1 bucket behavior).
                eligible.Sort(static (a, b) => b.Condition.CompareTo(a.Condition));
                int takeCount = Math.Min(remaining, eligible.Count);
                var removeIndices = new List<int>(takeCount);
                for (int e = 0; e < takeCount; e++)
                {
                    removeIndices.Add(eligible[e].Index);
                }
                removeIndices.Sort(static (a, b) => b.CompareTo(a));
                for (int e = 0; e < removeIndices.Count; e++)
                {
                    int idx = removeIndices[e];
                    var rec = list[idx];
                    list.RemoveAt(idx);
                    VaultItemCount = Math.Max(0, VaultItemCount - 1);
                    VaultBytes = Math.Max(0, VaultBytes - ComputeVaultRecordBytes(rec.SubItemCount, IsArmoryCell));
                    remaining--;
                }

                if (list.Count == 0)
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

            var list = new List<ItemSnapshot>(_entries.Count + VaultItemCount);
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
                var records = kvp.Value;
                if (records.Count == 0) { continue; }
                int maxStack = Math.Max(1, getMaxStackSize(kvp.Key.Identifier));
                for (int i = 0; i < records.Count; i++)
                {
                    var rec = records[i];
                    list.Add(new ItemSnapshot(
                        rec.Key,
                        rec.ConditionPercentage,
                        maxStack,
                        1,
                        rec.VariantItemId,
                        rec.AmmoCount,
                        rec.AmmoCapacity,
                        rec.AmmoFillPct,
                        rec.PayloadSummary));
                }
            }

            return list;
        }

        public string Serialize()
        {
            if (_entries.Count == 0 && VaultItemCount == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(256);
            bool useV2 = VaultItemCount > 0;
            sb.Append(useV2 ? PayloadV2Prefix : PayloadV1Prefix);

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
                    if (useV2)
                    {
                        sb.Append("L|");
                    }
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

            if (useV2)
            {
                var vaultKeys = new List<XeItemKey>(_vaultEntries.Keys);
                vaultKeys.Sort(static (a, b) =>
                {
                    int cmp = string.Compare(a.Identifier.Value, b.Identifier.Value, StringComparison.Ordinal);
                    if (cmp != 0) { return cmp; }
                    int qCmp = a.Quality.CompareTo(b.Quality);
                    return qCmp != 0 ? qCmp : string.Compare(a.NormalizedVariantKey, b.NormalizedVariantKey, StringComparison.Ordinal);
                });

                for (int i = 0; i < vaultKeys.Count; i++)
                {
                    var key = vaultKeys[i];
                    var records = _vaultEntries[key];
                    for (int r = 0; r < records.Count; r++)
                    {
                        var rec = records[r];
                        if (string.IsNullOrEmpty(rec.PayloadBase64)) { continue; }
                        int cond10 = QuantizeCondition(rec.ConditionPercentage);
                        sb.Append("V|")
                          .Append(key.Identifier.Value)
                          .Append('|')
                          .Append(key.Quality.ToString(CultureInfo.InvariantCulture))
                          .Append('|')
                          .Append(cond10.ToString(CultureInfo.InvariantCulture))
                          .Append('|')
                          .Append(rec.SubItemCount.ToString(CultureInfo.InvariantCulture))
                          .Append('|')
                          .Append(rec.PayloadBase64)
                          .Append(';');
                    }
                }
            }

            int prefixLen = useV2 ? PayloadV2Prefix.Length : PayloadV1Prefix.Length;
            return sb.Length <= prefixLen ? string.Empty : sb.ToString();
        }

        public void Deserialize(string? payload)
        {
            Clear();
            if (string.IsNullOrWhiteSpace(payload)) { return; }

            string raw = payload.Trim();
            bool isV1 = raw.StartsWith(PayloadV1Prefix, StringComparison.Ordinal);
            bool isV2 = !isV1 && raw.StartsWith(PayloadV2Prefix, StringComparison.Ordinal);
            if (!isV1 && !isV2)
            {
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
                        if (string.IsNullOrEmpty(b64)) { continue; }

                        cond10 = Math.Clamp(cond10, 0, 1000);
                        Identifier rootId = idStr.ToIdentifier();
                        string? currentLevelSeed = GameMain.GameSession?.LevelData?.Seed;
                        // Self-heal old saves: move clean stateless items (e.g. player-picked bulk items or fuel rods
                        // with hidden synthetic ammo slots) back to L1 on standard cells. Armory cells keep vault format
                        // until XeStorageService drains them into an available standard cell.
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

                        XeItemVariantInfo variantInfo = XeItemVariantInfo.Empty;
                        XeVaultSerializer.TryInspectPayloadMetadata(b64, rootId, out variantInfo, out bool isIgnoredByAi);
                        var key = new XeItemKey(rootId, quality, variantInfo.VariantKey);
                        if (!_vaultEntries.TryGetValue(key, out var list))
                        {
                            list = new List<XeVaultRecord>();
                            _vaultEntries[key] = list;
                        }

                        list.Add(new XeVaultRecord(
                            key,
                            cond10 / 10f,
                            subCount,
                            b64,
                            variantInfo.VariantItemId,
                            variantInfo.AmmoCount,
                            variantInfo.AmmoCapacity,
                            variantInfo.AmmoFillPct,
                            variantInfo.PayloadSummary,
                            isIgnoredByAi));
                        VaultItemCount++;
                        VaultBytes += ComputeVaultRecordBytes(subCount, IsArmoryCell);
                    }
                }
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
            foreach (var list in _vaultEntries.Values)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    sum += ComputeVaultRecordBytes(list[i].SubItemCount, IsArmoryCell);
                }
            }
            VaultBytes = sum;
        }

        public void Clear()
        {
            _entries.Clear();
            _vaultEntries.Clear();
            _l1ItemCount = 0;
            VaultItemCount = 0;
            VaultBytes = 0;
        }
    }
}
