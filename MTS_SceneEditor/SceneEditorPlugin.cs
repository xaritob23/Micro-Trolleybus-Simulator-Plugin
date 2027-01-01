using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx;
using UnityEngine;
using UnityEngine.SceneManagement;
using IOPath = System.IO.Path;

namespace MTS_SceneEditor
{
    internal enum EditorTool
    {
        Select,
        RoadChain,
        RoadSlab,
        WireChain,
        Object,
        Stop,
        WireSwitch,
        RouteWaypoint,
        Spawn,
        Scatter,
        Intersection
    }

    internal enum EditorTab
    {
        Scenes,
        Tools,
        Inspector,
        World
    }

    [BepInPlugin(PluginGuid, "MTS Scene Editor", "1.0.0")]
    public class SceneEditorPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.mts.sceneeditor";

        private SceneRuntimeHost _host;
        private bool _windowOpen;
        private Rect _windowRect = new Rect(14f, 52f, 430f, 620f);
        private EditorTab _tab = EditorTab.Scenes;
        private EditorTool _tool = EditorTool.Select;

        private List<string> _sceneList = new List<string>();
        private string _newSceneName = "MyMap";
        private string _selectedSceneListName = "";
        private string _modelSearch = "";
        private string _statusMessage = "";
        private float _statusTimer;

        private Vector2 _scrollScenes;
        private Vector2 _scrollInspector;
        private Vector2 _scrollWorld;
        private Vector2 _scrollObjectList;
        private Vector2 _scrollObjPicker;
        private readonly Dictionary<string, string> _numBuf = new Dictionary<string, string>();
        private string _lastBufFocus = "";
        // Идёт ли ввод текста в поле IMGUI (только тогда хоткеи Ctrl+Z/X/C/V молчат).
        private bool _textInputActive;
        private string _lastKsDiagPath = "";

        // 3-осевой гизмо в стиле Blender (X красный / Y зелёный / Z синий)
        private readonly TransformGizmo _gizmo = new TransformGizmo();
        private Vector3 _roadDragCentroid;
        private List<Vector3> _roadDragPts;
        private Rect _toolbarRect = new Rect(0f, 10f, 650f, 34f);

        // Выбор в инспекторе
        private EntityKind _selKind = EntityKind.None;
        private string _selOwnerId = "";
        private int _selIndex = -1;
        // Выделенный родной объект сцены (например, здание или опора _OldCity) — для инспектора «NativeObject»
        private Transform _selectedNative;

        // Буфер обмена редактора (Ctrl+C — копировать, Ctrl+V — вставить, Ctrl+X — вырезать, Ctrl+D — дубль)
        private string _clipKind = "";
        private string _clipJson = "";
        private string _clipLabel = "";
        private int _pasteCount;
        private readonly Dictionary<string, string> _clipIdRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Текущая цепочка для строительства дорог/проводов/маршрутов
        private string _activeRoadId = "";
        private string _activeWireId = "";
        private string _activeRouteId = "";
        private string _connectTargetWireId = "";
        private bool _snapWires = true;
        private float _placeWireHeight = 3.44f;

        // Мастер создания/настройки стрелок в 3 клика (вход -> правый выход -> левый выход)
        private int _swPickStep;
        private string _swPickEntryWireId = "";
        private int _swPickEntryNodeIdx = -1;
        private string _swPickRightWireId = "";
        private int _swPickRightNodeIdx = -1;
        private string _swPickLeftWireId = "";
        private int _swPickLeftNodeIdx = -1;
        private bool _swPickBackMode;
        private string _swEditTargetId = "";
        private bool _showSwitchAdvanced;

        // История навигации для кнопок "← Назад" в меню редактора
        private struct NavSnapshot
        {
            public EditorTab tab;
            public EntityKind selKind;
            public string selOwnerId;
            public int selIndex;
        }
        private readonly Stack<NavSnapshot> _navHistory = new Stack<NavSnapshot>();
        private EditorTab _lastTab = EditorTab.Scenes;
        private string _placeObjKind = "native";
        private string _placeObjModel = "";
        private string _placeObjTex = "";
        private string _placeNativeKey = "";
        private string _nativeSearch = "";
        private string _nativeCatFilter = "Все";
        private string _nativeSrcFilter = "Все";
        private bool _exportPlayOnly = true;
        private bool _standalonePlayMode;
        private bool _activeMapPlayOnly;
        private Vector2 _scrollMenuMaps;
        private Rect _menuLauncherRect = new Rect(0f, 16f, 290f, 260f);
        private float _placeSlabWidth = 8f;
        private float _placeSlabLength = 20f;
        private string _placeSlabKind = "slab";

        // Инструмент «Разбросать деревья» (#4): ЛКМ по земле сеет N деревьев в радиусе со случайным поворотом и масштабом.
        private int _scatterCount = 12;
        private float _scatterRadius = 12f;
        private float _scatterMinScale = 0.8f;
        private float _scatterMaxScale = 1.35f;
        private bool _scatterUseNative = true;
        private string _scatterNativeKey = "";

        // Инструмент «Перекрёсток» (#1): клик по пересечению двух дорог ставит плиту-перекрёсток и сшивает бордюры.
        private float _intersectionSize = 14f;
        private float _intersectionPad = 1.2f;
        private float _intersectionSlabHeight = 0.2f;
        private bool _intersectionAutoDetect = true;
        private bool _intersectionRemoveCurbs = true;

        // Камера редактора
        private float _camSpeed = 24f;
        private float _camYaw;
        private float _camPitch;
        private bool _camAnglesInit;
        private bool _cursorLockedByRmb;

        // Кеш файлов .obj / .png для текущей сцены
        private string _cachedAssetsScene = "";
        private List<string> _objFiles = new List<string>();
        private List<string> _pngFiles = new List<string>();

        private GUIStyle _badgeStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _subStyle;

        private void Awake()
        {
            try
            {
                string dllPath = Assembly.GetExecutingAssembly().Location;
                SceneStorage.Init(dllPath);
                SceneStorage.EnsureStarterScenes();
                int imported = MapPackage.ScanAndAutoImport(LogMsg);
                RefreshSceneList();

                _host = new SceneRuntimeHost(this, LogMsg);
                SceneManager.sceneLoaded += _host.OnSceneLoaded;

                SetStatus(imported > 0
                    ? ("Импортировано карт .mtsmap: " + imported + ". F10 — меню, или '▶ Играть' справа.")
                    : "Готово. F10 — меню сцен, F11 — редактор / игра.");
                LogMsg("MTS SceneEditor 1.0.0 загружен. Сцен: " + _sceneList.Count + ", импортировано .mtsmap: " + imported + ", CustomMaps: " + SceneStorage.CustomMapsFolder);
            }
            catch (Exception ex)
            {
                Logger.LogError("Ошибка инициализации MTS SceneEditor: " + ex);
            }
        }

        private void OnDestroy()
        {
            if (_host != null)
            {
                SceneManager.sceneLoaded -= _host.OnSceneLoaded;
                _host.Dispose();
            }
            ObjModelLoader.ClearCaches();
        }

        private void LogMsg(string msg)
        {
            Logger.LogInfo(msg);
        }

        private void SetStatus(string msg)
        {
            _statusMessage = msg;
            _statusTimer = 6f;
        }

        private void RefreshSceneList()
        {
            _sceneList = SceneStorage.ListScenes();
            if (string.IsNullOrEmpty(_selectedSceneListName) && _sceneList.Count > 0)
            {
                _selectedSceneListName = _sceneList[0];
            }
        }

        private void RefreshAssetsCache(bool force)
        {
            string sName = _host != null && _host.ActiveSceneData != null ? _host.ActiveSceneData.name : "";
            if (!force && sName == _cachedAssetsScene) return;
            _cachedAssetsScene = sName;
            _objFiles = string.IsNullOrEmpty(sName) ? new List<string>() : SceneStorage.ListAssetFiles(sName, ".obj");
            _pngFiles = string.IsNullOrEmpty(sName) ? new List<string>() : SceneStorage.ListAssetFiles(sName, ".png");
        }

        private void Update()
        {
            if (_statusTimer > 0f) _statusTimer -= Time.unscaledDeltaTime;
            if (_host != null) _host.PollTrollsChanged();

            // F10 — главное окно (или компактное меню карты, если друг запустил play-only карту)
            if (Input.GetKeyDown(KeyCode.F10))
            {
                _windowOpen = !_windowOpen;
                if (_windowOpen)
                {
                    RefreshSceneList();
                    RefreshAssetsCache(true);
                }
            }

            // F11 — мгновенное переключение Редактор <-> Вождение (заблокировано для карт "Только игра")
            if (Input.GetKeyDown(KeyCode.F11) && _host != null)
            {
                if (_activeMapPlayOnly && _host.IsInCustomScene)
                {
                    SetStatus("Карта запущена в режиме 'Только игра' (редактор отключён).");
                    return;
                }
                LogMsg("[F11] IsInCustomScene=" + _host.IsInCustomScene
                    + ", IsBuilding=" + _host.IsBuilding
                    + ", IsEditMode=" + _host.IsEditMode
                    + ", _windowOpen=" + _windowOpen);
                if (_host.IsInCustomScene && !_host.IsBuilding)
                {
                    _standalonePlayMode = false;
                    SwitchEditMode(!_host.IsEditMode);
                }
                else if (_host.IsBuilding)
                {
                    SetStatus("Подождите, сцена ещё собирается...");
                }
            }

            if (_host == null || !_host.IsInCustomScene || !_host.IsEditMode || _host.IsBuilding) return;

            // Авто-шаг отмены для правок в инспекторе (слайдеры/поля/тогглы не вызывают PushUndo).
            SceneStorage.AutoSnapshot(_host.ActiveSceneData);

            UpdateFlyCamera();
            UpdateEditorHotkeys();
            if (!UpdateGizmoInput())
            {
                UpdateEditorPicking();
            }
        }

        private void SwitchEditMode(bool editMode)
        {
            if (_host == null || !_host.IsInCustomScene) return;
            _gizmo.CancelDrag();
            GUIUtility.keyboardControl = 0;
            _cursorLockedByRmb = false;
            _host.SetEditMode(editMode);
            if (_host.IsEditMode)
            {
                _windowOpen = true;
                _tab = EditorTab.Tools;
                SyncCamAnglesFromTransform();
            }
            else
            {
                _windowOpen = false;
            }
            SetStatus(_host.LastStatus);
        }

        // Ввод текста только при фокусе в ИМЕНОВАННОМ текстовом поле, а не после любого клика.
        private bool IsTypingInField()
        {
            return _windowOpen && GUIUtility.keyboardControl != 0 && !string.IsNullOrEmpty(GUI.GetNameOfFocusedControl());
        }

        private bool IsMouseOverUi()
        {
            Vector2 guiMouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (_windowOpen && _windowRect.Contains(guiMouse)) return true;
            if (_host != null && _host.IsEditMode && _toolbarRect.Contains(guiMouse)) return true;
            return false;
        }

        private bool UpdateGizmoInput()
        {
            GizmoSnapshot snap;
            bool hasTarget = _host.TryGetGizmoSnapshot(_selKind, _selOwnerId, _selIndex, out snap);
            return _gizmo.HandleInput(
                _host.EditorCamera,
                hasTarget,
                snap,
                IsMouseOverUi(),
                () =>
                {
                    if (_host.ActiveSceneData != null) SceneStorage.PushUndo(_host.ActiveSceneData);
                    if (_selKind == EntityKind.RoadPath && _host.ActiveSceneData != null)
                    {
                        RoadPathData rp = FindRoadPath(_host.ActiveSceneData, _selOwnerId);
                        _roadDragCentroid = snap.position;
                        _roadDragPts = new List<Vector3>();
                        if (rp != null)
                        {
                            for (int i = 0; i < rp.points.Count; i++) _roadDragPts.Add(rp.points[i].ToUnity());
                        }
                    }
                    else
                    {
                        _roadDragPts = null;
                    }
                },
                cur =>
                {
                    _host.ApplyGizmoLive(_selKind, _selOwnerId, _selIndex, cur, _roadDragCentroid, _roadDragPts);
                },
                finalSnap =>
                {
                    _host.CommitGizmoEnd(_selKind, _selOwnerId, _selIndex, finalSnap, _roadDragCentroid, _roadDragPts);
                    _numBuf.Clear();
                    _roadDragPts = null;
                    SetStatus("Трансформация применена (" + _gizmo.Mode + "). Ctrl+Z — отмена.");
                });
        }

