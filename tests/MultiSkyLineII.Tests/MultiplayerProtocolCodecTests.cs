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
}
