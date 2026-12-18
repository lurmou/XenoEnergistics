using System;
using Barotrauma;
using XenoEnergistics.Power;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Companion Battery-priority power emitter attached alongside <see cref="XeControllerComponent"/>
    /// on the single <c>power</c> connection of <c>xe_terminal</c>.
    ///
    /// Barotrauma's native <see cref="Powered.UpdatePower"/> iterates every <see cref="Powered"/>
    /// component independently and aggregates all <see cref="Powered"/> components on a connection
    /// inside <see cref="GridInfo.PowerSourceGroups"/>. Splitting load reporting (always &gt;= 0 on
    /// <see cref="XeControllerComponent"/>) from reverse discharge emission (returning -1 here at
    /// <see cref="PowerPriority.Battery"/>) lets a single <c>&lt;input name="power" maxwires="1" /&gt;</c>
    /// wire carry full input/wireless/charging load AND seamlessly backfeed grid deficits on the
    /// same tick with zero load-drop overvoltage spikes and zero Harmony hacks.
    /// </summary>
    public sealed class XePowerBusEmitterComponent : Powered
    {
        private XeControllerComponent? _controller;

        protected override PowerPriority Priority => PowerPriority.Battery;

        public override bool ShouldCauseDeterioration => false;

        public XePowerBusEmitterComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            IsActive = true;
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            _controller = item?.GetComponent<XeControllerComponent>();
            // Barotrauma's base Powered.OnItemLoaded only propagates Priority for IsOutput connections.
            // Because xe_terminal uses a single <input name="power" maxwires="1" />, set Battery priority
            // explicitly so GridInfo.AddSrc(powerIn) always resolves after Reactors and Relays.
            if (powerIn != null && PowerPriority.Battery > powerIn.Priority)
            {
                powerIn.Priority = PowerPriority.Battery;
            }
        }

        public override float GetCurrentPowerConsumption(Connection? connection = null)
        {
            if (connection != powerIn || powerIn?.Grid == null)
            {
                return 0f;
            }

            if (powerIn.Priority < PowerPriority.Battery)
            {
                powerIn.Priority = PowerPriority.Battery;
            }

            var ctrl = _controller ??= item?.GetComponent<XeControllerComponent>();
            if (ctrl == null || !ctrl.ShouldRegisterPowerBusEmitter())
            {
                return 0f;
            }

            return -1f;
        }

        public override PowerRange MinMaxPowerOut(Connection conn, float load = 0f)
        {
            if (conn != powerIn || powerIn == null)
            {
                return PowerRange.Zero;
            }

            var ctrl = _controller ??= item?.GetComponent<XeControllerComponent>();
            return ctrl != null ? ctrl.ComputeEmitterMinMaxPowerOut(conn, load) : PowerRange.Zero;
        }

        public override float GetConnectionPowerOut(Connection conn, float power, PowerRange minMaxPower, float load)
        {
            if (conn != powerIn || powerIn == null)
            {
                return 0f;
            }

            var ctrl = _controller ??= item?.GetComponent<XeControllerComponent>();
            return ctrl != null ? ctrl.ComputeEmitterPowerOut(conn, power, minMaxPower, load) : 0f;
        }

        public override void GridResolved(Connection conn)
        {
            // Handled once per tick by sibling XeControllerComponent.GridResolved.
        }
    }
}
