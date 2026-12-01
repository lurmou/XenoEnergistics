using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Automation
{
    /// <summary>
    /// Pure C# serializer, validator, and threshold calculator for controller-persisted XE automation rules.
    /// </summary>
    public static class XeAutoRuleCodec
    {
        public const int MaxAutoRulesPerGrid = 32;

        public static string Serialize(IReadOnlyList<XeAutoRule>? rules)
        {
            if (rules == null || rules.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(rules.Count * 40);
            int written = 0;
            for (int i = 0; i < rules.Count && written < MaxAutoRulesPerGrid; i++)
            {
                var r = rules[i];
                if (r == null || r.RuleId <= 0 || r.TargetIdentifier.IsEmpty)
                {
                    continue;
                }

                string safeId = SanitizeToken(r.TargetIdentifier.Value);
                if (string.IsNullOrEmpty(safeId))
                {
                    continue;
                }

                int minTarget = r.Kind == XeAutoRuleKind.MaintainStock ? 1 : 0;
                int targetCount = Math.Clamp(r.TargetCount, minTarget, 9999);
                int triggerBelow = r.Kind == XeAutoRuleKind.MaintainStock
                    ? Math.Clamp(r.TriggerBelow <= 0 ? targetCount : r.TriggerBelow, 1, targetCount)
                    : 0;

                if (written > 0)
                {
                    sb.Append(';');
                }

                sb.Append(r.RuleId.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(((int)r.Kind).ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(safeId).Append('|')
                  .Append(r.RecipeHash.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(targetCount.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(triggerBelow.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(r.Enabled ? '1' : '0');
                written++;
            }

            return sb.ToString();
        }

        public static List<XeAutoRule> Deserialize(string? blob)
        {
            var result = new List<XeAutoRule>();
            if (string.IsNullOrWhiteSpace(blob))
            {
                return result;
            }

            var seenIds = new HashSet<int>();
            var entries = blob.Split(';', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < entries.Length && result.Count < MaxAutoRulesPerGrid; i++)
            {
                var parts = entries[i].Split('|');
                if (parts.Length < 7)
                {
                    continue;
                }

                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ruleId) || ruleId <= 0)
                {
                    continue;
                }

                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kindRaw) ||
                    !Enum.IsDefined(typeof(XeAutoRuleKind), kindRaw))
                {
                    continue;
                }

                string targetStr = parts[2].Trim();
                if (string.IsNullOrEmpty(targetStr))
                {
                    continue;
                }

                if (!uint.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint recipeHash))
                {
                    recipeHash = 0;
                }

                if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int targetCount))
                {
                    targetCount = 1;
                }
                if (!int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int triggerBelow))
                {
                    triggerBelow = targetCount;
                }

                bool enabled = parts[6].Trim() != "0";
                if (!seenIds.Add(ruleId))
                {
                    continue;
                }
                var kind = (XeAutoRuleKind)kindRaw;
                int minTarget = kind == XeAutoRuleKind.MaintainStock ? 1 : 0;
                targetCount = Math.Clamp(targetCount, minTarget, 9999);
                triggerBelow = kind == XeAutoRuleKind.MaintainStock
                    ? Math.Clamp(triggerBelow <= 0 ? targetCount : triggerBelow, 1, targetCount)
                    : 0;

                result.Add(new XeAutoRule
                {
                    RuleId = ruleId,
                    Kind = kind,
                    TargetIdentifier = new Identifier(targetStr),
                    RecipeHash = recipeHash,
                    TargetCount = targetCount,
                    TriggerBelow = triggerBelow,
                    Enabled = enabled
                });
            }

            return result;
        }

        public static bool HasConflict(IReadOnlyList<XeAutoRule>? existingRules, XeAutoRule? candidate)
        {
            if (existingRules == null || candidate == null || !candidate.Enabled || candidate.TargetIdentifier.IsEmpty)
            {
                return false;
            }

            if (candidate.Kind != XeAutoRuleKind.MaintainStock && candidate.Kind != XeAutoRuleKind.AutoDeconstruct)
            {
                return false;
            }

            for (int i = 0; i < existingRules.Count; i++)
            {
                var other = existingRules[i];
                if (other == null || !other.Enabled || other.RuleId == candidate.RuleId)
                {
                    continue;
                }
                if (other.TargetIdentifier != candidate.TargetIdentifier)
                {
                    continue;
                }

                if ((candidate.Kind == XeAutoRuleKind.MaintainStock && other.Kind == XeAutoRuleKind.AutoDeconstruct) ||
                    (candidate.Kind == XeAutoRuleKind.AutoDeconstruct && other.Kind == XeAutoRuleKind.MaintainStock))
                {
                    return true;
                }
            }

            return false;
        }

        public static int ComputeMaintainStockOrderCount(int currentUsable, int inFlightOutput, int targetCount, int triggerBelow)
        {
            int safeTarget = Math.Max(1, targetCount);
            int safeTrigger = Math.Clamp(triggerBelow <= 0 ? safeTarget : triggerBelow, 1, safeTarget);
            int effective = Math.Max(0, currentUsable) + Math.Max(0, inFlightOutput);
            if (effective >= safeTrigger)
            {
                return 0;
            }
            return Math.Max(0, safeTarget - effective);
        }

        public static int ComputeAutoRefillOrderCount(int emptyCount, int inFlightRefill)
        {
            return Math.Max(0, Math.Max(0, emptyCount) - Math.Max(0, inFlightRefill));
        }

        public static int ComputeAutoDeconstructOrderCount(int safeStock, int inFlightDeconstruct, int keepCount)
        {
            return Math.Max(0, Math.Max(0, safeStock) - Math.Max(0, keepCount) - Math.Max(0, inFlightDeconstruct));
        }

        private static string SanitizeToken(string value)
        {
            return value.Replace("|", "", StringComparison.Ordinal)
                        .Replace(";", "", StringComparison.Ordinal)
                        .Replace("\r", "", StringComparison.Ordinal)
                        .Replace("\n", "", StringComparison.Ordinal)
                        .Trim();
        }
    }
}
