using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Display;

namespace XenoEnergistics.Core
{
    public enum XeFloodMode
    {
        Mixed = 0,
        Bulk = 1,
        Weapons = 2
    }

    public readonly struct XeFloodConfig
    {
        public int ItemsPerSecond { get; init; }
        public XeFloodMode Mode { get; init; }
        public float DurationSeconds { get; init; }
        public int ExtractPerSecond { get; init; }
        public float IntervalSeconds { get; init; }
        public int Seed { get; init; }

        public static bool TryParseStartArgs(string[]? args, int startIndex, out XeFloodConfig config, out string error)
        {
            int rate = 20;
            XeFloodMode mode = XeFloodMode.Mixed;
            float duration = 0f;
            int extract = 0;
            float interval = 0.25f;
            int seed = Environment.TickCount;

            int positionalIdx = 0;
            if (args != null)
            {
                for (int i = startIndex; i < args.Length; i++)
                {
                    string token = (args[i] ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(token)) { continue; }

                    int eq = token.IndexOf('=');
                    if (eq > 0 && eq < token.Length - 1)
                    {
                        string key = token[..eq].Trim().ToLowerInvariant();
                        string val = token[(eq + 1)..].Trim();
                        switch (key)
                        {
                            case "rate":
                            case "count":
                            case "n":
                            case "rps":
                                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out rate))
                                {
                                    config = default;
                                    error = $"Invalid rate '{val}' (expected integer 1..5000).";
                                    return false;
                                }
                                break;
                            case "mode":
                            case "type":
                                if (!TryParseMode(val, out mode))
                                {
                                    config = default;
                                    error = $"Invalid mode '{val}' (expected mixed|bulk|weapons).";
                                    return false;
                                }
                                break;
                            case "duration":
                            case "dur":
                            case "sec":
                            case "seconds":
                                if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out duration))
                                {
                                    config = default;
                                    error = $"Invalid duration '{val}' (expected seconds >= 0).";
                                    return false;
                                }
                                break;
                            case "extract":
                            case "read":
                                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out extract))
                                {
                                    config = default;
                                    error = $"Invalid extract rate '{val}' (expected integer 0..2000).";
                                    return false;
                                }
                                break;
                            case "interval":
                            case "step":
                                if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out interval))
                                {
                                    config = default;
                                    error = $"Invalid interval '{val}' (expected 0.1..10.0 seconds).";
                                    return false;
                                }
                                break;
                            case "seed":
                                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out seed))
                                {
                                    config = default;
                                    error = $"Invalid seed '{val}'.";
                                    return false;
                                }
                                break;
                            default:
                                config = default;
                                error = $"Unknown parameter '{key}'. Use rate=, mode=, duration=, extract=, interval=, seed=.";
                                return false;
                        }
                        continue;
                    }

                    // Positional arguments: [rate] [mode] [durationSec] [extractPerSec]
                    if (positionalIdx == 0 && int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int posRate))
                    {
                        rate = posRate;
                        positionalIdx++;
                    }
                    else if (TryParseMode(token, out var posMode))
                    {
                        mode = posMode;
                        positionalIdx = Math.Max(positionalIdx + 1, 2);
                    }
                    else if (positionalIdx <= 2 && float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float posDur))
                    {
                        duration = posDur;
                        positionalIdx = 3;
                    }
                    else if (positionalIdx == 3 && int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int posExt))
                    {
                        extract = posExt;
                        positionalIdx = 4;
                    }
                    else
                    {
                        config = default;
                        error = $"Unrecognized argument '{token}'. Usage: xe_flood start [countPerSec=20] [mixed|bulk|weapons] [durationSec=0] [extract=0]";
                        return false;
                    }
                }
            }

            config = new XeFloodConfig
            {
                ItemsPerSecond = Math.Clamp(rate, 1, 5000),
                Mode = mode,
                DurationSeconds = Math.Max(0f, duration),
                ExtractPerSecond = Math.Clamp(extract, 0, 2000),
                IntervalSeconds = Math.Clamp(interval, 0.05f, 10.0f),
                Seed = seed
            };
            error = string.Empty;
            return true;
        }

        public static bool TryParseMode(string raw, out XeFloodMode mode)
        {
            switch ((raw ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "mixed":
                case "mix":
                case "all":
                    mode = XeFloodMode.Mixed;
                    return true;
                case "bulk":
                case "mat":
                case "mats":
                case "l1":
                    mode = XeFloodMode.Bulk;
                    return true;
                case "weapons":
                case "weapon":
                case "gear":
                case "vault":
                case "l2":
                    mode = XeFloodMode.Weapons;
                    return true;
                default:
                    mode = XeFloodMode.Mixed;
                    return false;
            }
        }
    }

    /// <summary>
    /// Bounded-memory latency sampler tracking count, average, max, P50, P95, and P99 in milliseconds.
    /// </summary>
    public sealed class XeLatencyStats
    {
        private readonly double[] _ring;
        private int _ringCursor;
        private int _ringFilled;

        public long Count { get; private set; }
        public double TotalMs { get; private set; }
        public double MaxMs { get; private set; }
        public double AvgMs => Count > 0 ? TotalMs / Count : 0.0;

        public XeLatencyStats(int capacity = 2048)
        {
            _ring = new double[Math.Max(32, capacity)];
        }

        public void Record(double ms)
        {
            double safe = ms < 0.0 ? 0.0 : ms;
            Count++;
            TotalMs += safe;
            if (safe > MaxMs) { MaxMs = safe; }

            _ring[_ringCursor] = safe;
            _ringCursor = (_ringCursor + 1) % _ring.Length;
            if (_ringFilled < _ring.Length) { _ringFilled++; }
        }

        public double Percentile(double p)
        {
            if (_ringFilled == 0) { return 0.0; }
            double[] copy = new double[_ringFilled];
            Array.Copy(_ring, copy, _ringFilled);
            Array.Sort(copy);
            double clamped = Math.Clamp(p, 0.0, 1.0);
            int idx = (int)Math.Ceiling(clamped * copy.Length) - 1;
            idx = Math.Clamp(idx, 0, copy.Length - 1);
            return copy[idx];
        }

        public void Reset()
        {
            Count = 0;
            TotalMs = 0.0;
            MaxMs = 0.0;
            _ringCursor = 0;
            _ringFilled = 0;
        }
    }

    /// <summary>
    /// Real-time engine frame interval, server TPS, XE tick cost, and stutter/hitch detector.
    /// </summary>
    public sealed class XeStutterMonitor
    {
        public const double FrameWarnMs = 20.0;
        public const double FrameHitchMs = 33.3;
        public const double FrameSevereMs = 50.0;
        public const double XeBudgetMs = 4.0;

        private readonly XeLatencyStats _frameStats = new(2048);
        private readonly XeLatencyStats _xeTickStats = new(2048);

        public int FrameCount { get; private set; }
        public int HitchOver20Ms { get; private set; }
        public int HitchOver33Ms { get; private set; }
        public int HitchOver50Ms { get; private set; }
        public int XeOver4Ms { get; private set; }

        public double AvgFrameMs => _frameStats.AvgMs;
        public double P95FrameMs => _frameStats.Percentile(0.95);
        public double MaxFrameMs => _frameStats.MaxMs;
        public double EstimatedTps => AvgFrameMs > 0.001 ? 1000.0 / AvgFrameMs : 0.0;

        public double AvgXeTickMs => _xeTickStats.AvgMs;
        public double P95XeTickMs => _xeTickStats.Percentile(0.95);
        public double MaxXeTickMs => _xeTickStats.MaxMs;

        public void RecordFrame(double wallFrameMs, double xeTickMs)
        {
            FrameCount++;
            _frameStats.Record(wallFrameMs);
            _xeTickStats.Record(xeTickMs);

            if (wallFrameMs > FrameWarnMs) { HitchOver20Ms++; }
            if (wallFrameMs > FrameHitchMs) { HitchOver33Ms++; }
            if (wallFrameMs > FrameSevereMs) { HitchOver50Ms++; }
            if (xeTickMs > XeBudgetMs) { XeOver4Ms++; }
        }

        public void Reset()
        {
            FrameCount = 0;
            HitchOver20Ms = 0;
            HitchOver33Ms = 0;
            HitchOver50Ms = 0;
            XeOver4Ms = 0;
            _frameStats.Reset();
            _xeTickStats.Reset();
        }
    }

    /// <summary>
    /// Live continuous stress-test injector and standalone Bulk (L1) / Loaded Weapons (L2) I/O benchmark service.
    /// Zero overhead when inactive (single static boolean check in XeRuntime.OnPostUpdate).
    /// </summary>
    public static class XeStressFloodService
    {
        private static readonly string[] BulkPrefabIds =
        {
            "steel", "copper", "aluminium", "plastic", "lead", "silicon", "tin", "zinc",
            "iron", "carbon", "phosphorus", "lithium", "magnesium", "titanium",
            "titaniumaluminiumalloy", "rubber", "organicfiber", "ethanol", "chlorine", "sodium"
        };

        // Direct-loaded weapons & stateful equipment without async OnSpawn magazine bullet queues
        // (vanilla smgmagazine/assaultriflemagazine enqueue rounds into Entity.Spawner on spawn, which
        // would spill onto the floor if the parent item is absorbed into virtual storage on the same tick).
        private static readonly (string WeaponId, string? ChildId, int ChildCount)[] WeaponLoadouts =
        {
            ("shotgun", "shotgunshell", 4),
            ("revolver", "revolverround", 4),
            ("stungun", "stungundart", 1),
            ("harpoongun", "spear", 2),
            ("grenadelauncher", "40mmgrenade", 2),
            ("weldingtool", "weldingfueltank", 1),
            ("plasmacutter", "oxygentank", 1),
            ("divingsuit", "oxygentank", 1),
            ("idcard", null, 0),
            ("batterycell", null, 0)
        };

        private static bool _active;
        private static XeFloodConfig _config;
        private static ushort _targetGridId;
        private static ushort _targetTerminalId;
        private static Action<string, Color>? _reporter;
        private static Random _rng = new(1337);
        private static double _elapsedSeconds;
        private static double _injectAccumSeconds;
        private static double _reportAccumSeconds;
        private static double _fractionalItemsCarry;
        private static double _fractionalExtractCarry;
        private static long _lastFrameTimestamp;
        private static long _startGcBytes;

        private static long _totalInserted;
        private static long _totalBulkInserted;
        private static long _totalWeaponInserted;
        private static long _totalRejected;
        private static long _totalExtracted;
        private static long _windowInserted;
        private static long _windowRejected;
        private static long _windowExtracted;

        private static readonly XeLatencyStats _insertLatency = new(4096);
        private static readonly XeLatencyStats _extractLatency = new(2048);
        private static readonly XeStutterMonitor _stutter = new();
        private static readonly List<XeItemKey> _recentKeys = new(128);

        public static bool IsActive => _active;

        public static void Reset()
        {
            _active = false;
            _targetGridId = 0;
            _targetTerminalId = 0;
            _reporter = null;
            _elapsedSeconds = 0.0;
            _injectAccumSeconds = 0.0;
            _reportAccumSeconds = 0.0;
            _fractionalItemsCarry = 0.0;
            _fractionalExtractCarry = 0.0;
            _lastFrameTimestamp = 0;
            _totalInserted = 0;
            _totalBulkInserted = 0;
            _totalWeaponInserted = 0;
            _totalRejected = 0;
            _totalExtracted = 0;
            _windowInserted = 0;
            _windowRejected = 0;
            _windowExtracted = 0;
            _insertLatency.Reset();
            _extractLatency.Reset();
            _stutter.Reset();
            _recentKeys.Clear();
        }

        public static void HandleCommand(string[] args, Character? actor, Action<string, Color> reply)
        {
            string subCmd = (args != null && args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
                ? args[0].Trim().ToLowerInvariant()
                : "status";

            if (subCmd == "help" || subCmd == "-h" || subCmd == "--help")
            {
                PrintUsage(reply);
                return;
            }

            if (subCmd == "stop" || subCmd == "off")
            {
                if (!_active)
                {
                    reply("[XE_FLOOD] Not currently running.", Color.Yellow);
                    return;
                }
                StopInternal(reply, "STOPPED");
                return;
            }

            if (subCmd == "status")
            {
                PrintStatus(reply);
                return;
            }

            if (subCmd == "bench" || subCmd == "benchmark")
            {
                int bulkCount = 500;
                int weaponCount = 100;
                if (args != null && args.Length >= 2 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int bc))
                {
                    bulkCount = Math.Clamp(bc, 10, 10000);
                }
                if (args != null && args.Length >= 3 && int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int wc))
                {
                    weaponCount = Math.Clamp(wc, 5, 2000);
                }
                RunStandaloneBenchmark(actor, bulkCount, weaponCount, reply);
                return;
            }

            int parseStart = subCmd == "start" || subCmd == "on" ? 1 : 0;
            if (!XeFloodConfig.TryParseStartArgs(args, parseStart, out var cfg, out string err))
            {
                reply($"[XE_FLOOD] {err}", Color.OrangeRed);
                PrintUsage(reply);
                return;
            }

            StartFlood(cfg, actor, reply);
        }

        private static void PrintUsage(Action<string, Color> reply)
        {
            reply("[XE_FLOOD] Usage:", Color.Cyan);
            reply("  xe_flood start [rate=20] [mixed|bulk|weapons] [durationSec=0] [extract=0] [interval=1.0]", Color.LightGray);
            reply("  xe_flood start rate=100 mode=weapons duration=15 extract=20", Color.LightGray);
            reply("  xe_flood bench [bulkCount=500] [weaponCount=100]   (independent Bulk L1 & Weapons L2 I/O + stutter test)", Color.LightGray);
            reply("  xe_flood status | xe_flood stop", Color.LightGray);
        }

        private static bool TryResolveOnlineGrid(Character? actor, out XeGridSnapshot? grid, out Item? terminalItem)
        {
            grid = null;
            terminalItem = null;
            var net = XeServices.Network;
            if (net == null) { return false; }

            net.FlushTopologyIfDirty();
            Submarine? prefSub = actor?.Submarine ?? GameMain.GameSession?.Submarine ?? Submarine.MainSub;
            var allGrids = net.GetAllGrids();
            XeGridSnapshot? fallback = null;

            for (int i = 0; i < allGrids.Count; i++)
            {
                var g = allGrids[i];
                if (!g.IsOnline) { continue; }
                ushort termId = g.ControllerId != 0
                    ? g.ControllerId
                    : (g.OnlineControllerIds.Count > 0 ? g.OnlineControllerIds[0] : (ushort)0);
                var tItem = termId != 0 ? Entity.FindEntityByID(termId) as Item : null;
                if (tItem != null && !tItem.Removed)
                {
                    if (prefSub == null || tItem.Submarine == prefSub)
                    {
                        grid = g;
                        terminalItem = tItem;
                        return true;
                    }
                    fallback ??= g;
                }
            }

            if (fallback != null)
            {
                ushort tid = fallback.ControllerId != 0
                    ? fallback.ControllerId
                    : (fallback.OnlineControllerIds.Count > 0 ? fallback.OnlineControllerIds[0] : (ushort)0);
                grid = fallback;
                terminalItem = tid != 0 ? Entity.FindEntityByID(tid) as Item : null;
                return terminalItem != null;
            }
            return false;
        }

        private static void StartFlood(XeFloodConfig cfg, Character? actor, Action<string, Color> reply)
        {
            if (!TryResolveOnlineGrid(actor, out var grid, out var termItem) || grid == null || termItem == null)
            {
                reply("[XE_FLOOD] FAIL No online XE Host Terminal grid found. Run 'xe_quick' / 'xe_kit' or wire a terminal first.", Color.OrangeRed);
                return;
            }

            Reset();
            _active = true;
            _config = cfg;
            _targetGridId = grid.GridId;
            _targetTerminalId = termItem.ID;
            _reporter = reply;
            _rng = new Random(cfg.Seed);
            _lastFrameTimestamp = Stopwatch.GetTimestamp();
            _startGcBytes = GC.GetTotalMemory(false);

            reply(
                $"[XE_FLOOD] STARTED grid={_targetGridId} term={_targetTerminalId} rate={cfg.ItemsPerSecond}/s mode={cfg.Mode} duration={(cfg.DurationSeconds <= 0f ? "manual" : $"{cfg.DurationSeconds:0.#}s")} extract={cfg.ExtractPerSecond}/s interval={cfg.IntervalSeconds:0.##}s",
                Color.LimeGreen);
        }

        public static void RecordEngineFrame(double xeTickMs)
        {
            if (!_active) { return; }
            long now = Stopwatch.GetTimestamp();
            if (_lastFrameTimestamp > 0)
            {
                double frameMs = (now - _lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
                if (frameMs > 0.0 && frameMs < 10000.0)
                {
                    _stutter.RecordFrame(frameMs, xeTickMs);
                }
            }
            _lastFrameTimestamp = now;
        }

        public static void Tick(float deltaTime)
        {
            if (!_active) { return; }
            float dt = Math.Clamp(deltaTime, 0f, 0.25f);
            _elapsedSeconds += dt;
            _injectAccumSeconds += dt;
            _reportAccumSeconds += dt;

            if (_injectAccumSeconds >= _config.IntervalSeconds)
            {
                int batches = 0;
                while (_injectAccumSeconds >= _config.IntervalSeconds && batches < 4)
                {
                    _injectAccumSeconds -= _config.IntervalSeconds;
                    batches++;
                    RunInjectionStep(_config.IntervalSeconds);
                }
            }

            if (_config.DurationSeconds > 0f && _elapsedSeconds >= _config.DurationSeconds)
            {
                StopInternal(_reporter, "COMPLETED");
                return;
            }

            if (_reportAccumSeconds >= 2.0)
            {
                double winSec = _reportAccumSeconds;
                _reportAccumSeconds = 0.0;
                double winRate = winSec > 0.01 ? _windowInserted / winSec : 0.0;
                _reporter?.Invoke(
                    $"[XE_FLOOD] t={_elapsedSeconds:0.0}s +{winRate:0.0}/s (in={_totalInserted} bulk={_totalBulkInserted} wpn={_totalWeaponInserted} rej={_totalRejected} ext={_totalExtracted}) " +
                    $"ioMs(avg={_insertLatency.AvgMs:0.00} p95={_insertLatency.Percentile(0.95):0.00} max={_insertLatency.MaxMs:0.00}) " +
                    $"tps={_stutter.EstimatedTps:0.0} frameMs(avg={_stutter.AvgFrameMs:0.0} max={_stutter.MaxFrameMs:0.0}) xeMs(avg={_stutter.AvgXeTickMs:0.00} max={_stutter.MaxXeTickMs:0.00}) " +
                    $"hitch(>20={_stutter.HitchOver20Ms} >33={_stutter.HitchOver33Ms} >50={_stutter.HitchOver50Ms})",
                    Color.Cyan);
                _windowInserted = 0;
                _windowRejected = 0;
                _windowExtracted = 0;
            }
        }

        private static void RunInjectionStep(float stepSeconds)
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null || storage == null)
            {
                StopInternal(_reporter, "ABORTED_NO_SERVICES");
                return;
            }

            var grid = net.GetGridById(_targetGridId);
            if (grid == null || !grid.IsOnline)
            {
                if (!TryResolveOnlineGrid(null, out grid, out var fallbackTerm) || grid == null || fallbackTerm == null)
                {
                    StopInternal(_reporter, "ABORTED_GRID_OFFLINE");
                    return;
                }
                _targetGridId = grid.GridId;
                _targetTerminalId = fallbackTerm.ID;
            }

            var termItem = Entity.FindEntityByID(_targetTerminalId) as Item;
            Submarine? sub = termItem?.Submarine ?? Submarine.MainSub;
            Vector2 worldPos = termItem?.WorldPosition ?? (sub?.WorldPosition ?? Vector2.Zero);

            _fractionalItemsCarry += _config.ItemsPerSecond * stepSeconds;
            int toInsert = (int)Math.Floor(_fractionalItemsCarry);
            _fractionalItemsCarry -= toInsert;

            for (int i = 0; i < toInsert; i++)
            {
                bool spawnWeapon = _config.Mode switch
                {
                    XeFloodMode.Bulk => false,
                    XeFloodMode.Weapons => true,
                    _ => _rng.Next(4) == 0 // 25% weapons/stateful, 75% bulk
                };

                Item? created = spawnWeapon
                    ? CreateRandomWeaponItem(sub, worldPos, _rng, out _)
                    : CreateRandomBulkItem(sub, worldPos, _rng);
                if (created == null) { continue; }

                var key = XenoEnergistics.Storage.XeItemVariantHelper.BuildItemKey(created, out _);
                long t0 = Stopwatch.GetTimestamp();
                bool ok = storage.TryDepositMachineOutput(_targetGridId, created, out _);
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                _insertLatency.Record(ms);

                if (ok)
                {
                    _totalInserted++;
                    _windowInserted++;
                    if (spawnWeapon) { _totalWeaponInserted++; }
                    else { _totalBulkInserted++; }
                    TrackRecentKey(key);
                    SyncPhysicalCabinetSurvivorInMp(created);
                }
                else
                {
                    _totalRejected++;
                    _windowRejected++;
                    DisposeTempItemCleanly(created, wasNetworked: false);
                }
            }

            if (_config.ExtractPerSecond > 0 && _recentKeys.Count > 0)
            {
                _fractionalExtractCarry += _config.ExtractPerSecond * stepSeconds;
                int toExtract = (int)Math.Floor(_fractionalExtractCarry);
                _fractionalExtractCarry -= toExtract;

                for (int e = 0; e < toExtract && _recentKeys.Count > 0; e++)
                {
                    int idx = _rng.Next(_recentKeys.Count);
                    var key = _recentKeys[idx];
                    long t0 = Stopwatch.GetTimestamp();
                    bool ok = storage.TryExtractOneForBenchmark(_targetGridId, key, sub, worldPos, out var extracted, out bool fromVault);
                    double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                    if (ok && extracted != null)
                    {
                        _extractLatency.Record(ms);
                        _totalExtracted++;
                        _windowExtracted++;
                        DisposeTempItemCleanly(extracted, wasNetworked: fromVault);
                    }
                    else
                    {
                        _recentKeys.RemoveAt(idx);
                    }
                }
            }

            storage.FlushTick(0.05f);
        }

        private static void StopInternal(Action<string, Color>? reply, string statusTag)
        {
            _active = false;
            double secs = Math.Max(0.001, _elapsedSeconds);
            double avgThroughput = _totalInserted / secs;
            long gcDeltaKb = (GC.GetTotalMemory(false) - _startGcBytes) / 1024;
            var cap = _targetGridId != 0 && XeServices.Storage != null
                ? XeServices.Storage.GetGridCapacity(_targetGridId)
                : default;

            reply?.Invoke(
                $"[XE_FLOOD] {statusTag} elapsed={secs:0.00}s mode={_config.Mode} inserted={_totalInserted} (bulk={_totalBulkInserted}, wpn={_totalWeaponInserted}) rej={_totalRejected} ext={_totalExtracted} " +
                $"rate={avgThroughput:0.0}/s bytes={cap.UsedBytes}/{cap.TotalBytes} " +
                $"insertMs(avg={_insertLatency.AvgMs:0.000} p95={_insertLatency.Percentile(0.95):0.000} max={_insertLatency.MaxMs:0.000}) " +
                $"extractMs(avg={_extractLatency.AvgMs:0.000} p95={_extractLatency.Percentile(0.95):0.000} max={_extractLatency.MaxMs:0.000}) " +
                $"frames={_stutter.FrameCount} tps={_stutter.EstimatedTps:0.0} frameMs(avg={_stutter.AvgFrameMs:0.00} p95={_stutter.P95FrameMs:0.00} max={_stutter.MaxFrameMs:0.00}) " +
                $"xeTickMs(avg={_stutter.AvgXeTickMs:0.000} p95={_stutter.P95XeTickMs:0.000} max={_stutter.MaxXeTickMs:0.000}) " +
                $"hitch(>20ms={_stutter.HitchOver20Ms}, >33.3ms={_stutter.HitchOver33Ms}, >50ms={_stutter.HitchOver50Ms}, xe>4ms={_stutter.XeOver4Ms}) gcDeltaKB={gcDeltaKb}",
                Color.LimeGreen);
        }

        private static void PrintStatus(Action<string, Color> reply)
        {
            if (!_active)
            {
                reply(
                    $"[XE_FLOOD] IDLE (last run: in={_totalInserted} bulk={_totalBulkInserted} wpn={_totalWeaponInserted} rej={_totalRejected} ext={_totalExtracted}, " +
                    $"insertAvg={_insertLatency.AvgMs:0.000}ms p95={_insertLatency.Percentile(0.95):0.000}ms, frames={_stutter.FrameCount} hitch>33={_stutter.HitchOver33Ms})",
                    Color.Cyan);
                return;
            }

            double secs = Math.Max(0.001, _elapsedSeconds);
            reply(
                $"[XE_FLOOD] RUNNING t={secs:0.1}s grid={_targetGridId} rate={_config.ItemsPerSecond}/s mode={_config.Mode} " +
                $"in={_totalInserted} ({_totalInserted / secs:0.1}/s) bulk={_totalBulkInserted} wpn={_totalWeaponInserted} rej={_totalRejected} ext={_totalExtracted} " +
                $"ioMs(avg={_insertLatency.AvgMs:0.000} p95={_insertLatency.Percentile(0.95):0.000} max={_insertLatency.MaxMs:0.000}) " +
                $"tps={_stutter.EstimatedTps:0.0} xeTickMs(avg={_stutter.AvgXeTickMs:0.000} max={_stutter.MaxXeTickMs:0.000}) hitch(>20={_stutter.HitchOver20Ms} >33={_stutter.HitchOver33Ms} >50={_stutter.HitchOver50Ms})",
                Color.LightGreen);
        }

        /// <summary>
        /// Runs independent Bulk (L1) and Unique Loaded Weapons (L2 Vault) read/write I/O throughput,
        /// latency (avg/P95/max), conservation, and 60-tick stutter benchmarks on the active server grid.
        /// </summary>
        private static void RunStandaloneBenchmark(Character? actor, int bulkCount, int weaponCount, Action<string, Color> reply)
        {
            var net = XeServices.Network;
            var storage = XeServices.Storage;
            if (net == null || storage == null)
            {
                reply("[XE_FLOOD] BENCH_FAIL XE services unavailable.", Color.OrangeRed);
                return;
            }

            if (!TryResolveOnlineGrid(actor, out var grid, out var termItem) || grid == null || termItem == null)
            {
                reply("[XE_FLOOD] BENCH_FAIL No online XE Host Terminal grid found.", Color.OrangeRed);
                return;
            }

            Submarine? sub = termItem.Submarine ?? Submarine.MainSub;
            Vector2 pos = termItem.WorldPosition;
            var rng = new Random(20261217);
            long gcStart = GC.GetTotalMemory(false);

            // --- Phase 1: Bulk Stackable Materials (L1) Write + Read Benchmark ---
            var bulkInLat = new XeLatencyStats(Math.Max(256, bulkCount));
            var bulkOutLat = new XeLatencyStats(Math.Max(256, bulkCount));
            var bulkInsertedKeys = new List<XeItemKey>(bulkCount);
            int bulkInOk = 0;
            int bulkInRej = 0;

            var swBulkIn = Stopwatch.StartNew();
            for (int i = 0; i < bulkCount; i++)
            {
                var item = CreateRandomBulkItem(sub, pos, rng);
                if (item == null) { continue; }
                var key = new XeItemKey(item.Prefab.Identifier, item.Quality);

                long t0 = Stopwatch.GetTimestamp();
                bool ok = storage.TryDepositMachineOutput(grid.GridId, item, out _);
                bulkInLat.Record((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);

                if (ok)
                {
                    bulkInOk++;
                    bulkInsertedKeys.Add(key);
                }
                else
                {
                    bulkInRej++;
                    DisposeTempItemCleanly(item, wasNetworked: false);
                }
            }
            storage.FlushTick(0.05f);
            swBulkIn.Stop();

            int bulkOutOk = 0;
            var swBulkOut = Stopwatch.StartNew();
            for (int i = 0; i < bulkInsertedKeys.Count; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                bool ok = storage.TryExtractOneForBenchmark(grid.GridId, bulkInsertedKeys[i], sub, pos, out var extracted, out bool fromVault);
                bulkOutLat.Record((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
                if (ok && extracted != null)
                {
                    bulkOutOk++;
                    DisposeTempItemCleanly(extracted, wasNetworked: fromVault);
                }
            }
            storage.FlushTick(0.05f);
            swBulkOut.Stop();

            // --- Phase 2: Unique Loaded Weapons & Stateful Gear (L2 Vault) Write + Read + Conservation Benchmark ---
            var wpnInLat = new XeLatencyStats(Math.Max(128, weaponCount));
            var wpnOutLat = new XeLatencyStats(Math.Max(128, weaponCount));
            var wpnInserted = new List<(XeItemKey Key, int ExpectedSubs)>(weaponCount);
            int wpnInOk = 0;
            int wpnInRej = 0;

            var swWpnIn = Stopwatch.StartNew();
            for (int i = 0; i < weaponCount; i++)
            {
                var item = CreateRandomWeaponItem(sub, pos, rng, out int expectedSubs);
                if (item == null) { continue; }
                var key = XenoEnergistics.Storage.XeItemVariantHelper.BuildItemKey(item, out _);

                long t0 = Stopwatch.GetTimestamp();
                bool ok = storage.TryDepositMachineOutput(grid.GridId, item, out _);
                wpnInLat.Record((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);

                if (ok)
                {
                    wpnInOk++;
                    wpnInserted.Add((key, expectedSubs));
                }
                else
                {
                    wpnInRej++;
                    DisposeTempItemCleanly(item, wasNetworked: false);
                }
            }
            storage.FlushTick(0.05f);
            swWpnIn.Stop();

            int wpnOutOk = 0;
            int wpnVaultRestored = 0;
            int wpnSubItemVerified = 0;
            int wpnSubItemMismatch = 0;
            var swWpnOut = Stopwatch.StartNew();
            for (int i = 0; i < wpnInserted.Count; i++)
            {
                var (key, expectedSubs) = wpnInserted[i];
                long t0 = Stopwatch.GetTimestamp();
                bool ok = storage.TryExtractOneForBenchmark(grid.GridId, key, sub, pos, out var extracted, out bool fromVault);
                wpnOutLat.Record((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
                if (ok && extracted != null)
                {
                    wpnOutOk++;
                    if (fromVault) { wpnVaultRestored++; }
                    int actualSubs = CountSubItems(extracted);
                    if (expectedSubs > 0)
                    {
                        if (actualSubs >= expectedSubs) { wpnSubItemVerified++; }
                        else { wpnSubItemMismatch++; }
                    }
                    DisposeTempItemCleanly(extracted, wasNetworked: fromVault);
                }
            }
            storage.FlushTick(0.05f);
            swWpnOut.Stop();

            // --- Phase 3: 60-Tick Engine Loop & Telemetry Stutter Detection ---
            var tickStats = new XeLatencyStats(128);
            int tickOver4Ms = 0;
            int tickOver16Ms = 0;
            for (int f = 0; f < 60; f++)
            {
                long t0 = Stopwatch.GetTimestamp();
                net.TickTopology(1f / 60f);
                XeDisplayTelemetryService.Tick(1f / 60f);
                storage.FlushTick(1f / 60f);
                XeServices.Automation?.FlushTick(1f / 60f);
                double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                tickStats.Record(ms);
                if (ms > 4.0) { tickOver4Ms++; }
                if (ms > 16.7) { tickOver16Ms++; }
            }

            long tSnap0 = Stopwatch.GetTimestamp();
            var snap = XeDisplayTelemetryService.BuildSnapshotForSubmarine(sub, new[] { "steel", "copper", "smg", "oxygentank" });
            double snapMs = (Stopwatch.GetTimestamp() - tSnap0) * 1000.0 / Stopwatch.Frequency;
            long gcDeltaKb = (GC.GetTotalMemory(false) - gcStart) / 1024;

            double bulkInIps = swBulkIn.Elapsed.TotalSeconds > 0.0001 ? bulkInOk / swBulkIn.Elapsed.TotalSeconds : 0.0;
            double bulkOutIps = swBulkOut.Elapsed.TotalSeconds > 0.0001 ? bulkOutOk / swBulkOut.Elapsed.TotalSeconds : 0.0;
            double wpnInIps = swWpnIn.Elapsed.TotalSeconds > 0.0001 ? wpnInOk / swWpnIn.Elapsed.TotalSeconds : 0.0;
            double wpnOutIps = swWpnOut.Elapsed.TotalSeconds > 0.0001 ? wpnOutOk / swWpnOut.Elapsed.TotalSeconds : 0.0;

            reply(
                $"[XE_FLOOD] BENCH_BULK_L1 in={bulkInOk}/{bulkCount} (rej={bulkInRej}) {bulkInIps:0.0} items/s avg={bulkInLat.AvgMs:0.000}ms p95={bulkInLat.Percentile(0.95):0.000}ms max={bulkInLat.MaxMs:0.000}ms | " +
                $"out={bulkOutOk}/{bulkInOk} {bulkOutIps:0.0} items/s avg={bulkOutLat.AvgMs:0.000}ms p95={bulkOutLat.Percentile(0.95):0.000}ms max={bulkOutLat.MaxMs:0.000}ms",
                Color.Cyan);
            reply(
                $"[XE_FLOOD] BENCH_WEAPONS_L2 in={wpnInOk}/{weaponCount} (rej={wpnInRej}) {wpnInIps:0.0} items/s avg={wpnInLat.AvgMs:0.000}ms p95={wpnInLat.Percentile(0.95):0.000}ms max={wpnInLat.MaxMs:0.000}ms | " +
                $"out={wpnOutOk}/{wpnInOk} vault={wpnVaultRestored} subsOk={wpnSubItemVerified} subsMiss={wpnSubItemMismatch} {wpnOutIps:0.0} items/s avg={wpnOutLat.AvgMs:0.000}ms p95={wpnOutLat.Percentile(0.95):0.000}ms max={wpnOutLat.MaxMs:0.000}ms",
                Color.Cyan);
            reply(
                $"[XE_FLOOD] BENCH_TICK60 avg={tickStats.AvgMs:0.000}ms p95={tickStats.Percentile(0.95):0.000}ms max={tickStats.MaxMs:0.000}ms over4ms={tickOver4Ms} over16.7ms={tickOver16Ms} telemetryMs={snapMs:0.000} gridOnline={snap.GridOnline} gcDeltaKB={gcDeltaKb}",
                Color.Cyan);

            if (bulkOutOk != bulkInOk || wpnOutOk != wpnInOk || wpnSubItemMismatch > 0 || bulkInOk == 0 || wpnInOk == 0)
            {
                reply($"[XE_FLOOD] BENCH_FAIL conservation/capacity failure (bulk {bulkInOk}->{bulkOutOk}, wpn {wpnInOk}->{wpnOutOk}, subsMiss={wpnSubItemMismatch})", Color.OrangeRed);
                return;
            }

            reply(
                $"[XE_FLOOD] BENCH_PASSED bulkIn={bulkInIps:0.0}/s bulkOut={bulkOutIps:0.0}/s wpnIn={wpnInIps:0.0}/s wpnOut={wpnOutIps:0.0}/s subsVerified={wpnSubItemVerified} tickMaxMs={tickStats.MaxMs:0.000} hitch16={tickOver16Ms}",
                Color.LimeGreen);
        }

        private static Item? CreateRandomBulkItem(Submarine? sub, Vector2 worldPos, Random rng)
        {
            Vector2 localPos = sub != null ? (worldPos - sub.Position) : worldPos;
            for (int tries = 0; tries < 6; tries++)
            {
                string id = BulkPrefabIds[rng.Next(BulkPrefabIds.Length)];
                if (!ItemPrefab.Prefabs.TryGet(id.ToIdentifier(), out var prefab) || prefab == null) { continue; }
                var item = new Item(prefab, localPos, sub);
                item.Quality = rng.Next(10) == 0 ? rng.Next(1, 4) : 0;
                return item;
            }
            return null;
        }

        private static Item? CreateRandomWeaponItem(Submarine? sub, Vector2 worldPos, Random rng, out int expectedSubItems)
        {
            expectedSubItems = 0;
            Vector2 localPos = sub != null ? (worldPos - sub.Position) : worldPos;
            for (int tries = 0; tries < 8; tries++)
            {
                var spec = WeaponLoadouts[rng.Next(WeaponLoadouts.Length)];
                if (!ItemPrefab.Prefabs.TryGet(spec.WeaponId.ToIdentifier(), out var prefab) || prefab == null) { continue; }
                var item = new Item(prefab, localPos, sub);
                item.Quality = rng.Next(0, 4);
                if (item.MaxCondition > 0f && spec.WeaponId is "batterycell" or "oxygentank" or "weldingtool" or "plasmacutter")
                {
                    float frac = 0.25f + (float)rng.NextDouble() * 0.75f;
                    item.Condition = MathHelper.Clamp(item.MaxCondition * frac, 1f, item.MaxCondition);
                }
                if (item.GetComponent<IdCard>() is { } idc)
                {
                    idc.OwnerName = $"StressCrew_{rng.Next(100, 999)}";
                    idc.OwnerTags = "id_captain,id_engineer";
                }
                if (!string.IsNullOrEmpty(spec.ChildId) &&
                    spec.ChildCount > 0 &&
                    item.OwnInventory is { } ownInv &&
                    ItemPrefab.Prefabs.TryGet(spec.ChildId.ToIdentifier(), out var childPrefab) &&
                    childPrefab != null)
                {
                    int added = 0;
                    for (int c = 0; c < spec.ChildCount; c++)
                    {
                        var child = new Item(childPrefab, localPos, sub);
                        if (child.MaxCondition > 0f)
                        {
                            float cFrac = 0.35f + (float)rng.NextDouble() * 0.65f;
                            child.Condition = MathHelper.Clamp(child.MaxCondition * cFrac, 1f, child.MaxCondition);
                        }
                        if (ownInv.TryPutItem(child, user: null, allowedSlots: null, createNetworkEvent: false))
                        {
                            added++;
                        }
                        else
                        {
                            child.Remove();
                            break;
                        }
                    }
                    expectedSubItems = added;
                }
                return item;
            }
            return null;
        }

        private static int CountSubItems(Item root)
        {
            if (root?.OwnInventory == null) { return 0; }
            int count = 0;
            foreach (var child in root.OwnInventory.AllItems)
            {
                if (child != null && !child.Removed)
                {
                    count++;
                }
            }
            return count;
        }

        private static void TrackRecentKey(XeItemKey key)
        {
            if (_recentKeys.Count >= 128)
            {
                _recentKeys[_rng.Next(_recentKeys.Count)] = key;
                return;
            }
            _recentKeys.Add(key);
        }

        private static void SyncPhysicalCabinetSurvivorInMp(Item item)
        {
#if SERVER
            if (GameMain.NetworkMember is not { IsServer: true } || Entity.Spawner == null) { return; }
            if (item == null || item.Removed || item.IsInRemoveQueue || item.ParentInventory == null) { return; }
            Entity.Spawner.CreateNetworkEvent(new EntitySpawner.SpawnEntity(item));
            item.CreateStatusEvent(loadingRound: false);
            if (item.OwnInventory != null)
            {
                foreach (var child in item.OwnInventory.AllItems)
                {
                    if (child == null || child.Removed || child.IsInRemoveQueue) { continue; }
                    Entity.Spawner.CreateNetworkEvent(new EntitySpawner.SpawnEntity(child));
                    child.CreateStatusEvent(loadingRound: false);
                }
            }
#endif
        }

        private static void DisposeTempItemCleanly(Item item, bool wasNetworked)
        {
            if (item == null || item.Removed) { return; }
            var subItems = new List<Item>();
            XenoEnergistics.Storage.XeVaultSerializer.CollectSubItemsPostOrder(item, subItems);
            for (int i = 0; i < subItems.Count; i++)
            {
                var sub = subItems[i];
                if (sub == null || sub.Removed) { continue; }
                sub.ParentInventory?.RemoveItem(sub);
                if (wasNetworked && Entity.Spawner != null) { Entity.Spawner.AddItemToRemoveQueue(sub); }
                else { sub.Remove(); }
            }
            item.ParentInventory?.RemoveItem(item);
            if (wasNetworked && Entity.Spawner != null) { Entity.Spawner.AddItemToRemoveQueue(item); }
            else { item.Remove(); }
        }
    }
}
