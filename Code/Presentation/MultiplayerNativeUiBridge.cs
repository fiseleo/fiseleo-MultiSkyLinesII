using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Colossal.UI.Binding;
using Game;
using Game.SceneFlow;
using UnityEngine;

namespace MultiSkyLineII
{
    public sealed class MultiplayerNativeUiBridge : MonoBehaviour
    {
        private const string Group = "multisky";

        private MultiplayerNetworkService _networkService;
        private readonly List<IBinding> _bindings = new List<IBinding>();
        private ValueBinding<bool> _visibleBinding;
        private ValueBinding<string> _payloadBinding;
        private bool _visible;
        public static bool IsHudVisible { get; private set; }
        private bool _bindingsRegistered;
        private string _lastPayload = "{}";
        private string _uiMessage;
        private DateTime _uiMessageUntilUtc;
        private DateTime _nextLocalStateCaptureUtc;
        private DateTime _nextPayloadRefreshUtc;
        private DateTime _uiHandshakeDeadlineUtc;
        private bool _uiHandshakeReceived;
        private bool _uiHandshakeTimeoutLogged;
        private DateTime _nextUiPulseLogUtc;
        private int _uiReadySinceLastLog;
        private int _uiPingSinceLastLog;
        private string _lastUiPingText = "<none>";
        private DateTime _deferCaptureUntilUtc;
        private bool _cachedInGameplay;
        private DateTime _nextGameplayCheckUtc;
        private long _perfSeq;
        private bool _inputErrorLogged;

        public void Initialize(MultiplayerNetworkService networkService)
        {
            _networkService = networkService;
            ModDiagnostics.Write("NativeUiBridge.Initialize called.");
            _uiHandshakeDeadlineUtc = DateTime.UtcNow.AddSeconds(25);
            RegisterBindings();
            PublishSnapshot(force: true);
        }

        private void Update()
        {
            if (_networkService == null)
                return;

            if (!_bindingsRegistered)
            {
                RegisterBindings();
            }

            if (_networkService.TryDequeueRemoteNotice(out var remoteNotice))
            {
                SetUiMessage(remoteNotice);
                PublishSnapshot(force: true);
            }

            var nowForGameplay = DateTime.UtcNow;
            if (nowForGameplay >= _nextGameplayCheckUtc)
            {
                _cachedInGameplay = MultiplayerResourceReader.HasActiveCity();
                _nextGameplayCheckUtc = nowForGameplay.AddMilliseconds(250);
            }

            var inGameplay = _cachedInGameplay;
            var toggledThisFrame = false;
            if (!inGameplay && _visible)
            {
                SetVisible(false, inGameplay);
                toggledThisFrame = true;
            }
            else if (inGameplay && IsToggleKeyDown())
            {
                ModDiagnostics.Write($"NativeUiBridge F8 detected (inGameplay=1, currentVisible={_visible})");
                SetVisible(!_visible, inGameplay);
                toggledThisFrame = true;
            }

            if (!toggledThisFrame && DateTime.UtcNow >= _nextLocalStateCaptureUtc)
            {
                var now = DateTime.UtcNow;
                if (now < _deferCaptureUntilUtc)
                {
                    _nextLocalStateCaptureUtc = _deferCaptureUntilUtc;
                }
                else
                {
                    var captureSw = Stopwatch.StartNew();
                    _networkService.CaptureLocalStateOnMainThread();
                    captureSw.Stop();
                    LogPerf("CaptureLocalStateOnMainThread", captureSw.ElapsedMilliseconds, _visible ? "visible=1" : "visible=0", 10);
                    var fastMode = _networkService.IsLiveStreaming || _networkService.IsVisitingRemoteCity;
                    _nextLocalStateCaptureUtc = now.AddMilliseconds(fastMode ? 250 : (_visible ? 900 : 2200));
                }
            }

            if (DateTime.UtcNow >= _nextPayloadRefreshUtc)
            {
                PublishSnapshot(force: false);
                var fastUi = _networkService.IsLiveStreaming || _networkService.IsVisitingRemoteCity;
                _nextPayloadRefreshUtc = DateTime.UtcNow.AddMilliseconds(fastUi ? 280 : (_visible ? 650 : 1400));
            }

            if (!_uiHandshakeReceived && !_uiHandshakeTimeoutLogged && DateTime.UtcNow >= _uiHandshakeDeadlineUtc)
            {
                _uiHandshakeTimeoutLogged = true;
                ModDiagnostics.Write("NativeUiBridge warning: UI handshake was not received within timeout. JS UI module likely not mounted by game.");
            }
        }

        private bool IsToggleKeyDown()
        {
            try
            {
                return Input.GetKeyDown(KeyCode.F8);
            }
            catch (Exception e)
            {
                if (!_inputErrorLogged)
                {
                    _inputErrorLogged = true;
                    ModDiagnostics.Warn($"Legacy Input.GetKeyDown(F8) unavailable: {e.Message}. Use the MS2 HUD button instead.");
                }
                return false;
            }
        }

