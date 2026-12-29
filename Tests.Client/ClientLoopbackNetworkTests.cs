#if CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using XenoEnergistics.Core;
using XenoEnergistics.Net;
using XenoEnergistics.Power;
using XenoEnergistics.Protocol;
using XenoEnergistics.UI;
using Xunit;

namespace XenoEnergistics.ClientTests
{
    [Collection("ClientStaticState")]
    public sealed class ClientLoopbackNetworkTests : IDisposable
    {
        private static readonly XeNetHeader[] ExpectedS2CHeaders =
        {
            XeNetHeader.TerminalSnapshot,
            XeNetHeader.TerminalDelta,
            XeNetHeader.CommandFeedback,
            XeNetHeader.BusConfigSync,
            XeNetHeader.LinkDelta,
            XeNetHeader.LinkFullSync,
            XeNetHeader.GridStatusSync,
            XeNetHeader.GridDirectorySync,
            XeNetHeader.LocateResult,
            XeNetHeader.AutomationStateSync,
            XeNetHeader.WirelessBridgeConfigSync,
            XeNetHeader.AssemblerStateSync,
            XeNetHeader.DisplayConfigSync,
            XeNetHeader.DisplayTelemetrySync,
            XeNetHeader.VanillaDisplayBindSync,
            XeNetHeader.DisplayDirectorySync,
            XeNetHeader.PowerHubModeSync,
            XeNetHeader.WirelessPowerStateSync,
            XeNetHeader.PowerTelemetrySync,
            XeNetHeader.PackedFixtureSync,
            XeNetHeader.TerminalPresetSync,
            XeNetHeader.StoreDeliverToXeResult,
            XeNetHeader.FloorCollectorScanResult,
            XeNetHeader.DockTransferStatusResult,
            XeNetHeader.ControllerConfigSync,
            XeNetHeader.CellSellProtectSync,
            XeNetHeader.StoreVirtualStockSync,
            XeNetHeader.VanillaDisplayVisualSync,
            XeNetHeader.StatusMonitorSearchResult,
            XeNetHeader.ProtocolVersionSync,
            XeNetHeader.DriveConfigSync,
            XeNetHeader.VanillaLinkSync
        };

        private readonly LoopbackGameNetwork _net;

        public ClientLoopbackNetworkTests()
        {
            ClientMessenger.Dispose();
            TerminalViewModel.ResetAllSessions();
            XePowerTelemetrySync.Reset();
            _net = new LoopbackGameNetwork();
            ClientMessenger.Initialize(_net);
        }

        public void Dispose()
        {
            ClientMessenger.Dispose();
            TerminalViewModel.ResetAllSessions();
            XePowerTelemetrySync.Reset();
        }

        [Fact]
        public void ClientMessenger_RegistersAll32S2CHandlers()
        {
            Assert.Equal(32, ExpectedS2CHeaders.Length);
            Assert.Equal(ExpectedS2CHeaders.Length, _net.RegisteredCount);
            foreach (var header in ExpectedS2CHeaders)
            {
                Assert.True(_net.IsRegistered(header), $"Missing S2C handler registration for {header}");
            }
        }

