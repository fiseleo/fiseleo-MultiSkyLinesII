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
        }

        private struct NamingBudget
        {
            public string FromPlayer;
            public int Remaining;
        }

        private const int MaxCarsPerBatch = 10;
        private const int MaxTrucksPerBatch = 6;
        private const int MaxIncomingCarsPerPacket = 12;
        private const int MaxIncomingTrucksPerPacket = 8;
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
        private static float3[] _roadBorderPositions = Array.Empty<float3>();
        private static volatile int _pendingTestConvoy;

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
            _pendingTestConvoy = 0;
            _hasActiveRoadPartners = false;
            lock (StateSync)
            {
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
        private EntityQuery _createdCarsQuery;
        private EntityArchetype _trafficRequestArchetype;
        private NameSystem _nameSystem;

        private readonly List<RoadBorderInfo> _roadBorders = new List<RoadBorderInfo>();
        private readonly Dictionary<long, RoadBorderInfo> _roadBorderMap = new Dictionary<long, RoadBorderInfo>();
        private readonly HashSet<long> _forwardedVehicleKeys = new HashSet<long>();
        private readonly HashSet<long> _locallySpawnedVehicleKeys = new HashSet<long>();
        private readonly Dictionary<long, NamingBudget> _pendingBorderNamingBudget = new Dictionary<long, NamingBudget>();
        private readonly int[] _pendingCarsByDir = new int[4];
        private readonly int[] _pendingTrucksByDir = new int[4];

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
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _deletedTrucksQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.DeliveryTruck>(),
                    ComponentType.ReadOnly<Game.Common.Target>(),
                    ComponentType.ReadOnly<Deleted>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>()
                }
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
                _roadBorders.Clear();
                _roadBorderMap.Clear();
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
                RefreshRoadBorders();
                _nextBorderRefreshUtc = nowUtc.AddSeconds(3);
            }

            UpdateBorderLabel();

            if (!_bridgeEnabled || RealTimeCityVisitSystem.IsVisitingRemoteCity || _roadBorders.Count == 0)
            {
                while (IncomingFlows.TryDequeue(out _)) { }
                _pendingTestConvoy = 0;
                return;
            }

            // 1. Tag newly spawned vehicles that came from our cross-city border requests
            TagSpawnedCrossCityVehicles();

            // 2. Spawn incoming cross-city traffic
            ProcessIncomingFlows();

            // 3. Handle manual test convoy trigger
            if (_pendingTestConvoy > 0)
            {
                _pendingTestConvoy--;
                if (_hasActiveRoadPartners)
                {
                    var dir = _roadBorders[0].CardinalDir;
                    _pendingCarsByDir[dir] += 3;
                    _pendingTrucksByDir[dir] += 2;
                    FlushOutgoingFlows(force: true);
                }
            }

            // 4. Capture outgoing vehicles reaching road outside connections
            if (_hasActiveRoadPartners)
            {
                CaptureExitingVehicles(_deletedCarsQuery, isTruck: false, isDeleted: true);
                CaptureExitingVehicles(_deletedTrucksQuery, isTruck: true, isDeleted: true);

                if ((_tickCounter++ & 7) == 0)
                {
                    CaptureExitingVehicles(_exitingCarsQuery, isTruck: false, isDeleted: false);
                    CaptureExitingVehicles(_exitingTrucksQuery, isTruck: true, isDeleted: false);
                }

                if (nowUtc >= _nextFlowFlushUtc)
                {
                    FlushOutgoingFlows(force: false);
                    _nextFlowFlushUtc = nowUtc.AddSeconds(1);
                }
            }

            if (_forwardedVehicleKeys.Count > MaxTrackedVehicleKeys)
            {
                _forwardedVehicleKeys.Clear();
            }
            if (_locallySpawnedVehicleKeys.Count > MaxTrackedVehicleKeys)
            {
                _locallySpawnedVehicleKeys.Clear();
            }
        }

        private void RefreshRoadBorders()
        {
            _roadBorders.Clear();
            _roadBorderMap.Clear();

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
                        if ((spawnerData.m_RoadType & Game.Net.RoadTypes.Car) == 0)
                            continue;

                        if (EntityManager.HasComponent<Game.Prefabs.OutsideConnectionData>(prefabEntity))
                        {
                            var ocData = EntityManager.GetComponentData<Game.Prefabs.OutsideConnectionData>(prefabEntity);
                            if ((ocData.m_Type & Game.Prefabs.OutsideConnectionTransferType.Road) == 0 && ocData.m_Type != Game.Prefabs.OutsideConnectionTransferType.None)
                                continue;
                        }

                        var pos = transforms[i].m_Position;
                        var dir = ComputeCardinalDir(pos);
                        var key = GetEntityKey(entities[i]);
                        var info = new RoadBorderInfo
                        {
                            Entity = entities[i],
                            Key = key,
                            Position = pos,
                            CardinalDir = dir
                        };
                        _roadBorders.Add(info);
                        _roadBorderMap[key] = info;
                    }
                }
            }

            _hasRoadBorder = _roadBorders.Count > 0;
            _detectedRoadBorderCount = _roadBorders.Count;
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
                    {
                        transforms.Dispose();
                    }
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
                    CargoResource = 0
                });

                TotalCarsSent += emitCars;
                TotalTrucksSent += emitTrucks;
            }
        }

        private void ProcessIncomingFlows()
        {
            var processedPackets = 0;
            while (processedPackets < 4 && IncomingFlows.TryDequeue(out var msg))
            {
                processedPackets++;
                var cars = Math.Min(Math.Max(0, msg.Cars), MaxIncomingCarsPerPacket);
                var trucks = Math.Min(Math.Max(0, msg.Trucks), MaxIncomingTrucksPerPacket);
                if (cars == 0 && trucks == 0)
                    continue;

                var border = PickBorderForIncoming(msg.BorderDir);
                for (var i = 0; i < cars; i++)
                {
                    SpawnTrafficRequest(border.Entity, (Game.Simulation.RandomTrafficRequestFlags)0);
                }
                for (var i = 0; i < trucks; i++)
                {
                    SpawnTrafficRequest(border.Entity, Game.Simulation.RandomTrafficRequestFlags.DeliveryTruck);
                }

                TotalCarsReceived += cars;
                TotalTrucksReceived += trucks;

                var total = cars + trucks;
                if (_pendingBorderNamingBudget.TryGetValue(border.Key, out var existing))
                {
                    existing.FromPlayer = msg.FromPlayer;
                    existing.Remaining = Math.Min(64, existing.Remaining + total);
                    _pendingBorderNamingBudget[border.Key] = existing;
                }
                else
                {
                    _pendingBorderNamingBudget[border.Key] = new NamingBudget
                    {
                        FromPlayer = msg.FromPlayer,
                        Remaining = Math.Min(64, total)
                    };
                }
            }
        }

        private RoadBorderInfo PickBorderForIncoming(int senderBorderDir)
        {
            var preferredDir = (senderBorderDir + 2) % 4;
            for (var i = 0; i < _roadBorders.Count; i++)
            {
                if (_roadBorders[i].CardinalDir == preferredDir)
                    return _roadBorders[i];
            }

            var idx = _roundRobinBorderIndex % _roadBorders.Count;
            _roundRobinBorderIndex = (idx + 1) % _roadBorders.Count;
            return _roadBorders[idx];
        }

        private void SpawnTrafficRequest(Entity targetBorder, Game.Simulation.RandomTrafficRequestFlags flags)
        {
            var reqEntity = EntityManager.CreateEntity(_trafficRequestArchetype);
            EntityManager.SetComponentData(reqEntity, new Game.Simulation.RandomTrafficRequest(
                targetBorder,
                Game.Net.RoadTypes.Car,
                Game.Net.TrackTypes.None,
                Game.Vehicles.EnergyTypes.FuelAndElectricity,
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
                return pos.x >= 0f ? 1 : 3; // East : West
            }
            return pos.z >= 0f ? 0 : 2; // North : South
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