        private void RegisterBindings()
        {
            if (_bindingsRegistered)
                return;

            try
            {
                var bindingStore = GameManager.instance?.userInterface?.bindings;
                if (bindingStore == null)
                    return;

                _visibleBinding = new ValueBinding<bool>(Group, "visible", initialValue: false);
                _payloadBinding = new ValueBinding<string>(Group, "payload", "{}", ValueWriters.Nullable(new StringWriter()));

                AddBinding(_visibleBinding);
                AddBinding(_payloadBinding);
                AddBinding(new TriggerBinding<bool>(Group, "setVisible", SetVisible));
                AddBinding(new TriggerBinding(Group, "toggleVisible", ToggleVisible));
                AddBinding(new TriggerBinding<string>(Group, "propose", ProposeContractPacked));
                AddBinding(new TriggerBinding<string>(Group, "respond", RespondProposalPacked));
                AddBinding(new TriggerBinding<string>(Group, "cancel", CancelContract));
                AddBinding(new TriggerBinding(Group, "clearLogs", ClearLogs));
                AddBinding(new TriggerBinding(Group, "uiReady", UiReady));
                AddBinding(new TriggerBinding<string>(Group, "uiPing", UiPing));
                AddBinding(new TriggerBinding(Group, "copyLanEndpoint", CopyLanEndpoint));
                AddBinding(new TriggerBinding<string>(Group, "sendChat", SendChat));
                AddBinding(new TriggerBinding<string>(Group, "requestSnapshot", RequestSnapshot));
                AddBinding(new TriggerBinding(Group, "clearSnapshot", ClearSnapshot));
                AddBinding(new TriggerBinding<string>(Group, "requestVisit", RequestVisit));
                AddBinding(new TriggerBinding(Group, "loadVisitedCity", LoadVisitedCity));
                AddBinding(new TriggerBinding(Group, "toggleRoadBridge", ToggleRoadBridge));
                AddBinding(new TriggerBinding(Group, "sendRoadConvoy", SendRoadConvoy));
                AddBinding(new TriggerBinding<string>(Group, "toggleLiveStream", ToggleLiveStream));
                AddBinding(new TriggerBinding(Group, "toggleFollowHost", ToggleFollowHost));
                AddBinding(new TriggerBinding(Group, "jumpToHostCamera", JumpToHostCamera));
                AddBinding(new TriggerBinding(Group, "returnToOwnCity", ReturnToOwnCity));
                AddBinding(new TriggerBinding(Group, "copyPublicEndpoint", CopyPublicEndpoint));
                AddBinding(new TriggerBinding(Group, "toggleCoopBuild", ToggleCoopBuild));
                AddBinding(new TriggerBinding(Group, "sendMapPing", SendMapPing));
                AddBinding(new TriggerBinding(Group, "jumpToMapPing", JumpToMapPing));
                AddBinding(new TriggerBinding(Group, "refreshMods", RefreshMods));
                AddBinding(new TriggerBinding(Group, "syncHostMods", SyncHostMods));
                AddBinding(new TriggerBinding<string>(Group, "openModDetail", OpenModDetail));
                AddBinding(new TriggerBinding(Group, "copyModList", CopyModList));
                _bindingsRegistered = true;
                ModDiagnostics.Write("NativeUiBridge bindings registered.");
                _visibleBinding?.Update(_visible);
                PublishSnapshot(force: true);
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"Failed to register native UI bindings: {e.Message}");
                ModDiagnostics.Write($"NativeUiBridge bindings registration failed: {e}");
            }
        }

        private void AddBinding(IBinding binding)
        {
            var bindingStore = GameManager.instance?.userInterface?.bindings;
            if (bindingStore == null)
                return;
            bindingStore.AddBinding(binding);
            _bindings.Add(binding);
        }

        private void ToggleVisible()
        {
            ModDiagnostics.Write($"NativeUiBridge ToggleVisible requested (cachedInGameplay={_cachedInGameplay}, currentVisible={_visible})");
            SetVisible(!_visible, _cachedInGameplay);
        }

        private void SetVisible(bool visible)
        {
            SetVisible(visible, MultiplayerResourceReader.HasActiveCity());
        }

        private void SetVisible(bool visible, bool inGameplay)
        {
            var setVisibleSw = Stopwatch.StartNew();
            ModDiagnostics.Write($"NativeUiBridge SetVisible request visible={visible} inGameplay={inGameplay} current={_visible}");
            var next = visible && inGameplay;
            if (_visible == next)
            {
                ModDiagnostics.Write("NativeUiBridge SetVisible noop (state unchanged).");
                return;
            }

            _visible = next;
            IsHudVisible = next;
            var bindingSw = Stopwatch.StartNew();
            _visibleBinding?.Update(_visible);
            bindingSw.Stop();
            LogPerf("visibleBinding.Update", bindingSw.ElapsedMilliseconds, _visible ? "to=1" : "to=0", 5);
            if (_visible)
            {
                // Open instantly, then do heavy world sampling shortly after.
                _deferCaptureUntilUtc = DateTime.UtcNow.AddMilliseconds(800);
                _nextPayloadRefreshUtc = DateTime.UtcNow.AddMilliseconds(650);
                _nextLocalStateCaptureUtc = _deferCaptureUntilUtc;
            }

            // When opening, skip immediate payload build to keep the toggle frame smooth.
            if (!_visible)
            {
                PublishSnapshot(force: false);
            }

            setVisibleSw.Stop();
            LogPerf("SetVisible", setVisibleSw.ElapsedMilliseconds, $"inGameplay={(inGameplay ? 1 : 0)} to={(_visible ? 1 : 0)}", 5);
            ModDiagnostics.Write($"NativeUiBridge SetVisible done -> {_visible} in {setVisibleSw.ElapsedMilliseconds}ms");
        }

        private void ProposeContractPacked(string packed)
        {
            if (string.IsNullOrWhiteSpace(packed))
                return;

            var parts = packed.Split('|');
            if (parts.Length < 5)
                return;

            if (!int.TryParse(parts[2], out var resource))
                resource = 0;
            if (!int.TryParse(parts[3], out var unitsPerTick))
                unitsPerTick = 1;
            if (!int.TryParse(parts[4], out var pricePerTick))
                pricePerTick = 1;

            ProposeContract(parts[0], parts[1], resource, unitsPerTick, pricePerTick);
        }

        private void ProposeContract(string sellerPlayer, string buyerPlayer, int resource, int unitsPerTick, int pricePerTick)
        {
            if (_networkService == null)
                return;

            var ok = _networkService.TryProposeContract(
                sellerPlayer,
                buyerPlayer,
                (MultiplayerContractResource)Mathf.Clamp(resource, 0, 3),
                Mathf.Max(1, unitsPerTick),
                Mathf.Max(1, pricePerTick),
                out var error);

            var locale = LocalizationCatalog.NormalizeLocale(Mod.CurrentLocale);
            SetUiMessage(ok
                ? L(locale, "msg.offer_sent", "Offer sent.")
                : $"{L(locale, "msg.error_prefix", "Error:")} {error}");
            PublishSnapshot(force: true);
        }

        private void RespondProposalPacked(string packed)
        {
            if (string.IsNullOrWhiteSpace(packed))
                return;

            var parts = packed.Split('|');
            if (parts.Length < 2)
                return;

            var id = parts[0];
            var accept = string.Equals(parts[1], "1", StringComparison.Ordinal) ||
                         string.Equals(parts[1], "true", StringComparison.OrdinalIgnoreCase);
            RespondProposal(id, accept);
        }

        private void RespondProposal(string id, bool accept)
        {
            if (_networkService == null)
                return;

            var ok = _networkService.TryRespondToProposal(id, accept, out var error);
            var locale = LocalizationCatalog.NormalizeLocale(Mod.CurrentLocale);
            if (!ok)
            {
                SetUiMessage($"{L(locale, "msg.error_prefix", "Error:")} {error}");
            }
            else if (accept)
            {
                SetUiMessage(L(locale, "msg.proposal_accepted", "Proposal accepted."));
            }
            else
            {
                SetUiMessage(L(locale, "msg.proposal_rejected", "Proposal rejected / withdrawn."));
            }
            PublishSnapshot(force: true);
        }

