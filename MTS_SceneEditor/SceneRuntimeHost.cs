using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace MTS_SceneEditor
{
    public enum EntityKind
    {
        None,
        Ground,
        RoadPath,
        RoadSlab,
        WirePath,
        WireNode,
        WireSwitch,
        SceneObject,
        Stop,
        RouteWaypoint,
        Spawn,
        NativeObject,
        WirePole
    }

    public struct GameTextureInfo
    {
        public string key;
        public string label;
        public string category;
        public Texture2D texture;
    }

    public class NativeTemplateInfo
    {
        public string key;
        public string label;
        public string category;
        public string source = "_NSK 0.8";
        public bool isVegetation;
        public GameObject templateGo;
        public Vector3 size;
    }

    public class EditorEntityRef : MonoBehaviour
    {
        public EntityKind kind;
        public string ownerId;
        public int index = -1;
    }

    internal class SceneRuntimeHost
    {
        public const int HostSceneBuildIndex = 3; // _NSK 0.8 (8.3 MB, содержит все 44 префаба и 4 скайбокса)
        public const int OldCityBuildIndex = 2;     // _OldCity (28.5 MB, доп. здания/опоры/инфраструктура и основа для карты)
        private int _activeHostBuildIndex = HostSceneBuildIndex;
        private bool _hasOldCityNativeSpawn;
        private Vector3 _oldCityNativeSpawnPos;
        private float _oldCityNativeSpawnYaw;
        private float _oldCityNativeSpawnHeightOff = 0.78f;
        private Vector3 _oldCityNativeTrigPos;
        private Quaternion _oldCityNativeTrigRot = Quaternion.identity;
        private bool _hasOldCityNativeTrig;
        // Мировые позиции РОДНЫХ опор КС/трамвая _OldCity: рядом с ними свои столбы НЕ ставим,
        // а сторона («направление») линии определяется по их реальному положению.
        private readonly List<Vector3> _oldCityNativePoles = new List<Vector3>();
        // Диагностика конвертера КС (заполняется при пересборке, пишется в ks_diag.txt).
        private System.Text.StringBuilder _ksDiag = new System.Text.StringBuilder();
        // Пути родных объектов, скрытых редактором (чтобы Undo показывал только их, а не всё подряд).
        private readonly HashSet<string> _appliedHiddenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsInCustomScene { get; private set; }
        public bool IsBuilding { get; private set; }
        public bool IsEditMode { get; private set; }
        public bool IsOldCityLoaded { get; private set; }
        public bool IsHarvestingOldCity { get; private set; }
        public int OldCityModelsCount { get; private set; }
        public SceneData ActiveSceneData { get; private set; }
        public Camera EditorCamera { get; private set; }
        public GameObject PlayerTrollRoot { get; private set; }
        public Component PlayerTrollComp { get; private set; }
        public string LastStatus { get; private set; }

        public readonly List<string> AvailableModels = new List<string>();
        public readonly List<NativeTemplateInfo> AvailableNativeModels = new List<NativeTemplateInfo>();
        public readonly List<string> AvailableSkyboxes = new List<string> { "daytime", "SkyCloudy", "SkyHaloSky", "SkyMorning" };

        private readonly Dictionary<string, GameObject> _prefabs = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, NativeTemplateInfo> _nativeProps = new Dictionary<string, NativeTemplateInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Material> _skyboxes = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, GameObject> _liveEntityObjects = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, GameObject> _liveGizmoMarkers = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private GameObject _nativePropsContainer;
        private GameObject _spawnMarkerGo;
        private GameObject _spawnArrowGo;
        private Material _nativeWireMat;
        private Material _nativePoleMat;
        private AudioClip _nativeStrelkaClip;
        // Текстуры, найденные в загруженных материалах игры (газон, асфальт, плитка...).
        public readonly List<GameTextureInfo> AvailableGameTextures = new List<GameTextureInfo>();
        private readonly Dictionary<string, Texture2D> _gameTextures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        // Живые объекты авто-опор КС (ключ wireId|имя опоры) и их геометрия для редактора.
        private readonly Dictionary<string, GameObject> _livePoleObjects = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private readonly List<PoleInfo> _poleInfos = new List<PoleInfo>();
        private bool _harvestingAdditive;
        private int _lastTrollsSig = -1;

        private GameObject _customRoot;
        private GameObject _gizmosRoot;
        private GameObject _editorCamGo;
        private AudioListener _editorListener;
        private Transform _trollsTransform;
        private Transform _routesTransform;
        private Transform _customSpawnZone;
        private GameObject _inGameUiObj;
        private Component _switcherComp;
        private Component _spawnerRemoverComp;
        private readonly List<Component> _allSpawnerRemovers = new List<Component>();
        // Кнопки «Удалить» окна SpawnerRemover (PC + Mobile): после Destroy() троллейбуса штатный
        // RemoveTroll() ломается (SwitchBack/UpdateTrollsList спотыкаются о мёртвую ссылку), поэтому
        // onClick перепривязываем через UnityEvent (без ссылки на UnityEngine.UI.dll).
        private readonly List<Component> _spawnerRemoveButtons = new List<Component>();
        private Component _speedometersComp;
        private Component _pauseMenuComp;
        private Component _noCamFixerComp;
        private Component _dragHandlerComp;
        private Light _sunLight;
        private Shader _standardShader;

        private Mesh _boxMesh;
        private Mesh _rampMesh;
        private Mesh _cylinderMesh;
        private readonly List<Mesh> _runtimeMeshes = new List<Mesh>();
        private readonly List<Material> _runtimeMaterials = new List<Material>();
        private readonly List<Texture2D> _runtimeTextures = new List<Texture2D>();

        private MonoBehaviour _runner;
        private Action<string> _log;
        private SceneData _pendingLoad;
        private bool _startInEditMode;
        private bool _assetsCachedFromHost;
        // Принудительная полная перезагрузка хост-сцены (нужна «Пересобрать КС»: родные WireL/WireR
        // после первого входа уже неактивны, и на быстром входе конвертация не смогла бы их найти).
        private bool _forceHostReload;
        private string _selectedOwnerId = "";
        private EntityKind _selectedKind = EntityKind.None;
        private int _selectedIndex = -1;
        private string _swPickEntryKey = "";
        private string _swPickRightKey = "";
        private string _swPickLeftKey = "";

        public void SetSwitchPickHighlights(string entryKey, string rightKey, string leftKey)
        {
            _swPickEntryKey = entryKey ?? "";
            _swPickRightKey = rightKey ?? "";
            _swPickLeftKey = leftKey ?? "";
        }

        public SceneRuntimeHost(MonoBehaviour runner, Action<string> log)
        {
            _runner = runner;
            _log = log;
            _standardShader = Shader.Find("Standard");
            if (_standardShader == null) _standardShader = Shader.Find("Diffuse");
            _boxMesh = MeshPrimitives.BuildBoxMesh(1f, 1f, 1f);
            _rampMesh = MeshPrimitives.BuildRampMesh();
            _cylinderMesh = MeshPrimitives.BuildCylinderMesh(14);
        }

        public void SetSelection(EntityKind kind, string ownerId, int index)
        {
            _selectedKind = kind;
            _selectedOwnerId = ownerId ?? "";
            _selectedIndex = index;
            if (IsInCustomScene && IsEditMode) RebuildGizmos();
        }

        public void Dispose()
        {
            CleanupRuntimeResources();
            CleanupNativeTemplates();
            if (_boxMesh != null) UObject.Destroy(_boxMesh);
            if (_rampMesh != null) UObject.Destroy(_rampMesh);
            if (_cylinderMesh != null) UObject.Destroy(_cylinderMesh);
        }

        public void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (_harvestingAdditive || mode == LoadSceneMode.Additive) return;

            if (_pendingLoad != null && scene.buildIndex == _activeHostBuildIndex)
            {
                SceneData target = _pendingLoad;
                bool startEdit = _startInEditMode;
                _pendingLoad = null;
                _runner.StartCoroutine(BuildHostRoutine(target, startEdit, true));
            }
            else if (scene.buildIndex != _activeHostBuildIndex)
            {
                IsInCustomScene = false;
                IsEditMode = false;
                // Сохраняем _nativePropsContainer (DontDestroyOnLoad), чтобы модели из _NSK 0.8 и _OldCity не терялись!
                _assetsCachedFromHost = false;
                _liveEntityObjects.Clear();
                _liveGizmoMarkers.Clear();
                _customRoot = null;
                _gizmosRoot = null;
                _editorCamGo = null;
                EditorCamera = null;
                _customSpawnZone = null;
                _inGameUiObj = null;
                _dragHandlerComp = null;
                _lastTrollsSig = -1;
                PlayerTrollRoot = null;
                PlayerTrollComp = null;
            }
        }

        public void EnterScene(SceneData scene, bool editMode)
        {
            if (scene == null) return;
            scene.EnsureLists();
            _startInEditMode = editMode;
            LastStatus = "Загрузка сцены: " + scene.name + "...";

            int desiredBuildIdx = (scene.baseMap == "_OldCity") ? OldCityBuildIndex : HostSceneBuildIndex;
            _activeHostBuildIndex = desiredBuildIdx;

            if (!_forceHostReload && IsInCustomScene && SceneManager.GetActiveScene().buildIndex == desiredBuildIdx && _trollsTransform != null)
            {
                _runner.StartCoroutine(BuildHostRoutine(scene, editMode, false));
                return;
            }

            _forceHostReload = false;
            _pendingLoad = scene;
            _assetsCachedFromHost = false;
            SceneManager.LoadScene(desiredBuildIdx, LoadSceneMode.Single);
        }

        public void ResetAndReimportOldCityWires()
        {
            if (ActiveSceneData == null || ActiveSceneData.baseMap != "_OldCity") return;
            if (!IsBuilding && IsInCustomScene)
            {
                try { _log("[OldCity] Источник проводов перед пересборкой:\r\n" + DumpOldCityWireSource()); } catch { }
            }
            ActiveSceneData.wirePaths.Clear();
            ActiveSceneData.wireSwitches.Clear();
            ActiveSceneData.ground.enabled = false;
            ActiveSceneData.spawn.position = new Vec3(0f, 0f, 0f);
            // Полная перезагрузка _OldCity: родные WireL/WireR снова станут активными,
            // и ReplaceOldCityCatenary ЗАНОВО снимет с них чистые линии (на быстром входе
            // в ту же сцену они уже неактивны и конвертация не нашла бы провода).
            _assetsCachedFromHost = false;
            _forceHostReload = true;
            SceneStorage.Save(ActiveSceneData);
            EnterScene(ActiveSceneData, IsEditMode);
        }

        public bool RestoreNativeOldCitySpawn()
        {
            if (ActiveSceneData == null || ActiveSceneData.baseMap != "_OldCity" || !_hasOldCityNativeSpawn) return false;
            ActiveSceneData.spawn.position = Vec3.FromUnity(_oldCityNativeSpawnPos);
            ActiveSceneData.spawn.yawDeg = _oldCityNativeSpawnYaw;
            ActiveSceneData.spawn.spawnHeightOffset = _oldCityNativeSpawnHeightOff;
            SceneStorage.Save(ActiveSceneData);
            UpdateSpawnZoneAndTrigger(ActiveSceneData.spawn);
            RespawnTrolleybus(ActiveSceneData.spawn.trolleyModel, true);
            LastStatus = "Спавн возвращён к оригинальной точке _OldCity.";
            return true;
        }

        public void ReturnToMainMenu()
        {
            List<Component> simpleInputs = FindAllByTypeName("SimpleInput");
            for (int i = 0; i < simpleInputs.Count; i++)
            {
                if (simpleInputs[i] is Behaviour sib) sib.enabled = true;
            }
            _pendingLoad = null;
            IsInCustomScene = false;
            IsEditMode = false;
            Time.timeScale = 1f;
            SceneManager.LoadScene(1, LoadSceneMode.Single);
        }

        public void RebuildGeometryOnly(bool keepTrollPosition)
        {
            if (!IsInCustomScene || ActiveSceneData == null || IsBuilding) return;
            Vector3 savedPos = Vector3.zero;
            Quaternion savedRot = Quaternion.identity;
            if (keepTrollPosition && PlayerTrollRoot != null)
            {
                savedPos = PlayerTrollRoot.transform.position;
                savedRot = PlayerTrollRoot.transform.rotation;
            }

            CleanupRuntimeResources();
            BuildCustomWorld(ActiveSceneData);
            ApplyAtmosphere(ActiveSceneData.atmosphere);
            if (IsEditMode) RebuildGizmos();

            if (keepTrollPosition && PlayerTrollRoot != null)
            {
                PlayerTrollRoot.transform.position = savedPos;
                PlayerTrollRoot.transform.rotation = savedRot;
                ZeroRigidbodies(PlayerTrollRoot);
            }
            Physics.SyncTransforms();
        }

        public void ApplyAtmosphereOnly()
        {
            if (ActiveSceneData != null) ApplyAtmosphere(ActiveSceneData.atmosphere);
        }

        public void RefreshObjCaches()
        {
            ObjModelLoader.ClearCaches();
            if (IsInCustomScene && ActiveSceneData != null)
            {
                RebuildGeometryOnly(true);
            }
        }

        public bool TryGetGizmoSnapshot(EntityKind kind, string ownerId, int index, out GizmoSnapshot snap)
        {
            snap = default(GizmoSnapshot);
            if (ActiveSceneData == null || kind == EntityKind.None || kind == EntityKind.Ground) return false;

            if (kind == EntityKind.NativeObject)
            {
                Transform nt = _selectedNativeTransform != null
                    ? _selectedNativeTransform
                    : FindNativeByPath(ownerId);
                if (nt == null) return false;
                snap.position = nt.position;
                snap.eulerAngles = nt.eulerAngles;
                snap.scale = nt.localScale;
                snap.allowRotate = true;
                snap.allowScale = false;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.SceneObject)
            {
                SceneObjectData obj = ActiveSceneData.objects.Find(x => x.id == ownerId);
                if (obj == null) return false;
                snap.position = obj.position.ToUnity();
                snap.eulerAngles = obj.rotation.ToUnity();
                snap.scale = obj.scale.ToUnity();
                snap.allowRotate = true;
                snap.allowScale = true;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.RoadSlab)
            {
                RoadSlabData rs = ActiveSceneData.roadSlabs.Find(x => x.id == ownerId);
                if (rs == null) return false;
                snap.position = rs.position.ToUnity();
                snap.eulerAngles = rs.rotation.ToUnity();
                snap.scale = rs.scale.ToUnity();
                snap.allowRotate = true;
                snap.allowScale = true;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.Stop)
            {
                StopData st = ActiveSceneData.stops.Find(x => x.id == ownerId);
                if (st == null) return false;
                snap.position = st.position.ToUnity();
                snap.eulerAngles = new Vector3(0f, st.yawDeg, 0f);
                snap.scale = new Vector3(st.width, 1f, st.length);
                snap.allowRotate = true;
                snap.allowScale = true;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.WireSwitch)
            {
                WireSwitchData sw = ActiveSceneData.wireSwitches.Find(x => x.id == ownerId);
                if (sw == null) return false;
                snap.position = sw.position.ToUnity();
                snap.eulerAngles = new Vector3(0f, sw.yawDeg, 0f);
                snap.scale = sw.triggerSize.ToUnity();
                snap.allowRotate = true;
                snap.allowScale = true;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.WireNode)
            {
                WirePathData wp = ActiveSceneData.wirePaths.Find(x => x.id == ownerId);
                if (wp == null || index < 0 || index >= wp.nodes.Count) return false;
                snap.position = wp.nodes[index].ToUnity();
                snap.eulerAngles = Vector3.zero;
                snap.scale = Vector3.one;
                snap.allowRotate = false;
                snap.allowScale = false;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.RouteWaypoint)
            {
                RouteData rd = ActiveSceneData.routes.Find(x => x.id == ownerId);
                if (rd == null || index < 0 || index >= rd.points.Count) return false;
                snap.position = rd.points[index].ToUnity();
                snap.eulerAngles = Vector3.zero;
                snap.scale = Vector3.one;
                snap.allowRotate = false;
                snap.allowScale = false;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.Spawn)
            {
                snap.position = ActiveSceneData.spawn.position.ToUnity();
                snap.eulerAngles = new Vector3(0f, ActiveSceneData.spawn.yawDeg, 0f);
                snap.scale = Vector3.one;
                snap.allowRotate = true;
                snap.allowScale = false;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.WirePole)
            {
                PoleInfo pi = FindPoleInfo(ownerId);
                if (pi == null) return false;
                snap.position = pi.basePos;
                snap.eulerAngles = new Vector3(0f, pi.yawDeg, 0f);
                snap.scale = Vector3.one;
                snap.allowRotate = true;
                snap.allowScale = false;
                snap.allowAllAxis = true;
                return true;
            }
            if (kind == EntityKind.RoadPath)
            {
                RoadPathData rp = ActiveSceneData.roadPaths.Find(x => x.id == ownerId);
                if (rp == null || rp.points.Count == 0) return false;
                Vector3 c = Vector3.zero;
                for (int i = 0; i < rp.points.Count; i++) c += rp.points[i].ToUnity();
                c /= rp.points.Count;
                snap.position = c;
                snap.eulerAngles = Vector3.zero;
                snap.scale = Vector3.one;
                snap.allowRotate = false;
                snap.allowScale = false;
                snap.allowAllAxis = true;
                return true;
            }
            return false;
        }

        public void ApplyGizmoLive(EntityKind kind, string ownerId, int index, GizmoSnapshot snap, Vector3 roadStartCentroid, List<Vector3> roadStartPts)
        {
            if (kind == EntityKind.Spawn)
            {
                if (_spawnMarkerGo != null) _spawnMarkerGo.transform.position = snap.position + Vector3.up * 0.12f;
                if (_spawnArrowGo != null)
                {
                    Vector3 fwd = SceneMath.YawToForward(snap.eulerAngles.y);
                    _spawnArrowGo.transform.position = snap.position + fwd * 2.2f + Vector3.up * 0.25f;
                    _spawnArrowGo.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
                }
                if (ActiveSceneData != null)
                {
                    UpdateSpawnZoneAndTrigger(snap.position, snap.eulerAngles.y, ActiveSceneData.spawn.spawnHeightOffset);
                }
                return;
            }

            if (kind == EntityKind.WireNode)
            {
                GameObject marker;
                if (_liveGizmoMarkers.TryGetValue("wn:" + ownerId + ":" + index, out marker) && marker != null)
                {
                    marker.transform.position = snap.position;
                }
                return;
            }

            if (kind == EntityKind.RouteWaypoint)
            {
                GameObject marker;
                if (_liveGizmoMarkers.TryGetValue("wp:" + ownerId + ":" + index, out marker) && marker != null)
                {
                    marker.transform.position = snap.position + Vector3.up * 0.2f;
                }
                return;
            }

            if (kind == EntityKind.WirePole)
            {
                PoleInfo pi = FindPoleInfo(ownerId);
                GameObject pg;
                if (pi != null && _livePoleObjects.TryGetValue(ownerId, out pg) && pg != null)
                {
                    // При вращении гизмо опора «едет» по дуге вокруг точки КС, как и при коммите.
                    float deltaYaw = Mathf.DeltaAngle(pi.yawDeg, snap.eulerAngles.y);
                    Vector3 livePos = snap.position;
                    if (Mathf.Abs(deltaYaw) > 0.01f && Mathf.Abs(deltaYaw) < 179f)
                        livePos = SceneMath.OrbitY(snap.position, pi.anchor, deltaYaw);
                    pg.transform.position = livePos;
                    pg.transform.rotation = Quaternion.Euler(0f, snap.eulerAngles.y, 0f);
                }
                return;
            }

            if (kind == EntityKind.RoadPath)
            {
                GameObject roadGo;
                if (_liveEntityObjects.TryGetValue(EntityKey(kind, ownerId), out roadGo) && roadGo != null)
                {
                    roadGo.transform.position = snap.position - roadStartCentroid;
                }
                return;
            }

            if (kind == EntityKind.NativeObject)
            {
                Transform nt = _selectedNativeTransform != null
                    ? _selectedNativeTransform
                    : FindNativeByPath(ownerId);
                if (nt != null)
                {
                    nt.position = snap.position;
                    nt.eulerAngles = snap.eulerAngles;
                }
                return;
            }

            GameObject go;
            if (_liveEntityObjects.TryGetValue(EntityKey(kind, ownerId), out go) && go != null)
            {
                go.transform.position = snap.position;
                go.transform.eulerAngles = snap.eulerAngles;
                if (kind == EntityKind.SceneObject || kind == EntityKind.RoadSlab)
                {
                    go.transform.localScale = snap.scale;
                }
                // Нативные модели (SceneObjectData.kind == "native") — дёргаем также все дочерние
                // рендереры/коллайдеры, чтобы объект не «залипал» из-за запечённой статики/родителя.
                if (kind == EntityKind.SceneObject)
                {
                    RefreshNativeInstanceTransform(ownerId, go);
                }
            }

            if (kind == EntityKind.WireSwitch)
            {
                GameObject swm;
                if (_liveGizmoMarkers.TryGetValue("sw:" + ownerId, out swm) && swm != null)
                {
                    swm.transform.position = snap.position + Vector3.up * 0.6f;
                    swm.transform.rotation = Quaternion.Euler(0f, snap.eulerAngles.y, 0f);
                }
            }
        }

        public void CommitGizmoEnd(EntityKind kind, string ownerId, int index, GizmoSnapshot snap, Vector3 roadStartCentroid, List<Vector3> roadStartPts)
        {
            if (ActiveSceneData == null) return;
            bool needRebuild = false;

            if (kind == EntityKind.NativeObject)
            {
                Transform nt = _selectedNativeTransform != null
                    ? _selectedNativeTransform
                    : FindNativeByPath(ownerId);
                if (nt != null)
                {
                    nt.position = snap.position;
                    nt.eulerAngles = snap.eulerAngles;
                    ClearStaticRecursive(nt.gameObject);
                }
                Physics.SyncTransforms();
                return;
            }
            if (kind == EntityKind.SceneObject)
            {
                SceneObjectData obj = ActiveSceneData.objects.Find(x => x.id == ownerId);
                if (obj != null)
                {
                    obj.position = Vec3.FromUnity(snap.position);
                    obj.rotation = Vec3.FromUnity(snap.eulerAngles);
                    obj.scale = Vec3.FromUnity(snap.scale);
                    needRebuild = (obj.kind == "tree" || obj.kind == "pole" || obj.kind == "lightpost");
                    // Нативная модель: не пересобираем всю сцену (это моргание), а обновляем живой инстанс
                    if (obj.kind == "native")
                    {
                        GameObject liveGo;
                        if (_liveEntityObjects.TryGetValue(EntityKey(EntityKind.SceneObject, ownerId), out liveGo) && liveGo != null)
                        {
                            RefreshNativeInstanceTransform(ownerId, liveGo);
                        }
                    }
                }
            }
            else if (kind == EntityKind.RoadSlab)
            {
                RoadSlabData rs = ActiveSceneData.roadSlabs.Find(x => x.id == ownerId);
                if (rs != null)
                {
                    rs.position = Vec3.FromUnity(snap.position);
                    rs.rotation = Vec3.FromUnity(snap.eulerAngles);
                    rs.scale = Vec3.FromUnity(snap.scale);
                }
            }
            else if (kind == EntityKind.Stop)
            {
                StopData st = ActiveSceneData.stops.Find(x => x.id == ownerId);
                if (st != null)
                {
                    st.position = Vec3.FromUnity(snap.position);
                    st.yawDeg = snap.eulerAngles.y;
                    st.width = Mathf.Clamp(snap.scale.x, 1.8f, 10f);
                    st.length = Mathf.Clamp(snap.scale.z, 4f, 30f);
                    needRebuild = true;
                }
            }
            else if (kind == EntityKind.WireSwitch)
            {
                WireSwitchData sw = ActiveSceneData.wireSwitches.Find(x => x.id == ownerId);
                if (sw != null)
                {
                    sw.position = Vec3.FromUnity(snap.position);
                    sw.yawDeg = snap.eulerAngles.y;
                    sw.triggerSize = Vec3.FromUnity(snap.scale);
                    needRebuild = true;
                }
            }
            else if (kind == EntityKind.WirePole)
            {
                PoleInfo pi = FindPoleInfo(ownerId);
                if (pi != null)
                {
                    WirePoleData pd = EnsurePoleOverride(ownerId, pi);
                    if (pd != null)
                    {
                        float newYaw = Mathf.Repeat(snap.eulerAngles.y + 180f, 360f) - 180f;
                        // Позиция в сцене — «номинальная» (до поворота вокруг точки КС),
                        // поэтому снимаем текущий поворот обратным вращением.
                        Vector3 nominal = Mathf.Abs(pi.yawDeg) > 0.01f
                            ? SceneMath.OrbitY(snap.position, pi.anchor, -pi.yawDeg)
                            : snap.position;
                        pd.moved = true;
                        pd.position = Vec3.FromUnity(nominal);
                        pd.yawDeg = newYaw;
                        needRebuild = true;
                    }
                }
            }
            else if (kind == EntityKind.WireNode)
            {
                WirePathData wp = ActiveSceneData.wirePaths.Find(x => x.id == ownerId);
                if (wp != null && index >= 0 && index < wp.nodes.Count)
                {
                    wp.nodes[index] = Vec3.FromUnity(snap.position);
                    needRebuild = true;
                }
            }
            else if (kind == EntityKind.RouteWaypoint)
            {
                RouteData rd = ActiveSceneData.routes.Find(x => x.id == ownerId);
                if (rd != null && index >= 0 && index < rd.points.Count)
                {
                    rd.points[index] = Vec3.FromUnity(snap.position);
                    needRebuild = true;
                }
            }
            else if (kind == EntityKind.Spawn)
            {
                ActiveSceneData.spawn.position = Vec3.FromUnity(snap.position);
                ActiveSceneData.spawn.yawDeg = snap.eulerAngles.y;
                TeleportTrolleybusToSpawn();
                if (IsEditMode) RebuildGizmos();
            }
            else if (kind == EntityKind.RoadPath)
            {
                RoadPathData rp = ActiveSceneData.roadPaths.Find(x => x.id == ownerId);
                if (rp != null && roadStartPts != null && roadStartPts.Count == rp.points.Count)
                {
                    Vector3 delta = snap.position - roadStartCentroid;
                    for (int i = 0; i < rp.points.Count; i++)
                    {
                        rp.points[i] = Vec3.FromUnity(roadStartPts[i] + delta);
                    }
                    needRebuild = true;
                }
            }

            if (needRebuild) RebuildGeometryOnly(true);
            else Physics.SyncTransforms();
        }

        private static string EntityKey(EntityKind kind, string ownerId)
        {
            return ((int)kind) + ":" + (ownerId ?? "");
        }

        // Нативная модель, выбранная в инспекторе как NativeObject (клик по родному мешу сцены).
        private Transform _selectedNativeTransform;
        public void SetSelectedNativeTransform(Transform t)
        {
            _selectedNativeTransform = t;
        }

        // Синхронизирует живой инстанс нативной модели с SceneObjectData (позиция/поворот/масштаб)
        // и снимает запечённую статику, иначе Unity не пересчитывает трансформ/батчинг и модель «стоит».
        private void RefreshNativeInstanceTransform(string ownerId, GameObject liveGo)
        {
            if (liveGo == null || ActiveSceneData == null) return;
            SceneObjectData obj = ActiveSceneData.objects.Find(x => x.id == ownerId);
            if (obj == null) return;
            liveGo.transform.position = obj.position.ToUnity();
            liveGo.transform.eulerAngles = obj.rotation.ToUnity();
            liveGo.transform.localScale = obj.scale.ToUnity();
            ClearStaticRecursive(liveGo);
            Physics.SyncTransforms();
        }

        private static void ClearStaticRecursive(GameObject root)
        {
            if (root == null) return;
            Transform[] allT = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allT.Length; i++)
            {
                if (allT[i] != null) allT[i].gameObject.isStatic = false;
            }
        }

        public void SetEditMode(bool editMode)
        {
            if (!IsInCustomScene) return;
            IsEditMode = editMode;
            EnsureEditorCamera();

            Time.timeScale = 1f;
            if (_dragHandlerComp != null)
            {
                try { SetMemberValue(_dragHandlerComp, "isDragging", false); } catch { }
            }
            if (_pauseMenuComp != null)
            {
                try
                {
                    SetMemberValue(_pauseMenuComp, "GameIsPaused", false);
                    GameObject pauseUi = GetMemberValue<GameObject>(_pauseMenuComp, "pauseMenuUI");
                    if (pauseUi != null) pauseUi.SetActive(false);
                    if (_inGameUiObj == null) _inGameUiObj = GetMemberValue<GameObject>(_pauseMenuComp, "inGameUI");
                }
                catch { }
            }
            if (_inGameUiObj == null)
            {
                _inGameUiObj = GameObject.Find("Canvas/UI");
            }

            if (editMode)
            {
                if (_noCamFixerComp is Behaviour ncf) ncf.enabled = false;
                if (_switcherComp is Behaviour sw) sw.enabled = false;

                // Скрываем игровой HUD (Canvas/UI), чтобы кнопки игры не мешали редактированию и не ставили isDragging=true
                if (_inGameUiObj != null) _inGameUiObj.SetActive(false);

                // Полностью отключаем управление, ввод, физику и камеры у ВСЕХ троллейбусов под Game/Trolls
                SetAllVehiclesDriveEnabled(false);

                // Выключаем игровую FreeCamera
                GameObject freeCam = GameObject.Find("FreeCamera");
                if (freeCam != null) freeCam.SetActive(false);

                // Нацеливаем EditorCamera, если она ещё не инициализирована
                if (_editorCamGo != null && EditorCamera != null)
                {
                    if (_editorCamGo.transform.position.sqrMagnitude < 0.01f && ActiveSceneData != null)
                    {
                        Vector3 sp = ActiveSceneData.spawn.position.ToUnity();
                        Vector3 fwd = SceneMath.YawToForward(ActiveSceneData.spawn.yawDeg);
                        _editorCamGo.transform.position = sp - fwd * 14f + Vector3.up * 8.5f;
                        _editorCamGo.transform.LookAt(sp + Vector3.up * 2.5f);
                    }
                    EditorCamera.useOcclusionCulling = false;
                    EditorCamera.allowHDR = false;
                    EditorCamera.renderingPath = RenderingPath.Forward;
                    EditorCamera.enabled = true;
                    if (_editorListener != null) _editorListener.enabled = true;
                    _editorCamGo.tag = "MainCamera";
                }

                DisableOcclusionCullingAllCameras();
                RebuildGizmos();
                LastStatus = "Режим редактора (F11 — ехать, ПКМ+WASD — камера)";
                _log("[Mode] EDIT активен. Troll=" + (PlayerTrollRoot != null ? PlayerTrollRoot.name : "NULL"));
            }
            else
            {
                if (_gizmosRoot != null) { UObject.Destroy(_gizmosRoot); _gizmosRoot = null; }

                if (_editorCamGo != null)
                {
                    _editorCamGo.tag = "Untagged";
                    if (_editorListener != null) _editorListener.enabled = false;
                }
                if (EditorCamera != null) EditorCamera.enabled = false;

                // Возвращаем игровой HUD и EventSystem
                if (_inGameUiObj != null) _inGameUiObj.SetActive(true);
                Component es = FindFirstByTypeName("EventSystem");
                if (es is Behaviour esb) esb.enabled = true;

                // Возвращаем скрипты и физику у ВСЕХ троллейбусов под Game/Trolls
                SetAllVehiclesDriveEnabled(true);
                if (PlayerTrollRoot != null)
                {
                    SetRigidbodiesKinematic(PlayerTrollRoot, false);
                    ZeroRigidbodies(PlayerTrollRoot);
                }
                else
                {
                    _log("[Mode] ПРЕДУПРЕЖДЕНИЕ: PlayerTrollRoot == null при переходе в игру!");
                }

                if (_switcherComp is Behaviour sw) sw.enabled = true;
                SyncNativeManagersWithPlayerTroll();
                PatchSpawnerRemoveButtons();
                if (PlayerTrollRoot != null)
                {
                    EnablePrimaryTrollCamera(PlayerTrollRoot, PlayerTrollComp);
                }
                DisableOcclusionCullingAllCameras();

                if (_pauseMenuComp != null)
                {
                    try { InvokeMethod(_pauseMenuComp, "ReloadList"); } catch { }
                    try { InvokeMethod(_pauseMenuComp, "Resume"); } catch { }
                }
                Time.timeScale = 1f;
                if (_dragHandlerComp != null)
                {
                    try { SetMemberValue(_dragHandlerComp, "isDragging", false); } catch { }
                }

                if (_noCamFixerComp is Behaviour ncf) ncf.enabled = true;

                Physics.SyncTransforms();
                LastStatus = "Режим игры (управление троллейбусом активно)";
                _log("[Mode] PLAY активен. Troll=" + (PlayerTrollRoot != null ? PlayerTrollRoot.name : "NULL")
                    + ", inGameUI=" + (_inGameUiObj != null ? _inGameUiObj.activeSelf.ToString() : "NULL"));
            }
        }

        public void RespawnTrolleybus(string modelName, bool teleportToSpawn)
        {
            if (!IsInCustomScene || ActiveSceneData == null || _trollsTransform == null) return;

            if (!string.IsNullOrEmpty(modelName))
            {
                ActiveSceneData.spawn.trolleyModel = modelName;
            }

            if (PlayerTrollRoot != null)
            {
                PlayerTrollRoot.transform.SetParent(null, false);
                PlayerTrollRoot.SetActive(false);
                UObject.Destroy(PlayerTrollRoot);
                PlayerTrollRoot = null;
                PlayerTrollComp = null;
            }

            SpawnPlayerTrolleybus(ActiveSceneData.spawn);
            if (IsEditMode)
            {
                if (PlayerTrollRoot != null)
                {
                    SetRigidbodiesKinematic(PlayerTrollRoot, true);
                    DisableAllCamerasInside(PlayerTrollRoot);
                }
                if (PlayerTrollComp != null) SetMemberValue(PlayerTrollComp, "activeControl", false);
                if (EditorCamera != null) EditorCamera.enabled = true;
                if (_editorListener != null) _editorListener.enabled = true;
            }
            else if (teleportToSpawn && PlayerTrollRoot != null)
            {
                EnablePrimaryTrollCamera(PlayerTrollRoot, PlayerTrollComp);
            }
            SyncNativeManagersWithPlayerTroll();
            Physics.SyncTransforms();
            if (ActiveSceneData.spawn.autoConnectPoles && !IsEditMode)
            {
                _runner.StartCoroutine(ConnectPolesDelayed(0.35f));
            }
        }

        public void TeleportTrolleybusToSpawn()
        {
            if (ActiveSceneData != null)
            {
                UpdateSpawnZoneAndTrigger(ActiveSceneData.spawn);
            }
            if (PlayerTrollRoot == null || ActiveSceneData == null) return;
            PlaceTrollAtSpawn(PlayerTrollRoot, PlayerTrollComp, ActiveSceneData.spawn);
            Physics.SyncTransforms();
            if (ActiveSceneData.spawn.autoConnectPoles && !IsEditMode)
            {
                _runner.StartCoroutine(ConnectPolesDelayed(0.25f));
            }
            LastStatus = "Троллейбус возвращён на точку спавна";
        }

        public void SetPolesConnected(bool up)
        {
            if (PlayerTrollComp == null) return;
            Array shtangi = GetMemberValue<Array>(PlayerTrollComp, "shtangi");
            if (shtangi == null) return;

            for (int i = 0; i < shtangi.Length; i++)
            {
                object sh = shtangi.GetValue(i);
                if (sh == null) continue;
                InvokeMethod(sh, "Reset");
                if (up)
                {
                    SetMemberValue(sh, "canSearch", true);
                    SetMemberValue(sh, "_contact", true);
                    SetMemberValue(sh, "NoContactTimer", 0f);
                }
                else
                {
                    SetMemberValue(sh, "_contact", false);
                }
            }
            LastStatus = up ? "Штанги подняты (поиск WireL / WireR)" : "Штанги опущены";
        }

        public string GetPolesStatusText()
        {
            if (PlayerTrollComp == null) return "нет троллейбуса";
            Array shtangi = GetMemberValue<Array>(PlayerTrollComp, "shtangi");
            if (shtangi == null || shtangi.Length == 0) return "н/д";
            int conn = 0;
            for (int i = 0; i < shtangi.Length; i++)
            {
                object sh = shtangi.GetValue(i);
                if (sh != null && GetMemberValue<bool>(sh, "isConnected")) conn++;
            }
            return conn + "/" + shtangi.Length + " подкл.";
        }

        public bool CheckGroundUnderTroll(out float dist)
        {
            dist = -1f;
            if (PlayerTrollComp == null) return false;
            RaycastHit hit;
            if (Physics.Raycast(PlayerTrollComp.transform.position + Vector3.up * 0.5f, Vector3.down, out hit, 20f))
            {
                dist = hit.distance - 0.5f;
                return true;
            }
            return false;
        }

        private IEnumerator BuildHostRoutine(SceneData scene, bool startInEdit, bool freshHostLoad)
        {
            IsBuilding = true;
            ActiveSceneData = scene;
            Time.timeScale = 1f;

            // Ждём 1 кадр после LoadScene, чтобы Awake/Start нативных менеджеров завершились
            yield return null;
            if (freshHostLoad) yield return null;

            try
            {
                bool isOldCityBase = (scene.baseMap == "_OldCity");
                if (isOldCityBase)
                {
                    // На карте Старого города родная земля/дороги — плоскую землю всегда держим выключенной!
                    scene.ground.enabled = false;
                    // Родной трамвай _OldCity в кастомной карте не нужен — прячем его всегда.
                    HideNativeOldCityTram();
                }
                // Восстанавливаем скрытые игроком родные объекты (скрытие сохраняется в scene.json).
                ApplyHiddenNativeObjects();
                if (!_assetsCachedFromHost)
                {
                    // Быстрый вход в УЖЕ загруженную сцену (например, «↻ Пересобрать КС»): старую
                    // геометрию редактора сначала сносим, иначе новая КС ляжет поверх старой!
                    if (_customRoot != null) CleanupRuntimeResources();
                    CacheNativeAssetsAndRefs();
                    if (isOldCityBase)
                    {
                        // В режиме Старого города сохраняем весь город, родной спавн и заменяем только КС на нашу!
                        CaptureOldCityNativeSpawn(scene);
                        ReplaceOldCityCatenary(scene);
                    }
                    else
                    {
                        StripNativeCity();
                    }
                    _assetsCachedFromHost = true;
                }
                else
                {
                    CleanupRuntimeResources();
                }

                BuildCustomWorld(scene);
                ApplyAtmosphere(scene.atmosphere);
                Physics.SyncTransforms();

                EnsureEditorCamera();
                Vector3 sp = scene.spawn.position.ToUnity();
                Vector3 fwd = SceneMath.YawToForward(scene.spawn.yawDeg);
                _editorCamGo.transform.position = sp - fwd * 14f + Vector3.up * 8.5f;
                _editorCamGo.transform.LookAt(sp + Vector3.up * 2.5f);

                // ВАЖНО: выставляем IsInCustomScene ДО RespawnTrolleybus, иначе он выйдет по guard-проверке!
                IsInCustomScene = true;
                UpdateSpawnZoneAndTrigger(scene.spawn);
                if (isOldCityBase && _hasOldCityNativeSpawn && PlayerTrollRoot == null)
                {
                    // Если в _OldCity уже стоит родной троллейбус — оставляем его ровно в игровой точке/повороте!
                    Type trollType = FindTypeByName("Trolleybus");
                    Component[] existingT = (trollType != null && _trollsTransform != null)
                        ? _trollsTransform.GetComponentsInChildren(trollType, true)
                        : null;
                    // Берём только ВИДИМЫЙ родной троллейбус: если игрок скрыл ТС инструментом выбора,
                    // оно не должно становиться «невидимым» транспортом игрока.
                    if (existingT != null && existingT.Length > 0 && existingT[0] != null
                        && existingT[0].gameObject.activeInHierarchy)
                    {
                        PlayerTrollComp = existingT[0];
                        PlayerTrollRoot = FindVehicleRootUnderTrolls(existingT[0].transform);
                        _log("[OldCity] Сохранён родной спавн ТС: " + (PlayerTrollRoot != null ? PlayerTrollRoot.name : "?"));
                    }
                    else if (_prefabs.Count > 0)
                    {
                        RespawnTrolleybus(scene.spawn.trolleyModel, true);
                    }
                }
                else if (!isOldCityBase || _prefabs.Count > 0)
                {
                    RespawnTrolleybus(scene.spawn.trolleyModel, true);
                }
                else
                {
                    RepairTrollsAndSwitcher(false);
                }
            }
            catch (Exception ex)
            {
                LastStatus = "Ошибка сборки сцены: " + ex.Message;
                _log("ОШИБКА BuildHostRoutine: " + ex);
            }

            // Даём 1 кадр на окончательное удаление старых объектов _NSK 0.8
            yield return null;

            try
            {
                SyncNativeManagersWithPlayerTroll();
                if (_pauseMenuComp != null)
                {
                    try { InvokeMethod(_pauseMenuComp, "ReloadList"); } catch { }
                }
                ApplyAtmosphere(scene.atmosphere);
                SetEditMode(startInEdit);
            }
            catch (Exception ex)
            {
                LastStatus = "Ошибка активации режима: " + ex.Message;
                _log("ОШИБКА SetEditMode в BuildHostRoutine: " + ex);
            }

            if (!startInEdit && scene.spawn.autoConnectPoles)
            {
                yield return new WaitForSeconds(0.35f);
                try { SetPolesConnected(true); }
                catch (Exception ex) { _log("ОШИБКА SetPolesConnected: " + ex.Message); }
            }

            IsBuilding = false;
            LastStatus = "Сцена '" + scene.name + "' загружена. ТС: "
                + (PlayerTrollRoot != null ? PlayerTrollRoot.name : "ОШИБКА")
                + " | Префабов: " + AvailableModels.Count;
            _log(LastStatus);
        }

        private void CacheNativeAssetsAndRefs()
        {
            _prefabs.Clear();
            AvailableModels.Clear();
            _skyboxes.Clear();

            // 1. ВСЕ SpawnerRemover (в _NSK 0.8 их ДВА: PC и Mobile!) -> префабы троллейбусов
            _allSpawnerRemovers.Clear();
            List<Component> allSpawners = FindAllByTypeName("SpawnerRemover");
            for (int s = 0; s < allSpawners.Count; s++) _allSpawnerRemovers.Add(allSpawners[s]);
            _spawnerRemoverComp = _allSpawnerRemovers.Count > 0 ? _allSpawnerRemovers[0] : null;
            if (_spawnerRemoverComp != null)
            {
                IList list = GetMemberValue<IList>(_spawnerRemoverComp, "trolleybusProperties");
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        object item = list[i];
                        if (item == null) continue;
                        string tName = GetMemberValue<string>(item, "trollName");
                        GameObject prefab = GetMemberValue<GameObject>(item, "trollPrefab");
                        if (prefab == null) continue;
                        string key = string.IsNullOrEmpty(tName) ? prefab.name : tName;
                        if (!_prefabs.ContainsKey(key))
                        {
                            _prefabs[key] = prefab;
                            AvailableModels.Add(key);
                        }
                        if (!_prefabs.ContainsKey(prefab.name))
                        {
                            _prefabs[prefab.name] = prefab;
                        }
                    }
                }
            }
            AvailableModels.Sort(StringComparer.OrdinalIgnoreCase);

            // 2. SeasonSwitcher -> скайбоксы
            Component season = FindFirstByTypeName("SeasonSwitcher");
            if (season != null)
            {
                Material[] skies = GetMemberValue<Material[]>(season, "skyboxes");
                if (skies != null)
                {
                    for (int i = 0; i < skies.Length; i++)
                    {
                        if (skies[i] == null) continue;
                        string sn = skies[i].name;
                        if (!_skyboxes.ContainsKey(sn)) _skyboxes[sn] = skies[i];
                    }
                    if (_skyboxes.Count > 0)
                    {
                        AvailableSkyboxes.Clear();
                        foreach (var kv in _skyboxes) AvailableSkyboxes.Add(kv.Key);
                    }
                }
                if (season is Behaviour sb) sb.enabled = false;
            }

            // 3. Текущий скайбокс на всякий случай
            if (RenderSettings.skybox != null && !_skyboxes.ContainsKey(RenderSettings.skybox.name))
            {
                _skyboxes[RenderSettings.skybox.name] = RenderSettings.skybox;
            }

            // 4. Материал проводов, материал столбов и звук стрелки
            GameObject mapWire = GameObject.Find("Game/Map/L");
            if (mapWire != null && mapWire.transform.childCount > 0)
            {
                MeshRenderer mr = mapWire.transform.GetChild(0).GetComponent<MeshRenderer>();
                if (mr != null && mr.sharedMaterial != null) _nativeWireMat = mr.sharedMaterial;
            }
            GameObject stolbiRoot = GameObject.Find("Game/_nsk08/Stolbi");
            if (stolbiRoot == null) stolbiRoot = GameObject.Find("Game/Stolbi");
            if (stolbiRoot != null && stolbiRoot.transform.childCount > 0)
            {
                MeshRenderer smr = stolbiRoot.transform.GetChild(0).GetComponent<MeshRenderer>();
                if (smr != null && smr.sharedMaterial != null) _nativePoleMat = smr.sharedMaterial;
            }
            GameObject strelkiRoot = GameObject.Find("Game/Strelki");
            if (strelkiRoot != null && strelkiRoot.transform.childCount > 0)
            {
                for (int i = 0; i < strelkiRoot.transform.childCount; i++)
                {
                    Component st = GetComponentByTypeName(strelkiRoot.transform.GetChild(i).gameObject, "Strelka");
                    if (st != null)
                    {
                        AudioClip clip = GetMemberValue<AudioClip>(st, "clip");
                        if (clip != null) { _nativeStrelkaClip = clip; break; }
                    }
                }
            }

            // 5. Основные менеджеры
            GameObject gameGo = GameObject.Find("Game");
            if (gameGo != null)
            {
                _trollsTransform = gameGo.transform.Find("Trolls");
                _routesTransform = gameGo.transform.Find("Routes");
                if (_routesTransform == null)
                {
                    var rGo = new GameObject("Routes");
                    rGo.transform.SetParent(gameGo.transform, false);
                    _routesTransform = rGo.transform;
                }
            }

            _switcherComp = FindFirstByTypeName("Switcher");
            _speedometersComp = FindFirstByTypeName("InMapSpeedometers");
            _pauseMenuComp = FindFirstByTypeName("PauseMenu");
            _noCamFixerComp = FindFirstByTypeName("NoCamFixer");
            _dragHandlerComp = FindFirstByTypeName("DragHandler");
            if (_pauseMenuComp != null)
            {
                try { _inGameUiObj = GetMemberValue<GameObject>(_pauseMenuComp, "inGameUI"); } catch { }
            }
            if (_inGameUiObj == null) _inGameUiObj = GameObject.Find("Canvas/UI");

            PatchSpawnerRemoveButtons();
            _log("[Host] Refs: spawner=" + (_spawnerRemoverComp != null)
                + ", switcher=" + (_switcherComp != null)
                + ", pause=" + (_pauseMenuComp != null)
                + ", inGameUI=" + (_inGameUiObj != null)
                + ", drag=" + (_dragHandlerComp != null)
                + ", prefabs=" + AvailableModels.Count);

            // 6. Directional Light
            Light[] lights = UObject.FindObjectsOfType<Light>();
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i].type == LightType.Directional) { _sunLight = lights[i]; break; }
            }
            if (_sunLight == null)
            {
                var lGo = new GameObject("Custom_SunLight");
                _sunLight = lGo.AddComponent<Light>();
                _sunLight.type = LightType.Directional;
            }

            // 7. Шаблоны нативных 3D-объектов из самой игры (_NSK 0.8) до удаления города
            CacheNativePropTemplates();
        }

        private void CleanupNativeTemplates()
        {
            if (_nativePropsContainer != null)
            {
                UObject.Destroy(_nativePropsContainer);
                _nativePropsContainer = null;
            }
            _nativeProps.Clear();
            AvailableNativeModels.Clear();
        }

        private void CacheNativePropTemplates()
        {
            if (_nativePropsContainer == null)
            {
                _nativePropsContainer = new GameObject("MTS_SceneEditor_NativeTemplates");
                _nativePropsContainer.SetActive(false);
                UObject.DontDestroyOnLoad(_nativePropsContainer);
            }

            // Прямые здания и сооружения под Game/_nsk08
            GameObject nsk = GameObject.Find("Game/_nsk08");
            if (nsk != null)
            {
                var skipTop = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Ground", "Fon", "L", "R", "Roads", "bardur" };
                for (int i = 0; i < nsk.transform.childCount; i++)
                {
                    Transform ch = nsk.transform.GetChild(i);
                    if (skipTop.Contains(ch.name)) continue;

                    MeshFilter directMf = ch.GetComponent<MeshFilter>();
                    MeshRenderer directMr = ch.GetComponent<MeshRenderer>();
                    if (directMf != null && directMr != null && directMf.sharedMesh != null)
                    {
                        RegisterNativeTemplate(ch.gameObject, ch.name, "Здания", false, "_NSK 0.8");
                        continue;
                    }

                    // Группы однотипных зданий/опор (5et, 14et, seldom, Stolbi) — берём уникальные по числу вершин
                    var seenVerts = new HashSet<int>();
                    int taken = 0;
                    for (int k = 0; k < ch.childCount && taken < 4; k++)
                    {
                        Transform sub = ch.GetChild(k);
                        MeshFilter mf = sub.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;
                        int vc = mf.sharedMesh.vertexCount;
                        if (vc <= 0) continue;
                        // Пропускаем статически склеенные меши на ~64к вершин, если есть чистый вариант
                        if (vc > 30000 && taken > 0) continue;
                        if (!seenVerts.Add(vc)) continue;

                        string cat = ch.name.Equals("Stolbi", StringComparison.OrdinalIgnoreCase) ? "Инфраструктура" : "Здания";
                        RegisterNativeTemplate(sub.gameObject, sub.name, cat, false, "_NSK 0.8");
                        taken++;
                    }
                }
            }

            // Остановка из Game/Stops: аккуратно ищем самый чистый НЕ-склеенный (не Combined Mesh) bus_stop
            GameObject stopsRoot = GameObject.Find("Game/Stops");
            if (stopsRoot != null)
            {
                var stopCands = new List<GameObject>();
                var stopScores = new List<int>();
                var stopMeshNames = new List<string>();
                for (int i = 0; i < stopsRoot.transform.childCount; i++)
                {
                    Transform stNode = stopsRoot.transform.GetChild(i);
                    Transform bs = stNode.Find("bus_stop");
                    if (bs == null)
                    {
                        for (int c = 0; c < stNode.childCount; c++)
                        {
                            Transform ch = stNode.GetChild(c);
                            string cl = ch.name.ToLowerInvariant();
                            if (cl.Contains("marker") || cl.Contains("passenger")) continue;
                            if (cl.Contains("bus_stop") || cl.Contains("ostanov") || cl.Contains("pavilion") || cl.Contains("stop"))
                            {
                                bs = ch;
                                break;
                            }
                        }
                    }
                    if (bs == null) continue;
                    MeshFilter mf = bs.GetComponent<MeshFilter>();
                    MeshRenderer mr = bs.GetComponent<MeshRenderer>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    int vc = mf.sharedMesh.vertexCount;
                    string mn = mf.sharedMesh.name ?? "";
                    bool isCombined = mn.IndexOf("Combined", StringComparison.OrdinalIgnoreCase) >= 0 || vc > 30000;
                    Vector3 sz = mr != null ? mr.bounds.size : Vector3.zero;
                    float maxDim = Mathf.Max(sz.x, Mathf.Max(sz.y, sz.z));
                    _log(string.Format("[Stops] {0}/{1}: verts={2}, mesh='{3}', combined={4}, size=({5:0.0},{6:0.0},{7:0.0})",
                        stNode.name, bs.name, vc, mn, isCombined, sz.x, sz.y, sz.z));
                    if (vc < 12) continue;
                    if (maxDim > 30f && isCombined) continue;
                    int score = vc + (isCombined ? 100000 : 0) + (maxDim > 20f ? 25000 : 0);
                    stopCands.Add(bs.gameObject);
                    stopScores.Add(score);
                    stopMeshNames.Add(mn);
                }

                // Сортируем от самого чистого к самому тяжёлому и регистрируем лучший (+ альтернативу, если меш другой)
                int registeredStops = 0;
                var usedStopVerts = new HashSet<int>();
                while (stopCands.Count > 0 && registeredStops < 2)
                {
                    int bestIdx = 0;
                    for (int k = 1; k < stopScores.Count; k++)
                    {
                        if (stopScores[k] < stopScores[bestIdx]) bestIdx = k;
                    }
                    GameObject cand = stopCands[bestIdx];
                    stopCands.RemoveAt(bestIdx);
                    stopScores.RemoveAt(bestIdx);
                    stopMeshNames.RemoveAt(bestIdx);

                    MeshFilter cmf = cand.GetComponent<MeshFilter>();
                    int cv = (cmf != null && cmf.sharedMesh != null) ? cmf.sharedMesh.vertexCount : 0;
                    if (!usedStopVerts.Add(cv)) continue;

                    string key = registeredStops == 0 ? "bus_stop" : ("bus_stop_" + (registeredStops + 1));
                    RegisterNativeTemplate(cand, key, "Инфраструктура", false, "_NSK 0.8");
                    if (_nativeProps.ContainsKey(key)) registeredStops++;
                }

                // Резервный вариант: если отдельного bus_stop нет, пробуем сам stop (i) без Passengers и marker
                if (!_nativeProps.ContainsKey("bus_stop"))
                {
                    for (int i = 0; i < stopsRoot.transform.childCount; i++)
                    {
                        Transform stNode = stopsRoot.transform.GetChild(i);
                        MeshFilter mf = stNode.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;
                        int vc = mf.sharedMesh.vertexCount;
                        string mn = mf.sharedMesh.name ?? "";
                        if (vc < 12 || vc > 25000 || mn.IndexOf("Combined", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        RegisterNativeTemplate(stNode.gameObject, "bus_stop", "Инфраструктура", false, "_NSK 0.8");
                        if (_nativeProps.ContainsKey("bus_stop")) break;
                    }
                }
            }

            // Деревья / ёлки / тополя из Game/Vegetation
            GameObject vegRoot = GameObject.Find("Game/Vegetation");
            if (vegRoot != null)
            {
                HarvestCleanestChild(vegRoot.transform.Find("Trees"), "derevo", "Растительность", true, "_NSK 0.8");
                HarvestCleanestChild(vegRoot.transform.Find("Elki"), "elka", "Растительность", true, "_NSK 0.8");
                HarvestCleanestChild(vegRoot.transform.Find("Topol"), "topol", "Растительность", true, "_NSK 0.8");
            }

            // Светофор из Game/TrafficLights: берём ВЕСЬ узел (стойка stolb + консоль + корпус + все секции
            // svetofor1/svetofor2), а не один самый «лёгкий» дочерний меш — иначе на карте оставались
            // только чёрные коробки без столба и кронштейна.
            GameObject tlRoot = GameObject.Find("Game/TrafficLights");
            if (tlRoot != null && tlRoot.transform.childCount > 0)
            {
                Transform grp = tlRoot.transform.GetChild(0);
                GameObject bestTl = null;
                int bestVerts = -1;
                bool bestNamed = false;
                for (int i = 0; i < grp.childCount; i++)
                {
                    Transform cand = grp.GetChild(i);
                    int sumV = CountMeshVerts(cand.gameObject);
                    bool named = cand.name.ToLowerInvariant() == "svetofor" && !cand.name.EndsWith("1") && !cand.name.EndsWith("2");
                    // Предпочитаем узел с именем "svetofor" (полная сборка), иначе — самый «тяжёлый» меш.
                    if (sumV > 0 && (named && !bestNamed || (named == bestNamed && sumV > bestVerts)))
                    {
                        bestVerts = sumV;
                        bestNamed = named;
                        bestTl = cand.gameObject;
                    }
                }
                if (bestTl != null) RegisterNativeTemplate(bestTl, "svetofor", "Инфраструктура", false, "_NSK 0.8");
            }

            SortNativeModels();
            CollectGameTextures();
            _log("Сохранено игровых 3D-шаблонов из _NSK 0.8: " + AvailableNativeModels.Count);
        }

        // Собираем текстуры из уже загруженных материалов игры: их можно ставить на землю,
        // дороги и плиты вместо процедурных (пункт «текстуры как в игре»).
        private void CollectGameTextures()
        {
            AvailableGameTextures.Clear();
            _gameTextures.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Texture2D[] found;
            try { found = Resources.FindObjectsOfTypeAll<Texture2D>(); }
            catch { found = new Texture2D[0]; }
            for (int i = 0; i < found.Length; i++)
            {
                Texture2D t = found[i];
                if (t == null) continue;
                if (t.width < 64 || t.height < 64) continue;
                string nm = t.name ?? "";
                if (string.IsNullOrEmpty(nm)) continue;
                string low = nm.ToLowerInvariant();
                if (low.Contains("sky") || low.Contains("cubemap") || low.Contains("normalmap")) continue;
                if (low.Contains("font") || low.Contains("ui_") || low.Contains("sprite")) continue;
                if (!seen.Add(low)) continue;
                string key = "game:" + nm;
                _gameTextures[key] = t;
                AvailableGameTextures.Add(new GameTextureInfo
                {
                    key = key,
                    label = nm,
                    category = ClassifyTextureCategory(low),
                    texture = t
                });
            }
            // Материалы родных дорог/земли/опор: даже если имя текстуры «мусорное», она точно подходит.
            TryAddMaterialTexture(GameObject.Find("Game/Map/Roads/road001"));
            TryAddMaterialTexture(GameObject.Find("Game/Map/Roads/road002"));
            TryAddMaterialTexture(GameObject.Find("Game/Map/Ground"));
            TryAddMaterialTexture(GameObject.Find("Game/Map/Stolbi"));
            TryAddMaterialTexture(GameObject.Find("Game/Map/seldom"));
            AvailableGameTextures.Sort((a, b) =>
            {
                int c = string.Compare(a.category, b.category, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                return string.Compare(a.label, b.label, StringComparison.OrdinalIgnoreCase);
            });
            _log("Найдено текстур игры: " + AvailableGameTextures.Count);
        }

        private void TryAddMaterialTexture(GameObject go)
        {
            if (go == null) return;
            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr == null || mr.sharedMaterial == null) return;
            Texture tex = mr.sharedMaterial.mainTexture;
            if (tex == null) return;
            string nm = tex.name ?? "";
            if (string.IsNullOrEmpty(nm)) return;
            string key = "game:" + nm;
            if (_gameTextures.ContainsKey(key)) return;
            Texture2D t2 = tex as Texture2D;
            if (t2 == null) return;
            _gameTextures[key] = t2;
            AvailableGameTextures.Add(new GameTextureInfo
            {
                key = key,
                label = nm,
                category = "Дороги и земля (игра)",
                texture = t2
            });
        }

        private static string ClassifyTextureCategory(string low)
        {
            if (low.Contains("asfalt") || low.Contains("asphalt") || low.Contains("road") || low.Contains("dorog")
                || low.Contains("shosse") || low.Contains("highway") || low.Contains("roadside"))
                return "Асфальт / дорога";
            if (low.Contains("grass") || low.Contains("trava") || low.Contains("gazon") || low.Contains("lawn")
                || low.Contains("ground") || low.Contains("zeml") || low.Contains("land"))
                return "Трава / земля";
            if (low.Contains("concrete") || low.Contains("beton") || low.Contains("trot") || low.Contains("pavement")
                || low.Contains("plit") || low.Contains("tile") || low.Contains("bordu") || low.Contains("curb"))
                return "Плитка / бетон";
            if (low.Contains("gravel") || low.Contains("graviy") || low.Contains("pesok") || low.Contains("sand"))
                return "Гравий / песок";
            return "Прочие текстуры";
        }

        // Текстура из игры по ключу (game:Имя). null — не найдена.
        public Texture2D FindGameTexture(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            Texture2D t;
            if (_gameTextures.TryGetValue(key, out t) && t != null) return t;
            return null;
        }

        public void StartHarvestOldCity()
        {
            if (IsHarvestingOldCity || IsOldCityLoaded || IsBuilding) return;
            _runner.StartCoroutine(HarvestOldCityRoutine());
        }

        private IEnumerator HarvestOldCityRoutine()
        {
            IsHarvestingOldCity = true;
            _harvestingAdditive = true;
            LastStatus = "Загрузка моделей из _OldCity...";
            _log("[OldCity] Аддитивная загрузка сцены buildIndex=" + OldCityBuildIndex);

            if (_nativePropsContainer == null)
            {
                _nativePropsContainer = new GameObject("MTS_SceneEditor_NativeTemplates");
                _nativePropsContainer.SetActive(false);
                UObject.DontDestroyOnLoad(_nativePropsContainer);
            }

            AsyncOperation loadOp = null;
            try
            {
                loadOp = SceneManager.LoadSceneAsync(OldCityBuildIndex, LoadSceneMode.Additive);
            }
            catch (Exception ex)
            {
                _log("[OldCity] Ошибка LoadSceneAsync: " + ex.Message);
                LastStatus = "Ошибка загрузки _OldCity: " + ex.Message;
                _harvestingAdditive = false;
                IsHarvestingOldCity = false;
                yield break;
            }

            if (loadOp == null)
            {
                LastStatus = "Сцена _OldCity (index 2) не найдена.";
                _harvestingAdditive = false;
                IsHarvestingOldCity = false;
                yield break;
            }

            while (!loadOp.isDone) yield return null;

            int added = 0;
            Scene oldScene = SceneManager.GetSceneByBuildIndex(OldCityBuildIndex);
            try
            {
                if (oldScene.IsValid() && oldScene.isLoaded)
                {
                    GameObject[] roots = oldScene.GetRootGameObjects();
                    // Сразу гасим все камеры, свет, канвасы, звуки и скрипты _OldCity!
                    for (int r = 0; r < roots.Length; r++)
                    {
                        DisableAdditiveRootSideEffects(roots[r]);
                    }

                    var skipRoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "Canvas", "EventSystem", "GameManager", "FreeCamera", "Directional Light", "Sun", "AudioManager"
                    };
                    var skipSub = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "Trolls", "Routes", "L", "R", "Map", "Ground", "Terrain", "Roads", "Road", "Fon", "Sky", "Skybox",
                        "bardur", "Strelki", "Markers", "Waypoints", "Borders", "Border", "Col", "Colliders", "Triggers"
                    };
                    var seenSig = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int maxTake = 120;

                    for (int r = 0; r < roots.Length && added < maxTake; r++)
                    {
                        GameObject root = roots[r];
                        if (root == null || skipRoot.Contains(root.name)) continue;

                        added += HarvestOldCityNode(root.transform, skipSub, seenSig, maxTake - added);
                    }
                }
            }
            catch (Exception ex)
            {
                _log("[OldCity] Ошибка сбора моделей: " + ex);
            }

            // Выгружаем _OldCity (ссылки на sharedMesh/sharedMaterial остаются живы внутри DontDestroyOnLoad!)
            AsyncOperation unloadOp = null;
            try
            {
                if (oldScene.IsValid() && oldScene.isLoaded)
                {
                    unloadOp = SceneManager.UnloadSceneAsync(oldScene);
                }
            }
            catch (Exception ex)
            {
                _log("[OldCity] Ошибка выгрузки сцены: " + ex.Message);
            }
            if (unloadOp != null)
            {
                while (!unloadOp.isDone) yield return null;
            }

            SortNativeModels();
            OldCityModelsCount = added;
            IsOldCityLoaded = true;
            _harvestingAdditive = false;
            IsHarvestingOldCity = false;
            LastStatus = "Из _OldCity загружено моделей: " + added;
            _log("[OldCity] Готово. Добавлено моделей: " + added);
        }

        private static void DisableAdditiveRootSideEffects(GameObject root)
        {
            if (root == null) return;
            Camera[] cams = root.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cams.Length; i++) cams[i].enabled = false;
            AudioListener[] als = root.GetComponentsInChildren<AudioListener>(true);
            for (int i = 0; i < als.Length; i++) als[i].enabled = false;
            AudioSource[] auds = root.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < auds.Length; i++) auds[i].enabled = false;
            Light[] lts = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lts.Length; i++) lts[i].enabled = false;
            Type canvasType = FindTypeByName("Canvas");
            if (canvasType != null)
            {
                Component[] cvs = root.GetComponentsInChildren(canvasType, true);
                for (int i = 0; i < cvs.Length; i++)
                {
                    if (cvs[i] is Behaviour cb) cb.enabled = false;
                }
            }
            MonoBehaviour[] mbs = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++)
            {
                if (mbs[i] != null) mbs[i].enabled = false;
            }
        }

        private int HarvestOldCityNode(Transform node, HashSet<string> skipSub, HashSet<string> seenSig, int budget)
        {
            int added = 0;
            if (node == null || budget <= 0) return 0;
            if (skipSub.Contains(node.name)) return 0;

            string low = node.name.ToLowerInvariant();
            if (low.Contains("ground") || low.Contains("road") || low.Contains("asphalt") || low.Contains("terrain")
                || low.Contains("wire") || low.Contains("passenger") || low.Contains("mixamorig") || low == "marker")
                return 0;

            bool isStopNode = low.Contains("stop") || low.Contains("ostanov") || low.Contains("pavilion");

            // Если у объекта есть собственный MeshFilter — проверяем его как готовый шаблон
            MeshFilter mf = node.GetComponent<MeshFilter>();
            MeshRenderer mr = node.GetComponent<MeshRenderer>();
            if (mf != null && mr != null && mf.sharedMesh != null)
            {
                int vc = mf.sharedMesh.vertexCount;
                string mn = mf.sharedMesh.name ?? "";
                bool isCombined = mn.IndexOf("Combined", StringComparison.OrdinalIgnoreCase) >= 0;
                Vector3 sz = mr.bounds.size;
                float maxDim = Mathf.Max(sz.x, Mathf.Max(sz.y, sz.z));
                // Отсеиваем крошечные осколки, гигантские подложки и склеенные 64к-чанки
                if (!isCombined && vc >= 12 && vc <= 25000 && maxDim >= 0.4f && maxDim <= (isStopNode ? 28f : 160f))
                {
                    string cleanName = NormalizeOldCityName(node.name);
                    string sig = cleanName + ":" + vc;
                    if (seenSig.Add(sig))
                    {
                        string key = "old_" + SanitizeKey(node.name) + "_" + vc;
                        if (!_nativeProps.ContainsKey(key))
                        {
                            string cat = ClassifyNativeCategory(cleanName);
                            bool isVeg = cat == "Растительность";
                            RegisterNativeTemplate(node.gameObject, key, cat, isVeg, "_OldCity");
                            if (_nativeProps.ContainsKey(key)) added++;
                        }
                    }
                }
                // Критично для остановок: у stop (i) павильон bus_stop лежит ДОЧЕРНИМ объектом!
                if (!isStopNode && node.childCount == 0) return added;
                if (!isStopNode && !HasInterestingStopChild(node)) return added;
            }

            // Иначе рекурсивно спускаемся к дочерним группам (деревья, здания, заборы, столбы, bus_stop)
            for (int i = 0; i < node.childCount && added < budget; i++)
            {
                added += HarvestOldCityNode(node.GetChild(i), skipSub, seenSig, budget - added);
            }
            return added;
        }

        private static bool HasInterestingStopChild(Transform node)
        {
            for (int i = 0; i < node.childCount; i++)
            {
                string cl = node.GetChild(i).name.ToLowerInvariant();
                if (cl.Contains("bus_stop") || cl.Contains("ostanov") || cl.Contains("pavilion") || cl.Contains("stop"))
                    return true;
            }
            return false;
        }

        private static string NormalizeOldCityName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "prop";
            // Убираем "(12)", "_001", " 3" в конце имени, чтобы не клонировать 50 одинаковых деревьев
            string s = raw.Trim();
            int paren = s.IndexOf('(');
            if (paren > 1) s = s.Substring(0, paren).Trim();
            while (s.Length > 2 && (char.IsDigit(s[s.Length - 1]) || s[s.Length - 1] == '_' || s[s.Length - 1] == '.' || s[s.Length - 1] == ' '))
            {
                s = s.Substring(0, s.Length - 1);
            }
            return s.Length > 0 ? s.ToLowerInvariant() : raw.ToLowerInvariant();
        }

        private static string SanitizeKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "obj";
            var chars = new char[raw.Length];
            int n = 0;
            for (int i = 0; i < raw.Length && n < 24; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c) || c == '_') chars[n++] = c;
                else if (c == ' ' || c == '-') chars[n++] = '_';
            }
            return n > 0 ? new string(chars, 0, n) : "obj";
        }

        private static string ClassifyNativeCategory(string low)
        {
            if (low.Contains("tree") || low.Contains("derev") || low.Contains("elk") || low.Contains("topol")
                || low.Contains("bush") || low.Contains("kust") || low.Contains("wood") || low.Contains("pine") || low.Contains("birch"))
                return "Растительность";
            if (low.Contains("stolb") || low.Contains("opor") || low.Contains("stop") || low.Contains("svetofor")
                || low.Contains("light") || low.Contains("lamp") || low.Contains("fonar") || low.Contains("zabor")
                || low.Contains("fence") || low.Contains("sign") || low.Contains("znak") || low.Contains("bench")
                || low.Contains("lavk") || low.Contains("pillar") || low.Contains("gate") || low.Contains("vorot"))
                return "Инфраструктура";
            return "Здания";
        }

        private void SortNativeModels()
        {
            AvailableNativeModels.Sort((a, b) =>
            {
                int c = string.Compare(a.category, b.category, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                return string.Compare(a.label, b.label, StringComparison.OrdinalIgnoreCase);
            });
        }

        private void HarvestCleanestChild(Transform parent, string key, string category, bool isVeg, string source)
        {
            if (parent == null) return;
            GameObject best = null;
            int bestVerts = int.MaxValue;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform ch = parent.GetChild(i);
                int vc = CountMeshVerts(ch.gameObject);
                if (vc > 0 && vc < bestVerts)
                {
                    bestVerts = vc;
                    best = ch.gameObject;
                }
            }
            if (best != null) RegisterNativeTemplate(best, key, category, isVeg, source);
        }

        private static int CountMeshVerts(GameObject go)
        {
            int sum = 0;
            MeshFilter[] mfs = go.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < mfs.Length; i++)
            {
                if (mfs[i].sharedMesh != null) sum += mfs[i].sharedMesh.vertexCount;
            }
            return sum;
        }

        private void RegisterNativeTemplate(GameObject source, string key, string category, bool isVegetation, string sourceScene)
        {
            if (source == null || string.IsNullOrEmpty(key) || _nativeProps.ContainsKey(key)) return;
            try
            {
                // Создаём обёртку активной в корне (0,0,0), чтобы Renderer.bounds точно учитывал все меши и масштаб
                var wrapper = new GameObject("NativeTpl_" + key);
                wrapper.transform.position = Vector3.zero;
                wrapper.transform.rotation = Quaternion.identity;
                wrapper.transform.localScale = Vector3.one;

                // Берём МИРОВОЙ поворот и масштаб, чтобы не терять трансформацию родителя (например stop (0) -> bus_stop!)
                Vector3 worldScale = source.transform.lossyScale;
                worldScale = new Vector3(
                    Mathf.Abs(worldScale.x) > 1e-4f ? worldScale.x : 1f,
                    Mathf.Abs(worldScale.y) > 1e-4f ? worldScale.y : 1f,
                    Mathf.Abs(worldScale.z) > 1e-4f ? worldScale.z : 1f);
                Quaternion worldRot = source.transform.rotation;

                GameObject clone = UObject.Instantiate(source, wrapper.transform, false);
                clone.name = key;
                clone.transform.localPosition = Vector3.zero;
                clone.transform.localRotation = worldRot;
                clone.transform.localScale = worldScale;
                clone.SetActive(true);

                // Если скопировали остановку целиком — вырезаем пассажиров и игровой маркер
                string kl = key.ToLowerInvariant();
                bool isStopKey = kl.Contains("stop") || kl.Contains("ostanov") || kl.Contains("pavilion");
                if (isStopKey)
                {
                    var dropList = new List<GameObject>();
                    Transform[] stAll = clone.GetComponentsInChildren<Transform>(true);
                    for (int i = 0; i < stAll.Length; i++)
                    {
                        if (stAll[i] == clone.transform) continue;
                        string nl = stAll[i].name.ToLowerInvariant();
                        if (nl == "passengers" || nl == "marker" || nl.Contains("passenger"))
                            dropList.Add(stAll[i].gameObject);
                    }
                    for (int i = 0; i < dropList.Count; i++)
                    {
                        if (dropList[i] != null) UObject.DestroyImmediate(dropList[i]);
                    }
                }

                // У светофора дочерний svetofor2 ссылается на склеенный меш всей сцены (Combined Mesh,
                // ~64k вершин) — удаляем такие рендереры, чтобы модель не тянула за собой весь город.
                if (kl == "svetofor")
                {
                    MeshFilter[] cmf = clone.GetComponentsInChildren<MeshFilter>(true);
                    for (int i = 0; i < cmf.Length; i++)
                    {
                        if (cmf[i] == null || cmf[i].sharedMesh == null) continue;
                        string mn = cmf[i].sharedMesh.name ?? "";
                        if (mn.IndexOf("Combined", StringComparison.OrdinalIgnoreCase) >= 0
                            || cmf[i].sharedMesh.vertexCount > 30000)
                        {
                            UObject.DestroyImmediate(cmf[i].gameObject);
                        }
                    }
                }

                // Сбрасываем флаги статики и убираем игровые скрипты / LODGroup / коллайдеры / физику / звуки
                bool isSvetoforKey = kl == "svetofor";
                Transform[] allT = clone.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < allT.Length; i++)
                {
                    allT[i].gameObject.isStatic = false;
                    allT[i].gameObject.layer = 0;
                    // У светофора сохраняем родное состояние линз (red/yellow включены, green выключен):
                    // иначе после размещения горят все три секции сразу.
                    if (!isSvetoforKey || allT[i] == clone.transform) allT[i].gameObject.SetActive(true);
                }
                MonoBehaviour[] mbs = clone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < mbs.Length; i++)
                {
                    try { UObject.DestroyImmediate(mbs[i]); } catch { }
                }
                LODGroup[] lods = clone.GetComponentsInChildren<LODGroup>(true);
                for (int i = 0; i < lods.Length; i++)
                {
                    try { UObject.DestroyImmediate(lods[i]); } catch { }
                }
                CharacterController[] ccs = clone.GetComponentsInChildren<CharacterController>(true);
                for (int i = 0; i < ccs.Length; i++)
                {
                    try { UObject.DestroyImmediate(ccs[i]); } catch { }
                }
                Rigidbody[] rbs = clone.GetComponentsInChildren<Rigidbody>(true);
                for (int i = 0; i < rbs.Length; i++)
                {
                    try { UObject.DestroyImmediate(rbs[i]); } catch { }
                }
                Collider[] cols = clone.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                {
                    try { UObject.DestroyImmediate(cols[i]); } catch { }
                }
                AudioSource[] auds = clone.GetComponentsInChildren<AudioSource>(true);
                for (int i = 0; i < auds.Length; i++)
                {
                    try { UObject.DestroyImmediate(auds[i]); } catch { }
                }

                // Гарантируем видимые рендереры и валидные материалы ДО расчёта bounds
                MeshFilter[] checkMfs = clone.GetComponentsInChildren<MeshFilter>(true);
                int validMeshes = 0;
                for (int i = 0; i < checkMfs.Length; i++)
                {
                    if (checkMfs[i] != null && checkMfs[i].sharedMesh != null && checkMfs[i].sharedMesh.vertexCount > 0)
                        validMeshes++;
                }
                if (validMeshes == 0)
                {
                    UObject.DestroyImmediate(wrapper);
                    _log("[Native] Пропущен пустой шаблон '" + key + "' (нет MeshFilter).");
                    return;
                }
                MeshRenderer[] mrs = clone.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < mrs.Length; i++)
                {
                    MeshRenderer m = mrs[i];
                    if (m == null) continue;
                    m.enabled = true;
                    m.shadowCastingMode = ShadowCastingMode.On;
                    if (m.sharedMaterial == null || m.sharedMaterial.shader == null)
                    {
                        m.sharedMaterial = CreateMaterial(new Color(0.72f, 0.72f, 0.70f), 0.1f, null);
                    }
                }

                // Центрируем X/Z и ставим низ модели точно на Y = 0
                Bounds b;
                bool hasB = TryComputeRendererBounds(clone, out b);
                if (!hasB || b.size.sqrMagnitude < 0.002f)
                {
                    UObject.DestroyImmediate(wrapper);
                    _log("[Native] Пропущен шаблон '" + key + "' (нулевые bounds).");
                    return;
                }
                float maxB = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                if (isStopKey && maxB > 30f)
                {
                    UObject.DestroyImmediate(wrapper);
                    _log("[Native] Пропущена склеенная остановка '" + key + "' (size=" + b.size + ").");
                    return;
                }
                clone.transform.localPosition -= new Vector3(b.center.x, b.min.y, b.center.z);

                // Прячем готовый шаблон в неактивный контейнер
                wrapper.SetActive(false);
                wrapper.transform.SetParent(_nativePropsContainer.transform, false);

                string lbl = sourceScene == "_OldCity" ? ("[Old] " + source.name) : FriendlyNativeLabel(key);
                var info = new NativeTemplateInfo
                {
                    key = key,
                    label = lbl,
                    category = category,
                    source = sourceScene,
                    isVegetation = isVegetation,
                    templateGo = wrapper,
                    size = b.size
                };
                _nativeProps[key] = info;
                AvailableNativeModels.Add(info);
                if (isStopKey)
                {
                    _log(string.Format("[Native] Остановка '{0}' OK: meshes={1}, size=({2:0.0},{3:0.0},{4:0.0}), src={5}",
                        key, validMeshes, b.size.x, b.size.y, b.size.z, sourceScene));
                }
            }
            catch (Exception ex)
            {
                _log("Не удалось скопировать игровой шаблон '" + key + "': " + ex.Message);
            }
        }

        private static bool TryComputeRendererBounds(GameObject root, out Bounds bounds)
        {
            bounds = new Bounds(Vector3.zero, Vector3.zero);
            MeshRenderer[] mrs = root.GetComponentsInChildren<MeshRenderer>(true);
            bool any = false;
            for (int i = 0; i < mrs.Length; i++)
            {
                if (!any) { bounds = mrs[i].bounds; any = true; }
                else bounds.Encapsulate(mrs[i].bounds);
            }
            return any;
        }

        private static string FriendlyNativeLabel(string key)
        {
            string low = key.ToLowerInvariant();
            if (low == "depo") return "Депо (_NSK)";
            if (low == "depo_zabor") return "Забор депо";
            if (low == "azs") return "АЗС (заправка)";
            if (low == "tc") return "Торговый центр";
            if (low == "rinok") return "Рынок";
            if (low == "rinok_zabor") return "Забор рынка";
            if (low.StartsWith("5et")) return "5-этажка (" + key + ")";
            if (low.StartsWith("14et")) return "14-этажка (" + key + ")";
            if (low.StartsWith("seldom")) return "Частный дом (" + key + ")";
            if (low.StartsWith("stolb")) return "Столб КС (" + key + ")";
            if (low == "bus_stop") return "Остановка (игровая)";
            if (low == "bus_stop_2") return "Остановка (игровая #2)";
            if (low == "derevo") return "Дерево (лиственное)";
            if (low == "elka") return "Ёлка";
            if (low == "topol") return "Тополь";
            if (low == "svetofor") return "Светофор";
            return key;
        }

        private void CaptureOldCityNativeSpawn(SceneData scene)
        {
            _hasOldCityNativeSpawn = false;
            _hasOldCityNativeTrig = false;

            Transform trig = _trollsTransform != null ? _trollsTransform.Find("SpawnerTrigger") : null;
            if (trig != null)
            {
                _oldCityNativeTrigPos = trig.position;
                _oldCityNativeTrigRot = trig.rotation;
                _hasOldCityNativeTrig = true;
            }

            // Приоритет 1: реальный живой троллейбус в _OldCity (100% точное место и поворот как в игре!)
            Vector3 foundPos = Vector3.zero;
            Quaternion foundRot = Quaternion.identity;
            string foundSrc = "";
            if (_trollsTransform != null)
            {
                Type trollType = FindTypeByName("Trolleybus");
                if (trollType != null)
                {
                    Component[] any = _trollsTransform.GetComponentsInChildren(trollType, true);
                    if (any != null && any.Length > 0 && any[0] != null)
                    {
                        Transform tr = any[0].transform;
                        foundPos = tr.position;
                        foundRot = tr.rotation;
                        foundSrc = "Trolleybus(" + tr.name + ")";
                    }
                }
            }

            // Приоритет 2: SpawnerRemover.spawnZone
            if (string.IsNullOrEmpty(foundSrc) && _spawnerRemoverComp != null)
            {
                Transform sz = GetMemberValue<Transform>(_spawnerRemoverComp, "spawnZone");
                if (sz != null)
                {
                    foundPos = sz.position;
                    foundRot = sz.rotation;
                    foundSrc = "SpawnerRemover.spawnZone";
                }
            }

            // Приоритет 3: SpawnerTrigger
            if (string.IsNullOrEmpty(foundSrc) && trig != null)
            {
                foundPos = trig.position;
                foundRot = trig.rotation;
                foundSrc = "SpawnerTrigger";
            }

            if (!string.IsNullOrEmpty(foundSrc))
            {
                float groundY = foundPos.y - 0.78f;
                RaycastHit hit;
                if (Physics.Raycast(foundPos + Vector3.up * 1.5f, Vector3.down, out hit, 12f))
                {
                    groundY = hit.point.y;
                }
                // В MTS перед троллейбуса = локальный -Z, поэтому forward = -(foundRot * Vector3.forward)
                Vector3 fwd = -(foundRot * Vector3.forward);
                fwd.y = 0f;
                float yaw = fwd.sqrMagnitude > 1e-4f ? Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg : 0f;

                _oldCityNativeSpawnPos = new Vector3(foundPos.x, groundY, foundPos.z);
                _oldCityNativeSpawnYaw = yaw;
                _oldCityNativeSpawnHeightOff = Mathf.Clamp(foundPos.y - groundY, 0.2f, 2.2f);
                _hasOldCityNativeSpawn = true;

                // Если в scene.json ещё не задан спавн — записываем родной спавн _OldCity и сохраняем
                if (scene != null && scene.spawn != null && scene.spawn.position.ToUnity().sqrMagnitude < 0.05f)
                {
                    scene.spawn.position = Vec3.FromUnity(_oldCityNativeSpawnPos);
                    scene.spawn.yawDeg = _oldCityNativeSpawnYaw;
                    scene.spawn.spawnHeightOffset = _oldCityNativeSpawnHeightOff;
                    try { SceneStorage.Save(scene); } catch { }
                }
                _log(string.Format("[OldCity] Родной спавн ({0}): pos=({1:0.00},{2:0.00},{3:0.00}), yaw={4:0.0}, hOff={5:0.00}",
                    foundSrc, _oldCityNativeSpawnPos.x, _oldCityNativeSpawnPos.y, _oldCityNativeSpawnPos.z,
                    _oldCityNativeSpawnYaw, _oldCityNativeSpawnHeightOff));
            }
        }

        // Проезжая часть? Родные дороги _OldCity лежат в Game/Map/Roads/roadNNN (MeshCollider),
        // наши дороги — RoadPath_*. Именно на них столбам стоять нельзя (жалоба «столбы на дорогах»).
        private static bool IsRoadwayCollider(Collider c)
        {
            if (c == null) return false;
            string path = GetNativePath(c.transform);
            if (path.IndexOf("/Roads/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            string low = (c.gameObject.name ?? "").ToLowerInvariant();
            if (low.StartsWith("roadpath_")) return true;
            return false;
        }

        // Проба земли в точке XZ: высота попадания и признак «попали в проезжую часть».
        private bool ProbeGroundAtXZ(float x, float z, float wireY, out float groundY, out bool onRoadway)
        {
            groundY = wireY - 3.44f;
            onRoadway = false;
            RaycastHit hit;
            if (Physics.Raycast(new Vector3(x, wireY - 0.45f, z), Vector3.down, out hit, 18f))
            {
                groundY = hit.point.y;
                onRoadway = IsRoadwayCollider(hit.collider);
                return true;
            }
            return false;
        }

        // Ставит основание столба ВНЕ проезжей части:
        // 1) если предложенная точка уже не на асфальте — берём её;
        // 2) иначе ищем родную опору _OldCity рядом (в той же стороне) и встаём на её место;
        // 3) иначе отодвигаем столб от оси проводов к обочине/тротуару (шагами 0.5 м, до +8 м).
        private Vector3 ResolvePoleBase(Vector3 basePos, Vector3 wireCenter, float wireY, float fallbackGroundY)
        {
            if (ActiveSceneData == null) return basePos;

            Vector3 dir = new Vector3(basePos.x - wireCenter.x, 0f, basePos.z - wireCenter.z);
            float dist0 = dir.magnitude;
            if (dist0 < 0.5f) return basePos;
            dir /= dist0;

            Physics.SyncTransforms();

            float g0; bool road0;
            bool hit0 = ProbeGroundAtXZ(basePos.x, basePos.z, wireY, out g0, out road0);
            if (hit0 && !road0 && g0 <= wireY - 1.2f)
            {
                basePos.y = g0;
                return basePos;
            }
            // Не OldCity (нет родных опор) и точка не на дороге — просто ставим на землю
            if (ActiveSceneData.baseMap != "_OldCity" && hit0 && !road0)
            {
                basePos.y = g0;
                return basePos;
            }

            // 2) Родная опора _OldCity рядом (та же сторона от оси проводов)
            if (ActiveSceneData.baseMap == "_OldCity" && _oldCityNativePoles != null && _oldCityNativePoles.Count > 0)
            {
                Vector3 best = Vector3.zero;
                float bestD2 = 14f * 14f;
                bool found = false;
                for (int k = 0; k < _oldCityNativePoles.Count; k++)
                {
                    Vector3 np = _oldCityNativePoles[k];
                    float dx = np.x - wireCenter.x;
                    float dz = np.z - wireCenter.z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 >= bestD2) continue;
                    if (dx * dir.x + dz * dir.z < 0.5f) continue; // только с той стороны, где планировался столб
                    bestD2 = d2;
                    best = np;
                    found = true;
                }
                if (found)
                {
                    float gn; bool roadn;
                    bool hitn = ProbeGroundAtXZ(best.x, best.z, wireY, out gn, out roadn);
                    if (hitn && !roadn && gn <= wireY - 1.2f)
                    {
                        return new Vector3(best.x, gn, best.z);
                    }
                    // Если и у родной опоры под ногами асфальт (точка объекта — центр меша,
                    // а не пятно опоры) — не ставим столб на дорогу, уходим в шаг 3.
                }
            }

            // 3) Отодвигаем от оси проводов к тротуару
            for (float extra = 0.5f; extra <= 8.0f; extra += 0.5f)
            {
                float d = dist0 + extra;
                float x = wireCenter.x + dir.x * d;
                float z = wireCenter.z + dir.z * d;
                float g; bool road;
                if (ProbeGroundAtXZ(x, z, wireY, out g, out road) && !road && g <= wireY - 1.2f)
                {
                    return new Vector3(x, g, z);
                }
            }

            if (hit0) basePos.y = g0;
            else basePos.y = fallbackGroundY;
            return basePos;
        }

        // Конвертирует трассу старых WireL/WireR из _OldCity в наши редактируемые WirePathData
        // и полностью скрывает/выключает старую КС и старые стрелки (город, дороги и дома остаются!).
        private void ReplaceOldCityCatenary(SceneData scene)
        {
            // Сначала снимаем позиции РОДНЫХ опор (Stolbi/TramOpora и т.п.): мы их НЕ гасим —
            // родные столбы держат нашу (геометрически совпадающую) КС, как в игре.
            CollectOldCityNativePoles();

            GameObject[] oldLAll;
            GameObject[] oldRAll;
            try { oldLAll = GameObject.FindGameObjectsWithTag("WireL"); } catch { oldLAll = new GameObject[0]; }
            try { oldRAll = GameObject.FindGameObjectsWithTag("WireR"); } catch { oldRAll = new GameObject[0]; }

            // В сценах игры под Game/Map лежит АКТИВНЫЙ набор проводов, а рядом (Game/_nsk08/...)
            // — выключенные дубликаты с теми же тегами WireL/WireR. Если брать оба набора, каждый
            // провод попадает в конвертацию ДВАЖДЫ — отсюда двойные и зигзагообразные линии.
            GameObject[] oldL = FilterActiveWireObjects(oldLAll);
            GameObject[] oldR = FilterActiveWireObjects(oldRAll);
            if (oldL.Length == 0) oldL = oldLAll;
            if (oldR.Length == 0) oldR = oldRAll;

            _log(string.Format("[OldCity] Найдено старых проводов: WireL={0} (всего {1}), WireR={2} (всего {3}), родных опор: {4}",
                oldL.Length, oldLAll.Length, oldR.Length, oldRAll.Length, _oldCityNativePoles.Count));

            // 1. Если пользователь ещё не сохранил свою КС — точно конвертируем пары WireL + WireR в наши WirePathData!
            // Если же в сцене лежит СТАРАЯ автоконвертация (wireGenVersion < 3 и все линии названы
            // «КС Старый город ...»), пересобираем её — v2 строил концы проводов по bounds меша
            // (неверно для дуг), v3 берёт реальные вершины меша провода.
            bool staleAuto = scene.wireGenVersion < 3 && scene.wirePaths.Count > 0 && AllWiresAreOldCityAuto(scene);
            if (staleAuto)
            {
                for (int w = scene.wirePaths.Count - 1; w >= 0; w--)
                {
                    WirePathData wp0 = scene.wirePaths[w];
                    if (wp0 != null && !string.IsNullOrEmpty(wp0.name) && wp0.name.StartsWith("КС Старый город", StringComparison.Ordinal))
                        scene.wirePaths.RemoveAt(w);
                }
                scene.wireSwitches.Clear();
                _log("[OldCity] Устаревшая автоконвертация КС удалена, пересобираем (" + scene.wirePaths.Count + " прочих линий осталось)");
            }
            if ((scene.wirePaths.Count == 0 || staleAuto) && oldL.Length > 0)
            {
                int builtChains = 0;
                List<WirePathData> made = BuildOldCityWires(oldL, oldR, out builtChains);
                for (int ci = 0; ci < made.Count; ci++) scene.wirePaths.Add(made[ci]);
                scene.wireGenVersion = 3;
                _log("[OldCity] Сконвертировано чистых линий КС v3 (по мешам проводов): " + builtChains
                    + " (активных WireL: " + oldL.Length + ", WireR: " + oldR.Length + ")");
                try { WriteKsDiagFile(scene, true); } catch { }
                try { SceneStorage.Save(scene); } catch { }
            }
            else if (scene.wireGenVersion < 3)
            {
                scene.wireGenVersion = 3;
            }

            // 2. Отключаем ВСЕ старые WireL/WireR (и активный набор, и выключенные дубли _nsk08),
            //    чтобы штанги работали строго по НАШЕЙ контактной сети.
            int disabledWires = 0;
            for (int i = 0; i < oldLAll.Length; i++)
            {
                if (oldLAll[i] != null && oldLAll[i].activeSelf) { oldLAll[i].SetActive(false); disabledWires++; }
            }
            for (int i = 0; i < oldRAll.Length; i++)
            {
                if (oldRAll[i] != null && oldRAll[i].activeSelf) { oldRAll[i].SetActive(false); disabledWires++; }
            }

            // 3. Отключаем старые игровые стрелки Strelka и старые контейнеры проводов/столбов
            int disabledStrelki = 0;
            Type strelkaType = FindTypeByName("Strelka");
            if (strelkaType != null)
            {
                UObject[] stFound = UObject.FindObjectsOfType(strelkaType, true);
                if (stFound != null)
                {
                    for (int i = 0; i < stFound.Length; i++)
                    {
                        Component c = stFound[i] as Component;
                        if (c != null && (_customRoot == null || !c.transform.IsChildOf(_customRoot.transform)))
                        {
                            c.gameObject.SetActive(false);
                            disabledStrelki++;
                        }
                    }
                }
            }

            // ВАЖНО: "Stolbi" (родные столбы) НЕ гасим — на них остаётся висеть наша контактная сеть!
            string[] oldWireGroups = new string[] { "Wires", "Strelki", "Provoda", "Provod", "KS" };
            for (int g = 0; g < oldWireGroups.Length; g++)
            {
                GameObject grp = GameObject.Find("Game/" + oldWireGroups[g]);
                if (grp == null) grp = GameObject.Find(oldWireGroups[g]);
                if (grp != null && (_customRoot == null || !grp.transform.IsChildOf(_customRoot.transform)))
                {
                    // Не отключаем здания, только явно названные контейнеры старой КС
                    grp.SetActive(false);
                    _log("[OldCity] Отключён старый контейнер КС: " + grp.name);
                }
            }

            _log(string.Format("[OldCity] Замена КС завершена: скрыто проводов={0}, стрелок={1}, наших линий={2}",
                disabledWires, disabledStrelki, scene.wirePaths.Count));
        }

        // ─────────── Родные опоры _OldCity: позиции, направление КС, отсутствие дублей ───────────

        private void CollectOldCityNativePoles()
        {
            _oldCityNativePoles.Clear();
            try
            {
                Scene sc = SceneManager.GetActiveScene();
                GameObject[] roots = sc.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    if (roots[i] != null) CollectPoleNodesRecursive(roots[i].transform);
                }
            }
            catch (Exception ex)
            {
                _log("[OldCity] CollectOldCityNativePoles: " + ex.Message);
            }
            _log("[OldCity] Родных опор найдено: " + _oldCityNativePoles.Count);
        }

        private void CollectPoleNodesRecursive(Transform node)
        {
            if (node == null) return;
            if (_customRoot != null && node.IsChildOf(_customRoot.transform)) return; // не наши
            string low = node.name.ToLowerInvariant();
            bool isPole = low.Contains("stolb") || low.Contains("столб")
                || low.Contains("opora") || low.Contains("опор") || low.Contains("pillar")
                || low.Contains("pole");
            if (isPole) _oldCityNativePoles.Add(node.position);
            for (int i = 0; i < node.childCount; i++) CollectPoleNodesRecursive(node.GetChild(i));
        }

        // Сторона столбов линии: голосуем по реальным родным опорам у 0/середины/конца цепочки.
        // Раньше сторона зависела от случайного порядка сшивки — после переимпорта «сбрасывалась».
        private float DetectChainSideSign(WirePathData wp)
        {
            float def = wp != null && wp.poleSide < 0 ? -1f : 1f;
            if (wp == null || wp.nodes == null || wp.nodes.Count < 2) return def;
            // Явный выбор стороны в инспекторе — авто-определение выключено.
            if (!wp.autoPoleSide) return def;
            // Голосуем только на СТАРОМ ГОРОДЕ и только по свежесобранным родным опорам
            if (ActiveSceneData == null || ActiveSceneData.baseMap != "_OldCity") return def;
            if (_oldCityNativePoles == null || _oldCityNativePoles.Count == 0) return def;

            int n = wp.nodes.Count;
            int votesPlus = 0;
            int votesMinus = 0;
            int[] samples = new int[] { 0, n / 2, n - 1 };
            for (int s = 0; s < samples.Length; s++)
            {
                int i = samples[s];
                int j = (i + 1 < n) ? i + 1 : i - 1;
                if (j < 0) continue;
                Vector3 p = wp.nodes[i].ToUnity();
                Vector3 d = wp.nodes[j].ToUnity() - p;
                d.y = 0f;
                if (d.sqrMagnitude < 0.01f) continue;
                d.Normalize();
                Vector3 right = Vector3.Cross(Vector3.up, d);

                float bestD2 = 14f * 14f;
                Vector3 bestPole = p;
                bool found = false;
                for (int k = 0; k < _oldCityNativePoles.Count; k++)
                {
                    Vector3 np = _oldCityNativePoles[k];
                    float dx = np.x - p.x;
                    float dz = np.z - p.z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < bestD2) { bestD2 = d2; bestPole = np; found = true; }
                }
                if (!found) continue;
                float lat = (bestPole.x - p.x) * right.x + (bestPole.z - p.z) * right.z;
                if (lat > 0.6f) votesPlus++;
                else if (lat < -0.6f) votesMinus++;
            }
            if (votesPlus == votesMinus) return def;
            return votesPlus > votesMinus ? 1f : -1f;
        }

        // Есть ли родная опора _OldCity не дальше maxDist (по XZ) от точки — чтобы не ставить
        // свою опору поверх родной.
        private bool NativePoleNear(Vector3 p, float maxDist)
        {
            if (_oldCityNativePoles == null || _oldCityNativePoles.Count == 0) return false;
            float maxD2 = maxDist * maxDist;
            for (int i = 0; i < _oldCityNativePoles.Count; i++)
            {
                Vector3 np = _oldCityNativePoles[i];
                float dx = np.x - p.x;
                float dz = np.z - p.z;
                if (dx * dx + dz * dz <= maxD2) return true;
            }
            return false;
        }

        // Правда, если вдоль линии стоят родные опоры (≥2 в 8.5 м от оси, либо ≥1 для короткой линии):
        // тогда наши столбы на этой линии не нужны вовсе — их роль выполняют родные.
        private bool OldCityChainServedByNatives(List<Vector3> pts)
        {
            if (ActiveSceneData == null || ActiveSceneData.baseMap != "_OldCity") return false;
            if (_oldCityNativePoles == null || _oldCityNativePoles.Count == 0) return false;
            if (pts == null || pts.Count < 2) return false;

            int hits = 0;
            for (int k = 0; k < _oldCityNativePoles.Count; k++)
            {
                Vector3 np = _oldCityNativePoles[k];
                float best = float.MaxValue;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    float d = DistanceXZToSegment(np, pts[i], pts[i + 1]);
                    if (d < best) best = d;
                }
                if (best <= 8.5f)
                {
                    hits++;
                    if (hits >= 2) return true;
                }
            }
            if (hits >= 1)
            {
                float total = 0f;
                for (int i = 0; i + 1 < pts.Count; i++) total += HorizontalDist(pts[i], pts[i + 1]);
                if (total <= 60f) return true;
            }
            return false;
        }

        private static float DistanceXZToSegment(Vector3 p, Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x;
            float dz = b.z - a.z;
            float len2 = dx * dx + dz * dz;
            float t = len2 < 1e-6f ? 0f : Mathf.Clamp01(((p.x - a.x) * dx + (p.z - a.z) * dz) / len2);
            float cx = a.x + dx * t - p.x;
            float cz = a.z + dz * t - p.z;
            return Mathf.Sqrt(cx * cx + cz * cz);
        }

        // ─────────── Родной трамвай _OldCity: прячем в кастомной старой карте ───────────

        private int HideNativeOldCityTram()
        {
            int hidden = 0;
            try
            {
                string[] tramTypes = new string[] { "Tram", "TramAI", "TramDebugControl" };
                for (int t = 0; t < tramTypes.Length; t++)
                {
                    Type tt = FindTypeByName(tramTypes[t]);
                    if (tt == null) continue;
                    UObject[] found = UObject.FindObjectsOfType(tt, true);
                    if (found == null) continue;
                    for (int i = 0; i < found.Length; i++)
                    {
                        Component c = found[i] as Component;
                        if (c == null) continue;
                        GameObject root = ResolveTramHideRoot(c.gameObject);
                        if (root != null && root.activeSelf)
                        {
                            root.SetActive(false);
                            hidden++;
                        }
                    }
                }

                // Резервный проход по именам («Трамвай», «Tram...») — но НИКОГДА не трогаем
                // рельсы/провода/опоры («трамвайные пути», TramWires, TramOpora).
                Scene sc = SceneManager.GetActiveScene();
                GameObject[] roots = sc.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    if (roots[i] != null) hidden += HideTramByNameRecursive(roots[i].transform);
                }
            }
            catch (Exception ex)
            {
                _log("[OldCity] HideNativeOldCityTram: " + ex.Message);
            }
            if (hidden > 0) _log("[OldCity] Скрыт родных трамваев/секций: " + hidden);
            return hidden;
        }

        private int HideTramByNameRecursive(Transform node)
        {
            if (node == null || !node.gameObject.activeInHierarchy) return 0;
            if (_customRoot != null && node.IsChildOf(_customRoot.transform)) return 0;

            string low = node.name.ToLowerInvariant();
            bool isTram = false;
            if (low.StartsWith("трамвай"))
            {
                // «трамвайные пути», «трамвайный переезд» — инфраструктура; «Трамвай (1)», «Трамвайный вагон» — транспорт
                isTram = low.Contains("вагон") || low.Length == 7 || (low[7] != 'н' && low[7] != 'е');
            }
            else if (low.Contains("tram"))
            {
                isTram = !low.Contains("wire") && !low.Contains("opora") && !low.Contains("rail")
                    && !low.Contains("track") && !low.Contains("пут");
            }

            if (isTram)
            {
                GameObject root = ResolveTramHideRoot(node.gameObject);
                if (root != null && root.activeSelf)
                {
                    root.SetActive(false);
                    return 1;
                }
                return 0;
            }

            int hidden = 0;
            for (int i = 0; i < node.childCount; i++) hidden += HideTramByNameRecursive(node.GetChild(i));
            return hidden;
        }

        // Поднимаемся вверх только до «безопасных» контейнеров: никогда не выключаем Game/Map/Trolls/...
        private static GameObject ResolveTramHideRoot(GameObject go)
        {
            if (go == null) return null;
            Transform cur = go.transform;
            while (cur.parent != null && !IsProtectedTramParent(cur.parent.name))
            {
                cur = cur.parent;
            }
            return cur.gameObject;
        }

        private static bool IsProtectedTramParent(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string low = name.ToLowerInvariant();
            return low == "game" || low == "gamemanager" || low == "map" || low == "canvas"
                || low == "eventsystem" || low == "directional light" || low == "sun"
                || low == "freecamera" || low == "audiomanager"
                || low.Contains("troll") || low.Contains("route") || low.Contains("vehicle")
                || low.Contains("транспорт") || low.Contains("stolb") || low.Contains("столб")
                || low.Contains("wire") || low.Contains("провод");
        }

        // ─────────── Скрытые игроком родные объекты (сохраняются в scene.json) ───────────

        public static string GetNativePath(Transform t)
        {
            if (t == null) return "";
            string path = t.name;
            Transform p = t.parent;
            while (p != null)
            {
                path = p.name + "/" + path;
                p = p.parent;
            }
            return path;
        }

        public Transform FindNativeByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                int slash = path.IndexOf('/');
                Scene sc = SceneManager.GetActiveScene();
                GameObject[] roots = sc.GetRootGameObjects();
                if (slash <= 0)
                {
                    for (int i = 0; i < roots.Length; i++)
                    {
                        if (roots[i] != null && string.Equals(roots[i].name, path, StringComparison.OrdinalIgnoreCase))
                            return roots[i].transform;
                    }
                    return null;
                }
                string rootName = path.Substring(0, slash);
                string rest = path.Substring(slash + 1);
                for (int i = 0; i < roots.Length; i++)
                {
                    if (roots[i] == null || !string.Equals(roots[i].name, rootName, StringComparison.OrdinalIgnoreCase)) continue;
                    return roots[i].transform.Find(rest);
                }
            }
            catch (Exception ex)
            {
                _log("[Native] FindNativeByPath: " + ex.Message);
            }
            return null;
        }

        public void HideNativeObject(Transform t)
        {
            if (t == null || ActiveSceneData == null) return;
            string path = GetNativePath(t);
            if (ActiveSceneData.hiddenObjects == null) ActiveSceneData.hiddenObjects = new List<string>();
            if (!string.IsNullOrEmpty(path) && !ActiveSceneData.hiddenObjects.Contains(path))
                ActiveSceneData.hiddenObjects.Add(path);
            if (!string.IsNullOrEmpty(path)) _appliedHiddenPaths.Add(path);
            t.gameObject.SetActive(false);
            SceneStorage.Save(ActiveSceneData);
            LastStatus = "Скрыто: " + t.name + " (сохранено в сцену)";
            _log("[Native] Скрыт объект: " + path);
        }

        public int ShowHiddenNativeObjects()
        {
            if (ActiveSceneData == null || ActiveSceneData.hiddenObjects == null) return 0;
            int shown = 0;
            List<string> list = ActiveSceneData.hiddenObjects;
            for (int i = 0; i < list.Count; i++)
            {
                Transform t = FindNativeByPath(list[i]);
                if (t != null && !t.gameObject.activeSelf)
                {
                    t.gameObject.SetActive(true);
                    shown++;
                }
            }
            list.Clear();
            _appliedHiddenPaths.Clear();
            SceneStorage.Save(ActiveSceneData);
            return shown;
        }

        // После Ctrl+Z (Undo): применить восстановленный список скрытий.
        // ВАЖНО: возвращаем на место ТОЛЬКО те объекты, которые скрывал редактор и которых
        // больше нет в восстановленном списке. Раньше тут включалось ВСЁ скрытое в сцене
        // (родные провода, трамвай _OldCity и т.п.) — это ломало КС и город после Undo.
        public void ApplyRestoredHiddenObjects()
        {
            if (ActiveSceneData == null) return;
            List<string> target = ActiveSceneData.hiddenObjects != null
                ? new List<string>(ActiveSceneData.hiddenObjects) : new List<string>();
            var targetSet = new HashSet<string>(target, StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string p in _appliedHiddenPaths)
                {
                    if (string.IsNullOrEmpty(p) || targetSet.Contains(p)) continue;
                    Transform t = FindNativeByPath(p);
                    if (t != null && !t.gameObject.activeSelf) t.gameObject.SetActive(true);
                }
            }
            catch (Exception ex) { _log("[Native] ApplyRestoredHiddenObjects: " + ex.Message); }
            _appliedHiddenPaths.Clear();
            for (int i = 0; i < target.Count; i++)
                if (!string.IsNullOrEmpty(target[i])) _appliedHiddenPaths.Add(target[i]);
            ActiveSceneData.hiddenObjects = target;
            ApplyHiddenNativeObjects();
        }

        private static void ShowAllHiddenRecursive(Transform node)
        {
            if (node == null) return;
            if (!node.gameObject.activeSelf) node.gameObject.SetActive(true);
            for (int i = 0; i < node.childCount; i++) ShowAllHiddenRecursive(node.GetChild(i));
        }

        private void ApplyHiddenNativeObjects()
        {
            if (ActiveSceneData == null) return;
            List<string> list = ActiveSceneData.hiddenObjects;
            if (list == null || list.Count == 0) return;
            int applied = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.IsNullOrEmpty(list[i])) continue;
                _appliedHiddenPaths.Add(list[i]);
                Transform t = FindNativeByPath(list[i]);
                if (t != null && t.gameObject.activeSelf)
                {
                    t.gameObject.SetActive(false);
                    applied++;
                }
            }
            if (applied > 0) _log("[Native] Восстановлено скрытий при загрузке: " + applied);
        }

        // Оставляем только РАБОТАЮЩИЙ набор проводов (активные объекты): в сценах игры
        // рядом с Game/Map лежат выключенные дубликаты (Game/_nsk08/...) с теми же тегами.
        private static bool AllWiresAreOldCityAuto(SceneData scene)
        {
            if (scene == null || scene.wirePaths == null || scene.wirePaths.Count == 0) return false;
            for (int i = 0; i < scene.wirePaths.Count; i++)
            {
                WirePathData wp = scene.wirePaths[i];
                if (wp == null || string.IsNullOrEmpty(wp.name) || !wp.name.StartsWith("КС Старый город", StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private GameObject[] FilterActiveWireObjects(GameObject[] all)
        {
            if (all == null) return new GameObject[0];
            var res = new List<GameObject>(all.Length);
            int inactive = 0;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                if (all[i].activeInHierarchy) res.Add(all[i]);
                else inactive++;
            }
            _log(string.Format("[OldCity] Провода: активных={0}, выключенных(дубли _nsk08)={1}, всего={2}",
                res.Count, inactive, all.Length));
            return res.ToArray();
        }

        // Номер провода из имени: L114 -> "114", R113 -> "113", прочее -> "".
        private static string WireIndexSuffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int i = name.Length - 1;
            while (i >= 0 && name[i] >= '0' && name[i] <= '9') i--;
            if (i == name.Length - 1) return "";
            return name.Substring(i + 1);
        }

        // Двойник родного провода: Game/_nsk08/L|R/<имя> (выключенный, с чистым мешем).
        private static Transform FindWireTwin(GameObject go)
        {
            if (go == null || string.IsNullOrEmpty(go.name)) return null;
            try
            {
                Scene sc = SceneManager.GetActiveScene();
                GameObject[] roots = sc.GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                {
                    if (roots[r] == null) continue;
                    if (string.Equals(roots[r].name, "Game", StringComparison.OrdinalIgnoreCase))
                    {
                        Transform nsk = roots[r].transform.Find("_nsk08");
                        if (nsk == null) continue;
                        Transform dir = nsk.Find(go.tag == "WireR" ? "R" : "L");
                        if (dir == null) continue;
                        Transform t = dir.Find(go.name);
                        if (t != null && t != go.transform) return t;
                    }
                }
            }
            catch { }
            return null;
        }

        private static bool IsCombinedMesh(Mesh m)
        {
            if (m == null) return true;
            string mn = m.name ?? "";
            if (mn.IndexOf("Combined", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (mn.IndexOf("root: scene", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            // Длина отдельного провода в Старом городе доходит до ~160 м (L053: 157 м),
            // поэтому порог по размеру — только для явно «карт-меша» (> 500 м).
            Vector3 bs = m.bounds.size;
            if (Mathf.Max(bs.x, Mathf.Max(bs.y, bs.z)) > 500f) return true;
            return false;
        }

        // Полилиния оси провода в МИРОВЫХ координатах из его собственного меша.
        // Кандидаты по приоритету: свой MeshCollider.sharedMesh (в дампах это Mesh('L114') — 24 вершины),
        // свой MeshFilter (обычно Combined — отбрасываем), двойник Game/_nsk08/... .
        // Меш провода — тонкая трубка (24 вершины); часть проводов — дуги (поворот/стрелка),
        // поэтому берём ВСЕ вершины меша в мире, находим главную ось (PCA) и:
        //   - если провод прямой (все вершины близко к оси) — возвращаем два конца;
        //   - если дуга — центроиды срезов вдоль оси (точки каждые ~2 м).
        // Если вершины меша недоступны (Read/Write off) — откат на bounds (как в v2).
        private static bool ExtractWirePolylineWorld(GameObject go, out List<Vector3> pts, out string srcDesc)
        {
            pts = null;
            srcDesc = "";
            if (go == null) return false;

            Transform twin = null;
            for (int c = 0; c < 4; c++)
            {
                Transform candT = go.transform;
                Mesh candM = null;
                if (c == 0)
                {
                    MeshCollider mc = go.GetComponent<MeshCollider>();
                    if (mc != null) candM = mc.sharedMesh;
                }
                else if (c == 1)
                {
                    MeshFilter mf = go.GetComponent<MeshFilter>();
                    if (mf != null) candM = mf.sharedMesh;
                }
                else
                {
                    if (twin == null) twin = FindWireTwin(go);
                    if (twin == null) break;
                    candT = twin;
                    if (c == 2)
                    {
                        MeshCollider tmc = twin.GetComponent<MeshCollider>();
                        if (tmc != null) candM = tmc.sharedMesh;
                    }
                    else
                    {
                        MeshFilter tmf = twin.GetComponent<MeshFilter>();
                        if (tmf != null) candM = tmf.sharedMesh;
                    }
                }
                if (candM == null || IsCombinedMesh(candM)) continue;

                Vector3[] verts = null;
                if (candM.isReadable)
                {
                    try { verts = candM.vertices; } catch { verts = null; }
                }
                string tag = (candT == go.transform) ? "own" : "twin";
                if (verts != null && verts.Length >= 2)
                {
                    if (BuildPolylineFromVerts(candT, candM, verts, out pts))
                    {
                        srcDesc = candM.name + "(" + tag + ") v=" + verts.Length + " n=" + pts.Count;
                        return true;
                    }
                }
                // Откат: вершины недоступны — берём прямую из bounds меша
                List<Vector3> gotBounds = PolylineFromBounds(candT, candM);
                if (gotBounds != null && gotBounds.Count >= 2)
                {
                    pts = gotBounds;
                    srcDesc = candM.name + "(" + tag + ") BOUNDS-only";
                    return true;
                }
            }
            return false;
        }

        // Полилиния по вершинам меша (мировые координаты): PCA-ось, проекция, срезы для дуг.
        private static bool BuildPolylineFromVerts(Transform src, Mesh mesh, Vector3[] verts, out List<Vector3> pts)
        {
            pts = null;
            if (src == null || mesh == null || verts == null || verts.Length < 2) return false;

            var world = new List<Vector3>(verts.Length);
            for (int i = 0; i < verts.Length; i++) world.Add(src.TransformPoint(verts[i]));

            Vector3 center = Vector3.zero;
            for (int i = 0; i < world.Count; i++) center += world[i];
            center /= world.Count;

            float cxx = 0f, cxy = 0f, cxz = 0f, cyy = 0f, cyz = 0f, czz = 0f;
            for (int i = 0; i < world.Count; i++)
            {
                Vector3 d = world[i] - center;
                cxx += d.x * d.x; cxy += d.x * d.y; cxz += d.x * d.z;
                cyy += d.y * d.y; cyz += d.y * d.z; czz += d.z * d.z;
            }
            // Стартовая ось — самая длинная ось bounds меша в локальных осях объекта
            Vector3 bsz = mesh.bounds.size;
            Vector3 axis;
            if (Mathf.Abs(bsz.y) >= Mathf.Abs(bsz.x) && Mathf.Abs(bsz.y) >= Mathf.Abs(bsz.z)) axis = src.up;
            else if (Mathf.Abs(bsz.x) >= Mathf.Abs(bsz.z)) axis = src.right;
            else axis = src.forward;
            if (axis.sqrMagnitude < 1e-6f) axis = Vector3.up;
            axis.Normalize();

            for (int it = 0; it < 24; it++)
            {
                Vector3 n = new Vector3(
                    cxx * axis.x + cxy * axis.y + cxz * axis.z,
                    cxy * axis.x + cyy * axis.y + cyz * axis.z,
                    cxz * axis.x + cyz * axis.y + czz * axis.z);
                if (n.sqrMagnitude < 1e-8f) break;
                n.Normalize();
                axis = n;
            }
            if (axis.sqrMagnitude < 1e-4f) return false;
            axis.Normalize();

            float tmin = float.MaxValue, tmax = float.MinValue;
            for (int i = 0; i < world.Count; i++)
            {
                float t = Vector3.Dot(world[i] - center, axis);
                if (t < tmin) tmin = t;
                if (t > tmax) tmax = t;
            }
            float len = tmax - tmin;
            if (len < 0.25f) return false;

            // Изгиб (bow) = максимальное отклонение вершин от оси. У прямого провода ~радиус трубки
            // (~0.02 м), у дуги поворота — метры.
            float bow = 0f;
            for (int i = 0; i < world.Count; i++)
            {
                Vector3 d = world[i] - center;
                float t = Vector3.Dot(d, axis);
                Vector3 perp = d - axis * t;
                if (perp.magnitude > bow) bow = perp.magnitude;
            }

            var outPts = new List<Vector3>(4);
            if (bow < 0.6f)
            {
                // Прямой провод: экстремумы вдоль оси
                Vector3 pMin = center, pMax = center;
                float bMin = float.MaxValue, bMax = float.MinValue;
                for (int i = 0; i < world.Count; i++)
                {
                    float t = Vector3.Dot(world[i] - center, axis);
                    if (t < bMin) { bMin = t; pMin = world[i]; }
                    if (t > bMax) { bMax = t; pMax = world[i]; }
                }
                outPts.Add(pMin);
                outPts.Add(pMax);
            }
            else
            {
                int slices = Mathf.Clamp(Mathf.RoundToInt(len / 2f), 2, 64);
                for (int sl = 0; sl <= slices; sl++)
                {
                    float t0 = tmin + len * (float)sl / slices;
                    float half = len / slices * 0.5f;
                    Vector3 acc = Vector3.zero;
                    int cnt = 0;
                    for (int i = 0; i < world.Count; i++)
                    {
                        float t = Vector3.Dot(world[i] - center, axis);
                        if (Mathf.Abs(t - t0) <= half) { acc += world[i]; cnt++; }
                    }
                    if (cnt > 0)
                    {
                        Vector3 q = acc / cnt;
                        if (outPts.Count == 0 || Vector3.Distance(outPts[outPts.Count - 1], q) > 0.05f) outPts.Add(q);
                    }
                }
                if (outPts.Count < 2)
                {
                    Vector3 pMin = center, pMax = center;
                    float bMin = float.MaxValue, bMax = float.MinValue;
                    for (int i = 0; i < world.Count; i++)
                    {
                        float t = Vector3.Dot(world[i] - center, axis);
                        if (t < bMin) { bMin = t; pMin = world[i]; }
                        if (t > bMax) { bMax = t; pMax = world[i]; }
                    }
                    outPts.Clear();
                    outPts.Add(pMin);
                    outPts.Add(pMax);
                }
            }
            pts = outPts;
            return pts.Count >= 2;
        }

        // Откат, если вершины меша не читаются: прямая из bounds (как считал конвертер v2).
        private static List<Vector3> PolylineFromBounds(Transform src, Mesh mesh)
        {
            var res = new List<Vector3>();
            if (src == null || mesh == null) return res;
            Bounds b = mesh.bounds;
            Vector3 ls = src.lossyScale;
            float[] ext = new float[] { Mathf.Abs(b.size.x) * Mathf.Abs(ls.x), Mathf.Abs(b.size.y) * Mathf.Abs(ls.y), Mathf.Abs(b.size.z) * Mathf.Abs(ls.z) };
            Vector3[] axes = new Vector3[] { src.right, src.up, src.forward };
            int best = 0;
            if (ext[1] > ext[best]) best = 1;
            if (ext[2] > ext[best]) best = 2;
            float half = ext[best] * 0.5f;
            Vector3 dir = axes[best];
            if (half < 0.12f || dir.sqrMagnitude < 1e-4f) return res;
            dir.Normalize();
            Vector3 c = src.TransformPoint(b.center);
            res.Add(c - dir * half);
            res.Add(c + dir * half);
            return res;
        }

        // Концы провода = начало и конец его полилинии.
        private static bool TryExtractWireSegmentEndpoints(GameObject go, out Vector3 a, out Vector3 b)
        {
            a = Vector3.zero; b = Vector3.zero;
            List<Vector3> pts; string desc;
            if (!ExtractWirePolylineWorld(go, out pts, out desc) || pts == null || pts.Count < 2) return false;
            a = pts[0];
            b = pts[pts.Count - 1];
            return true;
        }

        // Диагностика проводов (лог/файл): позиция, меш, длина, концы.
        public string DumpOldCityWireSource()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                GameObject[] allL;
                GameObject[] allR;
                try { allL = GameObject.FindGameObjectsWithTag("WireL"); } catch { allL = new GameObject[0]; }
                try { allR = GameObject.FindGameObjectsWithTag("WireR"); } catch { allR = new GameObject[0]; }
                sb.AppendLine("WireL всего=" + allL.Length + ", WireR всего=" + allR.Length);
                int shown = 0;
                for (int i = 0; i < allL.Length && shown < 400; i++)
                {
                    GameObject go = allL[i];
                    if (go == null) continue;
                    List<Vector3> pts; string desc;
                    bool ok = ExtractWirePolylineWorld(go, out pts, out desc) && pts != null && pts.Count >= 2;
                    string ep = ok
                        ? ("A=(" + pts[0].x.ToString("0.0") + "," + pts[0].y.ToString("0.0") + "," + pts[0].z.ToString("0.0") +
                           ") B=(" + pts[pts.Count - 1].x.ToString("0.0") + "," + pts[pts.Count - 1].y.ToString("0.0") + "," + pts[pts.Count - 1].z.ToString("0.0") +
                           ") n=" + pts.Count)
                        : "FAIL";
                    sb.AppendLine(string.Format("{0} active={1} pos={2} mesh={3} {4}",
                        go.name, go.activeInHierarchy, go.transform.position.ToString("0.##"), desc, ep));
                    shown++;
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("Ошибка DumpOldCityWireSource: " + ex.Message);
            }
            return sb.ToString();
        }

        // ───────── Конвертер КС Старого города v3 (по настоящим мешам проводов) ─────────

        // Строит редактируемые WirePathData из родных WireL/WireR:
        //  - геометрия каждого провода берётся из его собственного меша (MeshCollider.sharedMesh /
        //    двойник _nsk08), вершины переводятся в мир (с учётом масштаба 0.75 и поворота 270°);
        //  - пара L/R ищется по номеру (L114 <-> R113 — номера сдвинуты на 1) и по геометрии,
        //    ось линии — середина между левым и правым проводом;
        //  - провода сшиваются в цепочки по реальным концам с допуском на стык;
        //  - всё, что не сошлось, пишется в _ksDiag (файл ks_diag.txt).
        private List<WirePathData> BuildOldCityWires(GameObject[] oldL, GameObject[] oldR, out int builtChains)
        {
            builtChains = 0;
            var made = new List<WirePathData>();
            _ksDiag = new System.Text.StringBuilder();
            _ksDiag.AppendLine("source: WireL=" + (oldL != null ? oldL.Length : 0) + ", WireR=" + (oldR != null ? oldR.Length : 0));

            // 1) Правые провода: середина/направление для поиска пары
            var rMid = new List<Vector3>();
            var rDir = new List<Vector3>();
            var rName = new List<string>();
            for (int i = 0; i < oldR.Length; i++)
            {
                GameObject goR = oldR[i];
                if (goR == null) continue;
                List<Vector3> ptsR; string descR;
                if (!ExtractWirePolylineWorld(goR, out ptsR, out descR) || ptsR == null || ptsR.Count < 2) continue;
                Vector3 dR = ptsR[ptsR.Count - 1] - ptsR[0]; dR.y = 0f;
                if (dR.sqrMagnitude < 0.04f) continue;
                rMid.Add((ptsR[0] + ptsR[ptsR.Count - 1]) * 0.5f);
                rDir.Add(dR.normalized);
                rName.Add(goR.name);
            }

            // 2) Левые провода -> сегменты (полилинии, сдвинутые на середину пары)
            var segPts = new List<List<Vector3>>();
            var segA = new List<Vector3>();
            var segB = new List<Vector3>();
            var segDir = new List<Vector3>();
            var segName = new List<string>();

            for (int i = 0; i < oldL.Length; i++)
            {
                GameObject goL = oldL[i];
                if (goL == null) continue;
                List<Vector3> ptsL; string descL;
                if (!ExtractWirePolylineWorld(goL, out ptsL, out descL) || ptsL == null || ptsL.Count < 2)
                {
                    _ksDiag.AppendLine("SEG-SKIP " + goL.name + " : меш не извлечён");
                    continue;
                }
                float polyLen = 0f;
                for (int k = 1; k < ptsL.Count; k++) polyLen += Vector3.Distance(ptsL[k - 1], ptsL[k]);
                if (polyLen < 0.3f || polyLen > 400f)
                {
                    _ksDiag.AppendLine("SEG-SKIP " + goL.name + " : длина " + polyLen.ToString("0.0") + " вне [0.3;400]");
                    continue;
                }
                Vector3 dL = ptsL[ptsL.Count - 1] - ptsL[0];
                Vector3 dhL = new Vector3(dL.x, 0f, dL.z);
                if (dhL.sqrMagnitude < 0.09f)
                {
                    _ksDiag.AppendLine("SEG-SKIP " + goL.name + " : горизонтальная длина < 0.3 м");
                    continue;
                }
                dhL.Normalize();

                Vector3 midL = (ptsL[0] + ptsL[ptsL.Count - 1]) * 0.5f;
                Vector3 offsetToCenter = Vector3.zero;
                bool paired = false;
                string lSuffix = WireIndexSuffix(goL.name);

                // Пара L<->R: провод-напарник идёт параллельно на 0.14..0.7 м в стороне и на той же
                // «станции» (середина по длине совпадает). Раньше в проверке по номеру не учитывалось
                // продольное смещение — L113 (x=19.287) мог «спариться» с R112 (x=18.945), стоящим
                // на 29 м дальше по улице. Поэтому: среди всех R выбираем минимальное поперечное
                // расстояние при |along| <= 3 м; при равенстве предпочитаем тот, у которого тот же номер.
                float bestLat = 0.7f;
                float bestScore = float.MaxValue;
                for (int r = 0; r < rMid.Count; r++)
                {
                    float dotR = Mathf.Abs(Vector3.Dot(dhL, rDir[r]));
                    if (dotR < 0.8f) continue;
                    if (Mathf.Abs(midL.y - rMid[r].y) > 0.6f) continue;
                    Vector3 diff = rMid[r] - midL; diff.y = 0f;
                    float along = Mathf.Abs(Vector3.Dot(diff, dhL));
                    if (along > 3.0f) continue;
                    Vector3 lat = diff - dhL * Vector3.Dot(diff, dhL);
                    float latDist = lat.magnitude;
                    if (latDist < 0.14f || latDist > bestLat) continue;
                    float score = latDist + (string.Equals(WireIndexSuffix(rName[r]), lSuffix, StringComparison.OrdinalIgnoreCase) ? -0.05f : 0f);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        offsetToCenter = lat * 0.5f;
                        paired = true;
                    }
                }
                // Если рядом по номеру никого нет — более широкий геометрический поиск
                if (!paired)
                {
                    float bestPairD = 2.5f;
                    for (int r = 0; r < rMid.Count; r++)
                    {
                        float dot = Mathf.Abs(Vector3.Dot(dhL, rDir[r]));
                        if (dot < 0.8f) continue;
                        if (Mathf.Abs(midL.y - rMid[r].y) > 0.6f) continue;
                        Vector3 diff = rMid[r] - midL; diff.y = 0f;
                        float along = Mathf.Abs(Vector3.Dot(diff, dhL));
                        if (along > 12f) continue;
                        Vector3 lat = diff - dhL * Vector3.Dot(diff, dhL);
                        float latDist = lat.magnitude;
                        if (latDist >= 0.14f && latDist < bestPairD)
                        {
                            bestPairD = latDist;
                            offsetToCenter = lat * 0.5f;
                            paired = true;
                        }
                    }
                }

                var shifted = new List<Vector3>(ptsL.Count);
                for (int k = 0; k < ptsL.Count; k++) shifted.Add(ptsL[k] + offsetToCenter);
                segPts.Add(shifted);
                segA.Add(shifted[0]);
                segB.Add(shifted[shifted.Count - 1]);
                segDir.Add(dhL);
                segName.Add(goL.name);

                _ksDiag.AppendLine(string.Format(
                    "SEG {0} mesh={1} | pts={2} len={3:0.0} paired={4} off=({5:0.00},{6:0.00}) A=({7:0.0},{8:0.0},{9:0.0}) B=({10:0.0},{11:0.0},{12:0.0})",
                    goL.name, descL, ptsL.Count, polyLen, paired, offsetToCenter.x, offsetToCenter.z,
                    shifted[0].x, shifted[0].y, shifted[0].z,
                    shifted[shifted.Count - 1].x, shifted[shifted.Count - 1].y, shifted[shifted.Count - 1].z));
            }

            _ksDiag.AppendLine("segments: " + segA.Count);

            // 3) Сшивка сегментов в цепочки
            int segCount = segA.Count;
            var usedSeg = new bool[segCount];
            var chainOfSeg = new int[segCount];
            for (int i = 0; i < segCount; i++) chainOfSeg[i] = -1;
            const float joinDistXZ = 1.8f;
            const float joinDistY = 0.9f;
            const float minCos = 0.86f;
            const float joinLat = 0.7f;
            const float gapDistXZ = 2.6f;
            const float gapDistY = 0.9f;
            const float gapLat = 0.9f;
            const float gapMinCos = 0.85f;
            bool lastJoinFlip = false;
            bool lastJoinInterior = false;

            // Внутренние точки каждого сегмента (для Т-стыков): у полилиний это её промежуточные
            // вершины, у прямых — точки с шагом 2 м.
            var segVerts = new List<List<Vector3>>(segCount);
            for (int i = 0; i < segCount; i++)
            {
                var vl = new List<Vector3>();
                List<Vector3> sp = segPts[i];
                if (sp.Count > 2)
                {
                    for (int k = 1; k < sp.Count - 1; k++) vl.Add(sp[k]);
                }
                else
                {
                    Vector3 sv = segB[i] - segA[i];
                    float sl = sv.magnitude;
                    if (sl > 2.5f)
                    {
                        sv /= sl;
                        for (float sd = 2f; sd < sl - 1.5f; sd += 2f) vl.Add(segA[i] + sv * sd);
                    }
                }
                segVerts.Add(vl);
            }

            System.Func<Vector3, Vector3, List<int>, int, float, float, float, float, bool, int> findNext =
                (fromPt, dir, banned, bannedIdx, maxLat, maxD, maxDY, minDot, allowUsedInterior) =>
                {
                    float best = float.MaxValue;
                    int bestJ = -1;
                    bool bestFlip = false;
                    bool bestInterior = false;
                    for (int j = 0; j < segCount; j++)
                    {
                        if (banned != null && banned.Contains(j)) continue;
                        if (usedSeg[j] && !allowUsedInterior) continue;
                        if (!usedSeg[j])
                        {
                            float dA = HorizontalDist(fromPt, segA[j]);
                            float aheadA = (segA[j].x - fromPt.x) * dir.x + (segA[j].z - fromPt.z) * dir.z;
                            if (dA <= maxD && aheadA >= -0.25f && Mathf.Abs(fromPt.y - segA[j].y) <= maxDY)
                            {
                                float latA = Mathf.Abs((segA[j].x - fromPt.x) * dir.z - (segA[j].z - fromPt.z) * dir.x);
                                float dotA = Vector3.Dot(dir, segDir[j]);
                                if (dotA >= minDot && latA <= maxLat)
                                {
                                    float scA = dA + (1f - dotA) * 2.5f;
                                    if (scA < best) { best = scA; bestJ = j; bestFlip = false; bestInterior = false; }
                                }
                            }
                            float dB = HorizontalDist(fromPt, segB[j]);
                            float aheadB = (segB[j].x - fromPt.x) * dir.x + (segB[j].z - fromPt.z) * dir.z;
                            if (dB <= maxD && aheadB >= -0.25f && Mathf.Abs(fromPt.y - segB[j].y) <= maxDY)
                            {
                                float latB = Mathf.Abs((segB[j].x - fromPt.x) * dir.z - (segB[j].z - fromPt.z) * dir.x);
                                float dotB = Vector3.Dot(dir, -segDir[j]);
                                if (dotB >= minDot && latB <= maxLat)
                                {
                                    float scB = dB + (1f - dotB) * 2.5f;
                                    if (scB < best) { best = scB; bestJ = j; bestFlip = true; bestInterior = false; }
                                }
                            }
                        }
                        if (j != bannedIdx)
                        {
                            List<Vector3> vl = segVerts[j];
                            for (int v = 0; v < vl.Count; v++)
                            {
                                Vector3 q = vl[v];
                                float dq = HorizontalDist(fromPt, q);
                                if (dq > maxD * 1.2f || Mathf.Abs(fromPt.y - segA[j].y) > maxDY) continue;
                                float aheadQ = (q.x - fromPt.x) * dir.x + (q.z - fromPt.z) * dir.z;
                                if (aheadQ < 0.15f) continue;
                                float latq = Mathf.Abs((q.x - fromPt.x) * dir.z - (q.z - fromPt.z) * dir.x);
                                float dotq = Mathf.Abs(Vector3.Dot(dir, segDir[j]));
                                if (dotq >= minDot && latq <= maxLat)
                                {
                                    float scQ = dq + (1f - dotq) * 2.5f + 0.6f;
                                    if (scQ < best) { best = scQ; bestJ = j; bestFlip = (dir.x * segDir[j].x + dir.z * segDir[j].z) < 0f; bestInterior = true; }
                                }
                            }
                        }
                    }
                    if (bestJ < 0) return -1;
                    lastJoinFlip = bestFlip;
                    lastJoinInterior = bestInterior;
                    return bestJ;
                };

            System.Func<int, Vector3, Vector3> nearestOnSeg = (j, fromPt) =>
                {
                    Vector3 pa = segA[j];
                    Vector3 pb = segB[j];
                    Vector3 ab = pb - pa;
                    float l2 = ab.x * ab.x + ab.z * ab.z;
                    float tt = l2 < 1e-6f ? 0f : Mathf.Clamp01(((fromPt.x - pa.x) * ab.x + (fromPt.z - pa.z) * ab.z) / l2);
                    return new Vector3(pa.x + ab.x * tt, Mathf.Lerp(pa.y, pb.y, tt), pa.z + ab.z * tt);
                };

            var builtNodes = new List<List<Vec3>>();
            var builtSrc = new List<string>();
            var builtJoinInfo = new List<string>();

            for (int i = 0; i < segCount; i++)
            {
                if (usedSeg[i] || chainOfSeg[i] >= 0) continue;
                usedSeg[i] = true;
                chainOfSeg[i] = builtChains;
                var chain = new List<Vector3>(segPts[i]);
                var chainSegs = new List<int> { i };
                var chainNames = new List<string> { segName[i] };
                string joinInfo = "";

                // Вперёд
                bool grew = true;
                int guardStep = 0;
                while (grew && guardStep++ < 4000)
                {
                    grew = false;
                    int curSeg = chainSegs[chainSegs.Count - 1];
                    Vector3 tip = chain[chain.Count - 1];
                    Vector3 prev = chain[chain.Count - 2];
                    Vector3 curD = tip - prev; curD.y = 0f;
                    if (curD.sqrMagnitude < 1e-4f) break;
                    curD.Normalize();

                    int j = findNext(tip, curD, chainSegs, curSeg, joinLat, joinDistXZ, joinDistY, minCos, true);
                    if (j < 0)
                    {
                        joinInfo += " FWD-END@" + tip.x.ToString("0.0") + "," + tip.z.ToString("0.0");
                        break;
                    }
                    if (lastJoinInterior)
                    {
                        Vector3 q = nearestOnSeg(j, tip);
                        if (Vector3.Distance(tip, q) >= 0.35f) chain.Add(q);
                        else chain[chain.Count - 1] = q;
                        chainNames.Add(segName[j] + "(T)");
                        joinInfo += " T-> " + segName[j];
                        break;
                    }
                    // matched at A (lastJoinFlip=false) -> attach A, far B -> order [A..B]; matched at B -> reversed
                    List<Vector3> jp = new List<Vector3>(segPts[j]);
                    if (lastJoinFlip) jp.Reverse();
                    Vector3 attachPt = jp[0];
                    joinInfo += " +" + segName[j] + "(" + Vector3.Distance(tip, attachPt).ToString("0.00") + "м)";
                    if (Vector3.Distance(tip, attachPt) >= 0.35f) chain.Add(attachPt);
                    else chain[chain.Count - 1] = attachPt;
                    for (int k = 1; k < jp.Count; k++) chain.Add(jp[k]);
                    chainSegs.Add(j);
                    chainNames.Add(segName[j]);
                    usedSeg[j] = true;
                    chainOfSeg[j] = builtChains;
                    grew = true;
                }

                // Назад
                grew = true;
                guardStep = 0;
                while (grew && guardStep++ < 4000)
                {
                    grew = false;
                    int curSeg = chainSegs[0];
                    Vector3 head = chain[0];
                    Vector3 next = chain[1];
                    Vector3 curD = head - next; curD.y = 0f;
                    if (curD.sqrMagnitude < 1e-4f) break;
                    curD.Normalize();

                    int j = findNext(head, curD, chainSegs, curSeg, joinLat, joinDistXZ, joinDistY, minCos, true);
                    if (j < 0)
                    {
                        joinInfo += " BACK-END@" + head.x.ToString("0.0") + "," + head.z.ToString("0.0");
                        break;
                    }
                    if (lastJoinInterior)
                    {
                        Vector3 q = nearestOnSeg(j, head);
                        if (Vector3.Distance(head, q) >= 0.35f) chain.Insert(0, q);
                        else chain[0] = q;
                        chainNames.Insert(0, segName[j] + "(T)");
                        joinInfo += " T<- " + segName[j];
                        break;
                    }
                    // matched at A (lastJoinFlip=false) -> attach A, far B -> order far..attach = [B..A] (reversed)
                    List<Vector3> jp = new List<Vector3>(segPts[j]);
                    if (!lastJoinFlip) jp.Reverse();
                    Vector3 attachPt = jp[jp.Count - 1];
                    joinInfo += " +" + segName[j] + "(" + Vector3.Distance(head, attachPt).ToString("0.00") + "м)";
                    if (Vector3.Distance(head, attachPt) >= 0.35f) chain.Insert(0, attachPt);
                    else chain[0] = attachPt;
                    for (int k = jp.Count - 2; k >= 0; k--) chain.Insert(0, jp[k]);
                    chainSegs.Insert(0, j);
                    chainNames.Insert(0, segName[j]);
                    usedSeg[j] = true;
                    chainOfSeg[j] = builtChains;
                    grew = true;
                }

                if (chain.Count < 2) continue;
                float chainLen = 0f;
                for (int ck = 1; ck < chain.Count; ck++) chainLen += Vector3.Distance(chain[ck - 1], chain[ck]);
                if (chainLen < 2.0f) continue;

                var nodes = new List<Vec3>(chain.Count);
                for (int k = 0; k < chain.Count; k++)
                {
                    Vector3 pt = chain[k];
                    if (nodes.Count > 0 && Vector3.Distance(nodes[nodes.Count - 1].ToUnity(), pt) < 0.4f) continue;
                    nodes.Add(Vec3.FromUnity(pt));
                }
                if (nodes.Count < 2) continue;
                if (nodes.Count >= 4 && HorizontalDist(nodes[0].ToUnity(), nodes[nodes.Count - 1].ToUnity()) < 1.6f)
                    nodes.RemoveAt(nodes.Count - 1);
                builtNodes.Add(nodes);
                builtSrc.Add(string.Join("+", chainNames.ToArray()));
                builtJoinInfo.Add(joinInfo);
                builtChains++;
            }

            // 4) Доводка разрывов между готовыми линиями
            for (int wa = 0; wa < builtNodes.Count; wa++)
            {
                List<Vec3> ca = builtNodes[wa];
                if (ca == null || ca.Count < 2) continue;
                for (int end = 0; end < 2; end++)
                {
                    Vec3 ev = end == 0 ? ca[0] : ca[ca.Count - 1];
                    Vec3 nb = end == 0 ? ca[1] : ca[ca.Count - 2];
                    Vector3 ep = ev.ToUnity();
                    Vector3 dir = ep - nb.ToUnity(); dir.y = 0f;
                    if (dir.sqrMagnitude < 1e-4f) continue;
                    dir.Normalize();
                    float bestD = gapDistXZ;
                    Vector3 bestQ = ep;
                    bool found = false;
                    int foundOn = -1;
                    for (int wb = 0; wb < builtNodes.Count; wb++)
                    {
                        if (wa == wb) continue;
                        List<Vec3> cb = builtNodes[wb];
                        if (cb == null || cb.Count < 2) continue;
                        for (int k = 0; k + 1 < cb.Count; k++)
                        {
                            Vector3 p1 = cb[k].ToUnity();
                            Vector3 p2 = cb[k + 1].ToUnity();
                            float ex = p2.x - p1.x, ez = p2.z - p1.z;
                            float l2 = ex * ex + ez * ez;
                            if (l2 < 0.04f) continue;
                            float tt = Mathf.Clamp01(((ep.x - p1.x) * ex + (ep.z - p1.z) * ez) / l2);
                            Vector3 q = new Vector3(p1.x + ex * tt, ep.y, p1.z + ez * tt);
                            if (Mathf.Abs(q.y - p1.y) > gapDistY) continue;
                            float dq = HorizontalDist(ep, q);
                            if (dq >= bestD || dq < 0.05f) continue;
                            float segL = Mathf.Sqrt(l2);
                            float sdot = Mathf.Abs((ex * dir.x + ez * dir.z) / segL);
                            float latq = Mathf.Abs((q.x - ep.x) * dir.z - (q.z - ep.z) * dir.x);
                            if (sdot >= gapMinCos && latq <= gapLat)
                            {
                                bestD = dq;
                                bestQ = q;
                                foundOn = wb;
                                found = true;
                            }
                        }
                    }
                    if (found)
                    {
                        if (end == 0) ca.Insert(0, Vec3.FromUnity(bestQ));
                        else ca.Add(Vec3.FromUnity(bestQ));
                        builtJoinInfo[wa] += " GAP->L" + (foundOn + 1) + "(" + bestD.ToString("0.00") + "м)";
                    }
                }
            }

            // 5) WirePathData
            for (int ci = 0; ci < builtNodes.Count; ci++)
            {
                List<Vec3> fnodes = builtNodes[ci];
                if (fnodes == null || fnodes.Count < 2) continue;
                bool fclosed = fnodes.Count >= 4 && HorizontalDist(fnodes[0].ToUnity(), fnodes[fnodes.Count - 1].ToUnity()) < 1.2f;
                float avgGround2 = 0f;
                int gh2 = 0;
                for (int k = 0; k < fnodes.Count; k += 3)
                {
                    RaycastHit hit;
                    Vector3 pn = fnodes[k].ToUnity();
                    if (Physics.Raycast(new Vector3(pn.x, pn.y - 0.5f, pn.z), Vector3.down, out hit, 16f))
                    {
                        avgGround2 += hit.point.y;
                        gh2++;
                    }
                }
                float fgY = gh2 > 0 ? (avgGround2 / gh2) : (fnodes[0].y - 3.44f);
                float lineLen = 0f;
                for (int k = 1; k < fnodes.Count; k++) lineLen += Vector3.Distance(fnodes[k - 1].ToUnity(), fnodes[k].ToUnity());
                made.Add(new WirePathData
                {
                    id = SceneId.New("wire"),
                    name = "КС Старый город " + (made.Count + 1),
                    nodes = fnodes,
                    closedLoop = fclosed,
                    wireSpacing = 0.34f,
                    wireThickness = 0.022f,
                    segmentOverlap = 0.03f,
                    autoPoles = true,
                    poleSpacing = 32f,
                    poleOffset = 4.60f,
                    poleSide = 1,
                    poleGroundY = fgY,
                    shareNearbyPoles = true,
                    sharePoleRadius = 6f
                });
                _ksDiag.AppendLine(string.Format(
                    "LINE {0} nodes={1} len={2:0.0} closed={3} src=[{4}] joins={5}",
                    made.Count, fnodes.Count, lineLen, fclosed,
                    builtSrc.Count > ci ? builtSrc[ci] : "?",
                    builtJoinInfo.Count > ci ? builtJoinInfo[ci] : ""));
            }

            // 6) Подвешенные концы (не состыкованы ни с одной другой линией) — главный признак разрыва КС
            int dangling = 0;
            for (int wa = 0; wa < builtNodes.Count; wa++)
            {
                List<Vec3> ca = builtNodes[wa];
                if (ca == null || ca.Count < 2) continue;
                bool closedA = ca.Count >= 4 && HorizontalDist(ca[0].ToUnity(), ca[ca.Count - 1].ToUnity()) < 1.2f;
                if (closedA) continue;
                for (int end = 0; end < 2; end++)
                {
                    Vec3 ev = end == 0 ? ca[0] : ca[ca.Count - 1];
                    Vector3 ep = ev.ToUnity();
                    float best = float.MaxValue;
                    int bestLine = -1;
                    for (int wb = 0; wb < builtNodes.Count; wb++)
                    {
                        if (wa == wb) continue;
                        List<Vec3> cb = builtNodes[wb];
                        if (cb == null || cb.Count < 2) continue;
                        for (int k = 0; k + 1 < cb.Count; k++)
                        {
                            float d = DistanceXZToSegment(ep, cb[k].ToUnity(), cb[k + 1].ToUnity());
                            if (d < best) { best = d; bestLine = wb; }
                        }
                    }
                    if (best > 0.8f)
                    {
                        dangling++;
                        _ksDiag.AppendLine(string.Format(
                            "DANGLING line={0} end={1} at=({2:0.0},{3:0.0},{4:0.0}) nearestLine={5} dist={6}",
                            wa + 1, end == 0 ? "A" : "B", ep.x, ep.y, ep.z,
                            bestLine + 1, best > 1e5f ? "нет" : best.ToString("0.0")));
                    }
                }
            }
            _ksDiag.AppendLine("SUMMARY: segments=" + segA.Count + ", lines=" + builtNodes.Count + ", danglingEnds=" + dangling);
            return made;
        }

        // Диагностика КС в файл CustomScenes/<сцена>/ks_diag.txt.
        public string WriteKsDiagFile(SceneData scene, bool includeScene)
        {
            var sbText = new System.Text.StringBuilder();
            sbText.AppendLine("=== MTS SceneEditor: диагностика КС ===");
            sbText.AppendLine("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if (scene != null)
            {
                sbText.AppendLine("scene: " + scene.name + " | baseMap=" + scene.baseMap
                    + " | wireGenVersion=" + scene.wireGenVersion
                    + " | wirePaths=" + scene.wirePaths.Count
                    + " | wireSwitches=" + scene.wireSwitches.Count);
            }
            sbText.AppendLine();
            sbText.AppendLine("--- Проход конвертера v3 ---");
            sbText.Append(_ksDiag != null && _ksDiag.Length > 0
                ? _ksDiag.ToString()
                : "(пересборка КС в этой сессии ещё не выполнялась)\n");
            sbText.AppendLine();

            if (includeScene && scene != null)
            {
                sbText.AppendLine("--- Текущие линии КС в сцене ---");
                for (int i = 0; i < scene.wirePaths.Count; i++)
                {
                    WirePathData wp = scene.wirePaths[i];
                    if (wp == null || wp.nodes == null) continue;
                    float wlen = 0f;
                    for (int k = 1; k < wp.nodes.Count; k++) wlen += Vector3.Distance(wp.nodes[k - 1].ToUnity(), wp.nodes[k].ToUnity());
                    sbText.AppendLine(string.Format(
                        "WIRE {0} '{1}' nodes={2} len={3:0.0} closed={4} autoPoles={5} spacing={6:0.0} offset={7:0.0}",
                        i + 1, wp.name, wp.nodes.Count, wlen, wp.closedLoop, wp.autoPoles, wp.poleSpacing, wp.poleOffset));
                    for (int k = 0; k < wp.nodes.Count; k++)
                    {
                        Vec3 n = wp.nodes[k];
                        sbText.AppendLine(string.Format("  N{0}: {1:0.00} {2:0.00} {3:0.00}", k, n.x, n.y, n.z));
                    }
                }
                sbText.AppendLine();
            }

            sbText.AppendLine("--- Родные провода (DumpOldCityWireSource) ---");
            sbText.AppendLine(DumpOldCityWireSource());

            string text = sbText.ToString();
            string path = "";
            try
            {
                string folder = SceneStorage.GetSceneFolder(scene != null ? scene.name : "ks_diag");
                if (!System.IO.Directory.Exists(folder)) System.IO.Directory.CreateDirectory(folder);
                path = IOPath.Combine(folder, "ks_diag.txt");
                IOFile.WriteAllText(path, text, System.Text.Encoding.UTF8);
                _log("[KS-Diag] Диагностика КС записана: " + path);
            }
            catch (Exception ex)
            {
                _log("[KS-Diag] Ошибка записи файла: " + ex.Message);
            }
            return path;
        }

        private static float HorizontalDist(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private void StripNativeCity()
        {
            // Отключаем менеджеры, завязанные на геометрию _NSK 0.8
            string[] disableComps = new string[] { "SeasonSwitcher", "Vegetation", "Markers", "RotateSkybox", "NavigationLines" };
            for (int i = 0; i < disableComps.Length; i++)
            {
                Component c = FindFirstByTypeName(disableComps[i]);
                if (c is Behaviour b) b.enabled = false;
            }

            // Выключаем встроенную FreeCamera
            GameObject freeCam = GameObject.Find("FreeCamera");
            if (freeCam != null) freeCam.SetActive(false);

            // Удаляем геометрию _NSK 0.8 под Game
            GameObject gameGo = GameObject.Find("Game");
            if (gameGo != null)
            {
                var keepNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Trolls", "Routes" };
                for (int i = gameGo.transform.childCount - 1; i >= 0; i--)
                {
                    Transform ch = gameGo.transform.GetChild(i);
                    if (!keepNames.Contains(ch.name))
                    {
                        UObject.Destroy(ch.gameObject);
                    }
                }
            }

            // Очищаем старые маршруты (отвязываем и выключаем до Destroy, чтобы менеджеры не цепляли их)
            if (_routesTransform != null)
            {
                for (int i = _routesTransform.childCount - 1; i >= 0; i--)
                {
                    Transform ch = _routesTransform.GetChild(i);
                    ch.SetParent(null, false);
                    ch.gameObject.SetActive(false);
                    UObject.Destroy(ch.gameObject);
                }
            }

            // Удаляем существующие троллейбусы, оставляя SpawnerTrigger и MTS_CustomSpawnZone.
            // ВАЖНО: отвязываем от Game/Trolls СРАЗУ, иначе Switcher.UpdateTrollsList() подхватит удаляемые машины!
            if (_trollsTransform != null)
            {
                for (int i = _trollsTransform.childCount - 1; i >= 0; i--)
                {
                    Transform ch = _trollsTransform.GetChild(i);
                    if (ch.name == "SpawnerTrigger" || ch.name == "MTS_CustomSpawnZone") continue;
                    ch.SetParent(null, false);
                    ch.gameObject.SetActive(false);
                    UObject.Destroy(ch.gameObject);
                }
            }
        }

        private void CleanupRuntimeResources()
        {
            _liveEntityObjects.Clear();
            _liveGizmoMarkers.Clear();
            _livePoleObjects.Clear();
            _poleInfos.Clear();
            _spawnMarkerGo = null;
            _spawnArrowGo = null;
            if (_customRoot != null) { UObject.Destroy(_customRoot); _customRoot = null; }
            if (_gizmosRoot != null) { UObject.Destroy(_gizmosRoot); _gizmosRoot = null; }
            if (_routesTransform != null)
            {
                for (int i = _routesTransform.childCount - 1; i >= 0; i--)
                {
                    Transform rc = _routesTransform.GetChild(i);
                    rc.SetParent(null, false);
                    UObject.Destroy(rc.gameObject);
                }
            }
            for (int i = 0; i < _runtimeMeshes.Count; i++)
            {
                if (_runtimeMeshes[i] != null) UObject.Destroy(_runtimeMeshes[i]);
            }
            _runtimeMeshes.Clear();
            for (int i = 0; i < _runtimeMaterials.Count; i++)
            {
                if (_runtimeMaterials[i] != null) UObject.Destroy(_runtimeMaterials[i]);
            }
            _runtimeMaterials.Clear();
            for (int i = 0; i < _runtimeTextures.Count; i++)
            {
                if (_runtimeTextures[i] != null) UObject.Destroy(_runtimeTextures[i]);
            }
            _runtimeTextures.Clear();
        }

        private void BuildCustomWorld(SceneData scene)
        {
            _customRoot = new GameObject("MTS_CustomScene_Root");

            // 1. Земля (на карте _OldCity плоскую землю принудительно НЕ строим — там родной рельеф и дороги!)
            if (scene.ground.enabled && scene.baseMap != "_OldCity")
            {
                float safeGroundTop = scene.ground.y > -0.04f ? (scene.ground.y - 0.06f) : scene.ground.y;
                var gGo = new GameObject("Ground");
                gGo.layer = 0;
                gGo.transform.SetParent(_customRoot.transform, false);
                gGo.transform.position = new Vector3(0f, safeGroundTop - 0.05f, 0f);
                gGo.transform.localScale = new Vector3(scene.ground.sizeX, 0.1f, scene.ground.sizeZ);

                Material gMat = CreateMaterial(scene.ground.color.ToUnity(), 0.04f, null);
                string preset = string.IsNullOrEmpty(scene.ground.surfacePreset) ? "grass" : scene.ground.surfacePreset.Trim().ToLowerInvariant();
                float tile = Mathf.Max(1f, scene.ground.uvTile);
                Texture2D groundGameTex = FindGameTexture(scene.ground.gameTextureKey);
                if (groundGameTex != null)
                {
                    gMat.mainTexture = groundGameTex;
                    gMat.mainTextureScale = new Vector2(tile, tile);
                    gMat.color = Color.white;
                }
                else if (!string.IsNullOrEmpty(scene.ground.texturePath))
                {
                    string tp = SceneStorage.ResolveAssetPath(scene.name, scene.ground.texturePath);
                    Texture2D tex = ObjModelLoader.LoadTexture(tp, true);
                    if (tex != null)
                    {
                        gMat.mainTexture = tex;
                        gMat.mainTextureScale = new Vector2(tile, tile);
                        gMat.color = Color.white;
                    }
                }
                else if (preset != "none" || scene.ground.showGrid)
                {
                    string usePreset = preset == "none" ? "grid" : preset;
                    Texture2D procTex = MeshPrimitives.CreateGroundTexture(
                        usePreset, 512, scene.ground.color.ToUnity(), scene.ground.showGrid);
                    _runtimeTextures.Add(procTex);
                    gMat.mainTexture = procTex;
                    gMat.mainTextureScale = new Vector2(tile, tile);
                    gMat.color = Color.white;
                }
                MeshPrimitives.AttachMesh(gGo, _boxMesh, gMat, true);
                MeshRenderer gMr = gGo.GetComponent<MeshRenderer>();
                if (gMr != null) gMr.shadowCastingMode = ShadowCastingMode.Off;
                TagEntity(gGo, EntityKind.Ground, "ground", -1);
            }

            // 2. Полилинейные дороги
            var roadsParent = new GameObject("RoadPaths");
            roadsParent.transform.SetParent(_customRoot.transform, false);
            for (int i = 0; i < scene.roadPaths.Count; i++)
            {
                RoadPathData rp = scene.roadPaths[i];
                if (rp.points == null || rp.points.Count < 2) continue;
                List<Vector3> pts = SceneMath.ExpandRoadPath(rp);
                if (pts.Count < 2) continue;
                float roadWidth = SceneMath.RoadWidth(rp);

                var rGo = new GameObject("RoadPath_" + rp.name);
                rGo.transform.SetParent(roadsParent.transform, false);

                Mesh deck = MeshPrimitives.BuildRoadPathMesh(pts, rp.closedLoop, roadWidth, rp.thickness, rp.uvScale);
                if (deck != null)
                {
                    _runtimeMeshes.Add(deck);
                    Material rMat = CreateMaterial(rp.color.ToUnity(), 0.08f, null);
                    Texture2D roadGameTex = FindGameTexture(rp.gameTextureKey);
                    if (roadGameTex != null)
                    {
                        rMat.mainTexture = roadGameTex;
                        rMat.color = Color.white;
                    }
                    else if (!string.IsNullOrEmpty(rp.texturePath))
                    {
                        Texture2D tex = ObjModelLoader.LoadTexture(SceneStorage.ResolveAssetPath(scene.name, rp.texturePath), true);
                        if (tex != null) { rMat.mainTexture = tex; rMat.color = Color.white; }
                    }
                    var mf = rGo.AddComponent<MeshFilter>(); mf.sharedMesh = deck;
                    var mr = rGo.AddComponent<MeshRenderer>(); mr.sharedMaterial = rMat;
                    var mc = rGo.AddComponent<MeshCollider>(); mc.sharedMesh = deck; mc.convex = false;
                    TagEntity(rGo, EntityKind.RoadPath, rp.id, i);
                    _liveEntityObjects[EntityKey(EntityKind.RoadPath, rp.id)] = rGo;
                }

                if (rp.hasCurbs)
                {
                    Mesh curbs = MeshPrimitives.BuildCurbsMesh(pts, rp.closedLoop, roadWidth, rp.curbWidth, rp.curbHeight);
                    if (curbs != null)
                    {
                        _runtimeMeshes.Add(curbs);
                        var cGo = new GameObject("Curbs");
                        cGo.transform.SetParent(rGo.transform, false);
                        var mf = cGo.AddComponent<MeshFilter>(); mf.sharedMesh = curbs;
                        var mr = cGo.AddComponent<MeshRenderer>(); mr.sharedMaterial = CreateMaterial(rp.curbColor.ToUnity(), 0.05f, null);
                        var mc = cGo.AddComponent<MeshCollider>(); mc.sharedMesh = curbs; mc.convex = false;
                    }
                }

                if (rp.hasMarkings)
                {
                    // Поднимаем разметку на 3.8 см, чтобы исключить Z-fighting на большом расстоянии
                    int lanesForMarks = rp.lanes > 0 ? rp.lanes : 2;
                    Mesh marks = MeshPrimitives.BuildMarkingsMesh(pts, rp.closedLoop, 0.14f, 0.038f, 3.0f, 3.0f, lanesForMarks, roadWidth);
                    if (marks != null)
                    {
                        _runtimeMeshes.Add(marks);
                        var mGo = new GameObject("Markings");
                        mGo.transform.SetParent(rGo.transform, false);
                        var mf = mGo.AddComponent<MeshFilter>(); mf.sharedMesh = marks;
                        var mr = mGo.AddComponent<MeshRenderer>(); mr.sharedMaterial = CreateMaterial(new Color(0.92f, 0.92f, 0.88f), 0.05f, null);
                        mr.shadowCastingMode = ShadowCastingMode.Off;
                    }
                }
            }

            // 3. Отдельные дорожные плиты / рампы / перекрёстки
            var slabsParent = new GameObject("RoadSlabs");
            slabsParent.transform.SetParent(_customRoot.transform, false);
            for (int i = 0; i < scene.roadSlabs.Count; i++)
            {
                RoadSlabData rs = scene.roadSlabs[i];
                var sGo = new GameObject("RoadSlab_" + rs.name);
                sGo.transform.SetParent(slabsParent.transform, false);
                sGo.transform.position = rs.position.ToUnity();
                sGo.transform.eulerAngles = rs.rotation.ToUnity();
                sGo.transform.localScale = rs.scale.ToUnity();

                Material sMat = CreateMaterial(rs.color.ToUnity(), 0.08f, null);
                Texture2D slabGameTex = FindGameTexture(rs.gameTextureKey);
                if (slabGameTex != null)
                {
                    sMat.mainTexture = slabGameTex;
                    sMat.mainTextureScale = new Vector2(rs.uvTile, rs.uvTile);
                    sMat.color = Color.white;
                }
                else if (!string.IsNullOrEmpty(rs.texturePath))
                {
                    Texture2D tex = ObjModelLoader.LoadTexture(SceneStorage.ResolveAssetPath(scene.name, rs.texturePath), true);
                    if (tex != null)
                    {
                        sMat.mainTexture = tex;
                        sMat.mainTextureScale = new Vector2(rs.uvTile, rs.uvTile);
                        sMat.color = Color.white;
                    }
                }

                if (rs.kind == "ramp")
                {
                    var mf = sGo.AddComponent<MeshFilter>(); mf.sharedMesh = _rampMesh;
                    var mr = sGo.AddComponent<MeshRenderer>(); mr.sharedMaterial = sMat;
                    var mc = sGo.AddComponent<MeshCollider>(); mc.sharedMesh = _rampMesh; mc.convex = false;
                }
                else
                {
                    MeshPrimitives.AttachMesh(sGo, _boxMesh, sMat, true);
                }
                TagEntity(sGo, EntityKind.RoadSlab, rs.id, i);
                _liveEntityObjects[EntityKey(EntityKind.RoadSlab, rs.id)] = sGo;
            }

            // 4. Контактная сеть (WireL + WireR — точный стандарт MTS!)
            var wiresParent = new GameObject("Wires");
            wiresParent.transform.SetParent(_customRoot.transform, false);
            var wireLeftColliders = new Dictionary<string, List<MeshCollider>>(StringComparer.OrdinalIgnoreCase);
            var wireRightColliders = new Dictionary<string, List<MeshCollider>>(StringComparer.OrdinalIgnoreCase);

            Material poleConcrete = _nativePoleMat != null ? _nativePoleMat : CreateMaterial(new Color(0.58f, 0.58f, 0.56f), 0.08f, null);
            Material poleMetal = CreateMaterial(new Color(0.24f, 0.25f, 0.27f), 0.35f, null);
            Material poleInsulator = CreateMaterial(new Color(0.84f, 0.86f, 0.88f), 0.55f, null);
            var placedPoles = new List<PlacedPole>();

            for (int w = 0; w < scene.wirePaths.Count; w++)
            {
                WirePathData wp = scene.wirePaths[w];
                if (wp.nodes == null || wp.nodes.Count < 2) continue;

                var wpGo = new GameObject("WirePath_" + wp.name);
                wpGo.transform.SetParent(wiresParent.transform, false);
                var leftList = new List<MeshCollider>();
                var rightList = new List<MeshCollider>();
                wireLeftColliders[wp.id] = leftList;
                wireRightColliders[wp.id] = rightList;

                Material wMat = _nativeWireMat != null ? _nativeWireMat : CreateMaterial(wp.wireColor.ToUnity(), 0.2f, null);
                int n = wp.nodes.Count;
                int segs = wp.closedLoop ? n : n - 1;
                float halfSpace = wp.wireSpacing * 0.5f;
                // В нативной _NSK 0.8 толщина провода ~0.019 м; по умолчанию 0.022 м
                float thick = Mathf.Max(0.018f, wp.wireThickness);

                var pts = new List<Vector3>(n);
                for (int i = 0; i < n; i++) pts.Add(wp.nodes[i].ToUnity());

                float accPoleDist = 0f;
                bool hasLastPole = false;
                Vector3 lastPoleCenter = Vector3.zero;
                // «Направление» КС: сторону столбов определяем по реальным родным опорам _OldCity,
                // а не по случайному порядку сшивки цепочки — после переимпорта сторона не «сбрасывается».
                float sideSign = DetectChainSideSign(wp);
                bool bothSides = wp.poleSides >= 1;
                // Если вдоль линии уже стоят родные столбы — свои НЕ ставим по шагу, но на поворотах
                // и на концах свои опоры ставим всегда: иначе КС на изломах висит в воздухе.
                bool nativeEdgeServes = OldCityChainServedByNatives(pts) && !wp.ignoreNativePoles;
                bool useAutoPoles = wp.autoPoles && wp.poleSpacing > 4f;

                for (int i = 0; i < segs; i++)
                {
                    int j = (i + 1) % n;
                    Vector3 a = pts[i];
                    Vector3 b = pts[j];
                    Vector3 delta = b - a;
                    float len = delta.magnitude;
                    if (len < 0.15f) continue;

                    Vector3 rA = MeshPrimitives.ComputeMiterRight(pts, i, wp.closedLoop);
                    Vector3 rB = MeshPrimitives.ComputeMiterRight(pts, j, wp.closedLoop);
                    Vector3 aL = a - rA * halfSpace;
                    Vector3 bL = b - rB * halfSpace;
                    Vector3 aR = a + rA * halfSpace;
                    Vector3 bR = b + rB * halfSpace;

                    // Ограничиваем перехлёст, чтобы на углах и концах провода не торчали X-образными усами
                    float effOverlap = Mathf.Clamp(wp.segmentOverlap, 0f, 0.04f);

                    if (wp.generateLeft)
                    {
                        MeshCollider mcL = CreateWireSegment(
                            wpGo.transform, wp.name + "_L_" + i,
                            aL, bL,
                            "WireL", thick, effOverlap, wMat, wp.id, i);
                        if (mcL != null) leftList.Add(mcL);
                    }
                    if (wp.generateRight)
                    {
                        MeshCollider mcR = CreateWireSegment(
                            wpGo.transform, wp.name + "_R_" + i,
                            aR, bR,
                            "WireR", thick, effOverlap, wMat, wp.id, i);
                        if (mcR != null) rightList.Add(mcR);
                    }

                    if (!useAutoPoles) continue;

                    // Поворот (излом) линии: угол между предыдущим и текущим сегментом.
                    float turnAngle = 0f;
                    if (i > 0)
                    {
                        Vector3 prev = pts[i] - pts[i - 1];
                        if (prev.sqrMagnitude > 0.02f && delta.sqrMagnitude > 0.02f)
                            turnAngle = Vector3.Angle(prev.normalized, delta.normalized);
                    }

                    Vector3 dir = delta / len;
                    Vector3 rightSeg = Vector3.Cross(Vector3.up, dir).normalized;

                    // Опора в узле i: начало цепочки, поворот (>12°) или обычный шаг.
                    bool isCorner = turnAngle > 12f;
                    bool cornerDue = isCorner && (!hasLastPole || (a - lastPoleCenter).sqrMagnitude >= 25f);
                    if (cornerDue && nativeEdgeServes && NativePoleNear(a, 8.5f)) cornerDue = false;
                    bool stepServes = !nativeEdgeServes;
                    bool startDue = i == 0 && stepServes && (!hasLastPole || (a - lastPoleCenter).sqrMagnitude >= 4f);

                    if (startDue || cornerDue)
                    {
                        Vector3 wLs = aL;
                        Vector3 wRs = aR;
                        Vector3 wCs = (wLs + wRs) * 0.5f;
                        if (!hasLastPole || (wCs - lastPoleCenter).sqrMagnitude >= 4f)
                        {
                            PlacePoleSlot(scene, placedPoles, wp, "Pole_" + i + "_start",
                                wCs, rightSeg, sideSign, bothSides,
                                wLs, wRs, poleConcrete, poleMetal, poleInsulator, wpGo.transform);
                            hasLastPole = true;
                            lastPoleCenter = wCs;
                            accPoleDist = 0f;
                        }
                    }

                    // Опоры по шагу вдоль сегмента (только если линию не держат родные опоры)
                    if (stepServes)
                    {
                        float cur = (i == 0 || cornerDue) ? wp.poleSpacing : (wp.poleSpacing - accPoleDist);
                        int guardStep = 0;
                        while (cur <= len - 2.0f && guardStep++ < 200)
                        {
                            float t = cur / len;
                            Vector3 wireL = Vector3.Lerp(aL, bL, t);
                            Vector3 wireR = Vector3.Lerp(aR, bR, t);
                            Vector3 wireCenter = (wireL + wireR) * 0.5f;
                            if (!hasLastPole || (wireCenter - lastPoleCenter).sqrMagnitude >= 4f)
                            {
                                PlacePoleSlot(scene, placedPoles, wp, "Pole_" + i + "_" + Mathf.RoundToInt(cur),
                                    wireCenter, rightSeg, sideSign, bothSides,
                                    wireL, wireR, poleConcrete, poleMetal, poleInsulator, wpGo.transform);
                                hasLastPole = true;
                                lastPoleCenter = wireCenter;
                            }
                            cur += wp.poleSpacing;
                        }
                        accPoleDist = (accPoleDist + len) % wp.poleSpacing;
                    }
                    else
                    {
                        accPoleDist += len;
                    }

                    // Гарантированная опора на конце незамкнутого участка КС
                    if (!wp.closedLoop && i == segs - 1)
                    {
                        Vector3 wLe = bL;
                        Vector3 wRe = bR;
                        Vector3 wCe = (wLe + wRe) * 0.5f;
                        if (!hasLastPole || (wCe - lastPoleCenter).sqrMagnitude >= 4f)
                        {
                            PlacePoleSlot(scene, placedPoles, wp, "Pole_" + i + "_end",
                                wCe, rightSeg, sideSign, bothSides,
                                wLe, wRe, poleConcrete, poleMetal, poleInsulator, wpGo.transform);
                            hasLastPole = true;
                            lastPoleCenter = wCe;
                        }
                    }
                }
            }

            // 5. Стрелки КС (реальный компонент MTS Strelka + реалистичная 3D-модель СТ-5/СТ-6 + столб для стрелки!)
            var strelkiParent = new GameObject("Strelki");
            strelkiParent.transform.SetParent(_customRoot.transform, false);
            Type strelkaType = FindTypeByName("Strelka");
            var wireIdByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int w = 0; w < scene.wirePaths.Count; w++)
            {
                WirePathData wp = scene.wirePaths[w];
                if (!string.IsNullOrEmpty(wp.name) && !wireIdByName.ContainsKey(wp.name))
                    wireIdByName[wp.name] = wp.id;
            }
            Material swBodyMat = CreateMaterial(new Color(0.95f, 0.62f, 0.10f), 0.35f, null);
            Material swRailMat = CreateMaterial(new Color(0.16f, 0.17f, 0.19f), 0.45f, null);
            Material swBoxMat = CreateMaterial(new Color(0.28f, 0.30f, 0.33f), 0.35f, null);
            for (int i = 0; i < scene.wireSwitches.Count; i++)
            {
                WireSwitchData sw = scene.wireSwitches[i];
                var sGo = new GameObject("Strelka_" + sw.name);
                sGo.transform.SetParent(strelkiParent.transform, false);
                sGo.transform.position = sw.position.ToUnity();
                float visualYaw = sw.yawDeg + (sw.isBackSwitch ? 180f : 0f);
                sGo.transform.rotation = Quaternion.Euler(0f, visualYaw, 0f);

                var bc = sGo.AddComponent<BoxCollider>();
                bc.isTrigger = true;
                bc.center = new Vector3(0f, 0f, 0.15f);
                bc.size = sw.triggerSize.ToUnity();

                // Визуальная модель настоящей троллейбусной стрелки (без коллайдеров на деталях — штанги идут строго по WireL/WireR)
                var vis = new GameObject("Visual");
                vis.transform.SetParent(sGo.transform, false);
                const float hs = 0.17f; // половина шага проводов MTS (0.34 м)

                // Входная пара контактных шин (CreateLocalBeam ставит localPosition/localRotation!)
                MeshPrimitives.CreateLocalBeam("InL", new Vector3(-hs, 0f, -1.15f), new Vector3(-hs, 0f, -0.18f), 0.032f, 0.036f, swRailMat, _boxMesh, vis.transform);
                MeshPrimitives.CreateLocalBeam("InR", new Vector3(hs, 0f, -1.15f), new Vector3(hs, 0f, -0.18f), 0.032f, 0.036f, swRailMat, _boxMesh, vis.transform);

                // Выходная ЛЕВАЯ пара (с шагом 0.34 м, плавный увод влево)
                MeshPrimitives.CreateLocalBeam("OutLL", new Vector3(-hs, 0f, -0.18f), new Vector3(-0.56f - hs, 0f, 1.35f), 0.032f, 0.036f, swRailMat, _boxMesh, vis.transform);
                MeshPrimitives.CreateLocalBeam("OutLR", new Vector3(hs, 0f, -0.18f), new Vector3(-0.56f + hs, 0f, 1.35f), 0.032f, 0.036f, swRailMat, _boxMesh, vis.transform);

                // Выходная ПРАВАЯ пара (с шагом 0.34 м, плавный увод вправо)
                MeshPrimitives.CreateLocalBeam("OutRL", new Vector3(-hs, 0f, -0.18f), new Vector3(0.56f - hs, 0f, 1.35f), 0.032f, 0.036f, swRailMat, _boxMesh, vis.transform);
                MeshPrimitives.CreateLocalBeam("OutRR", new Vector3(hs, 0f, -0.18f), new Vector3(0.56f + hs, 0f, 1.35f), 0.032f, 0.036f, swRailMat, _boxMesh, vis.transform);

                // Две поперечные изолирующие траверсы, реально опирающиеся на шины через изоляторы
                MeshPrimitives.CreateLocalBeam("CrossBar_Rear", new Vector3(-0.34f, 0.10f, -0.68f), new Vector3(0.34f, 0.10f, -0.68f), 0.05f, 0.05f, poleMetal, _boxMesh, vis.transform);
                MeshPrimitives.CreateLocalBeam("CrossBar_Front", new Vector3(-0.78f, 0.10f, 0.85f), new Vector3(0.78f, 0.10f, 0.85f), 0.05f, 0.05f, poleMetal, _boxMesh, vis.transform);

                // Стойки-изоляторы от поперечин прямо вниз к каждой шине (0 зазора!)
                float[] rearX = new float[] { -hs, hs };
                for (int ri = 0; ri < rearX.Length; ri++)
                {
                    MeshPrimitives.CreateLocalBeam("InsR_" + ri, new Vector3(rearX[ri], 0.10f, -0.68f), new Vector3(rearX[ri], 0.01f, -0.68f), 0.024f, 0.024f, poleInsulator, _boxMesh, vis.transform);
                }
                float[] frontX = new float[] { -0.62f, -0.28f, 0.28f, 0.62f };
                for (int fi = 0; fi < frontX.Length; fi++)
                {
                    MeshPrimitives.CreateLocalBeam("InsF_" + fi, new Vector3(frontX[fi], 0.10f, 0.85f), new Vector3(frontX[fi], 0.01f, 0.85f), 0.024f, 0.024f, poleInsulator, _boxMesh, vis.transform);
                }

                // Компактный корпус электропривода и крышка-индикатор
                var housing = new GameObject("SwitchBox");
                housing.transform.SetParent(vis.transform, false);
                housing.transform.localPosition = new Vector3(0f, 0.16f, 0.08f);
                housing.transform.localScale = new Vector3(0.30f, 0.12f, 0.48f);
                MeshPrimitives.AttachMesh(housing, _boxMesh, swBoxMat, false);

                var cap = new GameObject("SwitchCap");
                cap.transform.SetParent(vis.transform, false);
                cap.transform.localPosition = new Vector3(0f, 0.235f, 0.08f);
                cap.transform.localScale = new Vector3(0.24f, 0.03f, 0.40f);
                MeshPrimitives.AttachMesh(cap, _boxMesh, swBodyMat, false);

                // Острый V-образный указатель направления (передаётся в Strelka.arrow)
                var arrowGo = new GameObject("Arrow");
                arrowGo.transform.SetParent(vis.transform, false);
                arrowGo.transform.localPosition = new Vector3(0f, 0.34f, 0.10f);
                MeshPrimitives.CreateLocalBeam("ArrowStem", new Vector3(0f, 0f, -0.28f), new Vector3(0f, 0f, 0.24f), 0.055f, 0.045f, swBodyMat, _boxMesh, arrowGo.transform);
                MeshPrimitives.CreateLocalBeam("ArrowWingL", new Vector3(0f, 0f, 0.24f), new Vector3(-0.18f, 0f, 0.02f), 0.055f, 0.045f, swBodyMat, _boxMesh, arrowGo.transform);
                MeshPrimitives.CreateLocalBeam("ArrowWingR", new Vector3(0f, 0f, 0.24f), new Vector3(0.18f, 0f, 0.02f), 0.055f, 0.045f, swBodyMat, _boxMesh, arrowGo.transform);

                // Усиленный столб для стрелки (поддерживает обе поперечины)
                if (sw.hasPole)
                {
                    float sSide = sw.poleSide >= 0 ? 1f : -1f;
                    float sOff = Mathf.Max(2.2f, sw.poleOffset);
                    Vector3 swPos = sGo.transform.position;
                    Vector3 swRight = sGo.transform.right;
                    Vector3 poleBase = new Vector3(
                        swPos.x + swRight.x * sOff * sSide,
                        sw.poleGroundY,
                        swPos.z + swRight.z * sOff * sSide);
                    poleBase = ResolvePoleBase(poleBase, swPos, swPos.y, poleBase.y);
                    Vector3 barRearW = sGo.transform.TransformPoint(new Vector3(0f, 0.10f, -0.68f));
                    Vector3 barFrontW = sGo.transform.TransformPoint(new Vector3(0f, 0.10f, 0.85f));
                    MeshPrimitives.CreateSwitchPole(
                        "SwitchPole_" + sw.name, poleBase, barRearW, barFrontW,
                        poleConcrete, poleMetal, poleInsulator, _boxMesh, _cylinderMesh, strelkiParent.transform);
                }

                int toLCount = 0;
                int toRCount = 0;
                if (strelkaType != null)
                {
                    Component comp = sGo.AddComponent(strelkaType);
                    List<MeshCollider> toL = CollectSwitchColliders(sw.toLeftWirePathId, wireLeftColliders, wireRightColliders, wireIdByName);
                    List<MeshCollider> toR = CollectSwitchColliders(sw.toRightWirePathId, wireLeftColliders, wireRightColliders, wireIdByName);
                    toLCount = toL.Count;
                    toRCount = toR.Count;
                    SetMemberValue(comp, "toLeft", toL.ToArray());
                    SetMemberValue(comp, "toRight", toR.ToArray());
                    SetMemberValue(comp, "routesToLeft", SplitCsv(sw.routesToLeft));
                    SetMemberValue(comp, "routesToRight", SplitCsv(sw.routesToRight));
                    SetMemberValue(comp, "color", new Color(1f, 0.72f, 0.12f, 0.9f));
                    SetMemberValue(comp, "arrow", arrowGo.transform);
                    if (_nativeStrelkaClip != null) SetMemberValue(comp, "clip", _nativeStrelkaClip);
                    var aud = sGo.AddComponent<AudioSource>();
                    aud.playOnAwake = false;
                    aud.spatialBlend = 1f;
                    aud.bypassEffects = true;
                }
                _log(string.Format("[Strelka] '{0}': toLeft={1}, toRight={2}, pole={3}, back={4}",
                    sw.name, toLCount, toRCount, sw.hasPole, sw.isBackSwitch));
                TagEntity(sGo, EntityKind.WireSwitch, sw.id, i);
                _liveEntityObjects[EntityKey(EntityKind.WireSwitch, sw.id)] = sGo;
            }

            // 6. Постройки / пропсы / .obj модели
            var objParent = new GameObject("Objects");
            objParent.transform.SetParent(_customRoot.transform, false);
            for (int i = 0; i < scene.objects.Count; i++)
            {
                BuildSceneObject(scene, scene.objects[i], i, objParent.transform, poleConcrete, poleMetal);
            }

            // 7. Остановки
            var stopsParent = new GameObject("Stops");
            stopsParent.transform.SetParent(_customRoot.transform, false);
            for (int i = 0; i < scene.stops.Count; i++)
            {
                BuildStopVisual(scene.stops[i], i, stopsParent.transform);
            }

            // 8. Маршруты (настоящие MTS Path + Waypoint[])
            Type pathType = FindTypeByName("Path");
            Type wpType = FindTypeByName("Waypoint");
            if (_routesTransform != null && pathType != null && wpType != null)
            {
                for (int r = 0; r < scene.routes.Count; r++)
                {
                    RouteData rd = scene.routes[r];
                    if (rd.points == null || rd.points.Count < 2) continue;
                    var rGo = new GameObject(string.IsNullOrEmpty(rd.name) ? ("Route_" + r) : rd.name);
                    rGo.transform.SetParent(_routesTransform, false);

                    Array wpArray = Array.CreateInstance(wpType, rd.points.Count);
                    for (int p = 0; p < rd.points.Count; p++)
                    {
                        var wpGo = new GameObject("WP (" + p + ")");
                        wpGo.transform.SetParent(rGo.transform, false);
                        wpGo.transform.position = rd.points[p].ToUnity();
                        Component wpComp = wpGo.AddComponent(wpType);
                        SetMemberValue(wpComp, "_transform", wpGo.transform);
                        wpArray.SetValue(wpComp, p);
                    }
                    Component pathComp = rGo.AddComponent(pathType);
                    SetMemberValue(pathComp, "waypoints", wpArray);
                    SetMemberValue(pathComp, "connectWaypoints", rd.closedLoop);
                }
            }

            // 9. Перемещаем MTS_CustomSpawnZone и SpawnerTrigger к точке спавна
            UpdateSpawnZoneAndTrigger(scene.spawn);
        }

        private void UpdateSpawnZoneAndTrigger(SpawnData spawn)
        {
            if (spawn == null) return;
            UpdateSpawnZoneAndTrigger(spawn.position.ToUnity(), spawn.yawDeg, spawn.spawnHeightOffset);
        }

        private void UpdateSpawnZoneAndTrigger(Vector3 pos, float yawDeg, float heightOffset)
        {
            if (_trollsTransform == null) return;

            if (_customSpawnZone == null)
            {
                Transform existing = _trollsTransform.Find("MTS_CustomSpawnZone");
                if (existing != null)
                {
                    _customSpawnZone = existing;
                }
                else
                {
                    GameObject sz = new GameObject("MTS_CustomSpawnZone");
                    sz.transform.SetParent(_trollsTransform, false);
                    _customSpawnZone = sz.transform;
                }
            }

            _customSpawnZone.position = pos + Vector3.up * heightOffset;
            _customSpawnZone.rotation = SceneMath.SpawnRotationFromYaw(yawDeg);

            Transform trig = _trollsTransform.Find("SpawnerTrigger");
            if (trig != null)
            {
                if (ActiveSceneData != null && ActiveSceneData.baseMap == "_OldCity" && _hasOldCityNativeTrig)
                {
                    trig.position = _oldCityNativeTrigPos;
                    trig.rotation = _oldCityNativeTrigRot;
                }
                else
                {
                    trig.position = pos + Vector3.up * 0.5f;
                    trig.rotation = Quaternion.Euler(0f, yawDeg, 0f);
                }
            }

            for (int s = 0; s < _allSpawnerRemovers.Count; s++)
            {
                Component sr = _allSpawnerRemovers[s];
                if (sr == null) continue;
                try { SetMemberValue(sr, "spawnZone", _customSpawnZone); } catch { }
                if (_switcherComp != null) { try { SetMemberValue(sr, "switcher", _switcherComp); } catch { } }
                if (_speedometersComp != null) { try { SetMemberValue(sr, "speedometers", _speedometersComp); } catch { } }
            }
        }

        // Пере-привязывает кнопки «Удалить» окна SpawnerRemover (Remove) к нашему безопасному обработчику,
        // потому что штатный RemoveTroll() в игре падает после первого же удаления (SwitchBack с пустым списком).
        // Вызывается при входе в игровой режим и при открытии окна SpawnerRemover.
        public void PatchSpawnerRemoveButtons()
        {
            if (!IsInCustomScene) return;
            List<Component> spawners = FindAllByTypeName("SpawnerRemover");
            Type buttonType = FindTypeByName("UnityEngine.UI.Button");
            if (buttonType == null) buttonType = FindTypeByName("Button");
            if (buttonType == null) { _log("[Spawner] Тип Button не найден."); return; }
            int patched = 0;
            for (int s = 0; s < spawners.Count; s++)
            {
                Component sr = spawners[s];
                if (sr == null) continue;
                Component[] btns = sr.transform.GetComponentsInChildren(buttonType, true) as Component[];
                if (btns == null) continue;
                for (int b = 0; b < btns.Length; b++)
                {
                    Component btn = btns[b];
                    if (btn == null) continue;
                    string nm = btn.name.ToLowerInvariant();
                    if (nm != "remove") continue;
                    if (_spawnerRemoveButtons.Contains(btn)) continue;
                    _spawnerRemoveButtons.Add(btn);
                    object onClick = GetMemberValue<object>(btn, "onClick");
                    if (onClick == null) continue;
                    try
                    {
                        InvokeMethod(onClick, "RemoveAllListeners");
                        AddRuntimeClick(onClick, sr);
                        patched++;
                    }
                    catch (Exception ex) { _log("[Spawner] onClick: " + ex.Message); }
                }
            }
            _log("[Spawner] Переназначены кнопки Remove: " + patched);
        }

        // Добавляет runtime-обработчик в onClick кнопки через рефлексию (UnityAction — из CoreModule,
        // сама кнопка — из UnityEngine.UI, ссылку на который проект не подключает).
        private void AddRuntimeClick(object onClick, Component spawner)
        {
            if (onClick == null) return;
            MethodInfo addListener = null;
            MethodInfo[] ms = onClick.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < ms.Length; i++)
            {
                if (ms[i].Name != "AddListener") continue;
                ParameterInfo[] ps = ms[i].GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(UnityEngine.Events.UnityAction))
                {
                    addListener = ms[i];
                    break;
                }
            }
            if (addListener == null) return;
            UnityEngine.Events.UnityAction action = delegate { SafeRemoveCurrentTrolleybus(spawner); };
            addListener.Invoke(onClick, new object[] { action });
        }

        // Безопасное удаление текущего троллейбуса из окна SpawnerRemover (без SwitchBack с пустым списком).
        private void SafeRemoveCurrentTrolleybus(Component spawner)
        {
            if (spawner == null) return;
            try
            {
                // Определяем удаляемый троллейбус так же, как штатный RemoveTroll():
                // prefabToSpawn.spawnedObject, иначе текущий из switcher.
                GameObject target = GetMemberValue<GameObject>(spawner, "spawnedObject");
                Component switcher = GetMemberValue<Component>(spawner, "switcher");
                if (switcher == null) switcher = _switcherComp;

                Component victimComp = null;
                GameObject victimRoot = null;

                if (target != null)
                {
                    victimRoot = target;
                    victimComp = GetComponentInChildrenByTypeName(target, "Trolleybus");
                }
                if (victimComp == null && switcher != null)
                {
                    // Берём текущий из Switcher.trolls[currentTroll]
                    Array trolls = GetMemberValue<Array>(switcher, "trolls");
                    int cur = GetMemberValue<int>(switcher, "currentTroll");
                    if (trolls != null && cur >= 0 && cur < trolls.Length)
                    {
                        victimComp = trolls.GetValue(cur) as Component;
                        if (victimComp != null) victimRoot = victimComp.gameObject;
                    }
                }

                if (victimRoot == null) { _log("[Spawner] Удаление: троллейбус не найден."); return; }

                // Убираем из всех списков ДО Destroy, чтобы Switch/UpdateTrollsList не споткнулись об убитый объект.
                RemoveFromSwitcherTrolls(switcher, victimComp, victimRoot);
                ClearSpawnerRefs(spawner, victimRoot);

                UObject.Destroy(victimRoot);

                // Чистим осиротевшие ссылки у всех Switcher/Speedometer'ов и пересобираем список.
                if (_switcherComp != null && !ReferenceEquals(_switcherComp, switcher))
                    CleanupSwitcherAfterRemoval(_switcherComp);
                CleanupSwitcherAfterRemoval(switcher);
                if (_speedometersComp != null)
                {
                    try { InvokeMethod(_speedometersComp, "SwitchSpeedometer"); } catch { }
                }
                // Если удалили наш PlayerTroll — выбираем другой троллейбус, если он есть
                if (victimRoot == PlayerTrollRoot)
                {
                    PlayerTrollRoot = null;
                    PlayerTrollComp = null;
                    RepairTrollsAndSwitcher(true);
                }
                _log("[Spawner] Удалён троллейбус: " + victimRoot.name);
            }
            catch (Exception ex)
            {
                _log("[Spawner] SafeRemoveCurrentTrolleybus: " + ex.Message);
            }
        }

        private static Component GetComponentInChildrenByTypeName(GameObject root, string typeName)
        {
            if (root == null) return null;
            Type t = FindTypeByName(typeName);
            if (t == null) return null;
            return root.GetComponentInChildren(t, true);
        }

        private void RemoveFromSwitcherTrolls(Component switcher, Component victimComp, GameObject victimRoot)
        {
            if (switcher == null) return;
            try
            {
                // Поле Switcher.trolls — массив (Trolleybus[]): RemoveAt не работает, пересобираем массив.
                Array arr = GetMemberValue<Array>(switcher, "trolls");
                if (arr == null) return;
                Type elem = arr.GetType().GetElementType();
                var keep = new List<object>();
                for (int i = 0; i < arr.Length; i++)
                {
                    object item = arr.GetValue(i);
                    Component c = item as Component;
                    bool same = ReferenceEquals(item, victimComp)
                        || (c != null && c.gameObject == victimRoot)
                        || ReferenceEquals(item, victimRoot);
                    if (!same && item != null) keep.Add(item);
                }
                if (elem != null)
                {
                    Array rebuilt = Array.CreateInstance(elem, keep.Count);
                    for (int i = 0; i < keep.Count; i++) rebuilt.SetValue(keep[i], i);
                    SetMemberValue(switcher, "trolls", rebuilt);
                }
                int cur = GetMemberValue<int>(switcher, "currentTroll");
                int newCur = keep.Count == 0 ? 0 : Mathf.Max(0, Mathf.Min(cur, keep.Count - 1));
                SetMemberValue(switcher, "currentTroll", newCur);
            }
            catch (Exception ex)
            {
                _log("[Spawner] RemoveFromSwitcherTrolls: " + ex.Message);
            }
        }

        private void ClearSpawnerRefs(Component spawner, GameObject victimRoot)
        {
            if (spawner == null) return;
            try
            {
                GameObject spawned = GetMemberValue<GameObject>(spawner, "spawnedObject");
                if (spawned != null && spawned == victimRoot)
                    SetMemberValue(spawner, "spawnedObject", null);
            }
            catch { }
        }

        private void CleanupSwitcherAfterRemoval(Component switcher)
        {
            if (switcher == null) return;
            try
            {
                Array trolls = GetMemberValue<Array>(switcher, "trolls");
                if (trolls != null)
                {
                    // Уже должны быть удалены в RemoveFromSwitcherTrolls, но если это другой экземпляр — воспользуемся UpdateTrollsList.
                }
                InvokeMethod(switcher, "UpdateTrollsList");
                Array after = GetMemberValue<Array>(switcher, "trolls");
                int cur = GetMemberValue<int>(switcher, "currentTroll");
                int len = after != null ? after.Length : 0;
                if (len > 0 && (cur < 0 || cur >= len)) SetMemberValue(switcher, "currentTroll", 0);
                // activeControl остаётся только у текущего
                for (int i = 0; i < len; i++)
                {
                    Component tc = after.GetValue(i) as Component;
                    if (tc == null) continue;
                    SetMemberValue(tc, "activeControl", !IsEditMode && i == cur);
                }
            }
            catch (Exception ex)
            {
                _log("[Spawner] CleanupSwitcherAfterRemoval: " + ex.Message);
            }
        }

        private void SyncNativeManagersWithPlayerTroll()
        {
            if (ActiveSceneData != null)
            {
                UpdateSpawnZoneAndTrigger(ActiveSceneData.spawn);
            }
            RepairTrollsAndSwitcher(true);
        }

        // Вызывается из Update() — срабатывает только при изменении количества ТС под Game/Trolls или MTS_CustomSpawnZone
        public void PollTrollsChanged()
        {
            if (!IsInCustomScene || _trollsTransform == null) return;
            int sig = _trollsTransform.childCount * 100 + (_customSpawnZone != null ? _customSpawnZone.childCount : 0);
            if (sig != _lastTrollsSig)
            {
                _lastTrollsSig = sig;
                RepairTrollsAndSwitcher(false);
            }
        }

        public void RepairTrollsAndSwitcher(bool preferPlayerRef)
        {
            if (_trollsTransform == null) return;

            // Если игровой SpawnerRemover заспавнил ТС внутрь MTS_CustomSpawnZone — переносим прямо под Game/Trolls
            if (_customSpawnZone != null && _customSpawnZone.childCount > 0)
            {
                for (int i = _customSpawnZone.childCount - 1; i >= 0; i--)
                {
                    Transform ch = _customSpawnZone.GetChild(i);
                    ch.SetParent(_trollsTransform, true);
                }
            }

            Type trollType = FindTypeByName("Trolleybus");
            if (trollType == null) return;

            Component[] allTrolls = _trollsTransform.GetComponentsInChildren(trollType, true);
            for (int i = 0; i < allTrolls.Length; i++)
            {
                Component tc = allTrolls[i];
                if (tc == null) continue;
                GameObject rootGo = FindVehicleRootUnderTrolls(tc.transform);
                if (rootGo != null)
                {
                    // Критический фикс для SpawnerRemover.RemoveTroll() (особенно для ЮМЗ-Т2 / T2):
                    // гарантируем, что thisTrollPrefab указывает на живой объект в сцене, а не на null или asset префаба!
                    SetMemberValue(tc, "thisTrollPrefab", rootGo);
                }
            }

            if (_switcherComp != null)
            {
                try
                {
                    SetMemberValue(_switcherComp, "canSwitch", true);
                    SetMemberValue(_switcherComp, "_canSwitch", true);
                    InvokeMethod(_switcherComp, "UpdateTrollsList");

                    Array trolls = GetMemberValue<Array>(_switcherComp, "trolls");
                    int len = trolls != null ? trolls.Length : 0;
                    if (len > 0)
                    {
                        int cur = GetMemberValue<int>(_switcherComp, "currentTroll");
                        if (preferPlayerRef && PlayerTrollComp != null)
                        {
                            for (int i = 0; i < len; i++)
                            {
                                if (ReferenceEquals(trolls.GetValue(i), PlayerTrollComp))
                                {
                                    cur = i;
                                    break;
                                }
                            }
                        }
                        if (cur < 0 || cur >= len) cur = 0;
                        SetMemberValue(_switcherComp, "currentTroll", cur);

                        // Гарантируем, что activeControl = true ровно у ОДНОГО троллейбуса (и выкл у всех в EditMode)
                        for (int i = 0; i < len; i++)
                        {
                            Component tc = trolls.GetValue(i) as Component;
                            if (tc == null) continue;
                            bool isActive = !IsEditMode && (i == cur);
                            SetMemberValue(tc, "activeControl", isActive);
                            if (isActive)
                            {
                                SetMemberValue(tc, "AI", false);
                                SetMemberValue(tc, "isOn", true);
                                PlayerTrollComp = tc;
                                PlayerTrollRoot = FindVehicleRootUnderTrolls(tc.transform);
                            }
                        }
                    }
                    else
                    {
                        PlayerTrollComp = null;
                        PlayerTrollRoot = null;
                    }
                }
                catch (Exception ex)
                {
                    _log("[Sync] Switcher ошибка: " + ex.Message);
                }
            }

            if (_speedometersComp != null)
            {
                try { InvokeMethod(_speedometersComp, "SwitchSpeedometer"); } catch { }
            }

            if (IsEditMode)
            {
                SetAllVehiclesDriveEnabled(false);
            }
            _lastTrollsSig = _trollsTransform.childCount * 100 + (_customSpawnZone != null ? _customSpawnZone.childCount : 0);
        }

        // Полное включение/выключение управления, физики, ввода и скриптов на ВСЕХ ТС под Game/Trolls
        private void SetAllVehiclesDriveEnabled(bool driveEnabled)
        {
            if (_trollsTransform == null) return;
            Type trollType = FindTypeByName("Trolleybus");
            Type trollShtangiType = FindTypeByName("TrollShtangi");
            Type shtangaType = FindTypeByName("Shtanga");

            if (trollType != null)
            {
                Component[] trolls = _trollsTransform.GetComponentsInChildren(trollType, true);
                for (int i = 0; i < trolls.Length; i++)
                {
                    Component tc = trolls[i];
                    if (tc == null) continue;
                    if (!driveEnabled)
                    {
                        try { SetMemberValue(tc, "activeControl", false); } catch { }
                        try { SetMemberValue(tc, "AI", false); } catch { }
                        try { SetMemberValue(tc, "motorInput", 0f); } catch { }
                        try { SetMemberValue(tc, "steeringInput", 0f); } catch { }
                        try { SetMemberValue(tc, "isBraking", true); } catch { }
                    }
                    if (tc is Behaviour tb) tb.enabled = driveEnabled;
                    GameObject rootGo = FindVehicleRootUnderTrolls(tc.transform);
                    if (rootGo != null)
                    {
                        SetRigidbodiesKinematic(rootGo, !driveEnabled);
                        if (!driveEnabled)
                        {
                            ZeroRigidbodies(rootGo);
                            DisableAllCamerasInside(rootGo);
                        }
                    }
                }
            }
            if (trollShtangiType != null)
            {
                Component[] ts = _trollsTransform.GetComponentsInChildren(trollShtangiType, true);
                for (int i = 0; i < ts.Length; i++)
                {
                    if (ts[i] is Behaviour tsb) tsb.enabled = driveEnabled;
                }
            }
            if (shtangaType != null)
            {
                Component[] shtangas = _trollsTransform.GetComponentsInChildren(shtangaType, true);
                for (int i = 0; i < shtangas.Length; i++)
                {
                    if (shtangas[i] is Behaviour sb) sb.enabled = driveEnabled;
                }
            }
            // Отключаем SimpleInput в режиме редактора, чтобы клавиши движения камеры/дверей не улетали в ТС
            List<Component> simpleInputs = FindAllByTypeName("SimpleInput");
            for (int i = 0; i < simpleInputs.Count; i++)
            {
                if (simpleInputs[i] is Behaviour sib) sib.enabled = driveEnabled;
            }
        }

        private GameObject FindVehicleRootUnderTrolls(Transform t)
        {
            if (t == null || _trollsTransform == null) return t != null ? t.gameObject : null;
            Transform cur = t;
            while (cur.parent != null && cur.parent != _trollsTransform && cur.parent != _customSpawnZone)
            {
                cur = cur.parent;
            }
            return cur.gameObject;
        }

        public void SwitchTrolleybus(int delta)
        {
            if (_switcherComp == null || _trollsTransform == null) return;
            RepairTrollsAndSwitcher(false);
            Array trolls = GetMemberValue<Array>(_switcherComp, "trolls");
            if (trolls == null || trolls.Length == 0) { LastStatus = "На сцене нет троллейбусов."; return; }
            if (trolls.Length == 1) { LastStatus = "На сцене только 1 троллейбус — добавьте второй через Spawner."; return; }

            int cur = GetMemberValue<int>(_switcherComp, "currentTroll");
            int next = (cur + delta) % trolls.Length;
            if (next < 0) next += trolls.Length;

            SetMemberValue(_switcherComp, "currentTroll", next);
            for (int i = 0; i < trolls.Length; i++)
            {
                Component tc = trolls.GetValue(i) as Component;
                if (tc == null) continue;
                bool active = !IsEditMode && i == next;
                SetMemberValue(tc, "activeControl", active);
                if (active)
                {
                    SetMemberValue(tc, "AI", false);
                    SetMemberValue(tc, "isOn", true);
                    PlayerTrollComp = tc;
                    PlayerTrollRoot = FindVehicleRootUnderTrolls(tc.transform);
                    EnablePrimaryTrollCamera(PlayerTrollRoot, PlayerTrollComp);
                }
                else
                {
                    GameObject otherRoot = FindVehicleRootUnderTrolls(tc.transform);
                    if (otherRoot != null) DisableAllCamerasInside(otherRoot);
                }
            }
            if (_speedometersComp != null)
            {
                try { InvokeMethod(_speedometersComp, "SwitchSpeedometer"); } catch { }
            }
            LastStatus = "Активен троллейбус [" + (next + 1) + "/" + trolls.Length + "]: " + (PlayerTrollRoot != null ? PlayerTrollRoot.name : "?");
            _log("[Switch] " + LastStatus);
        }

        public void RemoveCurrentTrolleybus()
        {
            if (_trollsTransform == null) { LastStatus = "Контейнер ТС не найден."; return; }
            RepairTrollsAndSwitcher(false);

            GameObject rootGo = null;
            string removedName = "?";

            if (_switcherComp != null)
            {
                Array trolls = GetMemberValue<Array>(_switcherComp, "trolls");
                if (trolls != null && trolls.Length > 0)
                {
                    int cur = GetMemberValue<int>(_switcherComp, "currentTroll");
                    if (cur < 0 || cur >= trolls.Length) cur = 0;
                    Component targetComp = trolls.GetValue(cur) as Component;
                    if (targetComp != null)
                    {
                        rootGo = FindVehicleRootUnderTrolls(targetComp.transform);
                        removedName = rootGo != null ? rootGo.name : targetComp.name;
                    }
                }
            }

            if (rootGo == null && PlayerTrollRoot != null)
            {
                rootGo = PlayerTrollRoot;
                removedName = rootGo.name;
            }
            if (rootGo == null)
            {
                Type trollType = FindTypeByName("Trolleybus");
                if (trollType != null)
                {
                    Component[] any = _trollsTransform.GetComponentsInChildren(trollType, true);
                    if (any != null && any.Length > 0 && any[0] != null)
                    {
                        rootGo = FindVehicleRootUnderTrolls(any[0].transform);
                        removedName = rootGo != null ? rootGo.name : any[0].name;
                    }
                }
            }

            if (rootGo == null) { LastStatus = "Нет троллейбусов для удаления."; return; }

            rootGo.transform.SetParent(null, false);
            rootGo.SetActive(false);
            UObject.Destroy(rootGo);
            PlayerTrollComp = null;
            PlayerTrollRoot = null;
            RepairTrollsAndSwitcher(false);
            if (!IsEditMode && PlayerTrollRoot != null)
            {
                EnablePrimaryTrollCamera(PlayerTrollRoot, PlayerTrollComp);
            }
            LastStatus = "Удалён троллейбус: " + removedName;
            _log("[Remove] " + LastStatus);
        }

        public void RemoveAllTrolleybuses()
        {
            if (_trollsTransform == null) return;
            Type trollType = FindTypeByName("Trolleybus");
            if (trollType == null) return;
            Component[] all = _trollsTransform.GetComponentsInChildren(trollType, true);
            int removed = 0;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                GameObject rootGo = FindVehicleRootUnderTrolls(all[i].transform);
                if (rootGo != null)
                {
                    rootGo.transform.SetParent(null, false);
                    rootGo.SetActive(false);
                    UObject.Destroy(rootGo);
                    removed++;
                }
            }
            PlayerTrollComp = null;
            PlayerTrollRoot = null;
            RepairTrollsAndSwitcher(false);
            LastStatus = "Удалено троллейбусов: " + removed;
            _log("[RemoveAll] " + LastStatus);
        }

        public string GetTrolleybusSummary()
        {
            if (_switcherComp == null) return "Switcher н/д";
            Array trolls = GetMemberValue<Array>(_switcherComp, "trolls");
            int len = trolls != null ? trolls.Length : 0;
            if (len == 0) return "0 шт.";
            int cur = GetMemberValue<int>(_switcherComp, "currentTroll");
            if (cur < 0 || cur >= len) cur = 0;
            Component tc = trolls.GetValue(cur) as Component;
            string nm = tc != null ? tc.name : "?";
            return (cur + 1) + "/" + len + " (" + nm + ")";
        }

        private MeshCollider CreateWireSegment(
            Transform parent, string name, Vector3 a, Vector3 b,
            string wireTag, float thick, float overlap, Material mat, string ownerId, int index)
        {
            Vector3 delta = b - a;
            float len = delta.magnitude;
            if (len < 0.08f) return null;

            Vector3 dir = delta / len;
            var go = new GameObject(name);
            go.layer = 0; // Default — как в _NSK 0.8
            go.tag = wireTag; // "WireL" или "WireR" — проверяется Shtanga.FixedUpdate()
            go.transform.SetParent(parent, false);
            go.transform.position = (a + b) * 0.5f;
            go.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
            go.transform.localScale = new Vector3(thick, thick, len + overlap);

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _boxMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;

            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = _boxMesh;
            mc.convex = true; // Обязательно для Collider.ClosestPoint в Shtanga!
            mc.isTrigger = false;

            TagEntity(go, EntityKind.WirePath, ownerId, index);
            return mc;
        }

        private void BuildSceneObject(SceneData scene, SceneObjectData obj, int index, Transform parent, Material poleConcrete, Material poleDark)
        {
            var go = new GameObject("Obj_" + obj.name);
            go.layer = 0;
            go.transform.SetParent(parent, false);
            go.transform.position = obj.position.ToUnity();
            go.transform.eulerAngles = obj.rotation.ToUnity();
            go.transform.localScale = obj.scale.ToUnity();
            _liveEntityObjects[EntityKey(EntityKind.SceneObject, obj.id)] = go;

            if (obj.kind == "native")
            {
                NativeTemplateInfo tpl;
                if (!string.IsNullOrEmpty(obj.modelPath) && _nativeProps.TryGetValue(obj.modelPath, out tpl) && tpl.templateGo != null)
                {
                    GameObject inst = UObject.Instantiate(tpl.templateGo, go.transform, false);
                    inst.name = tpl.key;
                    inst.transform.localPosition = Vector3.zero;
                    inst.transform.localRotation = Quaternion.identity;
                    inst.transform.localScale = Vector3.one;
                    inst.SetActive(true);

                    string nCol = string.IsNullOrEmpty(obj.colliderMode) ? "auto" : obj.colliderMode;
                    if (nCol == "mesh")
                    {
                        MeshFilter[] mfs = inst.GetComponentsInChildren<MeshFilter>(true);
                        for (int m = 0; m < mfs.Length; m++)
                        {
                            if (mfs[m].sharedMesh == null) continue;
                            var mc = mfs[m].gameObject.AddComponent<MeshCollider>();
                            mc.sharedMesh = mfs[m].sharedMesh;
                            mc.convex = false;
                            TagEntity(mfs[m].gameObject, EntityKind.SceneObject, obj.id, index);
                        }
                    }
                    else if (nCol == "box" || (nCol == "auto" && !tpl.isVegetation))
                    {
                        var bc = go.AddComponent<BoxCollider>();
                        bc.center = new Vector3(0f, Mathf.Max(0.25f, tpl.size.y * 0.5f), 0f);
                        bc.size = new Vector3(
                            Mathf.Max(0.3f, tpl.size.x),
                            Mathf.Max(0.5f, tpl.size.y),
                            Mathf.Max(0.3f, tpl.size.z));
                    }
                }
                else
                {
                    // Запасной куб, если шаблон отсутствует в текущей сцене
                    MeshPrimitives.AttachMesh(go, _boxMesh, CreateMaterial(new Color(0.85f, 0.35f, 0.75f), 0.1f, null), true);
                    _log("Игровой шаблон не найден: " + obj.modelPath);
                }
                TagEntity(go, EntityKind.SceneObject, obj.id, index);
                return;
            }

            if (obj.kind == "tree")
            {
                go.transform.localScale = Vector3.one;
                float sy = Mathf.Max(0.4f, obj.scale.y);
                var trunk = new GameObject("Trunk");
                trunk.transform.SetParent(go.transform, false);
                trunk.transform.localPosition = new Vector3(0f, 2.0f * sy, 0f);
                trunk.transform.localScale = new Vector3(0.45f, 4.0f * sy, 0.45f);
                MeshPrimitives.AttachMesh(trunk, _cylinderMesh, CreateMaterial(new Color(0.36f, 0.25f, 0.16f), 0.02f, null), obj.colliderMode != "none");

                var crown = new GameObject("Crown");
                crown.transform.SetParent(go.transform, false);
                crown.transform.localPosition = new Vector3(0f, 5.1f * sy, 0f);
                crown.transform.localScale = new Vector3(3.6f * obj.scale.x, 3.8f * sy, 3.6f * obj.scale.z);
                MeshPrimitives.AttachMesh(crown, _cylinderMesh, CreateMaterial(obj.color.ToUnity(), 0.02f, null), false);
                TagEntity(go, EntityKind.SceneObject, obj.id, index);
                return;
            }

            if (obj.kind == "pole")
            {
                go.transform.localScale = Vector3.one;
                float h = Mathf.Max(3f, obj.scale.y);
                Vector3 wpCenter = go.transform.TransformPoint(Vector3.right * 2.2f + Vector3.up * (h - 0.8f));
                Vector3 wpFwd = go.transform.forward;
                Material insMat = CreateMaterial(new Color(0.84f, 0.86f, 0.88f), 0.55f, null);
                var p = MeshPrimitives.CreatePoleWithArm(
                    "PoleMesh",
                    go.transform.position,
                    wpCenter - wpFwd * 0.17f,
                    wpCenter + wpFwd * 0.17f,
                    _nativePoleMat != null ? _nativePoleMat : poleConcrete,
                    poleDark, insMat, _boxMesh, _cylinderMesh, go.transform);
                TagEntity(p, EntityKind.SceneObject, obj.id, index);
                TagEntity(go, EntityKind.SceneObject, obj.id, index);
                return;
            }

            if (obj.kind == "lightpost")
            {
                go.transform.localScale = Vector3.one;
                var post = new GameObject("Post");
                post.transform.SetParent(go.transform, false);
                post.transform.localPosition = new Vector3(0f, 3.5f, 0f);
                post.transform.localScale = new Vector3(0.18f, 7f, 0.18f);
                MeshPrimitives.AttachMesh(post, _cylinderMesh, poleDark, false);

                var lamp = new GameObject("Lamp");
                lamp.transform.SetParent(go.transform, false);
                lamp.transform.localPosition = new Vector3(0f, 7.0f, 1.1f);
                lamp.transform.localScale = new Vector3(0.55f, 0.18f, 1.2f);
                MeshPrimitives.AttachMesh(lamp, _boxMesh, CreateMaterial(new Color(1f, 0.96f, 0.78f), 0.5f, null), false);
                TagEntity(go, EntityKind.SceneObject, obj.id, index);
                return;
            }

            Material mat = CreateMaterial(obj.color.ToUnity(), obj.glossiness, null);
            if (!string.IsNullOrEmpty(obj.texturePath))
            {
                Texture2D tex = ObjModelLoader.LoadTexture(SceneStorage.ResolveAssetPath(scene.name, obj.texturePath), true);
                if (tex != null) { mat.mainTexture = tex; mat.color = Color.white; }
            }

            Mesh mesh = _boxMesh;
            bool isCustomObj = false;
            if (obj.kind == "cylinder") mesh = _cylinderMesh;
            else if (obj.kind == "ramp") mesh = _rampMesh;
            else if (obj.kind == "obj")
            {
                string objFull = SceneStorage.ResolveAssetPath(scene.name, obj.modelPath);
                string err;
                Mesh loaded = ObjModelLoader.LoadObj(objFull, obj.mirrorX, out err);
                if (loaded != null) { mesh = loaded; isCustomObj = true; }
                else { _log(err ?? "Не удалось загрузить OBJ: " + obj.modelPath); }
            }

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = obj.castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;

            string colMode = string.IsNullOrEmpty(obj.colliderMode) ? "auto" : obj.colliderMode;
            if (colMode == "mesh" || (colMode == "auto" && (isCustomObj || obj.kind == "ramp")))
            {
                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.convex = false;
            }
            else if (colMode == "box" || (colMode == "auto" && obj.kind != "obj"))
            {
                go.AddComponent<BoxCollider>();
            }

            TagEntity(go, EntityKind.SceneObject, obj.id, index);
        }

        private void BuildStopVisual(StopData st, int index, Transform parent)
        {
            var root = new GameObject("Stop_" + st.name);
            root.transform.SetParent(parent, false);
            root.transform.position = st.position.ToUnity();
            root.transform.rotation = Quaternion.Euler(0f, st.yawDeg, 0f);

            NativeTemplateInfo stopTpl;
            if (st.useNativeModel && _nativeProps.TryGetValue("bus_stop", out stopTpl) && stopTpl.templateGo != null)
            {
                GameObject inst = UObject.Instantiate(stopTpl.templateGo, root.transform, false);
                inst.name = "bus_stop";
                inst.transform.localPosition = Vector3.zero;
                inst.transform.localRotation = Quaternion.identity;
                inst.transform.localScale = Vector3.one;
                inst.SetActive(true);
                var bc = root.AddComponent<BoxCollider>();
                bc.center = new Vector3(0f, Mathf.Max(0.8f, stopTpl.size.y * 0.5f), 0f);
                bc.size = new Vector3(
                    Mathf.Max(1.5f, stopTpl.size.x),
                    Mathf.Max(1.6f, stopTpl.size.y),
                    Mathf.Max(2.0f, stopTpl.size.z));
                TagEntity(root, EntityKind.Stop, st.id, index);
                _liveEntityObjects[EntityKey(EntityKind.Stop, st.id)] = root;
                return;
            }

            float len = Mathf.Max(4f, st.length);
            float wid = Mathf.Max(1.8f, st.width);
            Material conc = CreateMaterial(new Color(0.62f, 0.62f, 0.60f), 0.05f, null);
            Material shelter = CreateMaterial(st.shelterColor.ToUnity(), 0.25f, null);
            Material signYellow = CreateMaterial(new Color(0.95f, 0.78f, 0.16f), 0.25f, null);

            // Платформа
            var plat = new GameObject("Platform");
            plat.transform.SetParent(root.transform, false);
            plat.transform.localPosition = new Vector3(0f, 0.10f, 0f);
            plat.transform.localScale = new Vector3(wid, 0.20f, len);
            MeshPrimitives.AttachMesh(plat, _boxMesh, conc, true);
            TagEntity(plat, EntityKind.Stop, st.id, index);

            // Павильон (задняя стенка + крыша + стойки)
            var back = new GameObject("BackWall");
            back.transform.SetParent(root.transform, false);
            back.transform.localPosition = new Vector3(-wid * 0.36f, 1.35f, 0f);
            back.transform.localScale = new Vector3(0.10f, 2.3f, len * 0.48f);
            MeshPrimitives.AttachMesh(back, _boxMesh, shelter, true);

            var roof = new GameObject("Roof");
            roof.transform.SetParent(root.transform, false);
            roof.transform.localPosition = new Vector3(0f, 2.52f, 0f);
            roof.transform.localScale = new Vector3(wid * 0.85f, 0.12f, len * 0.52f);
            MeshPrimitives.AttachMesh(roof, _boxMesh, shelter, false);

            // Стойка со знаком
            var signPost = new GameObject("SignPost");
            signPost.transform.SetParent(root.transform, false);
            signPost.transform.localPosition = new Vector3(wid * 0.35f, 1.6f, len * 0.42f);
            signPost.transform.localScale = new Vector3(0.08f, 3.2f, 0.08f);
            MeshPrimitives.AttachMesh(signPost, _cylinderMesh, conc, false);

            var sign = new GameObject("SignBoard");
            sign.transform.SetParent(root.transform, false);
            sign.transform.localPosition = new Vector3(wid * 0.35f, 3.05f, len * 0.42f);
            sign.transform.localScale = new Vector3(0.06f, 0.65f, 0.50f);
            MeshPrimitives.AttachMesh(sign, _boxMesh, signYellow, false);

            TagEntity(root, EntityKind.Stop, st.id, index);
            _liveEntityObjects[EntityKey(EntityKind.Stop, st.id)] = root;
        }

        private void ApplyAtmosphere(AtmosphereData atmo)
        {
            if (atmo == null) return;
            if (_sunLight != null)
            {
                _sunLight.transform.rotation = Quaternion.Euler(atmo.sunPitch, atmo.sunYaw, 0f);
                _sunLight.color = atmo.sunColor.ToUnity();
                _sunLight.intensity = atmo.sunIntensity;
                _sunLight.shadows = LightShadows.Soft;
                _sunLight.shadowBias = 0.08f;
                _sunLight.shadowNormalBias = 0.65f;
            }

            Material sky;
            if (!string.IsNullOrEmpty(atmo.skyboxPreset) && _skyboxes.TryGetValue(atmo.skyboxPreset, out sky) && sky != null)
            {
                RenderSettings.skybox = sky;
            }
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = atmo.ambientColor.ToUnity();
            RenderSettings.fog = atmo.fogEnabled;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = atmo.fogDensity;
            RenderSettings.fogColor = atmo.fogColor.ToUnity();
            DynamicGI.UpdateEnvironment();
        }

        private void SpawnPlayerTrolleybus(SpawnData spawn)
        {
            GameObject prefab = null;
            string chosenName = spawn.trolleyModel;

            if (!string.IsNullOrEmpty(chosenName) && _prefabs.TryGetValue(chosenName, out prefab)) { }
            else if (_prefabs.TryGetValue("T2", out prefab)) chosenName = "T2";
            else if (AvailableModels.Count > 0)
            {
                chosenName = AvailableModels[0];
                prefab = _prefabs[chosenName];
            }

            if (prefab == null)
            {
                _log("ОШИБКА: не найдено ни одного префаба троллейбуса!");
                return;
            }

            GameObject inst = UObject.Instantiate(prefab, _trollsTransform);
            inst.name = prefab.name;
            inst.transform.SetAsFirstSibling();
            PlayerTrollRoot = inst;

            Type trollType = FindTypeByName("Trolleybus");
            PlayerTrollComp = trollType != null ? inst.GetComponentInChildren(trollType, true) : null;

            PlaceTrollAtSpawn(inst, PlayerTrollComp, spawn);

            if (PlayerTrollComp != null)
            {
                SetMemberValue(PlayerTrollComp, "activeControl", !IsEditMode);
                SetMemberValue(PlayerTrollComp, "AI", false);
                SetMemberValue(PlayerTrollComp, "isOn", true);

                // Назначаем первый маршрут сцены, если есть
                if (_routesTransform != null && _routesTransform.childCount > 0)
                {
                    Component firstPath = GetComponentByTypeName(_routesTransform.GetChild(0).gameObject, "Path");
                    if (firstPath != null) SetMemberValue(PlayerTrollComp, "path", firstPath);
                }
            }

            SyncNativeManagersWithPlayerTroll();
            _log("[Spawn] Создан троллейбус: " + inst.name + " pos=" + inst.transform.position
                + " comp=" + (PlayerTrollComp != null));
        }

        private void PlaceTrollAtSpawn(GameObject root, Component trollComp, SpawnData spawn)
        {
            if (root == null) return;
            SetRigidbodiesKinematic(root, true);

            Quaternion rot = SceneMath.SpawnRotationFromYaw(spawn.yawDeg);
            Vector3 targetPos = spawn.position.ToUnity() + Vector3.up * spawn.spawnHeightOffset;

            root.transform.rotation = rot;
            root.transform.position = targetPos;

            // Для сочленённых машин (683, 280T, T1) Trolleybus висит на дочернем объекте: выравниваем именно его под КС!
            if (trollComp != null && trollComp.gameObject != root)
            {
                Vector3 delta = targetPos - trollComp.transform.position;
                root.transform.position += delta;
            }

            SetRigidbodiesKinematic(root, IsEditMode);
            ZeroRigidbodies(root);
        }

        private IEnumerator ConnectPolesDelayed(float delay)
        {
            yield return new WaitForSeconds(delay);
            Physics.SyncTransforms();
            SetPolesConnected(true);
        }

        private void EnsureEditorCamera()
        {
            if (_editorCamGo != null && EditorCamera != null) return;
            _editorCamGo = new GameObject("MTS_SceneEditor_Camera");
            EditorCamera = _editorCamGo.AddComponent<Camera>();
            // Увеличенный nearClipPlane + отключение occlusion culling от _NSK 0.8 (убирает пропадание колёс/маркеров/объектов!)
            EditorCamera.nearClipPlane = 0.45f;
            EditorCamera.farClipPlane = 1400f;
            EditorCamera.fieldOfView = 65f;
            EditorCamera.depth = 50f;
            EditorCamera.useOcclusionCulling = false;
            EditorCamera.allowHDR = false;
            EditorCamera.renderingPath = RenderingPath.Forward;
            EditorCamera.enabled = false;
            _editorListener = _editorCamGo.AddComponent<AudioListener>();
            _editorListener.enabled = false;
        }

        public void RebuildGizmos()
        {
            if (_gizmosRoot != null) { UObject.Destroy(_gizmosRoot); _gizmosRoot = null; }
            _liveGizmoMarkers.Clear();
            _spawnMarkerGo = null;
            _spawnArrowGo = null;
            if (ActiveSceneData == null || !IsEditMode) return;

            _gizmosRoot = new GameObject("MTS_SceneEditor_Gizmos");

            // Маркер точки спавна (зелёный круг + стрелка вперёд)
            Vector3 sp = ActiveSceneData.spawn.position.ToUnity();
            Vector3 fwd = SceneMath.YawToForward(ActiveSceneData.spawn.yawDeg);
            Material matSpawn = CreateMaterial(new Color(0.15f, 0.92f, 0.35f), 0.1f, null);
            var spBase = new GameObject("SpawnMarker");
            spBase.transform.SetParent(_gizmosRoot.transform, false);
            spBase.transform.position = sp + Vector3.up * 0.12f;
            spBase.transform.localScale = new Vector3(2.8f, 0.22f, 2.8f);
            MeshPrimitives.AttachMesh(spBase, _cylinderMesh, matSpawn, false);
            _spawnMarkerGo = spBase;

            var spArrow = new GameObject("SpawnArrow");
            spArrow.transform.SetParent(_gizmosRoot.transform, false);
            spArrow.transform.position = sp + fwd * 2.2f + Vector3.up * 0.25f;
            spArrow.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
            spArrow.transform.localScale = new Vector3(0.45f, 0.25f, 3.6f);
            MeshPrimitives.AttachMesh(spArrow, _boxMesh, matSpawn, false);
            _spawnArrowGo = spArrow;

            // Узлы проводов (клик по ним выбирает узел или строит стрелку в 3 клика!)
            Material matNode = CreateMaterial(new Color(0.10f, 0.85f, 1.0f), 0.1f, null);
            Material matNodeSel = CreateMaterial(new Color(1.0f, 0.85f, 0.12f), 0.1f, null);
            Material matPickEntry = CreateMaterial(new Color(0.15f, 0.95f, 0.30f), 0.1f, null);
            Material matPickRight = CreateMaterial(new Color(1.0f, 0.30f, 0.15f), 0.1f, null);
            Material matPickLeft = CreateMaterial(new Color(0.95f, 0.85f, 0.10f), 0.1f, null);
            for (int w = 0; w < ActiveSceneData.wirePaths.Count; w++)
            {
                WirePathData wp = ActiveSceneData.wirePaths[w];
                for (int i = 0; i < wp.nodes.Count; i++)
                {
                    string nKey = wp.id + ":" + i;
                    bool isEntry = (!string.IsNullOrEmpty(_swPickEntryKey) && nKey == _swPickEntryKey);
                    bool isRight = (!string.IsNullOrEmpty(_swPickRightKey) && nKey == _swPickRightKey);
                    bool isLeft = (!string.IsNullOrEmpty(_swPickLeftKey) && nKey == _swPickLeftKey);
                    bool sel = (_selectedKind == EntityKind.WireNode && _selectedOwnerId == wp.id && _selectedIndex == i);

                    Material nmMat = isEntry ? matPickEntry : (isRight ? matPickRight : (isLeft ? matPickLeft : (sel ? matNodeSel : matNode)));
                    float s = (isEntry || isRight || isLeft) ? 0.56f : (sel ? 0.48f : 0.26f);

                    var nm = new GameObject("WN_" + wp.id + "_" + i);
                    nm.transform.SetParent(_gizmosRoot.transform, false);
                    nm.transform.position = wp.nodes[i].ToUnity();
                    nm.transform.localScale = new Vector3(s, s, s);
                    MeshPrimitives.AttachMesh(nm, _boxMesh, nmMat, true);
                    TagEntity(nm, EntityKind.WireNode, wp.id, i);
                    _liveGizmoMarkers["wn:" + wp.id + ":" + i] = nm;
                }
            }

            // Маркеры-опоры КС (клик выбирает опору; гизмо вращает/двигает её, Del убирает).
            Material matPoleMk = CreateMaterial(new Color(0.95f, 0.68f, 0.18f), 0.15f, null);
            Material matPoleMkSel = CreateMaterial(new Color(1.0f, 0.95f, 0.25f), 0.15f, null);
            for (int pi = 0; pi < _poleInfos.Count; pi++)
            {
                PoleInfo pole = _poleInfos[pi];
                if (pole == null) continue;
                bool selPole = (_selectedKind == EntityKind.WirePole && string.Equals(_selectedOwnerId, pole.key, StringComparison.OrdinalIgnoreCase));
                var pm = new GameObject("PoleMk_" + pole.name);
                pm.transform.SetParent(_gizmosRoot.transform, false);
                pm.transform.position = pole.basePos + Vector3.up * 0.55f;
                pm.transform.rotation = Quaternion.Euler(0f, pole.yawDeg, 0f);
                float ps = selPole ? 0.62f : 0.42f;
                pm.transform.localScale = new Vector3(ps, ps, ps);
                MeshPrimitives.AttachMesh(pm, _boxMesh, selPole ? matPoleMkSel : matPoleMk, true);
                TagEntity(pm, EntityKind.WirePole, pole.key, pi);
                _liveGizmoMarkers["pl:" + pole.key] = pm;
            }

            // Компактный маркер-ромбик над стрелкой (не загораживает саму 3D-модель контактной стрелки!)
            Material matSwitch = CreateMaterial(new Color(1.0f, 0.56f, 0.10f), 0.15f, null);
            Material matSwitchSel = CreateMaterial(new Color(1.0f, 0.90f, 0.15f), 0.15f, null);
            for (int i = 0; i < ActiveSceneData.wireSwitches.Count; i++)
            {
                WireSwitchData sw = ActiveSceneData.wireSwitches[i];
                bool selSw = (_selectedKind == EntityKind.WireSwitch && _selectedOwnerId == sw.id);
                var sm = new GameObject("SWM_" + sw.id);
                sm.transform.SetParent(_gizmosRoot.transform, false);
                sm.transform.position = sw.position.ToUnity() + Vector3.up * 0.56f;
                sm.transform.rotation = Quaternion.Euler(45f, sw.yawDeg + 45f, 0f);
                float ms = selSw ? 0.28f : 0.20f;
                sm.transform.localScale = new Vector3(ms, ms, ms);
                MeshPrimitives.AttachMesh(sm, _boxMesh, selSw ? matSwitchSel : matSwitch, true);
                TagEntity(sm, EntityKind.WireSwitch, sw.id, i);
                _liveGizmoMarkers["sw:" + sw.id] = sm;
            }

            // Waypoints маршрутов (розовые маркеры)
            Material matWp = CreateMaterial(new Color(0.95f, 0.30f, 0.78f), 0.1f, null);
            for (int r = 0; r < ActiveSceneData.routes.Count; r++)
            {
                RouteData rd = ActiveSceneData.routes[r];
                for (int i = 0; i < rd.points.Count; i++)
                {
                    bool sel = (_selectedKind == EntityKind.RouteWaypoint && _selectedOwnerId == rd.id && _selectedIndex == i);
                    var wm = new GameObject("RWP_" + rd.id + "_" + i);
                    wm.transform.SetParent(_gizmosRoot.transform, false);
                    wm.transform.position = rd.points[i].ToUnity() + Vector3.up * 0.2f;
                    wm.transform.localScale = sel ? new Vector3(0.75f, 0.75f, 0.75f) : new Vector3(0.45f, 0.45f, 0.45f);
                    MeshPrimitives.AttachMesh(wm, _cylinderMesh, sel ? matNodeSel : matWp, true);
                    TagEntity(wm, EntityKind.RouteWaypoint, rd.id, i);
                    _liveGizmoMarkers["wp:" + rd.id + ":" + i] = wm;
                }
            }
        }

        private Material CreateMaterial(Color color, float glossiness, Texture2D tex)
        {
            var mat = new Material(_standardShader);
            mat.color = color;
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", glossiness);
            if (tex != null) mat.mainTexture = tex;
            _runtimeMaterials.Add(mat);
            return mat;
        }

        private static void TagEntity(GameObject go, EntityKind kind, string ownerId, int index)
        {
            var r = go.AddComponent<EditorEntityRef>();
            r.kind = kind;
            r.ownerId = ownerId;
            r.index = index;
        }

        public class PoleInfo
        {
            public string key;
            public string ownerWireId;
            public string name;
            public Vector3 nominal;   // основание без поворота (это хранится в сцене)
            public Vector3 basePos;   // итоговое основание с учётом поворота
            public Vector3 anchor;    // точка КС — вокруг неё вращается опора
            public float yawDeg;
            public bool moved;
            public bool removed;
        }

        public List<PoleInfo> GetPoleInfos()
        {
            return _poleInfos;
        }

        private class PlacedPole
        {
            public GameObject root;
            public Vector3 basePos;
            public Vector3 lastWireCenter;
            public string ownerWireId;
            public int arms;
        }

        // Одна «слот-опора» КС: учитывает выбор стороны (одна/обе), ручные правки в scene.wirePoles
        // (перенос, поворот вокруг точки КС, удаление) и регистрирует опору для гизмо/инспектора.
        private void PlacePoleSlot(
            SceneData scene, List<PlacedPole> placedPoles, WirePathData wp, string name,
            Vector3 wireCenter, Vector3 rightSeg, float sideSign, bool bothSides,
            Vector3 wireL, Vector3 wireR,
            Material poleConcrete, Material poleMetal, Material poleInsulator, Transform parent)
        {
            for (int si = 0; si < (bothSides ? 2 : 1); si++)
            {
                float side = bothSides ? (si == 0 ? 1f : -1f) : sideSign;
                string slotName = bothSides ? (name + (side > 0f ? "_R" : "_L")) : name;
                string key = wp.id + "|" + slotName;

                WirePoleData ov = FindPoleOverride(scene, key);
                if (ov != null && ov.removed) continue;

                Vector3 baseNominal = new Vector3(
                    wireCenter.x + rightSeg.x * wp.poleOffset * side,
                    wp.poleGroundY,
                    wireCenter.z + rightSeg.z * wp.poleOffset * side);

                bool moved = ov != null && ov.moved;
                if (moved) baseNominal = ov.position.ToUnity();
                float yaw = ov != null ? ov.yawDeg : 0f;
                Vector3 anchor = new Vector3(wireCenter.x, wp.poleGroundY, wireCenter.z);

                GameObject root;
                Vector3 nominalOut = baseNominal;
                if (moved || Mathf.Abs(yaw) > 0.01f)
                {
                    // Правленую пользователем опору не «расшариваем».
                    Vector3 createBase = moved ? baseNominal : ResolvePoleBase(baseNominal, wireCenter, wireCenter.y, baseNominal.y);
                    if (moved)
                    {
                        float gy; bool onRoadM;
                        if (ProbeGroundAtXZ(createBase.x, createBase.z, wireCenter.y, out gy, out onRoadM))
                            createBase.y = gy;
                    }
                    root = MeshPrimitives.CreatePoleWithArm(
                        slotName, createBase, wireL, wireR,
                        poleConcrete, poleMetal, poleInsulator,
                        _boxMesh, _cylinderMesh, parent);
                    nominalOut = root != null ? root.transform.position : createBase;
                    if (root != null && Mathf.Abs(yaw) > 0.01f)
                    {
                        // Поворот всей опоры вокруг точки КС: основание уезжает по дуге,
                        // а сама мачта доворачивается, поэтому консоль по-прежнему держит провод.
                        Vector3 rotated = SceneMath.OrbitY(root.transform.position, anchor, yaw);
                        rotated.y = root.transform.position.y;
                        root.transform.position = rotated;
                        root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                    }
                    if (placedPoles != null && root != null)
                    {
                        placedPoles.Add(new PlacedPole
                        {
                            root = root,
                            basePos = root.transform.position,
                            lastWireCenter = wireCenter,
                            ownerWireId = wp.id,
                            arms = 1
                        });
                    }
                }
                else
                {
                    root = PlaceOrSharePole(
                        placedPoles, wp, slotName,
                        baseNominal, wireL, wireR, wireCenter,
                        poleConcrete, poleMetal, poleInsulator, parent);
                    if (root != null) nominalOut = root.transform.position;
                }

                if (root != null)
                {
                    // Общий столб (2 линии на 1 опору) не должен получить две метки и две записи:
                    // если у него уже есть метка опоры — это та же опора, второй слот не заводим.
                    EditorEntityRef existingRef = root.GetComponent<EditorEntityRef>();
                    if (existingRef != null && existingRef.kind == EntityKind.WirePole) continue;
                    if (existingRef == null)
                    {
                        var pr = root.AddComponent<EditorEntityRef>();
                        pr.kind = EntityKind.WirePole;
                        pr.ownerId = key;
                        pr.index = -1;
                    }
                    _livePoleObjects[key] = root;
                }
                PoleInfo existing = FindPoleInfo(key);
                if (existing != null) _poleInfos.Remove(existing);
                _poleInfos.Add(new PoleInfo
                {
                    key = key,
                    ownerWireId = wp.id,
                    name = slotName,
                    nominal = nominalOut,
                    basePos = root != null ? root.transform.position : nominalOut,
                    anchor = anchor,
                    yawDeg = yaw,
                    moved = moved,
                    removed = false
                });
            }
        }

        private static WirePoleData FindPoleOverride(SceneData scene, string key)
        {
            if (scene == null || scene.wirePoles == null) return null;
            for (int i = 0; i < scene.wirePoles.Count; i++)
            {
                WirePoleData p = scene.wirePoles[i];
                if (p != null && string.Equals(p.key, key, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        public PoleInfo FindPoleInfo(string key)
        {
            for (int i = 0; i < _poleInfos.Count; i++)
            {
                if (string.Equals(_poleInfos[i].key, key, StringComparison.OrdinalIgnoreCase)) return _poleInfos[i];
            }
            return null;
        }

        public bool RemovePole(string key)
        {
            if (ActiveSceneData == null || string.IsNullOrEmpty(key)) return false;
            PoleInfo pi = FindPoleInfo(key);
            WirePoleData pd = EnsurePoleOverride(key, pi);
            if (pd == null) return false;
            pd.removed = true;
            SceneStorage.Save(ActiveSceneData);
            RebuildGeometryOnly(true);
            LastStatus = "Опора КС удалена (Ctrl+Z — вернуть).";
            return true;
        }

        public bool ResetPoleEdit(string key)
        {
            if (ActiveSceneData == null || string.IsNullOrEmpty(key)) return false;
            for (int i = ActiveSceneData.wirePoles.Count - 1; i >= 0; i--)
            {
                WirePoleData pd = ActiveSceneData.wirePoles[i];
                if (pd != null && string.Equals(pd.key, key, StringComparison.OrdinalIgnoreCase))
                    ActiveSceneData.wirePoles.RemoveAt(i);
            }
            SceneStorage.Save(ActiveSceneData);
            RebuildGeometryOnly(true);
            LastStatus = "Опора КС возвращена в исходное положение.";
            return true;
        }

        public bool RotatePole(string key, float deltaYawDeg)
        {
            if (ActiveSceneData == null || string.IsNullOrEmpty(key)) return false;
            PoleInfo pi = FindPoleInfo(key);
            WirePoleData pd = EnsurePoleOverride(key, pi);
            if (pd == null) return false;
            pd.yawDeg = Mathf.Repeat(pd.yawDeg + deltaYawDeg + 180f, 360f) - 180f;
            SceneStorage.Save(ActiveSceneData);
            RebuildGeometryOnly(true);
            LastStatus = "Опора КС повёрнута вокруг точки КС: " + pd.yawDeg.ToString("0") + "°";
            return true;
        }

        private WirePoleData EnsurePoleOverride(string key, PoleInfo pi)
        {
            WirePoleData pd = FindPoleOverride(ActiveSceneData, key);
            if (pd == null)
            {
                pd = new WirePoleData
                {
                    id = SceneId.New("pole"),
                    key = key,
                    wireId = pi != null ? pi.ownerWireId : "",
                    name = pi != null ? pi.name : "Опора КС",
                    position = pi != null ? Vec3.FromUnity(pi.nominal) : new Vec3(0f, 0f, 0f),
                    moved = pi != null && pi.moved,
                    yawDeg = pi != null ? pi.yawDeg : 0f,
                    removed = false
                };
                ActiveSceneData.wirePoles.Add(pd);
            }
            return pd;
        }

        private GameObject PlaceOrSharePole(
            List<PlacedPole> placedPoles, WirePathData wp, string name,
            Vector3 basePos, Vector3 wireL, Vector3 wireR, Vector3 wireCenter,
            Material poleConcrete, Material poleMetal, Material poleInsulator, Transform parent)
        {
            if (wp.shareNearbyPoles && placedPoles != null)
            {
                float maxR = Mathf.Max(3f, wp.sharePoleRadius);
                float maxR2 = maxR * maxR;
                PlacedPole best = null;
                float bestD2 = maxR2;
                for (int k = 0; k < placedPoles.Count; k++)
                {
                    PlacedPole p = placedPoles[k];
                    if (p == null || p.root == null || p.arms >= 3) continue;
                    // Объединяем либо разные линии, либо встречную сторону разворота той же линии (если >= 3 м между проводами)
                    if (p.ownerWireId == wp.id && (p.lastWireCenter - wireCenter).sqrMagnitude < 9f) continue;
                    float dx = p.basePos.x - wireCenter.x;
                    float dz = p.basePos.z - wireCenter.z;
                    float d2 = dx * dx + dz * dz;
                    if (d2 <= bestD2)
                    {
                        bestD2 = d2;
                        best = p;
                    }
                }
                if (best != null)
                {
                    best.arms++;
                    best.lastWireCenter = wireCenter;
                    MeshPrimitives.AttachWireArmToPole(
                        best.root.transform, best.basePos, wireL, wireR,
                        poleMetal, poleInsulator, _boxMesh, _cylinderMesh,
                        "Arm_" + wp.name + "_" + best.arms);
                    return best.root;
                }
            }

            // На карте _OldCity ставим основание каждого столба на землю и НЕ на проезжую часть
            // (тротуар/обочина, либо место родной опоры рядом).
            basePos = ResolvePoleBase(basePos, wireCenter, wireCenter.y, basePos.y);

            GameObject go = MeshPrimitives.CreatePoleWithArm(
                name, basePos, wireL, wireR,
                poleConcrete, poleMetal, poleInsulator,
                _boxMesh, _cylinderMesh, parent);
            if (placedPoles != null && go != null)
            {
                placedPoles.Add(new PlacedPole
                {
                    root = go,
                    basePos = basePos,
                    lastWireCenter = wireCenter,
                    ownerWireId = wp.id,
                    arms = 1
                });
            }
            return go;
        }

        private static List<MeshCollider> CollectSwitchColliders(
            string pathIdOrCsv,
            Dictionary<string, List<MeshCollider>> leftMap,
            Dictionary<string, List<MeshCollider>> rightMap,
            Dictionary<string, string> idByName)
        {
            var list = new List<MeshCollider>();
            if (string.IsNullOrEmpty(pathIdOrCsv)) return list;
            string[] tokens = pathIdOrCsv.Split(new char[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tokens.Length; i++)
            {
                string key = tokens[i].Trim();
                if (string.IsNullOrEmpty(key)) continue;
                string resolved = key;
                if (!leftMap.ContainsKey(resolved) && !rightMap.ContainsKey(resolved) && idByName != null)
                {
                    string mapped;
                    if (idByName.TryGetValue(key, out mapped)) resolved = mapped;
                }
                if (!added.Add(resolved)) continue;
                List<MeshCollider> l;
                if (leftMap.TryGetValue(resolved, out l)) list.AddRange(l);
                List<MeshCollider> r;
                if (rightMap.TryGetValue(resolved, out r)) list.AddRange(r);
            }
            return list;
        }

        private static string[] SplitCsv(string csv)
        {
            if (string.IsNullOrEmpty(csv)) return new string[0];
            string[] parts = csv.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return parts;
        }

        private static void SetRigidbodiesKinematic(GameObject root, bool kinematic)
        {
            Rigidbody[] rbs = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++)
            {
                if (!kinematic) rbs[i].isKinematic = false;
                else
                {
                    rbs[i].velocity = Vector3.zero;
                    rbs[i].angularVelocity = Vector3.zero;
                    rbs[i].isKinematic = true;
                }
            }
        }

        private static void ZeroRigidbodies(GameObject root)
        {
            Rigidbody[] rbs = root.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++)
            {
                if (!rbs[i].isKinematic)
                {
                    rbs[i].velocity = Vector3.zero;
                    rbs[i].angularVelocity = Vector3.zero;
                }
            }
        }

        private static void DisableAllCamerasInside(GameObject root)
        {
            Camera[] cams = root.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cams.Length; i++) cams[i].enabled = false;
            AudioListener[] als = root.GetComponentsInChildren<AudioListener>(true);
            for (int i = 0; i < als.Length; i++) als[i].enabled = false;
        }

        private static void EnablePrimaryTrollCamera(GameObject root, Component trollComp)
        {
            bool enabledAny = false;
            if (trollComp != null)
            {
                GameObject[] camObjs = GetMemberValue<GameObject[]>(trollComp, "camerasObjects");
                Camera[] cams = GetMemberValue<Camera[]>(trollComp, "cameras");
                if (camObjs != null && camObjs.Length > 0 && camObjs[0] != null) camObjs[0].SetActive(true);
                if (cams != null && cams.Length > 0 && cams[0] != null)
                {
                    cams[0].nearClipPlane = Mathf.Max(cams[0].nearClipPlane, 0.22f);
                    cams[0].farClipPlane = Mathf.Min(cams[0].farClipPlane, 1400f);
                    cams[0].enabled = true;
                    AudioListener al = cams[0].GetComponent<AudioListener>();
                    if (al != null) al.enabled = true;
                    enabledAny = true;
                }
            }

            if (!enabledAny && root != null)
            {
                Camera[] fallback = root.GetComponentsInChildren<Camera>(true);
                if (fallback != null && fallback.Length > 0 && fallback[0] != null)
                {
                    fallback[0].nearClipPlane = Mathf.Max(fallback[0].nearClipPlane, 0.22f);
                    fallback[0].farClipPlane = Mathf.Min(fallback[0].farClipPlane, 1400f);
                    fallback[0].gameObject.SetActive(true);
                    fallback[0].enabled = true;
                    AudioListener al = fallback[0].GetComponent<AudioListener>();
                    if (al != null) al.enabled = true;
                }
            }
            if (root != null)
            {
                // Нормализуем near/far clip у всех камер троллейбуса, чтобы не мигали дальние объекты
                Camera[] allCams = root.GetComponentsInChildren<Camera>(true);
                for (int i = 0; i < allCams.Length; i++)
                {
                    if (allCams[i] == null) continue;
                    bool isInterior = allCams[i].name.IndexOf("Primary", StringComparison.OrdinalIgnoreCase) >= 0;
                    allCams[i].nearClipPlane = Mathf.Max(allCams[i].nearClipPlane, isInterior ? 0.14f : 0.22f);
                    allCams[i].farClipPlane = Mathf.Min(allCams[i].farClipPlane, 1400f);
                    allCams[i].useOcclusionCulling = false;
                    allCams[i].allowHDR = false;
                }
            }
        }

        // Отключаем запечённый occlusion culling _NSK 0.8 на ВСЕХ камерах сцены, чтобы ничего не пропадало при удалении
        private static void DisableOcclusionCullingAllCameras()
        {
            Camera[] cams = UObject.FindObjectsOfType<Camera>(true);
            for (int i = 0; i < cams.Length; i++)
            {
                if (cams[i] == null) continue;
                cams[i].useOcclusionCulling = false;
                cams[i].allowHDR = false;
            }
        }

        private static Type FindTypeByName(string typeName)
        {
            Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < asms.Length; i++)
            {
                Type t = asms[i].GetType(typeName, false);
                if (t != null) return t;
            }
            return null;
        }

        private static Component FindFirstByTypeName(string typeName)
        {
            Type t = FindTypeByName(typeName);
            if (t == null) return null;
            UObject[] found = UObject.FindObjectsOfType(t, true);
            if (found != null && found.Length > 0) return found[0] as Component;
            return null;
        }

        private static List<Component> FindAllByTypeName(string typeName)
        {
            var result = new List<Component>();
            Type t = FindTypeByName(typeName);
            if (t == null) return result;
            UObject[] found = UObject.FindObjectsOfType(t, true);
            if (found != null)
            {
                for (int i = 0; i < found.Length; i++)
                {
                    if (found[i] is Component c) result.Add(c);
                }
            }
            return result;
        }

        private static Component GetComponentByTypeName(GameObject go, string typeName)
        {
            if (go == null) return null;
            Type t = FindTypeByName(typeName);
            if (t == null) return null;
            return go.GetComponent(t);
        }

        private static T GetMemberValue<T>(object target, string name)
        {
            if (target == null) return default(T);
            Type t = target.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo fi = t.GetField(name, flags);
            if (fi != null)
            {
                object v = fi.GetValue(target);
                return v is T tv ? tv : default(T);
            }
            PropertyInfo pi = t.GetProperty(name, flags);
            if (pi != null && pi.CanRead)
            {
                object v = pi.GetValue(target, null);
                return v is T tv ? tv : default(T);
            }
            return default(T);
        }

        private static void SetMemberValue(object target, string name, object value)
        {
            if (target == null) return;
            Type t = target.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo fi = t.GetField(name, flags);
            if (fi != null)
            {
                fi.SetValue(target, value);
                return;
            }
            PropertyInfo pi = t.GetProperty(name, flags);
            if (pi != null && pi.CanWrite)
            {
                pi.SetValue(target, value, null);
            }
        }



        private static void InvokeMethod(object target, string methodName)
        {
            if (target == null) return;
            MethodInfo mi = target.GetType().GetMethod(
                methodName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                Type.EmptyTypes,
                null);
            if (mi != null) mi.Invoke(target, null);
        }
    }

}
