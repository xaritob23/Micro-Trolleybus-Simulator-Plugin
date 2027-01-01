using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using UnityEngine;

namespace MTS_CustomTrolley
{
    // В Assembly-CSharp игры есть свой класс Path, он перекрывает System.IO.Path
    using Path = System.IO.Path;
    using File = System.IO.File;
    using Directory = System.IO.Directory;

    // ───────────────────────── вспомогательные классы ─────────────────────────

    public class PartGroup
    {
        public string Label;
        public string JsonKey;
        public string[] LegacyKeys = new string[0];
        public List<Transform> Nodes = new List<Transform>();
        public string NodesText = "";
        public Vector3 Offset;
    }

    public class VehicleSection
    {
        public int Index;
        public string Label;
        public Transform Root;
        public string ModelFile;
        public string Hint;
        public Component BodyComp;
        public List<PartGroup> Groups = new List<PartGroup>();
    }

    public class VehicleOption
    {
        public Component Comp;
        public string Label;
        public float Dist;
    }

    public enum AlphaMode
    {
        Opaque = 0,
        Cutout = 1,
        Transparent = 2
    }

    public class BodyState
    {
        public Vector3 Off;
        public Vector3 Rot;
        public AlphaMode AlphaMode;
        public float Cutoff = 0.15f;
    }

    public class TextureAlphaInfo
    {
        public bool HasFullAlpha;
        public bool HasSemiAlpha;
    }

    // Состояние ТС, которое сейчас не выбрано, но на котором остались наши изменения
    public class VehicleSlot
    {
        public Component Comp;
        public Transform Tr;
        public Transform Wrapper;
        public string Label = "";
        public string Truck = "";
        public string Body = "";
        public string TexturePath;
        public bool Want;
        public int SelSection;
        public List<VehicleSection> Sections = new List<VehicleSection>();
        public List<PartGroup> Bogies = new List<PartGroup>();
        public Dictionary<int, BodyState> BodyStates = new Dictionary<int, BodyState>();
        public Dictionary<string, Vector3> PartOffsets = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        public Dictionary<string, Vector3> LegacyOffsets = new Dictionary<string, Vector3>(StringComparer.Ordinal);
    }

    public class PartKeeper : MonoBehaviour
    {
        public Vector3 OriginalLocalPosition;
        public Quaternion OriginalLocalRotation;
    }

    public class HiddenByMod : MonoBehaviour { }

    public class OriginalMeshKeeper : MonoBehaviour
    {
        public Mesh OriginalMesh;
        public Material[] OriginalMaterials;
        public Mesh CustomMesh;
        public Material CustomMaterial;
        public Vector3[] BaseVertices;
        public Vector3[] BaseNormals;
        public Vector4[] BaseTangents;
        public Vector3 Pivot;
        public GameObject Overlay;
        public MeshFilter TargetFilter;
    }

    // ───────────────────────── JSON без JsonUtility ─────────────────────────

    internal static class MiniJson
    {
        public static object Parse(string s)
        {
            if (s == null) return null;
            s = s.TrimStart('\uFEFF');
            int i = 0;
            return ParseValue(s, ref i);
        }

        public static List<string> ObjectKeys(Dictionary<string, object> d)
        {
            return new List<string>(d.Keys);
        }

