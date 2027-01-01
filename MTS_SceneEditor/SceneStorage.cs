using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEngine;
using IODir = System.IO.Directory;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;
using IOSearchOption = System.IO.SearchOption;

namespace MTS_SceneEditor
{
    internal static class SceneStorage
    {
        public static string PluginDir { get; private set; }
        public static string RootFolder { get; private set; }
        public static string ObjectsFolder { get; private set; }
        public static string CustomMapsFolder { get; private set; }
        public static string SharedModelsFolder { get; private set; }

        private static readonly Stack<string> UndoStack = new Stack<string>();
        private const int MaxUndo = 30;
        // Авто-снимок для правок в инспекторе (поля/ползунки/тогглы не вызывают PushUndo,
        // из-за чего Ctrl+Z откатывал сцену к последнему клику — «отмена отменяла всё»).
        private static string _autoBaseline;
        private static float _autoLastCheck;
        private static float _autoLastPush;
        private static bool _autoCoalesce;

        public static void Init(string dllPath)
        {
            string pluginDir = IOPath.GetDirectoryName(dllPath);
            if (string.IsNullOrEmpty(pluginDir)) pluginDir = ".";
            PluginDir = pluginDir;
            RootFolder = IOPath.Combine(pluginDir, "CustomScenes");
            ObjectsFolder = IOPath.Combine(pluginDir, "CustomSceneObjects");
            CustomMapsFolder = IOPath.Combine(pluginDir, "CustomMaps");
            SharedModelsFolder = IOPath.Combine(RootFolder, "_SharedModels");
            if (!IODir.Exists(RootFolder)) IODir.CreateDirectory(RootFolder);
            if (!IODir.Exists(ObjectsFolder)) IODir.CreateDirectory(ObjectsFolder);
            if (!IODir.Exists(CustomMapsFolder)) IODir.CreateDirectory(CustomMapsFolder);
            if (!IODir.Exists(SharedModelsFolder)) IODir.CreateDirectory(SharedModelsFolder);

            string mapsReadme = IOPath.Combine(CustomMapsFolder, "README_CustomMaps.txt");
            if (!IOFile.Exists(mapsReadme))
            {
                IOFile.WriteAllText(
                    mapsReadme,
                    "Сюда кладутся готовые карты формата .mtsmap (один файл для отправки другу).\r\n" +
                    "Чтобы друг запустил карту БЕЗ редактора:\r\n" +
                    "1. Скопируйте MTS_SceneEditor.dll в BepInEx\\plugins\\\r\n" +
                    "2. Скопируйте <Карта>.mtsmap в BepInEx\\plugins\\CustomMaps\\\r\n" +
                    "3. В главном меню игры появится панель 'Пользовательские карты' с кнопкой '▶ Играть'.\r\n",
                    Encoding.UTF8);
            }

            string readmePath = IOPath.Combine(ObjectsFolder, "README_CustomObjects.txt");
            if (!IOFile.Exists(readmePath))
            {
                IOFile.WriteAllText(
                    readmePath,
                    "Сюда можно закидывать свои 3D-объекты для MTS SceneEditor.\r\n" +
                    "Поддерживаются файлы .obj и текстуры .png (можно раскладывать по подпапкам).\r\n" +
                    "Если рядом с house.obj лежит house.png, текстура подхватится автоматически.\r\n" +
                    "После добавления файлов нажмите в редакторе кнопку '↻' (Обновить объекты).\r\n" +
                    "По умолчанию включено 'Зеркало X' для моделей из Blender; для Unity-координат его можно выключить в инспекторе.\r\n",
                    Encoding.UTF8);
            }
        }

        public static string GetSceneFolder(string sceneName)
        {
            return IOPath.Combine(RootFolder, SanitizeName(sceneName));
        }

        public static string GetSceneJsonPath(string sceneName)
        {
            return IOPath.Combine(GetSceneFolder(sceneName), "scene.json");
        }

        public static string GetSceneModelsFolder(string sceneName)
        {
            return IOPath.Combine(GetSceneFolder(sceneName), "Models");
        }

