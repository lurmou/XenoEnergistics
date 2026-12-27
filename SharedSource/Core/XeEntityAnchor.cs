using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Barotrauma;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Single source of truth for submarine-local spatial entity anchors used to preserve
    /// cabinet rules, wireless power enrollments, and vanilla display bindings across outpost
    /// visits, docking changes, and IdRemap entity-ID shifts.
    /// </summary>
    public readonly record struct XeEntityAnchor(
        string PrefabId,
        string SubName,
        float LocalX,
        float LocalY)
    {
        public bool IsValid => !string.IsNullOrWhiteSpace(PrefabId);

        public static XeEntityAnchor Capture(Item? item)
        {
            if (item == null || item.Removed || item.Prefab == null || item.Prefab.Identifier.IsEmpty)
            {
                return default;
            }
            float x = float.IsFinite(item.Position.X) ? item.Position.X : 0f;
            float y = float.IsFinite(item.Position.Y) ? item.Position.Y : 0f;
            return new XeEntityAnchor(
                item.Prefab.Identifier.Value,
                item.Submarine?.Info?.Name?.Trim() ?? string.Empty,
                x,
                y);
        }

        public static bool TryFromNullable(
            string? prefabId,
            string? subName,
            float? localX,
            float? localY,
            out XeEntityAnchor anchor)
        {
            if (string.IsNullOrWhiteSpace(prefabId) || !localX.HasValue || !localY.HasValue ||
                !float.IsFinite(localX.Value) || !float.IsFinite(localY.Value))
            {
                anchor = default;
                return false;
            }
            anchor = new XeEntityAnchor(
                prefabId.Trim(),
                string.IsNullOrWhiteSpace(subName) ? string.Empty : subName.Trim(),
                localX.Value,
                localY.Value);
            return true;
        }

        public static bool TryComputeDistanceSq(
            float anchorX,
            float anchorY,
            float candidateX,
            float candidateY,
            out float distSq,
            float maxDistancePx = 16f,
            bool allowMirroredX = true)
        {
            if (!float.IsFinite(anchorX) || !float.IsFinite(anchorY) ||
                !float.IsFinite(candidateX) || !float.IsFinite(candidateY))
            {
                distSq = float.MaxValue;
                return false;
            }
            float dy = candidateY - anchorY;
            float dx1 = candidateX - anchorX;
            float dSq = dx1 * dx1 + dy * dy;
            if (allowMirroredX)
            {
                float dx2 = candidateX + anchorX;
                float mirroredSq = dx2 * dx2 + dy * dy;
                if (mirroredSq < dSq) { dSq = mirroredSq; }
            }
            distSq = dSq;
            return dSq <= maxDistancePx * maxDistancePx;
        }

        public bool MatchesPosition(
            Item? candidate,
            out float distSq,
            float maxDistancePx = 16f,
            bool allowMirroredX = true)
        {
            distSq = float.MaxValue;
            if (!IsValid || candidate == null || candidate.Removed || candidate.Prefab == null)
            {
                return false;
            }
            if (!string.Equals(candidate.Prefab.Identifier.Value, PrefabId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return TryComputeDistanceSq(LocalX, LocalY, candidate.Position.X, candidate.Position.Y, out distSq, maxDistancePx, allowMirroredX);
        }

        public Item? ResolveBestMatch(
            Submarine? hostSub,
            Func<Item, bool>? predicate = null,
            float maxDistancePx = 16f,
            bool allowMirroredX = true,
            bool alsoFromConnectedSubs = false,
            bool requireSubNameMatch = true)
        {
            if (!IsValid || hostSub == null)
            {
                return null;
            }

            var candidates = hostSub.GetItems(alsoFromConnectedSubs: alsoFromConnectedSubs);
            Item? best = null;
            bool bestExactSub = false;
            float bestDistSq = maxDistancePx * maxDistancePx;
            bool wantSubName = !string.IsNullOrEmpty(SubName);

            for (int i = 0; i < candidates.Count; i++)
            {
                var cand = candidates[i];
                if (cand == null || cand.Removed) { continue; }
                if (predicate != null && !predicate(cand)) { continue; }
                if (requireSubNameMatch && wantSubName &&
                    !string.Equals(cand.Submarine?.Info?.Name?.Trim(), SubName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!MatchesPosition(cand, out float distSq, maxDistancePx, allowMirroredX)) { continue; }

                bool exactSub = wantSubName &&
                    string.Equals(cand.Submarine?.Info?.Name?.Trim(), SubName, StringComparison.OrdinalIgnoreCase);

                if (best == null ||
                    (exactSub && !bestExactSub) ||
                    (exactSub == bestExactSub && distSq < bestDistSq))
                {
                    best = cand;
                    bestExactSub = exactSub;
                    bestDistSq = distSq;
                }
            }
            return best;
        }
    }

    /// <summary>
    /// Shared safe JSON array codec for persistent component blobs.
    /// Enforces byte/char caps, tolerates single corrupt elements when valid entries remain,
    /// and returns <c>false</c> on corrupt/oversized payloads so callers preserve raw data read-only.
    /// </summary>
    public static class XePersistentJson
    {
        public static readonly JsonSerializerOptions DefaultOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public static readonly JsonSerializerOptions IndentedDefaultOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true
        };

        public static string SerializeArray<T>(IReadOnlyList<T>? items, JsonSerializerOptions? options = null)
        {
            if (items == null || items.Count == 0)
            {
                return string.Empty;
            }
            return JsonSerializer.Serialize(items, options ?? DefaultOptions);
        }

        public static bool TryDeserializeArray<T>(
            string? json,
            int maxLength,
            out List<T> items,
            Func<T, bool>? validateAndNormalize = null,
            JsonSerializerOptions? options = null)
        {
            items = new List<T>();
            if (string.IsNullOrWhiteSpace(json))
            {
                return true;
            }
            if (maxLength > 0 && json.Length > maxLength)
            {
                return false;
            }

            var opts = options ?? DefaultOptions;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                bool allOk = true;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<T>(el.GetRawText(), opts);
                        if (parsed == null)
                        {
                            allOk = false;
                            continue;
                        }
                        if (validateAndNormalize != null && !validateAndNormalize(parsed))
                        {
                            allOk = false;
                            continue;
                        }
                        items.Add(parsed);
                    }
                    catch
                    {
                        allOk = false;
                    }
                }
                return allOk || items.Count > 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
