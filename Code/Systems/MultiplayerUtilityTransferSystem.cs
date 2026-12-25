using System;
using System.Collections.Generic;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace MultiSkyLineII
{
    public sealed partial class MultiplayerUtilityTransferSystem : GameSystemBase
    {
        private const string ExchangeHubPrefabName = "MS2 Exchange Hub";
        private const int MaxSafeCapacity = 100_000_000;

        private struct TrackedCapacity
        {
            public int Baseline;
            public int LastWritten;
            public int AppliedDelta;
        }

        private static readonly object TargetSync = new object();
        private static int _targetElectricity;
        private static int _targetWater;
        private static int _targetSewage;
        private static int _targetGarbage;
        private static bool _restorePending;

        public static int AppliedElectricity { get; private set; }
        public static int AppliedWater { get; private set; }
        public static int AppliedSewage { get; private set; }
        public static int AppliedGarbage { get; private set; }
        public static int ExchangeHubCount { get; private set; }
        public static bool HasActiveOverrides { get; private set; }

        public static void SetTargets(int electricityDelta, int waterDelta, int sewageDelta, int garbageDelta = 0)
        {
            lock (TargetSync)
            {
                if (_targetElectricity != electricityDelta ||
                    _targetWater != waterDelta ||
                    _targetSewage != sewageDelta ||
                    _targetGarbage != garbageDelta)
                {
                    _targetElectricity = electricityDelta;
                    _targetWater = waterDelta;
                    _targetSewage = sewageDelta;
                    _targetGarbage = garbageDelta;
                    if (electricityDelta == 0 && waterDelta == 0 && sewageDelta == 0 && garbageDelta == 0)
                    {
                        _restorePending = true;
                    }
                }
            }
        }

        public static void ResetTargets()
        {
            lock (TargetSync)
            {
                _targetElectricity = 0;
                _targetWater = 0;
                _targetSewage = 0;
                _targetGarbage = 0;
                _restorePending = true;
            }
        }

        private PrefabSystem _prefabSystem;
        private ElectricityFlowSystem _electricityFlowSystem;
        private WaterPipeFlowSystem _waterPipeFlowSystem;

        private EntityQuery _elecProducerQuery;
        private EntityQuery _waterPumpQuery;
        private EntityQuery _sewageOutletQuery;
        private EntityQuery _elecTradeNodeQuery;
        private EntityQuery _waterTradeNodeQuery;
        private EntityQuery _garbageFacilityQuery;
        private EntityQuery _garbageProducerQuery;

        private readonly Dictionary<long, TrackedCapacity> _trackedElecBuildings = new Dictionary<long, TrackedCapacity>();
        private readonly Dictionary<long, TrackedCapacity> _trackedElecTradeEdges = new Dictionary<long, TrackedCapacity>();
        private readonly Dictionary<long, TrackedCapacity> _trackedWaterPumps = new Dictionary<long, TrackedCapacity>();
        private readonly Dictionary<long, TrackedCapacity> _trackedWaterTradeEdges = new Dictionary<long, TrackedCapacity>();
        private readonly Dictionary<long, TrackedCapacity> _trackedSewageOutlets = new Dictionary<long, TrackedCapacity>();
        private readonly Dictionary<long, TrackedCapacity> _trackedSewageTradeEdges = new Dictionary<long, TrackedCapacity>();
        private readonly Dictionary<long, TrackedCapacity> _trackedGarbageFacilities = new Dictionary<long, TrackedCapacity>();

        private int _hubScanCounter;
        private int _garbageDrainCounter;

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _electricityFlowSystem = World.GetExistingSystemManaged<ElectricityFlowSystem>();
            _waterPipeFlowSystem = World.GetExistingSystemManaged<WaterPipeFlowSystem>();

            _elecProducerQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadWrite<ElectricityProducer>(),
                    ComponentType.ReadOnly<ElectricityBuildingConnection>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _waterPumpQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadWrite<Game.Buildings.WaterPumpingStation>(),
                    ComponentType.ReadOnly<WaterPipeBuildingConnection>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _sewageOutletQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadWrite<Game.Buildings.SewageOutlet>(),
                    ComponentType.ReadOnly<WaterPipeBuildingConnection>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _elecTradeNodeQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<TradeNode>(),
                    ComponentType.ReadOnly<ElectricityFlowNode>(),
                    ComponentType.ReadOnly<ConnectedFlowEdge>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _waterTradeNodeQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<TradeNode>(),
                    ComponentType.ReadOnly<WaterPipeNode>(),
                    ComponentType.ReadOnly<ConnectedFlowEdge>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _garbageFacilityQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadWrite<Game.Buildings.GarbageFacility>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _garbageProducerQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadWrite<Game.Buildings.GarbageProducer>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });
        }

        protected override void OnUpdate()
        {
            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
            {
                ClearAllTracking();
                AppliedElectricity = 0;
                AppliedWater = 0;
                AppliedSewage = 0;
                AppliedGarbage = 0;
                ExchangeHubCount = 0;
                HasActiveOverrides = false;
                return;
            }

            int targetElec;
            int targetWater;
            int targetSewage;
            int targetGarbage;
            bool restorePending;
            lock (TargetSync)
            {
                targetElec = _targetElectricity;
                targetWater = _targetWater;
                targetSewage = _targetSewage;
                targetGarbage = _targetGarbage;
                restorePending = _restorePending;
                _restorePending = false;
            }

            var hasTracked = HasAnyTracked();
            if (targetElec == 0 && targetWater == 0 && targetSewage == 0 && targetGarbage == 0 && !hasTracked && !restorePending)
            {
                if ((_hubScanCounter++ & 63) == 0)
                {
                    UpdateExchangeHubCountSafe();
                }
                AppliedElectricity = 0;
                AppliedWater = 0;
                AppliedSewage = 0;
                AppliedGarbage = 0;
                HasActiveOverrides = false;
                return;
            }

            try
            {
                Dependency.Complete();
                if (_electricityFlowSystem == null)
                    _electricityFlowSystem = World.GetExistingSystemManaged<ElectricityFlowSystem>();
                if (_waterPipeFlowSystem == null)
                    _waterPipeFlowSystem = World.GetExistingSystemManaged<WaterPipeFlowSystem>();

                AppliedElectricity = ApplyElectricityTarget(targetElec);
                AppliedWater = ApplyWaterTarget(targetWater);
                AppliedSewage = ApplySewageTarget(targetSewage);
                AppliedGarbage = ApplyGarbageTarget(targetGarbage);
                HasActiveOverrides = HasAnyTracked();
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"MultiplayerUtilityTransferSystem error: {e.Message}");
            }
        }

        protected override void OnDestroy()
        {
            try
            {
                if (World != null && World.IsCreated && HasAnyTracked())
                {
                    Dependency.Complete();
                    RestoreAllTracked();
                }
            }
            catch
            {
            }
            finally
            {
                ClearAllTracking();
                AppliedElectricity = 0;
                AppliedWater = 0;
                AppliedSewage = 0;
                ExchangeHubCount = 0;
                HasActiveOverrides = false;
            }

            base.OnDestroy();
        }

        private int ApplyElectricityTarget(int target)
        {
            var hubEntities = new List<Entity>();
            var plantEntities = new List<Entity>();
            var hubCount = 0;
            var hubPrefab = ExchangeHubPrefabBootstrapSystem.ExchangeHubPrefabEntity;

            if (!_elecProducerQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _elecProducerQuery.ToEntityArray(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        var entity = entities[i];
                        var conn = EntityManager.GetComponentData<ElectricityBuildingConnection>(entity);
                        var hasEdge = IsValidElecEdge(conn.m_ProducerEdge);
                        var isHub = IsExchangeHubEntity(entity, hubPrefab);
                        if (isHub)
                        {
                            hubCount++;
                            if (hasEdge)
                                hubEntities.Add(entity);
                        }
                        else if (hasEdge)
                        {
                            plantEntities.Add(entity);
                        }
                    }
                }
            }

            ExchangeHubCount = hubCount;

            var deltasByKey = new Dictionary<long, int>();
            var edgeDeltasByKey = new Dictionary<long, int>();
            var applied = 0;

            if (target > 0)
            {
                if (hubEntities.Count > 0)
                {
                    applied = DistributeAdditive(hubEntities, target, deltasByKey);
                }
                else if (plantEntities.Count > 0)
                {
                    applied = DistributeAdditive(plantEntities, target, deltasByKey);
                }
                else
                {
                    var importEdges = CollectElectricityTradeEdges(preferSourceNode: true);
                    applied = DistributeEdgeAdditive(importEdges, target, edgeDeltasByKey);
                }
            }
            else if (target < 0)
            {
                var remaining = -target;
                var candidates = plantEntities.Count > 0 ? plantEntities : hubEntities;
                for (var i = 0; i < candidates.Count && remaining > 0; i++)
                {
                    var entity = candidates[i];
                    var key = GetEntityKey(entity);
                    var current = EntityManager.GetComponentData<ElectricityProducer>(entity).m_Capacity;
                    var baseline = ResolveBaseline(_trackedElecBuildings, key, current);
                    if (baseline <= 0)
                        continue;

                    var reduction = Math.Min(baseline, remaining);
                    deltasByKey[key] = -reduction;
                    remaining -= reduction;
                    applied -= reduction;
                }
            }

            ReconcileElecBuildings(hubEntities, deltasByKey);
            ReconcileElecBuildings(plantEntities, deltasByKey);
            PruneMissingTracked(_trackedElecBuildings, hubEntities, plantEntities);

            var allTradeEdges = CollectElectricityTradeEdges(preferSourceNode: true);
            ReconcileElecTradeEdges(allTradeEdges, edgeDeltasByKey);
            PruneMissingTracked(_trackedElecTradeEdges, allTradeEdges);

            return applied;
        }

        private int ApplyWaterTarget(int target)
        {
            var pumps = new List<Entity>();
            if (!_waterPumpQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _waterPumpQuery.ToEntityArray(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        var entity = entities[i];
                        var conn = EntityManager.GetComponentData<WaterPipeBuildingConnection>(entity);
                        if (IsValidWaterEdge(conn.m_ProducerEdge))
                        {
                            pumps.Add(entity);
                        }
                    }
                }
            }

            var deltasByKey = new Dictionary<long, int>();
            var edgeDeltasByKey = new Dictionary<long, int>();
            var applied = 0;

            if (target > 0)
            {
                if (pumps.Count > 0)
                {
                    applied = DistributeAdditive(pumps, target, deltasByKey);
                }
                else
                {
                    var importEdges = CollectWaterTradeEdges(sewage: false);
                    applied = DistributeEdgeAdditive(importEdges, target, edgeDeltasByKey);
                }
            }
            else if (target < 0)
            {
                var remaining = -target;
                for (var i = 0; i < pumps.Count && remaining > 0; i++)
                {
                    var entity = pumps[i];
                    var key = GetEntityKey(entity);
                    var current = EntityManager.GetComponentData<Game.Buildings.WaterPumpingStation>(entity).m_Capacity;
                    var baseline = ResolveBaseline(_trackedWaterPumps, key, current);
                    if (baseline <= 0)
                        continue;

                    var reduction = Math.Min(baseline, remaining);
                    deltasByKey[key] = -reduction;
                    remaining -= reduction;
                    applied -= reduction;
                }
            }

            ReconcileWaterPumps(pumps, deltasByKey);
            PruneMissingTracked(_trackedWaterPumps, pumps);

            var allTradeEdges = CollectWaterTradeEdges(sewage: false);
            ReconcileWaterTradeEdges(allTradeEdges, edgeDeltasByKey, sewage: false);
            PruneMissingTracked(_trackedWaterTradeEdges, allTradeEdges);

            return applied;
        }

        private int ApplySewageTarget(int target)
        {
            var outlets = new List<Entity>();
            if (!_sewageOutletQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _sewageOutletQuery.ToEntityArray(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        var entity = entities[i];
                        var conn = EntityManager.GetComponentData<WaterPipeBuildingConnection>(entity);
                        if (IsValidWaterEdge(conn.m_ProducerEdge))
                        {
                            outlets.Add(entity);
                        }
                    }
                }
            }

            var deltasByKey = new Dictionary<long, int>();
            var edgeDeltasByKey = new Dictionary<long, int>();
            var applied = 0;

            if (target > 0)
            {
                if (outlets.Count > 0)
                {
                    applied = DistributeAdditive(outlets, target, deltasByKey);
                }
                else
                {
                    var importEdges = CollectWaterTradeEdges(sewage: true);
                    applied = DistributeEdgeAdditive(importEdges, target, edgeDeltasByKey);
                }
            }
            else if (target < 0)
            {
                var remaining = -target;
                for (var i = 0; i < outlets.Count && remaining > 0; i++)
                {
                    var entity = outlets[i];
                    var key = GetEntityKey(entity);
                    var current = EntityManager.GetComponentData<Game.Buildings.SewageOutlet>(entity).m_Capacity;
                    var baseline = ResolveBaseline(_trackedSewageOutlets, key, current);
                    if (baseline <= 0)
                        continue;

                    var reduction = Math.Min(baseline, remaining);
                    deltasByKey[key] = -reduction;
                    remaining -= reduction;
                    applied -= reduction;
                }
            }

            ReconcileSewageOutlets(outlets, deltasByKey);
            PruneMissingTracked(_trackedSewageOutlets, outlets);

            var allTradeEdges = CollectWaterTradeEdges(sewage: true);
            ReconcileWaterTradeEdges(allTradeEdges, edgeDeltasByKey, sewage: true);
            PruneMissingTracked(_trackedSewageTradeEdges, allTradeEdges);

            return applied;
        }

        private void ReconcileElecBuildings(List<Entity> entities, Dictionary<long, int> deltasByKey)
        {
            for (var i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                var key = GetEntityKey(entity);
                var producer = EntityManager.GetComponentData<ElectricityProducer>(entity);
                var conn = EntityManager.GetComponentData<ElectricityBuildingConnection>(entity);
                deltasByKey.TryGetValue(key, out var desiredDelta);

                if (desiredDelta == 0)
                {
                    if (_trackedElecBuildings.TryGetValue(key, out var existing))
                    {
                        var restore = ClampCapacity(existing.Baseline);
                        producer.m_Capacity = restore;
                        EntityManager.SetComponentData(entity, producer);
                        WriteElecEdgeCapacity(conn.m_ProducerEdge, restore);
                        _trackedElecBuildings.Remove(key);
                    }
                    continue;
                }

                var baseline = ResolveBaseline(_trackedElecBuildings, key, producer.m_Capacity);
                var desired = ClampCapacity(baseline + desiredDelta);
                producer.m_Capacity = desired;
                EntityManager.SetComponentData(entity, producer);
                WriteElecEdgeCapacity(conn.m_ProducerEdge, desired);

                _trackedElecBuildings[key] = new TrackedCapacity
                {
                    Baseline = baseline,
                    LastWritten = desired,
                    AppliedDelta = desired - baseline
                };
            }
        }

        private void ReconcileElecTradeEdges(List<Entity> edges, Dictionary<long, int> deltasByKey)
        {
            for (var i = 0; i < edges.Count; i++)
            {
                var edgeEntity = edges[i];
                if (!IsValidElecEdge(edgeEntity))
                    continue;

                var key = GetEntityKey(edgeEntity);
                var edge = EntityManager.GetComponentData<ElectricityFlowEdge>(edgeEntity);
                deltasByKey.TryGetValue(key, out var desiredDelta);

                if (desiredDelta == 0)
                {
                    if (_trackedElecTradeEdges.TryGetValue(key, out var existing))
                    {
                        edge.m_Capacity = ClampCapacity(existing.Baseline);
                        EntityManager.SetComponentData(edgeEntity, edge);
                        _trackedElecTradeEdges.Remove(key);
                    }
                    continue;
                }

                var baseline = ResolveBaseline(_trackedElecTradeEdges, key, edge.m_Capacity);
                var desired = ClampCapacity(baseline + desiredDelta);
                edge.m_Capacity = desired;
                EntityManager.SetComponentData(edgeEntity, edge);

                _trackedElecTradeEdges[key] = new TrackedCapacity
                {
                    Baseline = baseline,
                    LastWritten = desired,
                    AppliedDelta = desired - baseline
                };
            }
        }

        private void ReconcileWaterPumps(List<Entity> entities, Dictionary<long, int> deltasByKey)
        {
            for (var i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                var key = GetEntityKey(entity);
                var pump = EntityManager.GetComponentData<Game.Buildings.WaterPumpingStation>(entity);
                var conn = EntityManager.GetComponentData<WaterPipeBuildingConnection>(entity);
                deltasByKey.TryGetValue(key, out var desiredDelta);

                if (desiredDelta == 0)
                {
                    if (_trackedWaterPumps.TryGetValue(key, out var existing))
                    {
                        var restore = ClampCapacity(existing.Baseline);
                        pump.m_Capacity = restore;
                        EntityManager.SetComponentData(entity, pump);
                        WriteWaterEdgeCapacity(conn.m_ProducerEdge, restore, sewage: false);
                        _trackedWaterPumps.Remove(key);
                    }
                    continue;
                }

                var baseline = ResolveBaseline(_trackedWaterPumps, key, pump.m_Capacity);
                var desired = ClampCapacity(baseline + desiredDelta);
                pump.m_Capacity = desired;
                EntityManager.SetComponentData(entity, pump);
                WriteWaterEdgeCapacity(conn.m_ProducerEdge, desired, sewage: false);

                _trackedWaterPumps[key] = new TrackedCapacity
                {
                    Baseline = baseline,
                    LastWritten = desired,
                    AppliedDelta = desired - baseline
                };
            }
        }

        private void ReconcileSewageOutlets(List<Entity> entities, Dictionary<long, int> deltasByKey)
        {
            for (var i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                var key = GetEntityKey(entity);
                var outlet = EntityManager.GetComponentData<Game.Buildings.SewageOutlet>(entity);
                var conn = EntityManager.GetComponentData<WaterPipeBuildingConnection>(entity);
                deltasByKey.TryGetValue(key, out var desiredDelta);

                if (desiredDelta == 0)
                {
                    if (_trackedSewageOutlets.TryGetValue(key, out var existing))
                    {
                        var restore = ClampCapacity(existing.Baseline);
                        outlet.m_Capacity = restore;
                        EntityManager.SetComponentData(entity, outlet);
                        WriteWaterEdgeCapacity(conn.m_ProducerEdge, restore, sewage: true);
                        _trackedSewageOutlets.Remove(key);
                    }
                    continue;
                }

                var baseline = ResolveBaseline(_trackedSewageOutlets, key, outlet.m_Capacity);
                var desired = ClampCapacity(baseline + desiredDelta);
                outlet.m_Capacity = desired;
                EntityManager.SetComponentData(entity, outlet);
                WriteWaterEdgeCapacity(conn.m_ProducerEdge, desired, sewage: true);

                _trackedSewageOutlets[key] = new TrackedCapacity
                {
                    Baseline = baseline,
                    LastWritten = desired,
                    AppliedDelta = desired - baseline
                };
            }
        }

        private void ReconcileWaterTradeEdges(List<Entity> edges, Dictionary<long, int> deltasByKey, bool sewage)
        {
            var dict = sewage ? _trackedSewageTradeEdges : _trackedWaterTradeEdges;
            for (var i = 0; i < edges.Count; i++)
            {
                var edgeEntity = edges[i];
                if (!IsValidWaterEdge(edgeEntity))
                    continue;

                var key = GetEntityKey(edgeEntity);
                var edge = EntityManager.GetComponentData<WaterPipeEdge>(edgeEntity);
                var current = sewage ? edge.m_SewageCapacity : edge.m_FreshCapacity;
                deltasByKey.TryGetValue(key, out var desiredDelta);

                if (desiredDelta == 0)
                {
                    if (dict.TryGetValue(key, out var existing))
                    {
                        var restore = ClampCapacity(existing.Baseline);
                        if (sewage) edge.m_SewageCapacity = restore;
                        else edge.m_FreshCapacity = restore;
                        EntityManager.SetComponentData(edgeEntity, edge);
                        dict.Remove(key);
                    }
                    continue;
                }

                var baseline = ResolveBaseline(dict, key, current);
                var desired = ClampCapacity(baseline + desiredDelta);
                if (sewage) edge.m_SewageCapacity = desired;
                else edge.m_FreshCapacity = desired;
                EntityManager.SetComponentData(edgeEntity, edge);

                dict[key] = new TrackedCapacity
                {
                    Baseline = baseline,
                    LastWritten = desired,
                    AppliedDelta = desired - baseline
                };
            }
        }

        private List<Entity> CollectElectricityTradeEdges(bool preferSourceNode)
        {
            var preferred = new List<Entity>();
            var fallback = new List<Entity>();
            var seen = new HashSet<long>();
            var sourceNode = _electricityFlowSystem != null ? _electricityFlowSystem.sourceNode : Entity.Null;

            if (_elecTradeNodeQuery.IsEmptyIgnoreFilter)
                return preferred;

            using (var nodes = _elecTradeNodeQuery.ToEntityArray(Allocator.Temp))
            {
                for (var i = 0; i < nodes.Length; i++)
                {
                    var buffer = EntityManager.GetBuffer<ConnectedFlowEdge>(nodes[i]);
                    for (var j = 0; j < buffer.Length; j++)
                    {
                        var edgeEntity = buffer[j].m_Edge;
                        if (!IsValidElecEdge(edgeEntity))
                            continue;

                        var key = GetEntityKey(edgeEntity);
                        if (!seen.Add(key))
                            continue;

                        var edge = EntityManager.GetComponentData<ElectricityFlowEdge>(edgeEntity);
                        if (preferSourceNode && sourceNode != Entity.Null && edge.m_Start == sourceNode)
                            preferred.Add(edgeEntity);
                        else
                            fallback.Add(edgeEntity);
                    }
                }
            }

            preferred.AddRange(fallback);
            return preferred;
        }

        private List<Entity> CollectWaterTradeEdges(bool sewage)
        {
            var preferred = new List<Entity>();
            var fallback = new List<Entity>();
            var seen = new HashSet<long>();
            var sourceNode = _waterPipeFlowSystem != null ? _waterPipeFlowSystem.sourceNode : Entity.Null;
            var sinkNode = _waterPipeFlowSystem != null ? _waterPipeFlowSystem.sinkNode : Entity.Null;

            if (_waterTradeNodeQuery.IsEmptyIgnoreFilter)
                return preferred;

            using (var nodes = _waterTradeNodeQuery.ToEntityArray(Allocator.Temp))
            {
                for (var i = 0; i < nodes.Length; i++)
                {
                    var buffer = EntityManager.GetBuffer<ConnectedFlowEdge>(nodes[i]);
                    for (var j = 0; j < buffer.Length; j++)
                    {
                        var edgeEntity = buffer[j].m_Edge;
                        if (!IsValidWaterEdge(edgeEntity))
                            continue;

                        var key = GetEntityKey(edgeEntity);
                        if (!seen.Add(key))
                            continue;

                        var edge = EntityManager.GetComponentData<WaterPipeEdge>(edgeEntity);
                        var isPreferred = sewage
                            ? (sinkNode != Entity.Null && edge.m_End == sinkNode)
                            : (sourceNode != Entity.Null && edge.m_Start == sourceNode);
                        if (isPreferred)
                            preferred.Add(edgeEntity);
                        else
                            fallback.Add(edgeEntity);
                    }
                }
            }

            preferred.AddRange(fallback);
            return preferred;
        }

        private void UpdateExchangeHubCountSafe()
        {
            try
            {
                if (_elecProducerQuery.IsEmptyIgnoreFilter)
                {
                    ExchangeHubCount = 0;
                    return;
                }

                var hubPrefab = ExchangeHubPrefabBootstrapSystem.ExchangeHubPrefabEntity;
                var count = 0;
                using (var entities = _elecProducerQuery.ToEntityArray(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        if (IsExchangeHubEntity(entities[i], hubPrefab))
                            count++;
                    }
                }
                ExchangeHubCount = count;
            }
            catch
            {
            }
        }

        private bool IsExchangeHubEntity(Entity entity, Entity hubPrefab)
        {
            var prefabRef = EntityManager.GetComponentData<PrefabRef>(entity);
            if (hubPrefab != Entity.Null && prefabRef.m_Prefab == hubPrefab)
                return true;

            if (_prefabSystem != null && _prefabSystem.TryGetPrefab(prefabRef.m_Prefab, out PrefabBase prefab) && prefab != null)
            {
                return string.Equals(prefab.name, ExchangeHubPrefabName, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        private bool IsValidElecEdge(Entity edge)
        {
            return edge != Entity.Null && EntityManager.Exists(edge) && EntityManager.HasComponent<ElectricityFlowEdge>(edge);
        }

        private bool IsValidWaterEdge(Entity edge)
        {
            return edge != Entity.Null && EntityManager.Exists(edge) && EntityManager.HasComponent<WaterPipeEdge>(edge);
        }

        private void WriteElecEdgeCapacity(Entity edgeEntity, int capacity)
        {
            if (!IsValidElecEdge(edgeEntity))
                return;

            var edge = EntityManager.GetComponentData<ElectricityFlowEdge>(edgeEntity);
            edge.m_Capacity = capacity;
            EntityManager.SetComponentData(edgeEntity, edge);
        }

        private void WriteWaterEdgeCapacity(Entity edgeEntity, int capacity, bool sewage)
        {
            if (!IsValidWaterEdge(edgeEntity))
                return;

            var edge = EntityManager.GetComponentData<WaterPipeEdge>(edgeEntity);
            if (sewage)
                edge.m_SewageCapacity = capacity;
            else
                edge.m_FreshCapacity = capacity;
            EntityManager.SetComponentData(edgeEntity, edge);
        }

        private static int DistributeAdditive(List<Entity> entities, int totalPositiveDelta, Dictionary<long, int> deltasByKey)
        {
            if (entities.Count == 0 || totalPositiveDelta <= 0)
                return 0;

            var perEntity = totalPositiveDelta / entities.Count;
            var remainder = totalPositiveDelta - perEntity * entities.Count;
            var applied = 0;
            for (var i = 0; i < entities.Count; i++)
            {
                var share = perEntity + (i == 0 ? remainder : 0);
                if (share <= 0)
                    continue;
                deltasByKey[GetEntityKey(entities[i])] = share;
                applied += share;
            }
            return applied;
        }

        private static int DistributeEdgeAdditive(List<Entity> edges, int totalPositiveDelta, Dictionary<long, int> deltasByKey)
        {
            if (edges.Count == 0 || totalPositiveDelta <= 0)
                return 0;

            deltasByKey[GetEntityKey(edges[0])] = totalPositiveDelta;
            return totalPositiveDelta;
        }

        private static int ResolveBaseline(Dictionary<long, TrackedCapacity> tracked, long key, int currentValue)
        {
            if (tracked.TryGetValue(key, out var existing) && currentValue == existing.LastWritten)
            {
                return existing.Baseline;
            }

            return Math.Max(0, currentValue);
        }

        private static int ClampCapacity(int value)
        {
            if (value < 0) return 0;
            if (value > MaxSafeCapacity) return MaxSafeCapacity;
            return value;
        }

        private static void PruneMissingTracked(Dictionary<long, TrackedCapacity> tracked, params List<Entity>[] entityLists)
        {
            if (tracked.Count == 0)
                return;

            var present = new HashSet<long>();
            for (var listIdx = 0; listIdx < entityLists.Length; listIdx++)
            {
                var list = entityLists[listIdx];
                for (var i = 0; i < list.Count; i++)
                {
                    present.Add(GetEntityKey(list[i]));
                }
            }

            List<long> toRemove = null;
            foreach (var key in tracked.Keys)
            {
                if (!present.Contains(key))
                {
                    if (toRemove == null) toRemove = new List<long>();
                    toRemove.Add(key);
                }
            }

            if (toRemove != null)
            {
                for (var i = 0; i < toRemove.Count; i++)
                {
                    tracked.Remove(toRemove[i]);
                }
            }
        }

        private void RestoreAllTracked()
        {
            var empty = new Dictionary<long, int>();

            if (!_elecProducerQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _elecProducerQuery.ToEntityArray(Allocator.Temp))
                {
                    var list = new List<Entity>(entities.Length);
                    for (var i = 0; i < entities.Length; i++) list.Add(entities[i]);
                    ReconcileElecBuildings(list, empty);
                }
            }

            ReconcileElecTradeEdges(CollectElectricityTradeEdges(preferSourceNode: true), empty);

            if (!_waterPumpQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _waterPumpQuery.ToEntityArray(Allocator.Temp))
                {
                    var list = new List<Entity>(entities.Length);
                    for (var i = 0; i < entities.Length; i++) list.Add(entities[i]);
                    ReconcileWaterPumps(list, empty);
                }
            }

            ReconcileWaterTradeEdges(CollectWaterTradeEdges(sewage: false), empty, sewage: false);

            if (!_sewageOutletQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _sewageOutletQuery.ToEntityArray(Allocator.Temp))
                {
                    var list = new List<Entity>(entities.Length);
                    for (var i = 0; i < entities.Length; i++) list.Add(entities[i]);
                    ReconcileSewageOutlets(list, empty);
                }
            }

            ReconcileWaterTradeEdges(CollectWaterTradeEdges(sewage: true), empty, sewage: true);

            if (!_garbageFacilityQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _garbageFacilityQuery.ToEntityArray(Allocator.Temp))
                {
                    var list = new List<Entity>(entities.Length);
                    for (var i = 0; i < entities.Length; i++) list.Add(entities[i]);
                    ReconcileGarbageFacilities(list, empty);
                }
            }
        }

        private int ApplyGarbageTarget(int target)
        {
            var facilities = new List<Entity>();
            if (!_garbageFacilityQuery.IsEmptyIgnoreFilter)
            {
                using (var entities = _garbageFacilityQuery.ToEntityArray(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        facilities.Add(entities[i]);
                    }
                }
            }

            var deltasByKey = new Dictionary<long, int>();
            var applied = 0;

            if (target > 0)
            {
                if (facilities.Count > 0)
                {
                    applied = DistributeAdditive(facilities, target, deltasByKey);
                }
                else
                {
                    applied = target;
                }

                if ((_garbageDrainCounter++ & 63) == 0 && !_garbageProducerQuery.IsEmptyIgnoreFilter)
                {
                    var remainingDrain = Math.Max(1, target / 16);
                    using (var producers = _garbageProducerQuery.ToEntityArray(Allocator.Temp))
                    {
                        for (var i = 0; i < producers.Length && remainingDrain > 0; i++)
                        {
                            var entity = producers[i];
                            var prod = EntityManager.GetComponentData<Game.Buildings.GarbageProducer>(entity);
                            if (prod.m_Garbage <= 0)
                                continue;

                            var take = Math.Min(prod.m_Garbage, remainingDrain);
                            prod.m_Garbage -= take;
                            remainingDrain -= take;
                            EntityManager.SetComponentData(entity, prod);
                        }
                    }
                }
            }
            else if (target < 0)
            {
                var remaining = -target;
                for (var i = 0; i < facilities.Count && remaining > 0; i++)
                {
                    var entity = facilities[i];
                    var key = GetEntityKey(entity);
                    var current = EntityManager.GetComponentData<Game.Buildings.GarbageFacility>(entity).m_ProcessingRate;
                    var baseline = ResolveBaseline(_trackedGarbageFacilities, key, current);
                    if (baseline <= 0)
                        continue;

                    var reduction = Math.Min(baseline, remaining);
                    deltasByKey[key] = -reduction;
                    remaining -= reduction;
                    applied -= reduction;
                }
            }

            ReconcileGarbageFacilities(facilities, deltasByKey);
            PruneMissingTracked(_trackedGarbageFacilities, facilities);

            return applied;
        }

        private void ReconcileGarbageFacilities(List<Entity> entities, Dictionary<long, int> deltasByKey)
        {
            for (var i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                var key = GetEntityKey(entity);
                var facility = EntityManager.GetComponentData<Game.Buildings.GarbageFacility>(entity);
                deltasByKey.TryGetValue(key, out var desiredDelta);

                if (desiredDelta == 0)
                {
                    if (_trackedGarbageFacilities.TryGetValue(key, out var existing))
                    {
                        facility.m_ProcessingRate = ClampCapacity(existing.Baseline);
                        EntityManager.SetComponentData(entity, facility);
                        _trackedGarbageFacilities.Remove(key);
                    }
                    continue;
                }

                var baseline = ResolveBaseline(_trackedGarbageFacilities, key, facility.m_ProcessingRate);
                var desired = ClampCapacity(baseline + desiredDelta);
                facility.m_ProcessingRate = desired;
                EntityManager.SetComponentData(entity, facility);

                _trackedGarbageFacilities[key] = new TrackedCapacity
                {
                    Baseline = baseline,
                    LastWritten = desired,
                    AppliedDelta = desired - baseline
                };
            }
        }

        private bool HasAnyTracked()
        {
            return _trackedElecBuildings.Count > 0 ||
                   _trackedElecTradeEdges.Count > 0 ||
                   _trackedWaterPumps.Count > 0 ||
                   _trackedWaterTradeEdges.Count > 0 ||
                   _trackedSewageOutlets.Count > 0 ||
                   _trackedSewageTradeEdges.Count > 0 ||
                   _trackedGarbageFacilities.Count > 0;
        }

        private void ClearAllTracking()
        {
            _trackedElecBuildings.Clear();
            _trackedElecTradeEdges.Clear();
            _trackedWaterPumps.Clear();
            _trackedWaterTradeEdges.Clear();
            _trackedSewageOutlets.Clear();
            _trackedSewageTradeEdges.Clear();
            _trackedGarbageFacilities.Clear();
        }

        private static long GetEntityKey(Entity entity)
        {
            return ((long)entity.Index << 32) | (uint)entity.Version;
        }
    }
}
