using System;
using System.Collections.Generic;
using Xunit;

namespace MultiSkyLineII.Tests;

public class MultiplayerProtocolCodecTests
{
    [Fact]
    public void State_RoundTrip_PreservesFields()
    {
        var state = new MultiplayerResourceState
        {
            Name = "City One",
            Money = 123,
            Population = 456,
            ElectricityProduction = 1000,
            ElectricityConsumption = 900,
            ElectricityFulfilledConsumption = 850,
            FreshWaterCapacity = 400,
            FreshWaterConsumption = 300,
            FreshWaterFulfilledConsumption = 280,
            SewageCapacity = 500,
            SewageConsumption = 250,
            SewageFulfilledConsumption = 240,
            GarbageProduction = 70,
            GarbageProcessingCapacity = 90,
            GarbageProcessed = 65,
            PingMs = 42,
            HasElectricityOutsideConnection = true,
            HasWaterOutsideConnection = false,
            HasSewageOutsideConnection = true,
            IsPaused = true,
            SimulationSpeed = 2,
            SimulationDateText = "2030-01"
        };

        var line = MultiplayerProtocolCodec.SerializeState(state);
        var ok = MultiplayerProtocolCodec.TryParseState(line, out var parsed);

        Assert.True(ok);
        Assert.Equal(state.Name, parsed.Name);
        Assert.Equal(state.Money, parsed.Money);
        Assert.Equal(state.Population, parsed.Population);
        Assert.Equal(state.SimulationDateText, parsed.SimulationDateText);
        Assert.Equal(state.HasSewageOutsideConnection, parsed.HasSewageOutsideConnection);
        Assert.Equal(state.GarbageProduction, parsed.GarbageProduction);
        Assert.Equal(state.GarbageProcessingCapacity, parsed.GarbageProcessingCapacity);
        Assert.Equal(state.GarbageProcessed, parsed.GarbageProcessed);
    }

    [Fact]
    public void Contracts_RoundTrip_PreservesCountAndFields()
    {
        var contracts = new List<MultiplayerContract>
        {
            new MultiplayerContract
            {
                Id = "c1",
                SellerPlayer = "Seller",
                BuyerPlayer = "Buyer",
                Resource = MultiplayerContractResource.FreshWater,
                UnitsPerTick = 77,
                EffectiveUnitsPerTick = 70,
                PricePerTick = 99,
                CreatedUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        };

        var line = MultiplayerProtocolCodec.SerializeContracts(contracts);
        var ok = MultiplayerProtocolCodec.TryParseContracts(line, out var parsed);

        Assert.True(ok);
        Assert.Single(parsed);
        Assert.Equal("c1", parsed[0].Id);
        Assert.Equal(MultiplayerContractResource.FreshWater, parsed[0].Resource);
        Assert.Equal(70, parsed[0].EffectiveUnitsPerTick);
    }

    [Fact]
    public void Ping_RoundTrip_Works()
    {
        var req = MultiplayerProtocolCodec.SerializePingRequest(12345);
        var reqOk = MultiplayerProtocolCodec.TryParsePingRequest(req, out var reqId);

        var rsp = MultiplayerProtocolCodec.SerializePingResponse(67890);
        var rspOk = MultiplayerProtocolCodec.TryParsePingResponse(rsp, out var rspId);

        Assert.True(reqOk);
        Assert.Equal(12345, reqId);
        Assert.True(rspOk);
        Assert.Equal(67890, rspId);
    }

    [Fact]
    public void Parse_InvalidOrTruncatedPayloads_ReturnFalse()
    {
        var badState = MultiplayerProtocolCodec.TryParseState("STATE|only_name", out _);
        var badPingReq = MultiplayerProtocolCodec.TryParsePingRequest("PINGREQ|NaN", out _);
        var badPingRsp = MultiplayerProtocolCodec.TryParsePingResponse("PINGRSP", out _);
        var badDecision = MultiplayerProtocolCodec.TryParseContractDecision("CONTRACTDECISION|id|actor", out _);
        var badCancel = MultiplayerProtocolCodec.TryParseContractCancel("CONTRACTCANCEL|id_only", out _);
        var badRequest = MultiplayerProtocolCodec.TryParseContractRequest("CONTRACTREQ|s|b|x|y|z", out _);

        Assert.False(badState);
        Assert.False(badPingReq);
        Assert.False(badPingRsp);
        Assert.False(badDecision);
        Assert.False(badCancel);
        Assert.False(badRequest);
    }

    [Fact]
    public void Parse_WrongMessageType_ReturnFalse()
    {
        var wrongState = MultiplayerProtocolCodec.TryParseState("LIST|abc", out _);
        var wrongContracts = MultiplayerProtocolCodec.TryParseContracts("STATE|abc", out _);
        var wrongProposals = MultiplayerProtocolCodec.TryParseProposals("PINGREQ|1", out _);
        var wrongSettles = MultiplayerProtocolCodec.TryParseSettlements("CONTRACTS|x", out _);

        Assert.False(wrongState);
        Assert.False(wrongContracts);
        Assert.False(wrongProposals);
        Assert.False(wrongSettles);
    }

    [Fact]
    public void Proposals_RoundTrip_PublicOfferPreservesEmptyBuyer()
    {
        var proposals = new List<MultiplayerContractProposal>
        {
            new MultiplayerContractProposal
            {
                Id = "p-pub",
                SellerPlayer = "Alice",
                BuyerPlayer = string.Empty,
                Resource = MultiplayerContractResource.Electricity,
                UnitsPerTick = 500,
                PricePerTick = 200,
                CreatedUtc = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)
            }
        };

        var line = MultiplayerProtocolCodec.SerializeProposals(proposals);
        var ok = MultiplayerProtocolCodec.TryParseProposals(line, out var parsed);

        Assert.True(ok);
        Assert.Single(parsed);
        Assert.Equal("Alice", parsed[0].SellerPlayer);
        Assert.Equal(string.Empty, parsed[0].BuyerPlayer);
    }