        public static float Num(Dictionary<string, object> d, string key, float def)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is double) return (float)(double)v;
            return def;
        }

        private static void Ws(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static object ParseValue(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new Exception("JSON: неожиданный конец файла");
            char c = s[i];
            if (c == '{')
            {
                i++;
                var d = new Dictionary<string, object>(StringComparer.Ordinal);
                Ws(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i);
                    string k = ParseString(s, ref i);
                    Ws(s, ref i);
                    if (i >= s.Length || s[i] != ':') throw new Exception("JSON: ожидалось ':' в позиции " + i);
                    i++;
                    d[k] = ParseValue(s, ref i);
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; break; }
                    throw new Exception("JSON: ожидалось ',' или '}' в позиции " + i);
                }
                return d;
            }
            if (c == '[')
            {
                i++;
                var l = new List<object>();
                Ws(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(ParseValue(s, ref i));
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; break; }
                    throw new Exception("JSON: ожидалось ',' или ']' в позиции " + i);
                }
                return l;
            }
            if (c == '"') return ParseString(s, ref i);
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (st == i) throw new Exception("JSON: неожиданный символ '" + c + "' в позиции " + i);
            return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static string ParseString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') throw new Exception("JSON: ожидалась строка в позиции " + i);
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                i += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            throw new Exception("JSON: строка не закрыта");
        }
    }

    // ───────────────────────── загрузчик .obj ─────────────────────────

    internal class ObjData
    {
        public List<Vector3> V = new List<Vector3>();
        public List<Vector3> N = new List<Vector3>();
        public List<Vector2> UV = new List<Vector2>();
        public List<int> T = new List<int>();
        public bool HasNormals;
        public bool HasUV;
    }

    internal static class ObjLoader
    {
        private static float F(string s)
        {
            return float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static int Resolve(string s, int count)
        {
            int i = int.Parse(s, CultureInfo.InvariantCulture);
            int r = i < 0 ? count + i : i - 1;
            if (r < 0 || r >= count) throw new Exception("OBJ: индекс " + i + " вне диапазона (" + count + ")");
            return r;
        }

        public static ObjData Load(string path)
        {
            var pos = new List<Vector3>();
            var nor = new List<Vector3>();
            var uvs = new List<Vector2>();
            var d = new ObjData();
            var map = new Dictionary<Vector3Int, int>();
            bool allN = true, allUV = true;
            char[] sep = new char[] { ' ', '\t' };
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length < 2 || line[0] == '#') continue;
                string[] p = line.Split(sep, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 2) continue;
                // ось X инвертируется
                if (p[0] == "v" && p.Length >= 4)
                    pos.Add(new Vector3(-F(p[1]), F(p[2]), F(p[3])));
                else if (p[0] == "vn" && p.Length >= 4)
                    nor.Add(new Vector3(-F(p[1]), F(p[2]), F(p[3])));
                else if (p[0] == "vt")
                    uvs.Add(new Vector2(F(p[1]), p.Length > 2 ? F(p[2]) : 0f));
                else if (p[0] == "f" && p.Length >= 4)
                {
                    int n = p.Length - 1;
                    int[] idx = new int[n];
                    for (int i = 0; i < n; i++)
                    {
                        string[] q = p[i + 1].Split('/');
                        int vi = Resolve(q[0], pos.Count);
                        int ti = (q.Length > 1 && q[1].Length > 0) ? Resolve(q[1], uvs.Count) : -1;
                        int ni = (q.Length > 2 && q[2].Length > 0) ? Resolve(q[2], nor.Count) : -1;
                        var key = new Vector3Int(vi, ti, ni);
                        int id;
                        if (!map.TryGetValue(key, out id))
                        {
                            id = d.V.Count;
                            map[key] = id;
                            d.V.Add(pos[vi]);
                            if (ti >= 0) d.UV.Add(uvs[ti]); else { d.UV.Add(Vector2.zero); allUV = false; }
                            if (ni >= 0) d.N.Add(nor[ni]); else { d.N.Add(Vector3.up); allN = false; }
                        }
                        idx[i] = id;
                    }
                    // порядок обхода граней перевёрнут из-за зеркала по X
                    for (int k = 1; k < n - 1; k++)
                    {
                        d.T.Add(idx[0]);
                        d.T.Add(idx[k + 1]);
                        d.T.Add(idx[k]);
                    }
                }
            }
            d.HasNormals = allN && d.N.Count > 0;
            d.HasUV = allUV && d.UV.Count > 0;
            return d;
        }
    }

    // ───────────────────────── плагин ─────────────────────────

    [BepInPlugin(PluginGuid, "MTS Custom Trolley", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.mts.customtrolley";   // если у вас был другой GUID, оставьте свой
        public const string CurrentVersion = "1.1.0";

        private const int MaxSections = 8;
        private const int MinBodyVerts = 300;
        private const int WindowId = 0x4D54;
        private const string OverlayName = "CustomBodyOverlay";

        private static readonly float[] Steps = { 0.001f, 0.01f, 0.1f };
        private static readonly string[] StepLabels = { "0.001", "0.01", "0.1" };
        private static readonly string[] AxisNames = { "X", "Y", "Z" };
        private static readonly string[] SectionSkipTokens =
            { "wheel", "door", "shtang", "pant", "scepka", "camera", "mirror", "uzel", "overlay" };

        // состояние меню
        private string modsRoot;
        private bool isTram;
        private bool menuOpen;
        private int level;
        private string selectedTruck = "";
        private string selectedBody = "";
        private Vector2 scroll;
        private Vector2 statusScroll;
        private Vector2 vehScroll;
        private Rect windowRect = new Rect(20, 20, 480, 700);
        private string status = "";
        private string errorText = "";
        private GUIStyle wrapStyle, errStyle;
        private int stepIdx = 1;
        private bool hideDoors = true;

        // очередь действий из GUI (выполняется в Update, не внутри OnGUI)
        private readonly Queue<Action> actions = new Queue<Action>();

        // слежение за ТС
        private bool wantInstalled;        // на выбранном ТС кузов установлен пользователем, поддерживаем его
        private float nextWatchTime;
        private float nextListTime;
        private int respawnTries;
        private bool lateFailed;
        private bool watchFailed;

        private List<string> vehicleList = new List<string>();
        private List<string> bodyList = new List<string>();
        private List<string> repFiles = new List<string>();

        // выбранное ТС и его секции
        private Component lockedVehicle;   // выбранное ТС держится, пока не уничтожено
        private Component vehicleComp;
        private Transform vehicleTr;
        private Transform wrapperTr;
        private string vehicleLabel = "";
        private readonly List<VehicleOption> vehicleOptions = new List<VehicleOption>();
        private List<VehicleSection> sections = new List<VehicleSection>();
        private List<PartGroup> bogieGroups = new List<PartGroup>();
        private int selSection;
        private string lastLayout = "";

        // другие ТС, на которых остались наши изменения (кузов остаётся, пока пользователь сам не снимет)
        private readonly List<VehicleSlot> parked = new List<VehicleSlot>();

        // данные конфига выбранного ТС
        private Dictionary<int, BodyState> bodyStates = new Dictionary<int, BodyState>();
        private Dictionary<string, Vector3> partOffsets = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        private Dictionary<string, Vector3> legacyOffsets = new Dictionary<string, Vector3>(StringComparer.Ordinal);

        // текстуры
        private string activeTexturePath;
        private readonly Dictionary<string, Texture2D> textureCache = new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, TextureAlphaInfo> textureAlphaInfo = new Dictionary<string, TextureAlphaInfo>();

        // типы игры
        private readonly Dictionary<string, Type> typeCache = new Dictionary<string, Type>();
        private readonly HashSet<string> reportedMissing = new HashSet<string>();

        private float Step { get { return Steps[Mathf.Clamp(stepIdx, 0, Steps.Length - 1)]; } }

        private static float Snap(float v)
        {
            return Mathf.Round(v * 10000f) / 10000f;
        }

        // ───────────── жизненный цикл ─────────────

        private void Awake()
        {
            modsRoot = Path.Combine(Paths.PluginPath, "CustomModels");
            try { Directory.CreateDirectory(modsRoot); } catch (Exception) { }
            Logger.LogInfo("Plugin " + CurrentVersion + " загружен. DLL: " + Info.Location);
            Logger.LogInfo("Папка моделей: " + modsRoot);
        }

        private void Post(Action a)
        {
            if (a != null) actions.Enqueue(a);
        }

        private void ReportError(Exception e)
        {
            errorText = "ОШИБКА в плагине: " + e.Message;
            Logger.LogError(e.ToString());
        }

        private void Update()
        {
            bool f3 = Input.GetKeyDown(KeyCode.F3);
            bool f4 = Input.GetKeyDown(KeyCode.F4);
            if (f3 || f4)
            {
                bool ok = (f3 && LookupType("Trolleybus") != null) || (f4 && LookupType("Tram") != null);
                if (ok)
                {
                    if (menuOpen && isTram == f4) menuOpen = false;
                    else
                    {
                        if (isTram != f4) lockedVehicle = null;
                        isTram = f4;
                        menuOpen = true;
                        try
                        {
                            RefreshVehicleList();
                            if (level >= 1) RefreshBodyList();
                            if (level >= 2) { RefreshRepList(); RescanSections(); }
                        }
                        catch (Exception e) { ReportError(e); }
                    }
                }
            }

            int guard = 0;
            while (actions.Count > 0 && guard++ < 16)
            {
                Action a = actions.Dequeue();
                try { a(); errorText = ""; }
                catch (Exception e) { ReportError(e); }
            }
        }

        private void PushAll(List<VehicleSection> secs, List<PartGroup> bog)
        {
            for (int i = 0; i < secs.Count; i++)
            {
                List<PartGroup> gs = secs[i].Groups;
                for (int j = 0; j < gs.Count; j++)
                    if (gs[j].Offset != Vector3.zero) PushNodes(gs[j]);
            }
            for (int j = 0; j < bog.Count; j++)
                if (bog[j].Offset != Vector3.zero) PushNodes(bog[j]);
        }

        private void LateUpdate()
        {
            // смещения деталей применяются каждый кадр: если игра перезапишет позицию, мы вернём своё
            try
            {
                PushAll(sections, bogieGroups);
                for (int p = 0; p < parked.Count; p++)
                {
                    VehicleSlot ps = parked[p];
                    if (ps.Comp == null) continue;
                    PushAll(ps.Sections, ps.Bogies);
                }
            }
            catch (Exception e)
            {
                if (!lateFailed) { lateFailed = true; ReportError(e); }
            }

            // сторож отдельно: ошибка в смещениях не должна его отключать
            if (Time.unscaledTime >= nextWatchTime)
            {
                nextWatchTime = Time.unscaledTime + (vehicleTr == null ? 1.5f : 0.5f);
                try { Watchdog(); }
                catch (Exception e)
                {
                    if (!watchFailed) { watchFailed = true; ReportError(e); }
                }
            }
        }

        // Возвращает наш меш, если игра его подменила, отключает skinned-оригинал, прячет двери
        private void KeepSections(List<VehicleSection> list)
        {
            foreach (VehicleSection s in list)
            {
                if (s.BodyComp == null) continue;
                var k = s.BodyComp.GetComponent<OriginalMeshKeeper>();
                if (k == null || k.CustomMesh == null) continue;
                if (k.TargetFilter != null && k.TargetFilter.sharedMesh != k.CustomMesh)
                    k.TargetFilter.sharedMesh = k.CustomMesh;
                var sk = s.BodyComp as SkinnedMeshRenderer;
                if (sk != null && sk.enabled) sk.enabled = false;
                if (hideDoors) SetDoorsHidden(s.Root, true);
            }
        }

        // Следит за ТС, на которых стоит наш кузов (выбранное и отложенные)
        private void WatchParked()
        {
            for (int i = parked.Count - 1; i >= 0; i--)
            {
                VehicleSlot p = parked[i];
                if (p.Comp == null) { parked.RemoveAt(i); continue; }   // ТС исчезло со сцены
                if (!p.Want) continue;
                KeepSections(p.Sections);
            }
        }

        private void Watchdog()
        {
            bool needMenu = menuOpen && level >= 2;
            if (needMenu && Time.unscaledTime >= nextListTime)
            {
                nextListTime = Time.unscaledTime + 1f;
                BuildVehicleOptions();
            }
            WatchParked();
            if (!wantInstalled && !needMenu) return;
            if (vehicleTr == null)
            {
                RescanSections(true);
                if (wantInstalled && vehicleTr != null && sections.Count > 0 && respawnTries < 5)
                {
                    respawnTries++;
                    InstallAll(false);
                    Logger.LogInfo("ТС было пересоздано, кузов установлен заново (попытка " + respawnTries + ").");
                }
                return;
            }
            respawnTries = 0;
            if (!wantInstalled) return;
            KeepSections(sections);
        }

        // ───────────── поиск типов игры (без прямых ссылок на классы) ─────────────

        private static bool IsSystemAssembly(string n)
        {
            string[] pre = { "System", "mscorlib", "Mono.", "UnityEngine", "Unity.", "netstandard",
                             "BepInEx", "0Harmony", "MonoMod", "Newtonsoft", "Microsoft" };
            foreach (string p in pre)
                if (n.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        private Type LookupType(string name)
        {
            Type t;
            if (typeCache.TryGetValue(name, out t)) return t;
            t = null;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (IsSystemAssembly(asm.GetName().Name)) continue;
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                catch (Exception) { continue; }
                foreach (Type x in types)
                {
                    if (x != null && x.DeclaringType == null && x.Name == name) { t = x; break; }
                }
                if (t != null) break;
            }
            typeCache[name] = t;
            return t;
        }

        private Type FindGameType(string name)
        {
            Type t = LookupType(name);
            if (t == null && reportedMissing.Add(name))
            {
                Logger.LogWarning("В этой игре нет класса '" + name + "'");
                LogSimilarTypes(name);
            }
            return t;
        }

        private void LogSimilarTypes(string name)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (IsSystemAssembly(asm.GetName().Name)) continue;
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                catch (Exception) { continue; }
                foreach (Type x in types)
                {
                    if (x == null) continue;
                    if (x.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 && n < 15)
                    {
                        sb.Append(x.FullName).Append("; ");
                        n++;
                    }
                }
            }
            Logger.LogInfo("Похожие классы на '" + name + "': " + (n == 0 ? "нет" : sb.ToString()));
        }

        private Component[] FindComponentsByTypeName(string typeName)
        {
            Type t = FindGameType(typeName);
            if (t == null) return new Component[0];
            if (!typeof(Component).IsAssignableFrom(t))
            {
                Logger.LogWarning("Класс '" + typeName + "' не является компонентом Unity");
                return new Component[0];
            }
            UnityEngine.Object[] objs = UnityEngine.Object.FindObjectsOfType(t);
            var res = new List<Component>();
            foreach (UnityEngine.Object o in objs)
            {
                Component c = o as Component;
                if (c != null) res.Add(c);
            }
            return res.ToArray();
        }

        private static bool IsActiveControl(Component c)
        {
            try
            {
                Type t = c.GetType();
                BindingFlags fl = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                object v;
                FieldInfo f = t.GetField("activeControl", fl);
                if (f != null) v = f.GetValue(c);
                else
                {
                    PropertyInfo p = t.GetProperty("activeControl", fl);
                    if (p == null) return false;
                    v = p.GetValue(p.GetIndexParameters().Length == 0 ? c : null, null);
                }
                if (v is bool) return (bool)v;
                UnityEngine.Object uo = v as UnityEngine.Object;
                if (uo != null) return true;
                if (v is UnityEngine.Object) return false;   // уничтоженный объект
                return v != null;
            }
            catch (Exception) { return false; }
        }

        private static Camera GetCamera()
        {
            Camera cam = Camera.main;
            if (cam == null) cam = UnityEngine.Object.FindObjectOfType<Camera>();
            return cam;
        }

        private static Component NearestToCamera(List<Component> list)
        {
            Camera cam = GetCamera();
            if (cam == null) return list[0];
            Component best = null;
            float bd = float.MaxValue;
            foreach (Component c in list)
            {
                float d = (c.transform.position - cam.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = c; }
            }
            return best;
        }

        // "Dummy2 (1)", "Dummy2(Clone)" -> "Dummy2"
        private static string BaseName(string n)
        {
            n = n.Trim();
            bool changed = true;
            while (changed)
            {
                changed = false;
                if (n.EndsWith("(Clone)", StringComparison.Ordinal))
                {
                    n = n.Substring(0, n.Length - 7).TrimEnd();
                    changed = true;
                }
                else if (n.EndsWith(")", StringComparison.Ordinal))
                {
                    int p = n.LastIndexOf('(');
                    if (p > 0)
                    {
                        string inner = n.Substring(p + 1, n.Length - p - 2);
                        int num;
                        if (int.TryParse(inner, out num))
                        {
                            n = n.Substring(0, p).TrimEnd();
                            changed = true;
                        }
                    }
                }
            }
            return n;
        }

        private bool VehicleNameMatches(Component c)
        {
            if (c == null) return false;
            if (string.IsNullOrEmpty(selectedTruck)) return true;
            return c.gameObject.name.IndexOf(selectedTruck, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Все подходящие ТС на сцене; если есть точные совпадения по имени, остаются только они
        private List<Component> GetMatchingVehicles()
        {
            Component[] comps = FindComponentsByTypeName(isTram ? "Tram" : "Trolleybus");
            var all = new List<Component>();
            var exact = new List<Component>();
            foreach (Component c in comps)
            {
                if (!VehicleNameMatches(c)) continue;
                all.Add(c);
                if (!string.IsNullOrEmpty(selectedTruck) &&
                    string.Equals(BaseName(c.gameObject.name), selectedTruck, StringComparison.OrdinalIgnoreCase))
                    exact.Add(c);
            }
            return exact.Count > 0 ? exact : all;
        }

        private bool IsParked(Component c)
        {
            for (int i = 0; i < parked.Count; i++)
                if (parked[i].Comp == c) return true;
            return false;
        }

        // Выбранное ТС запоминается: повторные сканирования не перескакивают на другую машину.
        // Автовыбор не берёт ТС, на которых уже остались наши изменения (их выбирают в списке).
        private Component GetTargetVehicle()
        {
            if (lockedVehicle != null && VehicleNameMatches(lockedVehicle)) return lockedVehicle;
            lockedVehicle = null;
            List<Component> list = GetMatchingVehicles();
            list.RemoveAll(IsParked);
            if (list.Count == 0) return null;
            Component pick = null;
            if (!isTram)
            {
                List<Component> act = list.FindAll(IsActiveControl);
                if (act.Count > 0) pick = NearestToCamera(act);
            }
            if (pick == null) pick = NearestToCamera(list);
            lockedVehicle = pick;
            return pick;
        }

        // стоит ли на этом ТС наш кузов
        private static bool HasOurBody(Component c)
        {
            Transform root = c.transform;
            if (LooksLikeWrapper(root, c.GetType()) && root.parent != null) root = root.parent;
            return root.GetComponentInChildren<OriginalMeshKeeper>(true) != null;
        }

        // Список всех ТС игры (ближние первыми)
        private void BuildVehicleOptions()
        {
            vehicleOptions.Clear();
            Camera cam = GetCamera();
            foreach (Component c in FindComponentsByTypeName(isTram ? "Tram" : "Trolleybus"))
            {
                if (c == null) continue;
                var o = new VehicleOption();
                o.Comp = c;
                o.Dist = cam != null ? (c.transform.position - cam.transform.position).magnitude : 0f;
                string lab = c.gameObject.name;
                if (cam != null) lab += " | " + Mathf.Round(o.Dist) + " м";
                if (!isTram && IsActiveControl(c)) lab += " | упр.";
                if (HasOurBody(c)) lab += " | кузов";
                lab += " | id " + c.GetInstanceID();
                o.Label = lab;
                vehicleOptions.Add(o);
            }
            vehicleOptions.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        }

        // папка CustomModels, которая подходит к этому ТС (по имени)
        private string FindFolderFor(Component c)
        {
            RefreshVehicleList();
            string full = c.gameObject.name;
            string bn = BaseName(full);
            foreach (string f in vehicleList)
                if (string.Equals(f, bn, StringComparison.OrdinalIgnoreCase)) return f;
            string best = null;
            foreach (string f in vehicleList)
            {
                if (full.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0 && (best == null || f.Length > best.Length))
                    best = f;
            }
            return best;
        }

        private Transform ScopeRoot()
        {
            if (wrapperTr != null) return wrapperTr;
            return vehicleTr;
        }

        // ───────────── обёртка и секции ─────────────

        private static bool HasSkipToken(string name)
        {
            string low = name.ToLowerInvariant();
            foreach (string t in SectionSkipTokens)
                if (low.Contains(t)) return true;
            return false;
        }

        // FB, FB_1, FB (1), MB1, MB2, RB — но не FBogie
        private static bool IsBogieName(string n)
        {
            string[] tokens = { "FB", "RB", "MB" };
            foreach (string t in tokens)
            {
                if (!n.StartsWith(t, StringComparison.Ordinal)) continue;
                if (n.Length == t.Length) return true;
                if (!char.IsLetter(n[t.Length])) return true;
            }
            return false;
        }

        private static bool NameStartsWithToken(string name, string token)
        {
            if (!name.StartsWith(token, StringComparison.OrdinalIgnoreCase)) return false;
            if (name.Length == token.Length) return true;
            return !char.IsLetter(name[token.Length]);
        }

        private static bool IsExcludedPath(Transform t, Transform root)
        {
            for (Transform x = t; x != null && x != root; x = x.parent)
            {
                if (HasSkipToken(x.name) || IsBogieName(x.name)) return true;
            }
            return false;
        }

        private static Mesh OrigMesh(Component c)
        {
            var k = c.GetComponent<OriginalMeshKeeper>();
            if (k != null && k.OriginalMesh != null) return k.OriginalMesh;
            var mf = c as MeshFilter;
            if (mf != null) return mf.sharedMesh;
            var sk = c as SkinnedMeshRenderer;
            if (sk != null) return sk.sharedMesh;
            return null;
        }

        private static int BiggestBodyMeshVerts(Transform root)
        {
            int best = 0;
            foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.GetComponent<MeshRenderer>() == null) continue;
                if (IsExcludedPath(mf.transform, root)) continue;
                Mesh m = OrigMesh(mf);
                if (m != null && m.vertexCount > best) best = m.vertexCount;
            }
            foreach (SkinnedMeshRenderer sk in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (IsExcludedPath(sk.transform, root)) continue;
                Mesh m = OrigMesh(sk);
                if (m != null && m.vertexCount > best) best = m.vertexCount;
            }
            return best;
        }

        private static int OwnBodyMeshVerts(Transform t)
        {
            int best = 0;
            var mf = t.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) best = mf.sharedMesh.vertexCount;
            var sk = t.GetComponent<SkinnedMeshRenderer>();
            if (sk != null && sk.sharedMesh != null && sk.sharedMesh.vertexCount > best) best = sk.sharedMesh.vertexCount;
            return best;
        }

        private static bool LooksLikeWrapper(Transform vehicle, Type vtype)
        {
            Transform p = vehicle.parent;
            if (p == null) return false;
            string a = p.name, b = vehicle.name;
            if (a.Length >= 2 && b.Length >= 2 &&
                (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)))
                return true;                                   // Dummy2/Dummy2, T3SU (4)/T3SU
            if (p.parent == null && vtype != null)             // родитель в корне сцены
            {
                for (int i = 0; i < p.childCount; i++)
                {
                    Transform ch = p.GetChild(i);
                    if (ch == vehicle) continue;
                    if (ch.GetComponentInChildren(vtype, true) != null) return false; // там другое ТС
                }
                return true;
            }
            return false;
        }

        // Возвращает обёртку, а в roots кладёт корни секций (ТС первым)
        private static Transform ResolveWrapperAndSections(Transform vehicle, Type vtype, List<Transform> roots)
        {
            Transform wrapper = LooksLikeWrapper(vehicle, vtype) ? vehicle.parent : vehicle;
            var cand = new List<Transform>();
            for (int i = 0; i < wrapper.childCount; i++)
            {
                Transform ch = wrapper.GetChild(i);
                if (IsBogieName(ch.name) || HasSkipToken(ch.name)) continue;
                if (BiggestBodyMeshVerts(ch) < MinBodyVerts) continue;
                cand.Add(ch);
            }
            roots.Clear();
            if (wrapper == vehicle)
            {
                // ТС без обёртки: дети — секции, только если их несколько и у самого ТС нет меша
                if (cand.Count >= 2 && OwnBodyMeshVerts(vehicle) < MinBodyVerts)
                {
                    foreach (Transform c in cand) { if (roots.Count < MaxSections) roots.Add(c); }
                }
                else roots.Add(vehicle);
            }
            else
            {
                foreach (Transform c in cand) { if (roots.Count < MaxSections) roots.Add(c); }
                int ix = roots.IndexOf(vehicle);
                if (ix > 0) { roots.RemoveAt(ix); roots.Insert(0, vehicle); }
                if (roots.Count == 0) roots.Add(vehicle);
            }
            return wrapper;
        }

        private static string[] HintWords(string hint)
        {
            if (hint == "golova") return new[] { "golova" };
            if (hint == "hvost") return new[] { "hvost", "tail" };
            if (hint == "middle") return new[] { "middle" };
            return new string[0];
        }

        private static string GetPath(Transform t)
        {
            if (t == null) return "null";
            string s = t.name;
            while (t.parent != null) { t = t.parent; s = t.name + "/" + s; }
            return s;
        }

        private class BodyCand
        {
            public Component C;
            public int Verts;
            public bool Active;
            public bool HintMatch;
        }

        private Component FindSectionBody(VehicleSection s, bool logFail)
        {
            Transform root = s.Root;
            var comps = new List<Component>();
            foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
                if (mf.GetComponent<MeshRenderer>() != null) comps.Add(mf);
            foreach (SkinnedMeshRenderer sk in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                comps.Add(sk);

            string[] words = s.Hint != null ? HintWords(s.Hint) : new string[0];
            var cands = new List<BodyCand>();
            foreach (Component c in comps)
            {
                if (IsExcludedPath(c.transform, root)) continue;
                Mesh om = OrigMesh(c);
                if (om == null || om.vertexCount < MinBodyVerts) continue;
                var bc = new BodyCand { C = c, Verts = om.vertexCount };
                if (c.GetComponent<OriginalMeshKeeper>() != null) bc.Active = true;
                else
                {
                    Renderer r = c.GetComponent<Renderer>();
                    bc.Active = c.gameObject.activeInHierarchy && r != null && r.enabled;
                }
                string nm = (c.gameObject.name + " " + om.name).ToLowerInvariant();
                foreach (string w in words) if (nm.Contains(w)) { bc.HintMatch = true; break; }
                cands.Add(bc);
            }

            var pool = cands;
            if (words.Length > 0)
            {
                var m = cands.FindAll(x => x.HintMatch);
                if (m.Count > 0) pool = m;
            }
            var act = pool.FindAll(x => x.Active);
            if (act.Count > 0) pool = act;

            BodyCand best = null;
            foreach (BodyCand b in pool) if (best == null || b.Verts > best.Verts) best = b;

            if (best == null && logFail)
            {
                var sb = new StringBuilder();
                sb.Append("Кандидаты на кузов, секция " + s.Index + " (hint=" + (s.Hint ?? "-") + "): ");
                if (cands.Count == 0) sb.Append("нет");
                foreach (BodyCand b in cands) sb.Append(GetPath(b.C.transform) + " (" + b.Verts + "v); ");
                sb.AppendLine();
                sb.AppendLine("Все меши под " + GetPath(root) + ":");
                foreach (Component c in comps)
                {
                    Mesh om = OrigMesh(c);
                    sb.AppendLine("  " + GetPath(c.transform) + " " + (om != null ? om.vertexCount + "v" : "нет меша"));
                }
                Logger.LogWarning(sb.ToString());
            }
            return best != null ? best.C : null;
        }

        // ───────────── узлы: колёса, штанги, пантограф, тележки ─────────────

        private static List<Transform> FindPartNodes(Transform root, string[] names)
        {
            var found = new List<Transform>();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == root) continue;
                foreach (string n in names)
                {
                    if (NameStartsWithToken(t.name, n)) { found.Add(t); break; }
                }
            }
            var res = new List<Transform>();
            foreach (Transform t in found)
            {
                bool nested = false;
                foreach (Transform o in found)
                {
                    if (o != t && t.IsChildOf(o)) { nested = true; break; }
                }
                if (!nested) res.Add(t);
            }
            return res;
        }

        private static string SafeKey(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.ToString();
        }

        private static string AxleKey(string n)
        {
            string r = n;
            string[] sufs = { "Left", "Right" };
            foreach (string suf in sufs)
            {
                if (r.Length > suf.Length && r.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                { r = r.Substring(0, r.Length - suf.Length); break; }
                if (r.Length > suf.Length && r.StartsWith(suf, StringComparison.OrdinalIgnoreCase))
                { r = r.Substring(suf.Length); break; }
            }
            r = r.Trim(' ', '_', '-');
            return r.Length == 0 ? n : r;
        }

        private PartGroup NewGroup(string label, string key, List<Transform> nodes, params string[] legacy)
        {
            var g = new PartGroup();
            g.Label = label;
            g.JsonKey = key;
            g.LegacyKeys = legacy;
            g.Nodes = nodes;
            var sb = new StringBuilder();
            for (int i = 0; i < nodes.Count && i < 4; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(nodes[i].name);
            }
            if (nodes.Count > 4) sb.Append(", ...");
            g.NodesText = sb.ToString();

            Vector3 off;
            if (partOffsets.TryGetValue(key, out off)) g.Offset = off;
            else
            {
                foreach (string lk in legacy)
                {
                    if (legacyOffsets.TryGetValue(lk, out off))
                    {
                        g.Offset = off;
                        partOffsets[key] = off;
                        break;
                    }
                }
            }
            return g;
        }

        private List<PartGroup> BuildGroups(VehicleSection s)
        {
            var list = new List<PartGroup>();
            string pre = "S" + s.Index + "_";

            // колёса: дети контейнера Wheels, по осям
            var axles = new List<string>();
            var axleNodes = new Dictionary<string, List<Transform>>();
            foreach (Transform cont in FindPartNodes(s.Root, new[] { "Wheels" }))
            {
                for (int i = 0; i < cont.childCount; i++)
                {
                    Transform w = cont.GetChild(i);
                    string ax = AxleKey(w.name);
                    if (!axleNodes.ContainsKey(ax)) { axleNodes[ax] = new List<Transform>(); axles.Add(ax); }
                    axleNodes[ax].Add(w);
                }
            }
            foreach (string ax in axles)
            {
                string[] legacy = new string[0];
                if (s.Index == 1)
                {
                    if (ax.Equals("Front", StringComparison.OrdinalIgnoreCase)) legacy = new[] { "FrontWheels" };
                    else if (ax.Equals("Rear", StringComparison.OrdinalIgnoreCase)) legacy = new[] { "RearWheels" };
                }
                list.Add(NewGroup("Колёса: " + ax, pre + "Wheels_" + SafeKey(ax), axleNodes[ax], legacy));
            }

            // штанги
            var sh = FindPartNodes(s.Root, new[] { "ShtangaLeft", "ShtangaRight" });
            if (sh.Count > 0)
            {
                string[] legacy = s.Index == 1 ? new[] { "ShtangaLeft", "ShtangaRight" } : new string[0];
                list.Add(NewGroup("Штанги", pre + "Shtangi", sh, legacy));
            }

            // пантограф
            var pant = FindPartNodes(s.Root, new[] { "Pant" });
            if (pant.Count > 0)
                list.Add(NewGroup("Пантограф", pre + "Pant", pant));

            return list;
        }

        private void BuildBogieGroups(Transform wrapper, List<Transform> sectionRoots)
        {
            bogieGroups.Clear();
            if (wrapper == null) return;
            for (int i = 0; i < wrapper.childCount; i++)
            {
                Transform ch = wrapper.GetChild(i);
                if (sectionRoots.Contains(ch)) continue;
                if (!IsBogieName(ch.name)) continue;
                var nodes = FindPartNodes(ch, new[] { "telega" });
                if (nodes.Count == 0) continue;
                bogieGroups.Add(NewGroup("Тележка " + ch.name, "Bogie_" + SafeKey(ch.name), nodes));
            }
        }

        // Ставит узлы в «оригинал + смещение». Оригинал запоминается при первом сдвиге.
        private void PushNodes(PartGroup g)
        {
            for (int i = 0; i < g.Nodes.Count; i++)
            {
                Transform n = g.Nodes[i];
                if (n == null) continue;
                PartKeeper k = n.GetComponent<PartKeeper>();
                if (k == null)
                {
                    if (g.Offset == Vector3.zero) continue;
                    k = n.gameObject.AddComponent<PartKeeper>();
                    k.OriginalLocalPosition = n.localPosition;
                    k.OriginalLocalRotation = n.localRotation;
                }
                n.localPosition = k.OriginalLocalPosition + g.Offset;
            }
        }

        private void ApplyGroup(PartGroup g)
        {
            PushNodes(g);
            partOffsets[g.JsonKey] = g.Offset;
        }

        private IEnumerable<PartGroup> AllGroups()
        {
            foreach (VehicleSection s in sections)
                foreach (PartGroup g in s.Groups) yield return g;
            foreach (PartGroup g in bogieGroups) yield return g;
        }

        private PartGroup FindGroup(string key)
        {
            foreach (PartGroup g in AllGroups())
                if (g.JsonKey == key) return g;
            return null;
        }

        private void ChangeGroup(string key, int axis, int dir)
        {
            PartGroup g = FindGroup(key);
            if (g == null) { status = "Группа '" + key + "' не найдена, нажмите «Обновить секции»."; return; }
            Vector3 o = g.Offset;
            o[axis] = Snap(o[axis] + dir * Step);
            g.Offset = o;
            ApplyGroup(g);
        }

        private void ResetGroup(string key)
        {
            PartGroup g = FindGroup(key);
            if (g == null) return;
            g.Offset = Vector3.zero;
            ApplyGroup(g);
        }

        private void ResetAllGroups()
        {
            foreach (PartGroup g in AllGroups())
            {
                g.Offset = Vector3.zero;
                ApplyGroup(g);
            }
        }

        // Возвращает узлы в исходные позиции, не трогая словари конфига
        private static void RestoreParts(Transform scope)
        {
            if (scope == null) return;
            foreach (PartKeeper pk in scope.GetComponentsInChildren<PartKeeper>(true))
            {
                pk.transform.localPosition = pk.OriginalLocalPosition;
                UnityEngine.Object.DestroyImmediate(pk);
            }
        }

        private void RestoreGroups()
        {
            foreach (PartGroup g in AllGroups()) g.Offset = Vector3.zero;
            RestoreParts(ScopeRoot());
        }

        private void RefreshGroupOffsetsFromDictionaries()
        {
            foreach (PartGroup g in AllGroups())
            {
                Vector3 off;
                if (partOffsets.TryGetValue(g.JsonKey, out off)) g.Offset = off;
                else
                {
                    g.Offset = Vector3.zero;
                    foreach (string lk in g.LegacyKeys)
                    {
                        if (legacyOffsets.TryGetValue(lk, out off)) { g.Offset = off; break; }
                    }
                }
                ApplyGroup(g);
            }
        }

        // ───────────── сканирование ТС ─────────────

        private void RescanSections(bool quiet = false)
        {
            sections.Clear();
            bogieGroups.Clear();
            vehicleComp = null;
            vehicleTr = null;
            wrapperTr = null;
            vehicleLabel = "";

            Component veh = GetTargetVehicle();
            if (veh == null)
            {
                if (!quiet || menuOpen) BuildVehicleOptions();
                if (!quiet) status = "ТС '" + selectedTruck + "' на сцене не найдено (или оно уже занято: выберите его в списке).";
                return;
            }
            vehicleComp = veh;
            vehicleTr = veh.transform;

            var roots = new List<Transform>();
            wrapperTr = ResolveWrapperAndSections(vehicleTr, veh.GetType(), roots);

            for (int i = 0; i < roots.Count; i++)
            {
                var s = new VehicleSection();
                s.Index = i + 1;
                s.Root = roots[i];
                s.Label = s.Index + ": " + roots[i].name;
                s.ModelFile = s.Index == 1 ? "model.obj" : "model_" + s.Index + ".obj";
                if (roots.Count >= 2)
                {
                    if (i == 0) s.Hint = "golova";
                    else if (i == roots.Count - 1) s.Hint = "hvost";
                    else s.Hint = "middle";
                }
                s.BodyComp = FindSectionBody(s, false);
                s.Groups = BuildGroups(s);
                sections.Add(s);
            }
            BuildBogieGroups(wrapperTr, roots);
            foreach (PartGroup g in AllGroups()) ApplyGroup(g);

            selSection = Mathf.Clamp(selSection, 0, Mathf.Max(0, sections.Count - 1));
            vehicleLabel = GetPath(vehicleTr) + " (id " + veh.GetInstanceID() + ")";
            if (!quiet || menuOpen) BuildVehicleOptions();
            LogLayout();
        }

        private void RescanAndReport()
        {
            RescanSections();
            if (sections.Count > 0) status = "Найдено секций: " + sections.Count + ", тележек: " + bogieGroups.Count;
        }

        // ───────────── несколько ТС: выбранное и отложенные ─────────────

        private bool HasChanges()
        {
            if (wantInstalled) return true;
            foreach (PartGroup g in AllGroups())
                if (g.Offset != Vector3.zero) return true;
            return false;
        }

        // Сбрасывает в памяти состояние выбранного ТС (сами объекты на сцене не трогает)
        private void ClearActive()
        {
            sections = new List<VehicleSection>();
            bogieGroups = new List<PartGroup>();
            bodyStates = new Dictionary<int, BodyState>();
            partOffsets = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            legacyOffsets = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            wantInstalled = false;
            vehicleComp = null;
            vehicleTr = null;
            wrapperTr = null;
            vehicleLabel = "";
            lockedVehicle = null;
            selectedBody = "";
            activeTexturePath = null;
            selSection = 0;
            respawnTries = 0;
            lastLayout = "";
        }

        // Откладывает выбранное ТС вместе с кузовом и смещениями: на сцене оно остаётся как есть и продолжает поддерживаться
        private void ParkActive()
        {
            if (vehicleComp != null && vehicleTr != null && HasChanges())
            {
                Component pc = vehicleComp;
                parked.RemoveAll(x => x.Comp == pc);
                var p = new VehicleSlot();
                p.Comp = vehicleComp;
                p.Tr = vehicleTr;
                p.Wrapper = wrapperTr;
                p.Label = vehicleLabel;
                p.Truck = selectedTruck;
                p.Body = selectedBody;
                p.TexturePath = activeTexturePath;
                p.Want = wantInstalled;
                p.SelSection = selSection;
                p.Sections = sections;
                p.Bogies = bogieGroups;
                p.BodyStates = bodyStates;
                p.PartOffsets = partOffsets;
                p.LegacyOffsets = legacyOffsets;
                parked.Add(p);
            }
            ClearActive();
        }

        private void LoadSlot(VehicleSlot p)
        {
            parked.Remove(p);
            selectedTruck = p.Truck;
            selectedBody = p.Body;
            activeTexturePath = p.TexturePath;
            sections = p.Sections;
            bogieGroups = p.Bogies;
            bodyStates = p.BodyStates;
            partOffsets = p.PartOffsets;
            legacyOffsets = p.LegacyOffsets;
            vehicleComp = p.Comp;
            vehicleTr = p.Tr;
            wrapperTr = p.Wrapper;
            vehicleLabel = p.Label;
            wantInstalled = p.Want;
            selSection = p.SelSection;
            lockedVehicle = p.Comp;
            respawnTries = 0;
        }

        // Выбор ТС из списка. Кузов на прежнем ТС остаётся, снимается только вручную.
        private void SwitchVehicle(Component target)
        {
            if (target == null)
            {
                BuildVehicleOptions();
                status = "Это ТС уже исчезло со сцены, список обновлён.";
                return;
            }
            if (target == vehicleComp && vehicleTr != null) { status = "Это ТС уже выбрано."; return; }

            VehicleSlot slot = parked.Find(x => x.Comp == target);
            string folder = null;
            if (slot == null)
            {
                folder = FindFolderFor(target);
                if (folder == null)
                {
                    status = "Для «" + target.gameObject.name + "» нет папки в CustomModels.";
                    return;
                }
            }

            // та же модель и уже выбран кузов: переносим выбор кузова, смещения и текстуру (кузов не ставится)
            bool inherit = slot == null && vehicleTr != null && !string.IsNullOrEmpty(selectedBody) &&
                           string.Equals(folder, selectedTruck, StringComparison.Ordinal);
            string keepBody = null, keepTex = null;
            Dictionary<int, BodyState> keepB = null;
            Dictionary<string, Vector3> keepP = null, keepL = null;
            if (inherit)
            {
                keepBody = selectedBody;
                keepTex = activeTexturePath;
                keepB = new Dictionary<int, BodyState>();
                foreach (KeyValuePair<int, BodyState> kv in bodyStates)
                {
                    var b = new BodyState();
                    b.Off = kv.Value.Off;
                    b.Rot = kv.Value.Rot;
                    keepB[kv.Key] = b;
                }
                keepP = new Dictionary<string, Vector3>(partOffsets, StringComparer.Ordinal);
                keepL = new Dictionary<string, Vector3>(legacyOffsets, StringComparer.Ordinal);
            }

            ParkActive();

            if (slot != null)
            {
                LoadSlot(slot);
                RefreshBodyList();
                if (!string.IsNullOrEmpty(selectedBody)) { RefreshRepList(); level = 2; }
                else level = 1;
                BuildVehicleOptions();
                LogLayout();
                status = "Выбрано ТС: " + vehicleLabel +
                         (wantInstalled ? ".\nКузов «" + selectedBody + "» на нём сохранён." : ".");
                return;
            }

            selectedTruck = folder;
            lockedVehicle = target;
            if (inherit)
            {
                selectedBody = keepBody;
                activeTexturePath = keepTex;
                bodyStates = keepB;
                partOffsets = keepP;
                legacyOffsets = keepL;
            }
            RefreshBodyList();
            RescanSections();
            if (vehicleTr == null) return;
            if (inherit)
            {
                RefreshRepList();
                level = 2;
                status = "Выбрано ТС: " + vehicleLabel + ".\nКузов на нём не установлен: нажмите «Установить ВСЕ секции и текстуру».";
            }
            else
            {
                level = 1;
                status = "Выбрано ТС: " + vehicleLabel + ".\nВыберите кузов для него.";
            }
        }

        private void LogLayout()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Структура ТС: " + GetPath(vehicleTr) + " (" + vehicleComp.GetType().Name + ", id " + vehicleComp.GetInstanceID() + ")");
            sb.AppendLine("  обёртка: " + GetPath(wrapperTr) + (wrapperTr == vehicleTr ? " (само ТС)" : ""));
            sb.AppendLine("  секций: " + sections.Count);
            foreach (VehicleSection s in sections)
            {
                sb.Append("  [" + s.Index + "] корень=" + GetPath(s.Root) + " hint=" + (s.Hint ?? "-") + " файл=" + s.ModelFile);
                if (s.BodyComp != null)
                {
                    Mesh om = OrigMesh(s.BodyComp);
                    sb.AppendLine(" кузов=" + GetPath(s.BodyComp.transform) + " (" + (om != null ? om.vertexCount : 0) + "v)");
                }
                else sb.AppendLine(" кузов=НЕ НАЙДЕН");
                foreach (PartGroup g in s.Groups)
                    sb.AppendLine("      " + g.Label + " [" + g.JsonKey + "] узлов: " + g.Nodes.Count + " (" + g.NodesText + ")");
            }
            foreach (PartGroup g in bogieGroups)
                sb.AppendLine("  " + g.Label + " [" + g.JsonKey + "] узлов: " + g.Nodes.Count + " (" + g.NodesText + ")");
            string text = sb.ToString().TrimEnd();
            if (text != lastLayout)
            {
                lastLayout = text;
                Logger.LogInfo(text);
            }
        }

        private void DumpHierarchy()
        {
            Transform root = wrapperTr != null ? wrapperTr : vehicleTr;
            if (root == null) { status = "ТС не найдено, дампить нечего."; return; }
            var sb = new StringBuilder();
            sb.AppendLine("Дамп иерархии: " + GetPath(root));
            int lines = 0;
            DumpNode(root, 0, sb, ref lines);
            Logger.LogInfo(sb.ToString());
            status = "Дамп записан в лог (" + lines + " строк).";
        }

        private static void DumpNode(Transform t, int depth, StringBuilder sb, ref int lines)
        {
            if (lines > 4000 || depth > 14) return;
            lines++;
            sb.Append(' ', depth * 2);
            sb.Append(t.name);
            if (!t.gameObject.activeSelf) sb.Append(" (off)");
            var mf = t.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) sb.Append(" [mesh " + mf.sharedMesh.name + " " + mf.sharedMesh.vertexCount + "v]");
            var sk = t.GetComponent<SkinnedMeshRenderer>();
            if (sk != null && sk.sharedMesh != null) sb.Append(" [skinned " + sk.sharedMesh.name + " " + sk.sharedMesh.vertexCount + "v]");
            sb.Append(" pos=" + t.localPosition.ToString("F3"));
            sb.AppendLine();
            for (int i = 0; i < t.childCount; i++) DumpNode(t.GetChild(i), depth + 1, sb, ref lines);
        }

        // ───────────── установка кузова ─────────────

        private string BodyDir() { return Path.Combine(Path.Combine(modsRoot, selectedTruck), selectedBody); }

        private BodyState GetState(int idx)
        {
            BodyState s;
            if (!bodyStates.TryGetValue(idx, out s)) { s = new BodyState(); bodyStates[idx] = s; }
            return s;
        }

        private VehicleSection FindSec(int idx)
        {
            foreach (VehicleSection s in sections) if (s.Index == idx) return s;
            return null;
        }

        private static Bounds BoundsOf(List<Vector3> v)
        {
            Vector3 mn = v[0], mx = v[0];
            for (int i = 1; i < v.Count; i++)
            {
                mn = Vector3.Min(mn, v[i]);
                mx = Vector3.Max(mx, v[i]);
            }
            var b = new Bounds();
            b.SetMinMax(mn, mx);
            return b;
        }

        private static Material FirstMaterial(Material[] mats)
        {
            if (mats == null) return null;
            foreach (Material m in mats) if (m != null) return m;
            return null;
        }

        private Texture2D LoadTexture(string path)
        {
            Texture2D t;
            if (textureCache.TryGetValue(path, out t) && t != null) return t;
            byte[] bytes = File.ReadAllBytes(path);
            t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!t.LoadImage(bytes)) throw new Exception("Не удалось прочитать текстуру " + path);
            t.name = Path.GetFileName(path);
            textureCache[path] = t;
            
            // Логируем информацию о текстуре
            Logger.LogInfo($"[Texture] Загружена: {Path.GetFileName(path)}, размер={t.width}x{t.height}, формат={t.format}, mipmaps={t.mipmapCount}");
            
            // Проверяем есть ли альфа-канал (проверяем всю текстуру с шагом)
            if (t.width > 0 && t.height > 0)
            {
                bool hasFullAlpha = false;      // полностью прозрачные пиксели (alpha < 0.05)
                bool hasSemiAlpha = false;      // полупрозрачные пиксели (0.05 <= alpha <= 0.95)
                int fullAlphaCount = 0;
                int semiAlphaCount = 0;
                int totalChecked = 0;
                int stepX = Mathf.Max(1, t.width / 100);
                int stepY = Mathf.Max(1, t.height / 100);
                
                for (int y = 0; y < t.height; y += stepY)
                {
                    for (int x = 0; x < t.width; x += stepX)
                    {
                        Color c = t.GetPixel(x, y);
                        totalChecked++;
                        if (c.a < 0.05f)
                        {
                            hasFullAlpha = true;
                            fullAlphaCount++;
                        }
                        else if (c.a <= 0.95f)
                        {
                            hasSemiAlpha = true;
                            semiAlphaCount++;
                        }
                    }
                }
                
                string alphaInfo;
                if (hasSemiAlpha)
                {
                    alphaInfo = $"ОБНАРУЖЕН полупрозрачный альфа-канал ({semiAlphaCount} полупрозрачных, {fullAlphaCount} полностью прозрачных из {totalChecked})";
                    Logger.LogInfo($"[Texture] {alphaInfo} → рекомендуется Transparent режим");
                }
                else if (hasFullAlpha)
                {
                    alphaInfo = $"ОБНАРУЖЕН альфа-канал ({fullAlphaCount} полностью прозрачных из {totalChecked})";
                    Logger.LogInfo($"[Texture] {alphaInfo} → рекомендуется Cutout режим");
                }
                else
                {
                    alphaInfo = "не обнаружен (все пиксели непрозрачные)";
                    Logger.LogInfo($"[Texture] {alphaInfo}");
                }
                
                // Сохраняем информацию о текстуре для автоопределения режима
                textureAlphaInfo[path] = new TextureAlphaInfo { HasFullAlpha = hasFullAlpha, HasSemiAlpha = hasSemiAlpha };
            }
            
            return t;
        }

        // Текстуры, которыми пользуются кузова на других ТС, не уничтожаются
        private void ClearTextures()
        {
            var keep = new HashSet<Texture>();
            foreach (VehicleSlot p in parked)
            {
                foreach (VehicleSection s in p.Sections)
                {
                    if (s.BodyComp == null) continue;
                    var k = s.BodyComp.GetComponent<OriginalMeshKeeper>();
                    if (k != null && k.CustomMaterial != null && k.CustomMaterial.mainTexture != null)
                        keep.Add(k.CustomMaterial.mainTexture);
                }
            }
            foreach (Texture2D t in textureCache.Values)
                if (t != null && !keep.Contains(t)) UnityEngine.Object.Destroy(t);
            textureCache.Clear();
            activeTexturePath = null;
        }

        private Texture2D GetActiveTexture()
        {
            string p = activeTexturePath;
            if (string.IsNullOrEmpty(p))
            {
                string sh = Path.Combine(BodyDir(), "shablon.png");
                if (File.Exists(sh)) p = sh;
            }
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return null;
            return LoadTexture(p);
        }

        private static void ApplyTexture(OriginalMeshKeeper k, Texture2D tex)
        {
            if (k == null || k.CustomMaterial == null || tex == null) return;
            k.CustomMaterial.mainTexture = tex;
            if (k.CustomMaterial.HasProperty("_BaseMap")) k.CustomMaterial.SetTexture("_BaseMap", tex);
        }

        // Настройка материала для поддержки прозрачности.
        // Opaque — как обычно (альфа игнорируется, оригинальный шейдер игры).
        // Cutout  — бинарная прозрачность: пиксель либо полностью видим, либо нет.
        //           Для корректной работы заменяем шейдер на Standard (cutout).
        // Transparent — полноценное альфа-смешивание: видно объекты за поверхностью.
        //               Для корректной работы заменяем шейдер на Standard (transparent).
        private void ApplyAlphaModeMaterial(Material mat, AlphaMode mode, float cutoff)
        {
            if (mat == null) return;

            // Логируем начальное состояние
            string originalShader = mat.shader != null ? mat.shader.name : "null";
            Logger.LogInfo($"[AlphaMode] Применяем режим {mode}, cutoff={cutoff:F2}, оригинальный шейдер: {originalShader}");

            // Сброс: отключаем все альфа-ключевые слова
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.DisableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");

            switch (mode)
            {
                case AlphaMode.Opaque:
                    // Возвращаемся к оригинальному шейдеру игры — он сохраняется в CustomMaterial.name
                    // Ничего не меняем, пусть остаётся как есть
                    mat.renderQueue = -1;
                    mat.SetOverrideTag("RenderType", "");
                    Logger.LogInfo($"[AlphaMode] Opaque режим — оставляем шейдер {originalShader}");
                    break;

                case AlphaMode.Cutout:
                    // Переключаем на Standard шейдер с режимом Cutout
                    // Standard шейдер гарантированно поддерживает альфа-вырезание
                    {
                        Shader std = Shader.Find("Standard");
                        Logger.LogInfo($"[AlphaMode] Ищем Standard шейдер: {(std != null ? "НАЙДЕН" : "НЕ НАЙДЕН")}");
                        
                        // Пробуем несколько шейдеров по порядку
                        string[] shaderNames = { "Standard", "Legacy Shaders/Transparent/Cutout/Diffuse", "Legacy Shaders/Transparent/Diffuse" };
                        bool shaderSet = false;
                        
                        foreach (string shaderName in shaderNames)
                        {
                            Shader s = Shader.Find(shaderName);
                            Logger.LogInfo($"[AlphaMode]   Пробуем '{shaderName}': {(s != null ? "НАЙДЕН" : "не найден")}");
                            if (s != null)
                            {
                                mat.shader = s;
                                shaderSet = true;
                                Logger.LogInfo($"[AlphaMode]   Установлен шейдер: {s.name}");
                                break;
                            }
                        }
                        
                        if (!shaderSet)
                        {
                            Logger.LogWarning($"[AlphaMode] ВНИМАНИЕ: Не удалось найти подходящий шейдер! Оставляем {originalShader}");
                        }
                        
                        mat.EnableKeyword("_ALPHATEST_ON");
                        mat.SetFloat("_Mode", 1f);
                        mat.SetFloat("_Cutoff", Mathf.Clamp(cutoff, 0.01f, 0.99f));
                        mat.renderQueue = 2450;
                        mat.SetOverrideTag("RenderType", "TransparentCutout");
                        mat.SetFloat("_ZWrite", 1f);
                        mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
                        mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.Zero);
                        Logger.LogInfo($"[AlphaMode] Cutout: _Mode=1, _Cutoff={cutoff:F2}, renderQueue=2450");
                    }
                    break;

                case AlphaMode.Transparent:
                    // Переключаем на Standard шейдер с режимом Transparent
                    // Позволяет видеть объекты за полупрозрачной поверхностью
                    // ZWrite оставляем включённым чтобы не ломать рендеринг других объектов
                    {
                        Shader std = Shader.Find("Standard");
                        Logger.LogInfo($"[AlphaMode] Ищем Standard шейдер: {(std != null ? "НАЙДЕН" : "НЕ НАЙДЕН")}");
                        
                        // Пробуем несколько шейдеров по порядку
                        string[] shaderNames = { "Standard", "Legacy Shaders/Transparent/Diffuse" };
                        bool shaderSet = false;
                        
                        foreach (string shaderName in shaderNames)
                        {
                            Shader s = Shader.Find(shaderName);
                            Logger.LogInfo($"[AlphaMode]   Пробуем '{shaderName}': {(s != null ? "НАЙДЕН" : "не найден")}");
                            if (s != null)
                            {
                                mat.shader = s;
                                shaderSet = true;
                                Logger.LogInfo($"[AlphaMode]   Установлен шейдер: {s.name}");
                                break;
                            }
                        }
                        
                        if (!shaderSet)
                        {
                            Logger.LogWarning($"[AlphaMode] ВНИМАНИЕ: Не удалось найти подходящий шейдер! Оставляем {originalShader}");
                        }
                        
                        mat.EnableKeyword("_ALPHABLEND_ON");
                        mat.SetFloat("_Mode", 3f);
                        mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                        mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                        mat.SetFloat("_ZWrite", 1f); // Оставляем включённым чтобы не ломать другие объекты
                        mat.renderQueue = 3000;
                        mat.SetOverrideTag("RenderType", "Transparent");
                        Logger.LogInfo($"[AlphaMode] Transparent: _Mode=3, renderQueue=3000, ZWrite=1 (безопасный режим)");
                    }
                    break;
            }
            
            // Логируем финальное состояние
            string finalShader = mat.shader != null ? mat.shader.name : "null";
            Logger.LogInfo($"[AlphaMode] Финальный шейдер: {finalShader}, renderQueue={mat.renderQueue}");
        }

        // Применяет текущий альфа-режим из BodyState к материалу указанной секции
        private void ApplyAlphaToSection(int sectionIndex)
        {
            VehicleSection s = FindSec(sectionIndex);
            if (s == null || s.BodyComp == null) return;
            var k = s.BodyComp.GetComponent<OriginalMeshKeeper>();
            if (k == null || k.CustomMaterial == null) return;
            BodyState st = GetState(sectionIndex);
            ApplyAlphaModeMaterial(k.CustomMaterial, st.AlphaMode, st.Cutoff);
        }

        // Применяет альфа-режимы ко всем установленным секциям (после загрузки конфига, переключения слота)
        private void ReapplyAllAlphaModes()
        {
            foreach (VehicleSection s in sections)
            {
                if (s.BodyComp == null) continue;
                var k = s.BodyComp.GetComponent<OriginalMeshKeeper>();
                if (k == null || k.CustomMaterial == null) continue;
                BodyState st = GetState(s.Index);
                ApplyAlphaModeMaterial(k.CustomMaterial, st.AlphaMode, st.Cutoff);
            }
        }

        private void SetActiveTexture(string path)
        {
            activeTexturePath = path;
            Texture2D tex = LoadTexture(path);
            
            // Автоопределение режима альфы если текущий Opaque
            TextureAlphaInfo info;
            if (textureAlphaInfo.TryGetValue(path, out info))
            {
                foreach (VehicleSection s in sections)
                {
                    BodyState st = GetState(s.Index);
                    if (st.AlphaMode == AlphaMode.Opaque)
                    {
                        if (info.HasSemiAlpha)
                        {
                            st.AlphaMode = AlphaMode.Transparent;
                            Logger.LogInfo($"[AutoMode] Секция {s.Index}: автопереключение на Transparent (полупрозрачные пиксели)");
                        }
                        else if (info.HasFullAlpha)
                        {
                            st.AlphaMode = AlphaMode.Cutout;
                            Logger.LogInfo($"[AutoMode] Секция {s.Index}: автопереключение на Cutout (полностью прозрачные пиксели)");
                        }
                    }
                }
            }
            
            foreach (VehicleSection s in sections)
            {
                if (s.BodyComp == null) continue;
                ApplyTexture(s.BodyComp.GetComponent<OriginalMeshKeeper>(), tex);
                ApplyAlphaModeMaterial(s.BodyComp.GetComponent<OriginalMeshKeeper>().CustomMaterial, GetState(s.Index).AlphaMode, GetState(s.Index).Cutoff);
            }
            status = "Текстура: " + Path.GetFileName(path);
        }

        private bool InstallSection(VehicleSection s, out string msg)
        {
            string head = "Секция " + s.Index + " (" + s.Root.name + "): ";
            string path = Path.Combine(BodyDir(), s.ModelFile);
            if (!File.Exists(path)) { msg = head + s.ModelFile + " не найден, секция пропущена."; return false; }

            if (s.BodyComp == null) s.BodyComp = FindSectionBody(s, true);
            if (s.BodyComp == null)
            {
                msg = head + "меш кузова" + (s.Hint != null ? " (" + string.Join("/", HintWords(s.Hint)) + ")" : "") + " не найден, см. лог.";
                return false;
            }

            ObjData d = ObjLoader.Load(path);
            if (d.V.Count == 0 || d.T.Count == 0) { msg = head + s.ModelFile + " пуст."; return false; }

            Component comp = s.BodyComp;
            var keeper = comp.GetComponent<OriginalMeshKeeper>();
            if (keeper == null)
            {
                keeper = comp.gameObject.AddComponent<OriginalMeshKeeper>();
                keeper.OriginalMesh = OrigMesh(comp);
                Renderer orr = comp.GetComponent<Renderer>();
                keeper.OriginalMaterials = orr != null ? orr.sharedMaterials : null;
            }
            if (keeper.OriginalMesh == null) { msg = head + "у оригинального кузова нет меша."; return false; }

            // выравнивание: центр X/Z и нижняя точка Y оригинального меша
            Bounds ob = keeper.OriginalMesh.bounds;
            Bounds nb = BoundsOf(d.V);
            Vector3 shift = new Vector3(ob.center.x - nb.center.x, ob.min.y - nb.min.y, ob.center.z - nb.center.z);
            for (int i = 0; i < d.V.Count; i++) d.V[i] = d.V[i] + shift;
            keeper.Pivot = BoundsOf(d.V).center;

            var m = new Mesh();
            m.name = "CustomBody";
            if (d.V.Count > 65535) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            m.vertices = d.V.ToArray();
            if (d.HasUV) m.uv = d.UV.ToArray();
            m.triangles = d.T.ToArray();
            if (d.HasNormals) m.normals = d.N.ToArray(); else m.RecalculateNormals();
            if (d.HasUV) { try { m.RecalculateTangents(); } catch (Exception) { } }
            m.RecalculateBounds();

            Mesh oldMesh = keeper.CustomMesh;
            keeper.CustomMesh = m;
            keeper.BaseVertices = m.vertices;
            keeper.BaseNormals = m.normals;
            keeper.BaseTangents = m.tangents;

            // материал: копия оригинального (шейдер игры сохраняется)
            if (keeper.CustomMaterial == null)
            {
                Material src = FirstMaterial(keeper.OriginalMaterials);
                if (src == null) { msg = head + "у оригинального кузова нет материала."; return false; }
                keeper.CustomMaterial = new Material(src);
                keeper.CustomMaterial.name = "CustomBodyMat";
            }
            ApplyTexture(keeper, GetActiveTexture());
            ApplyAlphaModeMaterial(keeper.CustomMaterial, GetState(s.Index).AlphaMode, GetState(s.Index).Cutoff);
            
            Logger.LogInfo($"[Install] Секция {s.Index}: текстура установлена, альфа-режим={GetState(s.Index).AlphaMode}, cutoff={GetState(s.Index).Cutoff:F2}");

            var sk = comp as SkinnedMeshRenderer;
            if (sk != null)
            {
                if (keeper.Overlay == null)
                {
                    var go = new GameObject(OverlayName);
                    go.transform.SetParent(sk.transform.parent, false);
                    go.transform.localPosition = sk.transform.localPosition;
                    go.transform.localRotation = sk.transform.localRotation;
                    go.transform.localScale = sk.transform.localScale;
                    go.layer = sk.gameObject.layer;
                    go.AddComponent<MeshFilter>();
                    var omr = go.AddComponent<MeshRenderer>();
                    omr.shadowCastingMode = sk.shadowCastingMode;
                    omr.receiveShadows = sk.receiveShadows;
                    keeper.Overlay = go;
                }
                keeper.TargetFilter = keeper.Overlay.GetComponent<MeshFilter>();
                keeper.Overlay.GetComponent<MeshRenderer>().sharedMaterials = new[] { keeper.CustomMaterial };
                sk.enabled = false;
            }
            else
            {
                var mf = (MeshFilter)comp;
                keeper.TargetFilter = mf;
                var mr = mf.GetComponent<MeshRenderer>();
                mr.sharedMaterials = new[] { keeper.CustomMaterial };
                mr.enabled = true;
            }
            keeper.TargetFilter.sharedMesh = m;
            if (oldMesh != null) UnityEngine.Object.Destroy(oldMesh);

            ApplyBodyState(s);
            if (hideDoors) SetDoorsHidden(s.Root, true);
            msg = head + "кузов установлен -> " + comp.gameObject.name;
            return true;
        }

        private void InstallAll(bool rescan)
        {
            if (rescan || sections.Count == 0 || vehicleTr == null) RescanSections();
            if (sections.Count == 0) return;
            var sb = new StringBuilder();
            bool any = false;
            foreach (VehicleSection s in sections)
            {
                string msg;
                if (InstallSection(s, out msg)) any = true;
                sb.AppendLine(msg);
            }
            for (int k = sections.Count + 1; k <= MaxSections; k++)
            {
                string f = "model_" + k + ".obj";
                if (File.Exists(Path.Combine(BodyDir(), f)))
                    sb.AppendLine(f + " пропущен: у этого ТС " + (sections.Count == 1 ? "одна секция." : "секций: " + sections.Count + "."));
            }
            if (any) wantInstalled = true;
            status = sb.ToString().TrimEnd();
            Logger.LogInfo(status);
        }

        private void InstallOne(int sectionIndex)
        {
            if (vehicleTr == null) RescanSections();
            VehicleSection s = FindSec(sectionIndex);
            if (s == null) { if (sections.Count > 0) status = "Секции " + sectionIndex + " нет."; return; }
            string msg;
            if (InstallSection(s, out msg)) wantInstalled = true;
            status = msg;
            Logger.LogInfo(status);
        }

        private void ApplyBodyState(VehicleSection s)
        {
            if (s == null || s.BodyComp == null) return;
            var k = s.BodyComp.GetComponent<OriginalMeshKeeper>();
            if (k == null || k.CustomMesh == null || k.BaseVertices == null) return;
            BodyState st = GetState(s.Index);
            Quaternion q = Quaternion.Euler(st.Rot);

            var v = new Vector3[k.BaseVertices.Length];
            for (int i = 0; i < v.Length; i++)
                v[i] = k.Pivot + q * (k.BaseVertices[i] - k.Pivot) + st.Off;
            k.CustomMesh.vertices = v;

            if (k.BaseNormals != null && k.BaseNormals.Length == v.Length)
            {
                var n = new Vector3[v.Length];
                for (int i = 0; i < n.Length; i++) n[i] = q * k.BaseNormals[i];
                k.CustomMesh.normals = n;
            }
            if (k.BaseTangents != null && k.BaseTangents.Length == v.Length)
            {
                var tg = new Vector4[v.Length];
                for (int i = 0; i < tg.Length; i++)
                {
                    Vector4 b = k.BaseTangents[i];
                    Vector3 r = q * new Vector3(b.x, b.y, b.z);
                    tg[i] = new Vector4(r.x, r.y, r.z, b.w);
                }
                k.CustomMesh.tangents = tg;
            }
            k.CustomMesh.RecalculateBounds();
        }

        private void BodyShift(int si, int axis, int dir)
        {
            BodyState st = GetState(si);
            Vector3 o = st.Off;
            o[axis] = Snap(o[axis] + dir * Step);
            st.Off = o;
            ApplyBodyState(FindSec(si));
        }

        private void BodyRotate(int si, int axis)
        {
            BodyState st = GetState(si);
            Vector3 r = st.Rot;
            r[axis] = (r[axis] + 90f) % 360f;
            st.Rot = r;
            ApplyBodyState(FindSec(si));
        }

        private void BodyResetTransform(int si)
        {
            BodyState st = GetState(si);
            st.Off = Vector3.zero;
            st.Rot = Vector3.zero;
            ApplyBodyState(FindSec(si));
        }

        // ───────────── двери ─────────────

        private static void SetDoorsHidden(Transform root, bool hide)
        {
            if (root == null) return;
            if (!hide)
            {
                foreach (HiddenByMod h in root.GetComponentsInChildren<HiddenByMod>(true))
                {
                    Renderer r = h.GetComponent<Renderer>();
                    if (r != null) r.enabled = true;
                    UnityEngine.Object.DestroyImmediate(h);
                }
                return;
            }
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r.gameObject.name == OverlayName) continue;
                bool door = false;
                for (Transform x = r.transform; x != null && x != root; x = x.parent)
                {
                    if (x.name.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0) { door = true; break; }
                }
                if (!door) continue;
                if (r.GetComponent<HiddenByMod>() == null)
                {
                    if (r.enabled)
                    {
                        r.enabled = false;
                        r.gameObject.AddComponent<HiddenByMod>();
                    }
                }
                else if (r.enabled) r.enabled = false;   // игра включила дверь обратно
            }
        }

        private void ToggleDoors()
        {
            hideDoors = !hideDoors;
            foreach (VehicleSection s in sections)
            {
                if (s.BodyComp != null && s.BodyComp.GetComponent<OriginalMeshKeeper>() != null)
                    SetDoorsHidden(s.Root, hideDoors);
            }
            foreach (VehicleSlot p in parked)
            {
                if (p.Comp == null) continue;
                foreach (VehicleSection s in p.Sections)
                {
                    if (s.BodyComp != null && s.BodyComp.GetComponent<OriginalMeshKeeper>() != null)
                        SetDoorsHidden(s.Root, hideDoors);
                }
            }
            status = hideDoors ? "Двери оригинала скрыты." : "Двери оригинала показаны.";
        }

        // ───────────── возврат оригинала ─────────────

        // protect: объекты, которые нельзя уничтожать (может быть null)
        private static void RevertKeeper(OriginalMeshKeeper k, HashSet<UnityEngine.Object> protect)
        {
            var sk = k.GetComponent<SkinnedMeshRenderer>();
            var mf = k.GetComponent<MeshFilter>();
            if (sk != null) sk.enabled = true;
            else if (mf != null)
            {
                mf.sharedMesh = k.OriginalMesh;
                var mr = k.GetComponent<MeshRenderer>();
                if (mr != null && k.OriginalMaterials != null) mr.sharedMaterials = k.OriginalMaterials;
            }
            // DestroyImmediate: иначе объект живёт до конца кадра и мешает немедленной переустановке
            if (k.Overlay != null && (protect == null || !protect.Contains(k.Overlay)))
                UnityEngine.Object.DestroyImmediate(k.Overlay);
            // оверлеи рядом (например, копия, доставшаяся клону)
            Transform par = k.transform.parent;
            if (par != null)
            {
                for (int i = par.childCount - 1; i >= 0; i--)
                {
                    Transform c = par.GetChild(i);
                    if (c.name != OverlayName) continue;
                    if (protect != null && protect.Contains(c.gameObject)) continue;
                    UnityEngine.Object.DestroyImmediate(c.gameObject);
                }
            }
            if (k.CustomMesh != null && (protect == null || !protect.Contains(k.CustomMesh)))
                UnityEngine.Object.DestroyImmediate(k.CustomMesh);
            if (k.CustomMaterial != null && (protect == null || !protect.Contains(k.CustomMaterial)))
                UnityEngine.Object.DestroyImmediate(k.CustomMaterial);
            UnityEngine.Object.DestroyImmediate(k);
        }

        // Снимает кузов только с выбранного ТС
        private int RevertKeepers()
        {
            Transform scope = ScopeRoot();
            if (scope == null) return 0;
            int n = 0;
            foreach (OriginalMeshKeeper k in scope.GetComponentsInChildren<OriginalMeshKeeper>(true))
            {
                RevertKeeper(k, null);
                n++;
            }
            SetDoorsHidden(scope, false);
            return n;
        }

        private void RevertAll()
        {
            if (wrapperTr == null && vehicleTr == null) { status = "ТС не найдено."; return; }
            RevertKeepers();
            wantInstalled = false;
            status = "Оригинальный кузов возвращён на выбранном ТС.";
            Logger.LogInfo(status);
            RescanSections();
        }

        // ───────────── конфиг ─────────────

        private static bool IsNewKey(string key)
        {
            if (key.StartsWith("Bogie_", StringComparison.Ordinal)) return true;
            return key.Length > 1 && key[0] == 'S' && char.IsDigit(key[1]);
        }

        private string ConfigPath() { return Path.Combine(BodyDir(), "mod_config.json"); }

        private static string JsonEsc(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        // Сначала разбирает файл во временные словари, и только при успехе заменяет текущее состояние
        private bool ReadConfig()
        {
            string p = ConfigPath();
            if (!File.Exists(p)) return false;
            object root = MiniJson.Parse(File.ReadAllText(p, Encoding.UTF8));
            var d = root as Dictionary<string, object>;
            if (d == null) throw new Exception("mod_config.json: корень не объект");

            var newBody = new Dictionary<int, BodyState>();
            var newParts = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            var newLegacy = new Dictionary<string, Vector3>(StringComparer.Ordinal);

            foreach (string key in MiniJson.ObjectKeys(d))
            {
                var o = d[key] as Dictionary<string, object>;
                if (o == null) continue;
                if (key == "Body" || key.StartsWith("Body_", StringComparison.Ordinal))
                {
                    int idx = 1;
                    if (key != "Body" && !int.TryParse(key.Substring(5), out idx)) continue;
                    var st = new BodyState();
                    st.Off = new Vector3(MiniJson.Num(o, "offsetX", 0), MiniJson.Num(o, "offsetY", 0), MiniJson.Num(o, "offsetZ", 0));
                    st.Rot = new Vector3(MiniJson.Num(o, "rotX", 0), MiniJson.Num(o, "rotY", 0), MiniJson.Num(o, "rotZ", 0));
                    st.AlphaMode = (AlphaMode)Mathf.Clamp((int)MiniJson.Num(o, "alphaMode", 0), 0, 2);
                    float cf = MiniJson.Num(o, "cutoff", 0.15f);
                    st.Cutoff = Mathf.Clamp(cf, 0.01f, 0.99f);
                    newBody[idx] = st;
                }
                else if (o.ContainsKey("offX") || o.ContainsKey("offY") || o.ContainsKey("offZ"))
                {
                    var v = new Vector3(MiniJson.Num(o, "offX", 0), MiniJson.Num(o, "offY", 0), MiniJson.Num(o, "offZ", 0));
                    if (IsNewKey(key)) newParts[key] = v; else newLegacy[key] = v;
                }
                else if (o.ContainsKey("posX") || o.ContainsKey("posY") || o.ContainsKey("posZ"))
                {
                    Logger.LogWarning("Запись '" + key + "' в старом формате (posX/posY/posZ) пропущена, задайте смещение заново.");
                }
            }

            bodyStates.Clear();
            foreach (var kv in newBody) bodyStates[kv.Key] = kv.Value;
            partOffsets.Clear();
            foreach (var kv in newParts) partOffsets[kv.Key] = kv.Value;
            legacyOffsets.Clear();
            foreach (var kv in newLegacy) legacyOffsets[kv.Key] = kv.Value;
            return true;
        }

        private void LoadConfigAndApply()
        {
            if (string.IsNullOrEmpty(selectedBody)) { status = "Кузов не выбран."; return; }
            if (!ReadConfig()) { status = "mod_config.json не найден: " + ConfigPath(); return; }
            if (vehicleTr == null || sections.Count == 0) RescanSections();
            RefreshGroupOffsetsFromDictionaries();
            foreach (VehicleSection s in sections) ApplyBodyState(s);
            ReapplyAllAlphaModes();

            // ключи из файла, которым не нашлось группы на этом ТС
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (PartGroup g in AllGroups())
            {
                known.Add(g.JsonKey);
                foreach (string lk in g.LegacyKeys) known.Add(lk);
            }
            var lost = new List<string>();
            foreach (string k in partOffsets.Keys) if (!known.Contains(k)) lost.Add(k);
            foreach (string k in legacyOffsets.Keys) if (!known.Contains(k)) lost.Add(k);

            int groups = 0;
            foreach (PartGroup g in AllGroups()) groups++;
            status = "Конфиг загружен: секций кузова " + bodyStates.Count + ", групп узлов на ТС " + groups + ".";
            if (lost.Count > 0)
            {
                status += "\nНе найдены на этом ТС: " + string.Join(", ", lost.ToArray());
                Logger.LogWarning("Ключи конфига без группы на ТС: " + string.Join(", ", lost.ToArray()));
            }
        }

        private static string Fmt(float f)
        {
            if (Mathf.Abs(f) < 1e-6f) f = 0f;
            return f.ToString("0.#####", CultureInfo.InvariantCulture);
        }

        private void SaveConfig()
        {
            if (string.IsNullOrEmpty(selectedBody)) { status = "Кузов не выбран."; return; }
            foreach (PartGroup g in AllGroups()) partOffsets[g.JsonKey] = g.Offset;
            foreach (VehicleSection s in sections) GetState(s.Index);

            var entries = new List<string>();
            var idxs = new List<int>(bodyStates.Keys);
            idxs.Sort();
            foreach (int i in idxs)
            {
                BodyState st = bodyStates[i];
                entries.Add("  \"" + (i == 1 ? "Body" : "Body_" + i) + "\": { \"offsetX\": " + Fmt(st.Off.x) +
                            ", \"offsetY\": " + Fmt(st.Off.y) + ", \"offsetZ\": " + Fmt(st.Off.z) +
                            ", \"rotX\": " + Fmt(st.Rot.x) + ", \"rotY\": " + Fmt(st.Rot.y) + ", \"rotZ\": " + Fmt(st.Rot.z) +
                            ", \"alphaMode\": " + (int)st.AlphaMode +
                            ", \"cutoff\": " + Fmt(st.Cutoff) + " }");
            }
            var keys = new List<string>(partOffsets.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (string k in keys)
            {
                Vector3 v = partOffsets[k];
                entries.Add("  \"" + JsonEsc(k) + "\": { \"isValid\": true, \"offX\": " + Fmt(v.x) +
                            ", \"offY\": " + Fmt(v.y) + ", \"offZ\": " + Fmt(v.z) + " }");
            }

            // старые ключи: те, что перенесены в новые группы, не пишем; остальные сохраняем, чтобы не терять данные
            var migrated = new HashSet<string>(StringComparer.Ordinal);
            foreach (PartGroup g in AllGroups())
                foreach (string lk in g.LegacyKeys) migrated.Add(lk);
            var lkeys = new List<string>(legacyOffsets.Keys);
            lkeys.Sort(StringComparer.Ordinal);
            foreach (string k in lkeys)
            {
                if (migrated.Contains(k)) continue;
                Vector3 v = legacyOffsets[k];
                entries.Add("  \"" + JsonEsc(k) + "\": { \"isValid\": true, \"offX\": " + Fmt(v.x) +
                            ", \"offY\": " + Fmt(v.y) + ", \"offZ\": " + Fmt(v.z) + " }");
            }

            var sb = new StringBuilder();
            sb.AppendLine("{");
            for (int i = 0; i < entries.Count; i++)
                sb.AppendLine(entries[i] + (i < entries.Count - 1 ? "," : ""));
            sb.AppendLine("}");

            string path = ConfigPath();
            if (File.Exists(path))
            {
                try { File.Copy(path, path + ".bak", true); } catch (Exception) { }
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            status = "Сохранено (" + entries.Count + " записей): " + path;
            Logger.LogInfo(status);
        }

        // ───────────── списки папок ─────────────

        private static List<string> ListDirNames(string path)
        {
            var res = new List<string>();
            if (!Directory.Exists(path)) return res;
            foreach (string d in Directory.GetDirectories(path)) res.Add(Path.GetFileName(d));
            res.Sort(StringComparer.OrdinalIgnoreCase);
            return res;
        }

        private void RefreshVehicleList() { vehicleList = ListDirNames(modsRoot); }
        private void RefreshBodyList() { bodyList = ListDirNames(Path.Combine(modsRoot, selectedTruck)); }

        private void RefreshRepList()
        {
            repFiles = new List<string>();
            string dir = BodyDir();
            string sh = Path.Combine(dir, "shablon.png");
            if (File.Exists(sh)) repFiles.Add(sh);
            string rep = Path.Combine(dir, "Rep");
            if (Directory.Exists(rep))
            {
                var files = new List<string>(Directory.GetFiles(rep, "*.png"));
                files.Sort(StringComparer.OrdinalIgnoreCase);
                repFiles.AddRange(files);
            }
        }

        private void SelectVehicleFolder(string name)
        {
            // другая папка ТС: прежнее ТС со своим кузовом откладывается и остаётся на сцене как есть
            if (!string.Equals(name, selectedTruck, StringComparison.Ordinal)) ParkActive();
            selectedTruck = name;
            RefreshBodyList();
            level = 1;
            status = "";
        }

        private void SelectBody(string n)
        {
            // тот же кузов уже стоит: не перечитываем конфиг, чтобы не потерять несохранённые правки
            if (n == selectedBody && wantInstalled && vehicleTr != null)
            {
                RefreshRepList();
                level = 2;
                status = "Кузов уже установлен, текущие правки сохранены.";
                return;
            }
            RevertKeepers();
            RestoreGroups();
            ClearTextures();
            selectedBody = n;
            bodyStates.Clear();
            partOffsets.Clear();
            legacyOffsets.Clear();
            wantInstalled = false;
            string cfgWarn = null;
            try { ReadConfig(); }
            catch (Exception e)
            {
                cfgWarn = "Конфиг не прочитан (" + e.Message + "), установлено без смещений.";
                Logger.LogError(e.ToString());
            }
            RefreshRepList();
            level = 2;
            InstallAll(true);
            if (cfgWarn != null) status = cfgWarn + "\n" + status;
        }

        // ───────────── GUI ─────────────

        private void EnsureStyles()
        {
            if (wrapStyle != null) return;
            wrapStyle = new GUIStyle(GUI.skin.label);
            wrapStyle.wordWrap = true;
            errStyle = new GUIStyle(wrapStyle);
            errStyle.normal.textColor = new Color(1f, 0.35f, 0.35f);
        }

        private void OnGUI()
        {
            if (!menuOpen) return;
            Matrix4x4 old = GUI.matrix;
            float sc = Mathf.Max(1f, Screen.height / 1080f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(sc, sc, 1f));
            float vw = Screen.width / sc;
            float vh = Screen.height / sc;
            windowRect.width = 480f;
            windowRect.height = Mathf.Min(700f, vh - 40f);
            windowRect.x = Mathf.Clamp(windowRect.x, 0f, Mathf.Max(0f, vw - 120f));
            windowRect.y = Mathf.Clamp(windowRect.y, 0f, Mathf.Max(0f, vh - 40f));
            windowRect = GUI.Window(WindowId, windowRect, DrawWindow,
                (isTram ? "MTrS" : "MTS") + " Custom Models " + CurrentVersion);
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            EnsureStyles();

            // фиксированные высоты областей: окно не «прыгает» при смене текста
            float scrollH = Mathf.Max(120f, windowRect.height - 20f - 100f - 36f - 24f);
            scroll = GUILayout.BeginScrollView(scroll, false, true, GUIStyle.none, GUI.skin.verticalScrollbar,
                GUILayout.Height(scrollH));
            if (level == 0) DrawLevel0();
            else if (level == 1) DrawLevel1();
            else if (level == 2) DrawLevel2();
            else DrawLevel3();
            GUILayout.EndScrollView();

            statusScroll = GUILayout.BeginScrollView(statusScroll, false, true, GUIStyle.none, GUI.skin.verticalScrollbar,
                GUILayout.Height(100f));
            if (!string.IsNullOrEmpty(errorText)) GUILayout.Label(errorText, errStyle);
            if (!string.IsNullOrEmpty(status)) GUILayout.Label(status, wrapStyle);
            GUILayout.EndScrollView();

            Btn("Закрыть меню", () => menuOpen = false);
            GUI.DragWindow(new Rect(0, 0, 10000, 20));
        }

        private void Btn(string text, Action a, params GUILayoutOption[] opts)
        {
            if (GUILayout.Button(text, opts)) Post(a);
        }

        private void AxisRow(string label, float value, Action<int> onStep)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label + ": " + value.ToString("0.000", CultureInfo.InvariantCulture), GUILayout.Width(190));
            Btn("-", () => onStep(-1), GUILayout.Width(50));
            Btn("+", () => onStep(+1), GUILayout.Width(50));
            GUILayout.EndHorizontal();
        }

        private void StepSelector()
        {
            GUILayout.Label("Шаг:");
            stepIdx = GUILayout.SelectionGrid(Mathf.Clamp(stepIdx, 0, Steps.Length - 1), StepLabels, 3);
        }

        private void DrawLevel0()
        {
            GUILayout.Label("Выберите ТС (" + (isTram ? "трамваи" : "троллейбусы") + "):");
            if (vehicleList.Count == 0) GUILayout.Label("Папки не найдены в " + modsRoot, wrapStyle);
            foreach (string name in vehicleList)
            {
                string n = name;
                Btn(n, () => SelectVehicleFolder(n));
            }
            Btn("Обновить список", RefreshVehicleList);
        }

        private void DrawLevel1()
        {
            GUILayout.Label("ТС: " + selectedTruck + ". Выберите кузов:", wrapStyle);
            if (bodyList.Count == 0) GUILayout.Label("Кузовов нет.");
            foreach (string name in bodyList)
            {
                string n = name;
                Btn((n == selectedBody && wantInstalled ? "* " : "") + n, () => SelectBody(n));
            }
            Btn("<< Назад", () => { level = 0; status = ""; });
        }

        // Компактный список всех ТС игры: выбранное подсвечено зелёным и отмечено звёздочкой
        private void DrawVehicleList()
        {
            if (vehicleOptions.Count == 0)
            {
                GUILayout.Label("ТС на сцене: не найдено.");
                return;
            }
            GUILayout.Label("ТС на сцене: " + vehicleOptions.Count + " (выбранное: зелёное, *)");
            int rows = Mathf.Min(vehicleOptions.Count, 4);
            vehScroll = GUILayout.BeginScrollView(vehScroll, false, vehicleOptions.Count > 4, GUIStyle.none,
                GUI.skin.verticalScrollbar, GUILayout.Height(rows * 24f + 4f));
            foreach (VehicleOption vo in vehicleOptions)
            {
                VehicleOption op = vo;
                if (op.Comp == null) continue;
                bool isCur = op.Comp == vehicleComp && vehicleTr != null;
                Color oc = GUI.backgroundColor;
                if (isCur) GUI.backgroundColor = new Color(0.45f, 1f, 0.45f);
                if (GUILayout.Button((isCur ? "* " : "") + op.Label))
                {
                    Component c = op.Comp;
                    Post(() => SwitchVehicle(c));
                }
                GUI.backgroundColor = oc;
            }
            GUILayout.EndScrollView();
        }

        private void DrawLevel2()
        {
            GUILayout.Label("ТС: " + selectedTruck + "    Кузов: " + selectedBody, wrapStyle);
            Btn("<< К выбору кузова", () => { level = 1; RefreshBodyList(); status = ""; });
            DrawVehicleList();
            if (sections.Count == 0 || vehicleTr == null)
            {
                GUILayout.Label("ТС на сцене не найдено.");
                Btn("Обновить секции", RescanAndReport);
                return;
            }

            if (sections.Count > 1)
            {
                string[] names = new string[sections.Count];
                for (int i = 0; i < names.Length; i++) names[i] = sections[i].Label;
                int cur = Mathf.Clamp(selSection, 0, sections.Count - 1);
                int ns = GUILayout.SelectionGrid(cur, names, Mathf.Min(sections.Count, 2));
                if (ns != cur) { int v = ns; Post(() => selSection = v); }
            }

            VehicleSection sec = sections[Mathf.Clamp(selSection, 0, sections.Count - 1)];
            int si = sec.Index;
            BodyState st = GetState(si);

            GUILayout.Label("Секция " + sec.Label + "   файл: " + sec.ModelFile + (sec.Hint != null ? "  (" + sec.Hint + ")" : ""), wrapStyle);
            GUILayout.Label("Меш: " + (sec.BodyComp != null ? sec.BodyComp.gameObject.name : "не найден"), wrapStyle);

            Btn("Установить ВСЕ секции и текстуру", () => InstallAll(false));
            Btn("Установить только выбранную секцию", () => InstallOne(si));
            Btn("Обновить секции", RescanAndReport);

            GUILayout.Space(4);
            StepSelector();
            for (int a = 0; a < 3; a++)
            {
                int ax = a;
                AxisRow("Сдвиг " + AxisNames[a], st.Off[a], dir => BodyShift(si, ax, dir));
            }

            GUILayout.Label("Поворот: X " + st.Rot.x + "   Y " + st.Rot.y + "   Z " + st.Rot.z);
            GUILayout.BeginHorizontal();
            Btn("+90 X", () => BodyRotate(si, 0));
            Btn("+90 Y", () => BodyRotate(si, 1));
            Btn("+90 Z", () => BodyRotate(si, 2));
            Btn("Сброс", () => BodyResetTransform(si));
            GUILayout.EndHorizontal();

            Btn("Скрывать двери оригинала: " + (hideDoors ? "ДА" : "НЕТ"), ToggleDoors);

            // ─── Альфа-режим текстуры ───
            GUILayout.Space(4);
            {
                BodyState bst = GetState(si);
                string[] alphaLabels = { "Непрозрачный", "Cutout (вырезание)", "Прозрачный" };
                int curAlpha = (int)bst.AlphaMode;
                GUILayout.Label("Альфа текстуры:");
                int newAlpha = GUILayout.SelectionGrid(curAlpha, alphaLabels, 3);
                if (newAlpha != curAlpha)
                {
                    int na = newAlpha;
                    Post(() => {
                        GetState(si).AlphaMode = (AlphaMode)na;
                        ApplyAlphaToSection(si);
                    });
                }
                if (bst.AlphaMode == AlphaMode.Cutout)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Порог cutout: " + bst.Cutoff.ToString("0.00", CultureInfo.InvariantCulture), GUILayout.Width(140));
                    Btn("-", () => {
                        BodyState bs = GetState(si);
                        bs.Cutoff = Mathf.Clamp(bs.Cutoff - 0.05f, 0.01f, 0.99f);
                        ApplyAlphaToSection(si);
                    }, GUILayout.Width(40));
                    Btn("+", () => {
                        BodyState bs = GetState(si);
                        bs.Cutoff = Mathf.Clamp(bs.Cutoff + 0.05f, 0.01f, 0.99f);
                        ApplyAlphaToSection(si);
                    }, GUILayout.Width(40));
                    GUILayout.EndHorizontal();
                }
                else if (bst.AlphaMode == AlphaMode.Transparent)
                {
                    GUILayout.Label("Внимание: прозрачный режим может вызывать артефакты сортировки в игре.", wrapStyle);
                }
            }

            GUILayout.Space(4);
            Btn("Движение узлов >>", () => level = 3);
            GUILayout.BeginHorizontal();
            Btn("Сохранить", SaveConfig);
            Btn("Загрузить", LoadConfigAndApply);
            GUILayout.EndHorizontal();

            if (repFiles.Count > 0)
            {
                GUILayout.Label("Текстуры / перекраски:");
                foreach (string f in repFiles)
                {
                    string pf = f;
                    bool act = string.Equals(activeTexturePath, pf, StringComparison.OrdinalIgnoreCase);
                    Btn((act ? "* " : "") + Path.GetFileName(pf), () => SetActiveTexture(pf));
                }
            }
            GUILayout.Space(4);
            Btn("Вернуть оригинал", RevertAll);
        }

        private void DrawGroup(PartGroup g)
        {
            string key = g.JsonKey;
            GUILayout.Label(g.Label + "  [узлов: " + g.Nodes.Count + ": " + g.NodesText + "]", wrapStyle);
            GUILayout.BeginHorizontal();
            for (int a = 0; a < 3; a++)
            {
                int ax = a;
                GUILayout.Label(AxisNames[a] + " " + g.Offset[a].ToString("0.000", CultureInfo.InvariantCulture), GUILayout.Width(58));
                Btn("-", () => ChangeGroup(key, ax, -1), GUILayout.Width(22));
                Btn("+", () => ChangeGroup(key, ax, +1), GUILayout.Width(22));
            }
            Btn("0", () => ResetGroup(key), GUILayout.Width(22));
            GUILayout.EndHorizontal();
        }

        private void DrawLevel3()
        {
            GUILayout.Label("Движение узлов");
            StepSelector();
            foreach (VehicleSection s in sections)
            {
                GUILayout.Label("--- Секция " + s.Label + " ---", wrapStyle);
                if (s.Groups.Count == 0) GUILayout.Label("(узлов не найдено)");
                foreach (PartGroup g in s.Groups) DrawGroup(g);
            }
            if (bogieGroups.Count > 0)
            {
                GUILayout.Label("--- Тележки ---");
                foreach (PartGroup g in bogieGroups) DrawGroup(g);
            }
            GUILayout.Space(4);
            Btn("Сбросить узлы", ResetAllGroups);
            Btn("Дамп иерархии в лог", DumpHierarchy);
            Btn("Сохранить", SaveConfig);
            Btn("<< Назад", () => level = 2);
        }
    }
}