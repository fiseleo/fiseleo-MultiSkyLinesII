using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Rendering;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace MultiSkyLineII
{
    public sealed partial class CrossCityRoadBridgeSystem : GameSystemBase
    {
        private struct RoadBorderInfo
        {
            public Entity Entity;
            public long Key;
            public float3 Position;
            public int CardinalDir; // 0=North (+Z), 1=East (+X), 2=South (-Z), 3=West (-X)
            public int TransitMode; // 0=Road, 1=Train, 2=Ship, 3=Air
        }

        private struct NamingBudget
        {
            public string FromPlayer;
            public int Remaining;
        }

        private const int MaxCarsPerBatch = 10;
        private const int MaxTrucksPerBatch = 6;
        private const int MaxTransitPerBatch = 2;
        private const int MaxIncomingCarsPerPacket = 12;
        private const int MaxIncomingTrucksPerPacket = 8;
        private const int MaxTradeIncomePerMinute = 5000;
        private const float BorderCaptureDistanceSq = 115f * 115f;
        private const int MaxTrackedVehicleKeys = 4000;

        private static readonly object StateSync = new object();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.RoadFlowMessage> OutgoingFlows =
            new ConcurrentQueue<MultiplayerProtocolCodec.RoadFlowMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.RoadFlowMessage> IncomingFlows =
            new ConcurrentQueue<MultiplayerProtocolCodec.RoadFlowMessage>();

        private static volatile bool _bridgeEnabled = true;
        private static volatile bool _hasActiveRoadPartners;
        private static string _activePartnerSummary = string.Empty;
        private static string _localPlayerName = "City";
        private static volatile bool _hasRoadBorder;
        private static volatile int _detectedRoadBorderCount;
        private static volatile bool _hasTrainBorder;
        private static volatile bool _hasShipBorder;
        private static volatile bool _hasAirBorder;
        private static volatile int _detectedTrainBorderCount;
        private static volatile int _detectedShipBorderCount;
        private static volatile int _detectedAirBorderCount;
        private static float3[] _roadBorderPositions = Array.Empty<float3>();
        private static volatile int _pendingTestConvoy;
        private static long _pendingTradeIncome;
        private static DateTime _tradeWindowStartUtc = DateTime.UtcNow;
        private static int _tradeIncomeInWindow;

        public static bool BridgeEnabled
        {
            get => _bridgeEnabled;
            set => _bridgeEnabled = value;
        }

        public static bool HasActiveRoadPartners
        {
            get => _hasActiveRoadPartners;
            set => _hasActiveRoadPartners = value;
        }

        public static bool HasActiveTrainPartners { get; set; }
        public static bool HasActiveShipPartners { get; set; }
        public static bool HasActiveAirPartners { get; set; }

        public static string ActivePartnerSummary
        {
            get { lock (StateSync) return _activePartnerSummary; }
            set { lock (StateSync) _activePartnerSummary = value ?? string.Empty; }
        }

        public static string LocalPlayerName
        {
            get { lock (StateSync) return _localPlayerName; }
            set { lock (StateSync) _localPlayerName = string.IsNullOrWhiteSpace(value) ? "City" : value.Trim(); }
        }

        public static bool HasRoadBorder => _hasRoadBorder;
        public static int DetectedRoadBorderCount => _detectedRoadBorderCount;
        public static bool HasTrainBorder => _hasTrainBorder;
        public static bool HasShipBorder => _hasShipBorder;
        public static bool HasAirBorder => _hasAirBorder;
        public static int DetectedTrainBorderCount => _detectedTrainBorderCount;
        public static int DetectedShipBorderCount => _detectedShipBorderCount;
        public static int DetectedAirBorderCount => _detectedAirBorderCount;

        public static float3[] GetRoadBorderPositionsSnapshot()
        {
            lock (StateSync)
            {
                return _roadBorderPositions;
            }
        }

        public static long TotalCarsSent { get; private set; }
        public static long TotalTrucksSent { get; private set; }
        public static long TotalCarsReceived { get; private set; }
        public static long TotalTrucksReceived { get; private set; }
        public static long TotalTrainsExchanged { get; private set; }
        public static long TotalShipsExchanged { get; private set; }
        public static long TotalPlanesExchanged { get; private set; }
        public static long TotalTradeIncome { get; private set; }

        internal static void EnqueueIncomingRoadFlow(MultiplayerProtocolCodec.RoadFlowMessage msg)
        {
            if (msg.Cars <= 0 && msg.Trucks <= 0)
                return;
            IncomingFlows.Enqueue(msg);
        }

        internal static bool TryDequeueOutgoingRoadFlow(out MultiplayerProtocolCodec.RoadFlowMessage msg)
        {
            return OutgoingFlows.TryDequeue(out msg);
        }

        public static bool TryDequeuePendingTradeIncome(out int delta)
        {
            lock (StateSync)
            {
                if (_pendingTradeIncome <= 0)
                {
                    delta = 0;
                    return false;
                }
                delta = (int)Math.Min(int.MaxValue, _pendingTradeIncome);
                _pendingTradeIncome -= delta;
                return true;
            }
        }

        private static void RecordTradeIncome(int amount)
        {
            if (amount <= 0)
                return;

            lock (StateSync)
            {
                var now = DateTime.UtcNow;
                if ((now - _tradeWindowStartUtc).TotalSeconds >= 60)
                {
                    _tradeWindowStartUtc = now;
                    _tradeIncomeInWindow = 0;
                }
                var allowed = Math.Min(amount, Math.Max(0, MaxTradeIncomePerMinute - _tradeIncomeInWindow));
                if (allowed <= 0)
                    return;

                _tradeIncomeInWindow += allowed;
                _pendingTradeIncome += allowed;
                TotalTradeIncome += allowed;
            }
        }

        public static void RequestTestConvoy()
        {
            _pendingTestConvoy++;
        }

        public static void ResetSessionStats()
        {
            TotalCarsSent = 0;
            TotalTrucksSent = 0;
            TotalCarsReceived = 0;
            TotalTrucksReceived = 0;
            TotalTrainsExchanged = 0;
            TotalShipsExchanged = 0;
            TotalPlanesExchanged = 0;
            TotalTradeIncome = 0;
            _pendingTestConvoy = 0;
            _hasActiveRoadPartners = false;
            HasActiveTrainPartners = false;
            HasActiveShipPartners = false;
            HasActiveAirPartners = false;
            lock (StateSync)
            {
                _pendingTradeIncome = 0;
                _tradeIncomeInWindow = 0;
                _tradeWindowStartUtc = DateTime.UtcNow;
                _activePartnerSummary = string.Empty;
                _roadBorderPositions = Array.Empty<float3>();
            }
            while (OutgoingFlows.TryDequeue(out _)) { }
            while (IncomingFlows.TryDequeue(out _)) { }
        }

        private EntityQuery _borderQuery;
        private EntityQuery _exitingCarsQuery;
        private EntityQuery _exitingTrucksQuery;
        private EntityQuery _deletedCarsQuery;
        private EntityQuery _deletedTrucksQuery;
        private EntityQuery _deletedTrainsQuery;
        private EntityQuery _deletedShipsQuery;
        private EntityQuery _deletedPlanesQuery;
        private EntityQuery _createdCarsQuery;
        private EntityArchetype _trafficRequestArchetype;
        private NameSystem _nameSystem;

        private readonly List<RoadBorderInfo> _roadBorders = new List<RoadBorderInfo>();
        private readonly List<RoadBorderInfo> _trainBorders = new List<RoadBorderInfo>();
        private readonly List<RoadBorderInfo> _shipBorders = new List<RoadBorderInfo>();
        private readonly List<RoadBorderInfo> _airBorders = new List<RoadBorderInfo>();
        private readonly Dictionary<long, RoadBorderInfo> _roadBorderMap = new Dictionary<long, RoadBorderInfo>();
        private readonly Dictionary<long, RoadBorderInfo> _allBorderMap = new Dictionary<long, RoadBorderInfo>();
        private readonly HashSet<long> _forwardedVehicleKeys = new HashSet<long>();
        private readonly HashSet<long> _locallySpawnedVehicleKeys = new HashSet<long>();
        private readonly Dictionary<long, NamingBudget> _pendingBorderNamingBudget = new Dictionary<long, NamingBudget>();
        private readonly int[] _pendingCarsByDir = new int[4];
        private readonly int[] _pendingTrucksByDir = new int[4];
        private readonly int[] _pendingTransitByMode = new int[4];

        private DateTime _nextBorderRefreshUtc = DateTime.MinValue;
        private DateTime _nextFlowFlushUtc = DateTime.MinValue;
        private int _tickCounter;
        private int _roundRobinBorderIndex;
        private string _lastLabeledSummary = string.Empty;
        private Entity _lastLabeledBorder = Entity.Null;

        protected override void OnCreate()
        {
            base.OnCreate();
            _nameSystem = World.GetExistingSystemManaged<NameSystem>();

            _borderQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                    ComponentType.ReadOnly<Game.Buildings.TrafficSpawner>(),
                    ComponentType.ReadOnly<Game.Prefabs.PrefabRef>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _exitingCarsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.PersonalCar>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>()
                }
            });

            _exitingTrucksQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.DeliveryTruck>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>()
                }
            });

            _deletedCarsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.PersonalCar>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Deleted>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>() }
            });

            _deletedTrucksQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.DeliveryTruck>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Deleted>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>() }
            });

            _deletedTrainsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Train>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Deleted>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>() }
            });

            _deletedShipsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Watercraft>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Deleted>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>() }
            });

            _deletedPlanesQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Aircraft>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Deleted>()
                },
                None = new[] { ComponentType.ReadOnly<Temp>() }
            });

            _createdCarsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Created>(),
                    ComponentType.ReadOnly<Game.Objects.TripSource>(),
                    ComponentType.ReadOnly<Game.Vehicles.Car>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>()
                }
            });

            _trafficRequestArchetype = EntityManager.CreateArchetype(
                ComponentType.ReadWrite<Game.Simulation.ServiceRequest>(),
                ComponentType.ReadWrite<Game.Simulation.RandomTrafficRequest>(),
                ComponentType.ReadWrite<Game.Simulation.RequestGroup>());
        }

        protected override void OnUpdate()
        {
            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
            {
                _hasRoadBorder = false;
                _detectedRoadBorderCount = 0;
                _hasTrainBorder = false;
                _hasShipBorder = false;
                _hasAirBorder = false;
                _detectedTrainBorderCount = 0;
                _detectedShipBorderCount = 0;
                _detectedAirBorderCount = 0;
                _roadBorders.Clear();
                _trainBorders.Clear();
                _shipBorders.Clear();
                _airBorders.Clear();
                _roadBorderMap.Clear();
                _allBorderMap.Clear();
                _pendingBorderNamingBudget.Clear();
                _forwardedVehicleKeys.Clear();
                _locallySpawnedVehicleKeys.Clear();
                _lastLabeledBorder = Entity.Null;
                _lastLabeledSummary = string.Empty;
                lock (StateSync)
                {
                    _roadBorderPositions = Array.Empty<float3>();
                }
                return;
            }

            if (_nameSystem == null)
            {
                _nameSystem = World.GetExistingSystemManaged<NameSystem>();
            }

            var nowUtc = DateTime.UtcNow;
            if (nowUtc >= _nextBorderRefreshUtc)
            {
                RefreshBorders();
                _nextBorderRefreshUtc = nowUtc.AddSeconds(3);
            }

            UpdateBorderLabel();

            var hasAnyBorder = _roadBorders.Count > 0 || _trainBorders.Count > 0 || _shipBorders.Count > 0 || _airBorders.Count > 0;
            if (!_bridgeEnabled || RealTimeCityVisitSystem.IsVisitingRemoteCity || !hasAnyBorder)
            {
                while (IncomingFlows.TryDequeue(out _)) { }
                _pendingTestConvoy = 0;
                return;
            }

            TagSpawnedCrossCityVehicles();
            ProcessIncomingFlows();

            if (_pendingTestConvoy > 0)
            {
                _pendingTestConvoy--;
                if (_hasActiveRoadPartners && _roadBorders.Count > 0)
                {
                    var dir = _roadBorders[0].CardinalDir;
                    _pendingCarsByDir[dir] += 3;
                    _pendingTrucksByDir[dir] += 2;
                }
                if (HasActiveTrainPartners && _trainBorders.Count > 0) _pendingTransitByMode[1] += 1;
                if (HasActiveShipPartners && _shipBorders.Count > 0) _pendingTransitByMode[2] += 1;
                if (HasActiveAirPartners && _airBorders.Count > 0) _pendingTransitByMode[3] += 1;
                FlushOutgoingFlows(force: true);
            }

            if (_hasActiveRoadPartners || HasActiveTrainPartners || HasActiveShipPartners || HasActiveAirPartners)
            {
                if (_hasActiveRoadPartners && _roadBorders.Count > 0)
                {
                    CaptureExitingVehicles(_deletedCarsQuery, isTruck: false, isDeleted: true);
                    CaptureExitingVehicles(_deletedTrucksQuery, isTruck: true, isDeleted: true);

                    if ((_tickCounter++ & 7) == 0)
                    {
                        CaptureExitingVehicles(_exitingCarsQuery, isTruck: false, isDeleted: false);
                        CaptureExitingVehicles(_exitingTrucksQuery, isTruck: true, isDeleted: false);
                    }
                }

                if (HasActiveTrainPartners && _trainBorders.Count > 0)
                    CaptureExitingTransit(_deletedTrainsQuery, transitMode: 1);
                if (HasActiveShipPartners && _shipBorders.Count > 0)
                    CaptureExitingTransit(_deletedShipsQuery, transitMode: 2);
                if (HasActiveAirPartners && _airBorders.Count > 0)
                    CaptureExitingTransit(_deletedPlanesQuery, transitMode: 3);

                if (nowUtc >= _nextFlowFlushUtc)
                {
                    FlushOutgoingFlows(force: false);
                    _nextFlowFlushUtc = nowUtc.AddSeconds(1);
                }
            }

            if (_forwardedVehicleKeys.Count > MaxTrackedVehicleKeys)
                _forwardedVehicleKeys.Clear();
            if (_locallySpawnedVehicleKeys.Count > MaxTrackedVehicleKeys)
                _locallySpawnedVehicleKeys.Clear();
        }

        private void RefreshBorders()
        {
            _roadBorders.Clear();
            _trainBorders.Clear();
            _shipBorders.Clear();
            _airBorders.Clear();
            _roadBorderMap.Clear();
            _allBorderMap.Clear();

            if (!_borderQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _borderQuery.ToEntityArray(Allocator.Temp))
                using (var prefabs = _borderQuery.ToComponentDataArray<Game.Prefabs.PrefabRef>(Allocator.Temp))
                using (var transforms = _borderQuery.ToComponentDataArray<Game.Objects.Transform>(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        var prefabEntity = prefabs[i].m_Prefab;
                        if (prefabEntity == Entity.Null || !EntityManager.Exists(prefabEntity))
                            continue;

                        if (!EntityManager.HasComponent<Game.Prefabs.TrafficSpawnerData>(prefabEntity))
                            continue;

                        var spawnerData = EntityManager.GetComponentData<Game.Prefabs.TrafficSpawnerData>(prefabEntity);
                        var pos = transforms[i].m_Position;
                        var dir = ComputeCardinalDir(pos);
                        var key = GetEntityKey(entities[i]);

                        if ((spawnerData.m_RoadType & Game.Net.RoadTypes.Car) != 0)
                        {
                            var info = new RoadBorderInfo { Entity = entities[i], Key = key, Position = pos, CardinalDir = dir, TransitMode = 0 };
                            _roadBorders.Add(info);
                            _roadBorderMap[key] = info;
                            _allBorderMap[key] = info;
                        }
                        if ((spawnerData.m_TrackType & Game.Net.TrackTypes.Train) != 0)
                        {
                            var info = new RoadBorderInfo { Entity = entities[i], Key = key, Position = pos, CardinalDir = dir, TransitMode = 1 };
                            _trainBorders.Add(info);
                            _allBorderMap[key] = info;
                        }
                        if ((spawnerData.m_RoadType & Game.Net.RoadTypes.Watercraft) != 0)
                        {
                            var info = new RoadBorderInfo { Entity = entities[i], Key = key, Position = pos, CardinalDir = dir, TransitMode = 2 };
                            _shipBorders.Add(info);
                            _allBorderMap[key] = info;
                        }
                        if ((spawnerData.m_RoadType & (Game.Net.RoadTypes.Airplane | Game.Net.RoadTypes.Helicopter)) != 0)
                        {
                            var info = new RoadBorderInfo { Entity = entities[i], Key = key, Position = pos, CardinalDir = dir, TransitMode = 3 };
                            _airBorders.Add(info);
                            _allBorderMap[key] = info;
                        }
                    }
                }
            }

            _hasRoadBorder = _roadBorders.Count > 0;
            _detectedRoadBorderCount = _roadBorders.Count;
            _hasTrainBorder = _trainBorders.Count > 0;
            _detectedTrainBorderCount = _trainBorders.Count;
            _hasShipBorder = _shipBorders.Count > 0;
            _detectedShipBorderCount = _shipBorders.Count;
            _hasAirBorder = _airBorders.Count > 0;
            _detectedAirBorderCount = _airBorders.Count;

            var positions = new float3[_roadBorders.Count];
            for (var i = 0; i < _roadBorders.Count; i++)
            {
                positions[i] = _roadBorders[i].Position;
            }
            lock (StateSync)
            {
                _roadBorderPositions = positions;
            }
        }

        private void UpdateBorderLabel()
        {
            if (_nameSystem == null || _roadBorders.Count == 0)
                return;

            var summary = _bridgeEnabled && _hasActiveRoadPartners ? ActivePartnerSummary : string.Empty;
            var primary = _roadBorders[0].Entity;
            if (primary == _lastLabeledBorder && string.Equals(summary, _lastLabeledSummary, StringComparison.Ordinal))
                return;

            try
            {
                if (!string.IsNullOrEmpty(summary))
                {
                    _nameSystem.SetCustomName(primary, $"MS2 Hwy <-> {summary}");
                }
                else if (_lastLabeledBorder != Entity.Null && EntityManager.Exists(_lastLabeledBorder))
                {
                    _nameSystem.SetCustomName(_lastLabeledBorder, string.Empty);
                }
            }
            catch
            {
            }

            _lastLabeledBorder = primary;
            _lastLabeledSummary = summary;
        }

        private void CaptureExitingVehicles(EntityQuery query, bool isTruck, bool isDeleted)
        {
            if (query.IsEmptyIgnoreFilter)
                return;

            using (var entities = query.ToEntityArray(Allocator.Temp))
            using (var targets = query.ToComponentDataArray<Game.Common.Target>(Allocator.Temp))
            {
                NativeArray<Game.Objects.Transform> transforms = default;
                try
                {
                    if (!isDeleted)
                    {
                        transforms = query.ToComponentDataArray<Game.Objects.Transform>(Allocator.Temp);
                    }

                    for (var i = 0; i < entities.Length; i++)
                    {
                        var targetEntity = targets[i].m_Target;
                        if (targetEntity == Entity.Null)
                            continue;

                        var targetKey = GetEntityKey(targetEntity);
                        if (!_roadBorderMap.TryGetValue(targetKey, out var border))
                            continue;

                        if (!isDeleted && math.distancesq(transforms[i].m_Position, border.Position) > BorderCaptureDistanceSq)
                            continue;

                        var vehicleKey = GetEntityKey(entities[i]);
                        if (_locallySpawnedVehicleKeys.Contains(vehicleKey))
                            continue;
                        if (!_forwardedVehicleKeys.Add(vehicleKey))
                            continue;

                        if (isTruck)
                            _pendingTrucksByDir[border.CardinalDir]++;
                        else
                            _pendingCarsByDir[border.CardinalDir]++;
                    }
                }
                finally
                {
                    if (transforms.IsCreated)
                        transforms.Dispose();
                }
            }
        }

        private void CaptureExitingTransit(EntityQuery query, int transitMode)
        {
            if (query.IsEmptyIgnoreFilter)
                return;

            using (var entities = query.ToEntityArray(Allocator.Temp))
            using (var targets = query.ToComponentDataArray<Game.Common.Target>(Allocator.Temp))
            {
                for (var i = 0; i < entities.Length; i++)
                {
                    var targetEntity = targets[i].m_Target;
                    if (targetEntity == Entity.Null)
                        continue;

                    var targetKey = GetEntityKey(targetEntity);
                    if (!_allBorderMap.TryGetValue(targetKey, out var border) || border.TransitMode != transitMode)
                        continue;

                    var vehicleKey = GetEntityKey(entities[i]);
                    if (_locallySpawnedVehicleKeys.Contains(vehicleKey))
                        continue;
                    if (!_forwardedVehicleKeys.Add(vehicleKey))
                        continue;

                    _pendingTransitByMode[transitMode]++;
                }
            }
        }

        private void FlushOutgoingFlows(bool force)
        {
            var localName = LocalPlayerName;
            for (var dir = 0; dir < 4; dir++)
            {
                var cars = _pendingCarsByDir[dir];
                var trucks = _pendingTrucksByDir[dir];
                if (cars <= 0 && trucks <= 0)
                    continue;

                var emitCars = Math.Min(cars, MaxCarsPerBatch);
                var emitTrucks = Math.Min(trucks, MaxTrucksPerBatch);
                _pendingCarsByDir[dir] = force ? 0 : Math.Max(0, cars - emitCars);
                _pendingTrucksByDir[dir] = force ? 0 : Math.Max(0, trucks - emitTrucks);

                if (emitCars <= 0 && emitTrucks <= 0)
                    continue;

                OutgoingFlows.Enqueue(new MultiplayerProtocolCodec.RoadFlowMessage
                {
                    FromPlayer = localName,
                    ToPlayer = string.Empty,
                    Cars = emitCars,
                    Trucks = emitTrucks,
                    BorderDir = dir,
                    CargoResource = 0,
                    TransitMode = 0
                });

                TotalCarsSent += emitCars;
                TotalTrucksSent += emitTrucks;
                RecordTradeIncome(emitCars * 15 + emitTrucks * 45);
            }

            for (var mode = 1; mode <= 3; mode++)
            {
                var count = _pendingTransitByMode[mode];
                if (count <= 0)
                    continue;

                var emit = Math.Min(count, MaxTransitPerBatch);
                _pendingTransitByMode[mode] = force ? 0 : Math.Max(0, count - emit);

                OutgoingFlows.Enqueue(new MultiplayerProtocolCodec.RoadFlowMessage
                {
                    FromPlayer = localName,
                    ToPlayer = string.Empty,
                    Cars = emit,
                    Trucks = 0,
                    BorderDir = 0,
                    CargoResource = 0,
                    TransitMode = mode
                });

                if (mode == 1) { TotalTrainsExchanged += emit; RecordTradeIncome(emit * 180); }
                else if (mode == 2) { TotalShipsExchanged += emit; RecordTradeIncome(emit * 260); }
                else if (mode == 3) { TotalPlanesExchanged += emit; RecordTradeIncome(emit * 320); }
            }
        }

        private void ProcessIncomingFlows()
        {
            var processedPackets = 0;
            while (processedPackets < 6 && IncomingFlows.TryDequeue(out var msg))
            {
                processedPackets++;
                var mode = Math.Max(0, Math.Min(3, msg.TransitMode));

                if (mode == 0)
                {
                    if (_roadBorders.Count == 0)
                        continue;

                    var cars = Math.Min(Math.Max(0, msg.Cars), MaxIncomingCarsPerPacket);
                    var trucks = Math.Min(Math.Max(0, msg.Trucks), MaxIncomingTrucksPerPacket);
                    if (cars == 0 && trucks == 0)
                        continue;

                    var border = PickBorder(_roadBorders, msg.BorderDir);
                    for (var i = 0; i < cars; i++)
                    {
                        SpawnTrafficRequest(border.Entity, Game.Net.RoadTypes.Car, Game.Net.TrackTypes.None, Game.Vehicles.EnergyTypes.FuelAndElectricity, (Game.Simulation.RandomTrafficRequestFlags)0);
                    }
                    for (var i = 0; i < trucks; i++)
                    {
                        SpawnTrafficRequest(border.Entity, Game.Net.RoadTypes.Car, Game.Net.TrackTypes.None, Game.Vehicles.EnergyTypes.FuelAndElectricity, Game.Simulation.RandomTrafficRequestFlags.DeliveryTruck);
                    }

                    TotalCarsReceived += cars;
                    TotalTrucksReceived += trucks;
                    RecordTradeIncome(cars * 15 + trucks * 45);
                    AddNamingBudget(border.Key, msg.FromPlayer, cars + trucks);
                }
                else
                {
                    var list = mode == 1 ? _trainBorders : (mode == 2 ? _shipBorders : _airBorders);
                    if (list.Count == 0)
                        continue;

                    var count = Math.Min(Math.Max(1, msg.Cars + msg.Trucks), MaxTransitPerBatch);
                    var border = PickBorder(list, msg.BorderDir);
                    for (var i = 0; i < count; i++)
                    {
                        if (mode == 1)
                            SpawnTrafficRequest(border.Entity, Game.Net.RoadTypes.None, Game.Net.TrackTypes.Train, Game.Vehicles.EnergyTypes.FuelAndElectricity, Game.Simulation.RandomTrafficRequestFlags.TransportVehicle);
                        else if (mode == 2)
                            SpawnTrafficRequest(border.Entity, Game.Net.RoadTypes.Watercraft, Game.Net.TrackTypes.None, Game.Vehicles.EnergyTypes.Fuel, Game.Simulation.RandomTrafficRequestFlags.TransportVehicle);
                        else
                            SpawnTrafficRequest(border.Entity, Game.Net.RoadTypes.Airplane, Game.Net.TrackTypes.None, Game.Vehicles.EnergyTypes.Fuel, Game.Simulation.RandomTrafficRequestFlags.TransportVehicle);
                    }

                    if (mode == 1) { TotalTrainsExchanged += count; RecordTradeIncome(count * 180); }
                    else if (mode == 2) { TotalShipsExchanged += count; RecordTradeIncome(count * 260); }
                    else { TotalPlanesExchanged += count; RecordTradeIncome(count * 320); }
                }
            }
        }

        private void AddNamingBudget(long borderKey, string fromPlayer, int total)
        {
            if (total <= 0)
                return;

            if (_pendingBorderNamingBudget.TryGetValue(borderKey, out var existing))
            {
                existing.FromPlayer = fromPlayer;
                existing.Remaining = Math.Min(64, existing.Remaining + total);
                _pendingBorderNamingBudget[borderKey] = existing;
            }
            else
            {
                _pendingBorderNamingBudget[borderKey] = new NamingBudget
                {
                    FromPlayer = fromPlayer,
                    Remaining = Math.Min(64, total)
                };
            }
        }

        private RoadBorderInfo PickBorder(List<RoadBorderInfo> borders, int senderBorderDir)
        {
            var preferredDir = (senderBorderDir + 2) % 4;
            for (var i = 0; i < borders.Count; i++)
            {
                if (borders[i].CardinalDir == preferredDir)
                    return borders[i];
            }

            var idx = _roundRobinBorderIndex % borders.Count;
            _roundRobinBorderIndex = (idx + 1) % borders.Count;
            return borders[idx];
        }

        private void SpawnTrafficRequest(
            Entity targetBorder,
            Game.Net.RoadTypes roadType,
            Game.Net.TrackTypes trackType,
            Game.Vehicles.EnergyTypes energyType,
            Game.Simulation.RandomTrafficRequestFlags flags)
        {
            var reqEntity = EntityManager.CreateEntity(_trafficRequestArchetype);
            EntityManager.SetComponentData(reqEntity, new Game.Simulation.RandomTrafficRequest(
                targetBorder,
                roadType,
                trackType,
                energyType,
                Game.Vehicles.SizeClass.Undefined,
                flags));
            EntityManager.SetComponentData(reqEntity, new Game.Simulation.RequestGroup(16u));
        }

        private void TagSpawnedCrossCityVehicles()
        {
            if (_pendingBorderNamingBudget.Count == 0 || _createdCarsQuery.IsEmptyIgnoreFilter)
                return;

            using (var entities = _createdCarsQuery.ToEntityArray(Allocator.Temp))
            using (var sources = _createdCarsQuery.ToComponentDataArray<Game.Objects.TripSource>(Allocator.Temp))
            {
                for (var i = 0; i < entities.Length; i++)
                {
                    var src = sources[i].m_Source;
                    if (src == Entity.Null)
                        continue;

                    var srcKey = GetEntityKey(src);
                    if (!_pendingBorderNamingBudget.TryGetValue(srcKey, out var budget) || budget.Remaining <= 0)
                        continue;

                    budget.Remaining--;
                    if (budget.Remaining <= 0)
                        _pendingBorderNamingBudget.Remove(srcKey);
                    else
                        _pendingBorderNamingBudget[srcKey] = budget;

                    _locallySpawnedVehicleKeys.Add(GetEntityKey(entities[i]));

                    if (_nameSystem != null)
                    {
                        try
                        {
                            _nameSystem.SetCustomName(entities[i], $"MS2 <- {budget.FromPlayer}");
                        }
                        catch
                        {
                        }
                    }
                }
            }
        }

        private static int ComputeCardinalDir(float3 pos)
        {
            if (math.abs(pos.x) >= math.abs(pos.z))
            {
                return pos.x >= 0f ? 1 : 3;
            }
            return pos.z >= 0f ? 0 : 2;
        }

        private static long GetEntityKey(Entity entity)
        {
            return ((long)entity.Index << 32) | (uint)entity.Version;
        }
    }

    public sealed partial class CrossCityRoadOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem _overlayRenderSystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            _overlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
        }

        protected override void OnUpdate()
        {
            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
                return;

            if (!CrossCityRoadBridgeSystem.BridgeEnabled ||
                !CrossCityRoadBridgeSystem.HasActiveRoadPartners ||
                !MultiplayerNativeUiBridge.IsHudVisible)
                return;

            var positions = CrossCityRoadBridgeSystem.GetRoadBorderPositionsSnapshot();
            if (positions == null || positions.Length == 0)
                return;

            var buffer = _overlayRenderSystem.GetBuffer(out var deps);
            deps.Complete();

            var ringColor = new UnityEngine.Color(0.18f, 0.92f, 0.72f, 0.85f);
            for (var i = 0; i < positions.Length; i++)
            {
                buffer.DrawCircle(ringColor, positions[i] + new float3(0f, 6f, 0f), 56f);
            }

            _overlayRenderSystem.AddBufferWriter(default);
        }
    }
}