    [Fact]
    public void Notice_RoundTrip_PreservesMessage()
    {
        var line = MultiplayerProtocolCodec.SerializeNotice("Error: Seller has no exportable surplus.");
        var ok = MultiplayerProtocolCodec.TryParseNotice(line, out var message);

        Assert.True(ok);
        Assert.Equal("Error: Seller has no exportable surplus.", message);
    }

    [Fact]
    public void Auth_And_Chat_RoundTrip_Works()
    {
        var authLine = MultiplayerProtocolCodec.SerializeAuth("p@ss|word 123");
        Assert.True(MultiplayerProtocolCodec.TryParseAuth(authLine, out var pwd));
        Assert.Equal("p@ss|word 123", pwd);

        var chatLine = MultiplayerProtocolCodec.SerializeChat("Alice", "Hello | world!", isSystem: true);
        Assert.True(MultiplayerProtocolCodec.TryParseChat(chatLine, out var chat));
        Assert.Equal("Alice", chat.Sender);
        Assert.True(chat.IsSystem);
        Assert.Equal("Hello | world!", chat.Message);
    }

    [Fact]
    public void Snapshot_And_Visit_Messages_RoundTrip_Works()
    {
        var snapReq = MultiplayerProtocolCodec.SerializeSnapRequest("Alice", "Bob");
        Assert.True(MultiplayerProtocolCodec.TryParseSnapRequest(snapReq, out var sr, out var st));
        Assert.Equal("Alice", sr);
        Assert.Equal("Bob", st);

        var snapData = MultiplayerProtocolCodec.SerializeSnapData("Bob", "Alice", "YWJj");
        Assert.True(MultiplayerProtocolCodec.TryParseSnapData(snapData, out var sf, out var sto, out var b64));
        Assert.Equal("Bob", sf);
        Assert.Equal("Alice", sto);
        Assert.Equal("YWJj", b64);

        var vReq = MultiplayerProtocolCodec.SerializeVisitRequest("Alice", "Bob");
        Assert.True(MultiplayerProtocolCodec.TryParseVisitRequest(vReq, out var vr, out var vt));
        Assert.Equal("Alice", vr);
        Assert.Equal("Bob", vt);

        var vStart = MultiplayerProtocolCodec.SerializeVisitStart("tid1", "Bob", "Alice", "CitySave", 1024, 3);
        Assert.True(MultiplayerProtocolCodec.TryParseVisitStart(vStart, out var vs));
        Assert.Equal("tid1", vs.TransferId);
        Assert.Equal(1024, vs.TotalBytes);
        Assert.Equal(3, vs.TotalChunks);

        var vChunk = MultiplayerProtocolCodec.SerializeVisitChunk("tid1", 2, "ZGVm");
        Assert.True(MultiplayerProtocolCodec.TryParseVisitChunk(vChunk, out var vc));
        Assert.Equal(2, vc.ChunkIndex);
        Assert.Equal("ZGVm", vc.Base64Chunk);

        var vEnd = MultiplayerProtocolCodec.SerializeVisitEnd("tid1", "Bob", "Alice");
        Assert.True(MultiplayerProtocolCodec.TryParseVisitEnd(vEnd, out var veid, out var vef, out var vet));
        Assert.Equal("tid1", veid);
        Assert.Equal("Bob", vef);
        Assert.Equal("Alice", vet);

        var vErr = MultiplayerProtocolCodec.SerializeVisitError("Bob", "Alice", "Too big");
        Assert.True(MultiplayerProtocolCodec.TryParseVisitError(vErr, out var erf, out var ert, out var err));
        Assert.Equal("Bob", erf);
        Assert.Equal("Alice", ert);
        Assert.Equal("Too big", err);
    }