        private void CancelContract(string id)
        {
            if (_networkService == null)
                return;

            var ok = _networkService.TryCancelContract(id, out var error);
            var locale = LocalizationCatalog.NormalizeLocale(Mod.CurrentLocale);
            SetUiMessage(ok
                ? L(locale, "msg.contract_cancelled", "Contract cancelled.")
                : $"{L(locale, "msg.error_prefix", "Error:")} {error}");
            PublishSnapshot(force: true);
        }

        private void ClearLogs()
        {
            _networkService?.ClearDebugLog();
            PublishSnapshot(force: true);
        }

        private void CopyLanEndpoint()
        {
            if (_networkService == null)
                return;

            var endpoint = _networkService.LocalLanEndpoint;
            try
            {
                GUIUtility.systemCopyBuffer = endpoint;
                var locale = LocalizationCatalog.NormalizeLocale(Mod.CurrentLocale);
                SetUiMessage($"{L(locale, "ui.copied_ip", "Copied:")} {endpoint}");
            }
            catch (Exception e)
            {
                SetUiMessage($"Copy failed: {e.Message}");
            }
            PublishSnapshot(force: true);
        }

        private void SendChat(string text)
        {
            _networkService?.SendChatMessage(text);
            PublishSnapshot(force: true);
        }

        private void RequestSnapshot(string targetPlayer)
        {
            _networkService?.RequestCitySnapshot(targetPlayer);
            PublishSnapshot(force: true);
        }

        private void ClearSnapshot()
        {
            _networkService?.ClearSnapshot();
            PublishSnapshot(force: true);
        }

        private void RequestVisit(string targetPlayer)
        {
            _networkService?.RequestCityVisit(targetPlayer);
            PublishSnapshot(force: true);
        }

        private void LoadVisitedCity()
        {
            if (_networkService == null)
                return;

            var saveName = _networkService.ReadyVisitSaveName;
            var readyPlayer = _networkService.ReadyVisitPlayerName;
            _ = LoadVisitedCityInternalAsync(saveName, readyPlayer);
        }

        private async System.Threading.Tasks.Task LoadVisitedCityInternalAsync(string saveName, string readyPlayer)
        {
            SetUiMessage("Backing up your city before visiting...");
            PublishSnapshot(force: true);
            var backup = await CityVisitService.BackupCurrentCityBeforeVisitAsync();
            var result = await CityVisitService.TryLoadVisitedCityAsync(saveName);
            if (!result.Ok)
            {
                SetUiMessage(result.Error ?? "Failed to load visited city.");
                PublishSnapshot(force: true);
                return;
            }

            _networkService?.BeginLiveVisitMode(readyPlayer, backup.Ok);
            SetUiMessage(backup.Ok
                ? $"Live 3D visit started: {readyPlayer} (auto-backup saved)."
                : $"Live 3D visit started: {readyPlayer}.");
            PublishSnapshot(force: true);
        }

        private void ToggleRoadBridge()
        {
            _networkService?.ToggleRoadBridge();
            PublishSnapshot(force: true);
        }

        private void SendRoadConvoy()
        {
            _networkService?.SendTestRoadConvoy();
            PublishSnapshot(force: true);
        }

        private void ToggleLiveStream(string targetPlayer)
        {
            _networkService?.ToggleLiveStream(targetPlayer);
            PublishSnapshot(force: true);
        }

        private void ToggleFollowHost()
        {
            _networkService?.ToggleFollowHostCamera();
            PublishSnapshot(force: true);
        }

        private void JumpToHostCamera()
        {
            _networkService?.RequestJumpToHostCamera();
            PublishSnapshot(force: true);
        }

        private void CopyPublicEndpoint()
        {
            if (_networkService == null)
                return;
            var endpoint = _networkService.PublicWanEndpoint;
            if (string.IsNullOrWhiteSpace(endpoint))
                return;
            try
            {
                GUIUtility.systemCopyBuffer = endpoint;
                var locale = LocalizationCatalog.NormalizeLocale(Mod.CurrentLocale);
                SetUiMessage($"{L(locale, "ui.copied_ip", "Copied:")} {endpoint}");
            }
            catch (Exception e)
            {
                SetUiMessage($"Copy failed: {e.Message}");
            }
            PublishSnapshot(force: true);
        }

        private void ToggleCoopBuild()
        {
            _networkService?.ToggleCoopBuild();
            PublishSnapshot(force: true);
        }

        private void SendMapPing()
        {
            _networkService?.RequestSendMapPing();
            PublishSnapshot(force: true);
        }

        private void JumpToMapPing()
        {
            _networkService?.RequestJumpToMapPing();
            PublishSnapshot(force: true);
        }

        private void RefreshMods()
        {
            _networkService?.RefreshLocalModsAsync();
            PublishSnapshot(force: true);
        }

        private void SyncHostMods()
        {
            _networkService?.SyncMissingHostModsAsync();
            PublishSnapshot(force: true);
        }

        private void OpenModDetail(string modId)
        {
            _networkService?.OpenModDetail(modId);
        }

        private void CopyModList()
        {
            if (_networkService == null)
                return;
            try
            {
                var text = _networkService.GetModListExportText();
                GUIUtility.systemCopyBuffer = text ?? string.Empty;
                SetUiMessage("Mod list copied to clipboard.");
            }
            catch (Exception e)
            {
                SetUiMessage($"Copy failed: {e.Message}");
            }
            PublishSnapshot(force: true);
        }

        private void ReturnToOwnCity()
        {
            if (_networkService == null)
                return;

            _ = ReturnToOwnCityInternalAsync();
        }

        private async System.Threading.Tasks.Task ReturnToOwnCityInternalAsync()
        {
            _networkService?.EndLiveVisitMode();
            SetUiMessage("Returning to your city...");
            PublishSnapshot(force: true);
            var res = await CityVisitService.TryReturnToOwnCityAsync();
            if (!res.Ok)
            {
                SetUiMessage(res.Error ?? "Backup save not found. Load your city from the menu.");
                PublishSnapshot(force: true);
            }
        }

        private void UiReady()
        {
            _uiHandshakeReceived = true;
            _uiReadySinceLastLog++;
            LogUiPulse(force: false);
        }

        private void UiPing(string message)
        {
            _lastUiPingText = string.IsNullOrWhiteSpace(message) ? "<empty>" : message.Trim();
            _uiPingSinceLastLog++;
            var force = !_lastUiPingText.Equals("module heartbeat", StringComparison.OrdinalIgnoreCase);
            LogUiPulse(force);
        }

