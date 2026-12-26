using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Colossal.IO.AssetDatabase;
using Colossal.Serialization.Entities;
using Game;
using Game.Assets;
using Game.SceneFlow;
using Game.UI.Menu;
using Unity.Entities;
using UnityEngine;

namespace MultiSkyLineII
{
    public static class CityVisitService
    {
        public const long MaxVisitSaveBytes = 64L * 1024L * 1024L;
        public const int VisitChunkBytes = 48 * 1024;
        public const string ReturnBackupSaveName = "MS2_ReturnBackup";

        private static RenderTexture _cachedRt;
        private static Texture2D _cachedTex;
        private static int _cachedW;
        private static int _cachedH;

        public static void DisposeCaptureResources()
        {
            if (_cachedRt != null)
            {
                _cachedRt.Release();
                UnityEngine.Object.Destroy(_cachedRt);
                _cachedRt = null;
            }
            if (_cachedTex != null)
            {
                UnityEngine.Object.Destroy(_cachedTex);
                _cachedTex = null;
            }
            _cachedW = 0;
            _cachedH = 0;
        }

        public static bool TryCaptureCameraJpegBase64(out string base64Jpeg, out string error, int width = 640, int height = 360, int quality = 65)
        {
            base64Jpeg = null;
            error = null;

            RenderTexture prevActive = null;
            RenderTexture prevTarget = null;
            Camera cam = null;

            try
            {
                cam = Camera.main;
                if (cam == null)
                {
                    error = "Main camera unavailable.";
                    return false;
                }

                if (_cachedRt == null || _cachedTex == null || _cachedW != width || _cachedH != height)
                {
                    DisposeCaptureResources();
                    _cachedRt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                    _cachedTex = new Texture2D(width, height, TextureFormat.RGB24, false);
                    _cachedW = width;
                    _cachedH = height;
                }

                prevTarget = cam.targetTexture;
                prevActive = RenderTexture.active;

                cam.targetTexture = _cachedRt;
                cam.Render();
                RenderTexture.active = _cachedRt;
                _cachedTex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                _cachedTex.Apply();

                var jpg = ImageConversion.EncodeToJPG(_cachedTex, quality);
                if (jpg == null || jpg.Length == 0)
                {
                    error = "JPEG encoding failed.";
                    return false;
                }

                base64Jpeg = Convert.ToBase64String(jpg);
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                ModDiagnostics.Warn($"City snapshot capture failed: {e.Message}");
                return false;
            }
            finally
            {
                if (cam != null)
                {
                    cam.targetTexture = prevTarget;
                }
                RenderTexture.active = prevActive;
            }
        }

        public static async Task<(bool Ok, string Error)> BackupCurrentCityBeforeVisitAsync()
        {
            try
            {
                if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
                {
                    return (false, "Not currently inside a city.");
                }

                var world = World.DefaultGameObjectInjectionWorld;
                var menuUi = world?.GetExistingSystemManaged<MenuUISystem>();
                if (menuUi == null)
                {
                    return (false, "MenuUISystem unavailable.");
                }

                var saveInfo = menuUi.GetSaveInfo(false);
                if (saveInfo == null)
                {
                    return (false, "Could not build backup save metadata.");
                }

                var db = AssetDatabase.user;
                if (db == null)
                {
                    return (false, "User AssetDatabase unavailable.");
                }

                var ok = await GameManager.instance.Save(ReturnBackupSaveName, saveInfo, db, (Texture)null);
                return ok ? (true, null) : (false, "Backup save returned false.");
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"Pre-visit backup failed: {e.Message}");
                return (false, e.Message);
            }
        }

        public static Task<(bool Ok, string Error)> TryReturnToOwnCityAsync()
        {
            return TryLoadVisitedCityAsync(ReturnBackupSaveName);
        }

