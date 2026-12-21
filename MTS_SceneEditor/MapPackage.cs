using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using IODir = System.IO.Directory;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace MTS_SceneEditor
{
    [Serializable]
    public class MapPackageAsset
    {
        public string relPath = "";
        public string base64Data = "";
    }

    [Serializable]
    public class MapPackageData
    {
        public string format = "MTSMAP";
        public int version = 1;
        public bool playOnly;
        public string sceneName = "";
        public string author = "";
        public string description = "";
        public string sceneJson = "";
        public List<MapPackageAsset> assets = new List<MapPackageAsset>();
    }

    // Автономная упаковка/распаковка карты в один переносимый файл .mtsmap
    // (включает scene.json и все использованные .obj / .png без внешних библиотек сжатия).
    internal static class MapPackage
    {
        public const string Extension = ".mtsmap";
        private const long MaxSingleAssetBytes = 25 * 1024 * 1024;

        public static bool Export(SceneData scene, bool playOnly, out string outPath, out string err)
        {
            outPath = "";
            err = "";
            if (scene == null)
            {
                err = "Сцена не загружена.";
                return false;
            }
            scene.EnsureLists();

            try
            {
                // Делаем копию sceneJson, чтобы пути упакованных ресурсов указывали прямо на Models/...
                string jsonCopy = JsonUtility.ToJson(scene, false);
                SceneData packed = JsonUtility.FromJson<SceneData>(jsonCopy);
                packed.EnsureLists();

                var pkg = new MapPackageData
                {
                    format = "MTSMAP",
                    version = 1,
                    playOnly = playOnly,
                    sceneName = SceneStorage.SanitizeName(scene.name),
                    author = scene.author ?? "",
                    description = scene.description ?? "",
                    assets = new List<MapPackageAsset>()
                };

                var packedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                packed.ground.texturePath = TryEmbedAsset(scene.name, packed.ground.texturePath, packedMap, pkg.assets);
                for (int i = 0; i < packed.roadPaths.Count; i++)
                {
                    packed.roadPaths[i].texturePath = TryEmbedAsset(scene.name, packed.roadPaths[i].texturePath, packedMap, pkg.assets);
                }
                for (int i = 0; i < packed.roadSlabs.Count; i++)
                {
                    packed.roadSlabs[i].texturePath = TryEmbedAsset(scene.name, packed.roadSlabs[i].texturePath, packedMap, pkg.assets);
                }
                for (int i = 0; i < packed.objects.Count; i++)
                {
                    SceneObjectData o = packed.objects[i];
                    if (o.kind == "obj")
                    {
                        o.modelPath = TryEmbedAsset(scene.name, o.modelPath, packedMap, pkg.assets);
                    }
                    o.texturePath = TryEmbedAsset(scene.name, o.texturePath, packedMap, pkg.assets);
                }

                pkg.sceneJson = JsonUtility.ToJson(packed, false);

                if (!IODir.Exists(SceneStorage.CustomMapsFolder)) IODir.CreateDirectory(SceneStorage.CustomMapsFolder);
                string fileName = pkg.sceneName + Extension;
                outPath = IOPath.Combine(SceneStorage.CustomMapsFolder, fileName);
                IOFile.WriteAllText(outPath, JsonUtility.ToJson(pkg, false), Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                err = "Ошибка экспорта: " + ex.Message;
                return false;
            }
        }

        private static string TryEmbedAsset(
            string sceneName, string relOrAbsPath,
            Dictionary<string, string> alreadyPacked,
            List<MapPackageAsset> outList)
        {
            if (string.IsNullOrEmpty(relOrAbsPath)) return "";
            string full = SceneStorage.ResolveAssetPath(sceneName, relOrAbsPath);
            if (string.IsNullOrEmpty(full) || !IOFile.Exists(full)) return relOrAbsPath;

            string existing;
            if (alreadyPacked.TryGetValue(full, out existing)) return existing;

            var fi = new System.IO.FileInfo(full);
            if (fi.Length <= 0 || fi.Length > MaxSingleAssetBytes) return relOrAbsPath;

            byte[] bytes = IOFile.ReadAllBytes(full);
            string safeFile = IOPath.GetFileName(full);
            string packedRel = safeFile;
            // Защита от коллизий имён файлов из разных подпапок
            int suffix = 1;
            while (alreadyPacked.ContainsValue(packedRel))
            {
                string stem = IOPath.GetFileNameWithoutExtension(safeFile);
                string ext = IOPath.GetExtension(safeFile);
                packedRel = stem + "_" + suffix + ext;
                suffix++;
            }

            alreadyPacked[full] = packedRel;
            outList.Add(new MapPackageAsset
            {
                relPath = packedRel,
                base64Data = Convert.ToBase64String(bytes)
            });
            return packedRel;
        }

        public static bool Import(string mtsmapPath, out string importedSceneName, out bool playOnly, out string err)
        {
            importedSceneName = "";
            playOnly = false;
            err = "";
            if (string.IsNullOrEmpty(mtsmapPath) || !IOFile.Exists(mtsmapPath))
            {
                err = "Файл .mtsmap не найден.";
                return false;
            }

            try
            {
                string raw = IOFile.ReadAllText(mtsmapPath, Encoding.UTF8);
                MapPackageData pkg = JsonUtility.FromJson<MapPackageData>(raw);
                if (pkg == null || pkg.format != "MTSMAP" || string.IsNullOrEmpty(pkg.sceneJson))
                {
                    err = "Некорректный формат файла .mtsmap.";
                    return false;
                }

                string name = SceneStorage.SanitizeName(string.IsNullOrEmpty(pkg.sceneName)
                    ? IOPath.GetFileNameWithoutExtension(mtsmapPath)
                    : pkg.sceneName);
                string folder = SceneStorage.GetSceneFolder(name);
                string modelsDir = SceneStorage.GetSceneModelsFolder(name);
                if (!IODir.Exists(folder)) IODir.CreateDirectory(folder);
                if (!IODir.Exists(modelsDir)) IODir.CreateDirectory(modelsDir);

                if (pkg.assets != null)
                {
                    for (int i = 0; i < pkg.assets.Count; i++)
                    {
                        MapPackageAsset a = pkg.assets[i];
                        if (a == null || string.IsNullOrEmpty(a.relPath) || string.IsNullOrEmpty(a.base64Data)) continue;
                        // Защита от path traversal
                        string safeFile = IOPath.GetFileName(a.relPath);
                        if (string.IsNullOrEmpty(safeFile)) continue;
                        byte[] bytes = Convert.FromBase64String(a.base64Data);
                        IOFile.WriteAllBytes(IOPath.Combine(modelsDir, safeFile), bytes);
                    }
                }

                IOFile.WriteAllText(IOPath.Combine(folder, "scene.json"), pkg.sceneJson, Encoding.UTF8);
                SceneStorage.SetPlayOnlyScene(name, pkg.playOnly);

                importedSceneName = name;
                playOnly = pkg.playOnly;
                return true;
            }
            catch (Exception ex)
            {
                err = "Ошибка импорта " + IOPath.GetFileName(mtsmapPath) + ": " + ex.Message;
                return false;
            }
        }

        // Авто-импорт всех .mtsmap из BepInEx\plugins\CustomMaps\ и корня BepInEx\plugins\
        public static int ScanAndAutoImport(Action<string> log)
        {
            int count = 0;
            var dirs = new List<string>();
            if (!string.IsNullOrEmpty(SceneStorage.CustomMapsFolder) && IODir.Exists(SceneStorage.CustomMapsFolder))
                dirs.Add(SceneStorage.CustomMapsFolder);
            if (!string.IsNullOrEmpty(SceneStorage.PluginDir) && IODir.Exists(SceneStorage.PluginDir))
                dirs.Add(SceneStorage.PluginDir);

            for (int d = 0; d < dirs.Count; d++)
            {
                string[] files;
                try { files = IODir.GetFiles(dirs[d], "*" + Extension); }
                catch { continue; }

                for (int i = 0; i < files.Length; i++)
                {
                    string f = files[i];
                    try
                    {
                        string guessed = SceneStorage.SanitizeName(IOPath.GetFileNameWithoutExtension(f));
                        string dstJson = SceneStorage.GetSceneJsonPath(guessed);
                        if (IOFile.Exists(dstJson) && IOFile.GetLastWriteTimeUtc(dstJson) >= IOFile.GetLastWriteTimeUtc(f))
                        {
                            continue;
                        }
                        string name;
                        bool playOnly;
                        string err;
                        if (Import(f, out name, out playOnly, out err))
                        {
                            count++;
                            if (log != null) log("[MapPkg] Импортирована карта: " + name + (playOnly ? " (только игра)" : ""));
                        }
                        else if (log != null)
                        {
                            log("[MapPkg] " + err);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (log != null) log("[MapPkg] Ошибка " + IOPath.GetFileName(f) + ": " + ex.Message);
                    }
                }
            }
            return count;
        }
    }
}
