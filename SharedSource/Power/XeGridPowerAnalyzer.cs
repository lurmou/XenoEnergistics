using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Items.Components;

namespace XenoEnergistics.Power
{
    public readonly struct XeGridPowerBreakdown
    {
        public float GridPowerWatts { get; init; }
        public float GridLoadWatts { get; init; }
        public float GridVoltage { get; init; }
        /// <summary>True upstream generation from Reactors (ship or docked outpost) and modded non-battery generators, traced through active relays.</summary>
        public float UpstreamGeneratorWatts { get; init; }
        /// <summary>Power currently supplied by vanilla PowerContainers (ship batteries / supercapacitors), traced through active relays.</summary>
        public float VanillaBatteryOutputWatts { get; init; }
        /// <summary>Power currently supplied by XE controllers on the grid.</summary>
        public float XeControllerOutputWatts { get; init; }
        public bool HasActiveUpstreamGenerator { get; init; }
    }

    /// <summary>
    /// Single authoritative, allocation-free power-source classifier for Barotrauma GridInfo networks.
    /// Separates real upstream generation (Ship/Outpost Reactors &amp; generators) from vanilla batteries (PowerContainer)
    /// and XE discharge, tracing cycle-safely through PowerTransfer relays (such as vanilla Battery Array switches
    /// or DockingPort shore-power relays).
    /// </summary>
    public static class XeGridPowerAnalyzer
    {
        private const int MaxRelayDepth = 6;
        private static readonly HashSet<int> VisitedGridIds = new();

        /// <summary>
        /// Pure proportional relay attribution helper (exposed for deterministic unit testing).
        /// </summary>
        public static void AttributeRelayFlow(
            float relayOutputWatts,
            float upstreamGenWatts,
            float upstreamBatteryWatts,
            float upstreamXeWatts,
            bool upstreamHasReactorStatic,
            bool upstreamHasBatteryStatic,
            bool upstreamHasXeStatic,
            out float genShareWatts,
            out float batteryShareWatts,
            out float xeShareWatts)
        {
            genShareWatts = 0f;
            batteryShareWatts = 0f;
            xeShareWatts = 0f;

            float safeOut = Math.Max(0f, relayOutputWatts);
            if (safeOut <= 0.01f)
            {
                return;
            }

            float g = Math.Max(0f, upstreamGenWatts);
            float b = Math.Max(0f, upstreamBatteryWatts);
            float x = Math.Max(0f, upstreamXeWatts);
            float sum = g + b + x;

            if (sum > 0.1f)
            {
                genShareWatts = safeOut * (g / sum);
                batteryShareWatts = safeOut * (b / sum);
                xeShareWatts = safeOut * (x / sum);
                return;
            }

            // First-tick fallback when upstream grid was not yet resolved this frame:
            // use static source topology so a battery relay is never misclassified as a reactor.
            if (upstreamHasBatteryStatic && !upstreamHasReactorStatic)
            {
                batteryShareWatts = safeOut;
            }
            else if (upstreamHasXeStatic && !upstreamHasReactorStatic && !upstreamHasBatteryStatic)
            {
                xeShareWatts = safeOut;
            }
            else if (upstreamHasReactorStatic)
            {
                genShareWatts = safeOut;
            }
        }

        public static XeGridPowerBreakdown AnalyzeGrid(GridInfo? rootGrid)
        {
            if (rootGrid == null || !XenoEnergistics.Core.XeRuntime.IsMainThread || Submarine.Unloading)
            {
                return default;
            }

            VisitedGridIds.Clear();
            AnalyzeGridRecursive(
                rootGrid,
                depth: 0,
                out float genW,
                out float batW,
                out float xeW,
                out bool hasActiveGen,
                out _,
                out _,
                out _);

            return new XeGridPowerBreakdown
            {
                GridPowerWatts = Math.Max(0f, rootGrid.Power),
                GridLoadWatts = Math.Max(0f, rootGrid.Load),
                GridVoltage = Math.Max(0f, rootGrid.Voltage),
                UpstreamGeneratorWatts = Math.Max(0f, genW),
                VanillaBatteryOutputWatts = Math.Max(0f, batW),
                XeControllerOutputWatts = Math.Max(0f, xeW),
                HasActiveUpstreamGenerator = hasActiveGen || genW > 10f
            };
        }