        public static async Task<(byte[] Bytes, string Error)> ExportCurrentCitySaveAsync(string saveBaseName)
        {
            try
            {
                if (GameManager.instance == null || GameManager.instance.gameMode != GameMode.Game)
                {
                    return (null, "Player is not currently inside a city.");
                }

                var world = World.DefaultGameObjectInjectionWorld;
                var menuUi = world?.GetExistingSystemManaged<MenuUISystem>();
                if (menuUi == null)
                {
                    return (null, "MenuUISystem unavailable.");
                }

                var saveInfo = menuUi.GetSaveInfo(false);
                if (saveInfo == null)
                {
                    return (null, "Could not build save metadata.");
                }

                var db = AssetDatabase.user;
                if (db == null)
                {
                    return (null, "User AssetDatabase unavailable.");
                }

                var ok = await GameManager.instance.Save(saveBaseName, saveInfo, db, (Texture)null);
                if (!ok)
                {
                    return (null, "Game save export returned false.");
                }

                var savesRoot = Path.Combine(db.rootPath ?? Application.persistentDataPath, "Saves");
                var filePath = FindSaveFile(savesRoot, saveBaseName + ".cok");
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    return (null, $"Exported save file '{saveBaseName}.cok' not found.");
                }

                var info = new FileInfo(filePath);
                if (info.Length <= 0)
                {
                    return (null, "Exported save file is empty.");
                }
                if (info.Length > MaxVisitSaveBytes)
                {
                    return (null, $"Save file too large ({info.Length / (1024 * 1024)} MB, max 64 MB).");
                }

                var bytes = File.ReadAllBytes(filePath);
                return (bytes, null);
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"Visit save export failed: {e}");
                return (null, e.Message);
            }
        }

        public static bool SaveDownloadedVisitCok(string playerName, byte[] cokBytes, out string saveName, out string writtenPath, out string error)
        {
            saveName = null;
            writtenPath = null;
            error = null;

            try
            {
                if (cokBytes == null || cokBytes.Length == 0)
                {
                    error = "Received empty save payload.";
                    return false;
                }

                var safeName = SanitizeFileName(playerName);
                saveName = $"MS2_Visit_{safeName}";

                var root = AssetDatabase.user?.rootPath;
                if (string.IsNullOrWhiteSpace(root))
                {
                    root = Application.persistentDataPath;
                }

                var savesRoot = Path.Combine(root, "Saves");
                Directory.CreateDirectory(savesRoot);

                var targetDir = savesRoot;
                try
                {
                    var firstSubDir = Directory.GetDirectories(savesRoot).FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(firstSubDir))
                    {
                        targetDir = firstSubDir;
                    }
                }
                catch
                {
                }

                Directory.CreateDirectory(targetDir);
                writtenPath = Path.Combine(targetDir, $"{saveName}.cok");
                File.WriteAllBytes(writtenPath, cokBytes);
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                ModDiagnostics.Warn($"Failed to save downloaded visit city: {e.Message}");
                return false;
            }
        }

        public static async Task<(bool Ok, string Error)> TryLoadVisitedCityAsync(string saveName)
        {
            if (string.IsNullOrWhiteSpace(saveName))
            {
                return (false, "No visited city save available.");
            }

            try
            {
                var metas = AssetDatabase.global.GetAssets<SaveGameMetadata>(default);
                SaveGameMetadata match = null;
                foreach (var meta in metas)
                {
                    if (meta == null)
                        continue;

                    var metaName = meta.name ?? string.Empty;
                    var displayName = meta.target?.displayName ?? string.Empty;
                    var path = meta.target?.path ?? string.Empty;
                    if (string.Equals(metaName, saveName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(displayName, saveName, StringComparison.OrdinalIgnoreCase) ||
                        path.IndexOf(saveName + ".cok", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        match = meta;
                        break;
                    }
                }

                if (match == null)
                {
                    return (false, $"Save '{saveName}' not indexed yet. Wait 2s and retry, or open Load Game -> {saveName}.");
                }

                var loaded = await GameManager.instance.Load(GameMode.Game, Purpose.LoadGame, match);
                return loaded ? (true, null) : (false, $"GameManager.Load returned false for '{saveName}'.");
            }
            catch (Exception e)
            {
                ModDiagnostics.Warn($"Failed to load visited city '{saveName}': {e}");
                return (false, e.Message);
            }
        }

        private static string FindSaveFile(string savesRoot, string fileName)
        {
            if (string.IsNullOrWhiteSpace(savesRoot) || !Directory.Exists(savesRoot))
                return null;

            var direct = Path.Combine(savesRoot, fileName);
            if (File.Exists(direct))
                return direct;

            try
            {
                return Directory.GetFiles(savesRoot, fileName, SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private static string SanitizeFileName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "Player";

            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length && sb.Length < 32; i++)
            {
                var c = value[i];
                if (Array.IndexOf(invalid, c) >= 0 || c == ' ')
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.Length > 0 ? sb.ToString() : "Player";
        }
    }
}