        private void LogUiPulse(bool force)
        {
            var now = DateTime.UtcNow;
            if (!force && now < _nextUiPulseLogUtc)
                return;

            _nextUiPulseLogUtc = now.AddSeconds(20);
            ModDiagnostics.Write(
                $"NativeUiBridge UI pulse: pingCount={_uiPingSinceLastLog}, readyCount={_uiReadySinceLastLog}, lastPing={_lastUiPingText}, handshake={_uiHandshakeReceived}");
            _uiPingSinceLastLog = 0;
            _uiReadySinceLastLog = 0;
        }

        private void SetUiMessage(string message)
        {
            _uiMessage = message;
            _uiMessageUntilUtc = DateTime.UtcNow.AddSeconds(4);
        }

        private void PublishSnapshot(bool force)
        {
            if (_networkService == null)
                return;

            var publishSw = Stopwatch.StartNew();
            var buildSw = Stopwatch.StartNew();
            var payload = BuildSnapshotJson();
            buildSw.Stop();
            LogPerf("BuildSnapshotJson", buildSw.ElapsedMilliseconds, force ? "force=1" : "force=0", 8);
            if (!force && string.Equals(payload, _lastPayload, StringComparison.Ordinal))
            {
                publishSw.Stop();
                LogPerf("PublishSnapshot(skip-same)", publishSw.ElapsedMilliseconds, string.Empty, 8);
                return;
            }

            _lastPayload = payload;
            var payloadBindingSw = Stopwatch.StartNew();
            _payloadBinding?.Update(payload);
            payloadBindingSw.Stop();
            LogPerf("payloadBinding.Update", payloadBindingSw.ElapsedMilliseconds, $"len={payload.Length}", 8);
            publishSw.Stop();
            LogPerf("PublishSnapshot(total)", publishSw.ElapsedMilliseconds, force ? "force=1" : "force=0", 8);
        }

        private void LogPerf(string stage, long elapsedMs, string extra, long thresholdMs)
        {
            if (elapsedMs < thresholdMs)
                return;

            var seq = System.Threading.Interlocked.Increment(ref _perfSeq);
            if (string.IsNullOrWhiteSpace(extra))
            {
                ModDiagnostics.Write($"NativeUiBridge PERF#{seq}: {stage} {elapsedMs}ms");
                return;
            }

            ModDiagnostics.Write($"NativeUiBridge PERF#{seq}: {stage} {elapsedMs}ms ({extra})");
        }