        [Fact]
        public void PreExistingTerminal_Survives_ProtocolVersionSync_AcrossRounds()
        {
            // Simulate XML load calling CreateGUI() before server OnClientJoinedRound sends ProtocolVersionSync.
            var capturedVm = TerminalViewModel.GetOrCreate(501);
            Assert.False(capturedVm.HasReceivedServerHeader);

            _net.DeliverServerPacket(XeNetHeader.ProtocolVersionSync, new XeNetProtocolVersionSync
            {
                SchemaVersion = XeNetProtocol.SchemaVersion,
                RoundEpoch = 1
            });
            _net.DeliverServerPacket(XeNetHeader.TerminalSnapshot, new XeNetTerminalSnapshot
            {
                TerminalId = 501,
                Header = new XeNetGridHeader
                {
                    GridId = 501,
                    Status = XeNetworkStatus.Online,
                    BandwidthUsed = 2,
                    BandwidthMax = 32,
                    LinkedCabinetCount = 7
                },
                Entries = new[]
                {
                    new XeNetItemEntry
                    {
                        Identifier = "steel".ToIdentifier(),
                        UsableCount = 12,
                        MaxStackSize = 8,
                        VariantKey = string.Empty,
                        VariantItemId = Identifier.Empty,
                        PayloadSummary = string.Empty
                    }
                }
            });

            Assert.True(capturedVm.HasReceivedServerHeader);
            Assert.Equal(XeNetworkStatus.Online, capturedVm.Header.Status);
            Assert.Equal(32, capturedVm.Header.BandwidthMax);
            Assert.True(capturedVm.TryGetCountsForIdentifier("steel".ToIdentifier(), out int steelR1, out _));
            Assert.Equal(12, steelR1);

            // Simulate returning to player outpost (new round epoch sent after CreateGUI captured the VM).
            _net.DeliverServerPacket(XeNetHeader.ProtocolVersionSync, new XeNetProtocolVersionSync
            {
                SchemaVersion = XeNetProtocol.SchemaVersion,
                RoundEpoch = 2
            });

            Assert.Same(capturedVm, TerminalViewModel.GetOrCreate(501));
            Assert.Equal((ushort)501, capturedVm.ActiveTerminalId);
            Assert.False(capturedVm.HasReceivedServerHeader);

            _net.DeliverServerPacket(XeNetHeader.TerminalSnapshot, new XeNetTerminalSnapshot
            {
                TerminalId = 501,
                Header = new XeNetGridHeader
                {
                    GridId = 602,
                    Status = XeNetworkStatus.Online,
                    BandwidthUsed = 1,
                    BandwidthMax = 16,
                    LinkedCabinetCount = 3
                },
                Entries = new[]
                {
                    new XeNetItemEntry
                    {
                        Identifier = "copper".ToIdentifier(),
                        UsableCount = 4,
                        MaxStackSize = 8,
                        VariantKey = string.Empty,
                        VariantItemId = Identifier.Empty,
                        PayloadSummary = string.Empty
                    }
                }
            });

            Assert.True(capturedVm.HasReceivedServerHeader);
            Assert.Equal(602, capturedVm.Header.GridId);
            Assert.Equal(16, capturedVm.Header.BandwidthMax);
            Assert.False(capturedVm.TryGetCountsForIdentifier("steel".ToIdentifier(), out _, out _));
            Assert.True(capturedVm.TryGetCountsForIdentifier("copper".ToIdentifier(), out int copperR2, out _));
            Assert.Equal(4, copperR2);
        }

        [Fact]
        public void ProtocolVersionSync_Mismatch_And_ServerRejectionFeedback()
        {
            var vm = TerminalViewModel.GetOrCreate(77);

            _net.DeliverServerPacket(XeNetHeader.ProtocolVersionSync, new XeNetProtocolVersionSync
            {
                SchemaVersion = XeNetProtocol.SchemaVersion ^ 0x1234u,
                RoundEpoch = 10
            });
            Assert.True(ClientMessenger.ProtocolMismatchDetected);

            _net.DeliverServerPacket(XeNetHeader.ProtocolVersionSync, new XeNetProtocolVersionSync
            {
                SchemaVersion = XeNetProtocol.SchemaVersion,
                RoundEpoch = 10
            });
            Assert.False(ClientMessenger.ProtocolMismatchDetected);

            _net.DeliverServerPacket(XeNetHeader.CommandFeedback, new XeNetCommandFeedback
            {
                EntityId = 77,
                Success = false,
                Code = XeResultCode.Unauthorized,
                MovedCount = 0,
                MessageKey = "xe.result.unauthorized"
            });
            Assert.False(vm.HasReceivedServerHeader);
            Assert.True(vm.FeedbackIsError);
            Assert.Equal("xe.result.unauthorized", vm.FeedbackMessageKey);
        }

