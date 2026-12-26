using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MultiSkyLineII
{
    internal static class MultiplayerProtocolCodec
    {
        private const string FallbackPlayerName = "Unknown Player";

        internal struct SettlementSyncEvent
        {
            public long Id;
            public string SellerPlayer;
            public string BuyerPlayer;
            public int Payment;
        }

        internal struct ContractDecisionMessage
        {
            public string ProposalId;
            public string ActorCity;
            public bool Accept;
        }

        internal struct ContractCancelMessage
        {
            public string ContractId;
            public string ActorPlayer;
        }

        internal struct ContractRequestMessage
        {
            public string SellerPlayer;
            public string BuyerPlayer;
            public MultiplayerContractResource Resource;
            public int UnitsPerTick;
            public int PricePerTick;
        }

        private static string NormalizePlayerName(string playerName)
        {
            return string.IsNullOrWhiteSpace(playerName) ? FallbackPlayerName : playerName.Trim();
        }

        public static string SerializeState(MultiplayerResourceState state)
        {
            var encoded = Uri.EscapeDataString(NormalizePlayerName(state.Name));
            var encodedDate = Uri.EscapeDataString(state.SimulationDateText ?? string.Empty);
            return $"STATE|{encoded}|{state.Money}|{state.Population}|{state.ElectricityProduction}|{state.ElectricityConsumption}|{state.ElectricityFulfilledConsumption}|{state.FreshWaterCapacity}|{state.FreshWaterConsumption}|{state.FreshWaterFulfilledConsumption}|{state.SewageCapacity}|{state.SewageConsumption}|{state.SewageFulfilledConsumption}|{state.PingMs}|{(state.IsPaused ? 1 : 0)}|{state.SimulationSpeed}|{encodedDate}|{(state.HasElectricityOutsideConnection ? 1 : 0)}|{(state.HasWaterOutsideConnection ? 1 : 0)}|{(state.HasSewageOutsideConnection ? 1 : 0)}|{state.GarbageProduction}|{state.GarbageProcessingCapacity}|{state.GarbageProcessed}|{(state.HasRoadOutsideConnection ? 1 : 0)}|{state.RoadOutsideConnectionCount}";
        }

        public static bool TryParseState(string line, out MultiplayerResourceState state)
        {
            state = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length < 14 || !string.Equals(parts[0], "STATE", StringComparison.Ordinal))
                return false;

            if (!int.TryParse(parts[2], out var money) ||
                !int.TryParse(parts[3], out var population) ||
                !int.TryParse(parts[4], out var electricityProduction) ||
                !int.TryParse(parts[5], out var electricityConsumption) ||
                !int.TryParse(parts[6], out var electricityFulfilledConsumption) ||
                !int.TryParse(parts[7], out var freshWaterCapacity) ||
                !int.TryParse(parts[8], out var freshWaterConsumption) ||
                !int.TryParse(parts[9], out var freshWaterFulfilledConsumption) ||
                !int.TryParse(parts[10], out var sewageCapacity) ||
                !int.TryParse(parts[11], out var sewageConsumption) ||
                !int.TryParse(parts[12], out var sewageFulfilledConsumption) ||
                !int.TryParse(parts[13], out var pingMs))
                return false;

            var isPaused = false;
            var simulationSpeed = 0;
            var simulationDateText = string.Empty;
            var hasElectricityOutside = false;
            var hasWaterOutside = false;
            var hasSewageOutside = false;
            var garbageProduction = 0;
            var garbageProcessingCapacity = 0;
            var garbageProcessed = 0;
            var hasRoadOutside = false;
            var roadOutsideCount = 0;
            if (parts.Length >= 17)
            {
                if (int.TryParse(parts[14], out var pausedFlag))
                {
                    isPaused = pausedFlag != 0;
                }

                if (int.TryParse(parts[15], out var parsedSpeed))
                {
                    simulationSpeed = Math.Max(0, parsedSpeed);
                }

                simulationDateText = Uri.UnescapeDataString(parts[16] ?? string.Empty);
            }

            if (parts.Length >= 20)
            {
                hasElectricityOutside = string.Equals(parts[17], "1", StringComparison.Ordinal);
                hasWaterOutside = string.Equals(parts[18], "1", StringComparison.Ordinal);
                hasSewageOutside = string.Equals(parts[19], "1", StringComparison.Ordinal);
            }

            if (parts.Length >= 23)
            {
                _ = int.TryParse(parts[20], out garbageProduction);
                _ = int.TryParse(parts[21], out garbageProcessingCapacity);
                _ = int.TryParse(parts[22], out garbageProcessed);
            }

            if (parts.Length >= 25)
            {
                hasRoadOutside = string.Equals(parts[23], "1", StringComparison.Ordinal);
                _ = int.TryParse(parts[24], out roadOutsideCount);
                if (roadOutsideCount < 0) roadOutsideCount = 0;
            }

            state = new MultiplayerResourceState
            {
                Name = NormalizePlayerName(Uri.UnescapeDataString(parts[1])),
                Money = money,
                Population = population,
                ElectricityProduction = electricityProduction,
                ElectricityConsumption = electricityConsumption,
                ElectricityFulfilledConsumption = electricityFulfilledConsumption,
                FreshWaterCapacity = freshWaterCapacity,
                FreshWaterConsumption = freshWaterConsumption,
                FreshWaterFulfilledConsumption = freshWaterFulfilledConsumption,
                SewageCapacity = sewageCapacity,
                SewageConsumption = sewageConsumption,
                SewageFulfilledConsumption = sewageFulfilledConsumption,
                GarbageProduction = garbageProduction,
                GarbageProcessingCapacity = garbageProcessingCapacity,
                GarbageProcessed = garbageProcessed,
                PingMs = pingMs,
                HasElectricityOutsideConnection = hasElectricityOutside,
                HasWaterOutsideConnection = hasWaterOutside,
                HasSewageOutsideConnection = hasSewageOutside,
                HasRoadOutsideConnection = hasRoadOutside,
                RoadOutsideConnectionCount = roadOutsideCount,
                IsPaused = isPaused,
                SimulationSpeed = simulationSpeed,
                SimulationDateText = simulationDateText,
                TimestampUtc = DateTime.UtcNow
            };
            return true;
        }

        public static string SerializeSnapshot(IReadOnlyList<MultiplayerResourceState> states)
        {
            var entries = states
                .Select(s => $"{Uri.EscapeDataString(s.Name ?? "Unknown")},{s.Money},{s.Population},{s.ElectricityProduction},{s.ElectricityConsumption},{s.ElectricityFulfilledConsumption},{s.FreshWaterCapacity},{s.FreshWaterConsumption},{s.FreshWaterFulfilledConsumption},{s.SewageCapacity},{s.SewageConsumption},{s.SewageFulfilledConsumption},{s.PingMs},{(s.IsPaused ? 1 : 0)},{s.SimulationSpeed},{Uri.EscapeDataString(s.SimulationDateText ?? string.Empty)},{(s.HasElectricityOutsideConnection ? 1 : 0)},{(s.HasWaterOutsideConnection ? 1 : 0)},{(s.HasSewageOutsideConnection ? 1 : 0)},{s.GarbageProduction},{s.GarbageProcessingCapacity},{s.GarbageProcessed},{(s.HasRoadOutsideConnection ? 1 : 0)},{s.RoadOutsideConnectionCount}")
                .ToArray();
            return "LIST|" + string.Join("|", entries);
        }

        public static bool TryParseSnapshot(string line, out List<MultiplayerResourceState> states)
        {
            states = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length < 2 || !string.Equals(parts[0], "LIST", StringComparison.Ordinal))
                return false;

            var parsed = new List<MultiplayerResourceState>();
            for (var i = 1; i < parts.Length; i++)
            {
                var entry = parts[i].Split(',');
                if (entry.Length < 13)
                    continue;

                if (!int.TryParse(entry[1], out var money) ||
                    !int.TryParse(entry[2], out var population) ||
                    !int.TryParse(entry[3], out var electricityProduction) ||
                    !int.TryParse(entry[4], out var electricityConsumption) ||
                    !int.TryParse(entry[5], out var electricityFulfilledConsumption) ||
                    !int.TryParse(entry[6], out var freshWaterCapacity) ||
                    !int.TryParse(entry[7], out var freshWaterConsumption) ||
                    !int.TryParse(entry[8], out var freshWaterFulfilledConsumption) ||
                    !int.TryParse(entry[9], out var sewageCapacity) ||
                    !int.TryParse(entry[10], out var sewageConsumption) ||
                    !int.TryParse(entry[11], out var sewageFulfilledConsumption) ||
                    !int.TryParse(entry[12], out var pingMs))
                    continue;

                var isPaused = false;
                var simulationSpeed = 0;
                var simulationDateText = string.Empty;
                var hasElectricityOutside = false;
                var hasWaterOutside = false;
                var hasSewageOutside = false;
                var garbageProduction = 0;
                var garbageProcessingCapacity = 0;
                var garbageProcessed = 0;
                if (entry.Length >= 16)
                {
                    if (int.TryParse(entry[13], out var pausedFlag))
                    {
                        isPaused = pausedFlag != 0;
                    }

                    if (int.TryParse(entry[14], out var parsedSpeed))
                    {
                        simulationSpeed = Math.Max(0, parsedSpeed);
                    }

                    simulationDateText = Uri.UnescapeDataString(entry[15] ?? string.Empty);
                }

                if (entry.Length >= 19)
                {
                    hasElectricityOutside = string.Equals(entry[16], "1", StringComparison.Ordinal);
                    hasWaterOutside = string.Equals(entry[17], "1", StringComparison.Ordinal);
                    hasSewageOutside = string.Equals(entry[18], "1", StringComparison.Ordinal);
                }

                if (entry.Length >= 22)
                {
                    _ = int.TryParse(entry[19], out garbageProduction);
                    _ = int.TryParse(entry[20], out garbageProcessingCapacity);
                    _ = int.TryParse(entry[21], out garbageProcessed);
                }

                var hasRoadOutside = false;
                var roadOutsideCount = 0;
                if (entry.Length >= 24)
                {
                    hasRoadOutside = string.Equals(entry[22], "1", StringComparison.Ordinal);
                    _ = int.TryParse(entry[23], out roadOutsideCount);
                    if (roadOutsideCount < 0) roadOutsideCount = 0;
                }

                parsed.Add(new MultiplayerResourceState
                {
                    Name = NormalizePlayerName(Uri.UnescapeDataString(entry[0])),
                    Money = money,
                    Population = population,
                    ElectricityProduction = electricityProduction,
                    ElectricityConsumption = electricityConsumption,
                    ElectricityFulfilledConsumption = electricityFulfilledConsumption,
                    FreshWaterCapacity = freshWaterCapacity,
                    FreshWaterConsumption = freshWaterConsumption,
                    FreshWaterFulfilledConsumption = freshWaterFulfilledConsumption,
                    SewageCapacity = sewageCapacity,
                    SewageConsumption = sewageConsumption,
                    SewageFulfilledConsumption = sewageFulfilledConsumption,
                    GarbageProduction = garbageProduction,
                    GarbageProcessingCapacity = garbageProcessingCapacity,
                    GarbageProcessed = garbageProcessed,
                    PingMs = pingMs,
                    HasElectricityOutsideConnection = hasElectricityOutside,
                    HasWaterOutsideConnection = hasWaterOutside,
                    HasSewageOutsideConnection = hasSewageOutside,
                    HasRoadOutsideConnection = hasRoadOutside,
                    RoadOutsideConnectionCount = roadOutsideCount,
                    IsPaused = isPaused,
                    SimulationSpeed = simulationSpeed,
                    SimulationDateText = simulationDateText,
                    TimestampUtc = DateTime.UtcNow
                });
            }

            states = parsed;
            return true;
        }

        public static string SerializeContracts(IReadOnlyList<MultiplayerContract> contracts)
        {
            if (contracts.Count == 0)
                return "CONTRACTS";

            var entries = contracts
                .Select(c => string.Join(",",
                    Uri.EscapeDataString(c.Id ?? string.Empty),
                    Uri.EscapeDataString(c.SellerPlayer ?? string.Empty),
                    Uri.EscapeDataString(c.BuyerPlayer ?? string.Empty),
                    (int)c.Resource,
                    c.UnitsPerTick,
                    c.EffectiveUnitsPerTick,
                    c.PricePerTick,
                    c.CreatedUtc.Ticks))
                .ToArray();
            return "CONTRACTS|" + string.Join("|", entries);
        }

        public static bool TryParseContracts(string line, out List<MultiplayerContract> contracts)
        {
            contracts = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length < 1 || !string.Equals(parts[0], "CONTRACTS", StringComparison.Ordinal))
                return false;

            var parsed = new List<MultiplayerContract>();
            for (var i = 1; i < parts.Length; i++)
            {
                var fields = parts[i].Split(',');
                if (fields.Length < 7)
                    continue;
                if (!int.TryParse(fields[3], out var resourceId) ||
                    !int.TryParse(fields[4], out var unitsPerTick))
                    continue;

                var effectiveUnitsPerTick = unitsPerTick;
                var pricePerTick = 0;
                var createdTicks = 0L;
                if (fields.Length >= 8)
                {
                    if (!int.TryParse(fields[5], out effectiveUnitsPerTick) ||
                        !int.TryParse(fields[6], out pricePerTick) ||
                        !long.TryParse(fields[7], out createdTicks))
                        continue;
                }
                else
                {
                    if (!int.TryParse(fields[5], out pricePerTick) ||
                        !long.TryParse(fields[6], out createdTicks))
                        continue;
                    effectiveUnitsPerTick = unitsPerTick;
                }

                parsed.Add(new MultiplayerContract
                {
                    Id = Uri.UnescapeDataString(fields[0]),
                    SellerPlayer = NormalizePlayerName(Uri.UnescapeDataString(fields[1])),
                    BuyerPlayer = string.IsNullOrWhiteSpace(fields[2]) ? string.Empty : NormalizePlayerName(Uri.UnescapeDataString(fields[2])),
                    Resource = Enum.IsDefined(typeof(MultiplayerContractResource), resourceId)
                        ? (MultiplayerContractResource)resourceId
                        : MultiplayerContractResource.Electricity,
                    UnitsPerTick = unitsPerTick,
                    EffectiveUnitsPerTick = Math.Max(0, effectiveUnitsPerTick),
                    PricePerTick = pricePerTick,
                    CreatedUtc = new DateTime(createdTicks, DateTimeKind.Utc)
                });
            }

            contracts = parsed;
            return true;
        }

        public static string SerializeProposals(IReadOnlyList<MultiplayerContractProposal> proposals)
        {
            if (proposals.Count == 0)
                return "PROPOSALS";

            var entries = proposals
                .Select(p => string.Join(",",
                    Uri.EscapeDataString(p.Id ?? string.Empty),
                    Uri.EscapeDataString(p.SellerPlayer ?? string.Empty),
                    Uri.EscapeDataString(p.BuyerPlayer ?? string.Empty),
                    (int)p.Resource,
                    p.UnitsPerTick,
                    p.PricePerTick,
                    p.CreatedUtc.Ticks))
                .ToArray();
            return "PROPOSALS|" + string.Join("|", entries);
        }

        public static bool TryParseProposals(string line, out List<MultiplayerContractProposal> proposals)
        {
            proposals = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length < 1 || !string.Equals(parts[0], "PROPOSALS", StringComparison.Ordinal))
                return false;

            var parsed = new List<MultiplayerContractProposal>();
            for (var i = 1; i < parts.Length; i++)
            {
                var fields = parts[i].Split(',');
                if (fields.Length != 7)
                    continue;

                if (!int.TryParse(fields[3], out var resourceId) ||
                    !int.TryParse(fields[4], out var unitsPerTick) ||
                    !int.TryParse(fields[5], out var pricePerTick) ||
                    !long.TryParse(fields[6], out var createdTicks))
                    continue;

                parsed.Add(new MultiplayerContractProposal
                {
                    Id = Uri.UnescapeDataString(fields[0]),
                    SellerPlayer = NormalizePlayerName(Uri.UnescapeDataString(fields[1])),
                    BuyerPlayer = string.IsNullOrWhiteSpace(fields[2]) ? string.Empty : NormalizePlayerName(Uri.UnescapeDataString(fields[2])),
                    Resource = Enum.IsDefined(typeof(MultiplayerContractResource), resourceId)
                        ? (MultiplayerContractResource)resourceId
                        : MultiplayerContractResource.Electricity,
                    UnitsPerTick = unitsPerTick,
                    PricePerTick = pricePerTick,
                    CreatedUtc = new DateTime(createdTicks, DateTimeKind.Utc)
                });
            }

            proposals = parsed;
            return true;
        }

        public static string SerializeSettlements(IReadOnlyList<SettlementSyncEvent> settlements, int maxEntries)
        {
            if (settlements.Count == 0)
                return "SETTLES";

            var entries = settlements
                .Skip(Math.Max(0, settlements.Count - maxEntries))
                .Select(s => $"{s.Id},{Uri.EscapeDataString(s.SellerPlayer ?? string.Empty)},{Uri.EscapeDataString(s.BuyerPlayer ?? string.Empty)},{s.Payment}")
                .ToArray();
            return "SETTLES|" + string.Join("|", entries);
        }

        public static bool TryParseSettlements(string line, out List<SettlementSyncEvent> settlements)
        {
            settlements = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length < 1 || !string.Equals(parts[0], "SETTLES", StringComparison.Ordinal))
                return false;

            var parsed = new List<SettlementSyncEvent>();
            for (var i = 1; i < parts.Length; i++)
            {
                var fields = parts[i].Split(',');
                if (fields.Length != 4)
                    continue;

                if (!long.TryParse(fields[0], out var id) ||
                    !int.TryParse(fields[3], out var payment))
                    continue;

                parsed.Add(new SettlementSyncEvent
                {
                    Id = id,
                    SellerPlayer = NormalizePlayerName(Uri.UnescapeDataString(fields[1])),
                    BuyerPlayer = string.IsNullOrWhiteSpace(fields[2]) ? string.Empty : NormalizePlayerName(Uri.UnescapeDataString(fields[2])),
                    Payment = payment
                });
            }

            settlements = parsed;
            return true;
        }

        public static string SerializeContractDecision(string proposalId, string actorCity, bool accept)
        {
            return $"CONTRACTDECISION|{Uri.EscapeDataString(proposalId)}|{Uri.EscapeDataString(actorCity)}|{(accept ? 1 : 0)}";
        }

        public static bool TryParseContractDecision(string line, out ContractDecisionMessage decision)
        {
            decision = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 4 || !string.Equals(parts[0], "CONTRACTDECISION", StringComparison.Ordinal))
                return false;

            if (!int.TryParse(parts[3], out var acceptFlag))
                return false;

            decision = new ContractDecisionMessage
            {
                ProposalId = Uri.UnescapeDataString(parts[1]),
                ActorCity = Uri.UnescapeDataString(parts[2]),
                Accept = acceptFlag == 1
            };
            return true;
        }

        public static string SerializeContractCancel(string contractId, string actorPlayer)
        {
            return $"CONTRACTCANCEL|{Uri.EscapeDataString(contractId)}|{Uri.EscapeDataString(actorPlayer)}";
        }

        public static bool TryParseContractCancel(string line, out ContractCancelMessage cancel)
        {
            cancel = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 3 || !string.Equals(parts[0], "CONTRACTCANCEL", StringComparison.Ordinal))
                return false;

            cancel = new ContractCancelMessage
            {
                ContractId = Uri.UnescapeDataString(parts[1]),
                ActorPlayer = NormalizePlayerName(Uri.UnescapeDataString(parts[2]))
            };
            return true;
        }

        public static string SerializeContractRequest(string sellerPlayer, string buyerPlayer, MultiplayerContractResource resource, int unitsPerTick, int pricePerTick)
        {
            return $"CONTRACTREQ|{Uri.EscapeDataString(sellerPlayer)}|{Uri.EscapeDataString(buyerPlayer)}|{(int)resource}|{unitsPerTick}|{pricePerTick}";
        }

        public static bool TryParseContractRequest(string line, out ContractRequestMessage proposal)
        {
            proposal = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 6 || !string.Equals(parts[0], "CONTRACTREQ", StringComparison.Ordinal))
                return false;

            if (!int.TryParse(parts[3], out var resourceId) ||
                !int.TryParse(parts[4], out var unitsPerTick) ||
                !int.TryParse(parts[5], out var pricePerTick))
                return false;

            proposal = new ContractRequestMessage
            {
                SellerPlayer = NormalizePlayerName(Uri.UnescapeDataString(parts[1])),
                BuyerPlayer = string.IsNullOrWhiteSpace(parts[2]) ? string.Empty : NormalizePlayerName(Uri.UnescapeDataString(parts[2])),
                Resource = Enum.IsDefined(typeof(MultiplayerContractResource), resourceId)
                    ? (MultiplayerContractResource)resourceId
                    : MultiplayerContractResource.Electricity,
                UnitsPerTick = unitsPerTick,
                PricePerTick = pricePerTick
            };
            return true;
        }

        public static string SerializeNotice(string message)
        {
            return $"NOTICE|{Uri.EscapeDataString(message ?? string.Empty)}";
        }

        public static bool TryParseNotice(string line, out string message)
        {
            message = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 2 || !string.Equals(parts[0], "NOTICE", StringComparison.Ordinal))
                return false;

            message = Uri.UnescapeDataString(parts[1] ?? string.Empty);
            return true;
        }

        internal struct ChatMessagePayload
        {
            public string Sender;
            public bool IsSystem;
            public string Message;
        }

        internal struct VisitStartMessage
        {
            public string TransferId;
            public string FromPlayer;
            public string ToPlayer;
            public string SaveName;
            public long TotalBytes;
            public int TotalChunks;
        }

        internal struct VisitChunkMessage
        {
            public string TransferId;
            public int ChunkIndex;
            public string Base64Chunk;
        }

        public static string SerializeAuth(string password)
        {
            return $"AUTH|{Uri.EscapeDataString(password ?? string.Empty)}";
        }

        public static bool TryParseAuth(string line, out string password)
        {
            password = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 2 || !string.Equals(parts[0], "AUTH", StringComparison.Ordinal))
                return false;

            password = Uri.UnescapeDataString(parts[1] ?? string.Empty);
            return true;
        }

        public static string SerializeChat(string sender, string message, bool isSystem)
        {
            return $"CHAT|{Uri.EscapeDataString(sender ?? string.Empty)}|{(isSystem ? 1 : 0)}|{Uri.EscapeDataString(message ?? string.Empty)}";
        }

        public static bool TryParseChat(string line, out ChatMessagePayload chat)
        {
            chat = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 4 || !string.Equals(parts[0], "CHAT", StringComparison.Ordinal))
                return false;

            if (!int.TryParse(parts[2], out var sysFlag))
                return false;

            chat = new ChatMessagePayload
            {
                Sender = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty)),
                IsSystem = sysFlag != 0,
                Message = Uri.UnescapeDataString(parts[3] ?? string.Empty)
            };
            return true;
        }

        public static string SerializeSnapRequest(string requester, string target)
        {
            return $"SNAPREQ|{Uri.EscapeDataString(requester ?? string.Empty)}|{Uri.EscapeDataString(target ?? string.Empty)}";
        }

        public static bool TryParseSnapRequest(string line, out string requester, out string target)
        {
            requester = null;
            target = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 3 || !string.Equals(parts[0], "SNAPREQ", StringComparison.Ordinal))
                return false;

            requester = Uri.UnescapeDataString(parts[1] ?? string.Empty);
            target = Uri.UnescapeDataString(parts[2] ?? string.Empty);
            return true;
        }

        public static string SerializeSnapData(string from, string to, string base64Jpeg)
        {
            return $"SNAPDATA|{Uri.EscapeDataString(from ?? string.Empty)}|{Uri.EscapeDataString(to ?? string.Empty)}|{base64Jpeg ?? string.Empty}";
        }

        public static bool TryParseSnapData(string line, out string from, out string to, out string base64Jpeg)
        {
            from = null;
            to = null;
            base64Jpeg = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 4 || !string.Equals(parts[0], "SNAPDATA", StringComparison.Ordinal))
                return false;

            from = Uri.UnescapeDataString(parts[1] ?? string.Empty);
            to = Uri.UnescapeDataString(parts[2] ?? string.Empty);
            base64Jpeg = parts[3] ?? string.Empty;
            return true;
        }

        public static string SerializeVisitRequest(string requester, string target)
        {
            return $"VISITREQ|{Uri.EscapeDataString(requester ?? string.Empty)}|{Uri.EscapeDataString(target ?? string.Empty)}";
        }

        public static bool TryParseVisitRequest(string line, out string requester, out string target)
        {
            requester = null;
            target = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 3 || !string.Equals(parts[0], "VISITREQ", StringComparison.Ordinal))
                return false;

            requester = Uri.UnescapeDataString(parts[1] ?? string.Empty);
            target = Uri.UnescapeDataString(parts[2] ?? string.Empty);
            return true;
        }

        public static string SerializeVisitStart(string transferId, string from, string to, string saveName, long totalBytes, int totalChunks)
        {
            return $"VISITSTART|{Uri.EscapeDataString(transferId ?? string.Empty)}|{Uri.EscapeDataString(from ?? string.Empty)}|{Uri.EscapeDataString(to ?? string.Empty)}|{Uri.EscapeDataString(saveName ?? string.Empty)}|{totalBytes}|{totalChunks}";
        }

        public static bool TryParseVisitStart(string line, out VisitStartMessage start)
        {
            start = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 7 || !string.Equals(parts[0], "VISITSTART", StringComparison.Ordinal))
                return false;

            if (!long.TryParse(parts[5], out var totalBytes) || !int.TryParse(parts[6], out var totalChunks))
                return false;

            start = new VisitStartMessage
            {
                TransferId = Uri.UnescapeDataString(parts[1] ?? string.Empty),
                FromPlayer = Uri.UnescapeDataString(parts[2] ?? string.Empty),
                ToPlayer = Uri.UnescapeDataString(parts[3] ?? string.Empty),
                SaveName = Uri.UnescapeDataString(parts[4] ?? string.Empty),
                TotalBytes = totalBytes,
                TotalChunks = totalChunks
            };
            return true;
        }

        public static string SerializeVisitChunk(string transferId, int chunkIndex, string base64Chunk)
        {
            return $"VISITCHUNK|{Uri.EscapeDataString(transferId ?? string.Empty)}|{chunkIndex}|{base64Chunk ?? string.Empty}";
        }

        public static bool TryParseVisitChunk(string line, out VisitChunkMessage chunk)
        {
            chunk = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 4 || !string.Equals(parts[0], "VISITCHUNK", StringComparison.Ordinal))
                return false;

            if (!int.TryParse(parts[2], out var index))
                return false;

            chunk = new VisitChunkMessage
            {
                TransferId = Uri.UnescapeDataString(parts[1] ?? string.Empty),
                ChunkIndex = index,
                Base64Chunk = parts[3] ?? string.Empty
            };
            return true;
        }

        public static string SerializeVisitEnd(string transferId, string from, string to)
        {
            return $"VISITEND|{Uri.EscapeDataString(transferId ?? string.Empty)}|{Uri.EscapeDataString(from ?? string.Empty)}|{Uri.EscapeDataString(to ?? string.Empty)}";
        }

        public static bool TryParseVisitEnd(string line, out string transferId, out string from, out string to)
        {
            transferId = null;
            from = null;
            to = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 4 || !string.Equals(parts[0], "VISITEND", StringComparison.Ordinal))
                return false;

            transferId = Uri.UnescapeDataString(parts[1] ?? string.Empty);
            from = Uri.UnescapeDataString(parts[2] ?? string.Empty);
            to = Uri.UnescapeDataString(parts[3] ?? string.Empty);
            return true;
        }

        public static string SerializeVisitError(string from, string to, string reason)
        {
            return $"VISITERR|{Uri.EscapeDataString(from ?? string.Empty)}|{Uri.EscapeDataString(to ?? string.Empty)}|{Uri.EscapeDataString(reason ?? string.Empty)}";
        }

        public static bool TryParseVisitError(string line, out string from, out string to, out string reason)
        {
            from = null;
            to = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 4 || !string.Equals(parts[0], "VISITERR", StringComparison.Ordinal))
                return false;

            from = Uri.UnescapeDataString(parts[1] ?? string.Empty);
            to = Uri.UnescapeDataString(parts[2] ?? string.Empty);
            reason = Uri.UnescapeDataString(parts[3] ?? string.Empty);
            return true;
        }

        public static string SerializePingRequest(long id)
        {
            return $"PINGREQ|{id}";
        }

        public static string SerializePingResponse(long id)
        {
            return $"PINGRSP|{id}";
        }

        public static bool TryParsePingRequest(string line, out long id)
        {
            id = 0;
            var parts = line.Split('|');
            return parts.Length == 2 &&
                   string.Equals(parts[0], "PINGREQ", StringComparison.Ordinal) &&
                   long.TryParse(parts[1], out id);
        }

        public static bool TryParsePingResponse(string line, out long id)
        {
            id = 0;
            var parts = line.Split('|');
            return parts.Length == 2 &&
                   string.Equals(parts[0], "PINGRSP", StringComparison.Ordinal) &&
                   long.TryParse(parts[1], out id);
        }

        internal struct RoadFlowMessage
        {
            public string FromPlayer;
            public string ToPlayer;
            public int Cars;
            public int Trucks;
            public int BorderDir;
            public int CargoResource;
        }

        internal struct CameraSyncMessage
        {
            public string HostPlayer;
            public float PivotX;
            public float PivotY;
            public float PivotZ;
            public float PosX;
            public float PosY;
            public float PosZ;
            public float AngleX;
            public float AngleY;
            public float Zoom;
            public bool IsPaused;
            public int SimSpeed;
        }

        internal struct WorldObjectAddMessage
        {
            public string HostPlayer;
            public string PrefabType;
            public string PrefabName;
            public float PosX;
            public float PosY;
            public float PosZ;
            public float RotX;
            public float RotY;
            public float RotZ;
            public float RotW;
            public float Elevation;
        }

        internal struct WorldNetAddMessage
        {
            public string HostPlayer;
            public string PrefabType;
            public string PrefabName;
            public float Ax;
            public float Ay;
            public float Az;
            public float Bx;
            public float By;
            public float Bz;
            public float Cx;
            public float Cy;
            public float Cz;
            public float Dx;
            public float Dy;
            public float Dz;
            public float Elev0;
            public float Elev1;
        }

        internal struct WorldEntityDeleteMessage
        {
            public string HostPlayer;
            public string Kind;
            public string PrefabName;
            public float X;
            public float Y;
            public float Z;
        }

        private static string F(float value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static bool TryF(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        public static string SerializeRoadFlow(RoadFlowMessage msg)
        {
            return $"ROADFLOW|{Uri.EscapeDataString(msg.FromPlayer ?? string.Empty)}|{Uri.EscapeDataString(msg.ToPlayer ?? string.Empty)}|{msg.Cars}|{msg.Trucks}|{msg.BorderDir}|{msg.CargoResource}";
        }

        public static bool TryParseRoadFlow(string line, out RoadFlowMessage msg)
        {
            msg = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 7 || !string.Equals(parts[0], "ROADFLOW", StringComparison.Ordinal))
                return false;

            if (!int.TryParse(parts[3], out var cars) ||
                !int.TryParse(parts[4], out var trucks) ||
                !int.TryParse(parts[5], out var borderDir) ||
                !int.TryParse(parts[6], out var cargoResource))
                return false;

            msg = new RoadFlowMessage
            {
                FromPlayer = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty)),
                ToPlayer = string.IsNullOrWhiteSpace(parts[2]) ? string.Empty : NormalizePlayerName(Uri.UnescapeDataString(parts[2])),
                Cars = Math.Max(0, cars),
                Trucks = Math.Max(0, trucks),
                BorderDir = ((borderDir % 4) + 4) % 4,
                CargoResource = cargoResource
            };
            return true;
        }

        public static string SerializeVisitJoin(string visitor, string host)
        {
            return $"VISITJOIN|{Uri.EscapeDataString(visitor ?? string.Empty)}|{Uri.EscapeDataString(host ?? string.Empty)}";
        }

        public static bool TryParseVisitJoin(string line, out string visitor, out string host)
        {
            visitor = null;
            host = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 3 || !string.Equals(parts[0], "VISITJOIN", StringComparison.Ordinal))
                return false;

            visitor = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty));
            host = NormalizePlayerName(Uri.UnescapeDataString(parts[2] ?? string.Empty));
            return true;
        }

        public static string SerializeVisitLeave(string visitor, string host)
        {
            return $"VISITLEAVE|{Uri.EscapeDataString(visitor ?? string.Empty)}|{Uri.EscapeDataString(host ?? string.Empty)}";
        }

        public static bool TryParseVisitLeave(string line, out string visitor, out string host)
        {
            visitor = null;
            host = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 3 || !string.Equals(parts[0], "VISITLEAVE", StringComparison.Ordinal))
                return false;

            visitor = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty));
            host = NormalizePlayerName(Uri.UnescapeDataString(parts[2] ?? string.Empty));
            return true;
        }

        public static string SerializeCamSync(CameraSyncMessage msg)
        {
            return $"CAMSYNC|{Uri.EscapeDataString(msg.HostPlayer ?? string.Empty)}|{F(msg.PivotX)}|{F(msg.PivotY)}|{F(msg.PivotZ)}|{F(msg.PosX)}|{F(msg.PosY)}|{F(msg.PosZ)}|{F(msg.AngleX)}|{F(msg.AngleY)}|{F(msg.Zoom)}|{(msg.IsPaused ? 1 : 0)}|{msg.SimSpeed}";
        }

        public static bool TryParseCamSync(string line, out CameraSyncMessage msg)
        {
            msg = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 13 || !string.Equals(parts[0], "CAMSYNC", StringComparison.Ordinal))
                return false;

            if (!TryF(parts[2], out var px) || !TryF(parts[3], out var py) || !TryF(parts[4], out var pz) ||
                !TryF(parts[5], out var cx) || !TryF(parts[6], out var cy) || !TryF(parts[7], out var cz) ||
                !TryF(parts[8], out var ax) || !TryF(parts[9], out var ay) || !TryF(parts[10], out var zoom) ||
                !int.TryParse(parts[11], out var pausedFlag) ||
                !int.TryParse(parts[12], out var speed))
                return false;

            msg = new CameraSyncMessage
            {
                HostPlayer = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty)),
                PivotX = px,
                PivotY = py,
                PivotZ = pz,
                PosX = cx,
                PosY = cy,
                PosZ = cz,
                AngleX = ax,
                AngleY = ay,
                Zoom = zoom,
                IsPaused = pausedFlag != 0,
                SimSpeed = Math.Max(0, speed)
            };
            return true;
        }

        public static string SerializeWorldObjectAdd(WorldObjectAddMessage msg)
        {
            return $"WORLDOBJ|{Uri.EscapeDataString(msg.HostPlayer ?? string.Empty)}|{Uri.EscapeDataString(msg.PrefabType ?? string.Empty)}|{Uri.EscapeDataString(msg.PrefabName ?? string.Empty)}|{F(msg.PosX)}|{F(msg.PosY)}|{F(msg.PosZ)}|{F(msg.RotX)}|{F(msg.RotY)}|{F(msg.RotZ)}|{F(msg.RotW)}|{F(msg.Elevation)}";
        }

        public static bool TryParseWorldObjectAdd(string line, out WorldObjectAddMessage msg)
        {
            msg = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 12 || !string.Equals(parts[0], "WORLDOBJ", StringComparison.Ordinal))
                return false;

            if (!TryF(parts[4], out var px) || !TryF(parts[5], out var py) || !TryF(parts[6], out var pz) ||
                !TryF(parts[7], out var rx) || !TryF(parts[8], out var ry) || !TryF(parts[9], out var rz) || !TryF(parts[10], out var rw) ||
                !TryF(parts[11], out var elev))
                return false;

            msg = new WorldObjectAddMessage
            {
                HostPlayer = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty)),
                PrefabType = Uri.UnescapeDataString(parts[2] ?? string.Empty),
                PrefabName = Uri.UnescapeDataString(parts[3] ?? string.Empty),
                PosX = px,
                PosY = py,
                PosZ = pz,
                RotX = rx,
                RotY = ry,
                RotZ = rz,
                RotW = rw,
                Elevation = elev
            };
            return !string.IsNullOrWhiteSpace(msg.PrefabName);
        }

        public static string SerializeWorldNetAdd(WorldNetAddMessage msg)
        {
            return $"WORLDNET|{Uri.EscapeDataString(msg.HostPlayer ?? string.Empty)}|{Uri.EscapeDataString(msg.PrefabType ?? string.Empty)}|{Uri.EscapeDataString(msg.PrefabName ?? string.Empty)}|{F(msg.Ax)}|{F(msg.Ay)}|{F(msg.Az)}|{F(msg.Bx)}|{F(msg.By)}|{F(msg.Bz)}|{F(msg.Cx)}|{F(msg.Cy)}|{F(msg.Cz)}|{F(msg.Dx)}|{F(msg.Dy)}|{F(msg.Dz)}|{F(msg.Elev0)}|{F(msg.Elev1)}";
        }

        public static bool TryParseWorldNetAdd(string line, out WorldNetAddMessage msg)
        {
            msg = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 18 || !string.Equals(parts[0], "WORLDNET", StringComparison.Ordinal))
                return false;

            if (!TryF(parts[4], out var ax) || !TryF(parts[5], out var ay) || !TryF(parts[6], out var az) ||
                !TryF(parts[7], out var bx) || !TryF(parts[8], out var by) || !TryF(parts[9], out var bz) ||
                !TryF(parts[10], out var cx) || !TryF(parts[11], out var cy) || !TryF(parts[12], out var cz) ||
                !TryF(parts[13], out var dx) || !TryF(parts[14], out var dy) || !TryF(parts[15], out var dz) ||
                !TryF(parts[16], out var e0) || !TryF(parts[17], out var e1))
                return false;

            msg = new WorldNetAddMessage
            {
                HostPlayer = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty)),
                PrefabType = Uri.UnescapeDataString(parts[2] ?? string.Empty),
                PrefabName = Uri.UnescapeDataString(parts[3] ?? string.Empty),
                Ax = ax, Ay = ay, Az = az,
                Bx = bx, By = by, Bz = bz,
                Cx = cx, Cy = cy, Cz = cz,
                Dx = dx, Dy = dy, Dz = dz,
                Elev0 = e0,
                Elev1 = e1
            };
            return !string.IsNullOrWhiteSpace(msg.PrefabName);
        }

        public static string SerializeWorldEntityDelete(WorldEntityDeleteMessage msg)
        {
            return $"WORLDDEL|{Uri.EscapeDataString(msg.HostPlayer ?? string.Empty)}|{Uri.EscapeDataString(msg.Kind ?? "O")}|{Uri.EscapeDataString(msg.PrefabName ?? string.Empty)}|{F(msg.X)}|{F(msg.Y)}|{F(msg.Z)}";
        }

        public static bool TryParseWorldEntityDelete(string line, out WorldEntityDeleteMessage msg)
        {
            msg = default;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            var parts = line.Split('|');
            if (parts.Length != 7 || !string.Equals(parts[0], "WORLDDEL", StringComparison.Ordinal))
                return false;

            if (!TryF(parts[4], out var x) || !TryF(parts[5], out var y) || !TryF(parts[6], out var z))
                return false;

            msg = new WorldEntityDeleteMessage
            {
                HostPlayer = NormalizePlayerName(Uri.UnescapeDataString(parts[1] ?? string.Empty)),
                Kind = Uri.UnescapeDataString(parts[2] ?? "O"),
                PrefabName = Uri.UnescapeDataString(parts[3] ?? string.Empty),
                X = x,
                Y = y,
                Z = z
            };
            return true;
        }
    }
}
