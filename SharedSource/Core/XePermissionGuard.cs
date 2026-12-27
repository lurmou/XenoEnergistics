using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;

namespace XenoEnergistics.Core
{
    public readonly record struct WirelessApCandidate(
        ushort ApId,
        ushort GridId,
        float Distance,
        float Range);

    /// <summary>
    /// Native ID card tag permission evaluator and deterministic wireless access point selector.
    /// </summary>
    public static class XePermissionGuard
    {
        public const string CharacterTokenPrefix = "char:";

        /// <summary>
        /// Pure evaluator for whether a character's physical and mission state allows operating XE terminals.
        /// Explicitly blocks dead, unconscious, incapacitated, handcuffed/hand-locked, prisoners, and escorted passengers.
        /// </summary>
        public static bool IsCharacterInteractionEligible(
            bool isRemoved,
            bool isDead,
            bool isUnconscious,
            bool isIncapacitated,
            bool isHandcuffed,
            bool lockHands,
            bool canInteract,
            bool isPrisoner,
            bool isEscorted)
        {
            if (isRemoved || isDead || isUnconscious || isIncapacitated)
            {
                return false;
            }
            if (isHandcuffed || lockHands || !canInteract)
            {
                return false;
            }
            if (isPrisoner || isEscorted)
            {
                return false;
            }
            return true;
        }

        public static bool IsCharacterInteractionEligible(Character? actor)
        {
            if (actor == null) { return false; }
            return IsCharacterInteractionEligible(
                isRemoved: actor.Removed,
                isDead: actor.IsDead,
                isUnconscious: actor.IsUnconscious,
                isIncapacitated: actor.IsIncapacitated,
                isHandcuffed: actor.IsHandcuffed,
                lockHands: actor.LockHands,
                canInteract: actor.CanInteract,
                isPrisoner: actor.IsPrisoner,
                isEscorted: actor.IsEscorted);
        }

        /// <summary>
        /// Strict team match for operating submarine XE storage/logistics terminals.
        /// Unlike vanilla Character.IsOnFriendlyTeam (which treats FriendlyNPC as friendly to Team1),
        /// this strictly rejects FriendlyNPC outpost dwellers, passengers, prisoners, and enemy teams
        /// from interacting with a player submarine's XE network.
        /// </summary>
        public static bool IsSameTeamForSubmarineAccess(
            CharacterTeamType actorTeam,
            CharacterTeamType subTeam,
            bool subIsOutpost)
        {
            if (subIsOutpost && subTeam != actorTeam)
            {
                return false;
            }
            if (subTeam != CharacterTeamType.None && actorTeam != subTeam)
            {
                return false;
            }
            return true;
        }

        public static bool IsSameTeamForGridAccess(CharacterTeamType teamA, CharacterTeamType teamB)
        {
            if (teamA == CharacterTeamType.None || teamB == CharacterTeamType.None)
            {
                return true;
            }
            return teamA == teamB;
        }

        public static bool IsSameTeamForSubmarineAccess(Character? actor, Submarine? sub)
        {
            if (actor == null) { return false; }
            if (sub == null) { return true; }
            return IsSameTeamForSubmarineAccess(actor.TeamID, sub.TeamID, sub.Info?.IsOutpost ?? false);
        }

        public static string FormatCharacterToken(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) { return string.Empty; }
            return CharacterTokenPrefix + name.Trim();
        }

