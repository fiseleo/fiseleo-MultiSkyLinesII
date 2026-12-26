using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MultiSkyLineII
{
    public sealed class MultiplayerNetworkService : IDisposable
    {
        private const string FallbackPlayerName = "Unknown Player";
        private readonly Func<MultiplayerResourceState> _localStateProvider;

        private CancellationTokenSource _cts;
        private TcpListener _listener;
        private TcpClient _client;
        private readonly object _sync = new object();
        private sealed class HostClientSession
        {
            public TcpClient Client;
            public readonly ConcurrentQueue<string> Outbound = new ConcurrentQueue<string>();
            public long MinSettlementId;
            public string RemotePlayerName;
            public bool IsAuthenticated;
        }

        public sealed class ChatEntry
        {
            public string Timestamp;
            public string Sender;
            public string Message;
            public bool IsSystem;
        }

        public sealed class SnapshotView
        {
            public int Seq;
            public string Player;
            public string Time;
            public string Base64Jpeg;
        }

        private sealed class IncomingVisitTransfer
        {
            public string TransferId;
            public string FromPlayer;
            public string SaveName;
            public long TotalBytes;
            public int TotalChunks;
            public string[] Chunks;
            public int ReceivedChunks;
        }

        private readonly Dictionary<string, MultiplayerResourceState> _remoteStates = new Dictionary<string, MultiplayerResourceState>(StringComparer.OrdinalIgnoreCase);
        private readonly List<HostClientSession> _hostSessions = new List<HostClientSession>();
        private readonly List<MultiplayerContract> _contracts = new List<MultiplayerContract>();
        private readonly List<MultiplayerContractProposal> _pendingProposals = new List<MultiplayerContractProposal>();
        private readonly Dictionary<string, int> _contractEffectiveUnits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _contractFailureCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentQueue<string> _outboundMessages = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> _remoteNotices = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<(string Requester, string Target)> _pendingLocalSnapCaptures = new ConcurrentQueue<(string, string)>();
        private readonly ConcurrentQueue<(string Requester, string Target)> _pendingLocalVisitExports = new ConcurrentQueue<(string, string)>();
        private readonly List<ChatEntry> _chatMessages = new List<ChatEntry>();
        private readonly Dictionary<string, IncomingVisitTransfer> _incomingVisits = new Dictionary<string, IncomingVisitTransfer>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _visitRelayTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _activeVisitors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _hostRelayVisitorsByTarget = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _clientConnected;
        private bool _visitExportInProgress;
        private string _roomPassword = string.Empty;
        private bool _allowCityVisits = true;
        private bool _roadBridgeEnabled = true;
        private bool _autoUpnpEnabled = true;
        private bool _coopBuildEnabled;
        private bool _requireMatchingMods;
        private bool _isVisitingRemoteCity;
        private string _visitingHostPlayer = string.Empty;
        private bool _hasReturnBackup;
        private MultiplayerResourceState? _preVisitOwnState;
        private string _liveStreamTargetPlayer = string.Empty;
        private DateTime _nextLiveStreamRequestUtc = DateTime.MinValue;
        private DateTime _nextTradeIncomeCreditUtc = DateTime.MinValue;
        private readonly UpnpPortMapper _upnpMapper = new UpnpPortMapper();
        private readonly ModSyncService _modSyncService = new ModSyncService();
        private List<MultiplayerProtocolCodec.SyncedModEntry> _hostModList = new List<MultiplayerProtocolCodec.SyncedModEntry>();
        private readonly Dictionary<string, List<MultiplayerProtocolCodec.SyncedModEntry>> _remoteModLists = new Dictionary<string, List<MultiplayerProtocolCodec.SyncedModEntry>>(StringComparer.OrdinalIgnoreCase);
        private bool _modListSentThisSession;
        private SnapshotView _latestSnapshot = new SnapshotView();
        private int _snapshotSeq;
        private string _visitStatusText = string.Empty;
        private int _visitProgressPercent;
        private string _readyVisitSaveName = string.Empty;
        private string _readyVisitPlayerName = string.Empty;
        private readonly List<string> _debugLog = new List<string>();
        private readonly List<SettlementEvent> _settlementHistory = new List<SettlementEvent>();
        private MultiplayerResourceState? _authoritativeLocalState;
        private MultiplayerResourceState _latestMainThreadLocalState;
        private bool _hasMainThreadLocalState;
        private int _pendingLocalMoneyDelta;
        private long _nextSettlementEventId = 1;
        private long _lastAppliedSettlementEventId;
        private DateTime _nextSettlementUtc = DateTime.UtcNow;
        private const int ProposalTimeoutSeconds = 120;
        private string _configuredBindAddress = "0.0.0.0";
        private string _configuredServerAddress = "127.0.0.1";
        private int _configuredPort = 25565;
        private const int MaxDebugLogEntries = 300;
        private const int MaxSettlementHistoryEntries = 300;
        private const int MaxSettlementSyncEntries = 40;
        private const int ContractCancelFailureThreshold = 3;

        private struct SettlementEvent
        {
            public long Id;
            public string SellerPlayer;
            public string BuyerPlayer;
            public int Payment;
        }

        private static string NormalizePlayerName(string playerName)
        {
            return string.IsNullOrWhiteSpace(playerName) ? FallbackPlayerName : playerName.Trim();
        }

        public bool IsRunning => _cts != null;
        public bool IsNetworkEnabled => _cts != null;
        public bool IsHost { get; private set; }
        public bool IsClientConnected => !IsHost && _clientConnected;
        public int ConnectedPeerCount
        {
            get
            {
                lock (_sync)
                {
                    return IsHost ? _hostSessions.Count : (_clientConnected ? 1 : 0);
                }
            }
        }
        public bool IsPasswordProtected => !string.IsNullOrEmpty(_roomPassword);
        public string LocalLanEndpoint => $"{ResolveBestLanIPv4()}:{_configuredPort}";
        public string DestinationEndpoint => IsHost
            ? $"{_configuredBindAddress}:{_configuredPort}"
            : $"{_configuredServerAddress}:{_configuredPort}";

        public string VisitStatusText { get { lock (_sync) return _visitStatusText; } }
        public int VisitProgressPercent { get { lock (_sync) return _visitProgressPercent; } }
        public string ReadyVisitSaveName { get { lock (_sync) return _readyVisitSaveName; } }
        public string ReadyVisitPlayerName { get { lock (_sync) return _readyVisitPlayerName; } }
        public bool IsRoadBridgeEnabled { get { lock (_sync) return _roadBridgeEnabled; } }
        public bool IsLiveStreaming { get { lock (_sync) return !string.IsNullOrEmpty(_liveStreamTargetPlayer); } }
        public string LiveStreamTargetPlayer { get { lock (_sync) return _liveStreamTargetPlayer; } }
        public bool IsVisitingRemoteCity { get { lock (_sync) return _isVisitingRemoteCity; } }
        public string VisitingHostPlayer { get { lock (_sync) return _visitingHostPlayer; } }
        public bool HasReturnBackup { get { lock (_sync) return _hasReturnBackup; } }
        public string UpnpStatus => _upnpMapper.Status;
        public string PublicWanEndpoint => _upnpMapper.PublicEndpoint;
        public bool IsCoopBuildEnabled { get { lock (_sync) return _coopBuildEnabled; } }
        public bool RequireMatchingMods { get { lock (_sync) return _requireMatchingMods; } }
        public string ModSyncStatus => _modSyncService.SyncStatus;

        public bool HasActiveVisitors
        {
            get
            {
                lock (_sync)
                {
                    return _activeVisitors.Count > 0;
                }
            }
        }

        public void ToggleCoopBuild()
        {
            if (!IsHost)
            {
                _remoteNotices.Enqueue("Only the city host can toggle Co-op Build.");
                return;
            }
            bool next;
            string hostName;
            lock (_sync)
            {
                _coopBuildEnabled = !_coopBuildEnabled;
                next = _coopBuildEnabled;
                hostName = NormalizePlayerName(GetLocalState().Name);
                BroadcastToAuthenticated(MultiplayerProtocolCodec.SerializeCoopState(hostName, next));
            }
            RealTimeCityVisitSystem.CoopBuildEnabled = next;
            _remoteNotices.Enqueue(next ? "Co-op Build enabled for visitors!" : "Co-op Build disabled (view-only).");
            AddDebugLog($"Co-op build toggled -> {next}");
        }

        public void RequestSendMapPing()
        {
            RealTimeVisitOverlaySystem.SendPingRequested = true;
            _remoteNotices.Enqueue("3D map ping sent!");
        }

        public void RequestJumpToMapPing()
        {
            RealTimeVisitOverlaySystem.JumpToPingRequested = true;
        }

        public void RefreshLocalModsAsync()
        {
            _ = RefreshLocalModsInternalAsync();
        }

        private async Task RefreshLocalModsInternalAsync()
        {
            var mods = await _modSyncService.CaptureLocalModsAsync().ConfigureAwait(false);
            var localName = NormalizePlayerName(GetLocalState().Name);
            var line = MultiplayerProtocolCodec.SerializeModList(localName, mods);
            lock (_sync)
            {
                if (IsHost)
                {
                    _hostModList = mods.ToList();
                    BroadcastToAuthenticated(line);
                }
                else
                {
                    _outboundMessages.Enqueue(line);
                }
                _modListSentThisSession = true;
            }
            AddDebugLog($"Mod list refreshed ({mods.Count} mods).");
        }

        public void SyncMissingHostModsAsync()
        {
            var report = GetModSyncReport();
            if (report.MissingOnLocal.Count == 0)
            {
                _remoteNotices.Enqueue("All host mods are already synced.");
                return;
            }
            _ = SyncMissingHostModsInternalAsync(report.MissingOnLocal);
        }

        private async Task SyncMissingHostModsInternalAsync(IReadOnlyList<MultiplayerProtocolCodec.SyncedModEntry> missing)
        {
            var res = await _modSyncService.SubscribeAndEnableMissingModsAsync(missing).ConfigureAwait(false);
            _remoteNotices.Enqueue(res.Message);
            AddDebugLog($"Mod sync result: {res.Message}");
        }

        public void OpenModDetail(string modId)
        {
            _modSyncService.OpenModDetailInGame(modId);
        }

        internal List<MultiplayerProtocolCodec.SyncedModEntry> GetHostModListSnapshot()
        {
            lock (_sync)
            {
                return IsHost
                    ? _modSyncService.GetCachedLocalMods().ToList()
                    : _hostModList.ToList();
            }
        }

        internal List<MultiplayerProtocolCodec.SyncedModEntry> GetLocalModListSnapshot()
        {
            return _modSyncService.GetCachedLocalMods().ToList();
        }

        internal ModSyncReport GetModSyncReport()
        {
            var local = _modSyncService.GetCachedLocalMods();
            var host = GetHostModListSnapshot();
            if (IsHost)
            {
                // On host, compare against first remote client with a mod list if present, otherwise self (100% synced)
                lock (_sync)
                {
                    var firstRemote = _remoteModLists.Values.FirstOrDefault();
                    if (firstRemote != null)
                        return ModSyncComparer.Compare(local, firstRemote);
                }
                return ModSyncComparer.Compare(local, local);
            }
            return ModSyncComparer.Compare(host, local);
        }

        public string GetModListExportText()
        {
            var mods = GetHostModListSnapshot();
            var sb = new StringBuilder();
            for (var i = 0; i < mods.Count; i++)
            {
                var m = mods[i];
                sb.AppendLine($"[{(m.IsLocal ? "LOCAL" : m.Id)}] {m.Name} (v{m.Version})");
            }
            return sb.ToString().TrimEnd();
        }

        public void ToggleRoadBridge()
        {
            bool next;
            lock (_sync)
            {
                _roadBridgeEnabled = !_roadBridgeEnabled;
                next = _roadBridgeEnabled;
            }
            CrossCityRoadBridgeSystem.BridgeEnabled = next;
            _remoteNotices.Enqueue(next ? "Cross-city road bridge enabled." : "Cross-city road bridge paused.");
            AddDebugLog($"Road bridge toggled -> {next}");
        }

        public void SendTestRoadConvoy()
        {
            if (!CrossCityRoadBridgeSystem.BridgeEnabled)
            {
                _remoteNotices.Enqueue("Enable the cross-city road bridge first.");
                return;
            }
            if (!CrossCityRoadBridgeSystem.HasRoadBorder)
            {
                _remoteNotices.Enqueue("No highway outside connection detected in this city.");
                return;
            }
            if (!CrossCityRoadBridgeSystem.HasActiveRoadPartners)
            {
                _remoteNotices.Enqueue("No connected partner city has a highway outside connection.");
                return;
            }
            CrossCityRoadBridgeSystem.RequestTestConvoy();
            _remoteNotices.Enqueue("Dispatched test convoy across border highways!");
            AddDebugLog("Test road convoy requested.");
        }

        public void ToggleLiveStream(string targetPlayer)
        {
            if (string.IsNullOrWhiteSpace(targetPlayer))
            {
                lock (_sync)
                {
                    _liveStreamTargetPlayer = string.Empty;
                }
                return;
            }

            var normalized = NormalizePlayerName(targetPlayer);
            bool started;
            lock (_sync)
            {
                if (string.Equals(_liveStreamTargetPlayer, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    _liveStreamTargetPlayer = string.Empty;
                    started = false;
                }
                else
                {
                    _liveStreamTargetPlayer = normalized;
                    _nextLiveStreamRequestUtc = DateTime.MinValue;
                    started = true;
                }
            }
            AddDebugLog(started ? $"Live stream started for {normalized}." : "Live stream stopped.");
            _remoteNotices.Enqueue(started ? $"Live stream enabled for {normalized}." : "Live stream stopped.");
        }

        public void BeginLiveVisitMode(string hostPlayer, bool hasBackup)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            var target = NormalizePlayerName(hostPlayer);
            lock (_sync)
            {
                if (!_isVisitingRemoteCity && _hasMainThreadLocalState)
                {
                    _preVisitOwnState = _latestMainThreadLocalState;
                }
                _isVisitingRemoteCity = true;
                _visitingHostPlayer = target;
                _hasReturnBackup = hasBackup;
                _liveStreamTargetPlayer = string.Empty;
                _visitStatusText = string.Empty;
                _visitProgressPercent = 0;
            }
            RealTimeCityVisitSystem.ResetSession();
            RealTimeCityVisitSystem.IsVisitingRemoteCity = true;
            RealTimeCityVisitSystem.VisitingHostPlayer = target;
            RealTimeCityVisitSystem.LocalPlayerName = localName;

            var joinMsg = MultiplayerProtocolCodec.SerializeVisitJoin(localName, target);
            RouteOrHandle(target, joinMsg, () => HandleVisitJoinMessage(localName, target));
            AddDebugLog($"Entered real-time 3D visit mode for {target} (backup={hasBackup}).");
        }

        public void EndLiveVisitMode()
        {
            string localName;
            string hostTarget;
            lock (_sync)
            {
                localName = _preVisitOwnState.HasValue
                    ? NormalizePlayerName(_preVisitOwnState.Value.Name)
                    : NormalizePlayerName(GetLocalState().Name);
                hostTarget = _visitingHostPlayer;
                _isVisitingRemoteCity = false;
                _visitingHostPlayer = string.Empty;
                _hasReturnBackup = false;
                _preVisitOwnState = null;
            }
            RealTimeCityVisitSystem.ResetSession();
            if (!string.IsNullOrWhiteSpace(hostTarget))
            {
                var leaveMsg = MultiplayerProtocolCodec.SerializeVisitLeave(localName, hostTarget);
                RouteOrHandle(hostTarget, leaveMsg, () => HandleVisitLeaveMessage(localName, hostTarget));
                AddDebugLog($"Left real-time 3D visit mode for {hostTarget}.");
            }
        }

        public void ToggleFollowHostCamera()
        {
            RealTimeVisitOverlaySystem.FollowHostCamera = !RealTimeVisitOverlaySystem.FollowHostCamera;
        }

        public void RequestJumpToHostCamera()
        {
            RealTimeVisitOverlaySystem.JumpToHostRequested = true;
        }

        public SnapshotView GetLatestSnapshot()
        {
            lock (_sync)
            {
                return new SnapshotView
                {
                    Seq = _latestSnapshot.Seq,
                    Player = _latestSnapshot.Player,
                    Time = _latestSnapshot.Time,
                    Base64Jpeg = _latestSnapshot.Base64Jpeg
                };
            }
        }

        public void ClearSnapshot()
        {
            lock (_sync)
            {
                _latestSnapshot = new SnapshotView();
                _liveStreamTargetPlayer = string.Empty;
            }
        }

        public IReadOnlyList<ChatEntry> GetChatMessages()
        {
            lock (_sync)
            {
                return _chatMessages.ToList();
            }
        }

        public void SendChatMessage(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            var trimmed = text.Trim();
            if (trimmed.Length > 240)
            {
                trimmed = trimmed.Substring(0, 240);
            }

            var sender = NormalizePlayerName(GetLocalState().Name);
            if (IsHost)
            {
                AppendAndBroadcastChat(sender, trimmed, isSystem: false);
            }
            else
            {
                _outboundMessages.Enqueue(MultiplayerProtocolCodec.SerializeChat(sender, trimmed, isSystem: false));
                AddDebugLog($"TX CHAT: {trimmed}");
            }
        }

        private void AppendAndBroadcastChat(string sender, string message, bool isSystem)
        {
            var entry = new ChatEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm"),
                Sender = NormalizePlayerName(sender),
                Message = message ?? string.Empty,
                IsSystem = isSystem
            };
            var serialized = MultiplayerProtocolCodec.SerializeChat(entry.Sender, entry.Message, entry.IsSystem);
            lock (_sync)
            {
                AppendChatInternal(entry);
                if (IsHost)
                {
                    BroadcastToAuthenticated(serialized);
                }
            }
        }

        private void AppendChatInternal(ChatEntry entry)
        {
            _chatMessages.Add(entry);
            if (_chatMessages.Count > 60)
            {
                _chatMessages.RemoveAt(0);
            }
        }

        private void BroadcastToAuthenticated(string line)
        {
            for (var i = 0; i < _hostSessions.Count; i++)
            {
                if (_hostSessions[i].IsAuthenticated)
                {
                    _hostSessions[i].Outbound.Enqueue(line);
                }
            }
        }

        private void RouteOrHandle(string targetPlayer, string message, Action handleLocal)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(targetPlayer, localName, StringComparison.OrdinalIgnoreCase))
            {
                handleLocal?.Invoke();
                return;
            }

            if (IsHost)
            {
                HostClientSession targetSession = null;
                lock (_sync)
                {
                    targetSession = _hostSessions.FirstOrDefault(s =>
                        s.IsAuthenticated &&
                        string.Equals(s.RemotePlayerName, targetPlayer, StringComparison.OrdinalIgnoreCase));
                }
                if (targetSession != null)
                {
                    targetSession.Outbound.Enqueue(message);
                }
                else
                {
                    _remoteNotices.Enqueue($"Player '{targetPlayer}' is not connected.");
                }
            }
            else
            {
                _outboundMessages.Enqueue(message);
            }
        }

        public void RequestCitySnapshot(string targetPlayer)
        {
            if (string.IsNullOrWhiteSpace(targetPlayer))
                return;

            var requester = NormalizePlayerName(GetLocalState().Name);
            var target = NormalizePlayerName(targetPlayer);
            var msg = MultiplayerProtocolCodec.SerializeSnapRequest(requester, target);
            RouteOrHandle(target, msg, () => _pendingLocalSnapCaptures.Enqueue((requester, target)));
            AddDebugLog($"Requested city snapshot from {target}");
        }

        public void RequestCityVisit(string targetPlayer)
        {
            if (string.IsNullOrWhiteSpace(targetPlayer))
                return;

            var requester = NormalizePlayerName(GetLocalState().Name);
            var target = NormalizePlayerName(targetPlayer);
            lock (_sync)
            {
                _visitStatusText = $"Requesting 3D city from {target}...";
                _visitProgressPercent = 5;
            }
            var msg = MultiplayerProtocolCodec.SerializeVisitRequest(requester, target);
            RouteOrHandle(target, msg, () => _pendingLocalVisitExports.Enqueue((requester, target)));
            AddDebugLog($"Requested 3D city visit from {target}");
        }

        private static string ResolveBestLanIPv4()
        {
            try
            {
                string fallback = null;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    var props = ni.GetIPProperties();
                    foreach (var addr in props.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                            continue;
                        if (IPAddress.IsLoopback(addr.Address))
                            continue;

                        var ipStr = addr.Address.ToString();
                        if (ipStr.StartsWith("169.254.", StringComparison.Ordinal))
                            continue;

                        if (ipStr.StartsWith("192.168.", StringComparison.Ordinal) ||
                            ipStr.StartsWith("10.", StringComparison.Ordinal) ||
                            ipStr.StartsWith("100.", StringComparison.Ordinal) ||
                            ipStr.StartsWith("172.", StringComparison.Ordinal))
                        {
                            return ipStr;
                        }

                        if (fallback == null)
                        {
                            fallback = ipStr;
                        }
                    }
                }
                return fallback ?? "127.0.0.1";
            }
            catch
            {
                return "127.0.0.1";
            }
        }

        public bool TryDequeueRemoteNotice(out string notice)
        {
            return _remoteNotices.TryDequeue(out notice);
        }

        public IReadOnlyList<string> GetDebugLogLines()
        {
            lock (_sync)
            {
                return _debugLog.ToList();
            }
        }

        public void ClearDebugLog()
        {
            lock (_sync)
            {
                _debugLog.Clear();
            }
        }

        private void AddDebugLog(string message)
        {
            lock (_sync)
            {
                _debugLog.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
                if (_debugLog.Count > MaxDebugLogEntries)
                {
                    _debugLog.RemoveAt(0);
                }
            }
        }

        public MultiplayerNetworkService(Func<MultiplayerResourceState> localStateProvider)
        {
            _localStateProvider = localStateProvider ?? throw new ArgumentNullException(nameof(localStateProvider));
        }

        public void Restart(MultiplayerSettings settings)
        {
            Stop();
            Start(settings);
        }

        public void Start(MultiplayerSettings settings)
        {
            if (!settings.NetworkEnabled)
            {
                ModDiagnostics.Info("Multiplayer disabled in settings.");
                AddDebugLog("Network disabled by settings.");
                return;
            }

            if (settings.Port < 1 || settings.Port > 65535)
            {
                ModDiagnostics.Error($"Invalid port {settings.Port}. Expected 1..65535.");
                AddDebugLog($"Invalid port: {settings.Port}");
                return;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            IsHost = settings.HostMode;
            _configuredBindAddress = string.IsNullOrWhiteSpace(settings.BindAddress) ? "0.0.0.0" : settings.BindAddress.Trim();
            _configuredServerAddress = string.IsNullOrWhiteSpace(settings.ServerAddress) ? "127.0.0.1" : settings.ServerAddress.Trim();
            _configuredPort = settings.Port;
            _roomPassword = settings.RoomPassword ?? string.Empty;
            _allowCityVisits = settings.AllowCityVisits;
            _roadBridgeEnabled = settings.RoadBridgeEnabled;
            _autoUpnpEnabled = settings.AutoUpnpPortForward;
            _coopBuildEnabled = settings.CoopBuildEnabled;
            _requireMatchingMods = settings.RequireMatchingMods;
            CrossCityRoadBridgeSystem.BridgeEnabled = _roadBridgeEnabled;
            RealTimeCityVisitSystem.CoopBuildEnabled = _coopBuildEnabled;
            _modListSentThisSession = false;
            RefreshLocalModsAsync();

            if (!settings.HostMode &&
                (string.Equals(settings.ServerAddress, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(settings.ServerAddress, "localhost", StringComparison.OrdinalIgnoreCase)))
            {
                ModDiagnostics.Warn("Client mode is targeting localhost. Use the host machine IP for remote multiplayer.");
                AddDebugLog("Warning: client targets localhost.");
            }

            if (settings.HostMode &&
                string.Equals(settings.BindAddress, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
            {
                ModDiagnostics.Warn("Host bind address is 127.0.0.1 (local only). Use 0.0.0.0 for LAN/WAN clients.");
                AddDebugLog("Warning: host bind is localhost only.");
            }

            if (settings.HostMode)
            {
                RunDetached("host-loop", () => RunHostLoop(_configuredBindAddress, _configuredPort, token), token);
                ModDiagnostics.Info($"Multiplayer host started on {_configuredBindAddress}:{_configuredPort}");
                AddDebugLog($"Host started on {_configuredBindAddress}:{_configuredPort}");
                if (_autoUpnpEnabled && !string.Equals(_configuredBindAddress, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
                {
                    var lanIp = ResolveBestLanIPv4();
                    RunDetached("upnp-map", () => _upnpMapper.TryMapPortAsync(_configuredPort, lanIp, token), token);
                    AddDebugLog($"UPnP port mapping requested for TCP {_configuredPort} -> {lanIp}");
                }
            }
            else
            {
                RunDetached("client-loop", () => RunClientLoop(_configuredServerAddress, _configuredPort, token), token);
                ModDiagnostics.Info($"Multiplayer client started for {_configuredServerAddress}:{_configuredPort}");
                AddDebugLog($"Client started for {_configuredServerAddress}:{_configuredPort}");
            }
        }

        private void RunDetached(string name, Func<Task> taskFactory, CancellationToken token)
        {
            _ = Task.Run(taskFactory, CancellationToken.None).ContinueWith(t =>
            {
                if (t.IsCanceled || token.IsCancellationRequested)
                    return;

                var ex = t.Exception?.GetBaseException();
                if (ex == null)
                    return;

                ModDiagnostics.Warn($"{name} faulted: {ex.Message}");
                AddDebugLog($"{name} faulted: {ex.Message}");
            }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        public void Stop()
        {
            lock (_sync)
            {
                try
                {
                    _cts?.Cancel();
                }
                catch (Exception e)
                {
                    ModDiagnostics.Warn($"Cancel failed: {e.Message}");
                }

                try
                {
                    _client?.Close();
                    _client?.Dispose();
                    foreach (var session in _hostSessions)
                    {
                        try
                        {
                            session.Client?.Close();
                            session.Client?.Dispose();
                        }
                        catch
                        {
                        }
                    }
                }
                catch (Exception e)
                {
                    ModDiagnostics.Warn($"Client shutdown failed: {e.Message}");
                }

                try
                {
                    _listener?.Stop();
                }
                catch (Exception e)
                {
                    ModDiagnostics.Warn($"Listener shutdown failed: {e.Message}");
                }

                _client = null;
                _listener = null;
                _cts?.Dispose();
                _cts = null;
                _remoteStates.Clear();
                _hostSessions.Clear();
                _contracts.Clear();
                _pendingProposals.Clear();
                _contractEffectiveUnits.Clear();
                _contractFailureCounts.Clear();
                _settlementHistory.Clear();
                _chatMessages.Clear();
                _incomingVisits.Clear();
                _visitRelayTargets.Clear();
                _activeVisitors.Clear();
                _hostRelayVisitorsByTarget.Clear();
                _latestSnapshot = new SnapshotView();
                _liveStreamTargetPlayer = string.Empty;
                _isVisitingRemoteCity = false;
                _visitingHostPlayer = string.Empty;
                _hasReturnBackup = false;
                _preVisitOwnState = null;
                _visitStatusText = string.Empty;
                _visitProgressPercent = 0;
                _readyVisitSaveName = string.Empty;
                _readyVisitPlayerName = string.Empty;
                _authoritativeLocalState = null;
                _hasMainThreadLocalState = false;
                _pendingLocalMoneyDelta = 0;
                _nextSettlementEventId = 1;
                _lastAppliedSettlementEventId = 0;
                _clientConnected = false;
                while (_outboundMessages.TryDequeue(out _)) { }
                while (_remoteNotices.TryDequeue(out _)) { }
                while (_pendingLocalSnapCaptures.TryDequeue(out _)) { }
                while (_pendingLocalVisitExports.TryDequeue(out _)) { }
                MultiplayerUtilityTransferSystem.ResetTargets();
                CrossCityRoadBridgeSystem.ResetSessionStats();
                RealTimeCityVisitSystem.ResetSession();
                _upnpMapper.TryUnmapPortAsync();
                _hostModList.Clear();
                _remoteModLists.Clear();
                _modListSentThisSession = false;
                IsHost = false;
                AddDebugLog("Network stopped.");
            }
        }

        private async Task RunHostLoop(string bindAddress, int port, CancellationToken token)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(bindAddress, out ip))
            {
                ModDiagnostics.Error($"Invalid host bind address: {bindAddress}");
                AddDebugLog($"Host loop aborted: invalid bind {bindAddress}");
                return;
            }

            _listener = new TcpListener(ip, port);
            _listener.Start();

            try
            {
                while (!token.IsCancellationRequested)
                {
                    var accepted = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    ModDiagnostics.Info("Client connected to host.");
                    AddDebugLog($"Peer connected: {accepted.Client.RemoteEndPoint}");
                    HostClientSession session;
                    lock (_sync)
                    {
                        session = new HostClientSession
                        {
                            Client = accepted,
                            MinSettlementId = _nextSettlementEventId - 1,
                            IsAuthenticated = string.IsNullOrEmpty(_roomPassword)
                        };
                        _hostSessions.Add(session);
                    }
                    _ = Task.Run(() => HandleConnectedClient(accepted, session, token), token);
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                {
                    ModDiagnostics.Error($"Host loop crashed: {e}");
                    AddDebugLog($"Host loop error: {e.Message}");
                }
            }
        }

        private async Task RunClientLoop(string serverAddress, int port, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client = null;
                try
                {
                    client = new TcpClient();
                    AddDebugLog($"Client connecting to {serverAddress}:{port}...");
                    await client.ConnectAsync(serverAddress, port).ConfigureAwait(false);
                    ModDiagnostics.Info("Connected to host.");
                    AddDebugLog($"Client connected to {serverAddress}:{port}");
                    ReplaceClient(client);
                    _clientConnected = true;
                    await HandleConnectedClient(client, null, token).ConfigureAwait(false);
                }
                catch (SocketException e)
                {
                    if (!token.IsCancellationRequested)
                    {
                        ModDiagnostics.Warn($"Connection failed ({serverAddress}:{port}) [{e.SocketErrorCode}]: {e.Message}");
                        AddDebugLog($"Connect failed {serverAddress}:{port} [{e.SocketErrorCode}] - {e.Message}");
                    }
                }
                catch (Exception e)
                {
                    if (!token.IsCancellationRequested)
                    {
                        ModDiagnostics.Warn($"Connection failed ({serverAddress}:{port}): {e.Message}");
                        AddDebugLog($"Connect failed {serverAddress}:{port} - {e.Message}");
                    }
                }
                finally
                {
                    _clientConnected = false;
                    try
                    {
                        client?.Close();
                        client?.Dispose();
                    }
                    catch
                    {
                    }
                }

                if (!token.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(5000, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        private async Task HandleConnectedClient(TcpClient client, HostClientSession hostSession, CancellationToken token)
        {
            string remoteName = null;
            var pendingPings = new Dictionary<long, DateTime>();
            long pingSequence = 0;
            var currentRttMs = -1;
            var outboundQueue = hostSession != null ? hostSession.Outbound : _outboundMessages;
            try
            {
                AddDebugLog($"Session start with {client.Client.RemoteEndPoint}");
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true))
                using (var writer = new StreamWriter(stream, Encoding.UTF8, 1024, true) { AutoFlush = true })
                {
                    if (!IsHost && !string.IsNullOrEmpty(_roomPassword))
                    {
                        await writer.WriteLineAsync(MultiplayerProtocolCodec.SerializeAuth(_roomPassword)).ConfigureAwait(false);
                        AddDebugLog("TX AUTH");
                    }
                    await writer.WriteLineAsync(SerializeState(GetLocalState())).ConfigureAwait(false);
                    AddDebugLog("TX STATE (initial)");
                    Task<string> pendingReadTask = null;
                    var nextSyncUtc = DateTime.UtcNow;

                    while (!token.IsCancellationRequested && client.Connected)
                    {
                        while (outboundQueue.TryDequeue(out var pending))
                        {
                            await writer.WriteLineAsync(pending).ConfigureAwait(false);
                        }

                        pendingReadTask ??= reader.ReadLineAsync();
                        var completed = await Task.WhenAny(pendingReadTask, Task.Delay(200, token)).ConfigureAwait(false);

                        if (completed == pendingReadTask)
                        {
                            var line = await pendingReadTask.ConfigureAwait(false);
                            pendingReadTask = null;
                            if (line == null)
                            {
                                ModDiagnostics.Info("Peer disconnected.");
                                AddDebugLog("Peer disconnected (EOF).");
                                break;
                            }

                            if (IsHost && hostSession != null && !hostSession.IsAuthenticated)
                            {
                                if (MultiplayerProtocolCodec.TryParseAuth(line, out var suppliedPwd))
                                {
                                    if (string.Equals(suppliedPwd, _roomPassword, StringComparison.Ordinal))
                                    {
                                        hostSession.IsAuthenticated = true;
                                        hostSession.Outbound.Enqueue(SerializeNotice("Authenticated."));
                                        AddDebugLog($"Peer authenticated: {client.Client.RemoteEndPoint}");
                                    }
                                    else
                                    {
                                        await writer.WriteLineAsync(SerializeNotice("Invalid room password.")).ConfigureAwait(false);
                                        AddDebugLog($"Peer rejected (bad password): {client.Client.RemoteEndPoint}");
                                        break;
                                    }
                                }
                                else if (TryParsePingRequest(line, out var authPingId))
                                {
                                    await writer.WriteLineAsync(SerializePingResponse(authPingId)).ConfigureAwait(false);
                                }
                                else
                                {
                                    await writer.WriteLineAsync(SerializeNotice("Room password required.")).ConfigureAwait(false);
                                    AddDebugLog($"Peer rejected (missing AUTH): {client.Client.RemoteEndPoint}");
                                    break;
                                }
                                continue;
                            }

                            if (TryParsePingRequest(line, out var pingReqId))
                            {
                                await writer.WriteLineAsync(SerializePingResponse(pingReqId)).ConfigureAwait(false);
                            }
                            else if (TryParsePingResponse(line, out var pingRespId))
                            {
                                if (pendingPings.TryGetValue(pingRespId, out var sentAt))
                                {
                                    pendingPings.Remove(pingRespId);
                                    currentRttMs = Math.Max(0, (int)(DateTime.UtcNow - sentAt).TotalMilliseconds);
                                }
                            }
                            else if (TryParseState(line, out var remote))
                            {
                                remote.Name = NormalizePlayerName(remote.Name);
                                remoteName = remote.Name;
                                remote.PingMs = currentRttMs;
                                AddDebugLog($"RX STATE from {remote.Name} pop={remote.Population} money={remote.Money}");
                                lock (_sync)
                                {
                                    if (hostSession != null)
                                    {
                                        hostSession.RemotePlayerName = remote.Name;
                                    }
                                    _remoteStates[remote.Name] = remote;
                                }
                            }
                            else if (TryParseSnapshot(line, out var snapshotStates))
                            {
                                AddDebugLog($"RX LIST snapshot entries={snapshotStates.Count}");
                                lock (_sync)
                                {
                                    _remoteStates.Clear();
                                    var localPlayerName = NormalizePlayerName(GetLocalState().Name);
                                    MultiplayerResourceState? authoritative = null;
                                    foreach (var state in snapshotStates)
                                    {
                                        var normalizedState = state;
                                        normalizedState.Name = NormalizePlayerName(normalizedState.Name);
                                        if (!IsHost && string.Equals(normalizedState.Name, localPlayerName, StringComparison.OrdinalIgnoreCase))
                                        {
                                            authoritative = normalizedState;
                                            continue;
                                        }

                                        _remoteStates[normalizedState.Name] = normalizedState;
                                    }

                                    if (!IsHost)
                                    {
                                        _authoritativeLocalState = authoritative;
                                    }
                                }
                            }
                            else if (TryParseContracts(line, out var contracts))
                            {
                                AddDebugLog($"RX CONTRACTS count={contracts.Count}");
                                lock (_sync)
                                {
                                    _contracts.Clear();
                                    _contracts.AddRange(contracts);
                                }
                            }
                            else if (TryParseProposals(line, out var proposals))
                            {
                                AddDebugLog($"RX PROPOSALS count={proposals.Count}");
                                lock (_sync)
                                {
                                    _pendingProposals.Clear();
                                    _pendingProposals.AddRange(proposals);
                                }
                            }
                            else if (TryParseSettlements(line, out var settlements))
                            {
                                if (!IsHost && settlements.Count > 0)
                                {
                                    if (TryGetKnownLocalPlayerName(out var localPlayerName))
                                    {
                                        var totalDelta = 0;
                                        for (var i = 0; i < settlements.Count; i++)
                                        {
                                            var settlement = settlements[i];
                                            if (settlement.Id <= _lastAppliedSettlementEventId)
                                                continue;

                                            _lastAppliedSettlementEventId = settlement.Id;
                                            if (string.Equals(settlement.SellerPlayer, localPlayerName, StringComparison.OrdinalIgnoreCase))
                                            {
                                                totalDelta += settlement.Payment;
                                            }
                                            else if (string.Equals(settlement.BuyerPlayer, localPlayerName, StringComparison.OrdinalIgnoreCase))
                                            {
                                                totalDelta -= settlement.Payment;
                                            }
                                        }

                                        if (totalDelta != 0)
                                        {
                                            QueuePendingLocalMoneyDelta(totalDelta);
                                            AddDebugLog($"Queued real money delta from host settlements: {totalDelta}.");
                                        }
                                    }
                                }
                            }
                            else if (!IsHost && TryParseNotice(line, out var notice))
                            {
                                AddDebugLog($"RX NOTICE: {notice}");
                                if (!string.IsNullOrWhiteSpace(notice))
                                {
                                    _remoteNotices.Enqueue(notice);
                                }
                            }
                            else if (MultiplayerProtocolCodec.TryParseChat(line, out var chatMsg))
                            {
                                if (IsHost)
                                {
                                    AppendAndBroadcastChat(chatMsg.Sender, chatMsg.Message, chatMsg.IsSystem);
                                }
                                else
                                {
                                    lock (_sync)
                                    {
                                        AppendChatInternal(new ChatEntry
                                        {
                                            Timestamp = DateTime.Now.ToString("HH:mm"),
                                            Sender = chatMsg.Sender,
                                            Message = chatMsg.Message,
                                            IsSystem = chatMsg.IsSystem
                                        });
                                    }
                                }
                            }
                            else if (MultiplayerProtocolCodec.TryParseSnapRequest(line, out var snapRequester, out var snapTarget))
                            {
                                HandleSnapRequestMessage(snapRequester, snapTarget);
                            }
                            else if (MultiplayerProtocolCodec.TryParseSnapData(line, out var snapFrom, out var snapTo, out var snapB64))
                            {
                                HandleSnapDataMessage(snapFrom, snapTo, snapB64);
                            }
                            else if (MultiplayerProtocolCodec.TryParseVisitRequest(line, out var visitRequester, out var visitTarget))
                            {
                                HandleVisitRequestMessage(visitRequester, visitTarget);
                            }
                            else if (MultiplayerProtocolCodec.TryParseVisitStart(line, out var visitStart))
                            {
                                HandleVisitStartMessage(visitStart);
                            }
                            else if (MultiplayerProtocolCodec.TryParseVisitChunk(line, out var visitChunk))
                            {
                                HandleVisitChunkMessage(visitChunk);
                            }
                            else if (MultiplayerProtocolCodec.TryParseVisitEnd(line, out var visitEndId, out var visitEndFrom, out var visitEndTo))
                            {
                                HandleVisitEndMessage(visitEndId, visitEndFrom, visitEndTo);
                            }
                            else if (MultiplayerProtocolCodec.TryParseVisitError(line, out var visitErrFrom, out var visitErrTo, out var visitErrReason))
                            {
                                HandleVisitErrorMessage(visitErrFrom, visitErrTo, visitErrReason);
                            }
                            else if (MultiplayerProtocolCodec.TryParseRoadFlow(line, out var roadFlow))
                            {
                                HandleRoadFlowMessage(roadFlow, hostSession);
                            }
                            else if (MultiplayerProtocolCodec.TryParseVisitJoin(line, out var joinVisitor, out var joinHost))
                            {
                                HandleVisitJoinMessage(joinVisitor, joinHost);
                            }
                            else if (MultiplayerProtocolCodec.TryParseVisitLeave(line, out var leaveVisitor, out var leaveHost))
                            {
                                HandleVisitLeaveMessage(leaveVisitor, leaveHost);
                            }
                            else if (MultiplayerProtocolCodec.TryParseCamSync(line, out var camSync))
                            {
                                HandleCamSyncMessage(camSync);
                            }
                            else if (MultiplayerProtocolCodec.TryParseWorldObjectAdd(line, out var worldObj))
                            {
                                HandleWorldObjectAddMessage(worldObj);
                            }
                            else if (MultiplayerProtocolCodec.TryParseWorldNetAdd(line, out var worldNet))
                            {
                                HandleWorldNetAddMessage(worldNet);
                            }
                            else if (MultiplayerProtocolCodec.TryParseWorldEntityDelete(line, out var worldDel))
                            {
                                HandleWorldEntityDeleteMessage(worldDel);
                            }
                            else if (MultiplayerProtocolCodec.TryParseWorldZoneUpdate(line, out var worldZone))
                            {
                                HandleWorldZoneUpdateMessage(worldZone);
                            }
                            else if (MultiplayerProtocolCodec.TryParseMapPing(line, out var mapPing))
                            {
                                HandleMapPingMessage(mapPing);
                            }
                            else if (MultiplayerProtocolCodec.TryParseCoopState(line, out var coopHost, out var coopEnabled))
                            {
                                HandleCoopStateMessage(coopHost, coopEnabled);
                            }
                            else if (MultiplayerProtocolCodec.TryParseModList(line, out var modPlayer, out var modEntries))
                            {
                                HandleModListMessage(modPlayer, modEntries, hostSession);
                            }
                            else if (IsHost && TryParseContractRequest(line, out var proposal))
                            {
                                AddDebugLog($"RX CONTRACTREQ seller={proposal.SellerPlayer} buyer={(string.IsNullOrWhiteSpace(proposal.BuyerPlayer) ? "ANY" : proposal.BuyerPlayer)} units={proposal.UnitsPerTick}");
                                string reqNotice = null;
                                lock (_sync)
                                {
                                    if (proposal.UnitsPerTick <= 0 || proposal.PricePerTick <= 0)
                                    {
                                        reqNotice = "Invalid contract parameters.";
                                    }
                                    else if (!TryGetStateByPlayer(proposal.SellerPlayer, out var sellerState))
                                    {
                                        reqNotice = "Seller player not found.";
                                    }
                                    else if (!CanUseTransferInfrastructure(sellerState, proposal.Resource))
                                    {
                                        reqNotice = "Transfer infrastructure required for seller.";
                                    }
                                    else
                                    {
                                        var normalizedBuyer = string.IsNullOrWhiteSpace(proposal.BuyerPlayer) ? string.Empty : NormalizePlayerName(proposal.BuyerPlayer);
                                        var canCreate = true;
                                        if (!string.IsNullOrWhiteSpace(normalizedBuyer))
                                        {
                                            if (string.Equals(sellerState.Name, normalizedBuyer, StringComparison.OrdinalIgnoreCase))
                                            {
                                                canCreate = false;
                                                reqNotice = "Seller and buyer must be different.";
                                            }
                                            else if (!TryGetStateByPlayer(normalizedBuyer, out var buyerState))
                                            {
                                                canCreate = false;
                                                reqNotice = "Buyer player not found.";
                                            }
                                            else if (!CanUseTransferInfrastructure(buyerState, proposal.Resource))
                                            {
                                                canCreate = false;
                                                reqNotice = "Transfer infrastructure required for buyer.";
                                            }
                                            else
                                            {
                                                normalizedBuyer = buyerState.Name;
                                            }
                                        }

                                        if (canCreate)
                                        {
                                            var maxExportable = GetSellerAvailable(proposal.Resource, sellerState);
                                            if (maxExportable <= 0)
                                            {
                                                reqNotice = "Seller has no exportable surplus.";
                                            }
                                            else if (proposal.UnitsPerTick > maxExportable)
                                            {
                                                reqNotice = $"Quantity too high. Max exportable: {maxExportable}.";
                                            }
                                            else
                                            {
                                                _pendingProposals.Add(new MultiplayerContractProposal
                                                {
                                                    Id = Guid.NewGuid().ToString("N"),
                                                    SellerPlayer = sellerState.Name,
                                                    BuyerPlayer = normalizedBuyer,
                                                    Resource = proposal.Resource,
                                                    UnitsPerTick = proposal.UnitsPerTick,
                                                    PricePerTick = proposal.PricePerTick,
                                                    CreatedUtc = DateTime.UtcNow
                                                });
                                                reqNotice = "Offer created.";
                                            }
                                        }
                                    }
                                }
                                if (hostSession != null && !string.IsNullOrWhiteSpace(reqNotice))
                                {
                                    hostSession.Outbound.Enqueue(SerializeNotice(reqNotice));
                                }
                            }
                            else if (IsHost && TryParseContractDecision(line, out var decision))
                            {
                                AddDebugLog($"RX CONTRACTDECISION id={decision.ProposalId} actor={decision.ActorCity} accept={decision.Accept}");
                                string decisionNotice;
                                lock (_sync)
                                {
                                    if (!TryApplyProposalDecision(decision.ProposalId, decision.ActorCity, decision.Accept, out var decisionError))
                                    {
                                        ModDiagnostics.Warn($"Contract decision ignored: {decisionError}");
                                        decisionNotice = $"Error: {decisionError}";
                                    }
                                    else
                                    {
                                        decisionNotice = decision.Accept ? "Proposal accepted." : "Proposal updated.";
                                    }
                                }
                                if (hostSession != null && !string.IsNullOrWhiteSpace(decisionNotice))
                                {
                                    hostSession.Outbound.Enqueue(SerializeNotice(decisionNotice));
                                }
                            }
                            else if (IsHost && TryParseContractCancel(line, out var cancel))
                            {
                                AddDebugLog($"RX CONTRACTCANCEL id={cancel.ContractId} actor={cancel.ActorPlayer}");
                                string cancelNotice;
                                lock (_sync)
                                {
                                    if (!TryCancelContractInternal(cancel.ContractId, cancel.ActorPlayer, out var cancelError))
                                    {
                                        AddDebugLog($"Contract cancel ignored: {cancelError}");
                                        cancelNotice = $"Error: {cancelError}";
                                    }
                                    else
                                    {
                                        cancelNotice = "Contract cancelled.";
                                    }
                                }
                                if (hostSession != null && !string.IsNullOrWhiteSpace(cancelNotice))
                                {
                                    hostSession.Outbound.Enqueue(SerializeNotice(cancelNotice));
                                }
                            }
                            else
                            {
                                ModDiagnostics.Info($"Net RX: {line}");
                            }
                        }
                        if (DateTime.UtcNow >= nextSyncUtc)
                        {
                            var pingId = ++pingSequence;
                            pendingPings[pingId] = DateTime.UtcNow;
                            await writer.WriteLineAsync(SerializePingRequest(pingId)).ConfigureAwait(false);
                            AddDebugLog($"TX PINGREQ id={pingId}");

                            if (IsHost)
                            {
                                if (hostSession == null || hostSession.IsAuthenticated)
                                {
                                    var minSettlementId = hostSession != null ? hostSession.MinSettlementId : 0L;
                                    await writer.WriteLineAsync(SerializeSnapshot()).ConfigureAwait(false);
                                    await writer.WriteLineAsync(SerializeContracts()).ConfigureAwait(false);
                                    await writer.WriteLineAsync(SerializeProposals()).ConfigureAwait(false);
                                    await writer.WriteLineAsync(SerializeSettlements(minSettlementId)).ConfigureAwait(false);
                                    var localMods = _modSyncService.GetCachedLocalMods();
                                    if (localMods.Count > 0)
                                    {
                                        await writer.WriteLineAsync(MultiplayerProtocolCodec.SerializeModList(GetLocalState().Name, localMods)).ConfigureAwait(false);
                                    }
                                    await writer.WriteLineAsync(MultiplayerProtocolCodec.SerializeCoopState(GetLocalState().Name, IsCoopBuildEnabled)).ConfigureAwait(false);
                                    AddDebugLog("TX LIST/CONTRACTS/PROPOSALS/SETTLES");
                                }
                            }
                            else
                            {
                                await writer.WriteLineAsync(SerializeState(GetLocalState())).ConfigureAwait(false);
                                if (!_modListSentThisSession)
                                {
                                    var localMods = _modSyncService.GetCachedLocalMods();
                                    if (localMods.Count > 0)
                                    {
                                        await writer.WriteLineAsync(MultiplayerProtocolCodec.SerializeModList(GetLocalState().Name, localMods)).ConfigureAwait(false);
                                        _modListSentThisSession = true;
                                    }
                                }
                                AddDebugLog("TX STATE (periodic)");
                            }

                            nextSyncUtc = DateTime.UtcNow.AddSeconds(2);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (IOException e)
            {
                if (!token.IsCancellationRequested)
                {
                    ModDiagnostics.Info($"Peer socket closed: {e.Message}");
                    AddDebugLog($"Peer socket closed: {e.Message}");
                }
            }
            catch (SocketException e)
            {
                if (!token.IsCancellationRequested)
                {
                    ModDiagnostics.Info($"Peer socket error: {e.Message}");
                    AddDebugLog($"Peer socket error: {e.Message}");
                }
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                {
                    ModDiagnostics.Warn($"Client handler crashed: {e.Message}");
                    AddDebugLog($"Handler error: {e.Message}");
                }
            }
            finally
            {
                AddDebugLog("Session end.");
                lock (_sync)
                {
                    if (IsHost)
                    {
                        if (hostSession != null)
                        {
                            _hostSessions.Remove(hostSession);
                        }
                        if (!string.IsNullOrWhiteSpace(remoteName))
                        {
                            var stillConnected = _hostSessions.Any(s =>
                                string.Equals(s.RemotePlayerName, remoteName, StringComparison.OrdinalIgnoreCase));
                            if (!stillConnected)
                            {
                                _remoteStates.Remove(remoteName);
                                _remoteModLists.Remove(remoteName);
                                _activeVisitors.Remove(remoteName);
                                _hostRelayVisitorsByTarget.Remove(remoteName);
                                foreach (var kvp in _hostRelayVisitorsByTarget)
                                {
                                    kvp.Value.Remove(remoteName);
                                }
                                RealTimeCityVisitSystem.HasActiveVisitors = _activeVisitors.Count > 0;
                            }
                        }
                    }
                }
            }
        }

        private void ReplaceClient(TcpClient nextClient)
        {
            lock (_sync)
            {
                if (_client != null && !ReferenceEquals(_client, nextClient))
                {
                    try
                    {
                        _client.Close();
                        _client.Dispose();
                    }
                    catch
                    {
                    }
                }

                _client = nextClient;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        public MultiplayerResourceState GetLocalState()
        {
            lock (_sync)
            {
                if (_hasMainThreadLocalState)
                    return _latestMainThreadLocalState;
            }
            return _localStateProvider();
        }

        public void CaptureLocalStateOnMainThread()
        {
            bool isVisiting;
            MultiplayerResourceState? frozenOwnState;
            lock (_sync)
            {
                isVisiting = _isVisitingRemoteCity;
                frozenOwnState = _preVisitOwnState;
            }

            if (isVisiting && frozenOwnState.HasValue)
            {
                var ownName = NormalizePlayerName(frozenOwnState.Value.Name);
                lock (_sync)
                {
                    if (IsHost)
                    {
                        ApplyContractSettlementsIfDue(DateTime.UtcNow);
                    }
                    _latestMainThreadLocalState = frozenOwnState.Value;
                    _hasMainThreadLocalState = true;
                }
                RealTimeCityVisitSystem.LocalPlayerName = ownName;
                CrossCityRoadBridgeSystem.LocalPlayerName = ownName;
                ProcessPendingCityVisitRequestsOnMainThread(ownName);
                ProcessLiveStreamAndSyncQueuesOnMainThread(ownName);
                return;
            }

            var stateBeforeApply = _localStateProvider();
            var localPlayerName = NormalizePlayerName(stateBeforeApply.Name);
            CrossCityRoadBridgeSystem.LocalPlayerName = localPlayerName;
            RealTimeCityVisitSystem.LocalPlayerName = localPlayerName;

            var pendingDelta = 0;
            var targetElectricityCapacityDelta = 0;
            var targetWaterCapacityDelta = 0;
            var targetSewageCapacityDelta = 0;
            var targetGarbageCapacityDelta = 0;
            lock (_sync)
            {
                if (IsHost)
                {
                    ApplyContractSettlementsIfDue(DateTime.UtcNow);
                }
                pendingDelta = _pendingLocalMoneyDelta;
                _pendingLocalMoneyDelta = 0;
                targetElectricityCapacityDelta = GetLocalTargetCapacityDelta(localPlayerName, MultiplayerContractResource.Electricity);
                targetWaterCapacityDelta = GetLocalTargetCapacityDelta(localPlayerName, MultiplayerContractResource.FreshWater);
                targetSewageCapacityDelta = GetLocalTargetCapacityDelta(localPlayerName, MultiplayerContractResource.Sewage);
                targetGarbageCapacityDelta = GetLocalTargetCapacityDelta(localPlayerName, MultiplayerContractResource.Garbage);
            }

            if (pendingDelta != 0)
            {
                if (MultiplayerResourceReader.TryApplyMoneyDelta(pendingDelta, out var appliedDelta))
                {
                    AddDebugLog($"Applied real money delta {appliedDelta} (requested {pendingDelta}).");
                    if (appliedDelta != pendingDelta)
                    {
                        QueuePendingLocalMoneyDelta(pendingDelta - appliedDelta);
                    }
                }
                else
                {
                    QueuePendingLocalMoneyDelta(pendingDelta);
                }
            }

            MultiplayerUtilityTransferSystem.SetTargets(
                targetElectricityCapacityDelta,
                targetWaterCapacityDelta,
                targetSewageCapacityDelta,
                targetGarbageCapacityDelta);

            ProcessPendingCityVisitRequestsOnMainThread(localPlayerName);
            ProcessLiveStreamAndSyncQueuesOnMainThread(localPlayerName);

            var state = _localStateProvider();
            lock (_sync)
            {
                _latestMainThreadLocalState = state;
                _hasMainThreadLocalState = true;
            }
        }

        public IReadOnlyList<MultiplayerContract> GetActiveContracts()
        {
            lock (_sync)
            {
                return _contracts
                    .OrderBy(c => c.CreatedUtc)
                    .ToList();
            }
        }

        public IReadOnlyList<MultiplayerContractProposal> GetPendingProposals()
        {
            lock (_sync)
            {
                CleanupExpiredProposals(DateTime.UtcNow);
                return _pendingProposals
                    .OrderBy(p => p.CreatedUtc)
                    .ToList();
            }
        }

        public bool TryRespondToProposal(string proposalId, bool accept, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(proposalId))
            {
                error = "Proposition invalide.";
                return false;
            }

            var actorCity = GetLocalState().Name;
            if (IsHost)
            {
                lock (_sync)
                {
                    AddDebugLog($"Local decision proposal={proposalId} accept={accept}");
                    return TryApplyProposalDecision(proposalId, actorCity, accept, out error);
                }
            }

            _outboundMessages.Enqueue(SerializeContractDecision(proposalId, actorCity, accept));
            AddDebugLog($"Queued CONTRACTDECISION proposal={proposalId} actor={actorCity} accept={accept}");
            return true;
        }

        public bool TryProposeContract(string sellerPlayer, string buyerPlayer, MultiplayerContractResource resource, int unitsPerTick, int pricePerTick, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(sellerPlayer))
            {
                error = "Joueur invalide.";
                return false;
            }

            sellerPlayer = NormalizePlayerName(sellerPlayer);
            var hasTargetBuyer = !string.IsNullOrWhiteSpace(buyerPlayer);
            if (hasTargetBuyer)
            {
                buyerPlayer = NormalizePlayerName(buyerPlayer);
                if (string.Equals(sellerPlayer, buyerPlayer, StringComparison.OrdinalIgnoreCase))
                {
                    error = "Le vendeur et l'acheteur doivent etre differents.";
                    return false;
                }
            }
            else
            {
                buyerPlayer = string.Empty;
            }

            if (unitsPerTick <= 0 || pricePerTick <= 0)
            {
                error = "Parametres de contrat invalides.";
                return false;
            }

            if (IsHost)
            {
                lock (_sync)
                {
                    var now = DateTime.UtcNow;
                    if (!TryGetStateByPlayer(sellerPlayer, out var sellerState))
                    {
                        error = "Joueur vendeur introuvable.";
                        return false;
                    }

                    if (!CanUseTransferInfrastructure(sellerState, resource))
                    {
                        error = "Contrat impossible: infrastructure reseau requise pour le vendeur.";
                        return false;
                    }

                    if (hasTargetBuyer)
                    {
                        if (!TryGetStateByPlayer(buyerPlayer, out var buyerState))
                        {
                            error = "Joueur acheteur introuvable.";
                            return false;
                        }

                        if (!CanUseTransferInfrastructure(buyerState, resource))
                        {
                            error = "Contrat impossible: infrastructure reseau requise pour l'acheteur.";
                            return false;
                        }
                    }

                    var maxExportable = GetSellerAvailable(resource, sellerState);
                    if (maxExportable <= 0)
                    {
                        error = "Le vendeur n'a aucun surplus exportable.";
                        return false;
                    }

                    if (unitsPerTick > maxExportable)
                    {
                        error = $"Quantite trop elevee. Max exportable actuel: {maxExportable}.";
                        return false;
                    }

                    var proposal = new MultiplayerContractProposal
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        SellerPlayer = sellerState.Name,
                        BuyerPlayer = buyerPlayer,
                        Resource = resource,
                        UnitsPerTick = unitsPerTick,
                        PricePerTick = pricePerTick,
                        CreatedUtc = now
                    };
                    _pendingProposals.Add(proposal);
                    AddDebugLog($"Local proposal queued seller={proposal.SellerPlayer} buyer={(string.IsNullOrWhiteSpace(proposal.BuyerPlayer) ? "ANY" : proposal.BuyerPlayer)} units={proposal.UnitsPerTick}");
                }

                return true;
            }

            if (!TryGetStateByPlayer(sellerPlayer, out var clientSellerState))
            {
                error = "Joueur vendeur introuvable.";
                return false;
            }

            if (!CanUseTransferInfrastructure(clientSellerState, resource))
            {
                error = "Contrat impossible: infrastructure reseau requise pour le vendeur.";
                return false;
            }

            if (hasTargetBuyer)
            {
                if (!TryGetStateByPlayer(buyerPlayer, out var clientBuyerState))
                {
                    error = "Joueur acheteur introuvable.";
                    return false;
                }

                if (!CanUseTransferInfrastructure(clientBuyerState, resource))
                {
                    error = "Contrat impossible: infrastructure reseau requise pour l'acheteur.";
                    return false;
                }
            }

            var clientMaxExportable = GetSellerAvailable(resource, clientSellerState);
            if (clientMaxExportable <= 0)
            {
                error = "Le vendeur n'a aucun surplus exportable.";
                return false;
            }

            if (unitsPerTick > clientMaxExportable)
            {
                error = $"Quantite trop elevee. Max exportable actuel: {clientMaxExportable}.";
                return false;
            }

            var request = SerializeContractRequest(sellerPlayer, buyerPlayer, resource, unitsPerTick, pricePerTick);
            _outboundMessages.Enqueue(request);
            AddDebugLog($"Queued CONTRACTREQ seller={sellerPlayer} buyer={(string.IsNullOrWhiteSpace(buyerPlayer) ? "ANY" : buyerPlayer)} units={unitsPerTick}");
            return true;
        }

        public bool TryCancelContract(string contractId, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(contractId))
            {
                error = "Contrat invalide.";
                return false;
            }

            var actor = GetLocalState().Name;
            if (IsHost)
            {
                lock (_sync)
                {
                    return TryCancelContractInternal(contractId, actor, out error);
                }
            }

            _outboundMessages.Enqueue(SerializeContractCancel(contractId, actor));
            AddDebugLog($"Queued CONTRACTCANCEL id={contractId} actor={actor}");
            return true;
        }

        public IReadOnlyList<MultiplayerResourceState> GetConnectedStates()
        {
            lock (_sync)
            {
                if (IsHost)
                {
                    ApplyContractSettlementsIfDue(DateTime.UtcNow);
                }

                var local = IsHost
                    ? GetLocalState()
                    : (_authoritativeLocalState ?? GetLocalState());
                local.Name = NormalizePlayerName(local.Name);

                var result = new List<MultiplayerResourceState> { local };
                foreach (var kvp in _remoteStates)
                {
                    if (!string.Equals(kvp.Key, local.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(kvp.Value);
                    }
                }
                return result.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        private static string SerializeState(MultiplayerResourceState state)
        {
            return MultiplayerProtocolCodec.SerializeState(state);
        }

        private static bool TryParseState(string line, out MultiplayerResourceState state)
        {
            return MultiplayerProtocolCodec.TryParseState(line, out state);
        }

        private string SerializeSnapshot()
        {
            return MultiplayerProtocolCodec.SerializeSnapshot(GetConnectedStates());
        }

        private static bool TryParseSnapshot(string line, out List<MultiplayerResourceState> states)
        {
            return MultiplayerProtocolCodec.TryParseSnapshot(line, out states);
        }

        private string SerializeContracts()
        {
            return MultiplayerProtocolCodec.SerializeContracts(_contracts);
        }

        private static bool TryParseContracts(string line, out List<MultiplayerContract> contracts)
        {
            return MultiplayerProtocolCodec.TryParseContracts(line, out contracts);
        }

        private string SerializeProposals()
        {
            var now = DateTime.UtcNow;
            CleanupExpiredProposals(now);
            return MultiplayerProtocolCodec.SerializeProposals(_pendingProposals);
        }

        private static bool TryParseProposals(string line, out List<MultiplayerContractProposal> proposals)
        {
            return MultiplayerProtocolCodec.TryParseProposals(line, out proposals);
        }

        private string SerializeSettlements(long minSettlementId)
        {
            List<MultiplayerProtocolCodec.SettlementSyncEvent> settlements;
            lock (_sync)
            {
                settlements = _settlementHistory
                    .Where(s => s.Id > minSettlementId)
                    .Select(s => new MultiplayerProtocolCodec.SettlementSyncEvent
                    {
                        Id = s.Id,
                        SellerPlayer = s.SellerPlayer,
                        BuyerPlayer = s.BuyerPlayer,
                        Payment = s.Payment
                    })
                    .ToList();
            }
            return MultiplayerProtocolCodec.SerializeSettlements(settlements, MaxSettlementSyncEntries);
        }

        private static bool TryParseSettlements(string line, out List<SettlementEvent> settlements)
        {
            settlements = null;
            if (!MultiplayerProtocolCodec.TryParseSettlements(line, out var parsed))
                return false;

            settlements = parsed
                .Select(s => new SettlementEvent
                {
                    Id = s.Id,
                    SellerPlayer = s.SellerPlayer,
                    BuyerPlayer = s.BuyerPlayer,
                    Payment = s.Payment
                })
                .ToList();
            return true;
        }

        private struct ContractDecision
        {
            public string ProposalId;
            public string ActorCity;
            public bool Accept;
        }

        private struct ContractCancel
        {
            public string ContractId;
            public string ActorPlayer;
        }

        private static string SerializeContractDecision(string proposalId, string actorCity, bool accept)
        {
            return MultiplayerProtocolCodec.SerializeContractDecision(proposalId, actorCity, accept);
        }

        private static bool TryParseContractDecision(string line, out ContractDecision decision)
        {
            decision = default;
            if (!MultiplayerProtocolCodec.TryParseContractDecision(line, out var parsed))
                return false;

            decision = new ContractDecision
            {
                ProposalId = parsed.ProposalId,
                ActorCity = parsed.ActorCity,
                Accept = parsed.Accept
            };
            return true;
        }

        private static string SerializeContractCancel(string contractId, string actorPlayer)
        {
            return MultiplayerProtocolCodec.SerializeContractCancel(contractId, actorPlayer);
        }

        private static bool TryParseContractCancel(string line, out ContractCancel cancel)
        {
            cancel = default;
            if (!MultiplayerProtocolCodec.TryParseContractCancel(line, out var parsed))
                return false;

            cancel = new ContractCancel
            {
                ContractId = parsed.ContractId,
                ActorPlayer = parsed.ActorPlayer
            };
            return true;
        }

        private struct ContractProposal
        {
            public string SellerPlayer;
            public string BuyerPlayer;
            public MultiplayerContractResource Resource;
            public int UnitsPerTick;
            public int PricePerTick;
        }

        private static string SerializeContractRequest(string sellerPlayer, string buyerPlayer, MultiplayerContractResource resource, int unitsPerTick, int pricePerTick)
        {
            return MultiplayerProtocolCodec.SerializeContractRequest(sellerPlayer, buyerPlayer, resource, unitsPerTick, pricePerTick);
        }

        private static bool TryParseContractRequest(string line, out ContractProposal proposal)
        {
            proposal = default;
            if (!MultiplayerProtocolCodec.TryParseContractRequest(line, out var parsed))
                return false;

            proposal = new ContractProposal
            {
                SellerPlayer = parsed.SellerPlayer,
                BuyerPlayer = parsed.BuyerPlayer,
                Resource = parsed.Resource,
                UnitsPerTick = parsed.UnitsPerTick,
                PricePerTick = parsed.PricePerTick
            };
            return true;
        }

        private void CleanupExpiredProposals(DateTime nowUtc)
        {
            MultiplayerContractRules.CleanupExpiredProposals(_pendingProposals, nowUtc, ProposalTimeoutSeconds);
        }

        private bool TryApplyProposalDecision(string proposalId, string actorCity, bool accept, out string error)
        {
            return MultiplayerContractRules.TryApplyProposalDecision(
                _pendingProposals,
                _contracts,
                proposalId,
                actorCity,
                accept,
                NormalizePlayerName,
                playerName => TryGetStateByPlayer(playerName, out _),
                AddDebugLog,
                ProposalTimeoutSeconds,
                out error);
        }

        private bool TryCancelContractInternal(string contractId, string actorPlayer, out string error)
        {
            return MultiplayerContractRules.TryCancelContract(
                _contracts,
                _contractFailureCounts,
                contractId,
                actorPlayer,
                AddDebugLog,
                out error);
        }

        private bool TryGetStateByPlayer(string playerName, out MultiplayerResourceState state)
        {
            if (string.IsNullOrWhiteSpace(playerName))
            {
                state = default;
                return false;
            }

            playerName = NormalizePlayerName(playerName);
            var local = GetLocalState();
            local.Name = NormalizePlayerName(local.Name);
            if (string.Equals(local.Name, playerName, StringComparison.OrdinalIgnoreCase))
            {
                state = local;
                return true;
            }

            if (_remoteStates.TryGetValue(playerName, out var remote))
            {
                state = remote;
                return true;
            }

            state = default;
            return false;
        }

        private void ApplyContractSettlementsIfDue(DateTime nowUtc)
        {
            var context = new MultiplayerSettlementProcessor.Context
            {
                Contracts = _contracts,
                PendingProposals = _pendingProposals,
                RemoteStates = _remoteStates,
                ContractEffectiveUnits = _contractEffectiveUnits,
                ContractFailureCounts = _contractFailureCounts,
                NextSettlementUtc = _nextSettlementUtc,
                ContractCancelFailureThreshold = ContractCancelFailureThreshold,
                GetLocalState = GetLocalState,
                NormalizePlayerName = NormalizePlayerName,
                CanUseTransferInfrastructure = CanUseTransferInfrastructure,
                GetSellerAvailable = GetSellerAvailable,
                GetSellerSignedSurplus = MultiplayerContractRules.GetSellerSignedSurplus,
                GetCommittedOutgoingUnits = GetCommittedOutgoingUnits,
                AddDebugLog = AddDebugLog,
                QueuePendingLocalMoneyDelta = QueuePendingLocalMoneyDelta,
                RecordSettlementEvent = RecordSettlementEvent,
                CleanupExpiredProposals = CleanupExpiredProposals
            };

            MultiplayerSettlementProcessor.ApplyIfDue(nowUtc, context);
            _nextSettlementUtc = context.NextSettlementUtc;
        }

        private static int GetSellerAvailable(MultiplayerContractResource resource, MultiplayerResourceState state)
        {
            return MultiplayerContractRules.GetSellerAvailable(resource, state);
        }

        private static bool CanUseTransferInfrastructure(MultiplayerResourceState state, MultiplayerContractResource resource)
        {
            return MultiplayerContractRules.CanUseTransferInfrastructure(state, resource);
        }

        private int GetCommittedOutgoingUnits(string sellerPlayer, MultiplayerContractResource resource)
        {
            return MultiplayerContractRules.GetCommittedOutgoingUnits(_contracts, sellerPlayer, resource, NormalizePlayerName);
        }

        private void QueuePendingLocalMoneyDelta(int delta)
        {
            if (delta == 0)
                return;

            lock (_sync)
            {
                _pendingLocalMoneyDelta += delta;
            }
        }

        private bool TryGetKnownLocalPlayerName(out string playerName)
        {
            lock (_sync)
            {
                if (_hasMainThreadLocalState)
                {
                    playerName = NormalizePlayerName(_latestMainThreadLocalState.Name);
                    return true;
                }

                if (_authoritativeLocalState.HasValue)
                {
                    playerName = NormalizePlayerName(_authoritativeLocalState.Value.Name);
                    return true;
                }
            }

            playerName = null;
            return false;
        }

        private void RecordSettlementEvent(string sellerPlayer, string buyerPlayer, int payment)
        {
            if (payment <= 0)
                return;

            _settlementHistory.Add(new SettlementEvent
            {
                Id = _nextSettlementEventId++,
                SellerPlayer = NormalizePlayerName(sellerPlayer),
                BuyerPlayer = NormalizePlayerName(buyerPlayer),
                Payment = payment
            });

            if (_settlementHistory.Count > MaxSettlementHistoryEntries)
            {
                _settlementHistory.RemoveRange(0, _settlementHistory.Count - MaxSettlementHistoryEntries);
            }
        }

        private int GetLocalTargetCapacityDelta(string localPlayerName, MultiplayerContractResource resource)
        {
            return MultiplayerContractRules.GetLocalTargetCapacityDelta(_contracts, localPlayerName, resource, NormalizePlayerName);
        }

        private void HandleSnapRequestMessage(string requester, string target)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(target, localName, StringComparison.OrdinalIgnoreCase))
            {
                _pendingLocalSnapCaptures.Enqueue((requester, target));
                return;
            }
            if (IsHost)
            {
                var relay = MultiplayerProtocolCodec.SerializeSnapRequest(requester, target);
                RouteOrHandle(target, relay, () => _pendingLocalSnapCaptures.Enqueue((requester, target)));
            }
        }

        private void HandleSnapDataMessage(string from, string to, string base64Jpeg)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(to, localName, StringComparison.OrdinalIgnoreCase))
            {
                lock (_sync)
                {
                    _snapshotSeq++;
                    var isStreaming = !string.IsNullOrEmpty(_liveStreamTargetPlayer);
                    _latestSnapshot = new SnapshotView
                    {
                        Seq = _snapshotSeq,
                        Player = from,
                        Time = DateTime.Now.ToString("HH:mm:ss"),
                        Base64Jpeg = base64Jpeg
                    };
                    if (!isStreaming)
                    {
                        _remoteNotices.Enqueue($"Snapshot received from {from}.");
                    }
                }
                return;
            }
            if (IsHost)
            {
                var relay = MultiplayerProtocolCodec.SerializeSnapData(from, to, base64Jpeg);
                RouteOrHandle(to, relay, null);
            }
        }

        private void HandleVisitRequestMessage(string requester, string target)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(target, localName, StringComparison.OrdinalIgnoreCase))
            {
                _pendingLocalVisitExports.Enqueue((requester, target));
                return;
            }
            if (IsHost)
            {
                var relay = MultiplayerProtocolCodec.SerializeVisitRequest(requester, target);
                RouteOrHandle(target, relay, () => _pendingLocalVisitExports.Enqueue((requester, target)));
            }
        }

        private void HandleVisitStartMessage(MultiplayerProtocolCodec.VisitStartMessage start)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(start.ToPlayer, localName, StringComparison.OrdinalIgnoreCase))
            {
                if (start.TotalChunks <= 0 || start.TotalChunks > 2048 || start.TotalBytes > CityVisitService.MaxVisitSaveBytes)
                {
                    lock (_sync)
                    {
                        _visitStatusText = "Visit save rejected (invalid size).";
                        _visitProgressPercent = 0;
                    }
                    return;
                }
                lock (_sync)
                {
                    _incomingVisits[start.TransferId] = new IncomingVisitTransfer
                    {
                        TransferId = start.TransferId,
                        FromPlayer = start.FromPlayer,
                        SaveName = start.SaveName,
                        TotalBytes = start.TotalBytes,
                        TotalChunks = start.TotalChunks,
                        Chunks = new string[start.TotalChunks],
                        ReceivedChunks = 0
                    };
                    _visitStatusText = $"Downloading {start.FromPlayer}'s city (0%)...";
                    _visitProgressPercent = 0;
                }
                return;
            }
            if (IsHost)
            {
                lock (_sync)
                {
                    _visitRelayTargets[start.TransferId] = start.ToPlayer;
                }
                var relay = MultiplayerProtocolCodec.SerializeVisitStart(start.TransferId, start.FromPlayer, start.ToPlayer, start.SaveName, start.TotalBytes, start.TotalChunks);
                RouteOrHandle(start.ToPlayer, relay, null);
            }
        }

        private void HandleVisitChunkMessage(MultiplayerProtocolCodec.VisitChunkMessage chunk)
        {
            IncomingVisitTransfer localTransfer = null;
            string relayTarget = null;
            lock (_sync)
            {
                if (_incomingVisits.TryGetValue(chunk.TransferId, out localTransfer))
                {
                    if (chunk.ChunkIndex >= 0 && chunk.ChunkIndex < localTransfer.TotalChunks && localTransfer.Chunks[chunk.ChunkIndex] == null)
                    {
                        localTransfer.Chunks[chunk.ChunkIndex] = chunk.Base64Chunk;
                        localTransfer.ReceivedChunks++;
                        _visitProgressPercent = Math.Min(99, (int)((localTransfer.ReceivedChunks * 100L) / Math.Max(1, localTransfer.TotalChunks)));
                        _visitStatusText = $"Downloading {localTransfer.FromPlayer}'s city ({_visitProgressPercent}%)...";
                    }
                }
                else if (IsHost && _visitRelayTargets.TryGetValue(chunk.TransferId, out relayTarget))
                {
                }
            }
            if (localTransfer == null && !string.IsNullOrWhiteSpace(relayTarget))
            {
                var relay = MultiplayerProtocolCodec.SerializeVisitChunk(chunk.TransferId, chunk.ChunkIndex, chunk.Base64Chunk);
                RouteOrHandle(relayTarget, relay, null);
            }
        }

        private void HandleVisitEndMessage(string transferId, string from, string to)
        {
            IncomingVisitTransfer transfer = null;
            lock (_sync)
            {
                if (_incomingVisits.TryGetValue(transferId, out transfer))
                {
                    _incomingVisits.Remove(transferId);
                }
                _visitRelayTargets.Remove(transferId);
            }
            if (transfer != null)
            {
                try
                {
                    using (var ms = new MemoryStream())
                    {
                        for (var i = 0; i < transfer.TotalChunks; i++)
                        {
                            if (string.IsNullOrEmpty(transfer.Chunks[i]))
                            {
                                lock (_sync)
                                {
                                    _visitStatusText = $"Visit download incomplete (missing chunk {i}).";
                                    _visitProgressPercent = 0;
                                }
                                return;
                            }
                            var bytes = Convert.FromBase64String(transfer.Chunks[i]);
                            ms.Write(bytes, 0, bytes.Length);
                        }
                        if (CityVisitService.SaveDownloadedVisitCok(transfer.FromPlayer, ms.ToArray(), out var saveName, out var writtenPath, out var err))
                        {
                            lock (_sync)
                            {
                                _readyVisitSaveName = saveName;
                                _readyVisitPlayerName = transfer.FromPlayer;
                                _visitProgressPercent = 100;
                                _visitStatusText = $"Ready to visit {transfer.FromPlayer}'s city ({saveName}).";
                            }
                            _remoteNotices.Enqueue($"City save from {transfer.FromPlayer} is ready to visit!");
                            AddDebugLog($"Visit save written: {writtenPath}");
                        }
                        else
                        {
                            lock (_sync)
                            {
                                _visitStatusText = $"Failed to save city: {err}";
                                _visitProgressPercent = 0;
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    lock (_sync)
                    {
                        _visitStatusText = $"Visit decode failed: {e.Message}";
                        _visitProgressPercent = 0;
                    }
                }
                return;
            }
            if (IsHost && !string.IsNullOrWhiteSpace(to))
            {
                var relay = MultiplayerProtocolCodec.SerializeVisitEnd(transferId, from, to);
                RouteOrHandle(to, relay, null);
            }
        }

        private void HandleVisitErrorMessage(string from, string to, string reason)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(to, localName, StringComparison.OrdinalIgnoreCase))
            {
                lock (_sync)
                {
                    _visitStatusText = $"Visit failed: {reason}";
                    _visitProgressPercent = 0;
                }
                _remoteNotices.Enqueue($"Visit failed ({from}): {reason}");
                return;
            }
            if (IsHost)
            {
                var relay = MultiplayerProtocolCodec.SerializeVisitError(from, to, reason);
                RouteOrHandle(to, relay, null);
            }
        }

        private void ProcessPendingCityVisitRequestsOnMainThread(string localPlayerName)
        {
            while (_pendingLocalSnapCaptures.TryDequeue(out var snapReq))
            {
                if (!_allowCityVisits)
                {
                    var err = MultiplayerProtocolCodec.SerializeVisitError(localPlayerName, snapReq.Requester, "City snapshots disabled by player.");
                    RouteOrHandle(snapReq.Requester, err, null);
                    continue;
                }
                if (CityVisitService.TryCaptureCameraJpegBase64(out var b64, out var error))
                {
                    if (string.Equals(snapReq.Requester, localPlayerName, StringComparison.OrdinalIgnoreCase))
                    {
                        HandleSnapDataMessage(localPlayerName, localPlayerName, b64);
                    }
                    else
                    {
                        var msg = MultiplayerProtocolCodec.SerializeSnapData(localPlayerName, snapReq.Requester, b64);
                        RouteOrHandle(snapReq.Requester, msg, null);
                    }
                }
                else
                {
                    var err = MultiplayerProtocolCodec.SerializeVisitError(localPlayerName, snapReq.Requester, error ?? "Capture failed.");
                    RouteOrHandle(snapReq.Requester, err, null);
                }
            }

            if (!_visitExportInProgress && _pendingLocalVisitExports.TryDequeue(out var visitReq))
            {
                if (!_allowCityVisits)
                {
                    var err = MultiplayerProtocolCodec.SerializeVisitError(localPlayerName, visitReq.Requester, "City visits disabled by player.");
                    RouteOrHandle(visitReq.Requester, err, null);
                    return;
                }
                _visitExportInProgress = true;
                _ = ExportAndSendVisitSaveAsync(localPlayerName, visitReq.Requester);
            }
        }

        private async Task ExportAndSendVisitSaveAsync(string localPlayerName, string requester)
        {
            try
            {
                var saveName = $"MS2_Share_{DateTime.UtcNow:HHmmss}";
                var result = await CityVisitService.ExportCurrentCitySaveAsync(saveName);
                if (result.Bytes == null)
                {
                    var errMsg = MultiplayerProtocolCodec.SerializeVisitError(localPlayerName, requester, result.Error ?? "Save export failed.");
                    RouteOrHandle(requester, errMsg, null);
                    return;
                }

                var bytes = result.Bytes;
                var transferId = Guid.NewGuid().ToString("N");
                var chunkBytes = CityVisitService.VisitChunkBytes;
                var totalChunks = (bytes.Length + chunkBytes - 1) / chunkBytes;

                var startMsg = MultiplayerProtocolCodec.SerializeVisitStart(transferId, localPlayerName, requester, saveName, bytes.Length, totalChunks);
                RouteOrHandle(requester, startMsg, () => HandleVisitStartMessage(new MultiplayerProtocolCodec.VisitStartMessage
                {
                    TransferId = transferId,
                    FromPlayer = localPlayerName,
                    ToPlayer = requester,
                    SaveName = saveName,
                    TotalBytes = bytes.Length,
                    TotalChunks = totalChunks
                }));

                for (var i = 0; i < totalChunks; i++)
                {
                    var offset = i * chunkBytes;
                    var count = Math.Min(chunkBytes, bytes.Length - offset);
                    var b64Chunk = Convert.ToBase64String(bytes, offset, count);
                    var chunkMsg = MultiplayerProtocolCodec.SerializeVisitChunk(transferId, i, b64Chunk);
                    var idx = i;
                    RouteOrHandle(requester, chunkMsg, () => HandleVisitChunkMessage(new MultiplayerProtocolCodec.VisitChunkMessage
                    {
                        TransferId = transferId,
                        ChunkIndex = idx,
                        Base64Chunk = b64Chunk
                    }));
                }

                var endMsg = MultiplayerProtocolCodec.SerializeVisitEnd(transferId, localPlayerName, requester);
                RouteOrHandle(requester, endMsg, () => HandleVisitEndMessage(transferId, localPlayerName, requester));
                AddDebugLog($"Exported and streamed city save ({bytes.Length / 1024} KB, {totalChunks} chunks) to {requester}.");
            }
            catch (Exception e)
            {
                var errMsg = MultiplayerProtocolCodec.SerializeVisitError(localPlayerName, requester, e.Message);
                RouteOrHandle(requester, errMsg, null);
            }
            finally
            {
                _visitExportInProgress = false;
            }
        }

        private void HandleRoadFlowMessage(MultiplayerProtocolCodec.RoadFlowMessage msg, HostClientSession sourceSession)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (IsHost)
            {
                var serialized = MultiplayerProtocolCodec.SerializeRoadFlow(msg);
                if (!string.IsNullOrWhiteSpace(msg.ToPlayer))
                {
                    if (string.Equals(msg.ToPlayer, localName, StringComparison.OrdinalIgnoreCase))
                    {
                        CrossCityRoadBridgeSystem.EnqueueIncomingRoadFlow(msg);
                    }
                    else
                    {
                        RouteOrHandle(msg.ToPlayer, serialized, null);
                    }
                }
                else
                {
                    if (!string.Equals(msg.FromPlayer, localName, StringComparison.OrdinalIgnoreCase) &&
                        CrossCityRoadBridgeSystem.HasRoadBorder)
                    {
                        CrossCityRoadBridgeSystem.EnqueueIncomingRoadFlow(msg);
                    }
                    lock (_sync)
                    {
                        for (var i = 0; i < _hostSessions.Count; i++)
                        {
                            var s = _hostSessions[i];
                            if (!s.IsAuthenticated || ReferenceEquals(s, sourceSession))
                                continue;
                            if (!string.IsNullOrEmpty(s.RemotePlayerName) &&
                                string.Equals(s.RemotePlayerName, msg.FromPlayer, StringComparison.OrdinalIgnoreCase))
                                continue;
                            s.Outbound.Enqueue(serialized);
                        }
                    }
                }
                return;
            }

            if (!string.Equals(msg.FromPlayer, localName, StringComparison.OrdinalIgnoreCase))
            {
                CrossCityRoadBridgeSystem.EnqueueIncomingRoadFlow(msg);
            }
        }

        private void HandleVisitJoinMessage(string visitor, string host)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(host, localName, StringComparison.OrdinalIgnoreCase))
            {
                lock (_sync)
                {
                    _activeVisitors.Add(visitor);
                    RealTimeCityVisitSystem.HasActiveVisitors = _activeVisitors.Count > 0;
                }
                AddDebugLog($"Live visitor joined: {visitor}");
                if (IsHost)
                {
                    AppendAndBroadcastChat("System", $"{visitor} joined live 3D visit of {localName}.", isSystem: true);
                }
                _remoteNotices.Enqueue($"{visitor} is now visiting your city live!");
                return;
            }

            if (IsHost)
            {
                lock (_sync)
                {
                    if (!_hostRelayVisitorsByTarget.TryGetValue(host, out var set))
                    {
                        set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        _hostRelayVisitorsByTarget[host] = set;
                    }
                    set.Add(visitor);
                }
                RouteOrHandle(host, MultiplayerProtocolCodec.SerializeVisitJoin(visitor, host), null);
            }
        }

        private void HandleVisitLeaveMessage(string visitor, string host)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(host, localName, StringComparison.OrdinalIgnoreCase))
            {
                lock (_sync)
                {
                    _activeVisitors.Remove(visitor);
                    RealTimeCityVisitSystem.HasActiveVisitors = _activeVisitors.Count > 0;
                }
                AddDebugLog($"Live visitor left: {visitor}");
                return;
            }

            if (IsHost)
            {
                lock (_sync)
                {
                    if (_hostRelayVisitorsByTarget.TryGetValue(host, out var set))
                    {
                        set.Remove(visitor);
                        if (set.Count == 0)
                            _hostRelayVisitorsByTarget.Remove(host);
                    }
                }
                RouteOrHandle(host, MultiplayerProtocolCodec.SerializeVisitLeave(visitor, host), null);
            }
        }

        private void RelayLiveVisitLineFromHost(string hostPlayer, string line)
        {
            if (!IsHost || string.IsNullOrWhiteSpace(hostPlayer))
                return;

            List<string> targets = null;
            lock (_sync)
            {
                if (_hostRelayVisitorsByTarget.TryGetValue(hostPlayer, out var set) && set.Count > 0)
                {
                    targets = set.ToList();
                }
            }
            if (targets == null)
                return;

            for (var i = 0; i < targets.Count; i++)
            {
                RouteOrHandle(targets[i], line, null);
            }
        }

        private void HandleCamSyncMessage(MultiplayerProtocolCodec.CameraSyncMessage msg)
        {
            bool visitingThis;
            lock (_sync)
            {
                visitingThis = _isVisitingRemoteCity &&
                               string.Equals(_visitingHostPlayer, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
            }
            if (visitingThis)
            {
                RealTimeCityVisitSystem.EnqueueIncomingCamera(msg);
                return;
            }
            if (IsHost)
            {
                RelayLiveVisitLineFromHost(msg.HostPlayer, MultiplayerProtocolCodec.SerializeCamSync(msg));
            }
        }

        private void HandleWorldObjectAddMessage(MultiplayerProtocolCodec.WorldObjectAddMessage msg)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            bool acceptHere;
            lock (_sync)
            {
                var visitingThis = _isVisitingRemoteCity &&
                                   string.Equals(_visitingHostPlayer, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                var hostAcceptingCoop = _coopBuildEnabled &&
                                        _activeVisitors.Count > 0 &&
                                        string.Equals(localName, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                acceptHere = visitingThis || hostAcceptingCoop;
            }
            if (acceptHere)
            {
                RealTimeCityVisitSystem.EnqueueIncomingObjectAdd(msg);
                if (!IsHost) return;
            }
            if (IsHost)
            {
                RelayLiveVisitLineFromHost(msg.HostPlayer, MultiplayerProtocolCodec.SerializeWorldObjectAdd(msg));
            }
        }

        private void HandleWorldNetAddMessage(MultiplayerProtocolCodec.WorldNetAddMessage msg)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            bool acceptHere;
            lock (_sync)
            {
                var visitingThis = _isVisitingRemoteCity &&
                                   string.Equals(_visitingHostPlayer, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                var hostAcceptingCoop = _coopBuildEnabled &&
                                        _activeVisitors.Count > 0 &&
                                        string.Equals(localName, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                acceptHere = visitingThis || hostAcceptingCoop;
            }
            if (acceptHere)
            {
                RealTimeCityVisitSystem.EnqueueIncomingNetAdd(msg);
                if (!IsHost) return;
            }
            if (IsHost)
            {
                RelayLiveVisitLineFromHost(msg.HostPlayer, MultiplayerProtocolCodec.SerializeWorldNetAdd(msg));
            }
        }

        private void HandleWorldEntityDeleteMessage(MultiplayerProtocolCodec.WorldEntityDeleteMessage msg)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            bool acceptHere;
            lock (_sync)
            {
                var visitingThis = _isVisitingRemoteCity &&
                                   string.Equals(_visitingHostPlayer, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                var hostAcceptingCoop = _coopBuildEnabled &&
                                        _activeVisitors.Count > 0 &&
                                        string.Equals(localName, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                acceptHere = visitingThis || hostAcceptingCoop;
            }
            if (acceptHere)
            {
                RealTimeCityVisitSystem.EnqueueIncomingDelete(msg);
                if (!IsHost) return;
            }
            if (IsHost)
            {
                RelayLiveVisitLineFromHost(msg.HostPlayer, MultiplayerProtocolCodec.SerializeWorldEntityDelete(msg));
            }
        }

        private void HandleWorldZoneUpdateMessage(MultiplayerProtocolCodec.WorldZoneUpdateMessage msg)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            bool acceptHere;
            lock (_sync)
            {
                var visitingThis = _isVisitingRemoteCity &&
                                   string.Equals(_visitingHostPlayer, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                var hostAcceptingCoop = _coopBuildEnabled &&
                                        _activeVisitors.Count > 0 &&
                                        string.Equals(localName, msg.HostPlayer, StringComparison.OrdinalIgnoreCase);
                acceptHere = visitingThis || hostAcceptingCoop;
            }
            if (acceptHere)
            {
                RealTimeCityVisitSystem.EnqueueIncomingZoneUpdate(msg);
                if (!IsHost) return;
            }
            if (IsHost)
            {
                RelayLiveVisitLineFromHost(msg.HostPlayer, MultiplayerProtocolCodec.SerializeWorldZoneUpdate(msg));
            }
        }

        private void HandleMapPingMessage(MultiplayerProtocolCodec.MapPingMessage msg)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (!string.Equals(msg.SenderPlayer, localName, StringComparison.OrdinalIgnoreCase))
            {
                RealTimeVisitOverlaySystem.SetIncomingPing(new Unity.Mathematics.float3(msg.X, msg.Y, msg.Z), msg.SenderPlayer, msg.Label);
                _remoteNotices.Enqueue($"Ping from {msg.SenderPlayer}: {msg.Label}");
            }
            if (IsHost)
            {
                BroadcastToAuthenticated(MultiplayerProtocolCodec.SerializeMapPing(msg));
            }
        }

        private void HandleCoopStateMessage(string hostPlayer, bool enabled)
        {
            if (IsHost)
                return;

            lock (_sync)
            {
                if (_isVisitingRemoteCity && string.Equals(_visitingHostPlayer, hostPlayer, StringComparison.OrdinalIgnoreCase))
                {
                    _coopBuildEnabled = enabled;
                    RealTimeCityVisitSystem.CoopBuildEnabled = enabled;
                }
            }
        }

        private void HandleModListMessage(string playerName, List<MultiplayerProtocolCodec.SyncedModEntry> mods, HostClientSession sourceSession)
        {
            var localName = NormalizePlayerName(GetLocalState().Name);
            if (string.Equals(playerName, localName, StringComparison.OrdinalIgnoreCase))
                return;

            lock (_sync)
            {
                _remoteModLists[playerName] = mods ?? new List<MultiplayerProtocolCodec.SyncedModEntry>();
                if (!IsHost)
                {
                    _hostModList = _remoteModLists[playerName];
                }
            }
            AddDebugLog($"RX MODLIST from {playerName}: {(mods?.Count ?? 0)} mods.");

            if (!IsHost)
            {
                var report = ModSyncComparer.Compare(mods, _modSyncService.GetCachedLocalMods());
                if (!report.IsSynced && _requireMatchingMods)
                {
                    _remoteNotices.Enqueue($"Mod mismatch: {report.MissingOnLocal.Count} missing, {report.VersionMismatches.Count} version diff(s).");
                }
            }
        }

        private void BroadcastToActiveVisitors(string serialized)
        {
            List<string> visitors;
            lock (_sync)
            {
                if (_activeVisitors.Count == 0)
                    return;
                visitors = _activeVisitors.ToList();
            }
            for (var i = 0; i < visitors.Count; i++)
            {
                RouteOrHandle(visitors[i], serialized, null);
            }
        }

        private void ProcessLiveStreamAndSyncQueuesOnMainThread(string localPlayerName)
        {
            // 1. Update multi-modal transit partners from connected states
            var roadPartners = new List<string>();
            var hasTrainPartner = false;
            var hasShipPartner = false;
            var hasAirPartner = false;
            lock (_sync)
            {
                foreach (var kvp in _remoteStates)
                {
                    if (string.Equals(kvp.Key, localPlayerName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (kvp.Value.HasRoadOutsideConnection)
                        roadPartners.Add(kvp.Value.Name);
                    if (kvp.Value.HasTrainOutsideConnection) hasTrainPartner = true;
                    if (kvp.Value.HasShipOutsideConnection) hasShipPartner = true;
                    if (kvp.Value.HasAirOutsideConnection) hasAirPartner = true;
                }
            }
            CrossCityRoadBridgeSystem.HasActiveRoadPartners = roadPartners.Count > 0;
            CrossCityRoadBridgeSystem.HasActiveTrainPartners = hasTrainPartner;
            CrossCityRoadBridgeSystem.HasActiveShipPartners = hasShipPartner;
            CrossCityRoadBridgeSystem.HasActiveAirPartners = hasAirPartner;
            CrossCityRoadBridgeSystem.ActivePartnerSummary = roadPartners.Count > 0 ? string.Join(", ", roadPartners) : string.Empty;

            // 1b. Credit cross-city trade income every 15s
            if (DateTime.UtcNow >= _nextTradeIncomeCreditUtc)
            {
                _nextTradeIncomeCreditUtc = DateTime.UtcNow.AddSeconds(15);
                if (CrossCityRoadBridgeSystem.TryDequeuePendingTradeIncome(out var tradeDelta) && tradeDelta > 0)
                {
                    QueuePendingLocalMoneyDelta(tradeDelta);
                    AddDebugLog($"Credited cross-city trade revenue: +${tradeDelta}");
                }
            }

            // 2. Drain outgoing cross-city road/transit flows
            while (CrossCityRoadBridgeSystem.TryDequeueOutgoingRoadFlow(out var flow))
            {
                var line = MultiplayerProtocolCodec.SerializeRoadFlow(flow);
                if (IsHost)
                {
                    lock (_sync)
                    {
                        BroadcastToAuthenticated(line);
                    }
                }
                else
                {
                    _outboundMessages.Enqueue(line);
                }
            }

            // 3. Drain outgoing real-time visit sync deltas
            bool sendToHostForCoop;
            lock (_sync)
            {
                sendToHostForCoop = _isVisitingRemoteCity && _coopBuildEnabled;
            }
            void SendVisitDelta(string serialized)
            {
                if (sendToHostForCoop)
                {
                    RouteOrHandle(VisitingHostPlayer, serialized, null);
                }
                else
                {
                    BroadcastToActiveVisitors(serialized);
                }
            }

            while (RealTimeCityVisitSystem.TryDequeueOutgoingCamera(out var cam))
            {
                BroadcastToActiveVisitors(MultiplayerProtocolCodec.SerializeCamSync(cam));
            }
            while (RealTimeCityVisitSystem.TryDequeueOutgoingObjectAdd(out var obj))
            {
                SendVisitDelta(MultiplayerProtocolCodec.SerializeWorldObjectAdd(obj));
            }
            while (RealTimeCityVisitSystem.TryDequeueOutgoingNetAdd(out var net))
            {
                SendVisitDelta(MultiplayerProtocolCodec.SerializeWorldNetAdd(net));
            }
            while (RealTimeCityVisitSystem.TryDequeueOutgoingDelete(out var del))
            {
                SendVisitDelta(MultiplayerProtocolCodec.SerializeWorldEntityDelete(del));
            }
            while (RealTimeCityVisitSystem.TryDequeueOutgoingZoneUpdate(out var zone))
            {
                SendVisitDelta(MultiplayerProtocolCodec.SerializeWorldZoneUpdate(zone));
            }
            while (RealTimeCityVisitSystem.TryDequeueOutgoingPing(out var ping))
            {
                var pingLine = MultiplayerProtocolCodec.SerializeMapPing(ping);
                if (IsHost)
                {
                    lock (_sync) { BroadcastToAuthenticated(pingLine); }
                }
                else
                {
                    _outboundMessages.Enqueue(pingLine);
                }
            }

            // 4. Continuous live viewport streaming (SNAPREQ every 420ms)
            string streamTarget = null;
            var shouldRequestFrame = false;
            lock (_sync)
            {
                if (!string.IsNullOrEmpty(_liveStreamTargetPlayer) && DateTime.UtcNow >= _nextLiveStreamRequestUtc)
                {
                    streamTarget = _liveStreamTargetPlayer;
                    _nextLiveStreamRequestUtc = DateTime.UtcNow.AddMilliseconds(420);
                    shouldRequestFrame = true;
                }
            }
            if (shouldRequestFrame && !string.IsNullOrEmpty(streamTarget))
            {
                var msg = MultiplayerProtocolCodec.SerializeSnapRequest(localPlayerName, streamTarget);
                RouteOrHandle(streamTarget, msg, () => _pendingLocalSnapCaptures.Enqueue((localPlayerName, streamTarget)));
            }
        }

        private static string SerializeNotice(string message)
        {
            return MultiplayerProtocolCodec.SerializeNotice(message);
        }

        private static bool TryParseNotice(string line, out string message)
        {
            return MultiplayerProtocolCodec.TryParseNotice(line, out message);
        }

        private static string SerializePingRequest(long id)
        {
            return MultiplayerProtocolCodec.SerializePingRequest(id);
        }

        private static string SerializePingResponse(long id)
        {
            return MultiplayerProtocolCodec.SerializePingResponse(id);
        }

        private static bool TryParsePingRequest(string line, out long id)
        {
            return MultiplayerProtocolCodec.TryParsePingRequest(line, out id);
        }

        private static bool TryParsePingResponse(string line, out long id)
        {
            return MultiplayerProtocolCodec.TryParsePingResponse(line, out id);
        }
    }
}