        private static void AnalyzeGridRecursive(
            GridInfo grid,
            int depth,
            out float genWatts,
            out float batteryWatts,
            out float xeWatts,
            out bool hasActiveGen,
            out bool hasStaticReactor,
            out bool hasStaticBattery,
            out bool hasStaticXe)
        {
            genWatts = 0f;
            batteryWatts = 0f;
            xeWatts = 0f;
            hasActiveGen = false;
            hasStaticReactor = false;
            hasStaticBattery = false;
            hasStaticXe = false;

            if (grid == null || !VisitedGridIds.Add(grid.ID))
            {
                return;
            }

            bool sawAnyRelayOrBattery = false;
            var conns = grid.Connections;
            if (conns != null)
            {
                for (int i = 0; i < conns.Count; i++)
                {
                    var conn = conns[i];
                    if (conn == null || !conn.IsPower)
                    {
                        continue;
                    }

                    var item = conn.Item;
                    if (item == null || item.Removed || item.ParentInventory != null)
                    {
                        continue;
                    }

                    var comps = item.Components;
                    for (int c = 0; c < comps.Count; c++)
                    {
                        var comp = comps[c];
                        // Single-port <input name="power" maxwires="1" /> XE hosts emit Battery-priority discharge via
                        // sibling XePowerBusEmitterComponent on an input connection (conn.IsOutput == false), so recognize
                        // XeControllerComponent regardless of conn.IsOutput and ignore the emitter helper itself.
                        if (comp is XeControllerComponent xeCtrl)
                        {
                            sawAnyRelayOrBattery = true;
                            if (xeCtrl.IsHealthy && xeCtrl.HubMode != XePowerHubMode.XeOnly)
                            {
                                hasStaticXe = true;
                            }
                            xeWatts += Math.Max(0f, xeCtrl.AppliedDischargeWatts);
                            continue;
                        }
                        if (comp is XePowerBusEmitterComponent)
                        {
                            continue;
                        }
                        if (!conn.IsOutput)
                        {
                            continue;
                        }

                        if (comp is ReactorBase reactorBase)
                        {
                            float outW = Math.Max(0f, -reactorBase.CurrPowerConsumption);
                            if (reactorBase is Reactor r)
                            {
                                if (outW <= 0.1f && r.PowerOn && r.TurbineOutput > 0.5f && r.MaxPowerOutput > 0.1f)
                                {
                                    outW = r.MaxPowerOutput * Math.Clamp(r.TurbineOutput / 100f, 0f, 1f);
                                }
                                if (r.PowerOn && (outW > 1f || r.TurbineOutput > 0.5f))
                                {
                                    hasStaticReactor = true;
                                    hasActiveGen = true;
                                }
                            }
                            else if (outW > 1f)
                            {
                                hasStaticReactor = true;
                                hasActiveGen = true;
                            }

                            genWatts += outW;
                        }
                        else if (comp is PowerContainer pc)
                        {
                            sawAnyRelayOrBattery = true;
                            if (!pc.OutputDisabled && pc.Charge > 0.01f)
                            {
                                hasStaticBattery = true;
                            }
                            batteryWatts += Math.Max(0f, pc.CurrPowerOutput);
                        }
                        else if (comp is PowerTransfer pt)
                        {
                            // Relays / PowerDistributors inherit PowerTransfer and report negative PowerLoad when exporting.
                            float relayOutW = Math.Max(0f, -pt.PowerLoad);
                            var upGrid = XeWirelessPowerGridService.GetPowerIn(pt)?.Grid;
                            if (upGrid != null && !ReferenceEquals(upGrid, grid))
                            {
                                sawAnyRelayOrBattery = true;
                                if (relayOutW > 0.1f && depth < MaxRelayDepth)
                                {
                                    AnalyzeGridRecursive(
                                        upGrid,
                                        depth + 1,
                                        out float upGen,
                                        out float upBat,
                                        out float upXe,
                                        out bool upActiveGen,
                                        out bool upHasReactor,
                                        out bool upHasBat,
                                        out bool upHasXe);

                                    AttributeRelayFlow(
                                        relayOutW,
                                        upGen,
                                        upBat,
                                        upXe,
                                        upHasReactor,
                                        upHasBat,
                                        upHasXe,
                                        out float gShare,
                                        out float bShare,
                                        out float xShare);

                                    genWatts += gShare;
                                    batteryWatts += bShare;
                                    xeWatts += xShare;
                                    if (gShare > 1f && (upActiveGen || upHasReactor))
                                    {
                                        hasActiveGen = true;
                                        hasStaticReactor = true;
                                    }
                                    if (bShare > 1f || upHasBat)
                                    {
                                        hasStaticBattery = true;
                                    }
                                    if (xShare > 1f || upHasXe)
                                    {
                                        hasStaticXe = true;
                                    }
                                }
                            }
                        }
                        else if (comp is Powered otherPowered && otherPowered.CurrPowerConsumption < -0.5f)
                        {
                            // Modded standalone generator inheriting Powered directly
                            float outW = -otherPowered.CurrPowerConsumption;
                            genWatts += outW;
                            hasActiveGen = true;
                            hasStaticReactor = true;
                        }
                    }
                }
            }

            // Fallback for modded custom generators that do not expose negative CurrPowerConsumption:
            // only attribute unaccounted grid power to upstream generation when no batteries/relays could explain it.
            float accounted = genWatts + batteryWatts + xeWatts;
            if (!sawAnyRelayOrBattery && grid.Power > accounted + 10f)
            {
                float extra = grid.Power - accounted;
                genWatts += extra;
                hasActiveGen = true;
                hasStaticReactor = true;
            }
        }
    }
}