        private void UpdateFlyCamera()
        {
            Camera cam = _host.EditorCamera;
            if (cam == null) return;
            Transform t = cam.transform;

            if (!_camAnglesInit) SyncCamAnglesFromTransform();

            bool rmb = Input.GetMouseButton(1);
            if (rmb)
            {
                _cursorLockedByRmb = true;
                float mx = Input.GetAxis("Mouse X");
                float my = Input.GetAxis("Mouse Y");
                _camYaw += mx * 2.8f;
                _camPitch = Mathf.Clamp(_camPitch - my * 2.8f, -89f, 89f);
                t.rotation = Quaternion.Euler(_camPitch, _camYaw, 0f);
            }
            else if (_cursorLockedByRmb)
            {
                _cursorLockedByRmb = false;
            }

            // Колёсико меняет скорость полёта, если курсор не над окном
            if (!IsMouseOverUi())
            {
                float wheel = Input.GetAxis("Mouse ScrollWheel");
                if (Mathf.Abs(wheel) > 0.001f)
                {
                    _camSpeed = Mathf.Clamp(_camSpeed * (wheel > 0f ? 1.25f : 0.8f), 3f, 220f);
                }
            }

            // Движение камеры: при зажатой ПКМ всегда, иначе если не вводится текст в поле UI
            if (rmb || !IsTypingInField())
            {
                float mult = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 3f : 1f;
                Vector3 move = Vector3.zero;
                if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) move += t.forward;
                if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) move -= t.forward;
                if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) move += t.right;
                if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) move -= t.right;
                if (Input.GetKey(KeyCode.E)) move += Vector3.up;
                if (Input.GetKey(KeyCode.Q)) move -= Vector3.up;
                if (move.sqrMagnitude > 1e-4f)
                {
                    t.position += move.normalized * (_camSpeed * mult * Time.unscaledDeltaTime);
                }
            }
        }

        private void SyncCamAnglesFromTransform()
        {
            if (_host == null || _host.EditorCamera == null) return;
            Vector3 e = _host.EditorCamera.transform.eulerAngles;
            _camYaw = e.y;
            _camPitch = e.x > 180f ? e.x - 360f : e.x;
            _camAnglesInit = true;
        }

        private void UpdateEditorHotkeys()
        {
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            // «Печатаем» только когда фокус реально в текстовом поле (у него есть имя),
            // а не после любого клика по кнопке/скроллу (GUIUtility.keyboardControl остаётся ненулевым).
            bool typing = _textInputActive;
            if (ctrl && Input.GetKeyDown(KeyCode.S))
            {
                SaveActiveScene();
            }
            if (ctrl && !typing && Input.GetKeyDown(KeyCode.Z))
            {
                if (SceneStorage.CanUndo)
                {
                    SceneData prev = SceneStorage.PopUndo();
                    if (prev != null)
                    {
                        ApplyRestoredData(prev);
                        SetStatus("Отмена (Undo) выполнена.");
                    }
                }
                else
                {
                    SetStatus("Отменять нечего (Ctrl+Z).");
                }
            }
            // Буфер обмена: C — копировать, V — вставить, X — вырезать, D — дублировать
            if (ctrl && !typing && _host != null && _host.ActiveSceneData != null && _host.IsInCustomScene && _host.IsEditMode && !_host.IsBuilding)
            {
                if (Input.GetKeyDown(KeyCode.C)) CopySelectedToClipboard(_host.ActiveSceneData);
                else if (Input.GetKeyDown(KeyCode.V)) PasteFromClipboard(_host.ActiveSceneData);
                else if (Input.GetKeyDown(KeyCode.X)) CutSelectedToClipboard(_host.ActiveSceneData);
                else if (Input.GetKeyDown(KeyCode.D)) DuplicateSelected(_host.ActiveSceneData);
            }
            if (_selKind == EntityKind.WirePole && !typing && _host != null)
            {
                if (Input.GetKeyDown(KeyCode.LeftBracket)) _host.RotatePole(_selOwnerId, -15f);
                else if (Input.GetKeyDown(KeyCode.RightBracket)) _host.RotatePole(_selOwnerId, 15f);
            }
            if (Input.GetKeyDown(KeyCode.Delete) && !typing)
            {
                DeleteSelected();
            }
            if (Input.GetKeyDown(KeyCode.Escape) && _tool == EditorTool.WireSwitch)
            {
                CancelSwitchWizard();
                _tool = EditorTool.Select;
                SetStatus("Мастер стрелки отменён.");
            }

            // Хоткеи режимов гизмо (как в Blender: G = Move, R = Rotate; 1/2/3/4 = Move/Rotate/Scale/All)
            if (!Input.GetMouseButton(1) && !typing)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.G))
                {
                    _gizmo.Mode = GizmoMode.Move;
                    SetStatus("Гизмо: Перемещение (стрелки X красный, Y зелёный, Z синий)");
                }
                else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.R))
                {
                    _gizmo.Mode = GizmoMode.Rotate;
                    SetStatus("Гизмо: Поворот (дуги со стрелками и ручками X/Y/Z)");
                }
                else if (Input.GetKeyDown(KeyCode.Alpha3))
                {
                    _gizmo.Mode = GizmoMode.Scale;
                    SetStatus("Гизмо: Масштаб (стрелки-кубы X/Y/Z, жёлтый центр — равномерно)");
                }
                else if (Input.GetKeyDown(KeyCode.Alpha4))
                {
                    _gizmo.Mode = GizmoMode.All;
                    SetStatus("Гизмо: Универсальный режим (Двигать + Поворот + Размер)");
                }
            }
        }

        private void UpdateEditorPicking()
        {
            if (!Input.GetMouseButtonDown(0)) return;
            if (Input.GetMouseButton(1)) return;
            if (IsMouseOverUi()) return;

            Camera cam = _host.EditorCamera;
            if (cam == null) return;

            Ray ray = cam.ScreenPointToRay(Input.mousePosition);
            RaycastHit hit;
            if (!Physics.Raycast(ray, out hit, 1200f)) return;

            if (_tool == EditorTool.Select)
            {
                EditorEntityRef er = hit.collider.GetComponent<EditorEntityRef>();
                if (er == null) er = hit.collider.GetComponentInParent<EditorEntityRef>();
                if (er != null)
                {
                    PushNavSnapshot();
                    SelectEntity(er.kind, er.ownerId, er.index);
                    _tab = EditorTab.Inspector;
                    _lastTab = EditorTab.Inspector;
                    SetStatus("Выбрано: " + er.kind + (string.IsNullOrEmpty(er.ownerId) ? "" : " [" + er.ownerId + "]"));
                }
                else
                {
                    // Родные объекты сцены (здания, опоры, трамвай... в _OldCity): раньше их
                    // было невозможно выделить вообще — теперь клик выбирает объект сцены.
                    Transform nativeT = hit.collider.transform;
                    string natPath = SceneRuntimeHost.GetNativePath(nativeT);
                    if (!string.IsNullOrEmpty(natPath))
                    {
                        PushNavSnapshot();
                        SelectEntity(EntityKind.NativeObject, natPath, -1);
                        _tab = EditorTab.Inspector;
                        _lastTab = EditorTab.Inspector;
                        SetStatus("Выбран объект сцены: " + nativeT.name + " (Del — скрыть)");
                    }
                    else
                    {
                        SelectEntity(EntityKind.None, "", -1);
                    }
                }
                return;
            }

            Vector3 p = hit.point;
            SceneData data = _host.ActiveSceneData;
            if (data == null) return;

            if (_tool != EditorTool.WireSwitch) SceneStorage.PushUndo(data);

            switch (_tool)
            {
                case EditorTool.RoadChain:
                {
                    RoadPathData rp = FindRoadPath(data, _activeRoadId);
                    if (rp == null)
                    {
                        rp = new RoadPathData
                        {
                            id = SceneId.New("road"),
                            name = "Дорога " + (data.roadPaths.Count + 1),
                            width = 7.6f,
                            hasCurbs = true,
                            hasMarkings = true
                        };
                        data.roadPaths.Add(rp);
                        _activeRoadId = rp.id;
                    }
                    rp.points.Add(Vec3.FromUnity(new Vector3(p.x, p.y, p.z)));
                    SelectEntity(EntityKind.RoadPath, rp.id, data.roadPaths.IndexOf(rp));
                    _host.RebuildGeometryOnly(true);
                    SetStatus("Добавлена точка дороги '" + rp.name + "' (всего: " + rp.points.Count + ")");
                    break;
                }
                case EditorTool.RoadSlab:
                {
                    var rs = new RoadSlabData
                    {
                        id = SceneId.New("slab"),
                        name = (_placeSlabKind == "ramp" ? "Рампа " : (_placeSlabKind == "intersection" ? "Перекрёсток " : "Плита ")) + (data.roadSlabs.Count + 1),
                        kind = _placeSlabKind,
                        position = Vec3.FromUnity(p + Vector3.up * (_placeSlabKind == "ramp" ? 0f : 0.08f)),
                        scale = _placeSlabKind == "intersection"
                            ? new Vec3(Mathf.Max(4f, _intersectionSize), _intersectionSlabHeight, Mathf.Max(4f, _intersectionSize))
                            : new Vec3(_placeSlabWidth, _placeSlabKind == "ramp" ? 2.5f : 0.2f, _placeSlabLength)
                    };
                    data.roadSlabs.Add(rs);
                    SelectEntity(EntityKind.RoadSlab, rs.id, data.roadSlabs.Count - 1);
                    _host.RebuildGeometryOnly(true);
                    SetStatus("Поставлена " + rs.name);
                    break;
                }
                case EditorTool.WireChain:
                {
                    WirePathData wp = FindWirePath(data, _activeWireId);
                    if (wp == null)
                    {
                        wp = new WirePathData
                        {
                            id = SceneId.New("wire"),
                            name = "КС " + (data.wirePaths.Count + 1),
                            wireSpacing = 0.34f,
                            autoPoles = true,
                            poleSpacing = 24f,
                            poleOffset = 4.65f,
                            poleSide = 1
                        };
                        data.wirePaths.Add(wp);
                        _activeWireId = wp.id;
                    }
                    Vector3 nodePos = new Vector3(p.x, p.y + _placeWireHeight, p.z);
                    string snapInfo = "";
                    if (_snapWires)
                    {
                        float bestD = 3.5f;
                        for (int wi = 0; wi < data.wirePaths.Count; wi++)
                        {
                            WirePathData o = data.wirePaths[wi];
                            if (o == null || o.nodes == null || o.nodes.Count == 0) continue;
                            Vector3 sPt = o.nodes[0].ToUnity();
                            float ds = Vector3.Distance(new Vector3(nodePos.x, 0f, nodePos.z), new Vector3(sPt.x, 0f, sPt.z));
                            if (ds < bestD && !(o.id == wp.id && wp.nodes.Count <= 1))
                            {
                                bestD = ds;
                                nodePos = sPt;
                                snapInfo = " [пристыковано к началу '" + o.name + "']";
                            }
                            if (o.id != wp.id && !o.closedLoop && o.nodes.Count > 1)
                            {
                                Vector3 ePt = o.nodes[o.nodes.Count - 1].ToUnity();
                                float de = Vector3.Distance(new Vector3(nodePos.x, 0f, nodePos.z), new Vector3(ePt.x, 0f, ePt.z));
                                if (de < bestD)
                                {
                                    bestD = de;
                                    nodePos = ePt;
                                    snapInfo = " [пристыковано к концу '" + o.name + "']";
                                }
                            }
                        }
                    }
                    wp.nodes.Add(Vec3.FromUnity(nodePos));
                    SelectEntity(EntityKind.WireNode, wp.id, wp.nodes.Count - 1);
                    _host.RebuildGeometryOnly(true);
                    SetStatus("Добавлен узел КС '" + wp.name + "' (Y=" + nodePos.y.ToString("0.00") + ")" + snapInfo);
                    break;
                }
                case EditorTool.Object:
                {
                    float yOff = 0f;
                    Vec3 scl = new Vec3(4f, 4f, 4f);
                    string modelPath = "";
                    string texPath = _placeObjTex;
                    string dispName = _placeObjKind;
                    string colMode = "auto";
                    Col4 col = new Col4(0.72f, 0.72f, 0.70f, 1f);

                    if (_placeObjKind == "native")
                    {
                        if (string.IsNullOrEmpty(_placeNativeKey) && _host.AvailableNativeModels.Count > 0)
                        {
                            _placeNativeKey = _host.AvailableNativeModels[0].key;
                        }
                        if (string.IsNullOrEmpty(_placeNativeKey))
                        {
                            SetStatus("Сначала выберите модель из игры в списке.");
                            return;
                        }
                        NativeTemplateInfo tpl = _host.AvailableNativeModels.Find(x => x.key == _placeNativeKey);
                        scl = new Vec3(1f, 1f, 1f);
                        yOff = 0f;
                        modelPath = _placeNativeKey;
                        texPath = "";
                        dispName = tpl != null ? tpl.label : _placeNativeKey;
                        col = new Col4(1f, 1f, 1f, 1f);
                        colMode = (tpl != null && tpl.isVegetation) ? "none" : "auto";
                    }
                    else if (_placeObjKind == "obj")
                    {
                        if (string.IsNullOrEmpty(_placeObjModel))
                        {
                            SetStatus("Сначала выберите .obj файл (или положите его в CustomSceneObjects\\).");
                            return;
                        }
                        scl = new Vec3(1f, 1f, 1f);
                        yOff = 0f;
                        modelPath = _placeObjModel;
                        if (string.IsNullOrEmpty(texPath))
                        {
                            texPath = SceneStorage.FindMatchingTexture(data.name, _placeObjModel);
                        }
                        dispName = IOPath.GetFileNameWithoutExtension(_placeObjModel);
                    }
                    else if (_placeObjKind == "building") { scl = new Vec3(12f, 14f, 20f); yOff = 7f; }
                    else if (_placeObjKind == "cube") { scl = new Vec3(4f, 4f, 4f); yOff = 2f; }
                    else if (_placeObjKind == "platform") { scl = new Vec3(10f, 0.5f, 10f); yOff = 0.25f; }
                    else if (_placeObjKind == "cylinder") { scl = new Vec3(3f, 6f, 3f); yOff = 3f; }
                    else if (_placeObjKind == "ramp") { scl = new Vec3(6f, 2f, 10f); yOff = 0f; }
                    else if (_placeObjKind == "tree") { scl = new Vec3(1f, 1f, 1f); yOff = 0f; colMode = "none"; col = new Col4(0.24f, 0.46f, 0.20f, 1f); }
                    else if (_placeObjKind == "pole") { scl = new Vec3(1f, 5.2f, 1f); yOff = 0f; }
                    else if (_placeObjKind == "lightpost") { scl = new Vec3(1f, 1f, 1f); yOff = 0f; colMode = "none"; }

                    var obj = new SceneObjectData
                    {
                        id = SceneId.New("obj"),
                        name = dispName + " " + (data.objects.Count + 1),
                        kind = _placeObjKind,
                        position = Vec3.FromUnity(p + Vector3.up * yOff),
                        scale = scl,
                        modelPath = modelPath,
                        texturePath = texPath,
                        color = col,
                        colliderMode = colMode
                    };
                    data.objects.Add(obj);
                    SelectEntity(EntityKind.SceneObject, obj.id, data.objects.Count - 1);
                    _host.RebuildGeometryOnly(true);
                    SetStatus("Поставлен объект: " + obj.name);
                    break;
                }
                case EditorTool.Stop:
                {
                    var st = new StopData
                    {
                        id = SceneId.New("stop"),
                        name = "Остановка " + (data.stops.Count + 1),
                        position = Vec3.FromUnity(p),
                        yawDeg = Mathf.Round(cam.transform.eulerAngles.y / 15f) * 15f
                    };
                    data.stops.Add(st);
                    SelectEntity(EntityKind.Stop, st.id, data.stops.Count - 1);
                    _host.RebuildGeometryOnly(true);
                    SetStatus("Поставлена остановка: " + st.name);
                    break;
                }
                case EditorTool.WireSwitch:
                {
                    HandleSwitchWizardClick(data, hit);
                    break;
                }
                case EditorTool.RouteWaypoint:
                {
                    RouteData rd = FindRoute(data, _activeRouteId);
                    if (rd == null)
                    {
                        rd = new RouteData { id = SceneId.New("rt"), name = (data.routes.Count + 1).ToString() };
                        data.routes.Add(rd);
                        _activeRouteId = rd.id;
                    }
                    rd.points.Add(Vec3.FromUnity(p + Vector3.up * 0.35f));
                    SelectEntity(EntityKind.RouteWaypoint, rd.id, rd.points.Count - 1);
                    _host.RebuildGeometryOnly(true);
                    SetStatus("Добавлена точка маршрута '" + rd.name + "' #" + rd.points.Count);
                    break;
                }
                case EditorTool.Scatter:
                {
                    ScatterTreesAt(data, p);
                    break;
                }
                case EditorTool.Intersection:
                {
                    PlaceIntersectionAt(data, p);
                    break;
                }
                case EditorTool.Spawn:
                {
                    data.spawn.position = Vec3.FromUnity(p);
                    _host.TeleportTrolleybusToSpawn();
                    _host.RebuildGizmos();
                    SelectEntity(EntityKind.Spawn, "spawn", -1);
                    SetStatus("Точка спавна перенесена: " + data.spawn.position);
                    break;
                }
            }
        }

        // «Разбросать деревья» (#4): N деревьев в радиусе вокруг клика со случайным yaw и масштабом.
        private void ScatterTreesAt(SceneData data, Vector3 center)
        {
            if (data == null) return;
            int n = Mathf.Clamp(_scatterCount, 1, 200);
            float radius = Mathf.Max(1f, _scatterRadius);
            float minS = Mathf.Max(0.1f, Mathf.Min(_scatterMinScale, _scatterMaxScale));
            float maxS = Mathf.Max(minS, Mathf.Max(_scatterMinScale, _scatterMaxScale));
            int placed = 0;

            NativeTemplateInfo tpl = null;
            if (_scatterUseNative)
            {
                string nativeKey = _scatterNativeKey;
                if (!string.IsNullOrEmpty(nativeKey))
                    tpl = _host.AvailableNativeModels.Find(x => x.key == nativeKey);
            }

            for (int i = 0; i < n; i++)
            {
                // Равномерное распределение по диску (sqrt(r) — без сгущения в центре)
                float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float r = Mathf.Sqrt(UnityEngine.Random.value) * radius;
                Vector3 pos = center + new Vector3(Mathf.Cos(ang) * r, 0f, Mathf.Sin(ang) * r);
                float yaw = UnityEngine.Random.Range(0f, 360f);
                float sc = UnityEngine.Random.Range(minS, maxS);

                var obj = new SceneObjectData
                {
                    id = SceneId.New("obj"),
                    name = (tpl != null ? tpl.label : (_scatterUseNative ? "Дерево" : "Дерево")) + " " + (data.objects.Count + 1),
                    kind = tpl != null ? "native" : "tree",
                    position = Vec3.FromUnity(pos),
                    rotation = new Vec3(0f, yaw, 0f),
                    scale = tpl != null ? new Vec3(sc, sc, sc) : new Vec3(sc, sc, sc),
                    modelPath = tpl != null ? tpl.key : "",
                    colliderMode = (tpl != null ? "none" : "none"),
                    color = new Col4(0.24f, 0.46f, 0.20f, 1f)
                };
                data.objects.Add(obj);
                placed++;
            }
            _host.RebuildGeometryOnly(true);
            SetStatus("Разбросано деревьев: " + placed + " (радиус " + radius.ToString("0.#") + " м)");
        }

        // «Перекрёсток» (#1): плита-перекрёсток в точке клика с подгонкой под пересекающиеся дороги.
        private void PlaceIntersectionAt(SceneData data, Vector3 p)
        {
            if (data == null) return;
            float size = Mathf.Max(4f, _intersectionSize);
            float yaw = 0f;
            Vector3 center = p;

            // Автоопределение: ищем ближайшее пересечение двух RoadPath и берём их геометрию.
            if (_intersectionAutoDetect)
            {
                Vector3 hitC; float hitYaw; RoadPathData a; RoadPathData b;
                if (TryFindNearestRoadCrossing(data, p, 30f, out hitC, out hitYaw, out a, out b))
                {
                    center = hitC;
                    yaw = hitYaw;
                    // Ширина перекрёстка = максимум ширин двух дорог + запас
                    float wMax = Mathf.Max(a != null ? SceneMath.RoadWidth(a) : 7.5f, b != null ? SceneMath.RoadWidth(b) : 7.5f);
                    size = Mathf.Max(size, wMax + _intersectionPad * 2f);
                }
            }

            var rs = new RoadSlabData
            {
                id = SceneId.New("slab"),
                name = "Перекрёсток " + (data.roadSlabs.Count + 1),
                kind = "intersection",
                position = Vec3.FromUnity(new Vector3(center.x, center.y + 0.02f, center.z)),
                rotation = new Vec3(0f, yaw, 0f),
                scale = new Vec3(size, _intersectionSlabHeight, size)
            };
            data.roadSlabs.Add(rs);
            SelectEntity(EntityKind.RoadSlab, rs.id, data.roadSlabs.Count - 1);
            _host.RebuildGeometryOnly(true);
            SetStatus("Поставлен перекрёсток " + size.ToString("0.#") + "×" + size.ToString("0.#") + " м" + (yaw != 0f ? " (поворот " + yaw.ToString("0") + "°)" : ""));
        }

        // Ищет ближайшее к клику пересечение двух дорог (XZ) и возвращает точку, направление и сами дороги.
        private static bool TryFindNearestRoadCrossing(SceneData data, Vector3 click, float maxDist,
            out Vector3 center, out float yawDeg, out RoadPathData roadA, out RoadPathData roadB)
        {
            center = click; yawDeg = 0f; roadA = null; roadB = null;
            if (data == null || data.roadPaths == null || data.roadPaths.Count < 2) return false;

            float bestD = maxDist;
            bool found = false;
            for (int i = 0; i < data.roadPaths.Count; i++)
            {
                RoadPathData a = data.roadPaths[i];
                if (a == null || a.points == null || a.points.Count < 2) continue;
                for (int j = i + 1; j < data.roadPaths.Count; j++)
                {
                    RoadPathData b = data.roadPaths[j];
                    if (b == null || b.points == null || b.points.Count < 2) continue;
                    // Грубое пересечение полилиний: перебираем сегменты
                    for (int sa = 0; sa + 1 < a.points.Count; sa++)
                    {
                        Vector3 a0 = a.points[sa].ToUnity(), a1 = a.points[sa + 1].ToUnity();
                        for (int sb = 0; sb + 1 < b.points.Count; sb++)
                        {
                            Vector3 b0 = b.points[sb].ToUnity(), b1 = b.points[sb + 1].ToUnity();
                            Vector3 x;
                            if (!SegmentIntersectXZ(a0, a1, b0, b1, out x)) continue;
                            float d = Vector3.Distance(new Vector3(x.x, click.y, x.z), click);
                            if (d < bestD)
                            {
                                bestD = d;
                                center = new Vector3(x.x, Mathf.Max(a0.y, b0.y), x.z);
                                Vector3 dir = (a1 - a0); dir.y = 0f;
                                if (dir.sqrMagnitude > 1e-4f)
                                {
                                    dir.Normalize();
                                    yawDeg = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                                }
                                roadA = a; roadB = b;
                                found = true;
                            }
                        }
                    }
                }
            }
            return found;
        }

        private static bool SegmentIntersectXZ(Vector3 p1, Vector3 p2, Vector3 p3, Vector3 p4, out Vector3 result)
        {
            result = Vector3.zero;
            float ax = p1.x, az = p1.z, bx = p2.x, bz = p2.z;
            float cx = p3.x, cz = p3.z, dx = p4.x, dz = p4.z;
            float den = (bx - ax) * (dz - cz) - (bz - az) * (dx - cx);
            if (Mathf.Abs(den) < 1e-6f) return false;
            float t = ((cx - ax) * (dz - cz) - (cz - az) * (dx - cx)) / den;
            float u = ((cx - ax) * (bz - az) - (cz - az) * (bx - ax)) / den;
            if (t < 0f || t > 1f || u < 0f || u > 1f) return false;
            result = new Vector3(ax + t * (bx - ax), p1.y, az + t * (bz - az));
            return true;
        }

        private void NavigateToTab(EditorTab next)
        {
            if (next == _tab) return;
            PushNavSnapshot();
            _tab = next;
            _lastTab = next;
        }

        private void PushNavSnapshot()
        {
            if (_navHistory.Count >= 24)
            {
                var arr = _navHistory.ToArray();
                _navHistory.Clear();
                for (int i = 20; i >= 0; i--) _navHistory.Push(arr[i]);
            }
            _navHistory.Push(new NavSnapshot
            {
                tab = _tab,
                selKind = _selKind,
                selOwnerId = _selOwnerId,
                selIndex = _selIndex
            });
        }

        private void NavigateBack()
        {
            if (_navHistory.Count == 0)
            {
                if (_tab != EditorTab.Scenes) _tab = EditorTab.Scenes;
                return;
            }
            NavSnapshot prev = _navHistory.Pop();
            _tab = prev.tab;
            _lastTab = prev.tab;
            SelectEntity(prev.selKind, prev.selOwnerId, prev.selIndex);
        }

        private void StartSwitchWizard(string editSwitchId, bool backMode)
        {
            _swPickStep = 0;
            _swPickEntryWireId = ""; _swPickEntryNodeIdx = -1;
            _swPickRightWireId = ""; _swPickRightNodeIdx = -1;
            _swPickLeftWireId = ""; _swPickLeftNodeIdx = -1;
            _swPickBackMode = backMode;
            _swEditTargetId = editSwitchId ?? "";
            _tool = EditorTool.WireSwitch;
            if (_host != null)
            {
                _host.SetSwitchPickHighlights("", "", "");
                _host.RebuildGizmos();
            }
            SetStatus("Стрелка [1/3]: нажмите кубик ВХОДА (откуда подъезжает троллейбус).");
        }

        private void CancelSwitchWizard()
        {
            _swPickStep = 0;
            _swPickEntryWireId = ""; _swPickEntryNodeIdx = -1;
            _swPickRightWireId = ""; _swPickRightNodeIdx = -1;
            _swPickLeftWireId = ""; _swPickLeftNodeIdx = -1;
            _swEditTargetId = "";
            if (_host != null)
            {
                _host.SetSwitchPickHighlights("", "", "");
                if (_host.IsEditMode) _host.RebuildGizmos();
            }
        }

        private bool FindClickedWireNode(SceneData data, RaycastHit hit, out WirePathData wpOut, out int nodeIdxOut)
        {
            wpOut = null;
            nodeIdxOut = -1;
            EditorEntityRef er = hit.collider.GetComponent<EditorEntityRef>();
            if (er == null) er = hit.collider.GetComponentInParent<EditorEntityRef>();
            if (er != null && er.kind == EntityKind.WireNode)
            {
                WirePathData wp = FindWirePath(data, er.ownerId);
                if (wp != null && er.index >= 0 && er.index < wp.nodes.Count)
                {
                    wpOut = wp;
                    nodeIdxOut = er.index;
                    return true;
                }
            }
            // Удобный запасной поиск ближайшего кубика КС в радиусе 4.0 м
            float bestD = 4.0f;
            for (int w = 0; w < data.wirePaths.Count; w++)
            {
                WirePathData wp = data.wirePaths[w];
                for (int i = 0; i < wp.nodes.Count; i++)
                {
                    float d = Vector3.Distance(hit.point, wp.nodes[i].ToUnity());
                    if (d < bestD)
                    {
                        bestD = d;
                        wpOut = wp;
                        nodeIdxOut = i;
                    }
                }
            }
            return wpOut != null && nodeIdxOut >= 0;
        }

        private void HandleSwitchWizardClick(SceneData data, RaycastHit hit)
        {
            WirePathData wp;
            int idx;
            if (!FindClickedWireNode(data, hit, out wp, out idx))
            {
                SetStatus("Нажмите на голубой кубик узла КС (или рядом с ним).");
                return;
            }

            if (_swPickStep == 0)
            {
                _swPickEntryWireId = wp.id;
                _swPickEntryNodeIdx = idx;
                _swPickStep = 1;
                _host.SetSwitchPickHighlights(wp.id + ":" + idx, "", "");
                _host.RebuildGizmos();
                SetStatus("Стрелка [2/3]: ВХОД '" + wp.name + "' #" + idx + " выбран! Теперь нажмите ПРАВЫЙ выход.");
            }
            else if (_swPickStep == 1)
            {
                _swPickRightWireId = wp.id;
                _swPickRightNodeIdx = idx;
                _swPickStep = 2;
                _host.SetSwitchPickHighlights(_swPickEntryWireId + ":" + _swPickEntryNodeIdx, wp.id + ":" + idx, "");
                _host.RebuildGizmos();
                SetStatus("Стрелка [3/3]: ПРАВЫЙ выход '" + wp.name + "' #" + idx + " выбран! Теперь нажмите ЛЕВЫЙ выход.");
            }
            else
            {
                _swPickLeftWireId = wp.id;
                _swPickLeftNodeIdx = idx;
                BuildSwitchFromWizard(data);
            }
        }

        private void BuildSwitchFromWizard(SceneData data)
        {
            WirePathData eWp = FindWirePath(data, _swPickEntryWireId);
            WirePathData rWp = FindWirePath(data, _swPickRightWireId);
            WirePathData lWp = FindWirePath(data, _swPickLeftWireId);
            if (eWp == null || rWp == null || lWp == null ||
                _swPickEntryNodeIdx < 0 || _swPickEntryNodeIdx >= eWp.nodes.Count ||
                _swPickRightNodeIdx < 0 || _swPickRightNodeIdx >= rWp.nodes.Count ||
                _swPickLeftNodeIdx < 0 || _swPickLeftNodeIdx >= lWp.nodes.Count)
            {
                CancelSwitchWizard();
                SetStatus("Не удалось собрать стрелку: один из выбранных узлов не найден.");
                return;
            }

            SceneStorage.PushUndo(data);
            Vector3 pEntry = eWp.nodes[_swPickEntryNodeIdx].ToUnity();
            Vector3 pRight = rWp.nodes[_swPickRightNodeIdx].ToUnity();
            Vector3 pLeft = lWp.nodes[_swPickLeftNodeIdx].ToUnity();

            // Направление стрелки: от точки входа к середине между правым и левым выходом
            Vector3 dR = pRight - pEntry; dR.y = 0f;
            Vector3 dL = pLeft - pEntry; dL.y = 0f;
            Vector3 fwd = Vector3.zero;
            if (dR.sqrMagnitude > 0.01f) fwd += dR.normalized;
            if (dL.sqrMagnitude > 0.01f) fwd += dL.normalized;
            if (fwd.sqrMagnitude < 1e-4f && eWp.nodes.Count >= 2)
            {
                int prevIdx = Mathf.Max(0, _swPickEntryNodeIdx - 1);
                int nextIdx = Mathf.Min(eWp.nodes.Count - 1, _swPickEntryNodeIdx + 1);
                fwd = eWp.nodes[nextIdx].ToUnity() - eWp.nodes[prevIdx].ToUnity();
                fwd.y = 0f;
            }
            float yaw = fwd.sqrMagnitude > 1e-4f ? Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg : 0f;

            // Если пользователь кликнул на начало/конец отдельной ветки рядом — аккуратно подтягиваем точку входа,
            // чтобы не оставлять разрыв между стрелкой и веткой.
            AutoConnectBranchToEntry(eWp.id, rWp, _swPickRightNodeIdx, pEntry);
            AutoConnectBranchToEntry(eWp.id, lWp, _swPickLeftNodeIdx, pEntry);

            WireSwitchData sw = string.IsNullOrEmpty(_swEditTargetId) ? null : FindSwitch(data, _swEditTargetId);
            bool isNew = sw == null;
            if (isNew)
            {
                sw = new WireSwitchData
                {
                    id = SceneId.New("sw"),
                    name = (_swPickBackMode ? "Стрелка (обр.) " : "Стрелка ") + (data.wireSwitches.Count + 1),
                    hasPole = true,
                    poleSide = 1,
                    poleOffset = 4.6f
                };
                data.wireSwitches.Add(sw);
            }
            sw.position = Vec3.FromUnity(pEntry);
            sw.yawDeg = yaw;
            sw.entryWirePathId = eWp.id;
            sw.toRightWirePathId = rWp.id;
            sw.toLeftWirePathId = lWp.id;
            sw.isBackSwitch = _swPickBackMode;

            CancelSwitchWizard();
            _tool = EditorTool.Select;
            PushNavSnapshot();
            SelectEntity(EntityKind.WireSwitch, sw.id, data.wireSwitches.IndexOf(sw));
            _tab = EditorTab.Inspector;
            _lastTab = EditorTab.Inspector;
            _host.RebuildGeometryOnly(true);
            SetStatus("Стрелка '" + sw.name + "' готова! Вход: " + eWp.name + " → Право: " + rWp.name + " / Лево: " + lWp.name);
        }

        private static void AutoConnectBranchToEntry(string entryWireId, WirePathData branchWp, int pickedIdx, Vector3 pEntry)
        {
            if (branchWp == null || branchWp.id == entryWireId || branchWp.closedLoop) return;
            if (pickedIdx < 0 || pickedIdx >= branchWp.nodes.Count) return;
            float dist = Vector3.Distance(branchWp.nodes[pickedIdx].ToUnity(), pEntry);
            if (dist <= 0.35f || dist > 60f) return;
            if (pickedIdx == 0) branchWp.nodes.Insert(0, Vec3.FromUnity(pEntry));
            else if (pickedIdx == branchWp.nodes.Count - 1) branchWp.nodes.Add(Vec3.FromUnity(pEntry));
        }

        private void SelectEntity(EntityKind kind, string ownerId, int index)
        {
            _selKind = kind;
            _selOwnerId = ownerId ?? "";
            _selIndex = index;
            _selectedNative = (kind == EntityKind.NativeObject && _host != null)
                ? _host.FindNativeByPath(_selOwnerId)
                : null;
            if (_host != null) _host.SetSelectedNativeTransform(_selectedNative);
            _numBuf.Clear();
            GUI.FocusControl(null);
            if (kind == EntityKind.RoadPath) _activeRoadId = _selOwnerId;
            if (kind == EntityKind.WirePath || kind == EntityKind.WireNode) _activeWireId = _selOwnerId;
            if (kind == EntityKind.RouteWaypoint) _activeRouteId = _selOwnerId;
            if (_host != null) _host.SetSelection(_selKind, _selOwnerId, _selIndex);
        }

        private void ApplyRestoredData(SceneData restored)
        {
            if (_host == null || _host.ActiveSceneData == null) return;
            SceneData cur = _host.ActiveSceneData;
            cur.atmosphere = restored.atmosphere;
            cur.ground = restored.ground;
            cur.spawn = restored.spawn;
            cur.roadPaths = restored.roadPaths;
            cur.roadSlabs = restored.roadSlabs;
            cur.wirePaths = restored.wirePaths;
            cur.wireSwitches = restored.wireSwitches;
            cur.objects = restored.objects;
            cur.stops = restored.stops;
            cur.routes = restored.routes;
            cur.wirePoles = restored.wirePoles ?? new List<WirePoleData>();
            cur.hiddenObjects = restored.hiddenObjects ?? new List<string>();
            _host.ApplyRestoredHiddenObjects();
            _host.RebuildGeometryOnly(true);
            // После отката снимаем выделение, если сущность исчезла (иначе гизмо висит в воздухе).
            if (_selKind == EntityKind.WirePole && _host.FindPoleInfo(_selOwnerId) == null)
                SelectEntity(EntityKind.None, "", -1);
            _numBuf.Clear();
        }

        private void SaveActiveScene()
        {
            if (_host == null || _host.ActiveSceneData == null) return;
            if (SceneStorage.Save(_host.ActiveSceneData))
            {
                RefreshSceneList();
                SetStatus("Сохранено: " + SceneStorage.GetSceneJsonPath(_host.ActiveSceneData.name));
            }
        }

        // ─────────── Буфер обмена: Ctrl+C / Ctrl+V / Ctrl+X / Ctrl+D ───────────

        // Сдвиг вставленной копии: 3 м вправо относительно камеры за каждую вставку,
        // чтобы копия не легла ровно поверх оригинала и её сразу можно было тащить гизмо.
        private static Vector3 ClipOffsetFor(int pasteIndex, float camYaw)
        {
            float rad = camYaw * Mathf.Deg2Rad;
            Vector3 right = new Vector3(Mathf.Cos(rad), 0f, -Mathf.Sin(rad));
            return right * (3f * Mathf.Max(1, pasteIndex));
        }

        private static Vec3 AddOffset(Vec3 v, Vector3 off)
        {
            return Vec3.FromUnity(new Vector3(v.x + off.x, v.y + off.y, v.z + off.z));
        }

        private static string CopyName(string src)
        {
            string baseName = string.IsNullOrEmpty(src) ? "Копия" : src;
            return baseName + " (копия)";
        }

        private bool BuildClipboard(SceneData data, out string kind, out string json, out string label)
        {
            kind = ""; json = ""; label = "";
            if (data == null || _selKind == EntityKind.None) return false;

            if (_selKind == EntityKind.WirePath || _selKind == EntityKind.WireNode)
            {
                WirePathData wp = FindWirePath(data, _selOwnerId);
                if (wp == null) return false;
                kind = "wire"; json = JsonUtility.ToJson(wp); label = wp.name;
                return true;
            }
            if (_selKind == EntityKind.RoadPath)
            {
                RoadPathData rp = FindRoadPath(data, _selOwnerId);
                if (rp == null) return false;
                kind = "road"; json = JsonUtility.ToJson(rp); label = rp.name;
                return true;
            }
            if (_selKind == EntityKind.RoadSlab)
            {
                RoadSlabData rs = FindRoadSlab(data, _selOwnerId);
                if (rs == null) return false;
                kind = "slab"; json = JsonUtility.ToJson(rs); label = rs.name;
                return true;
            }
            if (_selKind == EntityKind.SceneObject)
            {
                SceneObjectData ob = FindObject(data, _selOwnerId);
                if (ob == null) return false;
                kind = "object"; json = JsonUtility.ToJson(ob); label = ob.name;
                return true;
            }
            if (_selKind == EntityKind.Stop)
            {
                StopData st = FindStop(data, _selOwnerId);
                if (st == null) return false;
                kind = "stop"; json = JsonUtility.ToJson(st); label = st.name;
                return true;
            }
            if (_selKind == EntityKind.RouteWaypoint)
            {
                RouteData rd = FindRoute(data, _selOwnerId);
                if (rd == null) return false;
                kind = "route"; json = JsonUtility.ToJson(rd); label = rd.name;
                return true;
            }
            if (_selKind == EntityKind.WireSwitch)
            {
                WireSwitchData sw = FindSwitch(data, _selOwnerId);
                if (sw == null) return false;
                kind = "switch"; json = JsonUtility.ToJson(sw); label = sw.name;
                return true;
            }
            return false;
        }

        private void CopySelectedToClipboard(SceneData data)
        {
            string kind, json, label;
            if (!BuildClipboard(data, out kind, out json, out label))
            {
                SetStatus("Нечего копировать: выберите провод КС, дорогу, плиту, объект, остановку, маршрут или стрелку.");
                return;
            }
            _clipKind = kind;
            _clipJson = json;
            _clipLabel = label;
            _pasteCount = 0;
            _clipIdRemap.Clear();
            SetStatus("Скопировано: " + label + "  |  Ctrl+V — вставить, Ctrl+X — вырезать, Ctrl+D — дубль");
        }

        private void PasteFromClipboard(SceneData data)
        {
            if (data == null) return;
            if (string.IsNullOrEmpty(_clipKind) || string.IsNullOrEmpty(_clipJson))
            {
                SetStatus("Буфер обмена пуст: выберите объект и нажмите Ctrl+C.");
                return;
            }

            SceneStorage.PushUndo(data);
            _pasteCount++;
            Vector3 off = ClipOffsetFor(_pasteCount, _camYaw);
            string pastedKind = "";
            string pastedId = "";
            string pastedName = _clipLabel;
            int pastedIndex = -1;

            if (_clipKind == "wire")
            {
                WirePathData wp = JsonUtility.FromJson<WirePathData>(_clipJson);
                if (wp == null) return;
                string oldId = wp.id;
                wp.id = SceneId.New("wire");
                wp.name = CopyName(wp.name);
                if (wp.nodes == null) wp.nodes = new List<Vec3>();
                for (int i = 0; i < wp.nodes.Count; i++) wp.nodes[i] = AddOffset(wp.nodes[i], off);
                data.wirePaths.Add(wp);
                if (!string.IsNullOrEmpty(oldId)) _clipIdRemap[oldId] = wp.id;
                pastedKind = "wire"; pastedId = wp.id; pastedIndex = data.wirePaths.Count - 1; pastedName = wp.name;
            }
            else if (_clipKind == "road")
            {
                RoadPathData rp = JsonUtility.FromJson<RoadPathData>(_clipJson);
                if (rp == null) return;
                rp.id = SceneId.New("road");
                rp.name = CopyName(rp.name);
                if (rp.points == null) rp.points = new List<Vec3>();
                for (int i = 0; i < rp.points.Count; i++) rp.points[i] = AddOffset(rp.points[i], off);
                data.roadPaths.Add(rp);
                pastedKind = "road"; pastedId = rp.id; pastedIndex = data.roadPaths.Count - 1; pastedName = rp.name;
            }
            else if (_clipKind == "slab")
            {
                RoadSlabData rs = JsonUtility.FromJson<RoadSlabData>(_clipJson);
                if (rs == null) return;
                rs.id = SceneId.New("slab");
                rs.name = CopyName(rs.name);
                rs.position = AddOffset(rs.position, off);
                data.roadSlabs.Add(rs);
                pastedKind = "slab"; pastedId = rs.id; pastedIndex = data.roadSlabs.Count - 1; pastedName = rs.name;
            }
            else if (_clipKind == "object")
            {
                SceneObjectData ob = JsonUtility.FromJson<SceneObjectData>(_clipJson);
                if (ob == null) return;
                ob.id = SceneId.New("obj");
                ob.name = CopyName(ob.name);
                ob.position = AddOffset(ob.position, off);
                data.objects.Add(ob);
                pastedKind = "object"; pastedId = ob.id; pastedIndex = data.objects.Count - 1; pastedName = ob.name;
            }
            else if (_clipKind == "stop")
            {
                StopData st = JsonUtility.FromJson<StopData>(_clipJson);
                if (st == null) return;
                st.id = SceneId.New("stop");
                st.name = CopyName(st.name);
                st.position = AddOffset(st.position, off);
                data.stops.Add(st);
                pastedKind = "stop"; pastedId = st.id; pastedIndex = data.stops.Count - 1; pastedName = st.name;
            }
            else if (_clipKind == "route")
            {
                RouteData rd = JsonUtility.FromJson<RouteData>(_clipJson);
                if (rd == null) return;
                rd.id = SceneId.New("route");
                rd.name = CopyName(rd.name);
                if (rd.points == null) rd.points = new List<Vec3>();
                for (int i = 0; i < rd.points.Count; i++) rd.points[i] = AddOffset(rd.points[i], off);
                data.routes.Add(rd);
                pastedKind = "route"; pastedId = rd.id; pastedIndex = data.routes.Count - 1; pastedName = rd.name;
            }
            else if (_clipKind == "switch")
            {
                WireSwitchData sw = JsonUtility.FromJson<WireSwitchData>(_clipJson);
                if (sw == null) return;
                sw.id = SceneId.New("sw");
                sw.name = CopyName(sw.name);
                sw.position = AddOffset(sw.position, off);
                // Если линии, на которые ссылается стрелка, уже вставлялись в этой сессии —
                // перенаправляем ссылки на их копии, иначе оставляем как есть.
                string remapped;
                if (!string.IsNullOrEmpty(sw.entryWirePathId) && _clipIdRemap.TryGetValue(sw.entryWirePathId, out remapped))
                    sw.entryWirePathId = remapped;
                if (!string.IsNullOrEmpty(sw.toLeftWirePathId) && _clipIdRemap.TryGetValue(sw.toLeftWirePathId, out remapped))
                    sw.toLeftWirePathId = remapped;
                if (!string.IsNullOrEmpty(sw.toRightWirePathId) && _clipIdRemap.TryGetValue(sw.toRightWirePathId, out remapped))
                    sw.toRightWirePathId = remapped;
                data.wireSwitches.Add(sw);
                pastedKind = "switch"; pastedId = sw.id; pastedIndex = data.wireSwitches.Count - 1; pastedName = sw.name;
            }

            if (string.IsNullOrEmpty(pastedKind))
            {
                SetStatus("Не удалось вставить: буфер повреждён.");
                return;
            }

            EntityKind selKind = EntityKind.None;
            if (pastedKind == "wire") selKind = EntityKind.WirePath;
            else if (pastedKind == "road") selKind = EntityKind.RoadPath;
            else if (pastedKind == "slab") selKind = EntityKind.RoadSlab;
            else if (pastedKind == "object") selKind = EntityKind.SceneObject;
            else if (pastedKind == "stop") selKind = EntityKind.Stop;
            else if (pastedKind == "route") selKind = EntityKind.RouteWaypoint;
            else if (pastedKind == "switch") selKind = EntityKind.WireSwitch;

            PushNavSnapshot();
            SelectEntity(selKind, pastedId, pastedIndex);
            _host.RebuildGeometryOnly(true);
            SetStatus("Вставлено: " + pastedName + "  |  Ctrl+Z — отмена, 1/G — двигать гизмо");
        }

        private void CutSelectedToClipboard(SceneData data)
        {
            if (data == null || _selKind == EntityKind.None) return;
            // Родный объект сцены (здание, опора, дерево...): Ctrl+X скрывает его так же, как Del.
            // Раньше такие объекты «не вырезались» — клавиша молча ничего не делала.
            if (_selKind == EntityKind.NativeObject)
            {
                if (_selectedNative != null && _host != null)
                {
                    SceneStorage.PushUndo(data);
                    _host.HideNativeObject(_selectedNative);
                    SelectEntity(EntityKind.None, "", -1);
                    SetStatus("Объект сцены скрыт (Ctrl+X). Ctrl+Z — вернуть.");
                }
                else
                {
                    SetStatus("Родный объект уже скрыт.");
                }
                return;
            }
            if (_selKind != EntityKind.WirePath && _selKind != EntityKind.WireNode && _selKind != EntityKind.RoadPath &&
                _selKind != EntityKind.RoadSlab && _selKind != EntityKind.SceneObject && _selKind != EntityKind.Stop &&
                _selKind != EntityKind.RouteWaypoint && _selKind != EntityKind.WireSwitch)
            {
                SetStatus("Вырезать можно провод КС, дорогу, плиту, объект, остановку, маршрут, стрелку или родный объект сцены.");
                return;
            }
            CopySelectedToClipboard(data);
            if (string.IsNullOrEmpty(_clipKind)) return;

            if (_selKind == EntityKind.WireNode)
            {
                // Узел — часть линии, поэтому вырезаем всю линию целиком (в буфере — она же).
                SceneStorage.PushUndo(data);
                WirePathData wp = FindWirePath(data, _selOwnerId);
                if (wp != null) data.wirePaths.Remove(wp);
                SelectEntity(EntityKind.None, "", -1);
                _host.RebuildGeometryOnly(true);
            }
            else
            {
                DeleteSelected();
            }
            SetStatus("Вырезано: " + _clipLabel + "  |  Ctrl+V — вставить");
        }

        private void DuplicateSelected(SceneData data)
        {
            if (data == null || _selKind == EntityKind.None) return;
            string kind, json, label;
            if (!BuildClipboard(data, out kind, out json, out label))
            {
                SetStatus("Нечего дублировать: выберите провод КС, дорогу, плиту, объект, остановку, маршрут или стрелку.");
                return;
            }
            // Дублирование не затирает то, что лежит в буфере обмена
            string keepKind = _clipKind, keepJson = _clipJson, keepLabel = _clipLabel;
            int keepCount = _pasteCount;
            _clipKind = kind;
            _clipJson = json;
            _clipLabel = label;
            _pasteCount = 0;
            PasteFromClipboard(data);
            _clipKind = keepKind;
            _clipJson = keepJson;
            _clipLabel = keepLabel;
            if (!string.IsNullOrEmpty(keepKind)) _pasteCount = keepCount;
            else _pasteCount = 0;
        }

        private void DeleteSelected()
        {
            SceneData data = _host != null ? _host.ActiveSceneData : null;
            if (data == null || _selKind == EntityKind.None) return;

            // Опора КС: Del убирает её со сцены (правка хранится в scene.json, Ctrl+Z возвращает).
            if (_selKind == EntityKind.WirePole)
            {
                if (_host != null && !string.IsNullOrEmpty(_selOwnerId))
                {
                    SceneStorage.PushUndo(data);
                    _host.RemovePole(_selOwnerId);
                    SelectEntity(EntityKind.None, "", -1);
                }
                return;
            }

            // Родный объект сцены: Del скрывает его (сохраняется в scene.json и применяется при загрузке)
            if (_selKind == EntityKind.NativeObject)
            {
                if (_selectedNative != null && _host != null)
                {
                    SceneStorage.PushUndo(data);
                    _host.HideNativeObject(_selectedNative);
                    SelectEntity(EntityKind.None, "", -1);
                    SetStatus("Объект скрыт и сохранён в сцену. Ctrl+Z — вернуть.");
                }
                return;
            }

            SceneStorage.PushUndo(data);
            bool changed = false;

            if (_selKind == EntityKind.RoadPath)
            {
                int i = data.roadPaths.FindIndex(x => x.id == _selOwnerId);
                if (i >= 0) { data.roadPaths.RemoveAt(i); changed = true; }
            }
            else if (_selKind == EntityKind.RoadSlab)
            {
                int i = data.roadSlabs.FindIndex(x => x.id == _selOwnerId);
                if (i >= 0) { data.roadSlabs.RemoveAt(i); changed = true; }
            }
            else if (_selKind == EntityKind.WirePath)
            {
                int i = data.wirePaths.FindIndex(x => x.id == _selOwnerId);
                if (i >= 0) { data.wirePaths.RemoveAt(i); changed = true; }
            }
            else if (_selKind == EntityKind.WireNode)
            {
                WirePathData wp = FindWirePath(data, _selOwnerId);
                if (wp != null && _selIndex >= 0 && _selIndex < wp.nodes.Count)
                {
                    wp.nodes.RemoveAt(_selIndex);
                    if (wp.nodes.Count == 0) data.wirePaths.Remove(wp);
                    changed = true;
                }
            }
            else if (_selKind == EntityKind.WireSwitch)
            {
                int i = data.wireSwitches.FindIndex(x => x.id == _selOwnerId);
                if (i >= 0) { data.wireSwitches.RemoveAt(i); changed = true; }
            }
            else if (_selKind == EntityKind.SceneObject)
            {
                int i = data.objects.FindIndex(x => x.id == _selOwnerId);
                if (i >= 0) { data.objects.RemoveAt(i); changed = true; }
            }
            else if (_selKind == EntityKind.Stop)
            {
                int i = data.stops.FindIndex(x => x.id == _selOwnerId);
                if (i >= 0) { data.stops.RemoveAt(i); changed = true; }
            }
            else if (_selKind == EntityKind.RouteWaypoint)
            {
                RouteData rd = FindRoute(data, _selOwnerId);
                if (rd != null && _selIndex >= 0 && _selIndex < rd.points.Count)
                {
                    rd.points.RemoveAt(_selIndex);
                    if (rd.points.Count == 0) data.routes.Remove(rd);
                    changed = true;
                }
            }

            if (changed)
            {
                SelectEntity(EntityKind.None, "", -1);
                _host.RebuildGeometryOnly(true);
                SetStatus("Удалено.");
            }
        }

        // ───────────────────────── IMGUI ─────────────────────────

        private void InitStyles()
        {
            if (_badgeStyle != null) return;
            _badgeStyle = new GUIStyle(GUI.skin.box);
            _badgeStyle.alignment = TextAnchor.MiddleLeft;
            _badgeStyle.fontSize = 12;
            _badgeStyle.padding = new RectOffset(8, 8, 4, 4);

            _headerStyle = new GUIStyle(GUI.skin.label);
            _headerStyle.fontStyle = FontStyle.Bold;
            _headerStyle.fontSize = 13;

            _subStyle = new GUIStyle(GUI.skin.label);
            _subStyle.fontSize = 11;
            _subStyle.wordWrap = true;
        }

        private void OnGUI()
        {
            if (_host == null) return;
            InitStyles();
            // Клик в 3D-мир (вне окна редактора) снимает фокус с текстовых полей — иначе после
            // правки числа в поле Ctrl+Z/Ctrl+X продолжали бы считаться «вводом текста».
            if (_windowOpen && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)))
            {
                Vector2 guiMouseNow = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                if (!_windowRect.Contains(guiMouseNow)) GUI.FocusControl(null);
            }
            // Отслеживаем, реально ли фокус в текстовом поле (у полей есть имена через SetNextControlName).
            _textInputActive = IsTypingInField();

            // Лаунчер карт прямо в главном меню игры (друг запускает карту в 1 клик, минуя редактор!)
            int activeIdx = SceneManager.GetActiveScene().buildIndex;
            if (!_host.IsInCustomScene && activeIdx == 1 && !_windowOpen && _sceneList.Count > 0)
            {
                DrawMainMenuLauncher();
            }

            // В режиме редактора рисуем 3-осевой гизмо Blender (X красный / Y зелёный / Z синий)
            // ДО GUI.Window, чтобы стрелки всегда были поверх 3D-мира, но под окном интерфейса.
            if (_host.IsInCustomScene && _host.IsEditMode && !_host.IsBuilding)
            {
                GizmoSnapshot snap;
                bool hasTarget = _host.TryGetGizmoSnapshot(_selKind, _selOwnerId, _selIndex, out snap);
                _gizmo.Draw(_host.EditorCamera, hasTarget, snap);
                DrawEditToolbar();
            }

            // Подсказка-баннер для мастера стрелок в 3 клика прямо над 3D-миром
            if (_host.IsInCustomScene && _host.IsEditMode && !_host.IsBuilding && _tool == EditorTool.WireSwitch)
            {
                string stepTxt = _swPickStep == 0
                    ? "Стрелка [1/3]: нажмите кубик ВХОДА (откуда подъезжает ТС)"
                    : (_swPickStep == 1
                        ? "Стрелка [2/3]: нажмите кубик ПРАВОГО выхода"
                        : "Стрелка [3/3]: нажмите кубик ЛЕВОГО выхода");
                float bw = Mathf.Min(640f, Screen.width - 20f);
                var br = new Rect((Screen.width - bw) * 0.5f, 48f, bw, 34f);
                GUILayout.BeginArea(br, GUI.skin.box);
                GUILayout.BeginHorizontal();
                GUILayout.Label(stepTxt, _headerStyle);
                if (GUILayout.Button(_swPickBackMode ? "2→1" : "1→2", GUILayout.Width(48f), GUILayout.Height(22f)))
                    _swPickBackMode = !_swPickBackMode;
                if (GUILayout.Button("Отмена", GUILayout.Width(68f), GUILayout.Height(22f)))
                {
                    CancelSwitchWizard();
                    _tool = EditorTool.Select;
                }
                GUILayout.EndHorizontal();
                GUILayout.EndArea();
            }

            // Компактный статус-бейдж внутри пользовательской сцены (в standalone play-only режиме — скрыт!)
            if (_host.IsInCustomScene && !_windowOpen && !_standalonePlayMode)
            {
                string mode = _host.IsEditMode ? "РЕДАКТОР" : "ИГРА";
                string sName = _host.ActiveSceneData != null ? _host.ActiveSceneData.name : "?";
                string text = string.Format(
                    "[{0}] {1} | Штанги: {2} | F10 меню | F11 {3}",
                    mode, sName, _host.GetPolesStatusText(),
                    _host.IsEditMode ? "ехать" : "редактор");
                GUI.Box(new Rect(14f, Screen.height - 40f, 520f, 26f), text, _badgeStyle);
            }

            if (!_windowOpen) return;

            // Если друг открыл карту "Только игра" — показываем только компактную карточку выхода вместо редактора
            if (_host.IsInCustomScene && _activeMapPlayOnly)
            {
                float mw = 300f;
                float mh = 156f;
                var mr = new Rect((Screen.width - mw) * 0.5f, 80f, mw, mh);
                GUI.Window(982412, mr, DrawPlayOnlyMiniWindow, "Пользовательская карта");
                return;
            }

            // Не даём окну уехать за пределы экрана или накрыть верхнюю панель
            _windowRect.width = Mathf.Min(430f, Mathf.Max(360f, Screen.width - 20f));
            _windowRect.height = Mathf.Min(760f, Mathf.Max(520f, Screen.height - 20f));
            _windowRect.x = Mathf.Clamp(_windowRect.x, 4f, Mathf.Max(4f, Screen.width - _windowRect.width - 4f));
            float minY = (_host.IsInCustomScene && _host.IsEditMode && Screen.width < 1180f) ? 48f : 4f;
            _windowRect.y = Mathf.Clamp(_windowRect.y, minY, Mathf.Max(minY, Screen.height - _windowRect.height - 4f));

            _windowRect = GUI.Window(
                982410,
                _windowRect,
                DrawWindow,
                _host.IsInCustomScene && _host.ActiveSceneData != null
                    ? ("MTS SceneEditor — " + _host.ActiveSceneData.name + (_host.IsEditMode ? " [РЕДАКТОР]" : " [ИГРА]"))
                    : "MTS SceneEditor 1.0 (F10 закрыть)");
        }

        private void DrawEditToolbar()
        {
            float w = 708f;
            float x;
            if (_windowOpen && Screen.width - (_windowRect.xMax + 14f) >= w)
            {
                // Размещаем справа от окна редактора — 0 px перекрытия даже на 1280x720!
                x = _windowRect.xMax + 10f;
            }
            else if (_windowOpen && _windowRect.x - 14f >= w)
            {
                x = _windowRect.x - w - 10f;
            }
            else
            {
                x = Mathf.Max(8f, (Screen.width - w) * 0.5f);
            }
            w = Mathf.Min(w, Mathf.Max(300f, Screen.width - x - 8f));
            _toolbarRect = new Rect(x, 8f, w, 34f);

            GUILayout.BeginArea(_toolbarRect, GUI.skin.box);
            GUILayout.BeginHorizontal();

            GizmoModeBtn(GizmoMode.Move, "1/G Двиг");
            GizmoModeBtn(GizmoMode.Rotate, "2/R Повор");
            GizmoModeBtn(GizmoMode.Scale, "3 Разм");
            GizmoModeBtn(GizmoMode.All, "4 Всё");

            GUILayout.Space(6f);
            string snapLbl = _gizmo.MoveSnap <= 0f ? "Шаг: выкл" : ("Шаг: " + _gizmo.MoveSnap.ToString("0.#", CultureInfo.InvariantCulture) + "м");
            if (GUILayout.Button(snapLbl, GUILayout.Width(80f), GUILayout.Height(24f)))
            {
                if (_gizmo.MoveSnap <= 0f) { _gizmo.MoveSnap = 0.5f; _gizmo.RotateSnap = 15f; }
                else if (_gizmo.MoveSnap < 0.9f) { _gizmo.MoveSnap = 1f; _gizmo.RotateSnap = 15f; }
                else if (_gizmo.MoveSnap < 4.9f) { _gizmo.MoveSnap = 5f; _gizmo.RotateSnap = 45f; }
                else { _gizmo.MoveSnap = 0f; _gizmo.RotateSnap = 0f; }
            }

            if (GUILayout.Button("Выбор", GUILayout.Width(54f), GUILayout.Height(24f))) _tool = EditorTool.Select;
            if (GUILayout.Button("Сохр", GUILayout.Width(48f), GUILayout.Height(24f))) SaveActiveScene();
            if (GUILayout.Button("▶ Ехать", GUILayout.Width(68f), GUILayout.Height(24f)))
            {
                SwitchEditMode(false);
            }

            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void GizmoModeBtn(GizmoMode mode, string label)
        {
            Color prev = GUI.backgroundColor;
            if (_gizmo.Mode == mode) GUI.backgroundColor = new Color(1f, 0.85f, 0.32f);
            if (GUILayout.Button(label, GUILayout.Height(24f)))
            {
                _gizmo.Mode = mode;
            }
            GUI.backgroundColor = prev;
        }

        private void DrawWindow(int id)
        {
            string curFocus = GUI.GetNameOfFocusedControl();
            if (curFocus != _lastBufFocus)
            {
                _numBuf.Clear();
                _lastBufFocus = curFocus;
            }
            GUILayout.BeginVertical();

            // Панель вкладок с кнопками "← Назад" и навигацией
            GUILayout.BeginHorizontal();
            GUI.enabled = _navHistory.Count > 0 || _tab != EditorTab.Scenes;
            if (GUILayout.Button("←", GUILayout.Width(28f), GUILayout.Height(24f))) NavigateBack();
            GUI.enabled = true;
            if (TabButton("Сцены", _tab == EditorTab.Scenes)) NavigateToTab(EditorTab.Scenes);
            GUI.enabled = _host.IsInCustomScene;
            if (TabButton("Инстр.", _tab == EditorTab.Tools)) NavigateToTab(EditorTab.Tools);
            if (TabButton("Инсп.", _tab == EditorTab.Inspector)) NavigateToTab(EditorTab.Inspector);
            if (TabButton("Мир/ТС", _tab == EditorTab.World)) NavigateToTab(EditorTab.World);
            GUI.enabled = true;
            if (GUILayout.Button("✕", GUILayout.Width(28f), GUILayout.Height(24f)))
            {
                _windowOpen = false;
            }
            GUILayout.EndHorizontal();

            // Быстрые кнопки режима
            if (_host.IsInCustomScene)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(_host.IsEditMode ? "▶ Ехать (F11)" : "✎ Редактор (F11)", GUILayout.Height(26f)))
                {
                    SwitchEditMode(!_host.IsEditMode);
                }
                if (GUILayout.Button("Сохранить", GUILayout.Width(88f), GUILayout.Height(26f))) SaveActiveScene();
                GUI.enabled = SceneStorage.CanUndo;
                if (GUILayout.Button("Отмена", GUILayout.Width(68f), GUILayout.Height(26f)))
                {
                    SceneData prev = SceneStorage.PopUndo();
                    if (prev != null) ApplyRestoredData(prev);
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(4f);

            switch (_tab)
            {
                case EditorTab.Scenes: DrawScenesTab(); break;
                case EditorTab.Tools: DrawToolsTab(); break;
                case EditorTab.Inspector: DrawInspectorTab(); break;
                case EditorTab.World: DrawWorldTab(); break;
            }

            GUILayout.FlexibleSpace();
            string statusLine = _statusTimer > 0f ? _statusMessage : _host.LastStatus;
            if (!string.IsNullOrEmpty(statusLine))
            {
                GUILayout.Box(statusLine, _badgeStyle, GUILayout.ExpandWidth(true));
            }

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
        }

        private bool TabButton(string label, bool active)
        {
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.45f, 0.78f, 1f);
            bool clicked = GUILayout.Button(label, GUILayout.Height(24f));
            GUI.backgroundColor = prev;
            return clicked && !active;
        }

        private bool SelectableChip(string label, bool active)
        {
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.48f, 0.85f, 0.56f);
            bool clicked = GUILayout.Button(label, GUILayout.Height(22f));
            GUI.backgroundColor = prev;
            return clicked;
        }

        private void DrawScenesTab()
        {
            GUILayout.Label("Список пользовательских сцен:", _headerStyle);
            _scrollScenes = GUILayout.BeginScrollView(_scrollScenes, GUILayout.Height(190f));
            for (int i = 0; i < _sceneList.Count; i++)
            {
                string nm = _sceneList[i];
                bool sel = nm == _selectedSceneListName;
                Color prev = GUI.backgroundColor;
                if (sel) GUI.backgroundColor = new Color(0.5f, 0.9f, 0.6f);
                if (GUILayout.Button(nm, GUILayout.Height(24f))) _selectedSceneListName = nm;
                GUI.backgroundColor = prev;
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            GUI.enabled = !string.IsNullOrEmpty(_selectedSceneListName);
            if (GUILayout.Button("▶ Войти и ехать", GUILayout.Height(30f))) EnterSelectedScene(false);
            if (GUILayout.Button("✎ Войти в редактор", GUILayout.Height(30f))) EnterSelectedScene(true);
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Обновить")) RefreshSceneList();
            GUI.enabled = !string.IsNullOrEmpty(_selectedSceneListName);
            if (GUILayout.Button("Дублировать"))
            {
                string err;
                string dup = SceneStorage.Duplicate(_selectedSceneListName, _selectedSceneListName + "_copy", out err);
                if (dup != null) { RefreshSceneList(); _selectedSceneListName = dup; SetStatus("Создана копия: " + dup); }
                else SetStatus(err);
            }
            if (GUILayout.Button("Удалить"))
            {
                SceneStorage.Delete(_selectedSceneListName);
                _selectedSceneListName = "";
                RefreshSceneList();
                SetStatus("Сцена удалена.");
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            GUILayout.Label("Создать новую сцену:", _headerStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Имя:", GUILayout.Width(42f));
            GUI.SetNextControlName("tf_newscenename");
            _newSceneName = GUILayout.TextField(_newSceneName);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Демо-полигон (овал+КС)", GUILayout.Height(26f)))
            {
                SceneData s = DemoSceneFactory.CreateDemoPoligon(_newSceneName);
                SceneStorage.Save(s);
                RefreshSceneList();
                _selectedSceneListName = s.name;
                SetStatus("Создан демо-полигон: " + s.name);
            }
            if (GUILayout.Button("Пустая сетка", GUILayout.Height(26f)))
            {
                SceneData s = DemoSceneFactory.CreateEmptyGrid(_newSceneName);
                SceneStorage.Save(s);
                RefreshSceneList();
                _selectedSceneListName = s.name;
                SetStatus("Создана сетка: " + s.name);
            }
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Старый город (_OldCity) с нашей КС", GUILayout.Height(26f)))
            {
                string nm = string.IsNullOrEmpty(_newSceneName) || _newSceneName == "MyMap" ? "OldCity_Custom" : _newSceneName;
                SceneData s = DemoSceneFactory.CreateOldCityBase(nm);
                SceneStorage.Save(s);
                RefreshSceneList();
                _selectedSceneListName = s.name;
                SetStatus("Создана карта на базе Старого города: " + s.name + " (КС заменится на нашу при входе)");
            }

            GUILayout.Space(8f);
            GUILayout.Label("Поделиться картой (.mtsmap — один файл):", _headerStyle);
            _exportPlayOnly = GUILayout.Toggle(_exportPlayOnly, "Только игра (скрыть редактор у друга)");
            GUILayout.BeginHorizontal();
            GUI.enabled = !string.IsNullOrEmpty(_selectedSceneListName);
            if (GUILayout.Button("📤 Экспорт .mtsmap", GUILayout.Height(26f)))
            {
                string err;
                SceneData toExport = (_host.IsInCustomScene && _host.ActiveSceneData != null && _host.ActiveSceneData.name == _selectedSceneListName)
                    ? _host.ActiveSceneData
                    : SceneStorage.Load(_selectedSceneListName, out err);
                if (toExport != null)
                {
                    string outPath;
                    string expErr;
                    if (MapPackage.Export(toExport, _exportPlayOnly, out outPath, out expErr))
                    {
                        SetStatus("Экспортировано: " + System.IO.Path.GetFileName(outPath) + (_exportPlayOnly ? " [Только игра]" : ""));
                        LogMsg("[MapPkg] Экспорт: " + outPath);
                        SceneStorage.OpenFolder(SceneStorage.CustomMapsFolder);
                    }
                    else SetStatus(expErr);
                }
                else SetStatus("Не удалось загрузить сцену для экспорта.");
            }
            GUI.enabled = true;
            if (GUILayout.Button("📥 Импорт CustomMaps", GUILayout.Height(26f)))
            {
                int imp = MapPackage.ScanAndAutoImport(LogMsg);
                RefreshSceneList();
                SetStatus(imp > 0 ? ("Импортировано карт: " + imp) : "Новых .mtsmap в CustomMaps не найдено.");
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            if (_host.IsInCustomScene)
            {
                if (GUILayout.Button("Перезагрузить геометрию сцены")) _host.RebuildGeometryOnly(true);
                if (GUILayout.Button("← Выйти в главное меню"))
                {
                    _activeMapPlayOnly = false;
                    _standalonePlayMode = false;
                    _host.ReturnToMainMenu();
                    _windowOpen = true;
                    _tab = EditorTab.Scenes;
                }
            }
            GUILayout.Label("Папка сцен: " + SceneStorage.RootFolder, _subStyle);
            GUILayout.Label("Карты .mtsmap: " + SceneStorage.CustomMapsFolder, _subStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("CustomSceneObjects"))
            {
                if (!SceneStorage.OpenFolder(SceneStorage.ObjectsFolder))
                    SetStatus("Папка: " + SceneStorage.ObjectsFolder);
            }
            if (GUILayout.Button("CustomMaps"))
            {
                if (!SceneStorage.OpenFolder(SceneStorage.CustomMapsFolder))
                    SetStatus("Папка: " + SceneStorage.CustomMapsFolder);
            }
            GUILayout.EndHorizontal();
            GUILayout.Label("Хоткеи: F10 меню | F11 редактор/игра | 1/G двигать | 2/R вращать | 3 размер", _subStyle);
            GUILayout.Label("Буфер: Ctrl+C копировать | Ctrl+V вставить | Ctrl+X вырезать | Ctrl+D дубль | Ctrl+Z отмена | Ctrl+S сохранить", _subStyle);
        }

        private void DrawMainMenuLauncher()
        {
            float w = 290f;
            float h = Mathf.Min(320f, 94f + _sceneList.Count * 30f);
            _menuLauncherRect = new Rect(Screen.width - w - 16f, 16f, w, h);
            GUI.Box(_menuLauncherRect, "Пользовательские карты");
            GUILayout.BeginArea(new Rect(_menuLauncherRect.x + 8f, _menuLauncherRect.y + 24f, w - 16f, h - 32f));
            _scrollMenuMaps = GUILayout.BeginScrollView(_scrollMenuMaps);
            for (int i = 0; i < _sceneList.Count; i++)
            {
                string sn = _sceneList[i];
                bool po = SceneStorage.IsPlayOnlyScene(sn);
                GUILayout.BeginHorizontal();
                GUILayout.Label(po ? (sn + " [игра]") : sn, GUILayout.ExpandWidth(true));
                if (GUILayout.Button("▶ Играть", GUILayout.Width(76f), GUILayout.Height(24f)))
                {
                    _selectedSceneListName = sn;
                    EnterSelectedScene(false, true);
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            GUILayout.Label("Положить .mtsmap в CustomMaps  |  F10 редактор", _subStyle);
            GUILayout.EndArea();
        }

        private void DrawPlayOnlyMiniWindow(int id)
        {
            string sn = _host != null && _host.ActiveSceneData != null ? _host.ActiveSceneData.name : "?";
            GUILayout.Label("Карта: " + sn + " (режим только игры)", _headerStyle);
            GUILayout.Label("Штанги: " + (_host != null ? _host.GetPolesStatusText() : "?"));
            GUILayout.Space(8f);
            if (GUILayout.Button("← Выйти в главное меню", GUILayout.Height(30f)))
            {
                _activeMapPlayOnly = false;
                _standalonePlayMode = false;
                _windowOpen = false;
                if (_host != null) _host.ReturnToMainMenu();
            }
            if (GUILayout.Button("Закрыть (F10)", GUILayout.Height(26f)))
            {
                _windowOpen = false;
            }
        }

        private void EnterSelectedScene(bool editMode)
        {
            EnterSelectedScene(editMode, false);
        }

        private void EnterSelectedScene(bool editMode, bool standaloneLaunch)
        {
            string err;
            SceneData data = SceneStorage.Load(_selectedSceneListName, out err);
            if (data == null)
            {
                SetStatus(err);
                return;
            }
            bool isPlayOnly = SceneStorage.IsPlayOnlyScene(data.name);
            if (editMode && isPlayOnly)
            {
                SetStatus("Эта карта экспортирована в режиме 'Только игра'.");
                return;
            }
            _activeMapPlayOnly = isPlayOnly;
            _standalonePlayMode = standaloneLaunch || isPlayOnly;
            SceneStorage.ClearUndo();
            SelectEntity(EntityKind.None, "", -1);
            _activeRoadId = data.roadPaths.Count > 0 ? data.roadPaths[0].id : "";
            _activeWireId = data.wirePaths.Count > 0 ? data.wirePaths[0].id : "";
            _activeRouteId = data.routes.Count > 0 ? data.routes[0].id : "";
            _host.EnterScene(data, editMode);
            if (!editMode) _windowOpen = false;
            else _tab = EditorTab.Tools;
            SetStatus("Загрузка '" + data.name + "'...");
        }

        private void DrawToolsTab()
        {
            if (!_host.IsEditMode)
            {
                GUILayout.Label("Чтобы кликать и редактировать объекты в 3D, перейдите в режим редактора (F11).", _subStyle);
                if (GUILayout.Button("✎ Включить режим редактора", GUILayout.Height(32f)))
                {
                    SwitchEditMode(true);
                }
                return;
            }

            GUILayout.Label("Камера: ПКМ + WASD/QE | Shift быстрее | Колесо — скорость (" + _camSpeed.ToString("0") + ")", _subStyle);
            GUILayout.Label("Буфер обмена: Ctrl+C / Ctrl+V / Ctrl+X / Ctrl+D (дубль) | Ctrl+Z — отмена, Ctrl+S — сохранить", _subStyle);
            GUILayout.Label("Опоры КС: клик по оранжевому кубику — выбрать; 2/R — вращать, 1/G — двигать; Del — удалить; [ и ] — поворот на 15°.", _subStyle);
            GUILayout.Space(4f);
            GUILayout.Label("Активный инструмент (ЛКМ по сцене):", _headerStyle);

            DrawToolRow(EditorTool.Select, "Выбор", EditorTool.Spawn, "Спавн (ТС)");
            DrawToolRow(EditorTool.RoadChain, "+ Дорога (цепь)", EditorTool.RoadSlab, "+ Плита / Рампа");
            GUILayout.BeginHorizontal();
            if (ToolBtn(EditorTool.WireChain, "+ Провод КС")) _tool = EditorTool.WireChain;
            if (ToolBtn(EditorTool.WireSwitch, "+ Стрелка (3 клика)")) StartSwitchWizard("", false);
            GUILayout.EndHorizontal();
            DrawToolRow(EditorTool.Object, "+ Из игры / OBJ", EditorTool.Stop, "+ Остановка");
            DrawToolRow(EditorTool.RouteWaypoint, "+ Точка маршрута (ИИ)", EditorTool.Scatter, "🌲 Разбросать деревья");
            GUILayout.BeginHorizontal();
            if (ToolBtn(EditorTool.Intersection, "+ Перекрёсток")) _tool = EditorTool.Intersection;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("⇄ Стрелка назад (2→1)", GUILayout.Height(28f))) StartSwitchWizard("", true);
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            SceneData data = _host.ActiveSceneData;

            if (_tool == EditorTool.RoadChain && data != null)
            {
                GUILayout.Label("Настройки цепочки дороги:", _headerStyle);
                RoadPathData cur = FindRoadPath(data, _activeRoadId);
                GUILayout.Label("Активная дорога: " + (cur != null ? cur.name + " (" + cur.points.Count + " т.)" : "будет создана"));
                if (GUILayout.Button("Начать новую дорогу")) _activeRoadId = "";
                if (cur != null)
                {
                    if (GUILayout.Button("Протянуть КС (WireL/WireR) над этой дорогой")) GenerateWiresFromRoad(data, cur);
                    if (GUILayout.Button("Создать маршрут (ИИ) по этой дороге")) GenerateRouteFromRoad(data, cur);
                }
            }
            else if (_tool == EditorTool.RoadSlab)
            {
                GUILayout.Label("Параметры плиты / рампы:", _headerStyle);
                GUILayout.BeginHorizontal();
                if (SelectableChip("Плита", _placeSlabKind == "slab")) _placeSlabKind = "slab";
                if (SelectableChip("Рампа", _placeSlabKind == "ramp")) _placeSlabKind = "ramp";
                if (SelectableChip("Перекрёсток", _placeSlabKind == "intersection")) _placeSlabKind = "intersection";
                GUILayout.EndHorizontal();
                _placeSlabWidth = FloatSlider("Ширина", _placeSlabWidth, 2f, 40f);
                _placeSlabLength = FloatSlider("Длина", _placeSlabLength, 2f, 60f);
            }
            else if (_tool == EditorTool.WireSwitch && data != null)
            {
                GUILayout.Label("Мастер стрелки в 3 клика:", _headerStyle);
                GUILayout.Label(
                    _swPickStep == 0
                        ? "Шаг 1/3: кликните кубик ВХОДА (зелёный) — откуда подъезжает ТС."
                        : (_swPickStep == 1
                            ? "Шаг 2/3: кликните кубик ПРАВОГО выхода (оранжевый)."
                            : "Шаг 3/3: кликните кубик ЛЕВОГО выхода (жёлтый)."),
                    _subStyle);
                _swPickBackMode = GUILayout.Toggle(_swPickBackMode, "Обратная стрелка (2→1, назад)");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Сбросить выбор")) StartSwitchWizard(_swEditTargetId, _swPickBackMode);
                if (GUILayout.Button("Отмена")) { CancelSwitchWizard(); _tool = EditorTool.Select; }
                GUILayout.EndHorizontal();
            }
            else if (_tool == EditorTool.WireChain && data != null)
            {
                GUILayout.Label("Параметры контактной сети (MTS: +3.44 м, 0.34 м):", _headerStyle);
                _placeWireHeight = FloatSlider("Высота над кликом", _placeWireHeight, 2.5f, 6.0f);
                WirePathData cur = FindWirePath(data, _activeWireId);
                GUILayout.Label("Активная линия: " + (cur != null ? cur.name + " (" + cur.nodes.Count + " узлов)" : "будет создана"));
                if (GUILayout.Button("Начать новую линию КС")) _activeWireId = "";
                if (cur != null && cur.nodes.Count > 0 && GUILayout.Button("Удалить последний узел"))
                {
                    SceneStorage.PushUndo(data);
                    cur.nodes.RemoveAt(cur.nodes.Count - 1);
                    _host.RebuildGeometryOnly(true);
                }
            }
            else if (_tool == EditorTool.Scatter)
            {
                GUILayout.Label("Разброс деревьев по территории:", _headerStyle);
                _scatterCount = Mathf.RoundToInt(FloatSlider("Количество", _scatterCount, 1f, 100f));
                _scatterRadius = FloatSlider("Радиус (м)", _scatterRadius, 2f, 80f);
                _scatterMinScale = FloatSlider("Мин. масштаб", _scatterMinScale, 0.3f, 2.5f);
                _scatterMaxScale = FloatSlider("Макс. масштаб", _scatterMaxScale, 0.3f, 3.5f);
                GUILayout.Label("Порода:", _headerStyle);
                GUILayout.BeginHorizontal();
                if (SelectableChip("Своё дерево", !_scatterUseNative)) _scatterUseNative = false;
                if (SelectableChip("Модель из игры", _scatterUseNative)) _scatterUseNative = true;
                GUILayout.EndHorizontal();
                if (_scatterUseNative && data != null)
                {
                    // Список нативных деревьев (ёлка/дерево/тополь) — берём из доступных моделей.
                    bool foundSel = false;
                    GUILayout.BeginHorizontal();
                    for (int i = 0; i < _host.AvailableNativeModels.Count; i++)
                    {
                        NativeTemplateInfo t = _host.AvailableNativeModels[i];
                        if (!t.isVegetation) continue;
                        if (SelectableChip(t.label, _scatterNativeKey == t.key)) _scatterNativeKey = t.key;
                        if (_scatterNativeKey == t.key) foundSel = true;
                    }
                    GUILayout.EndHorizontal();
                    if (!foundSel && _host.AvailableNativeModels.Count > 0)
                        GUILayout.Label("Выберите дерево из списка (категория «Растительность»).", _subStyle);
                }
                GUILayout.Label("ЛКМ по земле — посеять деревья в радиусе.", _subStyle);
            }
            else if (_tool == EditorTool.Intersection)
            {
                GUILayout.Label("Перекрёсток дорог:", _headerStyle);
                _intersectionSize = FloatSlider("Размер (м)", _intersectionSize, 4f, 40f);
                _intersectionSlabHeight = FloatSlider("Толщина", _intersectionSlabHeight, 0.1f, 1f);
                _intersectionPad = FloatSlider("Запас к ширине дорог", _intersectionPad, 0f, 4f);
                _intersectionAutoDetect = GUILayout.Toggle(_intersectionAutoDetect, "Авто-привязка к ближайшему пересечению дорог");
                GUILayout.Label("ЛКМ по месту пересечения дорог — поставить плиту-перекрёсток.", _subStyle);
                if (data != null && data.roadPaths.Count >= 2 && GUILayout.Button("⚡ Найти все пересечения дорог и поставить перекрёстки"))
                {
                    SceneStorage.PushUndo(data);
                    int made = CreateIntersectionsAllRoads(data);
                    SetStatus(made > 0 ? ("Создано перекрёстков: " + made) : "Пересечений дорог не найдено.");
                }
            }
            else if (_tool == EditorTool.Object)
            {
                RefreshAssetsCache(false);
                GUILayout.Label("Источник объекта:", _headerStyle);
                GUILayout.BeginHorizontal();
                if (KindTabBtn("Из игры", _placeObjKind == "native")) _placeObjKind = "native";
                if (KindTabBtn("Свои .obj", _placeObjKind == "obj")) _placeObjKind = "obj";
                GUILayout.EndHorizontal();

                string[] kinds = new string[] { "building", "cube", "platform", "cylinder", "ramp", "pole", "tree", "lightpost" };
                for (int i = 0; i < kinds.Length; i += 4)
                {
                    GUILayout.BeginHorizontal();
                    for (int k = i; k < Mathf.Min(i + 4, kinds.Length); k++)
                    {
                        if (SelectableChip(kinds[k], _placeObjKind == kinds[k])) _placeObjKind = kinds[k];
                    }
                    GUILayout.EndHorizontal();
                }

                if (_placeObjKind == "native")
                {
                    GUILayout.Space(4f);
                    GUILayout.Label("Модели из игры (" + _host.AvailableNativeModels.Count + " шт.):", _headerStyle);

                    // Кнопка подгрузки моделей из _OldCity (buildIndex = 2)
                    GUILayout.BeginHorizontal();
                    if (_host.IsHarvestingOldCity)
                    {
                        GUI.enabled = false;
                        GUILayout.Button("Загрузка _OldCity...", GUILayout.Height(22f));
                        GUI.enabled = true;
                    }
                    else if (!_host.IsOldCityLoaded)
                    {
                        if (GUILayout.Button("⬇ Загрузить модели из _OldCity", GUILayout.Height(22f)))
                        {
                            _host.StartHarvestOldCity();
                            SetStatus("Подгрузка моделей из сцены _OldCity...");
                        }
                    }
                    else
                    {
                        GUILayout.Label("✓ _OldCity загружен: +" + _host.OldCityModelsCount + " шт.", _subStyle);
                    }
                    GUILayout.EndHorizontal();

                    // Фильтр источника сцены (сброс прокрутки при смене!)
                    GUILayout.BeginHorizontal();
                    string[] srcs = new string[] { "Все", "_NSK 0.8", "_OldCity" };
                    for (int s = 0; s < srcs.Length; s++)
                    {
                        if (SelectableChip(srcs[s], _nativeSrcFilter == srcs[s]) && _nativeSrcFilter != srcs[s])
                        {
                            _nativeSrcFilter = srcs[s];
                            _scrollObjPicker = Vector2.zero;
                        }
                    }
                    GUILayout.EndHorizontal();

                    string newNs = TextRow("Поиск:", _nativeSearch);
                    if (newNs != _nativeSearch) { _nativeSearch = newNs; _scrollObjPicker = Vector2.zero; }

                    GUILayout.BeginHorizontal();
                    string[] cats = new string[] { "Все", "Здания", "Инфраструктура", "Растительность" };
                    for (int c = 0; c < cats.Length; c++)
                    {
                        if (SelectableChip(cats[c], _nativeCatFilter == cats[c]) && _nativeCatFilter != cats[c])
                        {
                            _nativeCatFilter = cats[c];
                            _scrollObjPicker = Vector2.zero;
                        }
                    }
                    GUILayout.EndHorizontal();

                    // Кнопки ▲ / ▼ на случай проблем с колесом мыши и динамическая высота, чтобы окно НЕ обрезало ScrollView!
                    string nf = (_nativeSearch ?? "").Trim().ToLowerInvariant();
                    var filteredNative = new List<NativeTemplateInfo>();
                    for (int i = 0; i < _host.AvailableNativeModels.Count; i++)
                    {
                        NativeTemplateInfo t = _host.AvailableNativeModels[i];
                        if (_nativeSrcFilter != "Все" && t.source != _nativeSrcFilter) continue;
                        if (_nativeCatFilter != "Все" && t.category != _nativeCatFilter) continue;
                        if (nf.Length > 0 && !t.label.ToLowerInvariant().Contains(nf) && !t.key.ToLowerInvariant().Contains(nf)) continue;
                        filteredNative.Add(t);
                    }

                    float pickH = Mathf.Clamp(_windowRect.height - 555f, 96f, 220f);
                    float maxScrollY = Mathf.Max(0f, filteredNative.Count * 26f - pickH + 10f);
                    if (_scrollObjPicker.y > maxScrollY) _scrollObjPicker.y = maxScrollY;

                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Показано: " + filteredNative.Count + " шт.", _subStyle);
                    if (GUILayout.Button("▲ Вверх", GUILayout.Width(66f), GUILayout.Height(19f)))
                        _scrollObjPicker.y = Mathf.Max(0f, _scrollObjPicker.y - 110f);
                    if (GUILayout.Button("▼ Вниз", GUILayout.Width(64f), GUILayout.Height(19f)))
                        _scrollObjPicker.y = Mathf.Min(maxScrollY, _scrollObjPicker.y + 110f);
                    GUILayout.EndHorizontal();

                    _scrollObjPicker = GUILayout.BeginScrollView(_scrollObjPicker, false, true, GUILayout.Height(pickH));
                    for (int i = 0; i < filteredNative.Count; i++)
                    {
                        NativeTemplateInfo t = filteredNative[i];
                        Color prev = GUI.backgroundColor;
                        if (_placeNativeKey == t.key) GUI.backgroundColor = new Color(0.5f, 0.9f, 0.6f);
                        if (GUILayout.Button(t.label + "  [" + t.category + "]", GUILayout.Height(22f)))
                        {
                            _placeNativeKey = t.key;
                            SetStatus("Выбрана модель из игры: " + t.label + " (ЛКМ по сцене — поставить)");
                        }
                        GUI.backgroundColor = prev;
                    }
                    if (filteredNative.Count == 0)
                    {
                        GUILayout.Label(
                            _nativeSrcFilter == "_OldCity" && !_host.IsOldCityLoaded
                                ? "Нажмите «Загрузить модели из _OldCity» выше."
                                : "Модели не найдены по текущему фильтру.",
                            _subStyle);
                    }
                    GUILayout.EndScrollView();
                }
                else if (_placeObjKind == "obj")
                {
                    GUILayout.Space(4f);
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Открыть папку объектов"))
                    {
                        if (!SceneStorage.OpenFolder(SceneStorage.ObjectsFolder))
                            SetStatus("Папка: " + SceneStorage.ObjectsFolder);
                    }
                    if (GUILayout.Button("↻ Обновить", GUILayout.Width(96f)))
                    {
                        _host.RefreshObjCaches();
                        RefreshAssetsCache(true);
                        SetStatus("Список и кеш .obj/.png обновлены.");
                    }
                    GUILayout.EndHorizontal();

                    GUILayout.BeginHorizontal();
                    GUILayout.Label("OBJ:", GUILayout.Width(36f));
                    GUI.SetNextControlName("tf_objmodel");
                    _placeObjModel = GUILayout.TextField(_placeObjModel);
                    GUILayout.EndHorizontal();

                    _scrollObjPicker = GUILayout.BeginScrollView(_scrollObjPicker, GUILayout.Height(110f));
                    for (int i = 0; i < _objFiles.Count; i++)
                    {
                        string f = _objFiles[i];
                        Color prev = GUI.backgroundColor;
                        if (_placeObjModel == f) GUI.backgroundColor = new Color(0.5f, 0.9f, 0.6f);
                        if (GUILayout.Button(f, GUILayout.Height(21f)))
                        {
                            _placeObjModel = f;
                            string autoTex = SceneStorage.FindMatchingTexture(data != null ? data.name : "", f);
                            if (!string.IsNullOrEmpty(autoTex)) _placeObjTex = autoTex;
                            SetStatus("Выбран OBJ: " + f + (string.IsNullOrEmpty(autoTex) ? "" : " + " + autoTex));
                        }
                        GUI.backgroundColor = prev;
                    }
                    if (_objFiles.Count == 0)
                    {
                        GUILayout.Label("Закиньте .obj (и .png) в:\n" + SceneStorage.ObjectsFolder, _subStyle);
                    }
                    GUILayout.EndScrollView();

                    GUILayout.BeginHorizontal();
                    GUILayout.Label("PNG:", GUILayout.Width(36f));
                    GUI.SetNextControlName("tf_objtex");
                    _placeObjTex = GUILayout.TextField(_placeObjTex);
                    if (GUILayout.Button("✕", GUILayout.Width(26f))) _placeObjTex = "";
                    GUILayout.EndHorizontal();
                    for (int i = 0; i < Mathf.Min(_pngFiles.Count, 4); i++)
                    {
                        if (GUILayout.Button(_pngFiles[i], GUILayout.Height(20f))) _placeObjTex = _pngFiles[i];
                    }
                }
            }

            GUILayout.Space(8f);
            if (data != null)
            {
                GUILayout.Label(
                    string.Format("Статистика: дорог {0}, плит {1}, линий КС {2}, стрелок {3}, объектов {4}, остановок {5}, маршрутов {6}",
                        data.roadPaths.Count, data.roadSlabs.Count, data.wirePaths.Count,
                        data.wireSwitches.Count, data.objects.Count, data.stops.Count, data.routes.Count),
                    _subStyle);
            }
        }

        private void DrawToolRow(EditorTool a, string la, EditorTool b, string lb)
        {
            GUILayout.BeginHorizontal();
            if (ToolBtn(a, la)) _tool = a;
            if (ToolBtn(b, lb)) _tool = b;
            GUILayout.EndHorizontal();
        }

        private bool ToolBtn(EditorTool t, string label)
        {
            Color prev = GUI.backgroundColor;
            if (_tool == t) GUI.backgroundColor = new Color(1f, 0.85f, 0.35f);
            bool hit = GUILayout.Button(label, GUILayout.Height(26f));
            GUI.backgroundColor = prev;
            return hit;
        }

        private static bool KindTabBtn(string label, bool active)
        {
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.45f, 0.85f, 0.65f);
            bool hit = GUILayout.Button(label, GUILayout.Height(24f));
            GUI.backgroundColor = prev;
            return hit;
        }

        // Инспектор родного объекта сцены (_OldCity и др.): путь, скрытие и подъём по иерархии
        private void DrawNativeInspector()
        {
            if (_selectedNative == null)
            {
                GUILayout.Label("Объект сцены не найден (возможно, уже скрыт).", _subStyle);
                if (GUILayout.Button("Снять выбор")) SelectEntity(EntityKind.None, "", -1);
                return;
            }

            GUILayout.Label("Родный объект сцены:\n" + SceneRuntimeHost.GetNativePath(_selectedNative), _subStyle);
            GUILayout.Space(4f);
            if (GUILayout.Button("Скрыть объект (с детьми)"))
            {
                _host.HideNativeObject(_selectedNative);
                SelectEntity(EntityKind.None, "", -1);
                SetStatus("Объект скрыт и сохранён в сцену.");
                return;
            }
            if (_selectedNative.parent != null)
            {
                if (GUILayout.Button("↑ Родитель: " + _selectedNative.parent.name))
                {
                    SelectEntity(EntityKind.NativeObject, SceneRuntimeHost.GetNativePath(_selectedNative.parent), -1);
                    SetStatus("Выбран родитель: " + _selectedNative.name);
                    return;
                }
            }
            GUILayout.Label("Del — тоже скрывает объект.", _subStyle);
            if (GUILayout.Button("Снять выбор")) SelectEntity(EntityKind.None, "", -1);
        }

        private void DrawInspectorTab()
        {
            SceneData data = _host.ActiveSceneData;
            if (data == null) return;

            _scrollInspector = GUILayout.BeginScrollView(_scrollInspector, GUILayout.Height(270f));

            if (_selKind == EntityKind.Ground) DrawGroundInspector(data.ground);
            else if (_selKind == EntityKind.RoadPath) DrawRoadPathInspector(data, FindRoadPath(data, _selOwnerId));
            else if (_selKind == EntityKind.RoadSlab) DrawRoadSlabInspector(data, FindRoadSlab(data, _selOwnerId));
            else if (_selKind == EntityKind.WirePath || _selKind == EntityKind.WireNode) DrawWireInspector(data, FindWirePath(data, _selOwnerId));
            else if (_selKind == EntityKind.WireSwitch) DrawSwitchInspector(data, FindSwitch(data, _selOwnerId));
            else if (_selKind == EntityKind.SceneObject) DrawObjectInspector(data, FindObject(data, _selOwnerId));
            else if (_selKind == EntityKind.Stop) DrawStopInspector(data, FindStop(data, _selOwnerId));
            else if (_selKind == EntityKind.RouteWaypoint) DrawRouteInspector(data, FindRoute(data, _selOwnerId));
            else if (_selKind == EntityKind.Spawn) DrawSpawnFields(data.spawn);
            else if (_selKind == EntityKind.WirePole) DrawPoleInspector();
            else if (_selKind == EntityKind.NativeObject) DrawNativeInspector();
            else GUILayout.Label("Ничего не выбрано. Кликните объект инструментом «Выбор» или выберите из списка ниже.", _subStyle);

            GUILayout.EndScrollView();

            GUILayout.Space(4f);
            GUILayout.Label("Элементы сцены:", _headerStyle);
            _scrollObjectList = GUILayout.BeginScrollView(_scrollObjectList, GUILayout.Height(175f));

            if (GUILayout.Button("• Земля (Ground)")) SelectEntity(EntityKind.Ground, "ground", -1);
            if (GUILayout.Button("• Точка спавна (" + data.spawn.trolleyModel + ")")) SelectEntity(EntityKind.Spawn, "spawn", -1);
            for (int i = 0; i < data.roadPaths.Count; i++)
                if (GUILayout.Button("Дорога: " + data.roadPaths[i].name)) SelectEntity(EntityKind.RoadPath, data.roadPaths[i].id, i);
            for (int i = 0; i < data.roadSlabs.Count; i++)
                if (GUILayout.Button("Плита: " + data.roadSlabs[i].name)) SelectEntity(EntityKind.RoadSlab, data.roadSlabs[i].id, i);
            for (int i = 0; i < data.wirePaths.Count; i++)
                if (GUILayout.Button("КС: " + data.wirePaths[i].name + " (" + data.wirePaths[i].nodes.Count + ")")) SelectEntity(EntityKind.WirePath, data.wirePaths[i].id, i);
            for (int i = 0; i < data.wireSwitches.Count; i++)
                if (GUILayout.Button("Стрелка: " + data.wireSwitches[i].name)) SelectEntity(EntityKind.WireSwitch, data.wireSwitches[i].id, i);
            for (int i = 0; i < data.stops.Count; i++)
                if (GUILayout.Button("Остановка: " + data.stops[i].name)) SelectEntity(EntityKind.Stop, data.stops[i].id, i);
            for (int i = 0; i < data.routes.Count; i++)
                if (GUILayout.Button("Маршрут: " + data.routes[i].name + " (" + data.routes[i].points.Count + ")")) SelectEntity(EntityKind.RouteWaypoint, data.routes[i].id, 0);
            for (int i = 0; i < data.objects.Count; i++)
                if (GUILayout.Button("Объект: " + data.objects[i].name + " [" + data.objects[i].kind + "]")) SelectEntity(EntityKind.SceneObject, data.objects[i].id, i);

            GUILayout.EndScrollView();
        }

        private void DrawGroundInspector(GroundData g)
        {
            if (_host != null && _host.ActiveSceneData != null && _host.ActiveSceneData.baseMap == "_OldCity")
            {
                GUILayout.Label("Земля (Старый город — _OldCity)", _headerStyle);
                GUILayout.Label("На карте Старого города используются родной рельеф, газоны и дороги.", _subStyle);
                GUILayout.Label("Плоская земля редактора принудительно отключена, чтобы не перекрывать улицы.", _subStyle);
                return;
            }
            RefreshAssetsCache(false);
            GUILayout.Label("Земля (Ground)", _headerStyle);
            g.enabled = GUILayout.Toggle(g.enabled, "Включена");

            GUILayout.Label("Текстура земли (встроенные пресеты):", _subStyle);
            GUILayout.BeginHorizontal();
            GroundPresetBtn(g, "grass", "Трава", new Col4(0.32f, 0.46f, 0.24f, 1f), 48f, false);
            GroundPresetBtn(g, "concrete", "Бетон", new Col4(0.56f, 0.58f, 0.56f, 1f), 40f, false);
            GroundPresetBtn(g, "asphalt", "Асфальт", new Col4(0.28f, 0.29f, 0.31f, 1f), 50f, false);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GroundPresetBtn(g, "gravel", "Гравий", new Col4(0.52f, 0.46f, 0.36f, 1f), 48f, false);
            GroundPresetBtn(g, "grid", "Сетка", new Col4(0.32f, 0.36f, 0.34f, 1f), 40f, true);
            GroundPresetBtn(g, "none", "Цвет", new Col4(0.30f, 0.44f, 0.27f, 1f), 40f, false);
            GUILayout.EndHorizontal();

            g.showGrid = GUILayout.Toggle(g.showGrid, "Накладывать сетку поверх");
            DrawGameTexturePicker(g.gameTextureKey, k => { g.gameTextureKey = k; g.color = new Col4(1f, 1f, 1f, 1f); _host.RebuildGeometryOnly(true); });
            g.sizeX = FloatField("Размер X", g.sizeX);
            g.sizeZ = FloatField("Размер Z", g.sizeZ);
            g.y = FloatField("Высота Y", g.y);
            g.uvTile = FloatField("Тайлинг UV", g.uvTile);
            g.texturePath = TextRow("Свой PNG:", g.texturePath);
            if (_pngFiles.Count > 0)
            {
                GUILayout.BeginHorizontal();
                for (int i = 0; i < Mathf.Min(3, _pngFiles.Count); i++)
                {
                    string fn = IOPath.GetFileName(_pngFiles[i]);
                    if (GUILayout.Button(fn, GUILayout.Height(20f)))
                    {
                        g.texturePath = _pngFiles[i];
                        _host.RebuildGeometryOnly(true);
                    }
                }
                if (!string.IsNullOrEmpty(g.texturePath) && GUILayout.Button("Сброс", GUILayout.Width(52f), GUILayout.Height(20f)))
                {
                    g.texturePath = "";
                    _host.RebuildGeometryOnly(true);
                }
                GUILayout.EndHorizontal();
            }
            g.color = ColorSliders(g.color);
            if (GUILayout.Button("Применить к сцене")) _host.RebuildGeometryOnly(true);
        }

        private void GroundPresetBtn(GroundData g, string preset, string label, Col4 defCol, float defTile, bool grid)
        {
            string cur = string.IsNullOrEmpty(g.surfacePreset) ? "grass" : g.surfacePreset;
            bool active = string.IsNullOrEmpty(g.texturePath) && cur == preset;
            if (GUILayout.Button(active ? ("[" + label + "]") : label, GUILayout.Height(22f)))
            {
                g.surfacePreset = preset;
                g.texturePath = "";
                g.color = defCol;
                g.uvTile = defTile;
                g.showGrid = grid;
                _host.RebuildGeometryOnly(true);
            }
        }

        private void DrawRoadPathInspector(SceneData data, RoadPathData rp)
        {
            if (rp == null) return;
            GUILayout.Label("Дорога (RoadPath): " + rp.name, _headerStyle);
            rp.name = TextRow("Имя:", rp.name);
            GUILayout.Label("Число полос:", _subStyle);
            GUILayout.BeginHorizontal();
            if (SelectableChip("Вручную", rp.lanes <= 0)) { rp.lanes = 0; _host.RebuildGeometryOnly(true); }
            if (SelectableChip("1 полоса", rp.lanes == 1)) { rp.lanes = 1; rp.width = rp.laneWidth; _host.RebuildGeometryOnly(true); }
            if (SelectableChip("2 полосы", rp.lanes == 2)) { rp.lanes = 2; rp.width = rp.laneWidth * 2f; _host.RebuildGeometryOnly(true); }
            if (SelectableChip("3 полосы", rp.lanes == 3)) { rp.lanes = 3; rp.width = rp.laneWidth * 3f; _host.RebuildGeometryOnly(true); }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (SelectableChip("4 полосы", rp.lanes == 4)) { rp.lanes = 4; rp.width = rp.laneWidth * 4f; _host.RebuildGeometryOnly(true); }
            if (SelectableChip("5 полос", rp.lanes == 5)) { rp.lanes = 5; rp.width = rp.laneWidth * 5f; _host.RebuildGeometryOnly(true); }
            if (SelectableChip("6 полос", rp.lanes == 6)) { rp.lanes = 6; rp.width = rp.laneWidth * 6f; _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("Применить", GUILayout.Height(22f))) _host.RebuildGeometryOnly(true);
            GUILayout.EndHorizontal();
            if (rp.lanes > 0)
            {
                rp.laneWidth = FloatSlider("Ширина полосы", rp.laneWidth, 2.5f, 4.5f);
                rp.width = rp.lanes * rp.laneWidth;
                GUILayout.Label("Итоговая ширина: " + rp.width.ToString("0.##") + " м (" + rp.lanes + " полос)", _subStyle);
            }
            else
            {
                rp.width = FloatSlider("Ширина", rp.width, 3f, 24f);
            }
            GUILayout.Space(4f);
            GUILayout.Label("Форма (дуга между точками):", _headerStyle);
            rp.arcBend = FloatSlider("Изгиб дуги (м)", rp.arcBend, -40f, 40f);
            rp.arcSubdivisions = Mathf.RoundToInt(FloatSlider("Сегментов дуги", rp.arcSubdivisions, 2f, 24f));
            if (Mathf.Abs(rp.arcBend) > 0.01f)
                GUILayout.Label("Дорога идёт дугой: середина пролёта смещена " + (rp.arcBend > 0f ? "вправо" : "влево")
                    + " на " + Mathf.Abs(rp.arcBend).ToString("0.#") + " м.", _subStyle);
            else
                GUILayout.Label("Изгиб = 0 — прямая между точками. Сдвиньте ползунок, чтобы дорога шла дугой.", _subStyle);
            rp.thickness = FloatSlider("Толщина", rp.thickness, 0.05f, 1f);
            rp.closedLoop = GUILayout.Toggle(rp.closedLoop, "Замкнутое кольцо");
            rp.smoothCorners = GUILayout.Toggle(rp.smoothCorners, "Сгладить углы (Catmull-Rom)");
            rp.hasCurbs = GUILayout.Toggle(rp.hasCurbs, "Бордюры");
            rp.hasMarkings = GUILayout.Toggle(rp.hasMarkings, "Разметка по полосам");
            DrawGameTexturePicker(rp.gameTextureKey, k => { rp.gameTextureKey = k; rp.color = new Col4(1f, 1f, 1f, 1f); _host.RebuildGeometryOnly(true); });
            rp.texturePath = TextRow("PNG:", rp.texturePath);
            rp.color = ColorSliders(rp.color);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Применить")) _host.RebuildGeometryOnly(true);
            if (GUILayout.Button("Удалить дорогу")) DeleteSelected();
            GUILayout.EndHorizontal();
            if (GUILayout.Button("⚡ Сгенерировать КС над дорогой")) GenerateWiresFromRoad(data, rp);
            if (GUILayout.Button("⚡ Сгенерировать маршрут (ИИ)")) GenerateRouteFromRoad(data, rp);
            if (GUILayout.Button("✚ Поставить перекрёстки в местах пересечений этой дороги"))
            {
                SceneStorage.PushUndo(data);
                int made = CreateIntersectionsForRoad(data, rp);
                SetStatus(made > 0 ? ("Создано перекрёстков: " + made) : "Пересечений с другими дорогами не найдено.");
            }
            if (rp.points.Count > 0 && GUILayout.Button("Убрать последнюю точку (" + rp.points.Count + ")"))
            {
                SceneStorage.PushUndo(data);
                rp.points.RemoveAt(rp.points.Count - 1);
                _host.RebuildGeometryOnly(true);
            }
        }

        private void DrawRoadSlabInspector(SceneData data, RoadSlabData rs)
        {
            if (rs == null) return;
            GUILayout.Label((rs.kind == "intersection" ? "Перекрёсток: " : "Плита / Рампа: ") + rs.name, _headerStyle);
            rs.name = TextRow("Имя:", rs.name);
            rs.position = Vec3Row("Pos", rs.position);
            rs.rotation = Vec3Row("Rot", rs.rotation);
            rs.scale = Vec3Row("Scale", rs.scale);
            DrawGameTexturePicker(rs.gameTextureKey, k => { rs.gameTextureKey = k; rs.color = new Col4(1f, 1f, 1f, 1f); _host.RebuildGeometryOnly(true); });
            rs.texturePath = TextRow("PNG:", rs.texturePath);
            rs.color = ColorSliders(rs.color);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Применить")) _host.RebuildGeometryOnly(true);
            if (GUILayout.Button("Дублировать"))
            {
                SceneStorage.PushUndo(data);
                var copy = JsonUtility.FromJson<RoadSlabData>(JsonUtility.ToJson(rs));
                copy.id = SceneId.New("slab");
                copy.position.x += 5f;
                data.roadSlabs.Add(copy);
                SelectEntity(EntityKind.RoadSlab, copy.id, data.roadSlabs.Count - 1);
                _host.RebuildGeometryOnly(true);
            }
            if (GUILayout.Button("Удалить")) DeleteSelected();
            GUILayout.EndHorizontal();
        }

        // Авто-детект пересечений RoadPath: для каждой пары дорог находит точки пересечения XZ
        // и ставит плиту-перекрёсток (kind = "intersection") по направлению первой дороги.
        private int CreateIntersectionsForRoad(SceneData data, RoadPathData target)
        {
            if (data == null || target == null || data.roadPaths == null) return 0;
            var made = new List<RoadSlabData>();
            for (int i = 0; i < data.roadPaths.Count; i++)
            {
                RoadPathData a = data.roadPaths[i];
                if (a == null || a == target || a.points == null || a.points.Count < 2) continue;
                if (target.points == null || target.points.Count < 2) continue;
                for (int sa = 0; sa + 1 < a.points.Count; sa++)
                {
                    Vector3 a0 = a.points[sa].ToUnity(), a1 = a.points[sa + 1].ToUnity();
                    for (int sb = 0; sb + 1 < target.points.Count; sb++)
                    {
                        Vector3 b0 = target.points[sb].ToUnity(), b1 = target.points[sb + 1].ToUnity();
                        Vector3 x;
                        if (!SegmentIntersectXZ(a0, a1, b0, b1, out x)) continue;
                        float wMax = Mathf.Max(SceneMath.RoadWidth(a), SceneMath.RoadWidth(target));
                        float size = wMax + _intersectionPad * 2f;
                        // Пропускаем дубли: уже есть перекрёсток в пределах 2 м
                        bool dup = false;
                        for (int k = 0; k < data.roadSlabs.Count; k++)
                        {
                            RoadSlabData rs = data.roadSlabs[k];
                            if (rs == null || rs.kind != "intersection") continue;
                            Vector3 rp = rs.position.ToUnity();
                            if ((rp.x - x.x) * (rp.x - x.x) + (rp.z - x.z) * (rp.z - x.z) < 4f) { dup = true; break; }
                        }
                        if (dup) continue;
                        Vector3 dir = (a1 - a0); dir.y = 0f;
                        float yaw = 0f;
                        if (dir.sqrMagnitude > 1e-4f)
                        {
                            dir.Normalize();
                            yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                        }
                        var nrs = new RoadSlabData
                        {
                            id = SceneId.New("slab"),
                            name = "Перекрёсток " + (data.roadSlabs.Count + 1),
                            kind = "intersection",
                            position = Vec3.FromUnity(new Vector3(x.x, Mathf.Max(a0.y, b0.y) + 0.02f, x.z)),
                            rotation = new Vec3(0f, yaw, 0f),
                            scale = new Vec3(size, _intersectionSlabHeight, size)
                        };
                        data.roadSlabs.Add(nrs);
                        made.Add(nrs);
                    }
                }
            }
            if (made.Count > 0)
            {
                _host.RebuildGeometryOnly(true);
                SelectEntity(EntityKind.RoadSlab, made[0].id, data.roadSlabs.IndexOf(made[0]));
            }
            return made.Count;
        }

        private int CreateIntersectionsAllRoads(SceneData data)
        {
            if (data == null || data.roadPaths == null || data.roadPaths.Count < 2) return 0;
            var made = new List<RoadSlabData>();
            for (int i = 0; i < data.roadPaths.Count; i++)
            {
                RoadPathData a = data.roadPaths[i];
                if (a == null || a.points == null || a.points.Count < 2) continue;
                for (int j = i + 1; j < data.roadPaths.Count; j++)
                {
                    RoadPathData b = data.roadPaths[j];
                    if (b == null || b.points == null || b.points.Count < 2) continue;
                    for (int sa = 0; sa + 1 < a.points.Count; sa++)
                    {
                        Vector3 a0 = a.points[sa].ToUnity(), a1 = a.points[sa + 1].ToUnity();
                        for (int sb = 0; sb + 1 < b.points.Count; sb++)
                        {
                            Vector3 b0 = b.points[sb].ToUnity(), b1 = b.points[sb + 1].ToUnity();
                            Vector3 x;
                            if (!SegmentIntersectXZ(a0, a1, b0, b1, out x)) continue;
                            bool dup = false;
                            for (int k = 0; k < data.roadSlabs.Count; k++)
                            {
                                RoadSlabData rs = data.roadSlabs[k];
                                if (rs == null || rs.kind != "intersection") continue;
                                Vector3 rp = rs.position.ToUnity();
                                if ((rp.x - x.x) * (rp.x - x.x) + (rp.z - x.z) * (rp.z - x.z) < 4f) { dup = true; break; }
                            }
                            if (dup) continue;
                            float wMax = Mathf.Max(SceneMath.RoadWidth(a), SceneMath.RoadWidth(b));
                            float size = wMax + _intersectionPad * 2f;
                            Vector3 dir = (a1 - a0); dir.y = 0f;
                            float yaw = 0f;
                            if (dir.sqrMagnitude > 1e-4f)
                            {
                                dir.Normalize();
                                yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                            }
                            var nrs = new RoadSlabData
                            {
                                id = SceneId.New("slab"),
                                name = "Перекрёсток " + (data.roadSlabs.Count + 1),
                                kind = "intersection",
                                position = Vec3.FromUnity(new Vector3(x.x, Mathf.Max(a0.y, b0.y) + 0.02f, x.z)),
                                rotation = new Vec3(0f, yaw, 0f),
                                scale = new Vec3(size, _intersectionSlabHeight, size)
                            };
                            data.roadSlabs.Add(nrs);
                            made.Add(nrs);
                        }
                    }
                }
            }
            if (made.Count > 0)
            {
                _host.RebuildGeometryOnly(true);
                SelectEntity(EntityKind.RoadSlab, made[0].id, data.roadSlabs.IndexOf(made[0]));
            }
            return made.Count;
        }

        private void DrawWireInspector(SceneData data, WirePathData wp)
        {
            if (wp == null) return;
            GUILayout.Label("Контактная сеть: " + wp.name + " (" + wp.nodes.Count + " узлов)", _headerStyle);
            wp.name = TextRow("Имя:", wp.name);
            GUILayout.Label("ID для стрелок: " + wp.id, _subStyle);
            wp.closedLoop = GUILayout.Toggle(wp.closedLoop, "Замкнутая петля");
            wp.generateLeft = GUILayout.Toggle(wp.generateLeft, "WireL (левый провод)");
            wp.generateRight = GUILayout.Toggle(wp.generateRight, "WireR (правый провод)");
            wp.wireSpacing = FloatSlider("Между WireL/R", wp.wireSpacing, 0.2f, 0.8f);
            wp.wireThickness = FloatSlider("Толщина (MTS=0.022)", wp.wireThickness, 0.018f, 0.06f);
            if (GUILayout.Button("Стандарт КС игры (0.022 м / 0.34 м)"))
            {
                wp.wireThickness = 0.022f;
                wp.wireSpacing = 0.34f;
                _host.RebuildGeometryOnly(true);
            }
            wp.segmentOverlap = FloatSlider("Перехлёст (≤0.04)", wp.segmentOverlap, 0.00f, 0.06f);
            _snapWires = GUILayout.Toggle(_snapWires, "Магнит узлов к концам/началам КС (3.5 м)");
            wp.autoPoles = GUILayout.Toggle(wp.autoPoles, "Авто-опоры (вкл. начало, углы, конец)");
            if (wp.autoPoles)
            {
                wp.poleSpacing = FloatSlider("Шаг опор", wp.poleSpacing, 10f, 60f);
                wp.poleOffset = FloatSlider("Вынос опор", wp.poleOffset, 1.5f, 10f);
                GUILayout.Label("Сторона опор КС:", _subStyle);
                GUILayout.BeginHorizontal();
                if (SelectableChip("Одна", wp.poleSides <= 0)) { wp.poleSides = 0; _host.RebuildGeometryOnly(true); }
                if (SelectableChip("С обеих сторон", wp.poleSides >= 1)) { wp.poleSides = 1; _host.RebuildGeometryOnly(true); }
                GUILayout.EndHorizontal();
                if (wp.poleSides <= 0)
                {
                    GUILayout.BeginHorizontal();
                    if (SelectableChip("Справа от движения", wp.poleSide >= 0 && !wp.autoPoleSide))
                    {
                        wp.poleSide = 1; wp.autoPoleSide = false; _host.RebuildGeometryOnly(true);
                    }
                    if (SelectableChip("Слева от движения", wp.poleSide < 0 && !wp.autoPoleSide))
                    {
                        wp.poleSide = -1; wp.autoPoleSide = false; _host.RebuildGeometryOnly(true);
                    }
                    if (SelectableChip("Авто", wp.autoPoleSide))
                    {
                        wp.autoPoleSide = true; _host.RebuildGeometryOnly(true);
                    }
                    GUILayout.EndHorizontal();
                }
                wp.ignoreNativePoles = GUILayout.Toggle(wp.ignoreNativePoles, "Ставить свои опоры даже рядом с родными");
                wp.shareNearbyPoles = GUILayout.Toggle(wp.shareNearbyPoles, "2 провода КС на 1 столб (объединять близкие)");
                if (wp.shareNearbyPoles)
                {
                    wp.sharePoleRadius = FloatSlider("Радиус общего столба", wp.sharePoleRadius, 4f, 20f);
                }
            }

            if (_selKind == EntityKind.WireNode && _selIndex >= 0 && _selIndex < wp.nodes.Count)
            {
                GUILayout.Space(4f);
                GUILayout.Label("Узел #" + _selIndex + ":", _headerStyle);
                wp.nodes[_selIndex] = Vec3Row("Pos", wp.nodes[_selIndex]);
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Весь провод +0.1м")) { ShiftWireY(wp, 0.1f); _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("Весь провод -0.1м")) { ShiftWireY(wp, -0.1f); _host.RebuildGeometryOnly(true); }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.Label("Соединение участков КС и стрелки:", _headerStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("↻ Развернуть"))
            {
                SceneStorage.PushUndo(data);
                wp.nodes.Reverse();
                _host.RebuildGeometryOnly(true);
                SetStatus("Направление КС '" + wp.name + "' развёрнуто.");
            }
            if (GUILayout.Button(wp.closedLoop ? "Разомкнуть" : "◎ Замкнуть"))
            {
                SceneStorage.PushUndo(data);
                wp.closedLoop = !wp.closedLoop;
                _host.RebuildGeometryOnly(true);
            }
            if (GUILayout.Button("+ Стрелка в конце"))
            {
                CreateSwitchAtWireEnd(data, wp);
            }
            GUILayout.EndHorizontal();

            // Выбор другого участка КС для соединения конца текущего с началом целевого
            WirePathData targetWp = null;
            int othersCount = 0;
            for (int i = 0; i < data.wirePaths.Count; i++)
            {
                WirePathData o = data.wirePaths[i];
                if (o.id == wp.id || o.nodes == null || o.nodes.Count < 1) continue;
                othersCount++;
                if (o.id == _connectTargetWireId) targetWp = o;
            }
            if (othersCount > 0)
            {
                GUILayout.Label("Целевой участок (конец '" + wp.name + "' → начало):", _subStyle);
                for (int i = 0; i < data.wirePaths.Count; i++)
                {
                    WirePathData o = data.wirePaths[i];
                    if (o.id == wp.id || o.nodes == null || o.nodes.Count < 1) continue;
                    string distTxt = "";
                    if (wp.nodes.Count > 0)
                    {
                        float d = Vector3.Distance(wp.nodes[wp.nodes.Count - 1].ToUnity(), o.nodes[0].ToUnity());
                        distTxt = " (" + d.ToString("0.0") + "м)";
                    }
                    bool sel = (o.id == _connectTargetWireId);
                    if (GUILayout.Button((sel ? "► " : "") + o.name + distTxt, GUILayout.Height(21f)))
                    {
                        _connectTargetWireId = o.id;
                        targetWp = o;
                    }
                }
                if (targetWp != null && wp.nodes.Count >= 1 && targetWp.nodes.Count >= 1)
                {
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("⇄ Стыковать"))
                    {
                        SceneStorage.PushUndo(data);
                        wp.closedLoop = false;
                        wp.nodes[wp.nodes.Count - 1] = targetWp.nodes[0];
                        _host.RebuildGeometryOnly(true);
                        SetStatus("Конец '" + wp.name + "' пристыкован к началу '" + targetWp.name + "'.");
                    }
                    if (GUILayout.Button("+ Перемычка"))
                    {
                        SceneStorage.PushUndo(data);
                        var bridge = new WirePathData
                        {
                            id = SceneId.New("wire"),
                            name = "Связка_" + wp.name + "_" + targetWp.name,
                            wireSpacing = wp.wireSpacing,
                            wireThickness = wp.wireThickness,
                            segmentOverlap = wp.segmentOverlap,
                            autoPoles = false,
                            nodes = new List<Vec3> { wp.nodes[wp.nodes.Count - 1], targetWp.nodes[0] }
                        };
                        data.wirePaths.Add(bridge);
                        _host.RebuildGeometryOnly(true);
                        SetStatus("Создана перемычка '" + bridge.name + "'.");
                    }
                    if (GUILayout.Button("Слить в 1"))
                    {
                        SceneStorage.PushUndo(data);
                        string oldId = targetWp.id;
                        wp.closedLoop = false;
                        Vector3 last = wp.nodes[wp.nodes.Count - 1].ToUnity();
                        for (int k = 0; k < targetWp.nodes.Count; k++)
                        {
                            if (k == 0 && Vector3.Distance(last, targetWp.nodes[0].ToUnity()) < 0.25f) continue;
                            wp.nodes.Add(targetWp.nodes[k]);
                        }
                        for (int si = 0; si < data.wireSwitches.Count; si++)
                        {
                            WireSwitchData sw = data.wireSwitches[si];
                            if (sw.toLeftWirePathId == oldId) sw.toLeftWirePathId = wp.id;
                            if (sw.toRightWirePathId == oldId) sw.toRightWirePathId = wp.id;
                        }
                        data.wirePaths.Remove(targetWp);
                        _connectTargetWireId = "";
                        _host.RebuildGeometryOnly(true);
                        SetStatus("Участки объединены в '" + wp.name + "'.");
                    }
                    GUILayout.EndHorizontal();
                }
            }
            else
            {
                GUILayout.Label("Добавьте второй участок КС, чтобы соединять конец с началом или делать стрелки.", _subStyle);
            }

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Применить")) _host.RebuildGeometryOnly(true);
            if (GUILayout.Button("Удалить")) DeleteSelected();
            GUILayout.EndHorizontal();
        }

        private void CreateSwitchAtWireEnd(SceneData data, WirePathData wp)
        {
            if (wp == null || wp.nodes == null || wp.nodes.Count < 2)
            {
                SetStatus("Для стрелки нужно минимум 2 узла на участке КС.");
                return;
            }
            SceneStorage.PushUndo(data);
            Vector3 pPrev = wp.nodes[wp.nodes.Count - 2].ToUnity();
            Vector3 pEnd = wp.nodes[wp.nodes.Count - 1].ToUnity();
            Vector3 dir = pEnd - pPrev;
            dir.y = 0f;
            float yaw = dir.sqrMagnitude > 1e-4f ? Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg : 0f;

            // Авто-подбор двух ближайших других веток рядом с точкой конца
            string leftId = wp.id;
            string rightId = _connectTargetWireId;
            if (string.IsNullOrEmpty(rightId))
            {
                float bestD = 30f;
                for (int i = 0; i < data.wirePaths.Count; i++)
                {
                    WirePathData o = data.wirePaths[i];
                    if (o.id == wp.id || o.nodes == null || o.nodes.Count == 0) continue;
                    float d = Vector3.Distance(pEnd, o.nodes[0].ToUnity());
                    if (d < bestD) { bestD = d; rightId = o.id; }
                }
            }

            var sw = new WireSwitchData
            {
                id = SceneId.New("sw"),
                name = "Стрелка " + (data.wireSwitches.Count + 1),
                position = Vec3.FromUnity(pEnd),
                yawDeg = yaw,
                toLeftWirePathId = leftId,
                toRightWirePathId = rightId ?? ""
            };
            data.wireSwitches.Add(sw);
            SelectEntity(EntityKind.WireSwitch, sw.id, data.wireSwitches.Count - 1);
            _host.RebuildGeometryOnly(true);
            SetStatus("Создана стрелка '" + sw.name + "' в конце '" + wp.name + "'.");
        }

        private void DrawSwitchInspector(SceneData data, WireSwitchData sw)
        {
            if (sw == null) return;
            GUILayout.Label("Стрелка КС: " + sw.name, _headerStyle);

            if (GUILayout.Button("✎ Выбрать 3 кубика (вход → право → лево)", GUILayout.Height(30f)))
            {
                StartSwitchWizard(sw.id, sw.isBackSwitch);
            }

            WirePathData eWp = FindWirePath(data, sw.entryWirePathId);
            WirePathData rWp = FindWirePath(data, sw.toRightWirePathId);
            WirePathData lWp = FindWirePath(data, sw.toLeftWirePathId);
            GUILayout.Label("Вход:  " + (eWp != null ? eWp.name : (string.IsNullOrEmpty(sw.entryWirePathId) ? "не задан" : sw.entryWirePathId)), _subStyle);
            GUILayout.Label("Право: " + (rWp != null ? rWp.name : (string.IsNullOrEmpty(sw.toRightWirePathId) ? "не задано" : sw.toRightWirePathId)), _subStyle);
            GUILayout.Label("Лево:  " + (lWp != null ? lWp.name : (string.IsNullOrEmpty(sw.toLeftWirePathId) ? "не задано" : sw.toLeftWirePathId)), _subStyle);

            GUILayout.Space(4f);
            sw.routesToLeft = TextRow("Маршруты влево:", sw.routesToLeft);
            sw.routesToRight = TextRow("Маршруты вправо:", sw.routesToRight);

            GUILayout.BeginHorizontal();
            bool back = GUILayout.Toggle(sw.isBackSwitch, "Обратная стрелка (2→1 назад)");
            if (back != sw.isBackSwitch)
            {
                sw.isBackSwitch = back;
                _host.RebuildGeometryOnly(true);
            }
            if (GUILayout.Button("↻ 180°", GUILayout.Width(64f), GUILayout.Height(22f)))
            {
                sw.yawDeg = (sw.yawDeg + 180f) % 360f;
                _host.RebuildGeometryOnly(true);
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            bool hp = GUILayout.Toggle(sw.hasPole, "Столб для стрелки (усиленный)");
            if (hp != sw.hasPole)
            {
                sw.hasPole = hp;
                _host.RebuildGeometryOnly(true);
            }
            if (sw.hasPole)
            {
                sw.poleOffset = FloatSlider("Вынос столба", sw.poleOffset, 2.5f, 9f);
                int newSide = GUILayout.Toggle(sw.poleSide >= 0, "Столб справа от стрелки") ? 1 : -1;
                if (newSide != sw.poleSide) { sw.poleSide = newSide; _host.RebuildGeometryOnly(true); }
            }

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Применить")) _host.RebuildGeometryOnly(true);
            if (GUILayout.Button("Удалить")) DeleteSelected();
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            _showSwitchAdvanced = GUILayout.Toggle(_showSwitchAdvanced, _showSwitchAdvanced ? "▾ Ручная настройка (ID / позиция)" : "▸ Ручная настройка (ID / позиция)");
            if (_showSwitchAdvanced)
            {
                sw.name = TextRow("Имя:", sw.name);
                sw.position = Vec3Row("Pos", sw.position);
                sw.yawDeg = FloatField("Yaw", sw.yawDeg);
                sw.triggerSize = Vec3Row("Зона", sw.triggerSize);
                if (GUILayout.Button("⚡ Авто-подбор 2 ближайших веток"))
                {
                    Vector3 sp = sw.position.ToUnity();
                    WirePathData best1 = null, best2 = null;
                    float d1 = float.MaxValue, d2 = float.MaxValue;
                    for (int i = 0; i < data.wirePaths.Count; i++)
                    {
                        WirePathData w = data.wirePaths[i];
                        if (w.nodes == null || w.nodes.Count == 0) continue;
                        float md = float.MaxValue;
                        for (int k = 0; k < w.nodes.Count; k++)
                        {
                            float d = Vector3.Distance(sp, w.nodes[k].ToUnity());
                            if (d < md) md = d;
                        }
                        if (md < d1) { d2 = d1; best2 = best1; d1 = md; best1 = w; }
                        else if (md < d2) { d2 = md; best2 = w; }
                    }
                    if (best1 != null) sw.toLeftWirePathId = best1.id;
                    if (best2 != null) sw.toRightWirePathId = best2.id;
                    _host.RebuildGeometryOnly(true);
                }
                sw.toRightWirePathId = TextRow("ID/имя вправо:", sw.toRightWirePathId);
                sw.toLeftWirePathId = TextRow("ID/имя влево:", sw.toLeftWirePathId);
            }
        }

        private void DrawObjectInspector(SceneData data, SceneObjectData obj)
        {
            if (obj == null) return;
            RefreshAssetsCache(false);
            GUILayout.Label("Объект: " + obj.name + " [" + obj.kind + "]", _headerStyle);

            // Выбор режима 3D-стрелок гизмо прямо из инспектора
            GUILayout.BeginHorizontal();
            GizmoModeBtn(GizmoMode.Move, "↔ Двиг");
            GizmoModeBtn(GizmoMode.Rotate, "↻ Повор");
            GizmoModeBtn(GizmoMode.Scale, "⤢ Разм");
            GizmoModeBtn(GizmoMode.All, "✦ Всё");
            GUILayout.EndHorizontal();

            obj.name = TextRow("Имя:", obj.name);
            obj.position = Vec3Row("Pos", obj.position);
            obj.rotation = Vec3Row("Rot", obj.rotation);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Поворот Y:", GUILayout.Width(68f));
            if (GUILayout.Button("-90°", GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.rotation.y -= 90f; _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("-15°", GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.rotation.y -= 15f; _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("+15°", GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.rotation.y += 15f; _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("+90°", GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.rotation.y += 90f; _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("0°", GUILayout.Width(32f), GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.rotation = new Vec3(0f, 0f, 0f); _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            GUILayout.EndHorizontal();

            obj.scale = Vec3Row("Scale", obj.scale);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Размер:", GUILayout.Width(68f));
            if (GUILayout.Button("×0.8", GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.scale.x = Mathf.Max(0.05f, obj.scale.x * 0.8f); obj.scale.y = Mathf.Max(0.05f, obj.scale.y * 0.8f); obj.scale.z = Mathf.Max(0.05f, obj.scale.z * 0.8f); _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("×1.25", GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.scale.x *= 1.25f; obj.scale.y *= 1.25f; obj.scale.z *= 1.25f; _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            if (GUILayout.Button("1:1", GUILayout.Width(42f), GUILayout.Height(21f))) { SceneStorage.PushUndo(data); obj.scale = new Vec3(1f, 1f, 1f); _numBuf.Clear(); _host.RebuildGeometryOnly(true); }
            GUILayout.EndHorizontal();

            if (obj.kind == "native")
            {
                obj.modelPath = TextRow("Шаблон игры:", obj.modelPath);
                GUILayout.Label("Используются родные материалы/текстуры из _NSK 0.8.", _subStyle);
            }
            else
            {
                obj.color = ColorSliders(obj.color);
                if (obj.kind == "obj")
                {
                    obj.modelPath = TextRow("OBJ:", obj.modelPath);
                    obj.mirrorX = GUILayout.Toggle(obj.mirrorX, "Зеркало X (как Blender / MTS_CustomTrolley)");
                    if (GUILayout.Button("↻ Перезагрузить .obj/.png с диска"))
                    {
                        _host.RefreshObjCaches();
                        RefreshAssetsCache(true);
                        SetStatus("Кеш .obj/.png очищен, модель перезагружена.");
                    }
                }
                obj.texturePath = TextRow("PNG:", obj.texturePath);
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Коллайдер:", GUILayout.Width(76f));
            string[] modes = new string[] { "auto", "box", "mesh", "none" };
            for (int i = 0; i < modes.Length; i++)
            {
                if (SelectableChip(modes[i], obj.colliderMode == modes[i])) obj.colliderMode = modes[i];
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Применить")) _host.RebuildGeometryOnly(true);
            if (GUILayout.Button("Дублировать"))
            {
                SceneStorage.PushUndo(data);
                var copy = JsonUtility.FromJson<SceneObjectData>(JsonUtility.ToJson(obj));
                copy.id = SceneId.New("obj");
                copy.position.x += 4f;
                data.objects.Add(copy);
                SelectEntity(EntityKind.SceneObject, copy.id, data.objects.Count - 1);
                _host.RebuildGeometryOnly(true);
            }
            if (GUILayout.Button("Удалить")) DeleteSelected();
            GUILayout.EndHorizontal();
        }

        private void DrawStopInspector(SceneData data, StopData st)
        {
            if (st == null) return;
            GUILayout.Label("Остановка: " + st.name, _headerStyle);
            st.name = TextRow("Имя:", st.name);
            st.position = Vec3Row("Pos", st.position);
            st.yawDeg = FloatField("Yaw", st.yawDeg);
            st.length = FloatSlider("Длина", st.length, 4f, 20f);
            st.width = FloatSlider("Ширина", st.width, 1.8f, 6f);
            st.useNativeModel = GUILayout.Toggle(st.useNativeModel, "Игровая модель остановки (bus_stop)");
            st.shelterColor = ColorSliders(st.shelterColor);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Применить")) _host.RebuildGeometryOnly(true);
            if (GUILayout.Button("Удалить")) DeleteSelected();
            GUILayout.EndHorizontal();
        }

        private void DrawRouteInspector(SceneData data, RouteData rd)
        {
            if (rd == null) return;
            GUILayout.Label("Маршрут: " + rd.name + " (" + rd.points.Count + " т.)", _headerStyle);
            rd.name = TextRow("Номер:", rd.name);
            rd.closedLoop = GUILayout.Toggle(rd.closedLoop, "Замкнутый");
            if (_selIndex >= 0 && _selIndex < rd.points.Count)
            {
                rd.points[_selIndex] = Vec3Row("WP #" + _selIndex, rd.points[_selIndex]);
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Применить")) _host.RebuildGeometryOnly(true);
            if (GUILayout.Button("Удалить точку")) DeleteSelected();
            GUILayout.EndHorizontal();
        }

        private void DrawSpawnFields(SpawnData sp)
        {
            GUILayout.Label("Точка спавна троллейбуса", _headerStyle);
            sp.position = Vec3Row("Pos", sp.position);
            sp.yawDeg = FloatSlider("Угол (Yaw)", sp.yawDeg, -180f, 180f);
            sp.spawnHeightOffset = FloatSlider("Подъём Y", sp.spawnHeightOffset, 0.2f, 2.0f);
            sp.autoConnectPoles = GUILayout.Toggle(sp.autoConnectPoles, "Авто-подключение штанг при входе");
            if (GUILayout.Button("Переместить ТС на спавн"))
            {
                _host.TeleportTrolleybusToSpawn();
                _host.RebuildGizmos();
            }
        }

        private void DrawWorldTab()
        {
            SceneData data = _host.ActiveSceneData;
            if (data == null) return;

            _scrollWorld = GUILayout.BeginScrollView(_scrollWorld, GUILayout.Height(470f));

            if (data.baseMap == "_OldCity")
            {
                GUILayout.Label("Основа карты: Старый город (_OldCity)", _headerStyle);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("↺ Спавн как в _OldCity", GUILayout.Height(24f)))
                {
                    if (_host.RestoreNativeOldCitySpawn())
                        SetStatus("Спавн возвращён в родную точку Старого города.");
                    else
                        SetStatus("Родной спавн _OldCity не найден.");
                }
                if (GUILayout.Button("↻ Пересобрать КС", GUILayout.Height(24f)))
                {
                    _host.ResetAndReimportOldCityWires();
                    SetStatus("Перезагрузка _OldCity и чистая пересборка КС... (лог в BepInEx/LogOutput.log)");
                }
                if (GUILayout.Button("⤓ Диагностика КС в файл", GUILayout.Height(24f)))
                {
                    _lastKsDiagPath = _host.WriteKsDiagFile(data, true);
                    if (!string.IsNullOrEmpty(_lastKsDiagPath))
                        SetStatus("Диагностика КС сохранена: " + _lastKsDiagPath);
                    else
                        SetStatus("Не удалось записать файл диагностики КС (см. LogOutput.log).");
                }
                GUILayout.EndHorizontal();
                GUILayout.Label("КС-конвертер: v" + data.wireGenVersion + " (линий: " + data.wirePaths.Count + ")", _subStyle);
                if (!string.IsNullOrEmpty(_lastKsDiagPath))
                {
                    GUILayout.Label("Файл диагностики: " + _lastKsDiagPath, _subStyle);
                    if (GUILayout.Button("📂 Открыть папку сцены", GUILayout.Height(22f)))
                    {
                        string folder = SceneStorage.GetSceneFolder(_host.ActiveSceneData != null ? _host.ActiveSceneData.name : "");
                        SceneStorage.OpenFolder(folder);
                    }
                }
                GUILayout.Space(6f);
            }

            int hiddenCount = data.hiddenObjects != null ? data.hiddenObjects.Count : 0;
            if (hiddenCount > 0)
            {
                if (GUILayout.Button("◫ Показать скрытые объекты (" + hiddenCount + ")", GUILayout.Height(24f)))
                {
                    int shownHidden = _host.ShowHiddenNativeObjects();
                    SetStatus("Показано скрытых объектов: " + shownHidden);
                }
                GUILayout.Space(6f);
            }

            GUILayout.Label("Троллейбус и штанги:", _headerStyle);
            GUILayout.Label("На сцене: " + _host.GetTrolleybusSummary() + " | Штанги: " + _host.GetPolesStatusText());
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("◀ Пред. ТС")) _host.SwitchTrolleybus(-1);
            if (GUILayout.Button("След. ТС ▶")) _host.SwitchTrolleybus(1);
            if (GUILayout.Button("✕ Удалить ТС")) _host.RemoveCurrentTrolleybus();
            if (GUILayout.Button("✕ Все ТС", GUILayout.Width(68f))) _host.RemoveAllTrolleybuses();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("На спавн")) _host.TeleportTrolleybusToSpawn();
            if (GUILayout.Button("↑ Штанги")) _host.SetPolesConnected(true);
            if (GUILayout.Button("↓ Штанги")) _host.SetPolesConnected(false);
            GUILayout.EndHorizontal();

            DrawSpawnFields(data.spawn);

            GUILayout.Space(6f);
            GUILayout.Label("Выбрать модель из игры (" + _host.AvailableModels.Count + " шт.):", _headerStyle);
            _modelSearch = TextRow("Поиск:", _modelSearch);
            string filter = (_modelSearch ?? "").Trim().ToLowerInvariant();

            int shown = 0;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < _host.AvailableModels.Count; i++)
            {
                string mn = _host.AvailableModels[i];
                if (filter.Length > 0 && !mn.ToLowerInvariant().Contains(filter)) continue;
                Color prev = GUI.backgroundColor;
                if (string.Equals(mn, data.spawn.trolleyModel, StringComparison.OrdinalIgnoreCase))
                    GUI.backgroundColor = new Color(0.5f, 0.9f, 0.6f);
                if (GUILayout.Button(mn, GUILayout.Width(96f), GUILayout.Height(22f)))
                {
                    _host.RespawnTrolleybus(mn, true);
                    SetStatus("Заспавнен троллейбус: " + mn);
                }
                GUI.backgroundColor = prev;
                shown++;
                if (shown % 4 == 0) { GUILayout.EndHorizontal(); GUILayout.BeginHorizontal(); }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(10f);
            GUILayout.Label("Атмосфера и освещение:", _headerStyle);
            AtmosphereData atmo = data.atmosphere;

            GUILayout.BeginHorizontal();
            for (int i = 0; i < _host.AvailableSkyboxes.Count; i++)
            {
                string sk = _host.AvailableSkyboxes[i];
                if (SelectableChip(sk, atmo.skyboxPreset == sk))
                {
                    atmo.skyboxPreset = sk;
                    _host.ApplyAtmosphereOnly();
                }
            }
            GUILayout.EndHorizontal();

            atmo.sunPitch = FloatSlider("Высота солнца", atmo.sunPitch, 5f, 88f);
            atmo.sunYaw = FloatSlider("Азимут солнца", atmo.sunYaw, 0f, 360f);
            atmo.sunIntensity = FloatSlider("Яркость солнца", atmo.sunIntensity, 0.1f, 2.5f);
            atmo.fogEnabled = GUILayout.Toggle(atmo.fogEnabled, "Туман");
            if (atmo.fogEnabled)
            {
                atmo.fogDensity = FloatSlider("Плотность тумана", atmo.fogDensity, 0.0005f, 0.02f);
            }
            if (GUILayout.Button("Применить атмосферу")) _host.ApplyAtmosphereOnly();

            GUILayout.EndScrollView();
        }

        private void GenerateWiresFromRoad(SceneData data, RoadPathData rp)
        {
            if (rp == null || rp.points.Count < 2) return;
            SceneStorage.PushUndo(data);
            List<Vector3> pts = SceneMath.ExpandRoadPath(rp);
            var nodes = new List<Vec3>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                nodes.Add(Vec3.FromUnity(pts[i] + Vector3.up * _placeWireHeight));
            }
            var wp = new WirePathData
            {
                id = SceneId.New("wire"),
                name = "КС_" + rp.name,
                nodes = nodes,
                closedLoop = rp.closedLoop,
                wireSpacing = 0.34f,
                autoPoles = true,
                poleSpacing = 24f,
                poleOffset = SceneMath.RoadWidth(rp) * 0.5f + 0.85f,
                poleSide = 1,
                autoPoleSide = false,
                poleSides = 0,
                poleGroundY = rp.points[0].y
            };
            data.wirePaths.Add(wp);
            _activeWireId = wp.id;
            SelectEntity(EntityKind.WirePath, wp.id, data.wirePaths.Count - 1);
            _host.RebuildGeometryOnly(true);
            SetStatus("КС создана над дорогой '" + rp.name + "' (" + nodes.Count + " узлов)");
        }

        private void GenerateRouteFromRoad(SceneData data, RoadPathData rp)
        {
            if (rp == null || rp.points.Count < 2) return;
            SceneStorage.PushUndo(data);
            List<Vector3> pts = SceneMath.ExpandRoadPath(rp);
            var rPts = new List<Vec3>(pts.Count);
            for (int i = 0; i < pts.Count; i++) rPts.Add(Vec3.FromUnity(pts[i] + Vector3.up * 0.35f));
            var rd = new RouteData
            {
                id = SceneId.New("rt"),
                name = (data.routes.Count + 1).ToString(),
                closedLoop = rp.closedLoop,
                points = rPts
            };
            data.routes.Add(rd);
            _activeRouteId = rd.id;
            _host.RebuildGeometryOnly(true);
            SetStatus("Создан маршрут '" + rd.name + "' (" + rPts.Count + " точек)");
        }

        private static void ShiftWireY(WirePathData wp, float dy)
        {
            for (int i = 0; i < wp.nodes.Count; i++)
            {
                Vec3 n = wp.nodes[i];
                n.y = (float)Math.Round(n.y + dy, 3);
                wp.nodes[i] = n;
            }
        }

        // Выбор текстуры, взятой из самой игры (для земли/дорог/плит).
        private void DrawGameTexturePicker(string currentKey, Action<string> onPick)
        {
            if (_host == null) return;
            List<GameTextureInfo> list = _host.AvailableGameTextures;
            if (list == null || list.Count == 0) return;
            GUILayout.Label("Текстуры из игры (как в игре):", _headerStyle);
            string lastCat = "";
            int shown = 0;
            for (int i = 0; i < list.Count && shown < 24; i++)
            {
                GameTextureInfo gt = list[i];
                if (string.IsNullOrEmpty(gt.key)) continue;
                if (gt.category != lastCat)
                {
                    lastCat = gt.category;
                    GUILayout.Label(lastCat, _subStyle);
                }
                bool sel = string.Equals(currentKey, gt.key, StringComparison.OrdinalIgnoreCase);
                if (SelectableChip((sel ? "► " : "") + gt.label, sel))
                {
                    onPick(sel ? "" : gt.key);
                }
                shown++;
            }
            if (!string.IsNullOrEmpty(currentKey))
                GUILayout.Label("Выбрано: " + currentKey + " (нажмите ещё раз — снять).", _subStyle);
        }

        // Инспектор опоры КС: поворот вокруг точки КС, перенос (гизмо), удаление.
        private void DrawPoleInspector()
        {
            if (_host == null) return;
            SceneRuntimeHost.PoleInfo pi = _host.FindPoleInfo(_selOwnerId);
            if (pi == null)
            {
                GUILayout.Label("Опора КС не найдена (возможно, удалена).", _subStyle);
                return;
            }
            GUILayout.Label("Опора КС: " + pi.name, _headerStyle);
            GUILayout.Label("Линия КС: " + pi.ownerWireId, _subStyle);
            GUILayout.Label("Основание: " + Vec3.FromUnity(pi.basePos).ToString(), _subStyle);
            GUILayout.Label("Поворот вокруг точки КС: " + pi.yawDeg.ToString("0.#") + "°", _subStyle);
            SceneData pdata = _host.ActiveSceneData;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("-15°", GUILayout.Height(23f))) { SceneStorage.PushUndo(pdata); _host.RotatePole(pi.key, -15f); }
            if (GUILayout.Button("+15°", GUILayout.Height(23f))) { SceneStorage.PushUndo(pdata); _host.RotatePole(pi.key, 15f); }
            if (GUILayout.Button("-45°", GUILayout.Height(23f))) { SceneStorage.PushUndo(pdata); _host.RotatePole(pi.key, -45f); }
            if (GUILayout.Button("+45°", GUILayout.Height(23f))) { SceneStorage.PushUndo(pdata); _host.RotatePole(pi.key, 45f); }
            GUILayout.EndHorizontal();
            GUILayout.Label("Гизмо (2/R или 4) вращает и двигает опору; 1/G — перенос.", _subStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("↺ Сбросить правку"))
            {
                SceneStorage.PushUndo(pdata);
                _host.ResetPoleEdit(pi.key);
                SelectEntity(EntityKind.None, "", -1);
            }
            if (GUILayout.Button("✖ Удалить опору"))
            {
                SceneStorage.PushUndo(pdata);
                _host.RemovePole(pi.key);
                SelectEntity(EntityKind.None, "", -1);
            }
            GUILayout.EndHorizontal();
        }

        // ───────────────────────── UI-помощники ─────────────────────────

        private static string TextRow(string label, string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(100f));
            GUI.SetNextControlName("tr_" + (label ?? ""));
            string v = GUILayout.TextField(value ?? "");
            GUILayout.EndHorizontal();
            return v;
        }

        private float FloatField(string label, float value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(100f));
            float res = BufferedFloat("ff_" + label, value, 0f);
            GUILayout.EndHorizontal();
            return res;
        }

        private static float FloatSlider(string label, float value, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label + ": " + value.ToString("0.##", CultureInfo.InvariantCulture), GUILayout.Width(150f));
            float next = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.EndHorizontal();
            return next;
        }

        private Vec3 Vec3Row(string label, Vec3 v)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(48f));
            string prefix = "v3_" + label + "_" + _selOwnerId + "_" + _selIndex + "_";
            v.x = BufferedFloat(prefix + "x", v.x, 90f);
            v.y = BufferedFloat(prefix + "y", v.y, 90f);
            v.z = BufferedFloat(prefix + "z", v.z, 90f);
            GUILayout.EndHorizontal();
            return v;
        }

        private float BufferedFloat(string key, float value, float width)
        {
            string buf;
            bool hasBuf = _numBuf.TryGetValue(key, out buf);
            if (!hasBuf) buf = value.ToString("0.###", CultureInfo.InvariantCulture);

            GUI.SetNextControlName(key);
            string next = width > 0f
                ? GUILayout.TextField(buf, GUILayout.Width(width))
                : GUILayout.TextField(buf);

            if (next != buf) _numBuf[key] = next;

            float parsed;
            if (float.TryParse(next.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                return parsed;
            return value;
        }

        private static Col4 ColorSliders(Col4 c)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("RGB:", GUILayout.Width(36f));
            c.r = GUILayout.HorizontalSlider(c.r, 0f, 1f);
            c.g = GUILayout.HorizontalSlider(c.g, 0f, 1f);
            c.b = GUILayout.HorizontalSlider(c.b, 0f, 1f);
            c.a = 1f;
            GUILayout.EndHorizontal();
            return c;
        }

        private static RoadPathData FindRoadPath(SceneData d, string id) { return d.roadPaths.Find(x => x.id == id); }
        private static RoadSlabData FindRoadSlab(SceneData d, string id) { return d.roadSlabs.Find(x => x.id == id); }
        private static WirePathData FindWirePath(SceneData d, string id) { return d.wirePaths.Find(x => x.id == id); }
        private static WireSwitchData FindSwitch(SceneData d, string id) { return d.wireSwitches.Find(x => x.id == id); }
        private static SceneObjectData FindObject(SceneData d, string id) { return d.objects.Find(x => x.id == id); }
        private static StopData FindStop(SceneData d, string id) { return d.stops.Find(x => x.id == id); }
        private static RouteData FindRoute(SceneData d, string id) { return d.routes.Find(x => x.id == id); }
    }
}