        [Fact]
        public void SyncPackets_BinaryRoundTrip_And_ResetOnNewRoundEpoch()
        {
            _net.DeliverServerPacket(XeNetHeader.ProtocolVersionSync, new XeNetProtocolVersionSync
            {
                SchemaVersion = XeNetProtocol.SchemaVersion,
                RoundEpoch = 5
            });

            _net.DeliverServerPacket(XeNetHeader.ControllerConfigSync, new XeNetControllerConfigSync
            {
                ControllerId = 200,
                StorageIdTags = "id_engineer",
                AdminIdTags = "id_captain",
                CraftIdTags = "id_mechanic",
                RestartDelaySeconds = 7.5f,
                AutoReturnDeconOutput = true,
                PowerGridAnchorId = 456
            });
            Assert.True(ClientMessenger.TryGetCachedControllerConfig(200, out var ctrlCfg));
            Assert.Equal("id_engineer", ctrlCfg.StorageIdTags);
            Assert.Equal("id_captain", ctrlCfg.AdminIdTags);
            Assert.True(ctrlCfg.AutoReturnDeconOutput);
            Assert.Equal(456, ctrlCfg.PowerGridAnchorId);

            _net.DeliverServerPacket(XeNetHeader.BusConfigSync, new XeNetBusConfigSync
            {
                BusId = 300,
                Rule = XeNetBusRulePayload.FromConfig(new XeBusConfig
                {
                    Priority = 42,
                    Role = XeBusRole.Storage,
                    AccessMode = XeAccessMode.ReadWrite,
                    AllowTags = "steel,iron",
                    DenyTags = "alien",
                    StockQuota = "weldingfueltank:4",
                    KeepList = "wrench"
                }),
                LinkedContainerIds = new ushort[] { 300, 301 }
            });
            Assert.True(ClientMessenger.TryGetCachedBusConfig(300, out var busState));
            Assert.Equal(42, busState.Config.Priority);
            Assert.Equal("steel,iron", busState.Config.AllowTags);
            Assert.Equal(new ushort[] { 300, 301 }, busState.LinkedContainerIds);

            _net.DeliverServerPacket(XeNetHeader.TerminalPresetSync, new XeNetTerminalPresetSync
            {
                TerminalId = 400,
                DefaultOpenFilter = "material",
                PinnedFilterIds = "steel,copper"
            });
            Assert.True(ClientMessenger.TryGetCachedTerminalPreset(400, out string openFilter, out string pinned));
            Assert.Equal("material", openFilter);
            Assert.Equal("steel,copper", pinned);

            _net.DeliverServerPacket(XeNetHeader.PowerTelemetrySync, new XeNetPowerTelemetrySync
            {
                SubmarineId = 99,
                StoredWMin = 1234.5f,
                CapacityWMin = 2500f,
                SupplyWatts = 2200f,
                OtherWiredLoadWatts = 450f,
                GridVoltage = 1.0f,
                PrimaryHubId = 200,
                DirectWiredEntries = new[]
                {
                    new XeNetDirectWiredLoadEntry { EntityId = 888, Watts = 450f }
                }
            });
            Assert.True(XePowerTelemetrySync.TryGetSyncedSnapshot(99, out var powerSnap));
            Assert.Equal(1234.5f, powerSnap.StoredWMin, 1);
            Assert.Single(powerSnap.DirectWiredEntries);
            Assert.Equal((ushort)888, powerSnap.DirectWiredEntries[0].EntityId);

            // Advancing RoundEpoch must purge stale round caches and power telemetry.
            _net.DeliverServerPacket(XeNetHeader.ProtocolVersionSync, new XeNetProtocolVersionSync
            {
                SchemaVersion = XeNetProtocol.SchemaVersion,
                RoundEpoch = 6
            });
            Assert.False(ClientMessenger.TryGetCachedControllerConfig(200, out _));
            Assert.False(ClientMessenger.TryGetCachedBusConfig(300, out _));
            Assert.False(ClientMessenger.TryGetCachedTerminalPreset(400, out _, out _));
            Assert.False(XePowerTelemetrySync.TryGetSyncedSnapshot(99, out _));
        }

        [Fact]
        public void All_XeNetMessages_Structs_BinaryRoundTrip_Cleanly()
        {
            var protocolAsm = typeof(XeNetHeader).Assembly;
            var structTypes = protocolAsm.GetTypes()
                .Where(t => t.IsValueType &&
                            t.Namespace == "XenoEnergistics.Protocol" &&
                            typeof(INetSerializableStruct).IsAssignableFrom(t) &&
                            t.GetCustomAttribute<NetworkSerialize>() != null)
                .OrderBy(t => t.Name, StringComparer.Ordinal)
                .ToArray();

            Assert.True(structTypes.Length >= 40, $"Expected >= 40 INetSerializableStruct types, found {structTypes.Length}");

            var msg = new ReadWriteMessage();
            foreach (var t in structTypes)
            {
                object sample = CreateSampleStruct(t, depth: 0);
                msg.BitPosition = 0;
                msg.LengthBits = 0;
                ((INetSerializableStruct)sample).Write(msg);
                Assert.True(msg.LengthBits >= 0, $"Write produced negative LengthBits for {t.Name}");

                msg.BitPosition = 0;
                object? decoded = INetSerializableStruct.ReadGeneric(t, msg);
                Assert.NotNull(decoded);
                Assert.Equal(t, decoded.GetType());
                Assert.Equal(msg.LengthBits, msg.BitPosition);
            }
        }