    [Fact]
    public void State_And_Snapshot_RoundTrip_RoadBorders_And_BackwardCompat()
    {
        var state = new MultiplayerResourceState
        {
            Name = "RoadCity",
            Money = 5000,
            Population = 1200,
            HasElectricityOutsideConnection = true,
            HasRoadOutsideConnection = true,
            RoadOutsideConnectionCount = 4,
            SimulationDateText = "2028-05"
        };

        var stateLine = MultiplayerProtocolCodec.SerializeState(state);
        Assert.True(MultiplayerProtocolCodec.TryParseState(stateLine, out var parsedState));
        Assert.True(parsedState.HasRoadOutsideConnection);
        Assert.Equal(4, parsedState.RoadOutsideConnectionCount);

        var listLine = MultiplayerProtocolCodec.SerializeSnapshot(new List<MultiplayerResourceState> { state });
        Assert.True(MultiplayerProtocolCodec.TryParseSnapshot(listLine, out var parsedList));
        Assert.Single(parsedList);
        Assert.True(parsedList[0].HasRoadOutsideConnection);
        Assert.Equal(4, parsedList[0].RoadOutsideConnectionCount);

        // Legacy v1.50 STATE without road border fields still parses cleanly
        var legacy = "STATE|LegacyCity|100|200|300|200|180|100|80|70|90|50|45|15|0|1|2027-01|1|0|1|20|30|15";
        Assert.True(MultiplayerProtocolCodec.TryParseState(legacy, out var legacyParsed));
        Assert.False(legacyParsed.HasRoadOutsideConnection);
        Assert.Equal(0, legacyParsed.RoadOutsideConnectionCount);
    }

