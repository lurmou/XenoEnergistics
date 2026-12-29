using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using XenoEnergistics.Core;

namespace XenoEnergistics.Power
{
    /// <summary>
    /// Real-engine 11-phase single-port <c>power</c> (<c>maxwires="1"</c>) adversarial &amp; chaos
    /// submarine power simulation harness.
    /// Executes inside live Barotrauma DedicatedServer.exe on a real submarine (e.g., Humpback)
    /// to cover BOTH standard single-wire bidirectional operation AND every non-standard policy/hot-swap/wiring path:
    ///   P1  Single-port power + EnrollSubmarine cold charge (also verifies maxwires=1 &amp; no power_out)
    ///   P2  Engine 100% surge -> sudden 0W cutoff
    ///   P3  99.8% -> 100% near-full charge taper
    ///   P4  Reactor OFF + real Humpback vanilla batteries ON (XeOnly hardest zero-battery-theft check)
    ///   P5  Single-port blackout discharge (>1kW backfeed over the exact same power wire!) + Reactor recovery
    ///   P6  Terminal policy: Pause Grid Charge (ChargeRateLimitRatio=0%) -> 0W charge on Reactor + blackout discharge still works
    ///   P7  Terminal policy: HubMode=XeOnly -> 0W physical grid backfeed during blackout while XE stays online via EnergyPool
    ///   P8  Isolated dead JB_B wiring -> EnrollSubmarine blocked (xe.msg.needpowerinwire) + zero free energy + 0 Reactor overloads
    ///   P9  Isolated JB_B powered purely by XE Energy Matrix (1000W real OxygenGenerator, no Reactor) -> steady 1.00V zero flicker
    ///   P10 Live destructive hot-swaps (unplug/replug power wire, pull Wireless Card, break host 0%->100%, pull Energy Cell, policy/profile/enroll spam)
    ///   P11 Dual-host competition (off-grid Host#2 zero load dilution -> wired Host#2 on JB#2 shared charge cap)
    /// </summary>
    public static class XePowerSimHarness
    {
        private static readonly Identifier JunctionBoxTag = "junctionbox".ToIdentifier();
        private static readonly Identifier SupercapacitorTag = "supercapacitor".ToIdentifier();

        private enum SimPhase
        {
            Idle = 0,
            Phase1_ColdCharge = 1,
            Phase2_EngineSurge = 2,
            Phase3_NearFullTaper = 3,
            Phase4_ReactorOffVanillaBat = 4,
            Phase5_SinglePortBlackout = 5,
            Phase6_PolicyPauseCharge = 6,
            Phase7_PolicyXeOnlyNoBackfeed = 7,
            Phase8_IsolatedDeadJbGuard = 8,
            Phase9_IsolatedJbXeBackup = 9,
            Phase10_LiveHotSwapChaos = 10,
            Phase11_DualHostCompetition = 11
        }

        private sealed class PhaseMetrics
        {
            public string Name = string.Empty;
            public int Ticks;
            public float PeakVoltage;
            public float MinVoltage = 99f;
            public int JbOverloadTicks;
            public int FireSourcesSpawned;
            public float MaxJbCondDrop;
            public float MaxChargeStepPerTick;
            public float StartPoolWMin;
            public float EndPoolWMin;
            public float PeakGenW;
            public float PeakShipBatW;
            public float PeakDischargeW;
            public float EndDesiredChargeW;
            public float EndAppliedChargeW;
            public float LastVoltage;
            public float ExtraMetricA;
            public float ExtraMetricB;
            public int BothChgDisStreak;
            public string Note = string.Empty;
        }

        private static SimPhase _phase = SimPhase.Idle;
        private static float _phaseElapsed;
        private static int _subId;
        private static ushort _hostId;
        private static ushort _host2Id;
        private static ushort _jbId;
        private static ushort _jb2Id;
        private static ushort _isoJbId;
        private static ushort _isoLoadId;
        private static ushort _reactorId;
        private static readonly List<ushort> _engineIds = new();
        private static readonly List<ushort> _vanillaBatIds = new();
        private static readonly Dictionary<ushort, float> _jbBaselineCond = new();
        private static readonly List<PhaseMetrics> _results = new();
        private static PhaseMetrics? _cur;
        private static float _prevDesiredChg;
        private static bool _hasPrevDesiredChg;

        // Per-phase verification state
        private static bool _singlePortSpecOk;
        private static bool _phase2CutDone;
        private static bool _phase5RestoreDone;
        private static bool _p6BlackoutStarted;
        private static float _p6PreBlackoutEndChg;
        private static float _p6PreBlackoutPoolDelta;
        private static float _p6StartPool;
        private static bool _p7XeOnlineViaPool;
        private static bool _p8EnrollTested;
        private static bool _p8EnrollBlocked;
        private static string _p8EnrollKey = string.Empty;
        private static float _p8StartPoolWMin;
        private static int _p9IsoSteadyTicks;
        private static float _p9IsoMinV;
        private static int _p10Stage;
        private static ushort _p10PulledCardId;
        private static ushort _p10PulledCellId;
        private static bool _p10ReEnrollOk;
        private static bool _p11Host2Wired;
        private static float _p11MaxCombinedChg;
        private static float _p11PoolMaxChg;
        private static Action<string, Color>? _reply;

        public static bool IsActive => _phase != SimPhase.Idle;

        public static void QueueSetup(Action<string, Color> reply)
        {
            if (Entity.Spawner == null)
            {
                reply("[XE_SELFTEST] FAIL Entity.Spawner unavailable", Color.OrangeRed);
                return;
            }

            Submarine? sub = GameMain.GameSession?.Submarine ?? Submarine.MainSub;
            if (sub == null || sub.Info.Type != SubmarineType.Player)
            {
                reply($"[XE_SELFTEST] WAITING_ROUND sub={(sub?.Info.Name ?? "null")}", Color.Yellow);
                return;
            }

            Reset();
            XeDebugMode.SetEnabled(false);

            _subId = sub.ID;
            _engineIds.Clear();
            _vanillaBatIds.Clear();
            _jbBaselineCond.Clear();

            Item? reactorItem = null;
            Connection? reactorOutConn = null;
            Item? jbItem = null;
            Connection? jbPowerConn = null;
            Item? jb2Item = null;

            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub) { continue; }

                if (reactorItem == null && it.GetComponent<Reactor>() is { } reactor)
                {
                    reactorItem = it;
                    reactorOutConn = FindPowerConn(it, isOutput: true);
                    reactor.PowerOn = true;
                    reactor.AutoTemp = true;
                    reactor.Temperature = 50f;
                    reactor.FissionRate = 45f;
                    reactor.TargetFissionRate = 45f;
                    reactor.TurbineOutput = 45f;
                    reactor.TargetTurbineOutput = 45f;
                    var rInv = it.GetComponent<ItemContainer>()?.Inventory;
                    if (rInv != null && rInv.IsEmpty() && ItemPrefab.Prefabs.TryGet("fuelrod".ToIdentifier(), out var rodPrefab) && rodPrefab != null)
                    {
                        Entity.Spawner.AddItemToSpawnQueue(rodPrefab, rInv);
                    }
                }

                if (it.GetComponent<Engine>() != null)
                {
                    _engineIds.Add(it.ID);
                }

                if (it.GetComponent<PowerContainer>() is { } pc &&
                    !XeWirelessPowerGridService.IsSupercapacitorIdentity(it.Prefab?.Identifier.Value, it.HasTag(SupercapacitorTag)))
                {
                    _vanillaBatIds.Add(it.ID);
                    pc.Charge = 0f;
                    pc.RechargeSpeed = 0f;
                }
            }

