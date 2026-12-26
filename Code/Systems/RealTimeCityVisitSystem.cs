using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Rendering;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace MultiSkyLineII
{
    public sealed partial class RealTimeCityVisitSystem : GameSystemBase
    {
        private const int MaxCapturePerFrame = 24;
        private const int MaxReplayPerFrame = 16;

        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage> OutgoingObjects =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage> OutgoingNets =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage> OutgoingDeletes =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage>();

        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage> IncomingObjects =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage> IncomingNets =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage> IncomingDeletes =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage>();

        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage> OutgoingCameras =
            new ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage> IncomingCameras =
            new ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage>();

        private static readonly object StateSync = new object();
        private static volatile bool _hasActiveVisitors;
        private static volatile bool _isVisitingRemoteCity;
        private static string _visitingHostPlayer = string.Empty;
        private static string _localPlayerName = "City";

        public static bool HasActiveVisitors
        {
            get => _hasActiveVisitors;
            set => _hasActiveVisitors = value;
        }

        public static bool IsVisitingRemoteCity
        {
            get => _isVisitingRemoteCity;
            set => _isVisitingRemoteCity = value;
        }

        public static string VisitingHostPlayer
        {
            get { lock (StateSync) return _visitingHostPlayer; }
            set { lock (StateSync) _visitingHostPlayer = value ?? string.Empty; }
        }

        public static string LocalPlayerName
        {
            get { lock (StateSync) return _localPlayerName; }
            set { lock (StateSync) _localPlayerName = string.IsNullOrWhiteSpace(value) ? "City" : value.Trim(); }
        }

        public static long SyncedObjectsAdded { get; private set; }
        public static long SyncedNetsAdded { get; private set; }
        public static long SyncedDeletions { get; private set; }

        internal static void EnqueueIncomingObjectAdd(MultiplayerProtocolCodec.WorldObjectAddMessage msg) => IncomingObjects.Enqueue(msg);
        internal static void EnqueueIncomingNetAdd(MultiplayerProtocolCodec.WorldNetAddMessage msg) => IncomingNets.Enqueue(msg);
        internal static void EnqueueIncomingDelete(MultiplayerProtocolCodec.WorldEntityDeleteMessage msg) => IncomingDeletes.Enqueue(msg);
        internal static void EnqueueIncomingCamera(MultiplayerProtocolCodec.CameraSyncMessage msg) => IncomingCameras.Enqueue(msg);

        internal static bool TryDequeueOutgoingObjectAdd(out MultiplayerProtocolCodec.WorldObjectAddMessage msg) => OutgoingObjects.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingNetAdd(out MultiplayerProtocolCodec.WorldNetAddMessage msg) => OutgoingNets.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingDelete(out MultiplayerProtocolCodec.WorldEntityDeleteMessage msg) => OutgoingDeletes.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingCamera(out MultiplayerProtocolCodec.CameraSyncMessage msg) => OutgoingCameras.TryDequeue(out msg);
        internal static void EnqueueOutgoingCamera(MultiplayerProtocolCodec.CameraSyncMessage msg) => OutgoingCameras.Enqueue(msg);

        internal static bool TryDequeueIncomingCamera(out MultiplayerProtocolCodec.CameraSyncMessage msg) => IncomingCameras.TryDequeue(out msg);

        public static void ResetSession()
        {
            _hasActiveVisitors = false;
            _isVisitingRemoteCity = false;
            SyncedObjectsAdded = 0;
            SyncedNetsAdded = 0;
            SyncedDeletions = 0;
            lock (StateSync)
            {
                _visitingHostPlayer = string.Empty;
            }
            while (OutgoingObjects.TryDequeue(out _)) { }
            while (OutgoingNets.TryDequeue(out _)) { }
            while (OutgoingDeletes.TryDequeue(out _)) { }
            while (IncomingObjects.TryDequeue(out _)) { }
            while (IncomingNets.TryDequeue(out _)) { }
            while (IncomingDeletes.TryDequeue(out _)) { }
            while (OutgoingCameras.TryDequeue(out _)) { }
            while (IncomingCameras.TryDequeue(out _)) { }
            RealTimeVisitOverlaySystem.Reset();
        }

        private PrefabSystem _prefabSystem;
        private EntityQuery _createdObjectsQuery;
        private EntityQuery _createdNetsQuery;
        private EntityQuery _deletedObjectsQuery;
        private EntityQuery _deletedNetsQuery;
        private EntityQuery _allObjectsQuery;
        private EntityQuery _allNetsQuery;
        private readonly List<Entity> _createdDefinitionEntities = new List<Entity>();

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();

            _createdObjectsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Created>(),
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                Any = new[]
                {
                    ComponentType.ReadOnly<Game.Buildings.Building>(),
                    ComponentType.ReadOnly<Game.Objects.Static>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Game.Common.Owner>()
                }
            });

            _createdNetsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Created>(),
                    ComponentType.ReadOnly<Game.Net.Edge>(),
                    ComponentType.ReadOnly<Game.Net.Curve>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Game.Common.Owner>()
                }
            });

            _deletedObjectsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                Any = new[]
                {
                    ComponentType.ReadOnly<Game.Buildings.Building>(),
                    ComponentType.ReadOnly<Game.Objects.Static>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Common.Owner>()
                }
            });

            _deletedNetsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Game.Net.Edge>(),
                    ComponentType.ReadOnly<Game.Net.Curve>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Common.Owner>()
                }
            });

            _allObjectsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>()
                },
                Any = new[]
                {
                    ComponentType.ReadOnly<Game.Buildings.Building>(),
                    ComponentType.ReadOnly<Game.Objects.Static>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Common.Owner>()
                }
            });

            _allNetsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Net.Edge>(),
                    ComponentType.ReadOnly<Game.Net.Curve>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Common.Owner>()
                }
            });
        }

        protected override void OnUpdate()
        {
            CleanupPreviousDefinitions();

            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
                return;

            if (_prefabSystem == null)
            {
                _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            }

            if (_hasActiveVisitors && !_isVisitingRemoteCity)
            {
                CaptureHostChanges();
            }

            if (_isVisitingRemoteCity)
            {
                ReplayVisitorChanges();
            }
        }

        private void CleanupPreviousDefinitions()
        {
            if (_createdDefinitionEntities.Count == 0)
                return;

            for (var i = 0; i < _createdDefinitionEntities.Count; i++)
            {
                var entity = _createdDefinitionEntities[i];
                if (EntityManager.Exists(entity))
                {
                    EntityManager.DestroyEntity(entity);
                }
            }
            _createdDefinitionEntities.Clear();
        }

        private void CaptureHostChanges()
        {
            var hostName = LocalPlayerName;
            CaptureCreatedObjects(hostName);
            CaptureCreatedNets(hostName);
            CaptureDeletedObjects(hostName);
            CaptureDeletedNets(hostName);
        }

        private void CaptureCreatedObjects(string hostName)
        {
            if (_createdObjectsQuery.IsEmptyIgnoreFilter)
                return;

            using (var entities = _createdObjectsQuery.ToEntityArray(Allocator.Temp))
            using (var prefabs = _createdObjectsQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            using (var transforms = _createdObjectsQuery.ToComponentDataArray<Game.Objects.Transform>(Allocator.Temp))
            {
                var limit = Math.Min(entities.Length, MaxCapturePerFrame);
                for (var i = 0; i < limit; i++)
                {
                    if (!_prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) || prefab == null || string.IsNullOrWhiteSpace(prefab.name))
                        continue;

                    var elev = 0f;
                    if (EntityManager.HasComponent<Game.Objects.Elevation>(entities[i]))
                    {
                        elev = EntityManager.GetComponentData<Game.Objects.Elevation>(entities[i]).m_Elevation;
                    }

                    var t = transforms[i];
                    OutgoingObjects.Enqueue(new MultiplayerProtocolCodec.WorldObjectAddMessage
                    {
                        HostPlayer = hostName,
                        PrefabType = prefab.GetType().Name,
                        PrefabName = prefab.name,
                        PosX = t.m_Position.x,
                        PosY = t.m_Position.y,
                        PosZ = t.m_Position.z,
                        RotX = t.m_Rotation.value.x,
                        RotY = t.m_Rotation.value.y,
                        RotZ = t.m_Rotation.value.z,
                        RotW = t.m_Rotation.value.w,
                        Elevation = elev
                    });
                }
            }
        }

        private void CaptureCreatedNets(string hostName)
        {
            if (_createdNetsQuery.IsEmptyIgnoreFilter)
                return;

            using (var entities = _createdNetsQuery.ToEntityArray(Allocator.Temp))
            using (var curves = _createdNetsQuery.ToComponentDataArray<Game.Net.Curve>(Allocator.Temp))
            using (var prefabs = _createdNetsQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                var limit = Math.Min(entities.Length, MaxCapturePerFrame);
                for (var i = 0; i < limit; i++)
                {
                    if (!_prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) || prefab == null || string.IsNullOrWhiteSpace(prefab.name))
                        continue;

                    var e0 = 0f;
                    var e1 = 0f;
                    if (EntityManager.HasComponent<Game.Net.Elevation>(entities[i]))
                    {
                        var ev = EntityManager.GetComponentData<Game.Net.Elevation>(entities[i]).m_Elevation;
                        e0 = ev.x;
                        e1 = ev.y;
                    }

                    var b = curves[i].m_Bezier;
                    OutgoingNets.Enqueue(new MultiplayerProtocolCodec.WorldNetAddMessage
                    {
                        HostPlayer = hostName,
                        PrefabType = prefab.GetType().Name,
                        PrefabName = prefab.name,
                        Ax = b.a.x, Ay = b.a.y, Az = b.a.z,
                        Bx = b.b.x, By = b.b.y, Bz = b.b.z,
                        Cx = b.c.x, Cy = b.c.y, Cz = b.c.z,
                        Dx = b.d.x, Dy = b.d.y, Dz = b.d.z,
                        Elev0 = e0,
                        Elev1 = e1
                    });
                }
            }
        }

        private void CaptureDeletedObjects(string hostName)
        {
            if (_deletedObjectsQuery.IsEmptyIgnoreFilter)
                return;

            using (var prefabs = _deletedObjectsQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            using (var transforms = _deletedObjectsQuery.ToComponentDataArray<Game.Objects.Transform>(Allocator.Temp))
            {
                var limit = Math.Min(prefabs.Length, MaxCapturePerFrame);
                for (var i = 0; i < limit; i++)
                {
                    if (!_prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) || prefab == null || string.IsNullOrWhiteSpace(prefab.name))
                        continue;

                    var p = transforms[i].m_Position;
                    OutgoingDeletes.Enqueue(new MultiplayerProtocolCodec.WorldEntityDeleteMessage
                    {
                        HostPlayer = hostName,
                        Kind = "O",
                        PrefabName = prefab.name,
                        X = p.x,
                        Y = p.y,
                        Z = p.z
                    });
                }
            }
        }

        private void CaptureDeletedNets(string hostName)
        {
            if (_deletedNetsQuery.IsEmptyIgnoreFilter)
                return;

            using (var curves = _deletedNetsQuery.ToComponentDataArray<Game.Net.Curve>(Allocator.Temp))
            using (var prefabs = _deletedNetsQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                var limit = Math.Min(prefabs.Length, MaxCapturePerFrame);
                for (var i = 0; i < limit; i++)
                {
                    if (!_prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) || prefab == null || string.IsNullOrWhiteSpace(prefab.name))
                        continue;

                    var b = curves[i].m_Bezier;
                    var mid = 0.125f * b.a + 0.375f * b.b + 0.375f * b.c + 0.125f * b.d;
                    OutgoingDeletes.Enqueue(new MultiplayerProtocolCodec.WorldEntityDeleteMessage
                    {
                        HostPlayer = hostName,
                        Kind = "N",
                        PrefabName = prefab.name,
                        X = mid.x,
                        Y = mid.y,
                        Z = mid.z
                    });
                }
            }
        }

        private void ReplayVisitorChanges()
        {
            var objCount = 0;
            while (objCount < MaxReplayPerFrame && IncomingObjects.TryDequeue(out var objMsg))
            {
                objCount++;
                if (TrySpawnObjectDefinition(objMsg))
                {
                    SyncedObjectsAdded++;
                }
            }

            var netCount = 0;
            while (netCount < MaxReplayPerFrame && IncomingNets.TryDequeue(out var netMsg))
            {
                netCount++;
                if (TrySpawnNetDefinition(netMsg))
                {
                    SyncedNetsAdded++;
                }
            }

            var delCount = 0;
            while (delCount < MaxReplayPerFrame && IncomingDeletes.TryDequeue(out var delMsg))
            {
                delCount++;
                if (TryApplyDelete(delMsg))
                {
                    SyncedDeletions++;
                }
            }
        }

        private bool TrySpawnObjectDefinition(MultiplayerProtocolCodec.WorldObjectAddMessage msg)
        {
            try
            {
                var prefabId = new PrefabID(msg.PrefabType, msg.PrefabName);
                if (!_prefabSystem.TryGetPrefab(prefabId, out PrefabBase prefab) || prefab == null)
                    return false;
                if (!_prefabSystem.TryGetEntity(prefab, out var prefabEntity) || prefabEntity == Entity.Null)
                    return false;

                var pos = new float3(msg.PosX, msg.PosY, msg.PosZ);
                var rot = new quaternion(msg.RotX, msg.RotY, msg.RotZ, msg.RotW);
                var defEntity = EntityManager.CreateEntity();
                EntityManager.AddComponentData(defEntity, new CreationDefinition
                {
                    m_Prefab = prefabEntity,
                    m_Flags = CreationFlags.Permanent,
                    m_RandomSeed = unchecked((int)(msg.PosX * 31f + msg.PosZ * 17f))
                });
                EntityManager.AddComponentData(defEntity, new ObjectDefinition
                {
                    m_Position = pos,
                    m_LocalPosition = pos,
                    m_Rotation = rot,
                    m_LocalRotation = rot,
                    m_Scale = new float3(1f, 1f, 1f),
                    m_Elevation = msg.Elevation,
                    m_Probability = 100
                });
                EntityManager.AddComponent<Updated>(defEntity);
                _createdDefinitionEntities.Add(defEntity);
                return true;
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"Live visit object sync failed ({msg.PrefabName}): {e.Message}");
                return false;
            }
        }

        private bool TrySpawnNetDefinition(MultiplayerProtocolCodec.WorldNetAddMessage msg)
        {
            try
            {
                var prefabId = new PrefabID(msg.PrefabType, msg.PrefabName);
                if (!_prefabSystem.TryGetPrefab(prefabId, out PrefabBase prefab) || prefab == null)
                    return false;
                if (!_prefabSystem.TryGetEntity(prefab, out var prefabEntity) || prefabEntity == Entity.Null)
                    return false;

                var a = new float3(msg.Ax, msg.Ay, msg.Az);
                var b = new float3(msg.Bx, msg.By, msg.Bz);
                var c = new float3(msg.Cx, msg.Cy, msg.Cz);
                var d = new float3(msg.Dx, msg.Dy, msg.Dz);
                var bezier = new Bezier4x3(a, b, c, d);
                var length = math.distance(a, b) + math.distance(b, c) + math.distance(c, d);
                if (length <= 0.1f)
                {
                    length = math.max(0.1f, math.distance(a, d));
                }

                var defEntity = EntityManager.CreateEntity();
                EntityManager.AddComponentData(defEntity, new CreationDefinition
                {
                    m_Prefab = prefabEntity,
                    m_Flags = CreationFlags.Permanent
                });
                EntityManager.AddComponentData(defEntity, new NetCourse
                {
                    m_Curve = bezier,
                    m_Elevation = new float2(msg.Elev0, msg.Elev1),
                    m_Length = length,
                    m_FixedIndex = -1,
                    m_StartPosition = new CoursePos
                    {
                        m_Position = a,
                        m_Rotation = quaternion.identity,
                        m_Elevation = new float2(msg.Elev0, msg.Elev0),
                        m_CourseDelta = 0f,
                        m_Flags = CoursePosFlags.IsFirst
                    },
                    m_EndPosition = new CoursePos
                    {
                        m_Position = d,
                        m_Rotation = quaternion.identity,
                        m_Elevation = new float2(msg.Elev1, msg.Elev1),
                        m_CourseDelta = 1f,
                        m_Flags = CoursePosFlags.IsLast
                    }
                });
                EntityManager.AddComponent<Updated>(defEntity);
                _createdDefinitionEntities.Add(defEntity);
                return true;
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"Live visit net sync failed ({msg.PrefabName}): {e.Message}");
                return false;
            }
        }

        private bool TryApplyDelete(MultiplayerProtocolCodec.WorldEntityDeleteMessage msg)
        {
            var targetPos = new float3(msg.X, msg.Y, msg.Z);
            if (string.Equals(msg.Kind, "N", StringComparison.OrdinalIgnoreCase))
            {
                if (_allNetsQuery.IsEmptyIgnoreFilter)
                    return false;

                Entity best = Entity.Null;
                Game.Net.Edge bestEdge = default;
                var bestDistSq = 6.0f * 6.0f;

                using (var entities = _allNetsQuery.ToEntityArray(Allocator.Temp))
                using (var edges = _allNetsQuery.ToComponentDataArray<Game.Net.Edge>(Allocator.Temp))
                using (var curves = _allNetsQuery.ToComponentDataArray<Game.Net.Curve>(Allocator.Temp))
                using (var prefabs = _allNetsQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        var b = curves[i].m_Bezier;
                        var mid = 0.125f * b.a + 0.375f * b.b + 0.375f * b.c + 0.125f * b.d;
                        var distSq = math.distancesq(mid, targetPos);
                        if (distSq >= bestDistSq)
                            continue;

                        if (!string.IsNullOrEmpty(msg.PrefabName) &&
                            _prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) &&
                            prefab != null &&
                            !string.Equals(prefab.name, msg.PrefabName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        bestDistSq = distSq;
                        best = entities[i];
                        bestEdge = edges[i];
                    }
                }

                if (best != Entity.Null && EntityManager.Exists(best) && !EntityManager.HasComponent<Deleted>(best))
                {
                    EntityManager.AddComponent<Deleted>(best);
                    if (bestEdge.m_Start != Entity.Null && EntityManager.Exists(bestEdge.m_Start) && !EntityManager.HasComponent<Deleted>(bestEdge.m_Start) && !EntityManager.HasComponent<Updated>(bestEdge.m_Start))
                        EntityManager.AddComponent<Updated>(bestEdge.m_Start);
                    if (bestEdge.m_End != Entity.Null && EntityManager.Exists(bestEdge.m_End) && !EntityManager.HasComponent<Deleted>(bestEdge.m_End) && !EntityManager.HasComponent<Updated>(bestEdge.m_End))
                        EntityManager.AddComponent<Updated>(bestEdge.m_End);
                    return true;
                }
                return false;
            }
            else
            {
                if (_allObjectsQuery.IsEmptyIgnoreFilter)
                    return false;

                Entity best = Entity.Null;
                var bestDistSq = 4.5f * 4.5f;

                using (var entities = _allObjectsQuery.ToEntityArray(Allocator.Temp))
                using (var transforms = _allObjectsQuery.ToComponentDataArray<Game.Objects.Transform>(Allocator.Temp))
                using (var prefabs = _allObjectsQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
                {
                    for (var i = 0; i < entities.Length; i++)
                    {
                        var distSq = math.distancesq(transforms[i].m_Position, targetPos);
                        if (distSq >= bestDistSq)
                            continue;

                        if (!string.IsNullOrEmpty(msg.PrefabName) &&
                            _prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) &&
                            prefab != null &&
                            !string.Equals(prefab.name, msg.PrefabName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        bestDistSq = distSq;
                        best = entities[i];
                    }
                }

                if (best != Entity.Null && EntityManager.Exists(best) && !EntityManager.HasComponent<Deleted>(best))
                {
                    EntityManager.AddComponent<Deleted>(best);
                    return true;
                }
                return false;
            }
        }
    }

    public sealed partial class RealTimeVisitOverlaySystem : GameSystemBase
    {
        public static bool FollowHostCamera { get; set; }
        public static bool JumpToHostRequested { get; set; }
        public static bool HasHostCamera { get; private set; }
        public static float3 HostPivot { get; private set; }
        public static float3 HostCameraPos { get; private set; }
        public static float2 HostAngle { get; private set; }
        public static float HostZoom { get; private set; }

        public static void Reset()
        {
            FollowHostCamera = false;
            JumpToHostRequested = false;
            HasHostCamera = false;
            HostPivot = float3.zero;
            HostCameraPos = float3.zero;
            HostAngle = float2.zero;
            HostZoom = 0f;
        }

        private OverlayRenderSystem _overlayRenderSystem;
        private SimulationSystem _simulationSystem;
        private DateTime _nextCameraBroadcastUtc = DateTime.MinValue;
        private float _lastSyncedHostSpeed = -1f;

        protected override void OnCreate()
        {
            base.OnCreate();
            _overlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            _simulationSystem = World.GetExistingSystemManaged<SimulationSystem>();
        }

        protected override void OnUpdate()
        {
            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
                return;

            if (_simulationSystem == null)
            {
                _simulationSystem = World.GetExistingSystemManaged<SimulationSystem>();
            }

            // Host broadcasts live camera + sim speed every 220ms while visited
            if (RealTimeCityVisitSystem.HasActiveVisitors && !RealTimeCityVisitSystem.IsVisitingRemoteCity)
            {
                var nowUtc = DateTime.UtcNow;
                if (nowUtc >= _nextCameraBroadcastUtc && CameraController.TryGet(out var hostCam) && hostCam != null)
                {
                    _nextCameraBroadcastUtc = nowUtc.AddMilliseconds(220);
                    var simSpeed = _simulationSystem != null ? _simulationSystem.selectedSpeed : 1f;
                    var paused = simSpeed <= 0.001f;
                    RealTimeCityVisitSystem.EnqueueOutgoingCamera(new MultiplayerProtocolCodec.CameraSyncMessage
                    {
                        HostPlayer = RealTimeCityVisitSystem.LocalPlayerName,
                        PivotX = hostCam.pivot.x,
                        PivotY = hostCam.pivot.y,
                        PivotZ = hostCam.pivot.z,
                        PosX = hostCam.position.x,
                        PosY = hostCam.position.y,
                        PosZ = hostCam.position.z,
                        AngleX = hostCam.angle.x,
                        AngleY = hostCam.angle.y,
                        Zoom = hostCam.zoom,
                        IsPaused = paused,
                        SimSpeed = paused ? 0 : Math.Max(1, (int)Math.Round(simSpeed))
                    });
                }
            }

            if (!RealTimeCityVisitSystem.IsVisitingRemoteCity)
                return;

            // Drain incoming camera updates keeping the latest
            MultiplayerProtocolCodec.CameraSyncMessage latestCam = default;
            var gotCam = false;
            while (RealTimeCityVisitSystem.TryDequeueIncomingCamera(out var camMsg))
            {
                latestCam = camMsg;
                gotCam = true;
            }

            if (gotCam)
            {
                HostPivot = new float3(latestCam.PivotX, latestCam.PivotY, latestCam.PivotZ);
                HostCameraPos = new float3(latestCam.PosX, latestCam.PosY, latestCam.PosZ);
                HostAngle = new float2(latestCam.AngleX, latestCam.AngleY);
                HostZoom = latestCam.Zoom;
                HasHostCamera = true;

                var desiredSpeed = latestCam.IsPaused ? 0f : (float)Math.Max(1, latestCam.SimSpeed);
                if (_simulationSystem != null && Math.Abs(desiredSpeed - _lastSyncedHostSpeed) > 0.01f)
                {
                    _lastSyncedHostSpeed = desiredSpeed;
                    _simulationSystem.selectedSpeed = desiredSpeed;
                }
            }

            if (!HasHostCamera)
                return;

            if (CameraController.TryGet(out var visitorCam) && visitorCam != null)
            {
                if (JumpToHostRequested)
                {
                    visitorCam.pivot = new Vector3(HostPivot.x, HostPivot.y, HostPivot.z);
                    visitorCam.angle = HostAngle;
                    visitorCam.zoom = HostZoom;
                    JumpToHostRequested = false;
                }
                else if (FollowHostCamera)
                {
                    var dt = Mathf.Clamp01(UnityEngine.Time.unscaledDeltaTime * 5.5f);
                    visitorCam.pivot = Vector3.Lerp(visitorCam.pivot, new Vector3(HostPivot.x, HostPivot.y, HostPivot.z), dt);
                    visitorCam.angle = CameraController.LerpAngle(visitorCam.angle, HostAngle, dt);
                    visitorCam.zoom = Mathf.Lerp(visitorCam.zoom, HostZoom, dt);
                }
            }

            // Render glowing 3D Host Camera Beacon
            var buffer = _overlayRenderSystem.GetBuffer(out var deps);
            deps.Complete();

            var outerColor = new UnityEngine.Color(0.22f, 0.86f, 1.0f, 0.92f);
            var innerColor = new UnityEngine.Color(1.0f, 0.85f, 0.25f, 0.95f);
            var beamColor = new UnityEngine.Color(0.22f, 0.86f, 1.0f, 0.78f);

            buffer.DrawCircle(outerColor, HostPivot + new float3(0f, 2f, 0f), 28f);
            buffer.DrawCircle(innerColor, HostPivot + new float3(0f, 2.5f, 0f), 10f);
            buffer.DrawLine(beamColor, new Line3.Segment(HostPivot, HostPivot + new float3(0f, 120f, 0f)), 2.5f, true);

            _overlayRenderSystem.AddBufferWriter(default);
        }
    }
}
