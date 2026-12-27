using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;

namespace XenoEnergistics.Automation
{
    public sealed class XeMachineWorker
    {
        public ushort MachineId { get; init; }
        public XeMachineKind MachineKind { get; init; }
        public XeJobState State { get; set; } = XeJobState.Staging;
        public int BatchCycles { get; set; } = 1;
        public float Progress { get; set; }
        public float PeakProgress { get; set; }
        public float CollectGraceTimer { get; set; }
        public int ExpectedStageCount { get; set; }
        public float StageTimer { get; set; }
        public int PendingVirtualSpawns { get; set; }
        public int PendingOutputSpawns { get; set; }
        public float PendingOutputSpawnTimer { get; set; }
        public string StatusKey { get; set; } = "xe.job.staging";
    }

    public sealed class XeAutomationJob
    {
        public int JobId { get; init; }
        public int OrderGroupId { get; init; }
        public List<int> PrerequisiteJobIds { get; } = new List<int>();
        public List<XeMachineWorker> Workers { get; } = new List<XeMachineWorker>();
        public ushort GridId { get; set; }
        public ushort SourceTerminalId { get; set; }
        public XeJobKind Kind { get; init; }
        public XeJobState State { get; set; } = XeJobState.Queued;

        // Craft job fields
        public uint RecipeHash { get; init; }
        public Identifier TargetIdentifier { get; init; }

        // Deconstruct job fields
        public XeItemKey DeconstructKey { get; init; }
        public int BatchSize { get; set; }

        // Shared progress & assignment
        public int TotalCycles { get; init; }
        public int CompletedCycles { get; set; }
        public ushort AssignedMachineId { get; set; }
        public XeMachineKind AssignedMachineKind { get; set; }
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

    public sealed class XeAutoRule
    {
        public int RuleId { get; set; }
        public XeAutoRuleKind Kind { get; set; }
        public Identifier TargetIdentifier { get; set; }
        public uint RecipeHash { get; set; }
        public int TargetCount { get; set; }
        public int TriggerBelow { get; set; }
        public bool Enabled { get; set; } = true;
    }
}
