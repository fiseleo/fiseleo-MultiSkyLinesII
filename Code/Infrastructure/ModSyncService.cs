using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.PSI.Common;
using Colossal.PSI.PdxSdk;
using Game.Modding;
using Game.SceneFlow;

namespace MultiSkyLineII
{
    public sealed class ModSyncService
    {
        private readonly object _sync = new object();
        private List<MultiplayerProtocolCodec.SyncedModEntry> _localMods = new List<MultiplayerProtocolCodec.SyncedModEntry>();
        private string _syncStatus = string.Empty;

        public string SyncStatus { get { lock (_sync) return _syncStatus; } }

        internal IReadOnlyList<MultiplayerProtocolCodec.SyncedModEntry> GetCachedLocalMods()
        {
            lock (_sync)
            {
                return _localMods.ToList();
            }
        }

        internal async Task<List<MultiplayerProtocolCodec.SyncedModEntry>> CaptureLocalModsAsync()
        {
            var result = new List<MultiplayerProtocolCodec.SyncedModEntry>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var psi = GetPdxPlatform();
                if (psi != null)
                {
                    var pdxMods = await psi.GetModsInActivePlaysetAsync().ConfigureAwait(false);
                    if (pdxMods != null)
                    {
                        foreach (Colossal.PSI.Common.Mod pdxMod in pdxMods)
                        {
                            var name = pdxMod.displayName ?? pdxMod.id ?? "Unknown";
                            var ver = !string.IsNullOrWhiteSpace(pdxMod.userModVersion)
                                ? pdxMod.userModVersion
                                : (pdxMod.version ?? string.Empty);
                            result.Add(new MultiplayerProtocolCodec.SyncedModEntry
                            {
                                Id = pdxMod.id ?? string.Empty,
                                Name = name,
                                Version = ver,
                                IsLocal = false
                            });
                            seenNames.Add(name);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"ModSync PDX playset query failed: {e.Message}");
            }

            try
            {
                var manager = GameManager.instance?.modManager;
                if (manager != null)
                {
                    foreach (ModManager.ModInfo info in manager)
                    {
                        if (info == null || !info.isLoaded)
                            continue;

                        var name = !string.IsNullOrWhiteSpace(info.name) ? info.name : info.assemblyFullName;
                        if (string.IsNullOrWhiteSpace(name))
                            continue;

                        if (seenNames.Contains(name))
                            continue;

                        if (info.asset != null && !info.asset.isLocal)
                            continue;

                        var version = info.asset?.version != null ? info.asset.version.ToString() : string.Empty;
                        result.Add(new MultiplayerProtocolCodec.SyncedModEntry
                        {
                            Id = "local:" + name,
                            Name = name,
                            Version = version,
                            IsLocal = true
                        });
                        seenNames.Add(name);
                    }
                }
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"ModSync local ModManager scan failed: {e.Message}");
            }

            var sorted = result
                .OrderBy(m => m.IsLocal ? 1 : 0)
                .ThenBy(m => m.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();

            lock (_sync)
            {
                _localMods = sorted;
            }

            return sorted;
        }

        internal async Task<(bool Ok, int Count, string Message)> SubscribeAndEnableMissingModsAsync(IReadOnlyList<MultiplayerProtocolCodec.SyncedModEntry> missingMods)
        {
            if (missingMods == null || missingMods.Count == 0)
            {
                SetStatus("All host mods are already present.");
                return (true, 0, "All host mods are already present.");
            }

            var ids = missingMods
                .Where(m => !m.IsLocal && !string.IsNullOrWhiteSpace(m.Id) && int.TryParse(m.Id.Trim(), out _))
                .Select(m => m.Id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (ids.Count == 0)
            {
                var msg = "No Paradox Mods IDs available to auto-subscribe (local-only mods must be installed manually).";
                SetStatus(msg);
                return (false, 0, msg);
            }

            try
            {
                var psi = GetPdxPlatform();
                if (psi == null)
                {
                    var msg = "Paradox Mods SDK unavailable.";
                    SetStatus(msg);
                    return (false, 0, msg);
                }

                SetStatus($"Subscribing to {ids.Count} mod(s)...");
                await psi.SubscribeAll(ids).ConfigureAwait(false);

                var enabledCount = 0;
                for (var i = 0; i < ids.Count; i++)
                {
                    try
                    {
                        if (await psi.EnableModInActivePlayset(ids[i], true).ConfigureAwait(false))
                        {
                            enabledCount++;
                        }
                    }
                    catch
                    {
                    }
                }

                var doneMsg = $"Subscribed & enabled {ids.Count} mod(s) (active: {enabledCount}). Restart CS2 after downloads finish.";
                SetStatus(doneMsg);
                return (true, ids.Count, doneMsg);
            }
            catch (Exception e)
            {
                var errMsg = $"Mod sync failed: {e.Message}";
                SetStatus(errMsg);
                ModDiagnostics.Warn(errMsg);
                return (false, 0, errMsg);
            }
        }

        public void OpenModDetailInGame(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
                return;

            try
            {
                var psi = GetPdxPlatform();
                psi?.ShowModDetail(modId.Trim());
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"OpenModDetailInGame failed ({modId}): {e.Message}");
            }
        }

        private void SetStatus(string status)
        {
            lock (_sync)
            {
                _syncStatus = status ?? string.Empty;
            }
        }

        private static PdxSdkPlatform GetPdxPlatform()
        {
            return PlatformManager.instance?.GetPSI<PdxSdkPlatform>("PdxSdk");
        }
    }
}