        private string BuildSnapshotJson()
        {
            var sb = new StringBuilder(8192);
            var states = _networkService.GetConnectedStates();
            var contracts = _networkService.GetActiveContracts();
            var proposals = _networkService.GetPendingProposals();
            var logs = _networkService.GetDebugLogLines();
            var local = _networkService.GetLocalState();
            var message = DateTime.UtcNow < _uiMessageUntilUtc ? _uiMessage : string.Empty;
            var locale = LocalizationCatalog.NormalizeLocale(Mod.CurrentLocale);

            sb.Append('{');
            AppendProp(sb, "version", Mod.DisplayVersion); sb.Append(',');
            AppendProp(sb, "mode", _networkService.IsHost ? "Host" : "Client"); sb.Append(',');
            AppendProp(sb, "destination", _networkService.DestinationEndpoint); sb.Append(',');
            AppendProp(sb, "localName", local.Name); sb.Append(',');
            AppendProp(sb, "message", message); sb.Append(',');
            AppendProp(sb, "uiLocale", locale); sb.Append(',');
            sb.Append("\"contractsEnabled\":true,");
            AppendProp(sb, "contractsEnabledDebug", "true"); sb.Append(',');
            sb.Append("\"networkEnabled\":").Append(_networkService.IsNetworkEnabled ? "true" : "false").Append(',');
            AppendProp(sb, "lanEndpoint", _networkService.LocalLanEndpoint); sb.Append(',');
            sb.Append("\"passwordProtected\":").Append(_networkService.IsPasswordProtected ? "true" : "false").Append(',');
            AppendProp(sb, "connectedPeers", _networkService.ConnectedPeerCount); sb.Append(',');
            sb.Append("\"clientConnected\":").Append(_networkService.IsClientConnected ? "true" : "false").Append(',');
            AppendProp(sb, "appliedElec", MultiplayerUtilityTransferSystem.AppliedElectricity); sb.Append(',');
            AppendProp(sb, "appliedWater", MultiplayerUtilityTransferSystem.AppliedWater); sb.Append(',');
            AppendProp(sb, "appliedSewage", MultiplayerUtilityTransferSystem.AppliedSewage); sb.Append(',');
            AppendProp(sb, "appliedGarbage", MultiplayerUtilityTransferSystem.AppliedGarbage); sb.Append(',');
            AppendProp(sb, "exchangeHubCount", MultiplayerUtilityTransferSystem.ExchangeHubCount); sb.Append(',');
            AppendUiStrings(sb, locale); sb.Append(',');
            sb.Append("\"visible\":").Append(_visible ? "true" : "false").Append(',');
            sb.Append("\"states\":[");
            for (var i = 0; i < states.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendState(sb, states[i]);
            }
            sb.Append("],");
            sb.Append("\"contracts\":[");
            for (var i = 0; i < contracts.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var c = contracts[i];
                sb.Append('{');
                AppendProp(sb, "id", c.Id); sb.Append(',');
                AppendProp(sb, "seller", c.SellerPlayer); sb.Append(',');
                AppendProp(sb, "buyer", c.BuyerPlayer); sb.Append(',');
                AppendProp(sb, "resource", (int)c.Resource); sb.Append(',');
                AppendProp(sb, "unitsPerTick", c.UnitsPerTick); sb.Append(',');
                AppendProp(sb, "effectiveUnitsPerTick", c.EffectiveUnitsPerTick); sb.Append(',');
                AppendProp(sb, "pricePerTick", c.PricePerTick);
                sb.Append('}');
            }
            sb.Append("],");
            sb.Append("\"proposals\":[");
            for (var i = 0; i < proposals.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var p = proposals[i];
                var ageSeconds = Math.Max(0, (int)(DateTime.UtcNow - p.CreatedUtc).TotalSeconds);
                sb.Append('{');
                AppendProp(sb, "id", p.Id); sb.Append(',');
                AppendProp(sb, "seller", p.SellerPlayer); sb.Append(',');
                AppendProp(sb, "buyer", p.BuyerPlayer); sb.Append(',');
                AppendProp(sb, "resource", (int)p.Resource); sb.Append(',');
                AppendProp(sb, "unitsPerTick", p.UnitsPerTick); sb.Append(',');
                AppendProp(sb, "pricePerTick", p.PricePerTick); sb.Append(',');
                AppendProp(sb, "ageSeconds", ageSeconds);
                sb.Append('}');
            }
            sb.Append("],");
            sb.Append("\"logs\":[");
            var start = Math.Max(0, logs.Count - 20);
            for (var i = start; i < logs.Count; i++)
            {
                if (i > start) sb.Append(',');
                AppendString(sb, logs[i]);
            }
            sb.Append("],");
            var chat = _networkService.GetChatMessages();
            sb.Append("\"chat\":[");
            var chatStart = Math.Max(0, chat.Count - 40);
            for (var i = chatStart; i < chat.Count; i++)
            {
                if (i > chatStart) sb.Append(',');
                var entry = chat[i];
                sb.Append('{');
                AppendProp(sb, "time", entry.Timestamp); sb.Append(',');
                AppendProp(sb, "sender", entry.Sender); sb.Append(',');
                AppendProp(sb, "text", entry.Message); sb.Append(',');
                sb.Append("\"isSystem\":").Append(entry.IsSystem ? "true" : "false");
                sb.Append('}');
            }
            sb.Append("],");
            var snap = _networkService.GetLatestSnapshot();
            sb.Append("\"snapshot\":{");
            AppendProp(sb, "seq", snap.Seq); sb.Append(',');
            AppendProp(sb, "player", snap.Player ?? string.Empty); sb.Append(',');
            AppendProp(sb, "time", snap.Time ?? string.Empty); sb.Append(',');
            sb.Append("\"liveStreaming\":").Append(_networkService.IsLiveStreaming ? "true" : "false").Append(',');
            AppendProp(sb, "dataUrl", string.IsNullOrEmpty(snap.Base64Jpeg) ? string.Empty : "data:image/jpeg;base64," + snap.Base64Jpeg);
            sb.Append("},");
            sb.Append("\"roadBridge\":{");
            sb.Append("\"enabled\":").Append(CrossCityRoadBridgeSystem.BridgeEnabled ? "true" : "false").Append(',');
            sb.Append("\"hasBorder\":").Append(CrossCityRoadBridgeSystem.HasRoadBorder ? "true" : "false").Append(',');
            AppendProp(sb, "borderCount", CrossCityRoadBridgeSystem.DetectedRoadBorderCount); sb.Append(',');
            AppendProp(sb, "partners", CrossCityRoadBridgeSystem.ActivePartnerSummary ?? string.Empty); sb.Append(',');
            AppendProp(sb, "carsSent", CrossCityRoadBridgeSystem.TotalCarsSent); sb.Append(',');
            AppendProp(sb, "trucksSent", CrossCityRoadBridgeSystem.TotalTrucksSent); sb.Append(',');
            AppendProp(sb, "carsReceived", CrossCityRoadBridgeSystem.TotalCarsReceived); sb.Append(',');
            AppendProp(sb, "trucksReceived", CrossCityRoadBridgeSystem.TotalTrucksReceived); sb.Append(',');
            sb.Append("\"hasTrain\":").Append(CrossCityRoadBridgeSystem.HasTrainBorder ? "true" : "false").Append(',');
            sb.Append("\"hasShip\":").Append(CrossCityRoadBridgeSystem.HasShipBorder ? "true" : "false").Append(',');
            sb.Append("\"hasAir\":").Append(CrossCityRoadBridgeSystem.HasAirBorder ? "true" : "false").Append(',');
            AppendProp(sb, "trainsExchanged", CrossCityRoadBridgeSystem.TotalTrainsExchanged); sb.Append(',');
            AppendProp(sb, "shipsExchanged", CrossCityRoadBridgeSystem.TotalShipsExchanged); sb.Append(',');
            AppendProp(sb, "planesExchanged", CrossCityRoadBridgeSystem.TotalPlanesExchanged); sb.Append(',');
            AppendProp(sb, "tradeIncome", CrossCityRoadBridgeSystem.TotalTradeIncome);
            sb.Append("},");
            sb.Append("\"upnp\":{");
            AppendProp(sb, "status", _networkService.UpnpStatus ?? "Idle"); sb.Append(',');
            AppendProp(sb, "publicEndpoint", _networkService.PublicWanEndpoint ?? string.Empty);
            sb.Append("},");
            sb.Append("\"liveVisit\":{");
            sb.Append("\"active\":").Append(_networkService.IsVisitingRemoteCity ? "true" : "false").Append(',');
            sb.Append("\"hasVisitors\":").Append(_networkService.HasActiveVisitors ? "true" : "false").Append(',');
            AppendProp(sb, "hostPlayer", _networkService.VisitingHostPlayer ?? string.Empty); sb.Append(',');
            sb.Append("\"hasReturnBackup\":").Append(_networkService.HasReturnBackup ? "true" : "false").Append(',');
            sb.Append("\"followHost\":").Append(RealTimeVisitOverlaySystem.FollowHostCamera ? "true" : "false").Append(',');
            sb.Append("\"hasHostCamera\":").Append(RealTimeVisitOverlaySystem.HasHostCamera ? "true" : "false").Append(',');
            sb.Append("\"coopEnabled\":").Append(_networkService.IsCoopBuildEnabled ? "true" : "false").Append(',');
            sb.Append("\"hasActivePing\":").Append(RealTimeVisitOverlaySystem.HasActivePing ? "true" : "false").Append(',');
            AppendProp(sb, "activePingLabel", RealTimeVisitOverlaySystem.ActivePingLabel ?? string.Empty); sb.Append(',');
            AppendProp(sb, "activePingSender", RealTimeVisitOverlaySystem.ActivePingSender ?? string.Empty); sb.Append(',');
            AppendProp(sb, "objAdded", RealTimeCityVisitSystem.SyncedObjectsAdded); sb.Append(',');
            AppendProp(sb, "netAdded", RealTimeCityVisitSystem.SyncedNetsAdded); sb.Append(',');
            AppendProp(sb, "zonesUpdated", RealTimeCityVisitSystem.SyncedZonesUpdated); sb.Append(',');
            AppendProp(sb, "deleted", RealTimeCityVisitSystem.SyncedDeletions);
            sb.Append("},");
            var modReport = _networkService.GetModSyncReport();
            var hostMods = _networkService.GetHostModListSnapshot();
            var localMods = _networkService.GetLocalModListSnapshot();
            sb.Append("\"modSync\":{");
            sb.Append("\"synced\":").Append(modReport.IsSynced ? "true" : "false").Append(',');
            AppendProp(sb, "localCount", localMods.Count); sb.Append(',');
            AppendProp(sb, "hostCount", hostMods.Count); sb.Append(',');
            AppendProp(sb, "matchedCount", modReport.MatchedCount); sb.Append(',');
            AppendProp(sb, "missingCount", modReport.MissingOnLocal.Count); sb.Append(',');
            AppendProp(sb, "extraCount", modReport.ExtraOnLocal.Count); sb.Append(',');
            AppendProp(sb, "mismatchCount", modReport.VersionMismatches.Count); sb.Append(',');
            AppendProp(sb, "syncStatus", _networkService.ModSyncStatus ?? string.Empty); sb.Append(',');
            sb.Append("\"missing\":[");
            for (var i = 0; i < modReport.MissingOnLocal.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var m = modReport.MissingOnLocal[i];
                sb.Append('{');
                AppendProp(sb, "id", m.Id); sb.Append(',');
                AppendProp(sb, "name", m.Name); sb.Append(',');
                AppendProp(sb, "version", m.Version); sb.Append(',');
                sb.Append("\"isLocal\":").Append(m.IsLocal ? "true" : "false");
                sb.Append('}');
            }
            sb.Append("],\"mismatches\":[");
            for (var i = 0; i < modReport.VersionMismatches.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendString(sb, modReport.VersionMismatches[i]);
            }
            sb.Append("],\"hostMods\":[");
            var modLimit = Math.Min(hostMods.Count, 80);
            for (var i = 0; i < modLimit; i++)
            {
                if (i > 0) sb.Append(',');
                var m = hostMods[i];
                sb.Append('{');
                AppendProp(sb, "id", m.Id); sb.Append(',');
                AppendProp(sb, "name", m.Name); sb.Append(',');
                AppendProp(sb, "version", m.Version); sb.Append(',');
                sb.Append("\"isLocal\":").Append(m.IsLocal ? "true" : "false");
                sb.Append('}');
            }
            sb.Append("]},");
            sb.Append("\"visit\":{");
            AppendProp(sb, "status", _networkService.VisitStatusText ?? string.Empty); sb.Append(',');
            AppendProp(sb, "progress", _networkService.VisitProgressPercent); sb.Append(',');
            AppendProp(sb, "readySaveName", _networkService.ReadyVisitSaveName ?? string.Empty); sb.Append(',');
            AppendProp(sb, "readyPlayer", _networkService.ReadyVisitPlayerName ?? string.Empty);
            sb.Append('}');
            sb.Append('}');
            return sb.ToString();
        }

