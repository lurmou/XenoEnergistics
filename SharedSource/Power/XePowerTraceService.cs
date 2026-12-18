using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;
using XenoEnergistics.Network;

namespace XenoEnergistics.Power
{
    /// <summary>
    /// On-demand continuous power trace logger (`xe_power_trace [seconds]`).
    /// Zero per-frame overhead when inactive. Samples at 4Hz (0.25s) while active and
    /// tracks per-tick peak/min voltage, junction box overloads, and charge-rate step bounds.
    /// </summary>
    public static class XePowerTraceService
    {
        private const float SampleIntervalSeconds = 0.25f;

        private static bool _active;
        private static int _targetSubId;
        private static float _durationSeconds;
        private static float _elapsedSeconds;
        private static float _sampleAccum;
        private static int _sampleCount;
        private static float _peakVoltage;
        private static float _minVoltage;
        private static int _jbOverloadTicks;
        private static float _maxChargeStepWatts;
        private static float _prevChargeWatts;
        private static bool _hasPrevCharge;
        private static string _logPath = string.Empty;
        private static Action<string, Color>? _finishReply;
        private static readonly StringBuilder Buffer = new(8192);

        public static bool IsActive => _active;

        public static string Start(int submarineId, float durationSeconds, Action<string, Color>? reply = null)
        {
            _active = true;
            _targetSubId = submarineId;
            _durationSeconds = Math.Clamp(durationSeconds, 2f, 180f);
            _elapsedSeconds = 0f;
            _sampleAccum = SampleIntervalSeconds; // emit immediate t=0 sample
            _sampleCount = 0;
            _peakVoltage = 0f;
            _minVoltage = float.MaxValue;
            _jbOverloadTicks = 0;
            _maxChargeStepWatts = 0f;
            _prevChargeWatts = 0f;
            _hasPrevCharge = false;
            _finishReply = reply;
            Buffer.Clear();

            string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Buffer.AppendLine($"=== XE POWER TRACE START [{ts}] sub={submarineId} duration={_durationSeconds:0.0}s ===");
            Buffer.AppendLine("t_sec | GridV | GridP_W | GridL_W | GenW | ShipBatW | WirelessW | AssistW | ReqChgW | ActChgW | DisW | PoolPct | JbOverloads");

            _logPath = ResolveTraceLogPath();
            return _logPath;
        }

        public static void Stop(Action<string, Color>? reply = null)
        {
            if (!_active)
            {
                reply?.Invoke("[XE] xe_power_trace is not currently running.", Color.Yellow);
                return;
            }
            Finish(reply ?? _finishReply);
        }

        public static void Tick(float deltaTime)
        {
            if (!_active) { return; }

            float dt = Math.Max(0f, deltaTime);
            _elapsedSeconds += dt;
            _sampleAccum += dt;

            var ctrl = FindTargetController(_targetSubId);
            int subId = ctrl?.Item?.Submarine?.ID ?? _targetSubId;

            GridInfo? grid = ctrl?.PowerInConn?.Grid ?? ctrl?.PowerBusConn?.Grid;
            float v = grid?.Voltage ?? 0f;
            if (grid != null)
            {
                if (v > _peakVoltage) { _peakVoltage = v; }
                if (v < _minVoltage) { _minVoltage = v; }
            }

            if (ctrl != null)
            {
                float curChg = ctrl.DesiredChargeWatts;
                if (_hasPrevCharge)
                {
                    float step = Math.Abs(curChg - _prevChargeWatts);
                    if (step > _maxChargeStepWatts) { _maxChargeStepWatts = step; }
                }
                _prevChargeWatts = curChg;
                _hasPrevCharge = true;
            }

            int overloadedNow = CountOverloadedJunctionBoxes(subId);
            if (overloadedNow > 0)
            {
                _jbOverloadTicks++;
            }

            if (_sampleAccum >= SampleIntervalSeconds)
            {
                _sampleAccum -= SampleIntervalSeconds;
                AppendSampleRow(subId, ctrl, grid, overloadedNow);
            }

            if (_elapsedSeconds >= _durationSeconds)
            {
                Finish(_finishReply);
            }
        }