    [Fact]
    public void RoadFlow_And_RealTimeVisit_Messages_RoundTrip_Works()
    {
        var flowLine = MultiplayerProtocolCodec.SerializeRoadFlow(new MultiplayerProtocolCodec.RoadFlowMessage
        {
            FromPlayer = "City A",
            ToPlayer = "City B",
            Cars = 5,
            Trucks = 2,
            BorderDir = 1,
            CargoResource = 3
        });
        Assert.True(MultiplayerProtocolCodec.TryParseRoadFlow(flowLine, out var flow));
        Assert.Equal("City A", flow.FromPlayer);
        Assert.Equal("City B", flow.ToPlayer);
        Assert.Equal(5, flow.Cars);
        Assert.Equal(2, flow.Trucks);
        Assert.Equal(1, flow.BorderDir);
        Assert.Equal(3, flow.CargoResource);

        var joinLine = MultiplayerProtocolCodec.SerializeVisitJoin("Guest", "Host");
        Assert.True(MultiplayerProtocolCodec.TryParseVisitJoin(joinLine, out var jv, out var jh));
        Assert.Equal("Guest", jv);
        Assert.Equal("Host", jh);

        var leaveLine = MultiplayerProtocolCodec.SerializeVisitLeave("Guest", "Host");
        Assert.True(MultiplayerProtocolCodec.TryParseVisitLeave(leaveLine, out var lv, out var lh));
        Assert.Equal("Guest", lv);
        Assert.Equal("Host", lh);

        var camLine = MultiplayerProtocolCodec.SerializeCamSync(new MultiplayerProtocolCodec.CameraSyncMessage
        {
            HostPlayer = "Host",
            PivotX = 12.5f, PivotY = 34.25f, PivotZ = -56.75f,
            PosX = 100f, PosY = 200f, PosZ = -300f,
            AngleX = 45.5f, AngleY = 32.0f,
            Zoom = 420.5f,
            IsPaused = false,
            SimSpeed = 3
        });
        Assert.True(MultiplayerProtocolCodec.TryParseCamSync(camLine, out var cam));
        Assert.Equal("Host", cam.HostPlayer);
        Assert.Equal(12.5f, cam.PivotX);
        Assert.Equal(-56.75f, cam.PivotZ);
        Assert.Equal(420.5f, cam.Zoom);
        Assert.False(cam.IsPaused);
        Assert.Equal(3, cam.SimSpeed);

        var objLine = MultiplayerProtocolCodec.SerializeWorldObjectAdd(new MultiplayerProtocolCodec.WorldObjectAddMessage
        {
            HostPlayer = "Host",
            PrefabType = "BuildingPrefab",
            PrefabName = "SmallFireStation01",
            PosX = 10.5f, PosY = 1.25f, PosZ = -20.5f,
            RotX = 0f, RotY = 0.7071f, RotZ = 0f, RotW = 0.7071f,
            Elevation = 0f
        });
        Assert.True(MultiplayerProtocolCodec.TryParseWorldObjectAdd(objLine, out var obj));
        Assert.Equal("BuildingPrefab", obj.PrefabType);
        Assert.Equal("SmallFireStation01", obj.PrefabName);
        Assert.Equal(10.5f, obj.PosX);

        var netLine = MultiplayerProtocolCodec.SerializeWorldNetAdd(new MultiplayerProtocolCodec.WorldNetAddMessage
        {
            HostPlayer = "Host",
            PrefabType = "RoadPrefab",
            PrefabName = "Small Road",
            Ax = 0f, Ay = 0f, Az = 0f,
            Bx = 10f, By = 0f, Bz = 5f,
            Cx = 20f, Cy = 0f, Cz = 5f,
            Dx = 30f, Dy = 0f, Dz = 0f,
            Elev0 = 0f, Elev1 = 10f
        });
        Assert.True(MultiplayerProtocolCodec.TryParseWorldNetAdd(netLine, out var net));
        Assert.Equal("RoadPrefab", net.PrefabType);
        Assert.Equal("Small Road", net.PrefabName);
        Assert.Equal(30f, net.Dx);
        Assert.Equal(10f, net.Elev1);

        var delLine = MultiplayerProtocolCodec.SerializeWorldEntityDelete(new MultiplayerProtocolCodec.WorldEntityDeleteMessage
        {
            HostPlayer = "Host",
            Kind = "N",
            PrefabName = "Small Road",
            X = 15.25f, Y = 0f, Z = 2.5f
        });
        Assert.True(MultiplayerProtocolCodec.TryParseWorldEntityDelete(delLine, out var del));
        Assert.Equal("N", del.Kind);
        Assert.Equal("Small Road", del.PrefabName);
        Assert.Equal(15.25f, del.X);
    }