        public static string SanitizeName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "NewScene";
            char[] invalid = IOPath.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                bool bad = false;
                for (int j = 0; j < invalid.Length; j++)
                {
                    if (c == invalid[j]) { bad = true; break; }
                }
                sb.Append(bad ? '_' : c);
            }
            string s = sb.ToString().Trim().Trim('.');
            return string.IsNullOrEmpty(s) ? "NewScene" : s;
        }

        public static List<string> ListScenes()
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(RootFolder) || !IODir.Exists(RootFolder)) return result;

            string[] dirs = IODir.GetDirectories(RootFolder);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < dirs.Length; i++)
            {
                string dirName = IOPath.GetFileName(dirs[i]);
                if (dirName.StartsWith("_")) continue;
                if (IOFile.Exists(IOPath.Combine(dirs[i], "scene.json")))
                {
                    result.Add(dirName);
                }
            }
            return result;
        }

        public static void EnsureStarterScenes()
        {
            if (ListScenes().Count == 0)
            {
                Save(DemoSceneFactory.CreateDemoPoligon("Demo_Poligon"));
                Save(DemoSceneFactory.CreateEmptyGrid("Empty_Grid"));
            }
        }

        public static bool Save(SceneData data)
        {
            if (data == null) return false;
            data.EnsureLists();
            data.name = SanitizeName(data.name);

            string folder = GetSceneFolder(data.name);
            string models = GetSceneModelsFolder(data.name);
            if (!IODir.Exists(folder)) IODir.CreateDirectory(folder);
            if (!IODir.Exists(models)) IODir.CreateDirectory(models);

            string json = JsonUtility.ToJson(data, true);
            IOFile.WriteAllText(IOPath.Combine(folder, "scene.json"), json, Encoding.UTF8);
            return true;
        }

        public static SceneData Load(string sceneName, out string error)
        {
            error = null;
            string path = GetSceneJsonPath(sceneName);
            if (!IOFile.Exists(path))
            {
                error = "Файл сцены не найден: " + path;
                return null;
            }
            try
            {
                string json = IOFile.ReadAllText(path, Encoding.UTF8);
                SceneData data = JsonUtility.FromJson<SceneData>(json);
                if (data == null)
                {
                    error = "Не удалось разобрать JSON сцены.";
                    return null;
                }
                data.EnsureLists();
                if (string.IsNullOrEmpty(data.name)) data.name = SanitizeName(sceneName);
                return data;
            }
            catch (Exception ex)
            {
                error = "Ошибка загрузки JSON: " + ex.Message;
                return null;
            }
        }

        public static bool Delete(string sceneName)
        {
            string folder = GetSceneFolder(sceneName);
            if (!IODir.Exists(folder)) return false;
            try
            {
                IODir.Delete(folder, true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string Duplicate(string sourceName, string newName, out string error)
        {
            SceneData src = Load(sourceName, out error);
            if (src == null) return null;
            src.name = SanitizeName(newName);
            Save(src);
            return src.name;
        }

        public static string ResolveAssetPath(string sceneName, string relOrAbs)
        {
            if (string.IsNullOrEmpty(relOrAbs)) return null;
            if (IOPath.IsPathRooted(relOrAbs) && IOFile.Exists(relOrAbs)) return relOrAbs;

            string norm = relOrAbs.Replace('/', IOPath.DirectorySeparatorChar).Replace('\\', IOPath.DirectorySeparatorChar);

            string p1 = IOPath.Combine(GetSceneModelsFolder(sceneName), norm);
            if (IOFile.Exists(p1)) return p1;

            string p2 = IOPath.Combine(GetSceneFolder(sceneName), norm);
            if (IOFile.Exists(p2)) return p2;

            if (!string.IsNullOrEmpty(ObjectsFolder))
            {
                string p3 = IOPath.Combine(ObjectsFolder, norm);
                if (IOFile.Exists(p3)) return p3;
            }

            string p4 = IOPath.Combine(SharedModelsFolder, norm);
            if (IOFile.Exists(p4)) return p4;

            return !string.IsNullOrEmpty(ObjectsFolder) ? IOPath.Combine(ObjectsFolder, norm) : p1;
        }

        public static List<string> ListAssetFiles(string sceneName, string extension)
        {
            var found = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] dirs = new string[]
            {
                ObjectsFolder,
                GetSceneModelsFolder(sceneName),
                SharedModelsFolder
            };
            for (int d = 0; d < dirs.Length; d++)
            {
                if (string.IsNullOrEmpty(dirs[d]) || !IODir.Exists(dirs[d])) continue;
                string[] files;
                try
                {
                    files = IODir.GetFiles(dirs[d], "*" + extension, IOSearchOption.AllDirectories);
                }
                catch
                {
                    continue;
                }
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                string root = dirs[d].TrimEnd(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar) + IOPath.DirectorySeparatorChar;
                for (int i = 0; i < files.Length; i++)
                {
                    string rel = files[i].StartsWith(root, StringComparison.OrdinalIgnoreCase)
                        ? files[i].Substring(root.Length)
                        : IOPath.GetFileName(files[i]);
                    rel = rel.Replace('\\', '/');
                    if (seen.Add(rel)) found.Add(rel);
                }
            }
            return found;
        }

        // Если рядом с house.obj лежит house.png — автоматически возвращаем относительный путь к текстуре.
        public static string FindMatchingTexture(string sceneName, string objRelPath)
        {
            if (string.IsNullOrEmpty(objRelPath)) return "";
            string noExt = IOPath.ChangeExtension(objRelPath, ".png");
            string full = ResolveAssetPath(sceneName, noExt);
            if (!string.IsNullOrEmpty(full) && IOFile.Exists(full))
            {
                return noExt.Replace('\\', '/');
            }
            return "";
        }

        public static bool OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (!IODir.Exists(path)) IODir.CreateDirectory(path);
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsPlayOnlyScene(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return false;
            string flag = IOPath.Combine(GetSceneFolder(sceneName), "playonly.flag");
            return IOFile.Exists(flag);
        }

        public static void SetPlayOnlyScene(string sceneName, bool playOnly)
        {
            if (string.IsNullOrEmpty(sceneName)) return;
            string dir = GetSceneFolder(sceneName);
            if (!IODir.Exists(dir)) IODir.CreateDirectory(dir);
            string flag = IOPath.Combine(dir, "playonly.flag");
            if (playOnly) IOFile.WriteAllText(flag, "1", Encoding.UTF8);
            else if (IOFile.Exists(flag)) IOFile.Delete(flag);
        }

        public static void ClearUndo()
        {
            UndoStack.Clear();
            _autoBaseline = null;
            _autoCoalesce = false;
            _autoLastPush = 0f;
        }

        private static void PushRaw(string json)
        {
            UndoStack.Push(json);
            if (UndoStack.Count > MaxUndo)
            {
                var arr = UndoStack.ToArray();
                UndoStack.Clear();
                for (int i = MaxUndo - 1; i >= 0; i--) UndoStack.Push(arr[i]);
            }
        }

        public static void PushUndo(SceneData data)
        {
            if (data == null) return;
            string json = JsonUtility.ToJson(data, false);
            PushRaw(json);
            // Явный снимок «до действия»: следующий авто-снимок просто станет новой базой,
            // чтобы не записать то же состояние второй раз.
            _autoBaseline = null;
            _autoCoalesce = false;
            _autoLastCheck = 0f;
        }

        // Вызывается каждый кадр из редактора: если сцена изменилась БЕЗ явного PushUndo
        // (правка в инспекторе, слайдер, тоггл), сохраняем состояние «до» отдельным шагом отмены.
        // Непрерывный ввод (набор текста, перетаскивание ползунка) склеивается в один шаг.
        public static void AutoSnapshot(SceneData data)
        {
            if (data == null) return;
            float now = Time.unscaledTime;
            if (now - _autoLastCheck < 0.8f) return;
            _autoLastCheck = now;

            string json = JsonUtility.ToJson(data, false);
            if (_autoBaseline == null)
            {
                _autoBaseline = json;
                return;
            }
            if (json == _autoBaseline) return;

            bool coalesce = _autoCoalesce && (now - _autoLastPush) < 3.0f;
            if (!coalesce) PushRaw(_autoBaseline);
            _autoBaseline = json;
            _autoCoalesce = true;
            _autoLastPush = now;
        }

        public static bool CanUndo
        {
            get { return UndoStack.Count > 0; }
        }

        public static SceneData PopUndo()
        {
            if (UndoStack.Count == 0) return null;
            string json = UndoStack.Pop();
            _autoBaseline = null;
            _autoCoalesce = false;
            SceneData data = JsonUtility.FromJson<SceneData>(json);
            if (data != null) data.EnsureLists();
            return data;
        }
    }
}