        private static void AppendSampleRow(int subId, XeControllerComponent? ctrl, GridInfo? grid, int overloadedNow)
        {
            var breakdown = grid != null ? XeGridPowerAnalyzer.AnalyzeGrid(grid) : default;
            var pool = XeEnergyPoolService.GetSnapshot(subId);
            var wp = XeWirelessPowerGridService.GetSnapshot(subId);

            float reqChg = ctrl?.DesiredChargeWatts ?? 0f;
            float actChg = ctrl?.AppliedChargeWatts ?? 0f;
            float disW = ctrl?.AppliedDischargeWatts ?? 0f;
            float assistW = ctrl?.InternalWirelessAssistWatts ?? 0f;

            Buffer.AppendLine(
                $"{_elapsedSeconds,5:0.00} | {breakdown.GridVoltage,5:0.00} | {breakdown.GridPowerWatts,7:0.0} | {breakdown.GridLoadWatts,7:0.0} | " +
                $"{breakdown.UpstreamGeneratorWatts,6:0.0} | {breakdown.VanillaBatteryOutputWatts,8:0.0} | {wp.TotalDemandWatts,9:0.0} | " +
                $"{assistW,7:0.0} | {reqChg,7:0.0} | {actChg,7:0.0} | {disW,6:0.0} | {pool.ChargeRatio * 100f,6:0.0}% | {overloadedNow}");
            _sampleCount++;
        }

        private static void Finish(Action<string, Color>? reply)
        {
            _active = false;
            float minV = _minVoltage == float.MaxValue ? 0f : _minVoltage;
            string summary =
                $"=== XE POWER TRACE END samples={_sampleCount} PeakV={_peakVoltage:0.00}V MinV={minV:0.00}V MaxChgStep={_maxChargeStepWatts:0.0}W/tick JbOverloadTicks={_jbOverloadTicks} ===";
            Buffer.AppendLine(summary);

            try
            {
                string? dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); }
                File.AppendAllText(_logPath, Buffer.ToString() + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Ignore disk IO failure
            }

            reply?.Invoke($"[XE] {summary} -> {_logPath}", _jbOverloadTicks == 0 ? Color.LightGreen : Color.Orange);
            Buffer.Clear();
            _finishReply = null;
        }

        private static XeControllerComponent? FindTargetController(int subId)
        {
            var ctrls = XeNodeRegistry.GetControllers();
            for (int i = 0; i < ctrls.Count; i++)
            {
                var c = ctrls[i];
                if (c == null || c.Removed || c.ParentInventory != null) { continue; }
                if (subId != 0 && c.Submarine?.ID != subId) { continue; }
                if (c.GetComponent<XeControllerComponent>() is { } comp)
                {
                    return comp;
                }
            }
            return null;
        }

        private static int CountOverloadedJunctionBoxes(int subId)
        {
            if (Item.ItemList == null) { return 0; }
            int count = 0;
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it == null || it.Removed || it.ParentInventory != null) { continue; }
                if (subId != 0 && it.Submarine?.ID != subId) { continue; }
                if (it.GetComponent<PowerTransfer>() is { } pt && pt.CanBeOverloaded && pt.Overload)
                {
                    count++;
                }
            }
            return count;
        }

        private static string ResolveTraceLogPath()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Daedalic Entertainment GmbH",
                    "Barotrauma",
                    "ModData",
                    "XenoEnergistics");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "power_trace.log");
            }
            catch
            {
                return Path.Combine(Directory.GetCurrentDirectory(), "xe_power_trace.log");
            }
        }

        public static void Reset()
        {
            _active = false;
            _finishReply = null;
            Buffer.Clear();
        }
    }
}