    [Fact]
    public void V170_Extended_State_Transit_Zone_Ping_Coop_And_ModSync_Work()
    {
        var state = new MultiplayerResourceState
        {
            Name = "HubCity",
            HasRoadOutsideConnection = true,
            RoadOutsideConnectionCount = 3,
            HasTrainOutsideConnection = true,
            HasShipOutsideConnection = true,
            HasAirOutsideConnection = true,
            CrossCityTradeIncome = 2450
        };

        var stateLine = MultiplayerProtocolCodec.SerializeState(state);
        Assert.True(MultiplayerProtocolCodec.TryParseState(stateLine, out var parsedState));
        Assert.True(parsedState.HasTrainOutsideConnection);
        Assert.True(parsedState.HasShipOutsideConnection);
        Assert.True(parsedState.HasAirOutsideConnection);
        Assert.Equal(2450, parsedState.CrossCityTradeIncome);

        var listLine = MultiplayerProtocolCodec.SerializeSnapshot(new List<MultiplayerResourceState> { state });
        Assert.True(MultiplayerProtocolCodec.TryParseSnapshot(listLine, out var parsedList));
        Assert.Single(parsedList);
        Assert.True(parsedList[0].HasTrainOutsideConnection);
        Assert.True(parsedList[0].HasAirOutsideConnection);
        Assert.Equal(2450, parsedList[0].CrossCityTradeIncome);

        // 8-field multi-modal ROADFLOW
        var flowLine = MultiplayerProtocolCodec.SerializeRoadFlow(new MultiplayerProtocolCodec.RoadFlowMessage
        {
            FromPlayer = "A", ToPlayer = "B", Cars = 1, Trucks = 0, BorderDir = 2, CargoResource = 0, TransitMode = 3
        });
        Assert.True(MultiplayerProtocolCodec.TryParseRoadFlow(flowLine, out var flow));
        Assert.Equal(3, flow.TransitMode);

        // v1.60 7-field ROADFLOW backward compatibility
        Assert.True(MultiplayerProtocolCodec.TryParseRoadFlow("ROADFLOW|A|B|2|1|0|0", out var legacyFlow));
        Assert.Equal(0, legacyFlow.TransitMode);
        Assert.Equal(2, legacyFlow.Cars);

        // WORLDZONE
        var zoneLine = MultiplayerProtocolCodec.SerializeWorldZoneUpdate(new MultiplayerProtocolCodec.WorldZoneUpdateMessage
        {
            HostPlayer = "Host", BlockX = 1.5f, BlockY = 2.5f, BlockZ = -3.5f,
            SizeX = 4, SizeY = 6, PaletteCsv = ",Residential Low", CellsRle = "0x12,1x12"
        });
        Assert.True(MultiplayerProtocolCodec.TryParseWorldZoneUpdate(zoneLine, out var zone));
        Assert.Equal(4, zone.SizeX);
        Assert.Equal("0x12,1x12", zone.CellsRle);

        // MAPPIN
        var pingLine = MultiplayerProtocolCodec.SerializeMapPing(new MultiplayerProtocolCodec.MapPingMessage
        {
            SenderPlayer = "Guest", TargetHost = "Host", X = 10f, Y = 20f, Z = 30f, Label = "Build ramp here"
        });
        Assert.True(MultiplayerProtocolCodec.TryParseMapPing(pingLine, out var ping));
        Assert.Equal("Build ramp here", ping.Label);
        Assert.Equal(30f, ping.Z);

        // COOPSTATE
        var coopLine = MultiplayerProtocolCodec.SerializeCoopState("Host", true);
        Assert.True(MultiplayerProtocolCodec.TryParseCoopState(coopLine, out var ch, out var ce));
        Assert.Equal("Host", ch);
        Assert.True(ce);

        // MODLIST & ModSyncComparer
        var hostMods = new List<MultiplayerProtocolCodec.SyncedModEntry>
        {
            new MultiplayerProtocolCodec.SyncedModEntry { Id = "174115", Name = "MultiSkyLines II Continued", Version = "1.70", IsLocal = false },
            new MultiplayerProtocolCodec.SyncedModEntry { Id = "74324", Name = "Move It", Version = "0.5.0", IsLocal = false },
            new MultiplayerProtocolCodec.SyncedModEntry { Id = "75816", Name = "Anarchy", Version = "1.7.0", IsLocal = false }
        };
        var localMods = new List<MultiplayerProtocolCodec.SyncedModEntry>
        {
            new MultiplayerProtocolCodec.SyncedModEntry { Id = "174115", Name = "MultiSkyLines II Continued", Version = "1.60", IsLocal = false },
            new MultiplayerProtocolCodec.SyncedModEntry { Id = "74324", Name = "Move It", Version = "0.4.9", IsLocal = false },
            new MultiplayerProtocolCodec.SyncedModEntry { Id = "local:Extra", Name = "ExtraTool", Version = "1.0", IsLocal = true }
        };

        var modLine = MultiplayerProtocolCodec.SerializeModList("Host", hostMods);
        Assert.True(MultiplayerProtocolCodec.TryParseModList(modLine, out var modPlayer, out var parsedMods));
        Assert.Equal("Host", modPlayer);
        Assert.Equal(3, parsedMods.Count);

        var report = ModSyncComparer.Compare(parsedMods, localMods);
        Assert.False(report.IsSynced);
        Assert.Equal(2, report.MatchedCount);
        Assert.Single(report.MissingOnLocal);
        Assert.Equal("75816", report.MissingOnLocal[0].Id);
        Assert.Single(report.ExtraOnLocal);
        Assert.Equal("ExtraTool", report.ExtraOnLocal[0].Name);
        Assert.Single(report.VersionMismatches);
        Assert.Contains("Move It", report.VersionMismatches[0]);
    }
}