            // Pick TWO distinct Junction Boxes on Humpback's Reactor GridInfo
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it == null || it.Removed || it.ParentInventory != null || it.Submarine != sub) { continue; }
                if (it.HasTag(JunctionBoxTag) && it.GetComponent<PowerTransfer>() != null && it.Connections != null)
                {
                    it.Condition = it.MaxCondition;
                    _jbBaselineCond[it.ID] = it.Condition;
                    for (int c = 0; c < it.Connections.Count; c++)
                    {
                        var conn = it.Connections[c];
                        if (conn != null && conn.IsPower && conn.Grid != null &&
                            (reactorOutConn?.Grid == null || conn.Grid == reactorOutConn.Grid))
                        {
                            int free = conn.MaxWires - (conn.Wires?.Count ?? 0);
                            if (jbPowerConn == null && free >= 1)
                            {
                                jbItem = it;
                                jbPowerConn = conn;
                            }
                            else if (jb2Item == null && it != jbItem && free >= 1)
                            {
                                jb2Item = it;
                            }
                        }
                    }
                }
            }

            if (reactorItem == null || jbItem == null || jbPowerConn == null)
            {
                reply($"[XE_SELFTEST] FAIL power_sim missing sub infra (reactor={reactorItem != null}, jb={jbItem != null})", Color.OrangeRed);
                return;
            }

            _reactorId = reactorItem.ID;
            _jbId = jbItem.ID;
            _jb2Id = jb2Item?.ID ?? jbItem.ID;

            if (!ItemPrefab.Prefabs.TryGet("xe_terminal".ToIdentifier(), out var termPrefab) ||
                !ItemPrefab.Prefabs.TryGet("xe_energy_cell_2".ToIdentifier(), out var cell2Prefab) ||
                !ItemPrefab.Prefabs.TryGet("xe_module_wireless_power".ToIdentifier(), out var wpCardPrefab) ||
                !ItemPrefab.Prefabs.TryGet("xe_core_module_2".ToIdentifier(), out var core2Prefab) ||
                !ItemPrefab.Prefabs.TryGet("redwire".ToIdentifier(), out _))
            {
                reply("[XE_SELFTEST] FAIL power_sim missing XE prefabs", Color.OrangeRed);
                return;
            }

            Vector2 localPos = jbItem.Position + new Vector2(40f, 0f);
            Entity.Spawner.AddItemToSpawnQueue(termPrefab, localPos, sub, onSpawned: hostItem =>
            {
                if (hostItem == null || hostItem.Removed) { return; }
                _hostId = hostItem.ID;
                var h = hostItem.GetComponent<Holdable>();
                if (h != null && hostItem.Submarine != null)
                {
                    h.AttachToWall();
                }

                var ctrl = hostItem.GetComponent<XeControllerComponent>();
                if (ctrl != null)
                {
                    ctrl.HubMode = XePowerHubMode.PeakShave;
                    ctrl.ReserveRatio = 0.15f;
                    ctrl.ChargeRateLimitRatio = 1.0f;
                }

                var inv = hostItem.GetComponent<ItemContainer>()?.Inventory;
                if (inv != null)
                {
                    Entity.Spawner.AddItemToSpawnQueue(cell2Prefab, inv, condition: 70f);
                    Entity.Spawner.AddItemToSpawnQueue(core2Prefab, inv);
                    Entity.Spawner.AddItemToSpawnQueue(wpCardPrefab, inv);
                }

                Connection? hostPower = FindPowerConn(hostItem, isOutput: false);
                Connection? hostOut = FindPowerConn(hostItem, isOutput: true);
                _singlePortSpecOk =
                    hostPower != null &&
                    string.Equals(hostPower.Name, "power", StringComparison.OrdinalIgnoreCase) &&
                    hostPower.MaxWires == 1 &&
                    hostOut == null &&
                    hostItem.GetComponent<XePowerBusEmitterComponent>() != null;

                if (hostPower != null)
                {
                    SpawnAndConnectWire(jbPowerConn, hostPower, sub, localPos);
                }
            });

            reply($"[XE_SELFTEST] POWER_SIM_SETUP_QUEUED sub={sub.Info.Name} reactor=#{_reactorId} jb1=#{_jbId} jb2=#{_jb2Id} engines={_engineIds.Count} vanillaBats={_vanillaBatIds.Count}", Color.LightCyan);
        }

        public static void Start(Action<string, Color> reply)
        {
            if (_hostId == 0 || Entity.FindEntityByID(_hostId) is not Item host || host.Removed)
            {
                reply("[XE_SELFTEST] FAIL power_sim_start: host not spawned yet", Color.OrangeRed);
                return;
            }

            XeWirelessPowerGridService.ExecuteAction(null, _hostId, 0, XeWirelessPowerAction.EnrollSubmarine);
            XeEnergyPoolService.MarkDirty();
            RepairAllJunctionBoxes();

            _reply = reply;
            _results.Clear();
            _phase2CutDone = false;
            _phase5RestoreDone = false;
            _p6BlackoutStarted = false;
            _p6PreBlackoutEndChg = 0f;
            _p6PreBlackoutPoolDelta = 0f;
            _p6StartPool = 0f;
            _p7XeOnlineViaPool = false;
            _p8EnrollTested = false;
            _p8EnrollBlocked = false;
            _p8EnrollKey = string.Empty;
            _p8StartPoolWMin = 0f;
            _p9IsoSteadyTicks = 0;
            _p9IsoMinV = 99f;
            _p10Stage = 0;
            _p10PulledCardId = 0;
            _p10PulledCellId = 0;
            _p10ReEnrollOk = false;
            _p11Host2Wired = false;
            _p11MaxCombinedChg = 0f;
            _p11PoolMaxChg = 0f;

            BeginPhase(SimPhase.Phase1_ColdCharge, "P1_SinglePort_ColdCharge");
            reply("[XE_SELFTEST] POWER_SIM_STARTED phases=11", Color.LightCyan);
        }

        public static void Tick(float deltaTime)
        {
            if (_phase == SimPhase.Idle || _cur == null) { return; }

            var host = Entity.FindEntityByID(_hostId) as Item;
            var ctrl = host?.GetComponent<XeControllerComponent>();
            if (host == null || host.Removed || ctrl == null)
            {
                Fail("Host controller disappeared during simulation");
                return;
            }

            float dt = Math.Max(0f, deltaTime);
            _phaseElapsed += dt;

            // Sample main reactor grid voltage reliably even when host is wired to isolated JB_B in P8/P9
            GridInfo? reactorGrid = (Entity.FindEntityByID(_jbId) as Item) is { } mainJb
                ? FindFirstPowerConn(mainJb)?.Grid
                : ctrl.PowerInConn?.Grid;
            GridInfo? grid = reactorGrid ?? ctrl.PowerInConn?.Grid;
            float v = grid?.Voltage ?? 0f;
            var breakdown = grid != null ? XeGridPowerAnalyzer.AnalyzeGrid(grid) : default;
            var pool = XeEnergyPoolService.GetSnapshot(_subId);

            _cur.Ticks++;
            _cur.LastVoltage = v;
            if (grid != null)
            {
                if (v > _cur.PeakVoltage) { _cur.PeakVoltage = v; }
                if (v < _cur.MinVoltage) { _cur.MinVoltage = v; }
            }
            if (breakdown.UpstreamGeneratorWatts > _cur.PeakGenW) { _cur.PeakGenW = breakdown.UpstreamGeneratorWatts; }
            if (breakdown.VanillaBatteryOutputWatts > _cur.PeakShipBatW) { _cur.PeakShipBatW = breakdown.VanillaBatteryOutputWatts; }
            if (ctrl.AppliedDischargeWatts > _cur.PeakDischargeW) { _cur.PeakDischargeW = ctrl.AppliedDischargeWatts; }
            if (ctrl.AppliedChargeWatts > 0.5f && ctrl.AppliedDischargeWatts > 0.5f) { _cur.BothChgDisStreak++; }

            float curReqChg = ctrl.DesiredChargeWatts;
            if (_hasPrevDesiredChg)
            {
                float step = Math.Abs(curReqChg - _prevDesiredChg);
                if (step > _cur.MaxChargeStepPerTick) { _cur.MaxChargeStepPerTick = step; }
            }
            _prevDesiredChg = curReqChg;
            _hasPrevDesiredChg = true;

            _cur.EndPoolWMin = pool.StoredWMin;
            _cur.EndDesiredChargeW = curReqChg;
            _cur.EndAppliedChargeW = ctrl.AppliedChargeWatts;

            CheckJunctionBoxesAndFires(_cur);

            switch (_phase)
            {
                case SimPhase.Phase1_ColdCharge:
                    if (_phaseElapsed >= 6.5f)
                    {
                        _cur.Note = $"SinglePortSpec={_singlePortSpecOk}";
                        EndCurrentPhase();
                        EnterPhase2();
                    }
                    break;

                case SimPhase.Phase2_EngineSurge:
                    if (!_phase2CutDone && _phaseElapsed >= 2.0f)
                    {
                        _phase2CutDone = true;
                        SetAllEnginesForce(0f);
                    }
                    if (_phaseElapsed >= 4.5f)
                    {
                        EndCurrentPhase();
                        EnterPhase3();
                    }
                    break;

                case SimPhase.Phase3_NearFullTaper:
                    if (_phaseElapsed >= 12.0f)
                    {
                        EndCurrentPhase();
                        EnterPhase4(ctrl);
                    }
                    break;

                case SimPhase.Phase4_ReactorOffVanillaBat:
                    ForceReactorOff();
                    EnableVanillaBatteries(true);
                    if (_phaseElapsed >= 4.0f)
                    {
                        EndCurrentPhase();
                        EnterPhase5(ctrl);
                    }
                    break;

                case SimPhase.Phase5_SinglePortBlackout:
                    EnableVanillaBatteries(false);
                    if (!_phase5RestoreDone && _phaseElapsed < 2.5f)
                    {
                        ForceReactorOff();
                    }
                    else if (!_phase5RestoreDone && _phaseElapsed >= 2.5f)
                    {
                        _phase5RestoreDone = true;
                        RestoreReactorOn();
                    }
                    if (_phaseElapsed >= 5.5f)
                    {
                        EndCurrentPhase();
                        EnterPhase6(ctrl);
                    }
                    break;

                case SimPhase.Phase6_PolicyPauseCharge:
                    if (!_p6BlackoutStarted && _phaseElapsed >= 4.8f)
                    {
                        // Wait long enough for any prior active charge to smoothly ramp down to 0W, then snapshot & trigger blackout!
                        _p6BlackoutStarted = true;
                        _p6PreBlackoutEndChg = ctrl.DesiredChargeWatts;
                        _p6PreBlackoutPoolDelta = pool.StoredWMin - _p6StartPool;
                        ForceReactorOff();
                    }
                    else if (_p6BlackoutStarted && _phaseElapsed < 6.8f)
                    {
                        ForceReactorOff();
                    }
                    if (_phaseElapsed >= 6.8f)
                    {
                        _cur.ExtraMetricA = _p6PreBlackoutEndChg;
                        _cur.ExtraMetricB = _p6PreBlackoutPoolDelta;
                        _cur.Note = $"PreBlkChg={_p6PreBlackoutEndChg:0}W,PreBlkDelta={_p6PreBlackoutPoolDelta:+0.0;-0.0;0.0}Wmin";
                        EndCurrentPhase();
                        EnterPhase7(ctrl);
                    }
                    break;

                case SimPhase.Phase7_PolicyXeOnlyNoBackfeed:
                    ForceReactorOff();
                    EnableVanillaBatteries(false);
                    if (_phaseElapsed >= 1.0f && ctrl.ActiveSource == XePowerHubSource.EnergyPool)
                    {
                        _p7XeOnlineViaPool = true;
                    }
                    if (_phaseElapsed >= 3.2f)
                    {
                        _cur.Note = $"XeOnlineViaPool={_p7XeOnlineViaPool},Src={ctrl.ActiveSource}";
                        EndCurrentPhase();
                        EnterPhase8(host, ctrl);
                    }
                    break;

                case SimPhase.Phase8_IsolatedDeadJbGuard:
                    if (!_p8EnrollTested && _phaseElapsed >= 0.45f)
                    {
                        _p8EnrollTested = true;
                        _p8StartPoolWMin = XeEnergyPoolService.GetSnapshot(_subId).StoredWMin;
                        var res = XeWirelessPowerGridService.ExecuteAction(null, _hostId, 0, XeWirelessPowerAction.EnrollSubmarine);
                        _p8EnrollBlocked = !res.Success && res.MessageKey == "xe.msg.needpowerinwire";
                        _p8EnrollKey = $"{(res.Success ? "OK" : "BLOCKED")}:{res.MessageKey}";
                        _cur.Note = $"Guard={_p8EnrollKey}";
                    }
                    if (_phaseElapsed >= 3.2f)
                    {
                        bool wiredToIso = _isoJbId != 0 && ctrl.PowerInConn?.Grid != null &&
                            Entity.FindEntityByID(_isoJbId) is Item isoCheck &&
                            ReferenceEquals(ctrl.PowerInConn.Grid, FindFirstPowerConn(isoCheck)?.Grid);
                        _cur.ExtraMetricA = XeEnergyPoolService.GetSnapshot(_subId).StoredWMin - _p8StartPoolWMin;
                        _cur.Note = $"Guard={_p8EnrollKey},IsoWired={wiredToIso}";
                        if (!wiredToIso) { _p8EnrollBlocked = false; }
                        EndCurrentPhase();
                        EnterPhase9(host, ctrl);
                    }
                    break;

                case SimPhase.Phase9_IsolatedJbXeBackup:
                    if (_phaseElapsed >= 0.6f && Entity.FindEntityByID(_isoJbId) is Item isoJb && !isoJb.Removed)
                    {
                        var isoGrid = FindFirstPowerConn(isoJb)?.Grid;
                        float isoV = isoGrid?.Voltage ?? 0f;
                        _p9IsoSteadyTicks++;
                        if (isoV < _p9IsoMinV) { _p9IsoMinV = isoV; }
                        _cur.ExtraMetricA = _p9IsoMinV;
                        _cur.ExtraMetricB = _p9IsoSteadyTicks;
                    }
                    if (_phaseElapsed >= 4.5f)
                    {
                        _cur.Note = $"IsoMinV={(_p9IsoMinV < 90f ? _p9IsoMinV : 0f):0.00}V(ticks={_p9IsoSteadyTicks})";
                        EndCurrentPhase();
                        EnterPhase10(host, ctrl);
                    }
                    break;

                case SimPhase.Phase10_LiveHotSwapChaos:
                    TickPhase10HotSwaps(host, ctrl);
                    if (_phaseElapsed >= 7.2f)
                    {
                        _cur.Note = $"ReEnroll={_p10ReEnrollOk},Healthy={ctrl.IsHealthy}";
                        EndCurrentPhase();
                        EnterPhase11(host);
                    }
                    break;

                case SimPhase.Phase11_DualHostCompetition:
                    TickPhase11DualHost(host, ctrl, pool);
                    if (_phaseElapsed >= 7.5f)
                    {
                        _cur.ExtraMetricA = _p11MaxCombinedChg;
                        _cur.ExtraMetricB = _p11PoolMaxChg;
                        _cur.Note = $"MaxCombChg={_p11MaxCombinedChg:0}W/{_p11PoolMaxChg:0}W";
                        EndCurrentPhase();
                        FinishAndAssert();
                    }
                    break;
            }
        }

        private static void BeginPhase(SimPhase next, string name)
        {
            _phase = next;
            _phaseElapsed = 0f;
            _hasPrevDesiredChg = false;
            var pool = XeEnergyPoolService.GetSnapshot(_subId);
            _cur = new PhaseMetrics
            {
                Name = name,
                StartPoolWMin = pool.StoredWMin,
                EndPoolWMin = pool.StoredWMin
            };
        }

        private static void EndCurrentPhase()
        {
            if (_cur != null)
            {
                _results.Add(_cur);
            }
            _cur = null;
        }

        private static void EnterPhase2()
        {
            RepairAllJunctionBoxes();
            SetAllEnginesForce(100f);
            BeginPhase(SimPhase.Phase2_EngineSurge, "P2_EngineSurge_SuddenCutoff");
        }

        private static void EnterPhase3()
        {
            RepairAllJunctionBoxes();
            SetAllEnginesForce(0f);
            SetMountedEnergyCellsCondition(99.8f);
            BeginPhase(SimPhase.Phase3_NearFullTaper, "P3_NearFull_TaperTo100");
        }

        private static void EnterPhase4(XeControllerComponent ctrl)
        {
            // Hardest battery-theft test: HubMode=XeOnly so XE does not emit, vanilla batteries supply 100% of grid at 1.00V;
            // XeGridPowerAnalyzer + ComputeSmoothChargeWatts must prove 0W theft!
            RepairAllJunctionBoxes();
            ctrl.HubMode = XePowerHubMode.XeOnly;
            ctrl.ChargeRateLimitRatio = 1.0f;
            SetMountedEnergyCellsCondition(70f);
            ForceReactorOff();
            EnableVanillaBatteries(true);
            BeginPhase(SimPhase.Phase4_ReactorOffVanillaBat, "P4_ReactorOff_VanillaBatOn");
        }

        private static void EnterPhase5(XeControllerComponent ctrl)
        {
            // Single-port bidirectional blackout & recovery on the EXACT same single power wire!
            RepairAllJunctionBoxes();
            ctrl.HubMode = XePowerHubMode.PeakShave;
            ctrl.ChargeRateLimitRatio = 1.0f;
            SetMountedEnergyCellsCondition(70f);
            ForceReactorOff();
            EnableVanillaBatteries(false);
            BeginPhase(SimPhase.Phase5_SinglePortBlackout, "P5_SinglePort_Blackout_Recovery");
        }

        private static void EnterPhase6(XeControllerComponent ctrl)
        {
            // Terminal policy: Pause Grid Charge (ChargeRateLimitRatio = 0f)
            RestoreReactorOn();
            EnableVanillaBatteries(false);
            RepairAllJunctionBoxes();
            ctrl.HubMode = XePowerHubMode.PeakShave;
            ctrl.ChargeRateLimitRatio = 0.0f;
            SetMountedEnergyCellsCondition(60f);
            _p6BlackoutStarted = false;
            _p6StartPool = XeEnergyPoolService.GetSnapshot(_subId).StoredWMin;
            BeginPhase(SimPhase.Phase6_PolicyPauseCharge, "P6_Policy_PauseCharge_ZeroDraw");
        }

        private static void EnterPhase7(XeControllerComponent ctrl)
        {
            // Terminal policy: HubMode = XeOnly -> zero reverse backfeed to ship grid during blackout
            EnableVanillaBatteries(false);
            RepairAllJunctionBoxes();
            ctrl.ChargeRateLimitRatio = 1.0f;
            ctrl.HubMode = XePowerHubMode.XeOnly;
            SetMountedEnergyCellsCondition(70f);
            ForceReactorOff();
            _p7XeOnlineViaPool = false;
            BeginPhase(SimPhase.Phase7_PolicyXeOnlyNoBackfeed, "P7_Policy_XeOnly_NoBackfeed");
        }

        private static void EnterPhase8(Item host, XeControllerComponent ctrl)
        {
            // Move single power wire onto an ISOLATED dead JB_B -> EnrollSubmarine MUST be blocked & zero free energy!
            XeWirelessPowerGridService.ExecuteAction(null, _hostId, 0, XeWirelessPowerAction.UnenrollAll);
            RestoreReactorOn();
            EnableVanillaBatteries(false);
            ctrl.HubMode = XePowerHubMode.PeakShave;
            ctrl.ChargeRateLimitRatio = 1.0f;
            DisconnectAllWires(FindPowerConn(host, isOutput: false));

            var sub = host.Submarine;
            if (sub != null &&
                Entity.Spawner != null &&
                ItemPrefab.Prefabs.TryGet("junctionbox".ToIdentifier(), out var jbPrefab) &&
                FindPowerConn(host, isOutput: false) is { } hostPower)
            {
                Vector2 isoPos = host.Position + new Vector2(120f, 0f);
                Entity.Spawner.AddItemToSpawnQueue(jbPrefab, isoPos, sub, onSpawned: isoJb =>
                {
                    if (isoJb == null || isoJb.Removed) { return; }
                    _isoJbId = isoJb.ID;
                    var isoConn = FindFirstPowerConn(isoJb);
                    if (isoConn != null)
                    {
                        SpawnAndConnectWire(isoConn, hostPower, sub, isoPos);
                    }
                });
            }

            RepairAllJunctionBoxes();
            SetMountedEnergyCellsCondition(70f);
            BeginPhase(SimPhase.Phase8_IsolatedDeadJbGuard, "P8_IsolatedDeadJB_EnrollGuard");
        }

        private static void EnterPhase9(Item host, XeControllerComponent ctrl)
        {
            // Isolated JB_B powered purely by XE Energy Matrix via single power wire -> real 1000W OxygenGenerator at 1.00V zero flicker!
            RestoreReactorOn();
            EnableVanillaBatteries(false);
            ctrl.HubMode = XePowerHubMode.PeakShave;
            ctrl.ChargeRateLimitRatio = 1.0f;
            RepairAllJunctionBoxes();
            SetMountedEnergyCellsCondition(70f);
            _p9IsoSteadyTicks = 0;
            _p9IsoMinV = 99f;

            var sub = host.Submarine;
            if (sub != null &&
                Entity.Spawner != null &&
                _isoJbId != 0 &&
                Entity.FindEntityByID(_isoJbId) is Item isoJb && !isoJb.Removed &&
                FindFirstPowerConn(isoJb) is { } isoConn &&
                ItemPrefab.Prefabs.TryGet("oxygenerator".ToIdentifier(), out var oxyPrefab))
            {
                Vector2 oxyPos = isoJb.Position + new Vector2(80f, 0f);
                Entity.Spawner.AddItemToSpawnQueue(oxyPrefab, oxyPos, sub, onSpawned: oxyItem =>
                {
                    if (oxyItem == null || oxyItem.Removed) { return; }
                    _isoLoadId = oxyItem.ID;
                    var oxyIn = FindPowerConn(oxyItem, isOutput: false);
                    if (oxyIn != null)
                    {
                        SpawnAndConnectWire(isoConn, oxyIn, sub, oxyPos);
                    }
                });
            }

            BeginPhase(SimPhase.Phase9_IsolatedJbXeBackup, "P9_IsolatedJB_XeMatrix_1kW");
        }

        private static void EnterPhase10(Item host, XeControllerComponent ctrl)
        {
            // Tear down isolated JB_B + OxygenGenerator, rewire single power port back to Reactor JB#1, then run destructive hot-swap chaos!
            RestoreReactorOn();
            EnableVanillaBatteries(false);
            ctrl.HubMode = XePowerHubMode.PeakShave;
            ctrl.ChargeRateLimitRatio = 1.0f;
            DisconnectAllWires(FindPowerConn(host, isOutput: false));

            if (_isoLoadId != 0 && Entity.FindEntityByID(_isoLoadId) is Item isoLoad && !isoLoad.Removed)
            {
                DisconnectAllWires(FindPowerConn(isoLoad, isOutput: false));
                Entity.Spawner?.AddEntityToRemoveQueue(isoLoad);
                _isoLoadId = 0;
            }
            if (_isoJbId != 0 && Entity.FindEntityByID(_isoJbId) is Item isoJb && !isoJb.Removed)
            {
                DisconnectAllWires(FindFirstPowerConn(isoJb));
                Entity.Spawner?.AddEntityToRemoveQueue(isoJb);
                _isoJbId = 0;
            }

            if (host.Submarine != null &&
                Entity.FindEntityByID(_jbId) is Item mainJb && !mainJb.Removed &&
                FindFreeJbConn(mainJb) is { } mainConn &&
                FindPowerConn(host, isOutput: false) is { } hostPower)
            {
                SpawnAndConnectWire(mainConn, hostPower, host.Submarine, host.Position);
            }

            RepairAllJunctionBoxes();
            SetMountedEnergyCellsCondition(70f);
            _p10Stage = 0;
            BeginPhase(SimPhase.Phase10_LiveHotSwapChaos, "P10_LiveHotSwap_Chaos");
        }

        private static void TickPhase10HotSwaps(Item host, XeControllerComponent ctrl)
        {
            var inv = host.GetComponent<ItemContainer>()?.Inventory;
            if (_p10Stage == 0 && _phaseElapsed >= 0.50f)
            {
                _p10Stage = 1;
                var r = XeWirelessPowerGridService.ExecuteAction(null, _hostId, 0, XeWirelessPowerAction.EnrollSubmarine);
                _p10ReEnrollOk = r.Success;
            }
            else if (_p10Stage == 1 && _phaseElapsed >= 1.10f)
            {
                // (a) Hot-unplug the single power wire mid-load!
                _p10Stage = 2;
                DisconnectAllWires(FindPowerConn(host, isOutput: false));
            }
            else if (_p10Stage == 2 && _phaseElapsed >= 1.85f)
            {
                // Replug the single power wire back to JB#1
                _p10Stage = 3;
                if (host.Submarine != null &&
                    Entity.FindEntityByID(_jbId) is Item mainJb && !mainJb.Removed &&
                    FindFreeJbConn(mainJb) is { } mainConn &&
                    FindPowerConn(host, isOutput: false) is { } hostPower)
                {
                    SpawnAndConnectWire(mainConn, hostPower, host.Submarine, host.Position);
                }
            }
            else if (_p10Stage == 3 && _phaseElapsed >= 2.50f && inv != null)
            {
                // (b) Hot-pull Wireless Power Card mid-load!
                _p10Stage = 4;
                var wpCard = FindContainedById(inv, "xe_module_wireless_power");
                if (wpCard != null)
                {
                    _p10PulledCardId = wpCard.ID;
                    wpCard.Drop(null);
                }
            }
            else if (_p10Stage == 4 && _phaseElapsed >= 3.15f && inv != null)
            {
                // Reinsert Wireless Power Card
                _p10Stage = 5;
                if (_p10PulledCardId != 0 && Entity.FindEntityByID(_p10PulledCardId) is Item wpCard && !wpCard.Removed)
                {
                    inv.TryPutItem(wpCard, null);
                }
            }
            else if (_p10Stage == 5 && _phaseElapsed >= 3.80f)
            {
                // (c) Destroy host to 0% condition (!IsHealthy) mid-load!
                _p10Stage = 6;
                host.Condition = 0f;
            }
            else if (_p10Stage == 6 && _phaseElapsed >= 4.55f)
            {
                // Repair host back to 100%
                _p10Stage = 7;
                host.Condition = host.MaxCondition;
            }
            else if (_p10Stage == 7 && _phaseElapsed >= 5.10f && inv != null)
            {
                // (d) Hot-pull Energy Cell (0 capacity mid-operation)
                _p10Stage = 8;
                var cell = FindContainedById(inv, "xe_energy_cell_2");
                if (cell != null)
                {
                    _p10PulledCellId = cell.ID;
                    cell.Drop(null);
                    XeEnergyPoolService.MarkDirty();
                }
            }
            else if (_p10Stage == 8 && _phaseElapsed >= 5.75f && inv != null)
            {
                // Reinsert Energy Cell
                _p10Stage = 9;
                if (_p10PulledCellId != 0 && Entity.FindEntityByID(_p10PulledCellId) is Item cell && !cell.Removed)
                {
                    inv.TryPutItem(cell, null);
                    XeEnergyPoolService.MarkDirty();
                }
            }
            else if (_p10Stage == 9 && _phaseElapsed >= 6.20f)
            {
                // (e) Rapid policy (Pause Charge + HubMode) + Profile + Enroll/Unenroll spam!
                _p10Stage = 10;
                ctrl.ChargeRateLimitRatio = 0f;
                ctrl.HubMode = XePowerHubMode.XeOnly;
                XeWirelessPowerGridService.ExecuteSetProfile(null, _hostId, XePowerGridProfile.SilentRunning);
                ctrl.HubMode = XePowerHubMode.FullEmergency;
                XeWirelessPowerGridService.ExecuteSetProfile(null, _hostId, XePowerGridProfile.EmergencyBattery);
                XeWirelessPowerGridService.ExecuteAction(null, _hostId, 0, XeWirelessPowerAction.UnenrollAll);
                XeWirelessPowerGridService.ExecuteSetProfile(null, _hostId, XePowerGridProfile.Normal);
                ctrl.ChargeRateLimitRatio = 1.0f;
                ctrl.HubMode = XePowerHubMode.PeakShave;
                XeWirelessPowerGridService.ExecuteAction(null, _hostId, 0, XeWirelessPowerAction.EnrollSubmarine);
            }
        }

        private static void EnterPhase11(Item host)
        {
            // Dual-Host Competition: spawn 2nd xe_terminal off-grid first, then wire its single power port to JB#2 (shared charge cap!)
            RestoreReactorOn(58f);
            EnableVanillaBatteries(false);
            RepairAllJunctionBoxes();
            SetMountedEnergyCellsCondition(60f);

            var sub = host.Submarine;
            if (sub != null &&
                Entity.Spawner != null &&
                ItemPrefab.Prefabs.TryGet("xe_terminal".ToIdentifier(), out var termPrefab) &&
                ItemPrefab.Prefabs.TryGet("xe_module_wireless_power".ToIdentifier(), out var wpCardPrefab))
            {
                Vector2 pos2 = host.Position + new Vector2(-90f, 0f);
                Entity.Spawner.AddItemToSpawnQueue(termPrefab, pos2, sub, onSpawned: host2 =>
                {
                    if (host2 == null || host2.Removed) { return; }
                    _host2Id = host2.ID;
                    host2.GetComponent<Holdable>()?.AttachToWall();
                    var inv2 = host2.GetComponent<ItemContainer>()?.Inventory;
                    if (inv2 != null)
                    {
                        Entity.Spawner.AddItemToSpawnQueue(wpCardPrefab, inv2);
                    }
                });
            }

            _p11Host2Wired = false;
            _p11MaxCombinedChg = 0f;
            _p11PoolMaxChg = XeEnergyPoolService.GetSnapshot(_subId).MaxChargeWatts;
            BeginPhase(SimPhase.Phase11_DualHostCompetition, "P11_DualHost_Competition");
        }

        private static void TickPhase11DualHost(Item host, XeControllerComponent ctrl1, XeGridEnergySnapshot pool)
        {
            if (!_p11Host2Wired && _phaseElapsed >= 1.8f &&
                _host2Id != 0 && Entity.FindEntityByID(_host2Id) is Item host2 && !host2.Removed &&
                Entity.FindEntityByID(_jb2Id) is Item jb2 && !jb2.Removed &&
                FindPowerConn(host2, isOutput: false) is { } host2Power &&
                FindFreeJbConn(jb2) is { } jb2Conn &&
                host.Submarine != null)
            {
                _p11Host2Wired = true;
                SpawnAndConnectWire(jb2Conn, host2Power, host.Submarine, host2.Position);
            }

            if (_host2Id != 0 && Entity.FindEntityByID(_host2Id) is Item h2 && !h2.Removed &&
                h2.GetComponent<XeControllerComponent>() is { } ctrl2)
            {
                float combinedChg = ctrl1.DesiredChargeWatts + ctrl2.DesiredChargeWatts;
                if (combinedChg > _p11MaxCombinedChg) { _p11MaxCombinedChg = combinedChg; }
                if (pool.MaxChargeWatts > _p11PoolMaxChg) { _p11PoolMaxChg = pool.MaxChargeWatts; }
            }
        }

        private static void FinishAndAssert()
        {
            _phase = SimPhase.Idle;
            if (XePowerTraceService.IsActive)
            {
                XePowerTraceService.Stop();
            }
            var failures = new List<string>();
            var sb = new StringBuilder(4096);
            sb.AppendLine($"=== XE SINGLE-PORT POWER ADVERSARIAL SIMULATION REPORT [{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ===");

            for (int i = 0; i < _results.Count; i++)
            {
                var m = _results[i];
                float poolDelta = m.EndPoolWMin - m.StartPoolWMin;
                string noteSuffix = string.IsNullOrEmpty(m.Note) ? string.Empty : $" [{m.Note}]";
                sb.AppendLine(
                    $"  {m.Name}: ticks={m.Ticks} PeakV={m.PeakVoltage:0.00}V MinV={m.MinVoltage:0.00}V LastV={m.LastVoltage:0.00}V " +
                    $"JbOverloads={m.JbOverloadTicks} Fires={m.FireSourcesSpawned} MaxJbDmg={m.MaxJbCondDrop:0.0} " +
                    $"MaxChgStep={m.MaxChargeStepPerTick:0.0}W/t GenPeak={m.PeakGenW:0}W BatPeak={m.PeakShipBatW:0}W " +
                    $"DisPeak={m.PeakDischargeW:0}W EndChg={m.EndDesiredChargeW:0}W PoolDelta={poolDelta:+0.0;-0.0;0.0}Wmin{noteSuffix}");

                if (m.FireSourcesSpawned > 0)
                {
                    failures.Add($"{m.Name}: FireSources={m.FireSourcesSpawned}");
                }
                // P2 tests vanilla engine cutoff; P10 tests deliberate host destruction/unplug/spam chaos
                if (m.JbOverloadTicks > 0 && i != 1 && i != 9)
                {
                    failures.Add($"{m.Name}: JbOverloadTicks={m.JbOverloadTicks} (PeakV={m.PeakVoltage:0.00}V)");
                }
                if (m.MaxChargeStepPerTick > 45f && i != 1 && i != 9 && i != 10)
                {
                    failures.Add($"{m.Name}: MaxChgStep={m.MaxChargeStepPerTick:0.0}W/tick (>45)");
                }
            }

            if (!_singlePortSpecOk)
            {
                failures.Add("SinglePortSpec failed (expected strictly <input name='power' maxwires='1'>, no power_out, + XePowerBusEmitterComponent)");
            }

            if (_results.Count >= 11)
            {
                var p1 = _results[0];
                var p3 = _results[2];
                var p4 = _results[3];
                var p5 = _results[4];
                var p6 = _results[5];
                var p7 = _results[6];
                var p8 = _results[7];
                var p9 = _results[8];
                var p10 = _results[9];
                var p11 = _results[10];

                // P1: Single-port cold charge
                if (p1.PeakVoltage >= 1.85f) { failures.Add($"P1 PeakV={p1.PeakVoltage:0.00}V >= 1.85V"); }
                if (p1.EndPoolWMin <= p1.StartPoolWMin + 3f) { failures.Add($"P1 did not charge (delta={p1.EndPoolWMin - p1.StartPoolWMin:0.1})"); }

                // P3: Near-full finite-time taper reaches exact 0W (no eternal 2-3kW trickle)
                if (p3.PeakVoltage >= 1.85f) { failures.Add($"P3 PeakV={p3.PeakVoltage:0.00}V >= 1.85V"); }
                if (p3.EndDesiredChargeW > 0.5f) { failures.Add($"P3 EndDesiredChg={p3.EndDesiredChargeW:0}W did not reach 0W"); }
                // Allow at most 1 transition tick per phase where prior tick's charge meets fresh discharge
                for (int i = 0; i < _results.Count; i++)
                {
                    if (_results[i].BothChgDisStreak > 2) { failures.Add($"{_results[i].Name}: BothChgDisTicks={_results[i].BothChgDisStreak}"); }
                }

                // P4: Zero vanilla battery theft
                if (p4.PeakShipBatW < 500f) { failures.Add($"P4 vanilla batteries did not energize grid (BatPeak={p4.PeakShipBatW:0}W)"); }
                if (p4.EndDesiredChargeW > 5f || p4.EndAppliedChargeW > 5f) { failures.Add($"P4 stole vanilla battery power (EndChg={p4.EndDesiredChargeW:0}W)"); }
                if (p4.EndPoolWMin > p4.StartPoolWMin + 2f) { failures.Add($"P4 pool gained charge without reactor (delta={p4.EndPoolWMin - p4.StartPoolWMin:+0.0}Wmin)"); }

                // P5: Single-port bidirectional blackout discharge + Reactor recovery
                if (p5.PeakDischargeW < 500f) { failures.Add($"P5 single-port did not backfeed blackout (DisPeak={p5.PeakDischargeW:0}W)"); }
                if (p5.MinVoltage < 0.80f) { failures.Add($"P5 blackout voltage collapsed (MinV={p5.MinVoltage:0.00}V)"); }
                if (p5.PeakVoltage >= 1.85f) { failures.Add($"P5 PeakV={p5.PeakVoltage:0.00}V >= 1.85V"); }

                // P6: Terminal policy Pause Grid Charge (0%) -> 0W charging on Reactor + blackout discharge still active
                if (_p6PreBlackoutEndChg > 5f) { failures.Add($"P6 PauseCharge failed to reach 0W (PreBlkChg={_p6PreBlackoutEndChg:0}W)"); }
                if (p6.PeakDischargeW < 500f) { failures.Add($"P6 blackout discharge blocked while charge paused (DisPeak={p6.PeakDischargeW:0}W)"); }
                if (p6.PeakVoltage >= 1.85f) { failures.Add($"P6 PeakV={p6.PeakVoltage:0.00}V >= 1.85V"); }

                // P7: Terminal policy XeOnly -> strictly 0W physical grid backfeed during blackout, XE core stays online via EnergyPool
                if (p7.PeakDischargeW > 5f) { failures.Add($"P7 XeOnly leaked backfeed onto ship grid (DisPeak={p7.PeakDischargeW:0}W)"); }
                if (!_p7XeOnlineViaPool) { failures.Add("P7 XeOnly did not sustain host via EnergyPool during blackout"); }

                // P8: Isolated dead JB EnrollSubmarine guard + zero free energy
                if (!_p8EnrollBlocked) { failures.Add($"P8 EnrollSubmarine not blocked ({_p8EnrollKey})"); }
                if (p8.ExtraMetricA > 0.5f) { failures.Add($"P8 isolated JB created free energy (+{p8.ExtraMetricA:0.1}Wmin)"); }
                if (p8.PeakVoltage >= 1.85f) { failures.Add($"P8 PeakV={p8.PeakVoltage:0.00}V >= 1.85V"); }

                // P9: Isolated JB powered purely by XE Energy Matrix -> 1000W OxygenGenerator steady 1.00V zero flicker
                if (_p9IsoSteadyTicks < 150) { failures.Add($"P9 isolated XE backup ticks too low ({_p9IsoSteadyTicks})"); }
                if (_p9IsoMinV < 0.85f || _p9IsoMinV > 2.0f) { failures.Add($"P9 isolated XE backup flickered (IsoMinV={_p9IsoMinV:0.00}V)"); }
                if (p9.EndPoolWMin >= p9.StartPoolWMin - 15f) { failures.Add($"P9 isolated 1kW load did not drain pool (delta={p9.EndPoolWMin - p9.StartPoolWMin:+0.0}Wmin)"); }

                // P10: Live destructive hot-swaps recover cleanly with 0 fires
                if (!_p10ReEnrollOk) { failures.Add("P10 initial re-enroll failed"); }
                if (p10.LastVoltage < 0.80f) { failures.Add($"P10 failed to recover voltage (LastV={p10.LastVoltage:0.00}V)"); }

                // P11: Dual-host competition actively charges and respects shared charge cap
                if (p11.PeakVoltage >= 1.85f) { failures.Add($"P11 PeakV={p11.PeakVoltage:0.00}V >= 1.85V"); }
                if (_p11MaxCombinedChg < 50f) { failures.Add($"P11 dual-host did not charge (MaxCombChg={_p11MaxCombinedChg:0}W)"); }
                if (_p11PoolMaxChg > 10f && _p11MaxCombinedChg > _p11PoolMaxChg + 50f)
                {
                    failures.Add($"P11 dual-host exceeded pool charge cap ({_p11MaxCombinedChg:0}W > {_p11PoolMaxChg:0}W)");
                }
            }

            string reportText = sb.ToString();
            WriteReport(reportText);

            string compact =
                $"Spec={(_singlePortSpecOk ? "1Wire" : "FAIL")} " +
                $"P1-P5(PeakV={MaxPeak(0, 4):0.00}V,P5Dis={(_results.Count > 4 ? _results[4].PeakDischargeW : 0f):0}W,Ovl={SumOvl(0, 4, skipIdx: 1)}) " +
                $"P6-P7(PauseChg={_p6PreBlackoutEndChg:0}W/Dis={(_results.Count > 5 ? _results[5].PeakDischargeW : 0f):0}W,XeOnlyDis={(_results.Count > 6 ? _results[6].PeakDischargeW : 0f):0}W) " +
                $"P8-P9(Guard={(_p8EnrollBlocked ? "OK" : "FAIL")},IsoMinV={(_p9IsoMinV < 90f ? _p9IsoMinV : 0f):0.00}V) " +
                $"P10(ChaosFires={(_results.Count > 9 ? _results[9].FireSourcesSpawned : -1)},LastV={(_results.Count > 9 ? _results[9].LastVoltage : 0f):0.00}V) " +
                $"P11(DualChg={_p11MaxCombinedChg:0}/{_p11PoolMaxChg:0}W)";

            if (failures.Count > 0)
            {
                _reply?.Invoke($"[XE_SELFTEST] POWER_SIM_FAIL {string.Join("; ", failures)} | {compact}", Color.OrangeRed);
            }
            else
            {
                _reply?.Invoke($"[XE_SELFTEST] POWER_SIM_PASSED {compact}", Color.LimeGreen);
            }
            _reply = null;
        }

        private static float MaxPeak(int from, int to)
        {
            float max = 0f;
            for (int i = from; i <= to && i < _results.Count; i++)
            {
                if (_results[i].PeakVoltage > max) { max = _results[i].PeakVoltage; }
            }
            return max;
        }

        private static int SumOvl(int from, int to, int skipIdx)
        {
            int sum = 0;
            for (int i = from; i <= to && i < _results.Count; i++)
            {
                if (i == skipIdx) { continue; }
                sum += _results[i].JbOverloadTicks;
            }
            return sum;
        }

        private static void Fail(string reason)
        {
            _phase = SimPhase.Idle;
            _reply?.Invoke($"[XE_SELFTEST] POWER_SIM_FAIL {reason}", Color.OrangeRed);
            _reply = null;
        }

        private static void CheckJunctionBoxesAndFires(PhaseMetrics m)
        {
            if (Item.ItemList != null)
            {
                for (int i = 0; i < Item.ItemList.Count; i++)
                {
                    var it = Item.ItemList[i];
                    if (it == null || it.Removed || it.Submarine?.ID != _subId) { continue; }
                    if (it.GetComponent<PowerTransfer>() is { } pt && pt.CanBeOverloaded)
                    {
                        if (pt.Overload) { m.JbOverloadTicks++; }
                        if (_jbBaselineCond.TryGetValue(it.ID, out float baseCond))
                        {
                            float drop = Math.Max(0f, baseCond - it.Condition);
                            if (drop > m.MaxJbCondDrop) { m.MaxJbCondDrop = drop; }
                        }
                    }
                }
            }

            if (Hull.HullList != null)
            {
                int fires = 0;
                for (int i = 0; i < Hull.HullList.Count; i++)
                {
                    var h = Hull.HullList[i];
                    if (h != null && h.Submarine?.ID == _subId && h.FireSources != null)
                    {
                        fires += h.FireSources.Count;
                    }
                }
                if (fires > m.FireSourcesSpawned) { m.FireSourcesSpawned = fires; }
            }
        }

        private static void RepairAllJunctionBoxes()
        {
            if (Item.ItemList == null) { return; }
            for (int i = 0; i < Item.ItemList.Count; i++)
            {
                var it = Item.ItemList[i];
                if (it != null && !it.Removed && it.Submarine?.ID == _subId && it.HasTag(JunctionBoxTag))
                {
                    it.Condition = it.MaxCondition;
                    _jbBaselineCond[it.ID] = it.Condition;
                }
            }
        }

        private static void SetMountedEnergyCellsCondition(float conditionPct)
        {
            if (Entity.FindEntityByID(_hostId) is not Item host || host.Removed) { return; }
            var inv = host.GetComponent<ItemContainer>()?.Inventory;
            if (inv == null) { return; }
            XeEnergyPoolService.FlushAllCellsToItems();
            for (int s = 0; s < inv.Capacity; s++)
            {
                foreach (var it in inv.GetItemsAt(s))
                {
                    if (it != null && !it.Removed && it.GetComponent<XeEnergyCellComponent>() != null)
                    {
                        it.Condition = Math.Clamp(conditionPct, 0f, 100f) / 100f * it.MaxCondition;
                    }
                }
            }
            XeEnergyPoolService.MarkDirty();
            _ = XeEnergyPoolService.GetSnapshot(_subId);
        }

        private static Item? FindContainedById(Inventory inv, string identifier)
        {
            for (int s = 0; s < inv.Capacity; s++)
            {
                foreach (var it in inv.GetItemsAt(s))
                {
                    if (it != null && !it.Removed && string.Equals(it.Prefab?.Identifier.Value, identifier, StringComparison.OrdinalIgnoreCase))
                    {
                        return it;
                    }
                }
            }
            return null;
        }

        private static void SetAllEnginesForce(float targetForce)
        {
            for (int i = 0; i < _engineIds.Count; i++)
            {
                if (Entity.FindEntityByID(_engineIds[i]) is Item it && !it.Removed && it.GetComponent<Engine>() is { } eng)
                {
                    eng.Force = targetForce;
                }
            }
        }

        private static void ForceReactorOff()
        {
            if (Entity.FindEntityByID(_reactorId) is Item it && !it.Removed && it.GetComponent<Reactor>() is { } r)
            {
                r.PowerOn = false;
                r.AutoTemp = false;
                r.FissionRate = 0f;
                r.TargetFissionRate = 0f;
                r.TurbineOutput = 0f;
                r.TargetTurbineOutput = 0f;
                r.Temperature = 0f;
            }
        }

        private static void RestoreReactorOn(float initialOutputPct = 40f)
        {
            if (Entity.FindEntityByID(_reactorId) is Item it && !it.Removed && it.GetComponent<Reactor>() is { } r)
            {
                r.PowerOn = true;
                r.AutoTemp = true;
                r.Temperature = Math.Max(45f, initialOutputPct);
                r.FissionRate = initialOutputPct;
                r.TargetFissionRate = initialOutputPct;
                r.TurbineOutput = initialOutputPct;
                r.TargetTurbineOutput = initialOutputPct;
            }
        }

        private static void EnableVanillaBatteries(bool enable)
        {
            string disableVal = enable ? "0" : "1";
            var outDisProp = typeof(PowerContainer).GetProperty("OutputDisabled", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            for (int i = 0; i < _vanillaBatIds.Count; i++)
            {
                if (Entity.FindEntityByID(_vanillaBatIds[i]) is Item it && !it.Removed && it.GetComponent<PowerContainer>() is { } pc)
                {
                    pc.Charge = enable ? pc.Capacity : 0f;
                    pc.RechargeSpeed = 0f;
                    outDisProp?.SetValue(pc, !enable);
                    if (it.Connections != null)
                    {
                        for (int c = 0; c < it.Connections.Count; c++)
                        {
                            var conn = it.Connections[c];
                            if (conn == null) { continue; }
                            if (string.Equals(conn.Name, "disable_output", StringComparison.OrdinalIgnoreCase))
                            {
                                pc.ReceiveSignal(new Signal { value = disableVal }, conn);
                            }
                            if (conn.IsPower && conn.IsOutput && conn.Recipients != null)
                            {
                                for (int r = 0; r < conn.Recipients.Count; r++)
                                {
                                    var recItem = conn.Recipients[r]?.Item;
                                    if (recItem == null) { continue; }
                                    var relayComp = recItem.GetComponentByName("RelayComponent".ToIdentifier());
                                    if (relayComp != null)
                                    {
                                        var prop = relayComp.GetType().GetProperty("IsOn");
                                        prop?.SetValue(relayComp, enable);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private static void SpawnAndConnectWire(Connection connA, Connection connB, Submarine sub, Vector2 localPos)
        {
            if (Entity.Spawner == null || !ItemPrefab.Prefabs.TryGet("redwire".ToIdentifier(), out var wirePrefab))
            {
                return;
            }
            Entity.Spawner.AddItemToSpawnQueue(wirePrefab, localPos, sub, onSpawned: wireItem =>
            {
                var wire = wireItem?.GetComponent<Wire>();
                if (wire != null)
                {
                    bool syncNet = Authority.IsMultiplayerServer;
                    wire.Connect(connA, connectionIndex: 0, addNode: true, sendNetworkEvent: syncNet);
                    wire.Connect(connB, connectionIndex: 1, addNode: true, sendNetworkEvent: syncNet);
                    connA.ConnectWire(wire);
                    connB.ConnectWire(wire);
                    Powered.ChangedConnections.Add(connA);
                    Powered.ChangedConnections.Add(connB);
                }
            });
        }

        private static void DisconnectAllWires(Connection? conn)
        {
            if (conn?.Wires == null || conn.Wires.Count == 0) { return; }
            var wires = new List<Wire>(conn.Wires);
            for (int i = 0; i < wires.Count; i++)
            {
                var w = wires[i];
                if (w == null) { continue; }
                var c0 = w.Connections[0];
                var c1 = w.Connections[1];
                c0?.DisconnectWire(w);
                c1?.DisconnectWire(w);
                if (c0 != null) { Powered.ChangedConnections.Add(c0); }
                if (c1 != null) { Powered.ChangedConnections.Add(c1); }
                if (w.Item != null && !w.Item.Removed)
                {
                    Entity.Spawner?.AddEntityToRemoveQueue(w.Item);
                }
            }
            Powered.ChangedConnections.Add(conn);
        }

        private static Connection? FindPowerConn(Item item, bool isOutput)
        {
            if (item.Connections == null) { return null; }
            for (int i = 0; i < item.Connections.Count; i++)
            {
                var c = item.Connections[i];
                if (c != null && c.IsPower && c.IsOutput == isOutput)
                {
                    return c;
                }
            }
            return null;
        }

        private static Connection? FindFirstPowerConn(Item item)
        {
            if (item.Connections == null) { return null; }
            for (int i = 0; i < item.Connections.Count; i++)
            {
                var c = item.Connections[i];
                if (c != null && c.IsPower)
                {
                    return c;
                }
            }
            return null;
        }

        private static Connection? FindFreeJbConn(Item jbItem)
        {
            if (jbItem.Connections == null) { return null; }
            for (int i = 0; i < jbItem.Connections.Count; i++)
            {
                var c = jbItem.Connections[i];
                if (c != null && c.IsPower && (c.Wires?.Count ?? 0) < c.MaxWires)
                {
                    return c;
                }
            }
            return null;
        }

        private static void WriteReport(string text)
        {
            _ = text;
        }

        public static void Reset()
        {
            _phase = SimPhase.Idle;
            _phaseElapsed = 0f;
            _subId = 0;
            _hostId = 0;
            _host2Id = 0;
            _jbId = 0;
            _jb2Id = 0;
            _isoJbId = 0;
            _isoLoadId = 0;
            _reactorId = 0;
            _singlePortSpecOk = false;
            _engineIds.Clear();
            _vanillaBatIds.Clear();
            _jbBaselineCond.Clear();
            _results.Clear();
            _cur = null;
            _hasPrevDesiredChg = false;
            _reply = null;
        }
    }
}
