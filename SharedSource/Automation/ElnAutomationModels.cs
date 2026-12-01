using System;
using System.Collections.Generic;
using Barotrauma;
using ELN.Core;

namespace ELN.Automation
{
    public sealed class ElnMachineWorker
    {
        public ushort MachineId { get; init; }
        public ElnMachineKind MachineKind { get; init; }
        public ElnJobState State { get; set; } = ElnJobState.Staging;
        public int BatchCycles { get; set; } = 1;
        public float Progress { get; set; }
        public float CollectGraceTimer { get; set; }
        public int ExpectedStageCount { get; set; }
        public float StageTimer { get; set; }
        public int PendingVirtualSpawns { get; set; }
        public int PendingOutputSpawns { get; set; }
        public string StatusKey { get; set; } = "eln.job.staging";
    }

    public sealed class ElnAutomationJob
    {
        public int JobId { get; init; }
        public int OrderGroupId { get; init; }
        public List<int> PrerequisiteJobIds { get; } = new List<int>();
        public List<ElnMachineWorker> Workers { get; } = new List<ElnMachineWorker>();
        public ushort GridId { get; set; }
        public ushort SourceTerminalId { get; set; }
        public ElnJobKind Kind { get; init; }
        public ElnJobState State { get; set; } = ElnJobState.Queued;

        // Craft job fields
        public uint RecipeHash { get; init; }
        public Identifier TargetIdentifier { get; init; }

        // Deconstruct job fields
        public ElnItemKey DeconstructKey { get; init; }
        public int BatchSize { get; set; }

        // Shared progress & assignment
        public int TotalCycles { get; init; }
        public int CompletedCycles { get; set; }
        public ushort AssignedMachineId { get; set; }
        public ElnMachineKind AssignedMachineKind { get; set; }
        public float Progress { get; set; }
        public float CollectGraceTimer { get; set; }
        public int PendingVirtualSpawns { get; set; }
        public string StatusKey { get; set; } = string.Empty;
        public string LastDiagnostic { get; set; } = string.Empty;
        public bool IsAutoRuleJob { get; init; }
        public int AutoRuleId { get; init; }

        public int ActiveAssignedCycles
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < Workers.Count; i++)
                {
                    sum += Math.Max(1, Workers[i].BatchCycles);
                }
                return sum;
            }
        }

        public int RemainingUnassignedCycles => Math.Max(0, TotalCycles - CompletedCycles - ActiveAssignedCycles);
        public bool HasActiveWorkers => Workers.Count > 0;
    }

    public sealed class ElnAutoRule
    {
        public int RuleId { get; set; }
        public ElnAutoRuleKind Kind { get; set; }
        public Identifier TargetIdentifier { get; set; }
        public uint RecipeHash { get; set; }
        public int TargetCount { get; set; }
        public int TriggerBelow { get; set; }
        public bool Enabled { get; set; } = true;
    }
}