        private static void AppendUiStrings(StringBuilder sb, string locale)
        {
            sb.Append("\"ui\":{");
            AppendProp(sb, "title", L(locale, "ui.title", "MultiSkyLines II")); sb.Append(',');
            AppendProp(sb, "close", L(locale, "ui.close", "Close")); sb.Append(',');
            AppendProp(sb, "tab_overview", L(locale, "ui.tab_overview", "Players")); sb.Append(',');
            AppendProp(sb, "tab_contracts", L(locale, "ui.tab_contracts", "Contracts")); sb.Append(',');
            AppendProp(sb, "warning_title", L(locale, "ui.warning_title", "Transfer Status")); sb.Append(',');
            AppendProp(sb, "contracts_info", L(locale, "ui.contracts_info", "Contracts adjust power plants / exchange hubs, water pumps, and sewage outlets every simulation tick.")); sb.Append(',');
            AppendProp(sb, "tab_debug", L(locale, "ui.tab_debug", "Debug")); sb.Append(',');
            AppendProp(sb, "tab_chat", L(locale, "ui.tab_chat", "Chat")); sb.Append(',');
            AppendProp(sb, "send", L(locale, "ui.send", "Send")); sb.Append(',');
            AppendProp(sb, "chat_placeholder", L(locale, "ui.chat_placeholder", "Type a message...")); sb.Append(',');
            AppendProp(sb, "no_chat", L(locale, "ui.no_chat", "No messages yet.")); sb.Append(',');
            AppendProp(sb, "copy_ip", L(locale, "ui.copy_ip", "Copy IP")); sb.Append(',');
            AppendProp(sb, "copied_ip", L(locale, "ui.copied_ip", "Copied:")); sb.Append(',');
            AppendProp(sb, "password_protected", L(locale, "ui.password_protected", "PWD")); sb.Append(',');
            AppendProp(sb, "view_city", L(locale, "ui.view_city", "View City")); sb.Append(',');
            AppendProp(sb, "visit_city", L(locale, "ui.visit_city", "Visit 3D City")); sb.Append(',');
            AppendProp(sb, "refresh_snapshot", L(locale, "ui.refresh_snapshot", "Refresh")); sb.Append(',');
            AppendProp(sb, "snapshot_title", L(locale, "ui.snapshot_title", "Live City View")); sb.Append(',');
            AppendProp(sb, "visit_ready", L(locale, "ui.visit_ready", "City ready to visit:")); sb.Append(',');
            AppendProp(sb, "load_visited_city", L(locale, "ui.load_visited_city", "Load Visited City")); sb.Append(',');
            AppendProp(sb, "visit_save_warning", L(locale, "ui.visit_save_warning", "Tip: Save your own city first before loading a friend's city.")); sb.Append(',');
            AppendProp(sb, "visit_backup_info", L(locale, "ui.visit_backup_info", "Auto-backs up your city and enables real-time live building, road, and camera sync.")); sb.Append(',');
            AppendProp(sb, "enter_live_visit", L(locale, "ui.enter_live_visit", "Enter Live 3D Visit")); sb.Append(',');
            AppendProp(sb, "border_road", L(locale, "ui.border_road", "Road")); sb.Append(',');
            AppendProp(sb, "road_bridge_title", L(locale, "ui.road_bridge_title", "Cross-City Road Link")); sb.Append(',');
            AppendProp(sb, "road_bridge_on", L(locale, "ui.road_bridge_on", "Road Bridge: ON")); sb.Append(',');
            AppendProp(sb, "road_bridge_off", L(locale, "ui.road_bridge_off", "Road Bridge: OFF")); sb.Append(',');
            AppendProp(sb, "road_convoy", L(locale, "ui.road_convoy", "Send Test Convoy")); sb.Append(',');
            AppendProp(sb, "road_sent", L(locale, "ui.road_sent", "Sent")); sb.Append(',');
            AppendProp(sb, "road_received", L(locale, "ui.road_received", "Arrived")); sb.Append(',');
            AppendProp(sb, "road_no_partner", L(locale, "ui.road_no_partner", "Waiting for partner city with highway border...")); sb.Append(',');
            AppendProp(sb, "live_stream_on", L(locale, "ui.live_stream_on", "Live Stream: ON")); sb.Append(',');
            AppendProp(sb, "live_stream_off", L(locale, "ui.live_stream_off", "Live Stream: OFF")); sb.Append(',');
            AppendProp(sb, "live_visit_title", L(locale, "ui.live_visit_title", "LIVE 3D VISIT")); sb.Append(',');
            AppendProp(sb, "live_visit_synced", L(locale, "ui.live_visit_synced", "Live Sync")); sb.Append(',');
            AppendProp(sb, "follow_host_on", L(locale, "ui.follow_host_on", "Follow Host: ON")); sb.Append(',');
            AppendProp(sb, "follow_host_off", L(locale, "ui.follow_host_off", "Follow Host: OFF")); sb.Append(',');
            AppendProp(sb, "jump_host", L(locale, "ui.jump_host", "Jump to Host")); sb.Append(',');
            AppendProp(sb, "return_own_city", L(locale, "ui.return_own_city", "Return to My City")); sb.Append(',');
            AppendProp(sb, "tab_mods", L(locale, "ui.tab_mods", "Mods")); sb.Append(',');
            AppendProp(sb, "copy_public_ip", L(locale, "ui.copy_public_ip", "Copy WAN")); sb.Append(',');
            AppendProp(sb, "upnp_label", L(locale, "ui.upnp_label", "UPnP")); sb.Append(',');
            AppendProp(sb, "border_train", L(locale, "ui.border_train", "Train")); sb.Append(',');
            AppendProp(sb, "border_ship", L(locale, "ui.border_ship", "Ship")); sb.Append(',');
            AppendProp(sb, "border_air", L(locale, "ui.border_air", "Air")); sb.Append(',');
            AppendProp(sb, "trade_income", L(locale, "ui.trade_income", "Trade")); sb.Append(',');
            AppendProp(sb, "coop_build_on", L(locale, "ui.coop_build_on", "Co-op Build: ON")); sb.Append(',');
            AppendProp(sb, "coop_build_off", L(locale, "ui.coop_build_off", "Co-op Build: OFF")); sb.Append(',');
            AppendProp(sb, "send_ping", L(locale, "ui.send_ping", "3D Ping")); sb.Append(',');
            AppendProp(sb, "jump_ping", L(locale, "ui.jump_ping", "Go to Ping")); sb.Append(',');
            AppendProp(sb, "mods_ok", L(locale, "ui.mods_ok", "Mods OK")); sb.Append(',');
            AppendProp(sb, "mods_missing", L(locale, "ui.mods_missing", "missing")); sb.Append(',');
            AppendProp(sb, "mods_sync_btn", L(locale, "ui.mods_sync_btn", "Sync Missing Mods")); sb.Append(',');
            AppendProp(sb, "mods_refresh", L(locale, "ui.mods_refresh", "Refresh")); sb.Append(',');
            AppendProp(sb, "mods_copy", L(locale, "ui.mods_copy", "Copy List")); sb.Append(',');
            AppendProp(sb, "mods_open_pdx", L(locale, "ui.mods_open_pdx", "Open PDX")); sb.Append(',');
            AppendProp(sb, "mods_title", L(locale, "ui.mods_title", "Mod Synchronization")); sb.Append(',');
            AppendProp(sb, "mods_restart_hint", L(locale, "ui.mods_restart_hint", "After subscribing missing mods, restart CS2 once downloads complete.")); sb.Append(',');
            AppendProp(sb, "mods_none", L(locale, "ui.mods_none", "No mod list received yet.")); sb.Append(',');
            AppendProp(sb, "session", L(locale, "ui.session", "Session")); sb.Append(',');
            AppendProp(sb, "local", L(locale, "ui.local", "Local")); sb.Append(',');
            AppendProp(sb, "population", L(locale, "ui.population", "Population")); sb.Append(',');
            AppendProp(sb, "ping", L(locale, "ui.ping", "Ping")); sb.Append(',');
            AppendProp(sb, "paused", L(locale, "ui.paused", "Paused")); sb.Append(',');
            AppendProp(sb, "status_disabled", L(locale, "ui.status_disabled", "Network disabled (enable in Options -> MS2)")); sb.Append(',');
            AppendProp(sb, "status_host_listening", L(locale, "ui.status_host_listening", "Hosting")); sb.Append(',');
            AppendProp(sb, "status_client_connected", L(locale, "ui.status_client_connected", "Connected")); sb.Append(',');
            AppendProp(sb, "status_client_connecting", L(locale, "ui.status_client_connecting", "Connecting...")); sb.Append(',');
            AppendProp(sb, "peers_count", L(locale, "ui.peers_count", "Peers")); sb.Append(',');
            AppendProp(sb, "transfer_status_title", L(locale, "ui.transfer_status_title", "Active ECS Transfers")); sb.Append(',');
            AppendProp(sb, "exchange_hubs", L(locale, "ui.exchange_hubs", "Exchange Hubs")); sb.Append(',');
            AppendProp(sb, "border_connections", L(locale, "ui.border_connections", "Borders")); sb.Append(',');
            AppendProp(sb, "target_buyer", L(locale, "ui.target_buyer", "Target")); sb.Append(',');
            AppendProp(sb, "target_public", L(locale, "ui.target_public", "PUBLIC (Any player)")); sb.Append(',');
            AppendProp(sb, "change_target", L(locale, "ui.change_target", "Change target")); sb.Append(',');
            AppendProp(sb, "resource_label", L(locale, "ui.resource_label", "Resource")); sb.Append(',');
            AppendProp(sb, "max_sellable", L(locale, "ui.max_sellable", "Max sellable")); sb.Append(',');
            AppendProp(sb, "quantity_label", L(locale, "ui.quantity_label", "Quantity")); sb.Append(',');
            AppendProp(sb, "price_label", L(locale, "ui.price_label", "Price")); sb.Append(',');
            AppendProp(sb, "withdraw", L(locale, "ui.withdraw", "Withdraw")); sb.Append(',');
            AppendProp(sb, "delivering", L(locale, "ui.delivering", "Delivering")); sb.Append(',');
            AppendProp(sb, "waiting_settlement", L(locale, "ui.waiting_settlement", "Waiting for settlement")); sb.Append(',');
            AppendProp(sb, "log_lines", L(locale, "ui.log_lines", "lines")); sb.Append(',');
            AppendProp(sb, "active_contracts", L(locale, "ui.active_contracts", "Active contracts")); sb.Append(',');
            AppendProp(sb, "pending_proposals", L(locale, "ui.pending_proposals", "Pending proposals")); sb.Append(',');
            AppendProp(sb, "none_active_contracts", L(locale, "ui.none_active_contracts", "No active contracts.")); sb.Append(',');
            AppendProp(sb, "none_pending_proposals", L(locale, "ui.none_pending_proposals", "No pending proposals.")); sb.Append(',');
            AppendProp(sb, "cancel", L(locale, "ui.cancel", "Cancel")); sb.Append(',');
            AppendProp(sb, "accept", L(locale, "ui.accept", "Accept")); sb.Append(',');
            AppendProp(sb, "reject", L(locale, "ui.reject", "Reject")); sb.Append(',');
            AppendProp(sb, "public_offer_title", L(locale, "ui.public_offer_title", "Propose a public service offer")); sb.Append(',');
            AppendProp(sb, "public_offer_desc", L(locale, "ui.public_offer_desc", "Any interested player can accept.")); sb.Append(',');
            AppendProp(sb, "change_resource", L(locale, "ui.change_resource", "Change resource")); sb.Append(',');
            AppendProp(sb, "send_offer", L(locale, "ui.send_offer", "Send offer")); sb.Append(',');
            AppendProp(sb, "clear_logs", L(locale, "ui.clear_logs", "Clear logs")); sb.Append(',');
            AppendProp(sb, "ping_bridge", L(locale, "ui.ping_bridge", "Ping bridge")); sb.Append(',');
            AppendProp(sb, "no_network_logs", L(locale, "ui.no_network_logs", "No network logs.")); sb.Append(',');
            AppendProp(sb, "col_type", L(locale, "ui.col_type", "Type")); sb.Append(',');
            AppendProp(sb, "col_production", L(locale, "ui.col_production", "Production")); sb.Append(',');
            AppendProp(sb, "col_surplus", L(locale, "ui.col_surplus", "Excess")); sb.Append(',');
            AppendProp(sb, "resource_electricity", L(locale, "ui.resource_electricity", "Electricity")); sb.Append(',');
            AppendProp(sb, "resource_water", L(locale, "ui.resource_water", "Water")); sb.Append(',');
            AppendProp(sb, "resource_sewage", L(locale, "ui.resource_sewage", "Sewage")); sb.Append(',');
            AppendProp(sb, "resource_waste", L(locale, "ui.resource_waste", "Waste")); sb.Append(',');
            AppendProp(sb, "resource_unknown", L(locale, "ui.resource_unknown", "Unknown")); sb.Append(',');
            AppendProp(sb, "reset_button_pos", L(locale, "ui.reset_button_pos", "Reset Button")); sb.Append(',');
            AppendProp(sb, "launcher_open", L(locale, "ui.launcher_open", "MS2 OPEN")); sb.Append(',');
            AppendProp(sb, "launcher_closed", L(locale, "ui.launcher_closed", "MS2"));
            sb.Append('}');
        }

