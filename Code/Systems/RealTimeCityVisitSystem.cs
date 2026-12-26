using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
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
using Game.Zones;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace MultiSkyLineII
{
    public sealed partial class RealTimeCityVisitSystem : GameSystemBase
    {
        private struct ReplayEchoEntry
        {
            public float3 Position;
            public DateTime UntilUtc;
        }

        private const int MaxCapturePerFrame = 24;
        private const int MaxZoneCapturePerFrame = 12;
        private const int MaxReplayPerFrame = 16;
        private const float EchoSuppressRadiusSq = 2.5f * 2.5f;

        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage> OutgoingObjects =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage> OutgoingNets =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage> OutgoingDeletes =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldZoneUpdateMessage> OutgoingZones =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldZoneUpdateMessage>();

        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage> IncomingObjects =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldObjectAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage> IncomingNets =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldNetAddMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage> IncomingDeletes =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldEntityDeleteMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.WorldZoneUpdateMessage> IncomingZones =
            new ConcurrentQueue<MultiplayerProtocolCodec.WorldZoneUpdateMessage>();

        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage> OutgoingCameras =
            new ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage>();
        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage> IncomingCameras =
            new ConcurrentQueue<MultiplayerProtocolCodec.CameraSyncMessage>();

        private static readonly ConcurrentQueue<MultiplayerProtocolCodec.MapPingMessage> OutgoingPings =
            new ConcurrentQueue<MultiplayerProtocolCodec.MapPingMessage>();

        private static readonly object StateSync = new object();
        private static volatile bool _hasActiveVisitors;
        private static volatile bool _isVisitingRemoteCity;
        private static volatile bool _coopBuildEnabled;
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

        public static bool CoopBuildEnabled
        {
            get => _coopBuildEnabled;
            set => _coopBuildEnabled = value;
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
        public static long SyncedZonesUpdated { get; private set; }

        internal static void EnqueueIncomingObjectAdd(MultiplayerProtocolCodec.WorldObjectAddMessage msg) => IncomingObjects.Enqueue(msg);
        internal static void EnqueueIncomingNetAdd(MultiplayerProtocolCodec.WorldNetAddMessage msg) => IncomingNets.Enqueue(msg);
        internal static void EnqueueIncomingDelete(MultiplayerProtocolCodec.WorldEntityDeleteMessage msg) => IncomingDeletes.Enqueue(msg);
        internal static void EnqueueIncomingZoneUpdate(MultiplayerProtocolCodec.WorldZoneUpdateMessage msg) => IncomingZones.Enqueue(msg);
        internal static void EnqueueIncomingCamera(MultiplayerProtocolCodec.CameraSyncMessage msg) => IncomingCameras.Enqueue(msg);

        internal static bool TryDequeueOutgoingObjectAdd(out MultiplayerProtocolCodec.WorldObjectAddMessage msg) => OutgoingObjects.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingNetAdd(out MultiplayerProtocolCodec.WorldNetAddMessage msg) => OutgoingNets.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingDelete(out MultiplayerProtocolCodec.WorldEntityDeleteMessage msg) => OutgoingDeletes.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingZoneUpdate(out MultiplayerProtocolCodec.WorldZoneUpdateMessage msg) => OutgoingZones.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingCamera(out MultiplayerProtocolCodec.CameraSyncMessage msg) => OutgoingCameras.TryDequeue(out msg);
        internal static bool TryDequeueOutgoingPing(out MultiplayerProtocolCodec.MapPingMessage msg) => OutgoingPings.TryDequeue(out msg);

        internal static void EnqueueOutgoingCamera(MultiplayerProtocolCodec.CameraSyncMessage msg) => OutgoingCameras.Enqueue(msg);
        internal static void EnqueueOutgoingPing(MultiplayerProtocolCodec.MapPingMessage msg) => OutgoingPings.Enqueue(msg);
        internal static bool TryDequeueIncomingCamera(out MultiplayerProtocolCodec.CameraSyncMessage msg) => IncomingCameras.TryDequeue(out msg);

        public static void ResetSession()
        {
            _hasActiveVisitors = false;
            _isVisitingRemoteCity = false;
            SyncedObjectsAdded = 0;
            SyncedNetsAdded = 0;
            SyncedDeletions = 0;
            SyncedZonesUpdated = 0;
            lock (StateSync)
            {
                _visitingHostPlayer = string.Empty;
            }
            while (OutgoingObjects.TryDequeue(out _)) { }
            while (OutgoingNets.TryDequeue(out _)) { }
            while (OutgoingDeletes.TryDequeue(out _)) { }
            while (OutgoingZones.TryDequeue(out _)) { }
            while (IncomingObjects.TryDequeue(out _)) { }
            while (IncomingNets.TryDequeue(out _)) { }
            while (IncomingDeletes.TryDequeue(out _)) { }
            while (IncomingZones.TryDequeue(out _)) { }
            while (OutgoingCameras.TryDequeue(out _)) { }
            while (IncomingCameras.TryDequeue(out _)) { }
            while (OutgoingPings.TryDequeue(out _)) { }
            RealTimeVisitOverlaySystem.Reset();
        }

        private PrefabSystem _prefabSystem;
        private ZoneSystem _zoneSystem;
        private EntityQuery _createdObjectsQuery;
        private EntityQuery _createdNetsQuery;
        private EntityQuery _deletedObjectsQuery;
        private EntityQuery _deletedNetsQuery;
        private EntityQuery _allObjectsQuery;
        private EntityQuery _allNetsQuery;
        private EntityQuery _updatedZoneBlocksQuery;
        private EntityQuery _allZoneBlocksQuery;

        private readonly List<Entity> _createdDefinitionEntities = new List<Entity>();
        private readonly List<ReplayEchoEntry> _recentReplayedPositions = new List<ReplayEchoEntry>();
        private readonly Dictionary<long, string> _lastBlockZoneSignature = new Dictionary<long, string>();

        protected override void OnCreate()
        {
            base.OnCreate();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _zoneSystem = World.GetExistingSystemManaged<ZoneSystem>();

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

            _updatedZoneBlocksQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Updated>(),
                    ComponentType.ReadOnly<Game.Zones.Block>(),
                    ComponentType.ReadOnly<Game.Zones.Cell>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>()
                }
            });

            _allZoneBlocksQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Zones.Block>(),
                    ComponentType.ReadWrite<Game.Zones.Cell>()
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Deleted>()
                }
            });
        }

        protected override void OnUpdate()
        {
            CleanupPreviousDefinitions();
            PruneEchoPositions();

            if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
                return;

            if (_prefabSystem == null)
                _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            if (_zoneSystem == null)
                _zoneSystem = World.GetExistingSystemManaged<ZoneSystem>();

            var shouldCapture = (_hasActiveVisitors && !_isVisitingRemoteCity) ||
                                (_isVisitingRemoteCity && _coopBuildEnabled);
            var shouldReplay = _isVisitingRemoteCity ||
                               (_hasActiveVisitors && _coopBuildEnabled);

            if (shouldReplay)
            {
                ReplayChanges();
            }

            if (shouldCapture)
            {
                var sessionKey = _isVisitingRemoteCity ? VisitingHostPlayer : LocalPlayerName;
                CaptureChanges(sessionKey);
            }

            if (_lastBlockZoneSignature.Count > 2000)
            {
                _lastBlockZoneSignature.Clear();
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
                    EntityManager.DestroyEntity(entity);
            }
            _createdDefinitionEntities.Clear();
        }

        private void RecordReplayEcho(float3 pos)
        {
            _recentReplayedPositions.Add(new ReplayEchoEntry
            {
                Position = pos,
                UntilUtc = DateTime.UtcNow.AddSeconds(2.5)
            });
            if (_recentReplayedPositions.Count > 256)
            {
                _recentReplayedPositions.RemoveAt(0);
            }
        }

        private void PruneEchoPositions()
        {
            if (_recentReplayedPositions.Count == 0)
                return;

            var now = DateTime.UtcNow;
            for (var i = _recentReplayedPositions.Count - 1; i >= 0; i--)
            {
                if (now >= _recentReplayedPositions[i].UntilUtc)
                    _recentReplayedPositions.RemoveAt(i);
            }
        }

        private bool IsNearRecentReplay(float3 pos)
        {
            for (var i = 0; i < _recentReplayedPositions.Count; i++)
            {
                if (math.distancesq(_recentReplayedPositions[i].Position, pos) <= EchoSuppressRadiusSq)
                    return true;
            }
            return false;
        }

        private void CaptureChanges(string sessionHostName)
        {
            CaptureCreatedObjects(sessionHostName);
            CaptureCreatedNets(sessionHostName);
            CaptureDeletedObjects(sessionHostName);
            CaptureDeletedNets(sessionHostName);
            CaptureUpdatedZones(sessionHostName);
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
                    var t = transforms[i];
                    if (IsNearRecentReplay(t.m_Position))
                        continue;

                    if (!_prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) || prefab == null || string.IsNullOrWhiteSpace(prefab.name))
                        continue;

                    var elev = 0f;
                    if (EntityManager.HasComponent<Game.Objects.Elevation>(entities[i]))
                        elev = EntityManager.GetComponentData<Game.Objects.Elevation>(entities[i]).m_Elevation;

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
                    var b = curves[i].m_Bezier;
                    var mid = 0.125f * b.a + 0.375f * b.b + 0.375f * b.c + 0.125f * b.d;
                    if (IsNearRecentReplay(mid))
                        continue;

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
                    var p = transforms[i].m_Position;
                    if (IsNearRecentReplay(p))
                        continue;

                    if (!_prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) || prefab == null || string.IsNullOrWhiteSpace(prefab.name))
                        continue;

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
                    var b = curves[i].m_Bezier;
                    var mid = 0.125f * b.a + 0.375f * b.b + 0.375f * b.c + 0.125f * b.d;
                    if (IsNearRecentReplay(mid))
                        continue;

                    if (!_prefabSystem.TryGetPrefab(prefabs[i].m_Prefab, out PrefabBase prefab) || prefab == null || string.IsNullOrWhiteSpace(prefab.name))
                        continue;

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

        private void CaptureUpdatedZones(string hostName)
        {
            if (_zoneSystem == null || _updatedZoneBlocksQuery.IsEmptyIgnoreFilter)
                return;

            using (var entities = _updatedZoneBlocksQuery.ToEntityArray(Allocator.Temp))
            using (var blocks = _updatedZoneBlocksQuery.ToComponentDataArray<Game.Zones.Block>(Allocator.Temp))
            {
                var limit = Math.Min(entities.Length, MaxZoneCapturePerFrame);
                for (var i = 0; i < limit; i++)
                {
                    var block = blocks[i];
                    if (IsNearRecentReplay(block.m_Position))
                        continue;

                    var cells = EntityManager.GetBuffer<Game.Zones.Cell>(entities[i]);
                    if (cells.Length <= 0 || cells.Length > 256)
                        continue;

                    var palette = new List<string>();
                    var paletteIndex = new Dictionary<string, int>(StringComparer.Ordinal);
                    var indices = new int[cells.Length];

                    for (var c = 0; c < cells.Length; c++)
                    {
                        var zoneName = string.Empty;
                        var zType = cells[c].m_Zone;
                        if (zType.m_Index != 0)
                        {
                            var zPrefabEntity = _zoneSystem.GetPrefab(zType);
                            if (zPrefabEntity != Entity.Null && _prefabSystem.TryGetPrefab(zPrefabEntity, out PrefabBase zp) && zp != null)
                            {
                                zoneName = zp.name ?? string.Empty;
                            }
                        }

                        if (!paletteIndex.TryGetValue(zoneName, out var pIdx))
                        {
                            pIdx = palette.Count;
                            palette.Add(zoneName);
                            paletteIndex[zoneName] = pIdx;
                        }
                        indices[c] = pIdx;
                    }

                    var paletteCsv = string.Join(",", palette);
                    var rle = EncodeRle(indices);
                    var signature = paletteCsv + "#" + rle;
                    var key = ((long)entities[i].Index << 32) | (uint)entities[i].Version;
                    if (_lastBlockZoneSignature.TryGetValue(key, out var prevSig) && string.Equals(prevSig, signature, StringComparison.Ordinal))
                        continue;

                    _lastBlockZoneSignature[key] = signature;
                    OutgoingZones.Enqueue(new MultiplayerProtocolCodec.WorldZoneUpdateMessage
                    {
                        HostPlayer = hostName,
                        BlockX = block.m_Position.x,
                        BlockY = block.m_Position.y,
                        BlockZ = block.m_Position.z,
                        SizeX = block.m_Size.x,
                        SizeY = block.m_Size.y,
                        PaletteCsv = paletteCsv,
                        CellsRle = rle
                    });
                }
            }
        }

        private void ReplayChanges()
        {
            var objCount = 0;
            while (objCount < MaxReplayPerFrame && IncomingObjects.TryDequeue(out var objMsg))
            {
                objCount++;
                if (TrySpawnObjectDefinition(objMsg))
                    SyncedObjectsAdded++;
            }

            var netCount = 0;
            while (netCount < MaxReplayPerFrame && IncomingNets.TryDequeue(out var netMsg))
            {
                netCount++;
                if (TrySpawnNetDefinition(netMsg))
                    SyncedNetsAdded++;
            }

            var delCount = 0;
            while (delCount < MaxReplayPerFrame && IncomingDeletes.TryDequeue(out var delMsg))
            {
                delCount++;
                if (TryApplyDelete(delMsg))
                    SyncedDeletions++;
            }

            var zoneCount = 0;
            while (zoneCount < MaxZoneCapturePerFrame && IncomingZones.TryDequeue(out var zoneMsg))
            {
                zoneCount++;
                if (TryApplyZoneUpdate(zoneMsg))
                    SyncedZonesUpdated++;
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
                RecordReplayEcho(pos);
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
                var mid = 0.125f * a + 0.375f * b + 0.375f * c + 0.125f * d;
                var bezier = new Bezier4x3(a, b, c, d);
                var length = math.distance(a, b) + math.distance(b, c) + math.distance(c, d);
                if (length <= 0.1f)
                    length = math.max(0.1f, math.distance(a, d));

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
                RecordReplayEcho(mid);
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
                    RecordReplayEcho(targetPos);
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
                    RecordReplayEcho(targetPos);
                    EntityManager.AddComponent<Deleted>(best);
                    return true;
                }
                return false;
            }
        }

        private bool TryApplyZoneUpdate(MultiplayerProtocolCodec.WorldZoneUpdateMessage msg)
        {
            if (_allZoneBlocksQuery.IsEmptyIgnoreFilter || string.IsNullOrEmpty(msg.CellsRle))
                return false;

            var paletteNames = (msg.PaletteCsv ?? string.Empty).Split(',');
            var resolvedZones = new ZoneType[paletteNames.Length];
            for (var p = 0; p < paletteNames.Length; p++)
            {
                var zName = paletteNames[p];
                if (string.IsNullOrEmpty(zName))
                {
                    resolvedZones[p] = ZoneType.None;
                    continue;
                }

                var pid = new PrefabID("ZonePrefab", zName);
                if (_prefabSystem.TryGetPrefab(pid, out PrefabBase zp) && zp != null &&
                    _prefabSystem.TryGetEntity(zp, out var zpEntity) &&
                    EntityManager.HasComponent<ZoneData>(zpEntity))
                {
                    resolvedZones[p] = EntityManager.GetComponentData<ZoneData>(zpEntity).m_ZoneType;
                }
                else
                {
                    resolvedZones[p] = ZoneType.None;
                }
            }

            var cellIndices = DecodeRle(msg.CellsRle);
            var targetPos = new float3(msg.BlockX, msg.BlockY, msg.BlockZ);
            Entity best = Entity.Null;
            var bestDistSq = 2.0f * 2.0f;

            using (var entities = _allZoneBlocksQuery.ToEntityArray(Allocator.Temp))
            using (var blocks = _allZoneBlocksQuery.ToComponentDataArray<Game.Zones.Block>(Allocator.Temp))
            {
                for (var i = 0; i < entities.Length; i++)
                {
                    var b = blocks[i];
                    if (b.m_Size.x != msg.SizeX || b.m_Size.y != msg.SizeY)
                        continue;

                    var distSq = math.distancesq(b.m_Position, targetPos);
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        best = entities[i];
                    }
                }
            }

            if (best == Entity.Null || !EntityManager.Exists(best))
                return false;

            var buffer = EntityManager.GetBuffer<Game.Zones.Cell>(best);
            var count = Math.Min(buffer.Length, cellIndices.Count);
            for (var c = 0; c < count; c++)
            {
                var pIdx = cellIndices[c];
                var cell = buffer[c];
                cell.m_Zone = (pIdx >= 0 && pIdx < resolvedZones.Length) ? resolvedZones[pIdx] : ZoneType.None;
                buffer[c] = cell;
            }

            RecordReplayEcho(targetPos);
            if (!EntityManager.HasComponent<Updated>(best))
                EntityManager.AddComponent<Updated>(best);
            return true;
        }

        private static string EncodeRle(int[] values)
        {
            if (values == null || values.Length == 0)
                return string.Empty;

            var sb = new StringBuilder();
            var cur = values[0];
            var run = 1;
            for (var i = 1; i < values.Length; i++)
            {
                if (values[i] == cur)
                {
                    run++;
                }
                else
                {
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(cur).Append('x').Append(run);
                    cur = values[i];
                    run = 1;
                }
            }
            if (sb.Length > 0) sb.Append(',');
            sb.Append(cur).Append('x').Append(run);
            return sb.ToString();
        }

        private static List<int> DecodeRle(string rle)
        {
            var result = new List<int>();
            if (string.IsNullOrWhiteSpace(rle))
                return result;

            var tokens = rle.Split(',');
            for (var i = 0; i < tokens.Length; i++)
            {
                var sep = tokens[i].IndexOf('x');
                if (sep <= 0)
                    continue;

                if (int.TryParse(tokens[i].Substring(0, sep), out var val) &&
                    int.TryParse(tokens[i].Substring(sep + 1), out var run) &&
                    run > 0 && run <= 256)
                {
                    for (var r = 0; r < run && result.Count < 256; r++)
                        result.Add(val);
                }
            }
            return result;
        }
    }

    public sealed partial class RealTimeVisitOverlaySystem : GameSystemBase
    {
        private static readonly object PingSync = new object();
        public static bool FollowHostCamera { get; set; }
        public static bool JumpToHostRequested { get; set; }
        public static bool SendPingRequested { get; set; }
        public static bool JumpToPingRequested { get; set; }
        public static bool HasHostCamera { get; private set; }
        public static float3 HostPivot { get; private set; }
        public static float3 HostCameraPos { get; private set; }
        public static float2 HostAngle { get; private set; }
        public static float HostZoom { get; private set; }

        public static float3 ActivePingPos { get; private set; }
        public static string ActivePingLabel { get; private set; } = string.Empty;
        public static string ActivePingSender { get; private set; } = string.Empty;
        public static DateTime ActivePingUntilUtc { get; private set; } = DateTime.MinValue;
        public static bool HasActivePing => DateTime.UtcNow < ActivePingUntilUtc;

        public static void SetIncomingPing(float3 pos, string sender, string label)
        {
            lock (PingSync)
            {
                ActivePingPos = pos;
                ActivePingSender = sender ?? string.Empty;
                ActivePingLabel = label ?? "Ping";
                ActivePingUntilUtc = DateTime.UtcNow.AddSeconds(15);
            }
        }

        public static void Reset()
        {
            FollowHostCamera = false;
            JumpToHostRequested = false;
            SendPingRequested = false;
            JumpToPingRequested = false;
            HasHostCamera = false;
            HostPivot = float3.zero;
            HostCameraPos = float3.zero;
            HostAngle = float2.zero;
            HostZoom = 0f;
            lock (PingSync)
            {
                ActivePingUntilUtc = DateTime.MinValue;
                ActivePingLabel = string.Empty;
                ActivePingSender = string.Empty;
            }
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
                _simulationSystem = World.GetExistingSystemManaged<SimulationSystem>();

            // Handle local request to send a 3D map ping at the current camera pivot
            if (SendPingRequested)
            {
                SendPingRequested = false;
                if (CameraController.TryGet(out var pingCam) && pingCam != null)
                {
                    var p = new float3(pingCam.pivot.x, pingCam.pivot.y, pingCam.pivot.z);
                    var sender = RealTimeCityVisitSystem.LocalPlayerName;
                    var targetHost = RealTimeCityVisitSystem.IsVisitingRemoteCity
                        ? RealTimeCityVisitSystem.VisitingHostPlayer
                        : sender;
                    var label = $"{sender} pin";
                    SetIncomingPing(p, sender, label);
                    RealTimeCityVisitSystem.EnqueueOutgoingPing(new MultiplayerProtocolCodec.MapPingMessage
                    {
                        SenderPlayer = sender,
                        TargetHost = targetHost,
                        X = p.x,
                        Y = p.y,
                        Z = p.z,
                        Label = label
                    });
                }
            }

            if (JumpToPingRequested)
            {
                JumpToPingRequested = false;
                if (HasActivePing && CameraController.TryGet(out var jpCam) && jpCam != null)
                {
                    jpCam.pivot = new Vector3(ActivePingPos.x, ActivePingPos.y, ActivePingPos.z);
                }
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

            if (RealTimeCityVisitSystem.IsVisitingRemoteCity)
            {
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

                if (HasHostCamera && CameraController.TryGet(out var visitorCam) && visitorCam != null)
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
            }

            var drawHostBeacon = RealTimeCityVisitSystem.IsVisitingRemoteCity && HasHostCamera;
            var drawPingBeacon = HasActivePing;
            if (!drawHostBeacon && !drawPingBeacon)
                return;

            var buffer = _overlayRenderSystem.GetBuffer(out var deps);
            deps.Complete();

            if (drawHostBeacon)
            {
                var outerColor = new UnityEngine.Color(0.22f, 0.86f, 1.0f, 0.92f);
                var innerColor = new UnityEngine.Color(1.0f, 0.85f, 0.25f, 0.95f);
                var beamColor = new UnityEngine.Color(0.22f, 0.86f, 1.0f, 0.78f);

                buffer.DrawCircle(outerColor, HostPivot + new float3(0f, 2f, 0f), 28f);
                buffer.DrawCircle(innerColor, HostPivot + new float3(0f, 2.5f, 0f), 10f);
                buffer.DrawLine(beamColor, new Line3.Segment(HostPivot, HostPivot + new float3(0f, 120f, 0f)), 2.5f, true);
            }

            if (drawPingBeacon)
            {
                var pulse = 0.65f + 0.35f * Mathf.Sin(UnityEngine.Time.unscaledTime * 6f);
                var pingOuter = new UnityEngine.Color(1.0f, 0.28f, 0.72f, 0.92f * pulse);
                var pingInner = new UnityEngine.Color(1.0f, 0.88f, 0.22f, 0.95f);
                var pingBeam = new UnityEngine.Color(1.0f, 0.28f, 0.72f, 0.82f);

                buffer.DrawCircle(pingOuter, ActivePingPos + new float3(0f, 3f, 0f), 38f);
                buffer.DrawCircle(pingInner, ActivePingPos + new float3(0f, 3.5f, 0f), 22f);
                buffer.DrawLine(pingBeam, new Line3.Segment(ActivePingPos, ActivePingPos + new float3(0f, 180f, 0f)), 3.2f, true);
            }

            _overlayRenderSystem.AddBufferWriter(default);
        }
    }
}
