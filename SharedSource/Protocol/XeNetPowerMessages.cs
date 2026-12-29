using Barotrauma;

namespace XenoEnergistics.Protocol
{
    [NetworkSerialize]
    public struct XeNetDirectWiredLoadEntry : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort EntityId;

        [NetworkSerialize]
        public float Watts;
    }

    [NetworkSerialize]
    public struct XeNetPowerTelemetrySync : INetSerializableStruct
    {
        [NetworkSerialize]
        public int SubmarineId;

        [NetworkSerialize]
        public float StoredWMin;

        [NetworkSerialize]
        public float CapacityWMin;

        [NetworkSerialize]
        public float MaxChargeWatts;

        [NetworkSerialize]
        public float MaxTransferWatts;

        [NetworkSerialize]
        public int MountedEnergyCellCount;

        [NetworkSerialize]
        public float NetFlowWatts;

        [NetworkSerialize]
        public float EmaNetFlowWatts;

        [NetworkSerialize]
        public float SupplyWatts;

        [NetworkSerialize]
        public float VanillaBatteryWatts;

        [NetworkSerialize]
        public float OtherWiredLoadWatts;

        [NetworkSerialize]
        public float GridVoltage;

        [NetworkSerialize]
        public float UnwiredXeWatts;

        [NetworkSerialize]
        public float AppliedChargeWatts;

        [NetworkSerialize]
        public float AppliedDischargeWatts;

        [NetworkSerialize]
        public float WirelessTotalDemandWatts;

        [NetworkSerialize]
        public float Tier0DemandWatts;

        [NetworkSerialize]
        public float Tier1DemandWatts;

        [NetworkSerialize]
        public float Tier2DemandWatts;

        [NetworkSerialize]
        public bool IsShedding;

        [NetworkSerialize]
        public bool IsShorePower;

        [NetworkSerialize]
        public ushort PrimaryHubId;

        [NetworkSerialize]
        public byte PrimaryHubSource;

        [NetworkSerialize]
        public bool PrimaryHubOnUps;

        [NetworkSerialize]
        public bool PrimaryHubCanRunHeavy;

        [NetworkSerialize]
        public int PrimaryHubSuppliedCount;

        [NetworkSerialize]
        public float PrimaryHubEffectiveVoltage;

        [NetworkSerialize(ArrayMaxSize = 16)]
        public XeNetDirectWiredLoadEntry[] DirectWiredEntries;
    }
}