        public static string[] ParseTagCsv(string? csv)
        {
            if (string.IsNullOrWhiteSpace(csv))
            {
                return Array.Empty<string>();
            }

            var raw = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (raw.Length == 0)
            {
                return Array.Empty<string>();
            }

            var list = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                string trimmed = raw[i].Trim();
                if (trimmed.Length > 0)
                {
                    list.Add(trimmed);
                }
            }
            return list.Count == 0 ? Array.Empty<string>() : list.ToArray();
        }

        public static string MergeTagCsv(params string?[] csvList)
        {
            if (csvList == null || csvList.Length == 0)
            {
                return string.Empty;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>();
            for (int i = 0; i < csvList.Length; i++)
            {
                var parsed = ParseTagCsv(csvList[i]);
                for (int p = 0; p < parsed.Length; p++)
                {
                    if (seen.Add(parsed[p]))
                    {
                        ordered.Add(parsed[p]);
                    }
                }
            }
            return ordered.Count == 0 ? string.Empty : string.Join(", ", ordered);
        }

        public static bool HasAnyRequiredTag(string? requiredTagsCsv, IEnumerable<string>? actorTags)
        {
            var required = ParseTagCsv(requiredTagsCsv);
            if (required.Length == 0)
            {
                return true;
            }

            if (actorTags == null)
            {
                return false;
            }

            foreach (var actorTag in actorTags)
            {
                if (string.IsNullOrWhiteSpace(actorTag)) { continue; }
                string trimmed = actorTag.Trim();
                for (int i = 0; i < required.Length; i++)
                {
                    if (string.Equals(trimmed, required[i], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static bool CharacterSatisfiesTags(Character? actor, Submarine? gridSubmarine, string? requiredTagsCsv)
        {
            if (XeDebugMode.Enabled || string.IsNullOrWhiteSpace(requiredTagsCsv))
            {
                return true;
            }

            if (actor == null || actor.Removed || actor.Inventory == null)
            {
                return false;
            }

            var collectedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(actor.Name))
            {
                collectedTags.Add(FormatCharacterToken(actor.Name));
            }
            if (!string.IsNullOrWhiteSpace(actor.Info?.Name))
            {
                collectedTags.Add(FormatCharacterToken(actor.Info.Name));
            }
            if (actor.Info?.Job?.Prefab != null && !actor.Info.Job.Prefab.Identifier.IsEmpty)
            {
                collectedTags.Add(actor.Info.Job.Prefab.Identifier.Value);
            }

            foreach (var item in actor.Inventory.AllItems)
            {
                if (item == null || item.Removed || item.Condition <= 0f) { continue; }
                var card = item.GetComponent<IdCard>();
                if (card == null) { continue; }

                if (!IsIdCardValidForSubmarine(card, gridSubmarine))
                {
                    continue;
                }

                if (item.Prefab?.Tags != null)
                {
                    foreach (var prefabTag in item.Prefab.Tags)
                    {
                        if (!prefabTag.IsEmpty)
                        {
                            collectedTags.Add(prefabTag.Value);
                        }
                    }
                }

                if (card.OwnerTagSet != null)
                {
                    foreach (var ownerTag in card.OwnerTagSet)
                    {
                        if (!ownerTag.IsEmpty)
                        {
                            collectedTags.Add(ownerTag.Value);
                        }
                    }
                }

                if (!card.OwnerJobId.IsEmpty)
                {
                    collectedTags.Add(card.OwnerJobId.Value);
                }
            }

            return HasAnyRequiredTag(requiredTagsCsv, collectedTags);
        }

        private static bool IsIdCardValidForSubmarine(IdCard card, Submarine? gridSubmarine)
        {
            if (gridSubmarine == null || gridSubmarine.IsRespawnShuttle)
            {
                return true;
            }

            if (gridSubmarine.RequireSubmarineSpecificIdCards &&
                card.SubmarineSpecificID != gridSubmarine.SubmarineSpecificIDTag)
            {
                return false;
            }

            if (card.RestrictToSpecificSubmarine &&
                card.SubmarineSpecificID != 0 &&
                card.SubmarineSpecificID != gridSubmarine.SubmarineSpecificIDTag)
            {
                return false;
            }

            if (card.TeamID != CharacterTeamType.None &&
                gridSubmarine.TeamID != CharacterTeamType.None &&
                card.TeamID != gridSubmarine.TeamID &&
                !(gridSubmarine.Info?.IsOutpost == true && card.TeamID == CharacterTeamType.FriendlyNPC))
            {
                return false;
            }

            return true;
        }

        public static ushort SelectBestWirelessGrid(IEnumerable<WirelessApCandidate>? candidates)
        {
            if (candidates == null)
            {
                return 0;
            }

            bool hasBest = false;
            WirelessApCandidate best = default;

            foreach (var cand in candidates)
            {
                if (cand.GridId == 0 || cand.Range <= 0f || cand.Distance > cand.Range)
                {
                    continue;
                }

                if (!hasBest)
                {
                    hasBest = true;
                    best = cand;
                    continue;
                }

                int distCmp = cand.Distance.CompareTo(best.Distance);
                if (distCmp < 0)
                {
                    best = cand;
                }
                else if (distCmp == 0)
                {
                    int gridCmp = cand.GridId.CompareTo(best.GridId);
                    if (gridCmp < 0 || (gridCmp == 0 && cand.ApId < best.ApId))
                    {
                        best = cand;
                    }
                }
            }

            return hasBest ? best.GridId : (ushort)0;
        }
    }
}
