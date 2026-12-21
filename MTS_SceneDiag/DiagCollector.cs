using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MTS_SceneDiag
{
    // В Assembly-CSharp игры есть свой класс Path, перекрывающий System.IO.Path
    using Path = System.IO.Path;
    using File = System.IO.File;
    using Directory = System.IO.Directory;
    using Object = UnityEngine.Object;

    internal class DumpResult
    {
        public string FolderPath;
        public List<string> Files = new List<string>();
        public List<string> Errors = new List<string>();
    }

    internal class DumpOptions
    {
        public string Label = "snapshot";
        public bool IncludeFullApi = true;
        public bool IncludeIlRefs = true;
        public bool IncludePrefabScan = false;
    }

    internal static class DiagCollector
    {
        private const int MaxAllGameApiChars = 4 * 1024 * 1024;
        private const int MaxIlRefsChars = 3 * 1024 * 1024;
        private const int MaxHierarchyLines = 6000;
        private const int MaxHierarchyDepth = 7;

        private static readonly string[] SystemAssemblyPrefixes =
        {
            "System", "mscorlib", "Mono.", "UnityEngine", "Unity.", "netstandard",
            "BepInEx", "0Harmony", "MonoMod", "Newtonsoft", "Microsoft", "I18N", "Accessibility"
        };

        private static readonly string[] ThirdPartyNamespaces =
        {
            "TMPro", "TextMeshPro", "Cinemachine", "Rewired", "DG.Tweening", "LitJson",
            "Newtonsoft", "SimpleJSON", "NaughtyAttributes", "Beebyte", "SharpZipLib",
            "Ionic", "UnityStandardAssets", "UnityEngine.PostProcessing", "Sirenix",
            "Odin", "Shapes", "ProBuilder", "Polybrush", "Bakery", "Amplify", "PostProcess",
            "Coffee.UIExtensions", "Lean", "I2.Loc", "FMOD", "NAudio"
        };

        private static readonly string[] KeyClassTokens =
        {
            "trolley", "tram", "bus", "veh", "car", "truck", "train",
            "shtang", "pole", "pant", "wire", "provod", "contact", "kontakt", "caten", "cable", "rope", "line",
            "power", "electr", "volt", "switch", "strel", "splin", "path", "road", "dorog", "track", "rail",
            "route", "marsh", "stop", "ostan", "station", "spawn", "depot", "park", "garage",
            "map", "scene", "level", "world", "load", "menu", "game", "manager", "control", "input",
            "drive", "motor", "engine", "brake", "steer", "wheel", "bogie", "teleg", "door",
            "cam", "mirror", "hud", "pause", "minimap", "traffic", "semafor", "signal", "waypoint",
            "passenger", "passeng", "ped", "weather", "sky", "sun", "time", "day", "night",
            "audio", "sound", "horn", "bell", "save", "config", "setting", "bundle", "asset",
            "pool", "point", "node", "graph", "segment", "bezier", "curve", "junction", "cross", "turn",
            "speed", "limit", "sign", "trigger", "zone", "ground", "terrain", "chunk", "tile", "grid",
            "physics", "joint", "attach", "detach", "connect", "drop", "dewire", "slet"
        };

        private static readonly string[] SceneObjectTokens =
        {
            "wire", "provod", "kontakt", "contact", "caten", "cable", "line", "ks_", "_ks",
            "shtang", "pant", "strel", "switch", "splin", "path", "road", "dorog", "track", "rail",
            "route", "marsh", "stop", "ostan", "station", "spawn", "depot", "park", "garage",
            "traffic", "semafor", "signal", "waypoint", "node", "trigger", "zone", "power",
            "electr", "volt", "pole", "stolb", "opora", "trolley", "tram", "bus", "car", "start"
        };

        private static readonly string[] ExternalRefFieldTokens =
        {
            "wire", "provod", "line", "contact", "kontakt", "cable", "caten", "path", "splin",
            "node", "seg", "switch", "strel", "target", "shtang", "pole", "pant", "route", "stop",
            "spawn", "next", "prev", "conn", "attach", "head", "shoe", "bashmak", "point", "track"
        };

        private static readonly BindingFlags AllFlags =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly BindingFlags InstAllFlags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // ───────────── главный запуск полного дампа ─────────────

        public static DumpResult RunFullDump(string reportsRoot, DumpOptions opt, Action<string> log)
        {
            var res = new DumpResult();
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string safeLabel = SanitizeFileName(string.IsNullOrEmpty(opt.Label) ? "snapshot" : opt.Label);
            string folder = Path.Combine(reportsRoot, stamp + "_" + safeLabel);
            Directory.CreateDirectory(folder);
            res.FolderPath = folder;

            List<Assembly> gameAsms = GetGameAssemblies();
            List<Type> allGameTypes = CollectTypes(gameAsms);
            var keyTypesSet = new HashSet<Type>();
            var sceneExtraApiTypes = new HashSet<Type>();

            // Собираем базовые ключевые типы по имени + расширяем их полями Trolleybus / Tram / Path
            foreach (Type t in allGameTypes)
            {
                if (IsKeyType(t)) keyTypesSet.Add(t);
            }
            ExpandRelatedTypes(keyTypesSet, allGameTypes);

            // 00_summary.txt
            WriteSection(res, folder, "00_summary.txt", log, sb => WriteSummary(sb, opt, gameAsms, allGameTypes));

            // 01_assembly_types.txt
            WriteSection(res, folder, "01_assembly_types.txt", log, sb => WriteAssemblyTypes(sb, gameAsms, allGameTypes));

            // 04_vehicles_and_poles.txt (делаем раньше 02/07, чтобы добавить найденные на ТС/проводах классы!)
            WriteSection(res, folder, "04_vehicles_and_poles.txt", log, sb => WriteVehiclesAndPoles(sb, sceneExtraApiTypes));

            // 05_wires_roads_layers_tags.txt
            WriteSection(res, folder, "05_wires_roads_layers_tags.txt", log, sb => WriteWiresRoadsLayersTags(sb, sceneExtraApiTypes));

            // 06_managers_ui_lighting_shaders.txt
            WriteSection(res, folder, "06_managers_ui_lighting_shaders.txt", log, sb => WriteManagersUiLightingShaders(sb, opt, sceneExtraApiTypes));

            // 03_scene_hierarchy.txt
            WriteSection(res, folder, "03_scene_hierarchy.txt", log, sb => WriteSceneHierarchy(sb, sceneExtraApiTypes));

            // Расширяем ключевые типы всем, что реально висит на ТС, проводах и менеджерах
            foreach (Type t in sceneExtraApiTypes)
            {
                if (t != null && IsGameType(t)) keyTypesSet.Add(t);
            }
            ExpandRelatedTypes(keyTypesSet, allGameTypes);

            // 02_key_classes_api.txt
            WriteSection(res, folder, "02_key_classes_api.txt", log, sb => WriteKeyClassesApi(sb, keyTypesSet));

            // 02b_all_game_api.txt
            if (opt.IncludeFullApi)
                WriteSection(res, folder, "02b_all_game_api.txt", log, sb => WriteAllGameApi(sb, allGameTypes));

            // 07_il_refs_key_classes.txt
            if (opt.IncludeIlRefs)
                WriteSection(res, folder, "07_il_refs_key_classes.txt", log, sb => WriteIlRefs(sb, keyTypesSet));

            // Небольшой manifest
            WriteSection(res, folder, "_manifest.txt", log, sb =>
            {
                sb.AppendLine("MTS SceneDiag Report");
                sb.AppendLine("Time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                sb.AppendLine("Label: " + opt.Label);
                sb.AppendLine("ActiveScene: " + SafeGetActiveSceneName());
                sb.AppendLine("Files:");
                foreach (string f in res.Files) sb.AppendLine("  " + f);
                if (res.Errors.Count > 0)
                {
                    sb.AppendLine("Errors:");
                    foreach (string e in res.Errors) sb.AppendLine("  " + e);
                }
            });

            return res;
        }

        private static void WriteSection(DumpResult res, string folder, string fileName, Action<string> log, Action<StringBuilder> writer)
        {
            var sb = new StringBuilder(16 * 1024);
            try
            {
                writer(sb);
            }
            catch (Exception e)
            {
                string msg = fileName + ": " + e.GetType().Name + ": " + e.Message;
                res.Errors.Add(msg);
                sb.AppendLine();
                sb.AppendLine("!!! SECTION ERROR !!!");
                sb.AppendLine(e.ToString());
                if (log != null) log("Ошибка при записи " + fileName + ": " + e.Message);
            }
            string full = Path.Combine(folder, fileName);
            File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
            long kb = Math.Max(1L, (new FileInfo(full).Length + 1023L) / 1024L);
            res.Files.Add(fileName + " (" + kb + " KB)");
        }

        // ───────────── 00_summary.txt ─────────────

        private static void WriteSummary(StringBuilder sb, DumpOptions opt, List<Assembly> gameAsms, List<Type> allGameTypes)
        {
            sb.AppendLine("=== MTS SceneDiag SUMMARY ===");
            sb.AppendLine("Timestamp: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("Label: " + opt.Label);
            sb.AppendLine();

            sb.AppendLine("[Application]");
            sb.AppendLine("  productName: " + Application.productName);
            sb.AppendLine("  companyName: " + Application.companyName);
            sb.AppendLine("  version: " + Application.version);
            sb.AppendLine("  unityVersion: " + Application.unityVersion);
            sb.AppendLine("  platform: " + Application.platform);
            sb.AppendLine("  dataPath: " + Application.dataPath);
            sb.AppendLine("  persistentDataPath: " + Application.persistentDataPath);
            sb.AppendLine("  isEditor: " + Application.isEditor);
            sb.AppendLine("  screen: " + Screen.width + "x" + Screen.height);
            sb.AppendLine("  targetFrameRate: " + Application.targetFrameRate);
            sb.AppendLine("  timeScale: " + Time.timeScale.ToString("F3", CultureInfo.InvariantCulture));
            sb.AppendLine("  fixedDeltaTime: " + Time.fixedDeltaTime.ToString("F4", CultureInfo.InvariantCulture));
            sb.AppendLine("  BepInEx.PluginPath: " + Paths.PluginPath);
            sb.AppendLine("  BepInEx.RootPath: " + Paths.BepInExRootPath);
            sb.AppendLine();

            sb.AppendLine("[RenderPipeline & RenderSettings]");
            Type gs = FindTypeAnywhere("UnityEngine.Rendering.GraphicsSettings");
            if (gs != null)
            {
                sb.AppendLine("  GraphicsSettings.currentRenderPipeline: " + FormatStaticProp(gs, "currentRenderPipeline"));
                sb.AppendLine("  GraphicsSettings.renderPipelineAsset: " + FormatStaticProp(gs, "renderPipelineAsset"));
                sb.AppendLine("  GraphicsSettings.defaultRenderPipeline: " + FormatStaticProp(gs, "defaultRenderPipeline"));
            }
            sb.AppendLine("  skybox: " + (RenderSettings.skybox != null
                ? RenderSettings.skybox.name + " (shader=" + (RenderSettings.skybox.shader != null ? RenderSettings.skybox.shader.name : "null") + ")"
                : "null"));
            sb.AppendLine("  sun: " + (RenderSettings.sun != null ? GetPath(RenderSettings.sun.transform) : "null"));
            sb.AppendLine("  fog: " + RenderSettings.fog + " mode=" + RenderSettings.fogMode + " density=" + RenderSettings.fogDensity + " color=" + RenderSettings.fogColor);
            sb.AppendLine("  ambientMode: " + RenderSettings.ambientMode + " ambientLight=" + RenderSettings.ambientLight);
            sb.AppendLine();

            sb.AppendLine("[Shader.Find probes]");
            string[] testShaders =
            {
                "Standard", "Diffuse", "Legacy Shaders/Diffuse", "Unlit/Color", "Unlit/Texture",
                "Sprites/Default", "UI/Default",
                "Universal Render Pipeline/Lit", "Universal Render Pipeline/Simple Lit", "Universal Render Pipeline/Unlit",
                "HDRP/Lit"
            };
            foreach (string sn in testShaders)
            {
                Shader sh = null;
                try { sh = Shader.Find(sn); } catch (Exception) { }
                sb.AppendLine("  " + sn + " -> " + (sh != null ? "FOUND (supported=" + sh.isSupported + ")" : "missing"));
            }
            sb.AppendLine();

            sb.AppendLine("[Loaded AssetBundles]");
            try
            {
                int bCount = 0;
                foreach (AssetBundle ab in AssetBundle.GetAllLoadedAssetBundles())
                {
                    bCount++;
                    sb.AppendLine("  " + (ab != null ? ab.name : "null"));
                }
                if (bCount == 0) sb.AppendLine("  (none)");
            }
            catch (Exception e) { sb.AppendLine("  err: " + e.Message); }
            sb.AppendLine();

            sb.AppendLine("[Game Assemblies]");
            foreach (Assembly a in gameAsms)
            {
                string loc = "";
                try { loc = a.Location; } catch (Exception) { }
                sb.AppendLine("  " + a.GetName().Name + " v" + a.GetName().Version + " | " + loc);
            }
            sb.AppendLine("  Total types in game assemblies: " + allGameTypes.Count);
            sb.AppendLine();

            sb.AppendLine("[Scenes in BuildSettings]");
            sb.AppendLine("  sceneCountInBuildSettings: " + SceneManager.sceneCountInBuildSettings);
            Type sceneUtil = FindTypeAnywhere("UnityEngine.SceneManagement.SceneUtility");
            MethodInfo getPathMi = sceneUtil != null ? sceneUtil.GetMethod("GetScenePathByBuildIndex", BindingFlags.Public | BindingFlags.Static) : null;
            for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
            {
                string sp = "?";
                if (getPathMi != null)
                {
                    try { sp = Convert.ToString(getPathMi.Invoke(null, new object[] { i })); } catch (Exception) { }
                }
                sb.AppendLine("  [" + i + "] " + sp);
            }
            sb.AppendLine();

            sb.AppendLine("[Currently Loaded Scenes]");
            Scene active = SceneManager.GetActiveScene();
            sb.AppendLine("  ActiveScene: " + active.name + " (buildIndex=" + active.buildIndex + ", path=" + active.path + ")");
            sb.AppendLine("  sceneCount: " + SceneManager.sceneCount);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene sc = SceneManager.GetSceneAt(i);
                sb.AppendLine("  [" + i + "] " + sc.name + " | loaded=" + sc.isLoaded + " | buildIndex=" + sc.buildIndex +
                              " | rootCount=" + sc.rootCount + " | path=" + sc.path);
            }
            sb.AppendLine();

            sb.AppendLine("[Layers 0..31]");
            var namedLayers = new List<int>();
            for (int i = 0; i < 32; i++)
            {
                string ln = LayerMask.LayerToName(i);
                if (!string.IsNullOrEmpty(ln))
                {
                    namedLayers.Add(i);
                    sb.AppendLine("  " + i.ToString().PadLeft(2) + ": " + ln);
                }
            }
            sb.AppendLine();

            sb.AppendLine("[Physics (via reflection)]");
            Type phys = FindTypeAnywhere("UnityEngine.Physics");
            if (phys != null)
            {
                sb.AppendLine("  gravity: " + FormatStaticProp(phys, "gravity"));
                sb.AppendLine("  defaultSolverIterations: " + FormatStaticProp(phys, "defaultSolverIterations"));
                sb.AppendLine("  queriesHitTriggers: " + FormatStaticProp(phys, "queriesHitTriggers"));
                sb.AppendLine("  queriesHitBackfaces: " + FormatStaticProp(phys, "queriesHitBackfaces"));
                sb.AppendLine("  autoSyncTransforms: " + FormatStaticProp(phys, "autoSyncTransforms"));
                MethodInfo igMi = phys.GetMethod("GetIgnoreLayerCollision", new[] { typeof(int), typeof(int) });
                if (igMi != null && namedLayers.Count > 0)
                {
                    sb.AppendLine("  Ignored layer collision pairs (named layers only):");
                    int pairs = 0;
                    for (int a = 0; a < namedLayers.Count; a++)
                    {
                        for (int b = a; b < namedLayers.Count; b++)
                        {
                            int la = namedLayers[a], lb = namedLayers[b];
                            try
                            {
                                bool ign = (bool)igMi.Invoke(null, new object[] { la, lb });
                                if (ign)
                                {
                                    sb.AppendLine("    " + la + "(" + LayerMask.LayerToName(la) + ") x " + lb + "(" + LayerMask.LayerToName(lb) + ")");
                                    pairs++;
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                    if (pairs == 0) sb.AppendLine("    (none)");
                }
            }
            else sb.AppendLine("  UnityEngine.Physics not found.");
            sb.AppendLine();

            sb.AppendLine("[Data/Managed DLLs]");
            string managedDir = Path.Combine(Application.dataPath, "Managed");
            ListDirFiles(sb, managedDir, "*.dll", 120);
            sb.AppendLine();

            sb.AppendLine("[BepInEx/plugins]");
            ListDirTree(sb, Paths.PluginPath, 2, 120);
            sb.AppendLine();

            sb.AppendLine("[Game Root (top 2 levels)]");
            try
            {
                DirectoryInfo dataDir = new DirectoryInfo(Application.dataPath);
                string rootDir = dataDir.Parent != null ? dataDir.Parent.FullName : Application.dataPath;
                ListDirTree(sb, rootDir, 2, 140);
            }
            catch (Exception e) { sb.AppendLine("  err: " + e.Message); }
            sb.AppendLine();

            sb.AppendLine("[Scene Component Counts (top 80)]");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (GameObject go in AllSceneGameObjects())
            {
                Component[] cs = go.GetComponents<Component>();
                foreach (Component c in cs)
                {
                    if (c == null) { Inc(counts, "<MissingScript>"); continue; }
                    Type ct = c.GetType();
                    string k = IsGameType(ct) ? "[GAME] " + ct.FullName : ct.Name;
                    Inc(counts, k);
                }
            }
            WriteTopCounts(sb, counts, 80);
        }

        // ───────────── 01_assembly_types.txt ─────────────

        private static void WriteAssemblyTypes(StringBuilder sb, List<Assembly> gameAsms, List<Type> allGameTypes)
        {
            sb.AppendLine("=== ALL TYPES IN GAME ASSEMBLIES (" + allGameTypes.Count + ") ===");
            allGameTypes.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            foreach (Type t in allGameTypes)
            {
                string kind = t.IsEnum ? "enum" :
                              t.IsInterface ? "interface" :
                              t.IsValueType ? "struct" :
                              (t.IsAbstract && t.IsSealed) ? "static class" :
                              t.IsAbstract ? "abstract class" : "class";
                string bs = (t.BaseType != null && t.BaseType != typeof(object) && t.BaseType != typeof(ValueType) && t.BaseType != typeof(Enum))
                    ? " : " + ShortTypeName(t.BaseType) : "";
                string tp = IsThirdPartyType(t) ? " [3rd]" : "";
                sb.AppendLine(kind + " " + t.FullName + bs + tp + "  (" + t.Assembly.GetName().Name + ")");
                if (t.IsEnum && !IsThirdPartyType(t))
                {
                    try
                    {
                        string[] names = Enum.GetNames(t);
                        Array vals = Enum.GetValues(t);
                        var parts = new List<string>();
                        for (int i = 0; i < names.Length && i < 40; i++)
                            parts.Add(names[i] + "=" + Convert.ToInt64(vals.GetValue(i), CultureInfo.InvariantCulture));
                        sb.AppendLine("    values: " + string.Join(", ", parts.ToArray()));
                    }
                    catch (Exception) { }
                }
            }
        }

        // ───────────── 02_key_classes_api.txt & 02b_all_game_api.txt ─────────────

        private static void WriteKeyClassesApi(StringBuilder sb, HashSet<Type> keyTypes)
        {
            var list = new List<Type>(keyTypes);
            list.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            sb.AppendLine("=== KEY CLASSES FULL API (" + list.Count + " types) ===");
            sb.AppendLine("Includes keyword matches + Trolleybus/Tram/Path base/field types + components found live on vehicle/wires/managers.");
            sb.AppendLine();
            foreach (Type t in list)
            {
                AppendTypeApi(sb, t);
            }
        }

        private static void WriteAllGameApi(StringBuilder sb, List<Type> allGameTypes)
        {
            var list = new List<Type>();
            foreach (Type t in allGameTypes)
            {
                if (!IsThirdPartyType(t)) list.Add(t);
            }
            list.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            sb.AppendLine("=== ALL NON-THIRD-PARTY GAME TYPES API (" + list.Count + " types) ===");
            sb.AppendLine();
            int truncated = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (sb.Length > MaxAllGameApiChars)
                {
                    truncated = list.Count - i;
                    break;
                }
                AppendTypeApi(sb, list[i]);
            }
            if (truncated > 0)
                sb.AppendLine("... TRUNCATED (" + truncated + " remaining types exceeded 4 MB cap).");
        }

        private static void AppendTypeApi(StringBuilder sb, Type t)
        {
            string kind = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" : "class";
            string bs = t.BaseType != null ? " : " + ShortTypeName(t.BaseType) : "";
            Type[] ifaces = null;
            try { ifaces = t.GetInterfaces(); } catch (Exception) { }
            string ifaceStr = "";
            if (ifaces != null && ifaces.Length > 0)
            {
                var il = new List<string>();
                foreach (Type ix in ifaces) il.Add(ShortTypeName(ix));
                ifaceStr = " [" + string.Join(", ", il.ToArray()) + "]";
            }
            sb.AppendLine("------------------------------------------------------------");
            sb.AppendLine(kind + " " + t.FullName + bs + ifaceStr);

            if (t.IsEnum)
            {
                try
                {
                    string[] names = Enum.GetNames(t);
                    Array vals = Enum.GetValues(t);
                    for (int i = 0; i < names.Length; i++)
                        sb.AppendLine("  " + names[i] + " = " + Convert.ToInt64(vals.GetValue(i), CultureInfo.InvariantCulture));
                }
                catch (Exception) { }
                return;
            }

            try
            {
                FieldInfo[] fields = t.GetFields(AllFlags);
                if (fields.Length > 0)
                {
                    sb.AppendLine("  Fields:");
                    foreach (FieldInfo f in fields)
                    {
                        string vis = f.IsPublic ? "pub" : f.IsFamily ? "prot" : f.IsPrivate ? "priv" : "int";
                        string mods = (f.IsStatic ? " static" : "") + (f.IsLiteral ? " const" : f.IsInitOnly ? " ro" : "");
                        string def = "";
                        if (f.IsLiteral)
                        {
                            try { def = " = " + FormatValue(f.GetRawConstantValue(), 0); } catch (Exception) { }
                        }
                        sb.AppendLine("    " + vis + mods + " " + ShortTypeName(f.FieldType) + " " + f.Name + def);
                    }
                }
            }
            catch (Exception e) { sb.AppendLine("  Fields err: " + e.Message); }

            try
            {
                PropertyInfo[] props = t.GetProperties(AllFlags);
                if (props.Length > 0)
                {
                    sb.AppendLine("  Properties:");
                    foreach (PropertyInfo p in props)
                    {
                        MethodInfo g = p.GetGetMethod(true);
                        MethodInfo s = p.GetSetMethod(true);
                        string acc = (g != null ? (g.IsPublic ? "get;" : "pget;") : "") +
                                     (s != null ? (s.IsPublic ? "set;" : "pset;") : "");
                        bool isStat = (g != null && g.IsStatic) || (s != null && s.IsStatic);
                        sb.AppendLine("    " + (isStat ? "static " : "") + ShortTypeName(p.PropertyType) + " " + p.Name + " { " + acc + " }");
                    }
                }
            }
            catch (Exception e) { sb.AppendLine("  Properties err: " + e.Message); }

            try
            {
                ConstructorInfo[] ctors = t.GetConstructors(AllFlags);
                foreach (ConstructorInfo c in ctors)
                {
                    if (c.GetParameters().Length == 0 && c.IsPublic) continue;
                    sb.AppendLine("    ctor(" + FormatParams(c.GetParameters()) + ")");
                }
            }
            catch (Exception) { }

            try
            {
                MethodInfo[] methods = t.GetMethods(AllFlags);
                var real = new List<MethodInfo>();
                foreach (MethodInfo m in methods)
                {
                    if (m.IsSpecialName) continue;
                    real.Add(m);
                }
                if (real.Count > 0)
                {
                    sb.AppendLine("  Methods:");
                    foreach (MethodInfo m in real)
                    {
                        string vis = m.IsPublic ? "pub" : m.IsFamily ? "prot" : m.IsPrivate ? "priv" : "int";
                        string mods = (m.IsStatic ? " static" : "") + (m.IsVirtual && !m.IsFinal ? " virt" : "") + (m.IsAbstract ? " abs" : "");
                        sb.AppendLine("    " + vis + mods + " " + ShortTypeName(m.ReturnType) + " " + m.Name + "(" + FormatParams(m.GetParameters()) + ")");
                    }
                }
            }
            catch (Exception e) { sb.AppendLine("  Methods err: " + e.Message); }
        }

        // ───────────── 03_scene_hierarchy.txt ─────────────

        private static void WriteSceneHierarchy(StringBuilder sb, HashSet<Type> extraTypes)
        {
            sb.AppendLine("=== SCENE HIERARCHY (active + inactive) ===");
            sb.AppendLine();

            var byScene = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            var sceneOrder = new List<string>();
            var seenIds = new HashSet<int>();

            // Сначала все корни из загруженных сцен (включая выключенные объекты!)
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene sc = SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                string key = (string.IsNullOrEmpty(sc.name) ? "<unnamed>" : sc.name) + " (buildIndex=" + sc.buildIndex + ")";
                List<Transform> list;
                if (!byScene.TryGetValue(key, out list))
                {
                    list = new List<Transform>();
                    byScene[key] = list;
                    sceneOrder.Add(key);
                }
                GameObject[] roots = sc.GetRootGameObjects();
                foreach (GameObject go in roots)
                {
                    if (go != null && seenIds.Add(go.GetInstanceID()))
                        list.Add(go.transform);
                }
            }

            // Затем DontDestroyOnLoad корни через FindObjectsOfType
            foreach (Transform t in Object.FindObjectsOfType<Transform>())
            {
                if (t == null || t.parent != null) continue;
                if (!seenIds.Add(t.gameObject.GetInstanceID())) continue;
                Scene sc = t.gameObject.scene;
                string key = sc.IsValid()
                    ? (string.IsNullOrEmpty(sc.name) ? "<unnamed>" : sc.name) + " (buildIndex=" + sc.buildIndex + ")"
                    : "<invalid>";
                List<Transform> list;
                if (!byScene.TryGetValue(key, out list))
                {
                    list = new List<Transform>();
                    byScene[key] = list;
                    sceneOrder.Add(key);
                }
                list.Add(t);
            }

            int lines = 0;
            foreach (string sk in sceneOrder)
            {
                List<Transform> roots = byScene[sk];
                sb.AppendLine("## Scene: " + sk + " | roots: " + roots.Count);
                foreach (Transform r in roots)
                {
                    if (lines >= MaxHierarchyLines)
                    {
                        sb.AppendLine("... (hierarchy line cap " + MaxHierarchyLines + " reached)");
                        return;
                    }
                    DumpHierarchyNode(r, 0, sb, ref lines, extraTypes);
                }
                sb.AppendLine();
            }
        }

        private static void DumpHierarchyNode(Transform t, int depth, StringBuilder sb, ref int lines, HashSet<Type> extraTypes)
        {
            if (t == null || lines >= MaxHierarchyLines || depth > MaxHierarchyDepth) return;
            lines++;
            sb.Append(' ', depth * 2);
            sb.Append(t.name);
            if (!t.gameObject.activeSelf) sb.Append(" [off]");
            if (t.gameObject.layer != 0) sb.Append(" [L=" + t.gameObject.layer + ":" + LayerMask.LayerToName(t.gameObject.layer) + "]");
            if (t.gameObject.tag != "Untagged") sb.Append(" [T=" + t.gameObject.tag + "]");
            sb.Append(" pos=").Append(FmtVec(t.position));
            if (t.childCount > 0) sb.Append(" ch=").Append(t.childCount);

            Component[] cs = t.GetComponents<Component>();
            var cNames = new List<string>();
            foreach (Component c in cs)
            {
                if (c == null) { cNames.Add("<missing>"); continue; }
                if (c is Transform) continue;
                Type ct = c.GetType();
                string tag = ct.Name;
                if (IsGameType(ct))
                {
                    tag = "*" + tag;
                    if (extraTypes != null && depth <= 2) extraTypes.Add(ct);
                }
                if (ct.Name == "MeshFilter")
                {
                    MeshFilter mf = c as MeshFilter;
                    if (mf != null && mf.sharedMesh != null) tag += "(" + mf.sharedMesh.vertexCount + "v)";
                }
                else if (ct.Name == "LineRenderer")
                {
                    LineRenderer lr = c as LineRenderer;
                    if (lr != null) tag += "(" + lr.positionCount + "pts)";
                }
                cNames.Add(tag);
            }
            if (cNames.Count > 0) sb.Append(" {" + string.Join(", ", cNames.ToArray()) + "}");
            sb.AppendLine();

            if (depth == MaxHierarchyDepth && t.childCount > 0) return;

            // Схлопываем однотипных соседей с одинаковым префиксом (например Tree_1, Tree_2, ...)
            var prefixCount = new Dictionary<string, int>(StringComparer.Ordinal);
            var prefixFirstShown = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < t.childCount; i++)
            {
                Transform ch = t.GetChild(i);
                string pref = CollapsePrefix(ch.name);
                int c;
                prefixCount.TryGetValue(pref, out c);
                prefixCount[pref] = c + 1;
            }
            for (int i = 0; i < t.childCount; i++)
            {
                if (lines >= MaxHierarchyLines) return;
                Transform ch = t.GetChild(i);
                string pref = CollapsePrefix(ch.name);
                int total = prefixCount[pref];
                int shown;
                prefixFirstShown.TryGetValue(pref, out shown);
                if (total > 8 && shown >= 2)
                {
                    if (shown == 2)
                    {
                        lines++;
                        sb.Append(' ', (depth + 1) * 2);
                        sb.AppendLine("... [+" + (total - 2) + " more siblings like '" + pref + "*']");
                    }
                    prefixFirstShown[pref] = shown + 1;
                    continue;
                }
                prefixFirstShown[pref] = shown + 1;
                DumpHierarchyNode(ch, depth + 1, sb, ref lines, extraTypes);
            }
        }

        // ───────────── 04_vehicles_and_poles.txt ─────────────

        private static void WriteVehiclesAndPoles(StringBuilder sb, HashSet<Type> extraTypes)
        {
            sb.AppendLine("=== VEHICLES, SHTANGI / POLES & LIVE COMPONENT VALUES ===");
            sb.AppendLine();

            var targets = new List<Component>();
            Type trolleyType = FindGameTypeByExactName("Trolleybus");
            Type tramType = FindGameTypeByExactName("Tram");

            if (trolleyType != null)
            {
                extraTypes.Add(trolleyType);
                var list = new List<Component>();
                foreach (Object o in Object.FindObjectsOfType(trolleyType))
                {
                    Component c = o as Component;
                    if (c != null) list.Add(c);
                }
                sb.AppendLine("Trolleybus instances found: " + list.Count);
                list.Sort((a, b) =>
                {
                    int actA = IsActiveControl(a) ? 0 : 1;
                    int actB = IsActiveControl(b) ? 0 : 1;
                    if (actA != actB) return actA.CompareTo(actB);
                    return DistToCam(a.transform).CompareTo(DistToCam(b.transform));
                });
                for (int i = 0; i < list.Count; i++)
                {
                    sb.AppendLine("  [" + i + "] " + GetPath(list[i].transform) +
                                  " | dist=" + DistToCam(list[i].transform).ToString("F1", CultureInfo.InvariantCulture) + "m" +
                                  " | activeControl=" + IsActiveControl(list[i]));
                }
                for (int i = 0; i < list.Count && i < 2; i++) targets.Add(list[i]);
            }
            else sb.AppendLine("Class 'Trolleybus' not found in loaded assemblies.");

            if (tramType != null)
            {
                extraTypes.Add(tramType);
                var list = new List<Component>();
                foreach (Object o in Object.FindObjectsOfType(tramType))
                {
                    Component c = o as Component;
                    if (c != null) list.Add(c);
                }
                sb.AppendLine("Tram instances found: " + list.Count);
                if (list.Count > 0)
                {
                    list.Sort((a, b) => DistToCam(a.transform).CompareTo(DistToCam(b.transform)));
                    targets.Add(list[0]);
                }
            }
            sb.AppendLine();

            if (targets.Count == 0)
            {
                sb.AppendLine("No live Trolleybus/Tram objects in current scene (probably main menu).");
                return;
            }

            var externalRefs = new List<ExternalRef>();
            var seenExt = new HashSet<int>();
            var vehicleRoots = new List<Transform>();

            foreach (Component v in targets)
            {
                Transform root = GuessWrapper(v.transform, v.GetType());
                vehicleRoots.Add(root);
                sb.AppendLine("============================================================");
                sb.AppendLine("VEHICLE: " + GetPath(v.transform) + " (" + v.GetType().FullName + ")");
                sb.AppendLine("ROOT: " + GetPath(root) + " | pos=" + FmtVec(root.position) + " | rot=" + FmtVec(root.eulerAngles));
                sb.AppendLine();

                int nodes = 0;
                DumpVehicleNode(root, root, 0, sb, ref nodes, extraTypes, externalRefs, seenExt, vehicleRoots);
                sb.AppendLine("Total nodes dumped for vehicle: " + nodes);
                sb.AppendLine();
            }

            // Дампим внешние объекты, на которые ссылаются скрипты ТС и штанг (например, текущий провод КС!)
            sb.AppendLine("============================================================");
            sb.AppendLine("=== EXTERNAL OBJECTS REFERENCED BY VEHICLE / POLE SCRIPTS (" + externalRefs.Count + ") ===");
            sb.AppendLine();
            int extCount = 0;
            foreach (ExternalRef er in externalRefs)
            {
                if (extCount >= 40)
                {
                    sb.AppendLine("... (capped at 40 external refs, total " + externalRefs.Count + ")");
                    break;
                }
                extCount++;
                sb.AppendLine("--- Ref: " + er.SourceInfo + " -> " + er.TargetDesc + " ---");
                Transform tr = er.TargetTransform;
                if (tr != null)
                {
                    sb.AppendLine("  path: " + GetPath(tr) + " | layer=" + tr.gameObject.layer + "(" + LayerMask.LayerToName(tr.gameObject.layer) + ") | tag=" + tr.gameObject.tag + " | active=" + tr.gameObject.activeInHierarchy);
                    sb.AppendLine("  pos=" + FmtVec(tr.position) + " rot=" + FmtVec(tr.eulerAngles) + " scale=" + FmtVec(tr.lossyScale));
                    DumpAllComponentsBriefAndDetailed(tr.gameObject, "  ", sb, extraTypes, null, null, null, false);
                    if (tr.parent != null)
                    {
                        sb.AppendLine("  PARENT: " + GetPath(tr.parent) + " (children=" + tr.parent.childCount + ")");
                        DumpAllComponentsBriefAndDetailed(tr.parent.gameObject, "    ", sb, extraTypes, null, null, null, false);
                        int sibShown = 0;
                        for (int i = 0; i < tr.parent.childCount && sibShown < 3; i++)
                        {
                            Transform sib = tr.parent.GetChild(i);
                            if (sib == tr) continue;
                            sibShown++;
                            sb.AppendLine("    SIBLING: " + sib.name + " pos=" + FmtVec(sib.position) + " [" + ComponentListStr(sib.gameObject) + "]");
                        }
                    }
                }
                else if (er.TargetObj != null)
                {
                    sb.AppendLine("  non-Transform Object: " + er.TargetObj.GetType().FullName + " name=" + er.TargetObj.name);
                    if (!(er.TargetObj is Mesh) && !(er.TargetObj is Material) && !(er.TargetObj is Texture))
                        DumpObjectFields(er.TargetObj, "  ", sb, 0, null, null, null, false);
                }
                sb.AppendLine();
            }
        }

        private class ExternalRef
        {
            public string SourceInfo;
            public string TargetDesc;
            public Transform TargetTransform;
            public Object TargetObj;
        }

        private static void DumpVehicleNode(
            Transform root,
            Transform t,
            int depth,
            StringBuilder sb,
            ref int nodes,
            HashSet<Type> extraTypes,
            List<ExternalRef> extRefs,
            HashSet<int> seenExt,
            List<Transform> vehicleRoots)
        {
            if (t == null || nodes > 900 || depth > 14) return;
            nodes++;
            string indent = new string(' ', depth * 2);
            sb.Append(indent).Append(t.name);
            if (!t.gameObject.activeSelf) sb.Append(" [off]");
            if (t.gameObject.layer != 0) sb.Append(" [L=" + t.gameObject.layer + ":" + LayerMask.LayerToName(t.gameObject.layer) + "]");
            if (t.gameObject.tag != "Untagged") sb.Append(" [T=" + t.gameObject.tag + "]");
            sb.Append(" lpos=").Append(FmtVec(t.localPosition));
            sb.Append(" lrot=").Append(FmtVec(t.localEulerAngles));
            sb.Append(" lsc=").Append(FmtVec(t.localScale));
            if (depth <= 2) sb.Append(" wpos=").Append(FmtVec(t.position));
            sb.AppendLine();

            bool isPoleNode = ContainsAny(t.name, new[] { "shtang", "pole", "pant", "head", "bashmak", "shoe", "rope", "wire", "trolley" });
            DumpAllComponentsBriefAndDetailed(t.gameObject, indent + "  ", sb, extraTypes, extRefs, seenExt, vehicleRoots, isPoleNode || depth == 0);

            for (int i = 0; i < t.childCount; i++)
                DumpVehicleNode(root, t.GetChild(i), depth + 1, sb, ref nodes, extraTypes, extRefs, seenExt, vehicleRoots);
        }

        private static void DumpAllComponentsBriefAndDetailed(
            GameObject go,
            string indent,
            StringBuilder sb,
            HashSet<Type> extraTypes,
            List<ExternalRef> extRefs,
            HashSet<int> seenExt,
            List<Transform> vehicleRoots,
            bool alwaysFollowRefs)
        {
            foreach (Component c in go.GetComponents<Component>())
            {
                if (c == null) { sb.AppendLine(indent + "<MissingScript>"); continue; }
                if (c is Transform) continue;
                Type ct = c.GetType();
                string tn = ct.Name;

                if (c is MeshFilter)
                {
                    MeshFilter mf = (MeshFilter)c;
                    Mesh m = mf.sharedMesh;
                    sb.AppendLine(indent + "MeshFilter: " + (m != null
                        ? m.name + " verts=" + m.vertexCount + " sub=" + m.subMeshCount + " bounds=" + FmtBounds(m.bounds)
                        : "null"));
                }
                else if (c is MeshRenderer)
                {
                    MeshRenderer mr = (MeshRenderer)c;
                    sb.AppendLine(indent + "MeshRenderer: enabled=" + mr.enabled + " mats=" + FormatMaterials(mr.sharedMaterials));
                }
                else if (c is SkinnedMeshRenderer)
                {
                    SkinnedMeshRenderer sk = (SkinnedMeshRenderer)c;
                    Mesh m = sk.sharedMesh;
                    sb.AppendLine(indent + "SkinnedMeshRenderer: enabled=" + sk.enabled + " mesh=" + (m != null ? m.name + "(" + m.vertexCount + "v)" : "null") +
                                  " mats=" + FormatMaterials(sk.sharedMaterials));
                }
                else if (c is LineRenderer)
                {
                    DumpLineRenderer((LineRenderer)c, indent, sb);
                }
                else if (c is Camera)
                {
                    DumpCamera((Camera)c, indent, sb);
                }
                else if (c is Light)
                {
                    DumpLight((Light)c, indent, sb);
                }
                else if (IsPhysicsComponent(ct))
                {
                    DumpPhysicsComponent(c, indent, sb);
                }
                else if (IsGameType(ct))
                {
                    if (extraTypes != null) extraTypes.Add(ct);
                    Behaviour bh = c as Behaviour;
                    string en = bh != null ? " enabled=" + bh.enabled : "";
                    sb.AppendLine(indent + "[GAME] " + ct.FullName + en);
                    DumpObjectFields(c, indent + "  ", sb, 0, extRefs, seenExt, vehicleRoots, alwaysFollowRefs || IsPoleOrWireType(ct));
                }
                else
                {
                    Behaviour bh = c as Behaviour;
                    string en = bh != null ? " enabled=" + bh.enabled : "";
                    sb.AppendLine(indent + tn + en);
                }
            }
        }

        private static void DumpObjectFields(
            object obj,
            string indent,
            StringBuilder sb,
            int depth,
            List<ExternalRef> extRefs,
            HashSet<int> seenExt,
            List<Transform> vehicleRoots,
            bool followAllRefs)
        {
            if (obj == null || depth > 2) return;
            Type t = obj.GetType();
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            for (Type cur = t; cur != null && cur != typeof(MonoBehaviour) && cur != typeof(Behaviour) && cur != typeof(Component) && cur != typeof(ScriptableObject) && cur != typeof(Object) && cur != typeof(object); cur = cur.BaseType)
            {
                FieldInfo[] fields = cur.GetFields(AllFlags);
                foreach (FieldInfo f in fields)
                {
                    if (f.IsStatic || f.IsLiteral) continue;
                    string key = cur.Name + "." + f.Name;
                    if (!seenNames.Add(key)) continue;
                    object val = null;
                    try { val = f.GetValue(obj); }
                    catch (Exception e) { sb.AppendLine(indent + f.Name + ": <err " + e.Message + ">"); continue; }

                    sb.AppendLine(indent + ShortTypeName(f.FieldType) + " " + f.Name + " = " + FormatValue(val, 1));

                    if (extRefs != null && val != null && (followAllRefs || ContainsAny(f.Name, ExternalRefFieldTokens)))
                    {
                        CollectExternalRefsFromValue(val, t.Name + "." + f.Name, extRefs, seenExt, vehicleRoots);
                    }
                }
            }
        }

        private static void CollectExternalRefsFromValue(object val, string source, List<ExternalRef> extRefs, HashSet<int> seenExt, List<Transform> vehicleRoots)
        {
            if (val == null || extRefs.Count >= 50) return;
            Object uo = val as Object;
            if (uo != null)
            {
                string utn = uo.GetType().Name;
                if (uo is Mesh || uo is Material || uo is Texture || uo is Shader ||
                    utn == "AudioClip" || utn == "AnimationClip" || utn == "Font" ||
                    utn == "PhysicMaterial" || utn == "PhysicsMaterial" || utn == "RuntimeAnimatorController") return;
                Transform tr = null;
                Component comp = uo as Component;
                GameObject go = uo as GameObject;
                if (comp != null) tr = comp.transform;
                else if (go != null) tr = go.transform;
                if (tr != null && IsInsideAny(tr, vehicleRoots)) return;
                if (seenExt.Add(uo.GetInstanceID()))
                {
                    extRefs.Add(new ExternalRef
                    {
                        SourceInfo = source,
                        TargetDesc = uo.GetType().Name + " '" + uo.name + "' (id=" + uo.GetInstanceID() + ")",
                        TargetTransform = tr,
                        TargetObj = uo
                    });
                }
                return;
            }
            IEnumerable en = val as IEnumerable;
            if (en != null && !(val is string))
            {
                int k = 0;
                foreach (object item in en)
                {
                    if (k++ >= 6) break;
                    CollectExternalRefsFromValue(item, source + "[" + (k - 1) + "]", extRefs, seenExt, vehicleRoots);
                }
            }
        }

        // ───────────── 05_wires_roads_layers_tags.txt ─────────────

        private static void WriteWiresRoadsLayersTags(StringBuilder sb, HashSet<Type> extraTypes)
        {
            sb.AppendLine("=== OVERHEAD WIRES, ROADS, PATHS, LAYERS, TAGS & SPAWN POINTS ===");
            sb.AppendLine();

            List<GameObject> allGos = AllSceneGameObjects();

            // 1. По слоям (кроме Default=0)
            sb.AppendLine("## 1. Objects by Layer (non-Default)");
            var byLayer = new Dictionary<int, List<GameObject>>();
            foreach (GameObject go in allGos)
            {
                if (go.layer == 0) continue;
                List<GameObject> l;
                if (!byLayer.TryGetValue(go.layer, out l)) { l = new List<GameObject>(); byLayer[go.layer] = l; }
                l.Add(go);
            }
            var layerKeys = new List<int>(byLayer.Keys);
            layerKeys.Sort();
            foreach (int lk in layerKeys)
            {
                List<GameObject> l = byLayer[lk];
                sb.AppendLine("  Layer " + lk + " (" + LayerMask.LayerToName(lk) + "): " + l.Count + " objects");
                for (int i = 0; i < l.Count && i < 8; i++)
                {
                    GameObject go = l[i];
                    sb.AppendLine("    - " + GetPath(go.transform) + " pos=" + FmtVec(go.transform.position) + " [" + ComponentListStr(go) + "]");
                }
            }
            if (layerKeys.Count == 0) sb.AppendLine("  (all objects are on Layer 0 Default)");
            sb.AppendLine();

            // 2. По тегам (кроме Untagged)
            sb.AppendLine("## 2. Objects by Tag (non-Untagged)");
            var byTag = new Dictionary<string, List<GameObject>>(StringComparer.Ordinal);
            foreach (GameObject go in allGos)
            {
                if (string.IsNullOrEmpty(go.tag) || go.tag == "Untagged") continue;
                List<GameObject> l;
                if (!byTag.TryGetValue(go.tag, out l)) { l = new List<GameObject>(); byTag[go.tag] = l; }
                l.Add(go);
            }
            var tagKeys = new List<string>(byTag.Keys);
            tagKeys.Sort(StringComparer.Ordinal);
            foreach (string tk in tagKeys)
            {
                List<GameObject> l = byTag[tk];
                sb.AppendLine("  Tag \"" + tk + "\": " + l.Count + " objects");
                for (int i = 0; i < l.Count && i < 8; i++)
                {
                    GameObject go = l[i];
                    sb.AppendLine("    - " + GetPath(go.transform) + " L=" + go.layer + "(" + LayerMask.LayerToName(go.layer) + ") pos=" + FmtVec(go.transform.position) + " [" + ComponentListStr(go) + "]");
                }
            }
            if (tagKeys.Count == 0) sb.AppendLine("  (all objects are Untagged)");
            sb.AppendLine();

            // 3. Все LineRenderer (частый способ хранения/отрисовки проводов КС)
            sb.AppendLine("## 3. LineRenderers (active + inactive)");
            var lrGroups = new Dictionary<string, List<LineRenderer>>(StringComparer.Ordinal);
            foreach (GameObject go in allGos)
            {
                LineRenderer lr = go.GetComponent<LineRenderer>();
                if (lr == null) continue;
                string pk = lr.transform.parent != null ? lr.transform.parent.name : "<root>";
                List<LineRenderer> list;
                if (!lrGroups.TryGetValue(pk, out list)) { list = new List<LineRenderer>(); lrGroups[pk] = list; }
                list.Add(lr);
            }
            if (lrGroups.Count == 0) sb.AppendLine("  (none)");
            foreach (var kv in lrGroups)
            {
                sb.AppendLine("  Parent '" + kv.Key + "': " + kv.Value.Count + " LineRenderers");
                for (int i = 0; i < kv.Value.Count && i < 3; i++)
                {
                    LineRenderer lr = kv.Value[i];
                    sb.AppendLine("    - " + GetPath(lr.transform) + " L=" + lr.gameObject.layer + "(" + LayerMask.LayerToName(lr.gameObject.layer) + ") T=" + lr.gameObject.tag);
                    DumpLineRenderer(lr, "      ", sb);
                }
            }
            sb.AppendLine();

            // 4. Экземпляры класса Path из Assembly-CSharp (упоминался в MTS_CustomTrolley!)
            sb.AppendLine("## 4. Live instances of game class 'Path'");
            Type pathType = FindGameTypeByExactName("Path");
            if (pathType != null && typeof(Component).IsAssignableFrom(pathType))
            {
                extraTypes.Add(pathType);
                Object[] objs = Object.FindObjectsOfType(pathType);
                sb.AppendLine("  Found: " + objs.Length);
                for (int i = 0; i < objs.Length && i < 6; i++)
                {
                    Component c = objs[i] as Component;
                    if (c == null) continue;
                    sb.AppendLine("  [" + i + "] " + GetPath(c.transform) + " pos=" + FmtVec(c.transform.position));
                    DumpObjectFields(c, "    ", sb, 0, null, null, null, false);
                }
            }
            else if (pathType != null)
            {
                extraTypes.Add(pathType);
                sb.AppendLine("  Class 'Path' exists (" + pathType.FullName + "), base=" + ShortTypeName(pathType.BaseType) + " (not a Unity Component).");
            }
            else sb.AppendLine("  Class 'Path' not found.");
            sb.AppendLine();

            // 5. Объекты и компоненты по ключевым словам (провода, дороги, остановки, спавн, стрелки, маршруты, триггеры)
            sb.AppendLine("## 5. Scene objects matching wire/road/spawn/switch/route/stop/trigger keywords");
            var kwGroups = new Dictionary<string, List<GameObject>>(StringComparer.Ordinal);
            foreach (GameObject go in allGos)
            {
                bool match = ContainsAny(go.name, SceneObjectTokens) ||
                             (go.tag != "Untagged" && ContainsAny(go.tag, SceneObjectTokens));
                if (!match)
                {
                    foreach (Component c in go.GetComponents<Component>())
                    {
                        if (c == null) continue;
                        if (IsGameType(c.GetType()) && ContainsAny(c.GetType().Name, SceneObjectTokens))
                        {
                            match = true;
                            extraTypes.Add(c.GetType());
                            break;
                        }
                    }
                }
                if (!match) continue;
                string parentName = go.transform.parent != null ? CollapsePrefix(go.transform.parent.name) : "<root>";
                string gkey = parentName + " | " + CollapsePrefix(go.name) + " | L" + go.layer + " | " + go.tag;
                List<GameObject> l;
                if (!kwGroups.TryGetValue(gkey, out l)) { l = new List<GameObject>(); kwGroups[gkey] = l; }
                l.Add(go);
            }
            var gkeys = new List<string>(kwGroups.Keys);
            gkeys.Sort(StringComparer.Ordinal);
            int groupsShown = 0;
            foreach (string gk in gkeys)
            {
                if (groupsShown >= 140)
                {
                    sb.AppendLine("  ... (capped at 140 groups, total " + gkeys.Count + ")");
                    break;
                }
                groupsShown++;
                List<GameObject> list = kwGroups[gk];
                sb.AppendLine("  GROUP [" + gk + "] count=" + list.Count);
                for (int i = 0; i < list.Count && i < 2; i++)
                {
                    GameObject go = list[i];
                    sb.AppendLine("    - " + GetPath(go.transform) + " pos=" + FmtVec(go.transform.position) +
                                  " active=" + go.activeInHierarchy + " [" + ComponentListStr(go) + "]");
                    foreach (Component c in go.GetComponents<Component>())
                    {
                        if (c == null || c is Transform) continue;
                        Type ct = c.GetType();
                        if (IsGameType(ct) && !ct.Name.Equals("Trolleybus", StringComparison.Ordinal))
                        {
                            extraTypes.Add(ct);
                            sb.AppendLine("      [GAME] " + ct.FullName);
                            DumpObjectFields(c, "        ", sb, 0, null, null, null, false);
                        }
                        else if (IsPhysicsComponent(ct))
                        {
                            DumpPhysicsComponent(c, "      ", sb);
                        }
                        else if (c is MeshFilter)
                        {
                            Mesh m = ((MeshFilter)c).sharedMesh;
                            if (m != null)
                                sb.AppendLine("      MeshFilter: " + m.name + " verts=" + m.vertexCount + " bounds=" + FmtBounds(m.bounds));
                        }
                    }
                }
            }
        }

        // ───────────── 06_managers_ui_lighting_shaders.txt ─────────────

        private static void WriteManagersUiLightingShaders(StringBuilder sb, DumpOptions opt, HashSet<Type> extraTypes)
        {
            sb.AppendLine("=== MANAGERS, UI BUTTONS, CAMERAS, LIGHTS, SHADERS ===");
            sb.AppendLine();

            // 1. DontDestroyOnLoad roots
            sb.AppendLine("## 1. DontDestroyOnLoad Roots");
            int ddol = 0;
            foreach (Transform t in Object.FindObjectsOfType<Transform>())
            {
                if (t == null || t.parent != null) continue;
                if (t.gameObject.scene.name == "DontDestroyOnLoad")
                {
                    ddol++;
                    sb.AppendLine("  " + t.name + " [" + ComponentListStr(t.gameObject) + "]");
                    DumpAllComponentsBriefAndDetailed(t.gameObject, "    ", sb, extraTypes, null, null, null, false);
                }
            }
            if (ddol == 0) sb.AppendLine("  (none visible via FindObjectsOfType)");
            sb.AppendLine();

            // 2. Менеджеры, контроллеры, спавнеры, загрузчики, меню (active + inactive)
            sb.AppendLine("## 2. Scene Managers / Spawners / Loaders / Menu Scripts");
            string[] mgrTokens = { "manager", "controller", "spawner", "spawn", "loader", "load", "menu", "route", "scene", "game", "settings", "pool", "depot", "select", "hud", "pause", "traffic", "weather", "time" };
            int mgrCount = 0;
            foreach (GameObject go in AllSceneGameObjects())
            {
                foreach (Component comp in go.GetComponents<Component>())
                {
                    MonoBehaviour mb = comp as MonoBehaviour;
                    if (mb == null) continue;
                    Type ct = mb.GetType();
                    if (!IsGameType(ct)) continue;
                    if (ct.Name == "Trolleybus" || ct.Name == "Tram") continue;
                    if (!ContainsAny(ct.Name, mgrTokens)) continue;
                    extraTypes.Add(ct);
                    mgrCount++;
                    if (mgrCount > 60) continue;
                    string state = go.activeInHierarchy ? "" : " [GO off]";
                    sb.AppendLine("  [" + ct.FullName + "] on " + GetPath(mb.transform) + state + " (enabled=" + mb.enabled + ")");
                    DumpObjectFields(mb, "    ", sb, 0, null, null, null, false);
                }
            }
            if (mgrCount > 60) sb.AppendLine("  ... (total matched: " + mgrCount + ", shown 60)");
            sb.AppendLine();

            // 3. UI Buttons (Persistent onClick listeners — включая скрытые панели меню!)
            sb.AppendLine("## 3. UI Buttons (persistent onClick listeners, active + inactive)");
            Type btnType = FindTypeAnywhere("UnityEngine.UI.Button");
            if (btnType != null)
            {
                var btns = new List<Component>();
                var seenBtn = new HashSet<int>();
                foreach (GameObject go in AllSceneGameObjects())
                {
                    Component bc = go.GetComponent(btnType);
                    if (bc != null && seenBtn.Add(bc.GetInstanceID())) btns.Add(bc);
                }
                sb.AppendLine("  Total buttons (incl. inactive): " + btns.Count);
                int shown = 0;
                foreach (Component btn in btns)
                {
                    string label = TryGetButtonLabel(btn.gameObject);
                    string calls = TryGetUnityEventCalls(btn, "onClick");
                    if (string.IsNullOrEmpty(calls) && shown >= 25) continue;
                    shown++;
                    if (shown > 100) { sb.AppendLine("  ... (capped at 100)"); break; }
                    sb.AppendLine("  Button '" + btn.gameObject.name + "'" + (btn.gameObject.activeInHierarchy ? "" : " [off]") +
                                  " text=\"" + label + "\" path=" + GetPath(btn.transform));
                    if (!string.IsNullOrEmpty(calls)) sb.AppendLine("    onClick: " + calls);
                }
            }
            else sb.AppendLine("  UnityEngine.UI.Button type not found.");
            sb.AppendLine();

            // 4. Cameras
            sb.AppendLine("## 4. Cameras");
            Camera[] cams = Camera.allCameras;
            sb.AppendLine("  Camera.allCameras: " + cams.Length);
            foreach (Camera cam in cams)
            {
                if (cam == null) continue;
                sb.AppendLine("  " + GetPath(cam.transform) + (cam == Camera.main ? " [MAIN]" : ""));
                DumpCamera(cam, "    ", sb);
                DumpAllComponentsBriefAndDetailed(cam.gameObject, "    ", sb, extraTypes, null, null, null, false);
            }
            sb.AppendLine();

            // 5. Lights
            sb.AppendLine("## 5. Lights");
            Light[] lights = Object.FindObjectsOfType<Light>();
            sb.AppendLine("  Active lights: " + lights.Length);
            for (int i = 0; i < lights.Length && i < 20; i++)
            {
                sb.AppendLine("  " + GetPath(lights[i].transform));
                DumpLight(lights[i], "    ", sb);
            }
            sb.AppendLine();

            // 6. Shaders used in scene & loaded in memory
            sb.AppendLine("## 6. Shaders used by scene Renderers");
            var shaderCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Renderer r in Object.FindObjectsOfType<Renderer>())
            {
                if (r == null) continue;
                Material[] ms = null;
                try { ms = r.sharedMaterials; } catch (Exception) { }
                if (ms == null) continue;
                foreach (Material m in ms)
                {
                    if (m == null) continue;
                    string sn = m.shader != null ? m.shader.name : "<null shader>";
                    Inc(shaderCounts, sn);
                }
            }
            WriteTopCounts(sb, shaderCounts, 60);
            sb.AppendLine();

            sb.AppendLine("## 7. Loaded Shaders in Memory (FindObjectsOfTypeAll<Shader>, max 120)");
            try
            {
                Object[] shs = Resources.FindObjectsOfTypeAll(typeof(Shader));
                var names = new List<string>();
                foreach (Object o in shs)
                {
                    Shader s = o as Shader;
                    if (s != null) names.Add(s.name + (s.isSupported ? "" : " [unsupported]"));
                }
                names.Sort(StringComparer.Ordinal);
                sb.AppendLine("  Total loaded shaders: " + names.Count);
                for (int i = 0; i < names.Count && i < 120; i++) sb.AppendLine("  " + names[i]);
            }
            catch (Exception e) { sb.AppendLine("  err: " + e.Message); }
            sb.AppendLine();

            // 7. Опционально: префабы ТС в памяти
            if (opt.IncludePrefabScan)
            {
                sb.AppendLine("## 8. Prefab Scan (FindObjectsOfTypeAll for Trolleybus / Tram)");
                foreach (string tn in new[] { "Trolleybus", "Tram" })
                {
                    Type tt = FindGameTypeByExactName(tn);
                    if (tt == null) continue;
                    try
                    {
                        Object[] objs = Resources.FindObjectsOfTypeAll(tt);
                        sb.AppendLine("  " + tn + " total in memory: " + objs.Length);
                        int pref = 0;
                        foreach (Object o in objs)
                        {
                            Component c = o as Component;
                            if (c == null) continue;
                            bool isPrefab = !c.gameObject.scene.IsValid();
                            if (isPrefab)
                            {
                                pref++;
                                sb.AppendLine("    [PREFAB] " + c.gameObject.name + " children=" + c.transform.childCount);
                            }
                        }
                        sb.AppendLine("  " + tn + " prefabs (invalid scene): " + pref);
                    }
                    catch (Exception e) { sb.AppendLine("  err on " + tn + ": " + e.Message); }
                }
            }
        }

        // ───────────── 07_il_refs_key_classes.txt ─────────────

        private static void WriteIlRefs(StringBuilder sb, HashSet<Type> keyTypes)
        {
            var list = new List<Type>(keyTypes);
            list.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            sb.AppendLine("=== IL REFERENCES OF KEY CLASSES (" + list.Count + " types) ===");
            sb.AppendLine("Extracted strings, field accesses, method calls, and type tokens.");
            sb.AppendLine();

            int truncated = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (sb.Length > MaxIlRefsChars)
                {
                    truncated = list.Count - i;
                    break;
                }
                Type t = list[i];
                if (t.IsEnum || t.IsInterface || IsThirdPartyType(t)) continue;

                var typeBuf = new StringBuilder();
                try
                {
                    MethodInfo[] methods = t.GetMethods(AllFlags);
                    foreach (MethodInfo m in methods)
                    {
                        if (m.IsAbstract) continue;
                        IlRefScanner.AppendMethodRefs(m, typeBuf);
                    }
                    ConstructorInfo[] ctors = t.GetConstructors(AllFlags);
                    foreach (ConstructorInfo c in ctors)
                    {
                        IlRefScanner.AppendMethodRefs(c, typeBuf);
                    }
                }
                catch (Exception e)
                {
                    typeBuf.AppendLine("  err: " + e.Message);
                }

                if (typeBuf.Length > 0)
                {
                    sb.AppendLine("[" + t.FullName + "]");
                    sb.Append(typeBuf);
                    sb.AppendLine();
                }
            }
            if (truncated > 0)
                sb.AppendLine("... TRUNCATED (" + truncated + " remaining types exceeded 3 MB cap).");
        }

        // ───────────── живой снимок для записи поведения штанг (08_live_pole_watch.txt) ─────────────

        public static string CapturePoleWatchFrame(float elapsed)
        {
            var sb = new StringBuilder();
            sb.AppendLine("--- t=" + elapsed.ToString("F2", CultureInfo.InvariantCulture) + "s ---");
            Type tt = FindGameTypeByExactName("Trolleybus");
            if (tt == null) { sb.AppendLine("  Trolleybus type not found"); return sb.ToString(); }

            Component best = null;
            float bestD = float.MaxValue;
            foreach (Object o in Object.FindObjectsOfType(tt))
            {
                Component c = o as Component;
                if (c == null) continue;
                bool act = IsActiveControl(c);
                float d = DistToCam(c.transform);
                if (act) d -= 100000f;
                if (d < bestD) { bestD = d; best = c; }
            }
            if (best == null) { sb.AppendLine("  no Trolleybus in scene"); return sb.ToString(); }

            sb.AppendLine("  BUS: " + best.gameObject.name + " pos=" + FmtVec(best.transform.position) + " rot=" + FmtVec(best.transform.eulerAngles));
            // Поля Trolleybus (только скаляры, вектора, bool, ссылки)
            foreach (FieldInfo f in best.GetType().GetFields(InstAllFlags))
            {
                if (f.IsStatic || f.IsLiteral) continue;
                if (!ContainsAny(f.Name, new[] { "speed", "shtang", "pole", "pant", "wire", "provod", "power", "volt", "electr", "brake", "throt", "gas", "steer", "control", "attach", "drop", "slet", "contact", "line", "path", "node", "switch", "active", "on", "up", "down" }))
                    continue;
                try { sb.AppendLine("    " + f.Name + "=" + FormatValue(f.GetValue(best), 0)); } catch (Exception) { }
            }

            // Все дочерние узлы штанг/пантографов
            Transform root = GuessWrapper(best.transform, best.GetType());
            foreach (Transform ch in root.GetComponentsInChildren<Transform>(true))
            {
                if (!ContainsAny(ch.name, new[] { "shtang", "pole", "head", "bashmak", "shoe", "pant" })) continue;
                sb.AppendLine("  NODE " + ch.name + " lpos=" + FmtVec(ch.localPosition) + " lrot=" + FmtVec(ch.localEulerAngles) + " wpos=" + FmtVec(ch.position));
                foreach (Component c in ch.GetComponents<Component>())
                {
                    if (c == null || c is Transform || !IsGameType(c.GetType())) continue;
                    sb.Append("    [" + c.GetType().Name + "]");
                    int k = 0;
                    foreach (FieldInfo f in c.GetType().GetFields(InstAllFlags))
                    {
                        if (f.IsStatic || f.IsLiteral) continue;
                        if (k++ > 18) { sb.Append(" ..."); break; }
                        try { sb.Append(" " + f.Name + "=" + FormatValue(f.GetValue(c), 0)); } catch (Exception) { }
                    }
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        // ───────────── вспомогательные функции ─────────────

        private static List<Assembly> GetGameAssemblies()
        {
            var res = new List<Assembly>();
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.GetName().Name;
                if (IsSystemAssemblyName(n)) continue;
                res.Add(a);
            }
            res.Sort((a, b) => string.CompareOrdinal(a.GetName().Name, b.GetName().Name));
            return res;
        }

        private static bool IsSystemAssemblyName(string n)
        {
            if (string.IsNullOrEmpty(n)) return true;
            foreach (string p in SystemAssemblyPrefixes)
                if (n.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool IsGameType(Type t)
        {
            if (t == null || t.Assembly == null) return false;
            if (IsSystemAssemblyName(t.Assembly.GetName().Name)) return false;
            if (IsThirdPartyType(t)) return false;
            return true;
        }

        private static bool IsThirdPartyType(Type t)
        {
            string ns = t.Namespace ?? "";
            foreach (string p in ThirdPartyNamespaces)
                if (ns == p || ns.StartsWith(p + ".", StringComparison.Ordinal)) return true;
            return false;
        }

        private static List<Type> CollectTypes(List<Assembly> asms)
        {
            var res = new List<Type>();
            foreach (Assembly a in asms)
            {
                Type[] ts;
                try { ts = a.GetTypes(); }
                catch (ReflectionTypeLoadException e) { ts = e.Types; }
                catch (Exception) { continue; }
                foreach (Type t in ts)
                {
                    if (t == null) continue;
                    // Пропускаем сгенерированные замыкания <>c__DisplayClass
                    if (t.Name.StartsWith("<", StringComparison.Ordinal)) continue;
                    res.Add(t);
                }
            }
            return res;
        }

        private static bool IsKeyType(Type t)
        {
            if (IsThirdPartyType(t)) return false;
            string n = t.FullName ?? t.Name;
            return ContainsAny(n, KeyClassTokens);
        }

        private static void ExpandRelatedTypes(HashSet<Type> keyTypes, List<Type> allGameTypes)
        {
            var gameSet = new HashSet<Type>(allGameTypes);
            var seeds = new List<Type>(keyTypes);
            // Для ключевых и базовых типов Trolleybus/Tram/Path подтягиваем базовые классы и типы полей (глубина 2)
            for (int depth = 0; depth < 2; depth++)
            {
                var added = new List<Type>();
                foreach (Type t in seeds)
                {
                    if (t == null || t.IsEnum) continue;
                    if (t.BaseType != null && gameSet.Contains(t.BaseType) && !IsThirdPartyType(t.BaseType))
                    {
                        if (keyTypes.Add(t.BaseType)) added.Add(t.BaseType);
                    }
                    // Поля расширяем для всех ключевых классов только в 1-ю волну или для Trolleybus/Tram/Path
                    bool expandFields = depth == 0 || t.Name == "Trolleybus" || t.Name == "Tram" || t.Name == "Path";
                    if (!expandFields) continue;
                    try
                    {
                        foreach (FieldInfo f in t.GetFields(AllFlags))
                        {
                            Type ft = UnwrapType(f.FieldType);
                            if (ft != null && gameSet.Contains(ft) && !IsThirdPartyType(ft))
                            {
                                if (keyTypes.Add(ft)) added.Add(ft);
                            }
                        }
                    }
                    catch (Exception) { }
                }
                seeds = added;
                if (seeds.Count == 0) break;
            }
        }

        private static Type UnwrapType(Type t)
        {
            if (t == null) return null;
            if (t.IsArray) return UnwrapType(t.GetElementType());
            if (t.IsGenericType)
            {
                Type[] args = t.GetGenericArguments();
                if (args.Length == 1) return UnwrapType(args[0]);
            }
            return t;
        }

        private static Type FindTypeAnywhere(string fullName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { t = a.GetType(fullName, false); } catch (Exception) { }
                if (t != null) return t;
            }
            return null;
        }

        private static Type FindGameTypeByExactName(string name)
        {
            foreach (Assembly a in GetGameAssemblies())
            {
                Type[] ts;
                try { ts = a.GetTypes(); }
                catch (ReflectionTypeLoadException e) { ts = e.Types; }
                catch (Exception) { continue; }
                foreach (Type t in ts)
                    if (t != null && t.DeclaringType == null && t.Name == name) return t;
            }
            return null;
        }

        private static bool IsActiveControl(Component c)
        {
            try
            {
                Type t = c.GetType();
                FieldInfo f = t.GetField("activeControl", InstAllFlags);
                object v = f != null ? f.GetValue(c) : null;
                if (v == null)
                {
                    PropertyInfo p = t.GetProperty("activeControl", InstAllFlags);
                    if (p != null && p.GetIndexParameters().Length == 0) v = p.GetValue(c, null);
                }
                if (v is bool) return (bool)v;
                Object uo = v as Object;
                if (uo != null) return true;
                if (v is Object) return false;
                return v != null;
            }
            catch (Exception) { return false; }
        }

        private static bool IsPoleOrWireType(Type t)
        {
            return ContainsAny(t.Name, new[] { "shtang", "pole", "pant", "wire", "provod", "contact", "kontakt", "path", "switch", "strel", "splin", "trolley", "tram" });
        }

        private static bool IsPhysicsComponent(Type t)
        {
            string n = t.Name;
            return n == "Rigidbody" || n == "BoxCollider" || n == "SphereCollider" || n == "CapsuleCollider" ||
                   n == "MeshCollider" || n == "WheelCollider" || n == "CharacterController" ||
                   n.EndsWith("Joint", StringComparison.Ordinal) || n == "TerrainCollider";
        }

        private static void DumpPhysicsComponent(Component c, string indent, StringBuilder sb)
        {
            Type ct = c.GetType();
            var parts = new List<string>();
            string[] props =
            {
                "enabled", "isTrigger", "layerOverridePriority", "center", "size", "radius", "height", "direction",
                "convex", "sharedMesh", "mass", "drag", "angularDrag", "useGravity", "isKinematic", "constraints",
                "centerOfMass", "suspensionDistance", "forceAppPointDistance", "connectedBody", "anchor", "axis",
                "connectedAnchor", "spring", "damper", "minDistance", "maxDistance", "useSpring", "useLimits"
            };
            foreach (string pn in props)
            {
                PropertyInfo p = ct.GetProperty(pn, BindingFlags.Public | BindingFlags.Instance);
                if (p == null || p.GetGetMethod() == null || p.GetIndexParameters().Length > 0) continue;
                try
                {
                    object v = p.GetValue(c, null);
                    parts.Add(pn + "=" + FormatValue(v, 0));
                }
                catch (Exception) { }
            }
            sb.AppendLine(indent + "[PHYS] " + ct.Name + (parts.Count > 0 ? ": " + string.Join(", ", parts.ToArray()) : ""));
        }

        private static void DumpLineRenderer(LineRenderer lr, string indent, StringBuilder sb)
        {
            int cnt = lr.positionCount;
            sb.Append(indent + "LineRenderer: enabled=" + lr.enabled + " count=" + cnt +
                      " world=" + lr.useWorldSpace + " loop=" + lr.loop +
                      " w=" + lr.startWidth.ToString("F3", CultureInfo.InvariantCulture) + "/" + lr.endWidth.ToString("F3", CultureInfo.InvariantCulture) +
                      " mats=" + FormatMaterials(lr.sharedMaterials));
            if (cnt > 0)
            {
                sb.Append(" p0=" + FmtVec(lr.GetPosition(0)));
                if (cnt > 1) sb.Append(" pLast=" + FmtVec(lr.GetPosition(cnt - 1)));
            }
            sb.AppendLine();
        }

        private static void DumpCamera(Camera cam, string indent, StringBuilder sb)
        {
            sb.AppendLine(indent + "Camera: enabled=" + cam.enabled + " depth=" + cam.depth +
                          " clear=" + cam.clearFlags + " fov=" + cam.fieldOfView.ToString("F1", CultureInfo.InvariantCulture) +
                          " clip=" + cam.nearClipPlane + ".." + cam.farClipPlane +
                          " ortho=" + cam.orthographic +
                          " tex=" + (cam.targetTexture != null ? cam.targetTexture.name : "screen") +
                          " mask=" + FormatLayerMask(cam.cullingMask));
        }

        private static void DumpLight(Light l, string indent, StringBuilder sb)
        {
            sb.AppendLine(indent + "Light: enabled=" + l.enabled + " type=" + l.type +
                          " intensity=" + l.intensity.ToString("F2", CultureInfo.InvariantCulture) +
                          " color=" + l.color + " shadows=" + l.shadows +
                          " range=" + l.range.ToString("F1", CultureInfo.InvariantCulture) +
                          " rot=" + FmtVec(l.transform.eulerAngles));
        }

        private static string TryGetButtonLabel(GameObject btnGo)
        {
            foreach (Component c in btnGo.GetComponentsInChildren<Component>(true))
            {
                if (c == null) continue;
                string n = c.GetType().Name;
                if (n == "Text" || n == "TextMeshProUGUI" || n == "TMP_Text")
                {
                    PropertyInfo p = c.GetType().GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
                    if (p != null)
                    {
                        try
                        {
                            string s = Convert.ToString(p.GetValue(c, null));
                            if (!string.IsNullOrEmpty(s)) return s.Replace("\r", " ").Replace("\n", " ");
                        }
                        catch (Exception) { }
                    }
                }
            }
            return "";
        }

        private static string TryGetUnityEventCalls(Component comp, string propName)
        {
            try
            {
                PropertyInfo evProp = comp.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
                if (evProp == null) return "";
                object ev = evProp.GetValue(comp, null);
                if (ev == null) return "";

                FieldInfo pcField = FindFieldInHierarchy(ev.GetType(), "m_PersistentCalls");
                if (pcField == null) return "";
                object pc = pcField.GetValue(ev);
                if (pc == null) return "";
                FieldInfo callsField = FindFieldInHierarchy(pc.GetType(), "m_Calls");
                if (callsField == null) return "";
                IList calls = callsField.GetValue(pc) as IList;
                if (calls == null || calls.Count == 0) return "";

                var items = new List<string>();
                foreach (object call in calls)
                {
                    if (call == null) continue;
                    Type ct = call.GetType();
                    object target = GetFieldVal(ct, call, "m_Target");
                    string method = Convert.ToString(GetFieldVal(ct, call, "m_MethodName"));
                    string tName = target != null ? (target.GetType().Name + "(" + ((target as Object) != null ? ((Object)target).name : "") + ")") : "null";
                    items.Add(tName + "." + method);
                }
                return string.Join("; ", items.ToArray());
            }
            catch (Exception) { return ""; }
        }

        private static FieldInfo FindFieldInHierarchy(Type t, string name)
        {
            for (Type cur = t; cur != null; cur = cur.BaseType)
            {
                FieldInfo f = cur.GetField(name, InstAllFlags | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        private static object GetFieldVal(Type t, object obj, string name)
        {
            FieldInfo f = FindFieldInHierarchy(t, name);
            return f != null ? f.GetValue(obj) : null;
        }

        private static Transform GuessWrapper(Transform vehicle, Type vtype)
        {
            Transform p = vehicle.parent;
            if (p == null) return vehicle;
            string a = p.name, b = vehicle.name;
            if (a.Length >= 2 && b.Length >= 2 &&
                (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)))
                return p;
            if (p.parent == null && vtype != null)
            {
                for (int i = 0; i < p.childCount; i++)
                {
                    Transform ch = p.GetChild(i);
                    if (ch == vehicle) continue;
                    if (ch.GetComponentInChildren(vtype, true) != null) return vehicle;
                }
                return p;
            }
            return vehicle;
        }

        private static bool IsInsideAny(Transform tr, List<Transform> roots)
        {
            if (roots == null) return false;
            foreach (Transform r in roots)
            {
                if (r != null && (tr == r || tr.IsChildOf(r))) return true;
            }
            return false;
        }

        private static List<GameObject> AllSceneGameObjects()
        {
            var res = new List<GameObject>();
            var seen = new HashSet<int>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene sc = SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                foreach (GameObject root in sc.GetRootGameObjects())
                    CollectSubtreeGos(root, res, seen);
            }
            foreach (Transform t in Object.FindObjectsOfType<Transform>())
            {
                if (t == null) continue;
                GameObject go = t.gameObject;
                if (seen.Add(go.GetInstanceID())) res.Add(go);
            }
            return res;
        }

        private static void CollectSubtreeGos(GameObject go, List<GameObject> res, HashSet<int> seen)
        {
            if (go == null || !seen.Add(go.GetInstanceID())) return;
            res.Add(go);
            Transform tr = go.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                Transform ch = tr.GetChild(i);
                if (ch != null) CollectSubtreeGos(ch.gameObject, res, seen);
            }
        }

        private static float DistToCam(Transform t)
        {
            Camera cam = Camera.main;
            if (cam == null) cam = Object.FindObjectOfType<Camera>();
            if (cam == null || t == null) return 0f;
            return (t.position - cam.transform.position).magnitude;
        }

        private static string GetPath(Transform t)
        {
            if (t == null) return "null";
            string s = t.name;
            int guard = 0;
            while (t.parent != null && guard++ < 40) { t = t.parent; s = t.name + "/" + s; }
            return s;
        }

        private static string ComponentListStr(GameObject go)
        {
            var l = new List<string>();
            foreach (Component c in go.GetComponents<Component>())
            {
                if (c == null) { l.Add("<missing>"); continue; }
                if (c is Transform) continue;
                l.Add(c.GetType().Name);
            }
            return string.Join(",", l.ToArray());
        }

        private static string FormatMaterials(Material[] mats)
        {
            if (mats == null || mats.Length == 0) return "[]";
            var l = new List<string>();
            for (int i = 0; i < mats.Length && i < 4; i++)
            {
                Material m = mats[i];
                if (m == null) l.Add("null");
                else l.Add(m.name + "(" + (m.shader != null ? m.shader.name : "?") + ")");
            }
            if (mats.Length > 4) l.Add("+" + (mats.Length - 4));
            return "[" + string.Join(", ", l.ToArray()) + "]";
        }

        private static string FormatLayerMask(int mask)
        {
            if (mask == -1) return "Everything(-1)";
            if (mask == 0) return "Nothing(0)";
            var names = new List<string>();
            for (int i = 0; i < 32; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                string ln = LayerMask.LayerToName(i);
                names.Add(string.IsNullOrEmpty(ln) ? i.ToString() : i + ":" + ln);
            }
            return string.Join("|", names.ToArray());
        }

        private static string FormatStaticProp(Type t, string name)
        {
            try
            {
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
                if (p == null) return "<n/a>";
                return FormatValue(p.GetValue(null, null), 0);
            }
            catch (Exception e) { return "<err " + e.Message + ">"; }
        }

        private static string FormatValue(object val, int listDepth)
        {
            if (val == null) return "null";
            Object uo = val as Object;
            if (val is Object)
            {
                if (uo == null) return "<destroyed>";
                Component c = uo as Component;
                if (c != null) return c.GetType().Name + "('" + c.name + "' @ " + GetPath(c.transform) + ")";
                GameObject go = uo as GameObject;
                if (go != null) return "GO('" + go.name + "' @ " + GetPath(go.transform) + ")";
                return uo.GetType().Name + "('" + uo.name + "')";
            }
            if (val is bool) return ((bool)val) ? "true" : "false";
            if (val is float) return ((float)val).ToString("0.####", CultureInfo.InvariantCulture);
            if (val is double) return ((double)val).ToString("0.####", CultureInfo.InvariantCulture);
            if (val is string)
            {
                string s = (string)val;
                if (s.Length > 100) s = s.Substring(0, 100) + "...";
                return "\"" + s.Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
            }
            if (val is Vector3) return FmtVec((Vector3)val);
            if (val is Vector2)
            {
                Vector2 v = (Vector2)val;
                return "(" + v.x.ToString("0.###", CultureInfo.InvariantCulture) + "," + v.y.ToString("0.###", CultureInfo.InvariantCulture) + ")";
            }
            if (val is Vector4)
            {
                Vector4 v = (Vector4)val;
                return "(" + v.x.ToString("0.###", CultureInfo.InvariantCulture) + "," + v.y.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                       v.z.ToString("0.###", CultureInfo.InvariantCulture) + "," + v.w.ToString("0.###", CultureInfo.InvariantCulture) + ")";
            }
            if (val is Quaternion)
            {
                Vector3 e = ((Quaternion)val).eulerAngles;
                return "euler" + FmtVec(e);
            }
            if (val is LayerMask)
            {
                return "LayerMask{" + FormatLayerMask(((LayerMask)val).value) + "}";
            }
            if (val is Color)
            {
                Color c = (Color)val;
                return "RGBA(" + c.r.ToString("F2", CultureInfo.InvariantCulture) + "," + c.g.ToString("F2", CultureInfo.InvariantCulture) + "," +
                       c.b.ToString("F2", CultureInfo.InvariantCulture) + "," + c.a.ToString("F2", CultureInfo.InvariantCulture) + ")";
            }
            if (val is Bounds) return FmtBounds((Bounds)val);
            if (val is Enum || val is int || val is long || val is short || val is byte || val is uint || val is ulong)
                return Convert.ToString(val, CultureInfo.InvariantCulture);

            if (listDepth > 0 && val is IEnumerable && !(val is string))
            {
                ICollection col = val as ICollection;
                int count = col != null ? col.Count : -1;
                var items = new List<string>();
                int k = 0;
                foreach (object it in (IEnumerable)val)
                {
                    if (k >= 5) break;
                    items.Add(FormatValue(it, 0));
                    k++;
                }
                string cntStr = count >= 0 ? count.ToString() : (k >= 5 ? "5+" : k.ToString());
                return ShortTypeName(val.GetType()) + "[" + cntStr + "]{" + string.Join(", ", items.ToArray()) + (count > 5 ? ", ..." : "") + "}";
            }
            return ShortTypeName(val.GetType()) + "{" + SafeToString(val) + "}";
        }

        private static string SafeToString(object v)
        {
            try
            {
                string s = v.ToString();
                if (s == null) return "";
                if (s.Length > 80) s = s.Substring(0, 80) + "...";
                return s.Replace("\r", " ").Replace("\n", " ");
            }
            catch (Exception) { return "?"; }
        }

        private static string FmtVec(Vector3 v)
        {
            return "(" + v.x.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                   v.y.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                   v.z.ToString("0.###", CultureInfo.InvariantCulture) + ")";
        }

        private static string FmtBounds(Bounds b)
        {
            return "c=" + FmtVec(b.center) + " s=" + FmtVec(b.size);
        }

        private static string FormatParams(ParameterInfo[] ps)
        {
            if (ps == null || ps.Length == 0) return "";
            var parts = new List<string>();
            foreach (ParameterInfo p in ps) parts.Add(ShortTypeName(p.ParameterType) + " " + p.Name);
            return string.Join(", ", parts.ToArray());
        }

        private static string ShortTypeName(Type t)
        {
            if (t == null) return "void";
            if (t == typeof(void)) return "void";
            if (t == typeof(int)) return "int";
            if (t == typeof(float)) return "float";
            if (t == typeof(double)) return "double";
            if (t == typeof(bool)) return "bool";
            if (t == typeof(string)) return "string";
            if (t == typeof(byte)) return "byte";
            if (t == typeof(object)) return "object";
            if (t.IsArray) return ShortTypeName(t.GetElementType()) + "[]";
            if (t.IsGenericType)
            {
                string n = t.Name;
                int tick = n.IndexOf('`');
                if (tick > 0) n = n.Substring(0, tick);
                Type[] args = t.GetGenericArguments();
                var ap = new List<string>();
                foreach (Type a in args) ap.Add(ShortTypeName(a));
                return n + "<" + string.Join(", ", ap.ToArray()) + ">";
            }
            string fn = t.FullName ?? t.Name;
            if (fn.StartsWith("UnityEngine.", StringComparison.Ordinal)) return fn.Substring(12);
            if (fn.StartsWith("System.Collections.Generic.", StringComparison.Ordinal)) return fn.Substring(27);
            if (fn.StartsWith("System.", StringComparison.Ordinal)) return fn.Substring(7);
            return fn;
        }

        private static string CollapsePrefix(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s = name;
            if (s.EndsWith("(Clone)", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 7).TrimEnd();
            // Убираем trailing цифры, скобки и разделители: "Wire_012" -> "Wire", "Tree (4)" -> "Tree"
            int i = s.Length;
            while (i > 0)
            {
                char c = s[i - 1];
                if (char.IsDigit(c) || c == ' ' || c == '_' || c == '-' || c == '(' || c == ')' || c == '.') i--;
                else break;
            }
            return i >= 2 ? s.Substring(0, i) : s;
        }

        private static bool ContainsAny(string text, string[] tokens)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string low = text.ToLowerInvariant();
            for (int i = 0; i < tokens.Length; i++)
                if (low.Contains(tokens[i])) return true;
            return false;
        }

        private static void Inc(Dictionary<string, int> dict, string key)
        {
            int c;
            dict.TryGetValue(key, out c);
            dict[key] = c + 1;
        }

        private static void WriteTopCounts(StringBuilder sb, Dictionary<string, int> counts, int max)
        {
            var items = new List<KeyValuePair<string, int>>(counts);
            items.Sort((a, b) =>
            {
                int cmp = b.Value.CompareTo(a.Value);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Key, b.Key);
            });
            for (int i = 0; i < items.Count && i < max; i++)
                sb.AppendLine("  " + items[i].Value.ToString().PadLeft(6) + "  " + items[i].Key);
            if (items.Count > max) sb.AppendLine("  ... (+" + (items.Count - max) + " more)");
        }

        private static void ListDirFiles(StringBuilder sb, string dir, string pattern, int max)
        {
            try
            {
                if (!Directory.Exists(dir)) { sb.AppendLine("  (missing: " + dir + ")"); return; }
                string[] files = Directory.GetFiles(dir, pattern);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < files.Length && i < max; i++)
                {
                    var fi = new FileInfo(files[i]);
                    sb.AppendLine("  " + fi.Name + " (" + ((fi.Length + 1023L) / 1024L) + " KB)");
                }
                if (files.Length > max) sb.AppendLine("  ... (+" + (files.Length - max) + " more)");
            }
            catch (Exception e) { sb.AppendLine("  err: " + e.Message); }
        }

        private static void ListDirTree(StringBuilder sb, string dir, int maxDepth, int maxLines)
        {
            int lines = 0;
            try
            {
                if (!Directory.Exists(dir)) { sb.AppendLine("  (missing: " + dir + ")"); return; }
                ListDirTreeRec(sb, dir, 0, maxDepth, ref lines, maxLines);
            }
            catch (Exception e) { sb.AppendLine("  err: " + e.Message); }
        }

        private static void ListDirTreeRec(StringBuilder sb, string dir, int depth, int maxDepth, ref int lines, int maxLines)
        {
            if (depth > maxDepth || lines >= maxLines) return;
            string indent = new string(' ', (depth + 1) * 2);
            string[] dirs = new string[0];
            try { dirs = Directory.GetDirectories(dir); Array.Sort(dirs, StringComparer.OrdinalIgnoreCase); } catch (Exception) { }
            foreach (string d in dirs)
            {
                if (lines >= maxLines) return;
                lines++;
                sb.AppendLine(indent + "[" + Path.GetFileName(d) + "]");
                ListDirTreeRec(sb, d, depth + 1, maxDepth, ref lines, maxLines);
            }
            string[] files = new string[0];
            try { files = Directory.GetFiles(dir); Array.Sort(files, StringComparer.OrdinalIgnoreCase); } catch (Exception) { }
            for (int i = 0; i < files.Length && i < 30; i++)
            {
                if (lines >= maxLines) return;
                lines++;
                var fi = new FileInfo(files[i]);
                sb.AppendLine(indent + fi.Name + " (" + ((fi.Length + 1023L) / 1024L) + " KB)");
            }
            if (files.Length > 30 && lines < maxLines)
            {
                lines++;
                sb.AppendLine(indent + "... (+" + (files.Length - 30) + " more files)");
            }
        }

        private static string SafeGetActiveSceneName()
        {
            try { return SceneManager.GetActiveScene().name; }
            catch (Exception) { return "?"; }
        }

        private static string SanitizeFileName(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
                else sb.Append('_');
            }
            return sb.Length > 0 ? sb.ToString() : "snapshot";
        }
    }
}