        private static string L(string locale, string key, string fallback)
        {
            return LocalizationCatalog.GetText(locale, key, fallback);
        }

        private static void AppendState(StringBuilder sb, MultiplayerResourceState s)
        {
            sb.Append('{');
            AppendProp(sb, "name", s.Name); sb.Append(',');
            AppendProp(sb, "population", s.Population); sb.Append(',');
            AppendProp(sb, "money", s.Money); sb.Append(',');
            AppendProp(sb, "pingMs", s.PingMs); sb.Append(',');
            AppendProp(sb, "simSpeed", s.SimulationSpeed); sb.Append(',');
            sb.Append("\"isPaused\":").Append(s.IsPaused ? "true" : "false").Append(',');
            AppendProp(sb, "simDate", s.SimulationDateText); sb.Append(',');
            AppendProp(sb, "elecProd", s.ElectricityProduction); sb.Append(',');
            AppendProp(sb, "elecCons", s.ElectricityConsumption); sb.Append(',');
            AppendProp(sb, "elecServed", s.ElectricityFulfilledConsumption); sb.Append(',');
            AppendProp(sb, "waterCap", s.FreshWaterCapacity); sb.Append(',');
            AppendProp(sb, "waterCons", s.FreshWaterConsumption); sb.Append(',');
            AppendProp(sb, "waterServed", s.FreshWaterFulfilledConsumption); sb.Append(',');
            AppendProp(sb, "sewCap", s.SewageCapacity); sb.Append(',');
            AppendProp(sb, "sewCons", s.SewageConsumption); sb.Append(',');
            AppendProp(sb, "sewServed", s.SewageFulfilledConsumption); sb.Append(',');
            AppendProp(sb, "garbageProd", s.GarbageProduction); sb.Append(',');
            AppendProp(sb, "garbageProcCap", s.GarbageProcessingCapacity); sb.Append(',');
            AppendProp(sb, "garbageProcessed", s.GarbageProcessed); sb.Append(',');
            sb.Append("\"borderElec\":").Append(s.HasElectricityOutsideConnection ? "true" : "false").Append(',');
            sb.Append("\"borderWater\":").Append(s.HasWaterOutsideConnection ? "true" : "false").Append(',');
            sb.Append("\"borderSew\":").Append(s.HasSewageOutsideConnection ? "true" : "false").Append(',');
            sb.Append("\"borderRoad\":").Append(s.HasRoadOutsideConnection ? "true" : "false").Append(',');
            AppendProp(sb, "borderRoadCount", s.RoadOutsideConnectionCount); sb.Append(',');
            sb.Append("\"borderTrain\":").Append(s.HasTrainOutsideConnection ? "true" : "false").Append(',');
            sb.Append("\"borderShip\":").Append(s.HasShipOutsideConnection ? "true" : "false").Append(',');
            sb.Append("\"borderAir\":").Append(s.HasAirOutsideConnection ? "true" : "false").Append(',');
            AppendProp(sb, "tradeIncome", s.CrossCityTradeIncome);
            sb.Append('}');
        }

