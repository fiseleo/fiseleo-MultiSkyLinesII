using System;
using System.Collections.Generic;

namespace MultiSkyLineII
{
    internal sealed class ModSyncReport
    {
        public int MatchedCount { get; set; }
        public List<MultiplayerProtocolCodec.SyncedModEntry> MissingOnLocal { get; } = new List<MultiplayerProtocolCodec.SyncedModEntry>();
        public List<MultiplayerProtocolCodec.SyncedModEntry> ExtraOnLocal { get; } = new List<MultiplayerProtocolCodec.SyncedModEntry>();
        public List<string> VersionMismatches { get; } = new List<string>();
        public bool IsSynced => MissingOnLocal.Count == 0 && VersionMismatches.Count == 0;
    }

    internal static class ModSyncComparer
    {
        public static ModSyncReport Compare(
            IReadOnlyList<MultiplayerProtocolCodec.SyncedModEntry> hostMods,
            IReadOnlyList<MultiplayerProtocolCodec.SyncedModEntry> localMods)
        {
            var report = new ModSyncReport();
            var hostList = hostMods ?? Array.Empty<MultiplayerProtocolCodec.SyncedModEntry>();
            var localList = localMods ?? Array.Empty<MultiplayerProtocolCodec.SyncedModEntry>();

            var localById = new Dictionary<string, MultiplayerProtocolCodec.SyncedModEntry>(StringComparer.OrdinalIgnoreCase);
            var localByName = new Dictionary<string, MultiplayerProtocolCodec.SyncedModEntry>(StringComparer.OrdinalIgnoreCase);
            var matchedLocalKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < localList.Count; i++)
            {
                var entry = localList[i];
                if (!string.IsNullOrWhiteSpace(entry.Id) && !localById.ContainsKey(entry.Id))
                {
                    localById[entry.Id] = entry;
                }
                if (!string.IsNullOrWhiteSpace(entry.Name) && !localByName.ContainsKey(entry.Name))
                {
                    localByName[entry.Name] = entry;
                }
            }

            for (var i = 0; i < hostList.Count; i++)
            {
                var hm = hostList[i];
                MultiplayerProtocolCodec.SyncedModEntry lm = default;
                var found = false;

                if (!string.IsNullOrWhiteSpace(hm.Id) && localById.TryGetValue(hm.Id, out lm))
                {
                    found = true;
                }
                else if (!string.IsNullOrWhiteSpace(hm.Name) && localByName.TryGetValue(hm.Name, out lm))
                {
                    found = true;
                }

                if (!found)
                {
                    report.MissingOnLocal.Add(hm);
                    continue;
                }

                report.MatchedCount++;
                if (!string.IsNullOrWhiteSpace(lm.Id))
                    matchedLocalKeys.Add("id:" + lm.Id);
                if (!string.IsNullOrWhiteSpace(lm.Name))
                    matchedLocalKeys.Add("name:" + lm.Name);

                var isSelf = string.Equals(hm.Id, "174115", StringComparison.OrdinalIgnoreCase) ||
                             hm.Name?.IndexOf("MultiSkyLines", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!isSelf &&
                    !string.IsNullOrWhiteSpace(hm.Version) &&
                    !string.IsNullOrWhiteSpace(lm.Version) &&
                    !string.Equals(hm.Version.Trim(), lm.Version.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    report.VersionMismatches.Add($"{hm.Name}: host v{hm.Version} vs local v{lm.Version}");
                }
            }

            for (var i = 0; i < localList.Count; i++)
            {
                var lm = localList[i];
                var byId = !string.IsNullOrWhiteSpace(lm.Id) && matchedLocalKeys.Contains("id:" + lm.Id);
                var byName = !string.IsNullOrWhiteSpace(lm.Name) && matchedLocalKeys.Contains("name:" + lm.Name);
                if (!byId && !byName)
                {
                    report.ExtraOnLocal.Add(lm);
                }
            }

            return report;
        }
    }
}