        private static object CreateSampleStruct(Type type, int depth)
        {
            object instance = Activator.CreateInstance(type)!;
            if (depth > 3) { return instance; }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.GetCustomAttribute<NetworkSerialize>() == null) { continue; }
                field.SetValue(instance, CreateSampleValue(field.FieldType, depth + 1));
            }
            return instance;
        }

        private static object? CreateSampleValue(Type ft, int depth)
        {
            if (ft == typeof(bool)) { return true; }
            if (ft == typeof(byte)) { return (byte)3; }
            if (ft == typeof(sbyte)) { return (sbyte)2; }
            if (ft == typeof(short)) { return (short)12; }
            if (ft == typeof(ushort)) { return (ushort)123; }
            if (ft == typeof(int)) { return 1; }
            if (ft == typeof(uint)) { return 42u; }
            if (ft == typeof(long)) { return 99L; }
            if (ft == typeof(ulong)) { return 12345UL; }
            if (ft == typeof(float)) { return 1.5f; }
            if (ft == typeof(double)) { return 2.5d; }
            if (ft == typeof(string)) { return "xe_sample"; }
            if (ft == typeof(Identifier)) { return "steel".ToIdentifier(); }
            if (ft.IsEnum)
            {
                var vals = Enum.GetValues(ft);
                return vals.Length > 0 ? vals.GetValue(0) : Activator.CreateInstance(ft);
            }
            if (ft.IsArray)
            {
                var elemType = ft.GetElementType()!;
                var arr = Array.CreateInstance(elemType, 1);
                arr.SetValue(CreateSampleValue(elemType, depth + 1), 0);
                return arr;
            }
            if (ft.IsValueType && typeof(INetSerializableStruct).IsAssignableFrom(ft))
            {
                return CreateSampleStruct(ft, depth + 1);
            }
            return ft.IsValueType ? Activator.CreateInstance(ft) : null;
        }

        private sealed class LoopbackGameNetwork : IGameNetwork
        {
            private readonly Dictionary<XeNetHeader, (Type DataType, Delegate Handler)> _handlers = new();

            public int RegisteredCount => _handlers.Count;
            public bool IsRegistered(XeNetHeader header) => _handlers.ContainsKey(header);

            public void DeliverServerPacket<TData>(XeNetHeader header, TData packet) where TData : struct, INetSerializableStruct
            {
                Assert.True(_handlers.TryGetValue(header, out var entry), $"No handler registered for {header}");
                Assert.Equal(typeof(TData), entry.DataType);

                var msg = new ReadWriteMessage();
                packet.Write(msg);
                int writtenBits = msg.LengthBits;
                msg.BitPosition = 0;

                object? decoded = INetSerializableStruct.ReadGeneric(entry.DataType, msg);
                Assert.NotNull(decoded);
                Assert.Equal(writtenBits, msg.BitPosition);
                entry.Handler.DynamicInvoke(decoded);
            }

            public void RegisterNetworkHeaders<TEnum>() where TEnum : Enum { }
            public void RegisterAllStaticHandlers() { }
            public void RegisterHandlers<T>(T module) { }
            public void CreateEntityEvent<TSerializable>(TSerializable serializable, NetEntityEvent.IData? data) where TSerializable : INetSerializable { }
            public void CreateVanillaEntityEvent<TSerializable>(TSerializable serializable, NetEntityEvent.IData? data) where TSerializable : INetSerializable { }
            public void RegisterCustomEntityEventHandler<TEntity>(ICustomSerializable<TEntity> handler) where TEntity : IClientSerializable, IServerSerializable { }
            public void RegisterEntityClientWrite<TSerializable>(EntityEventClientWriteDelegate<TSerializable> handler) where TSerializable : IClientSerializable { }
            public void RegisterEntityClientRead<TSerializable>(EntityEventClientReadDelegate<TSerializable> handler) where TSerializable : IServerSerializable { }

            public void RegisterHandler<TEnum, TData>(TEnum header, ClientNetworkHandlerDelegate<TData> handler)
                where TEnum : Enum
                where TData : INetSerializableStruct
            {
                if (header is XeNetHeader xeHeader)
                {
                    _handlers[xeHeader] = (typeof(TData), handler);
                }
            }

            public void Send<TEnum, TData>(TEnum header, TData data)
                where TEnum : Enum
                where TData : INetSerializableStruct
            {
                // Round-trip outbound C2S packets to verify encoding integrity too.
                var msg = new ReadWriteMessage();
                data.Write(msg);
                msg.BitPosition = 0;
                _ = INetSerializableStruct.ReadGeneric(typeof(TData), msg);
            }
        }
    }
}
#endif