        private static void AppendProp(StringBuilder sb, string name, string value)
        {
            AppendString(sb, name);
            sb.Append(':');
            AppendString(sb, value ?? string.Empty);
        }

        private static void AppendProp(StringBuilder sb, string name, int value)
        {
            AppendString(sb, name);
            sb.Append(':').Append(value);
        }

        private static void AppendProp(StringBuilder sb, string name, long value)
        {
            AppendString(sb, name);
            sb.Append(':').Append(value);
        }

        private static void AppendString(StringBuilder sb, string value)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                for (var i = 0; i < value.Length; i++)
                {
                    var c = value[i];
                    switch (c)
                    {
                        case '\\': sb.Append("\\\\"); break;
                        case '"': sb.Append("\\\""); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 32)
                            {
                                sb.Append("\\u").Append(((int)c).ToString("x4"));
                            }
                            else
                            {
                                sb.Append(c);
                            }
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        private void OnDestroy()
        {
            try
            {
                var bindingStore = GameManager.instance?.userInterface?.bindings;
                if (bindingStore != null)
                {
                    for (var i = 0; i < _bindings.Count; i++)
                    {
                        bindingStore.RemoveBinding(_bindings[i]);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                _bindingsRegistered = false;
                _bindings.Clear();
                ModDiagnostics.Write("NativeUiBridge destroyed and bindings cleared.");
            }
        }
    }
}
