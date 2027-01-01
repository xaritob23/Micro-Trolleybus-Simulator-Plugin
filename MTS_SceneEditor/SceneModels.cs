using System;
using System.Collections.Generic;
using UnityEngine;

namespace MTS_SceneEditor
{
    [Serializable]
    public struct Vec3
    {
        public float x;
        public float y;
        public float z;

        public Vec3(float x, float y, float z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public Vector3 ToUnity()
        {
            return new Vector3(x, y, z);
        }

        public static Vec3 FromUnity(Vector3 v)
        {
            return new Vec3(Round3(v.x), Round3(v.y), Round3(v.z));
        }

        private static float Round3(float v)
        {
            return (float)Math.Round(v, 3);
        }

        public override string ToString()
        {
            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "({0:0.##}, {1:0.##}, {2:0.##})", x, y, z);
        }
    }

    [Serializable]
    public struct Col4
    {
        public float r;
        public float g;
        public float b;
        public float a;

        public Col4(float r, float g, float b, float a = 1f)
        {
            this.r = r;
            this.g = g;
            this.b = b;
            this.a = a;
        }

        public Color ToUnity()
        {
            return new Color(r, g, b, a <= 0f ? 1f : a);
        }

        public static Col4 FromUnity(Color c)
        {
            return new Col4(c.r, c.g, c.b, c.a);
        }
    }

    [Serializable]
    public class SceneData
    {
        public int formatVersion = 1;
        public string name = "NewScene";
        // "" = пустой хост (_NSK 0.8 со снятым городом) | "_OldCity" = Старый город с заменой КС на нашу
        public string baseMap = "";
        public string description = "Пользовательская сцена MTS";
        public string author = "Player";
        public AtmosphereData atmosphere = new AtmosphereData();
        public GroundData ground = new GroundData();
        public SpawnData spawn = new SpawnData();
        public List<RoadPathData> roadPaths = new List<RoadPathData>();
        public List<RoadSlabData> roadSlabs = new List<RoadSlabData>();
        public List<WirePathData> wirePaths = new List<WirePathData>();
        public List<WireSwitchData> wireSwitches = new List<WireSwitchData>();
        public List<SceneObjectData> objects = new List<SceneObjectData>();
        public List<StopData> stops = new List<StopData>();
        public List<RouteData> routes = new List<RouteData>();
        // Ручные правки авто-опор КС (поворот вокруг точки КС, перенос, удаление).
        // Ключ опоры: wireId + "|" + имя авто-опоры, например "wire_ab12cd|Pole_2_start".
        public List<WirePoleData> wirePoles = new List<WirePoleData>();
        // Пути скрытых игроком родных объектов сцены (трамвай, постройки и т.п.) — применяются при каждой загрузке
        public List<string> hiddenObjects = new List<string>();
        // Версия автоконвертации КС Старого города: 2 = сшивка без дублей _nsk08,
        // 3 = геометрия по реальным мешам проводов (MeshCollider.sharedMesh / двойник _nsk08).
        // Старые сцены с версией < 3 автоматически переконвертируются один раз.
        public int wireGenVersion = 0;

        public void EnsureLists()
        {
            if (atmosphere == null) atmosphere = new AtmosphereData();
            if (ground == null) ground = new GroundData();
            if (spawn == null) spawn = new SpawnData();
            if (roadPaths == null) roadPaths = new List<RoadPathData>();
            if (roadSlabs == null) roadSlabs = new List<RoadSlabData>();
            if (wirePaths == null) wirePaths = new List<WirePathData>();
            if (wireSwitches == null) wireSwitches = new List<WireSwitchData>();
            if (objects == null) objects = new List<SceneObjectData>();
            if (stops == null) stops = new List<StopData>();
            if (routes == null) routes = new List<RouteData>();
            if (wirePoles == null) wirePoles = new List<WirePoleData>();
            if (hiddenObjects == null) hiddenObjects = new List<string>();
        }
    }

    [Serializable]
    public class AtmosphereData
    {
        // "daytime", "SkyCloudy", "SkyHaloSky", "SkyMorning"
        public string skyboxPreset = "daytime";
        public float sunPitch = 45f;
        public float sunYaw = 320f;
        public float sunIntensity = 1.05f;
        public Col4 sunColor = new Col4(1.0f, 0.96f, 0.85f, 1f);
        public Col4 ambientColor = new Col4(0.68f, 0.72f, 0.78f, 1f);
        public bool fogEnabled = false;
        public float fogDensity = 0.0045f;
        public Col4 fogColor = new Col4(0.75f, 0.82f, 0.90f, 1f);
    }

    [Serializable]
    public class GroundData
    {
        public bool enabled = true;
        public float sizeX = 500f;
        public float sizeZ = 500f;
        public float y = -0.06f;
        public Col4 color = new Col4(0.30f, 0.44f, 0.27f, 1f);
        // "grass" | "concrete" | "asphalt" | "gravel" | "grid" | "none"
        public string surfacePreset = "grass";
        public string texturePath = "";
        // Ключ текстуры, взятой из самой игры (см. AvailableGameTextures). Пусто = не использовать.
        public string gameTextureKey = "";
        public float uvTile = 48f;
        public bool showGrid = false;
    }

    [Serializable]
    public class SpawnData
    {
        public Vec3 position = new Vec3(0f, 0f, -15f);
        // 0 = движение к +Z, 90 = к +X, 180 = к -Z, 270 = к -X
        public float yawDeg = 0f;
        public string trolleyModel = "T2";
        public bool autoConnectPoles = true;
        public float spawnHeightOffset = 0.78f;
    }

    [Serializable]
    public class RoadPathData
    {
        public string id = "";
        public string name = "RoadPath";
        public List<Vec3> points = new List<Vec3>();
        public bool closedLoop = false;
        public bool smoothCorners = false;
        public int curveSubdivisions = 4;
        // Дуга между двумя точками: изгиб в середине пролёта (м, + вправо по ходу) и число сегментов дуги.
        public float arcBend = 0f;
        public int arcSubdivisions = 8;
        // Число полос: 0 = ширина задаётся вручную (width), 1..6 = ширина считается как lanes * laneWidth.
        public int lanes = 0;
        public float laneWidth = 3.6f;
        public float width = 7.5f;
        public float thickness = 0.16f;
        public bool hasCurbs = true;
        public float curbWidth = 0.25f;
        public float curbHeight = 0.14f;
        public bool hasMarkings = true;
        public Col4 color = new Col4(0.24f, 0.24f, 0.26f, 1f);
        public Col4 curbColor = new Col4(0.62f, 0.62f, 0.60f, 1f);
        public string texturePath = "";
        public string gameTextureKey = "";
        public float uvScale = 0.125f;
    }

    [Serializable]
    public class RoadSlabData
    {
        public string id = "";
        public string name = "RoadSlab";
        // "slab" | "ramp" | "intersection"
        public string kind = "slab";
        public Vec3 position = new Vec3(0f, 0f, 0f);
        public Vec3 rotation = new Vec3(0f, 0f, 0f);
        public Vec3 scale = new Vec3(10f, 0.2f, 20f);
        public Col4 color = new Col4(0.24f, 0.24f, 0.26f, 1f);
        public string texturePath = "";
        public string gameTextureKey = "";
        public float uvTile = 1f;
    }

    [Serializable]
    public class WirePathData
    {
        public string id = "";
        public string name = "WirePath";
        // Точки оси КС (абсолютные мировые координаты провода; по умолчанию Y = +3.44 над дорогой)
        public List<Vec3> nodes = new List<Vec3>();
        public bool closedLoop = false;
        // Эталонные значения MTS из _NSK 0.8:
        // расстояние между WireL и WireR ~ 0.34 м, высота над дорогой ~ 3.44 м
        public float wireSpacing = 0.34f;
        public float wireThickness = 0.022f;
        public float segmentOverlap = 0.03f;
        public bool generateLeft = true;
        public bool generateRight = true;
        public bool autoPoles = true;
        public float poleSpacing = 26f;
        public float poleOffset = 4.20f;
        // 1 = справа от направления, -1 = слева от направления
        public int poleSide = 1;
        // Сторона опор: 0 = только с одной стороны (poleSide), 1 = с обеих сторон дороги
        public int poleSides = 0;
        // true = сторона подбирается автоматически (по родным опорам _OldCity / знаку poleSide)
        public bool autoPoleSide = true;
        // Ставить собственные опоры даже если рядом есть родные (в т.ч. на поворотах)
        public bool ignoreNativePoles = false;
        public float poleGroundY = 0f;
        // Объединять близкие опоры разных линий КС (2 провода на 1 Т-образный столб)
        public bool shareNearbyPoles = true;
        public float sharePoleRadius = 11f;
        public Col4 wireColor = new Col4(0.11f, 0.11f, 0.12f, 1f);
    }

    [Serializable]
    public class WirePoleData
    {
        public string id = "";
        // Ключ авто-опоры: wireId + "|" + имя опоры ("Pole_2_start", "Pole_2_end", "Pole_1_24"...)
        public string key = "";
        public string wireId = "";
        public string name = "Опора КС";
        // Абсолютная позиция основания (используется при moved = true)
        public Vec3 position = new Vec3(0f, 0f, 0f);
        // Поворот всей опоры вокруг точки КС (градусы, накопленный)
        public float yawDeg = 0f;
        public bool moved = false;
        public bool removed = false;
    }

    [Serializable]
    public class WireSwitchData
    {
        public string id = "";
        public string name = "Strelka";
        public Vec3 position = new Vec3(0f, 3.44f, 0f);
        public float yawDeg = 0f;
        public Vec3 triggerSize = new Vec3(2.6f, 2.0f, 4.2f);
        public string entryWirePathId = "";
        // Имена дочерних объектов сегментов проводов или ID/имена WirePath
        public string toLeftWirePathId = "";
        public string toRightWirePathId = "";
        public string routesToLeft = "1";
        public string routesToRight = "2";
        // Усиленный столб для стрелки и режим обратной (сходящейся 2->1) стрелки
        public bool hasPole = true;
        public int poleSide = 1;
        public float poleOffset = 4.6f;
        public float poleGroundY = 0f;
        public bool isBackSwitch = false;
    }

    [Serializable]
    public class SceneObjectData
    {
        public string id = "";
        public string name = "Object";
        // "cube" | "platform" | "cylinder" | "ramp" | "pole" | "building" | "tree" | "lightpost" | "obj"
        public string kind = "cube";
        public Vec3 position = new Vec3(0f, 0f, 0f);
        public Vec3 rotation = new Vec3(0f, 0f, 0f);
        public Vec3 scale = new Vec3(4f, 4f, 4f);
        public Col4 color = new Col4(0.72f, 0.72f, 0.70f, 1f);
        public float glossiness = 0.15f;
        public bool castShadows = true;
        public string modelPath = "";    // относительный путь в CustomScenes/<Scene>/Models/ или абсолютный
        public string texturePath = "";  // относительный путь PNG или пусто
        public bool mirrorX = true;      // как в MTS_CustomTrolley (экспорт Blender OBJ)
        // "auto" | "box" | "mesh" | "none"
        public string colliderMode = "auto";
    }

    [Serializable]
    public class StopData
    {
        public string id = "";
        public string name = "Остановка";
        public Vec3 position = new Vec3(0f, 0f, 0f);
        public float yawDeg = 0f;
        public float length = 10f;
        public float width = 2.6f;
        public bool useNativeModel = true;
        public Col4 shelterColor = new Col4(0.18f, 0.42f, 0.72f, 1f);
    }

    [Serializable]
    public class RouteData
    {
        public string id = "";
        public string name = "1";
        public bool closedLoop = false;
        public List<Vec3> points = new List<Vec3>();
    }

    public static class SceneId
    {
        public static string New(string prefix)
        {
            return prefix + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
        }
    }

    public static class SceneMath
    {
        public static Vector3 YawToForward(float yawDeg)
        {
            float rad = yawDeg * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
        }

        public static float ForwardToYaw(Vector3 fwd)
        {
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) return 0f;
            return Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
        }

        // Важно: в MTS перед троллейбуса направлен по локальному -Z!
        public static Quaternion SpawnRotationFromYaw(float yawDeg)
        {
            Vector3 fwd = YawToForward(yawDeg);
            return Quaternion.LookRotation(-fwd, Vector3.up);
        }

        // Ширина дороги с учётом числа полос (lanes > 0 → lanes * laneWidth).
        public static float RoadWidth(RoadPathData rp)
        {
            if (rp == null) return 7.5f;
            if (rp.lanes > 0) return Mathf.Max(1.5f, rp.lanes * Mathf.Max(1.2f, rp.laneWidth));
            return Mathf.Max(1f, rp.width);
        }

        // Точка на Y-оси, повёрнутая вокруг центра (для поворота опоры вокруг точки КС).
        public static Vector3 OrbitY(Vector3 p, Vector3 center, float deg)
        {
            Vector3 rel = new Vector3(p.x - center.x, 0f, p.z - center.z);
            Vector3 r = Quaternion.Euler(0f, deg, 0f) * rel;
            return new Vector3(center.x + r.x, p.y, center.z + r.z);
        }

        // Смещение полилинии вбок на lateral метров (с учётом сглаженных углов).
        public static List<Vector3> OffsetPolyline(List<Vector3> pts, bool closed, float lateral)
        {
            var res = new List<Vector3>();
            if (pts == null) return res;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 r = MeshPrimitives.ComputeMiterRight(pts, i, closed);
                Vector3 p = pts[i] + r * lateral;
                p.y = pts[i].y;
                res.Add(p);
            }
            return res;
        }

        // Раскладка дороги: дуга между каждой парой точек (arcBend/arcSubdivisions) + сглаживание углов.
        public static List<Vector3> ExpandRoadPath(RoadPathData rp)
        {
            var result = new List<Vector3>();
            if (rp == null || rp.points == null || rp.points.Count == 0) return result;
            int n = rp.points.Count;
            var raw = new List<Vector3>(n);
            for (int i = 0; i < n; i++) raw.Add(rp.points[i].ToUnity());
            if (n < 2) return raw;

            int arcSubs = Mathf.Clamp(rp.arcSubdivisions, 2, 24);
            bool useArc = Mathf.Abs(rp.arcBend) > 0.01f;
            List<Vector3> basePts;
            if (!useArc)
            {
                basePts = raw;
            }
            else
            {
                basePts = new List<Vector3>();
                int segCount = rp.closedLoop ? n : n - 1;
                for (int si = 0; si < segCount; si++)
                {
                    Vector3 p0 = raw[si];
                    Vector3 p1 = raw[(si + 1) % n];
                    Vector3 flat = new Vector3(p1.x - p0.x, 0f, p1.z - p0.z);
                    if (flat.sqrMagnitude < 1e-4f)
                    {
                        basePts.Add(p0);
                        continue;
                    }
                    Vector3 right = Vector3.Cross(Vector3.up, flat.normalized);
                    // Контрольная точка квадратичной Безье: середина пролёта + 2*изгиб (вершина дуги = arcBend)
                    Vector3 ctrl = (p0 + p1) * 0.5f + right * (rp.arcBend * 2f);
                    for (int sub = 0; sub < arcSubs; sub++)
                    {
                        float t = (float)sub / arcSubs;
                        basePts.Add(QuadraticBezier(p0, ctrl, p1, t));
                    }
                }
                if (!rp.closedLoop) basePts.Add(raw[n - 1]);
            }

            if (rp.smoothCorners && basePts.Count >= 3 && rp.curveSubdivisions >= 2)
            {
                return ExpandPoints(basePts, rp.closedLoop, true, rp.curveSubdivisions);
            }
            return basePts;
        }

        private static Vector3 QuadraticBezier(Vector3 p0, Vector3 c, Vector3 p1, float t)
        {
            float u = 1f - t;
            return p0 * (u * u) + c * (2f * u * t) + p1 * (t * t);
        }

        public static List<Vector3> ExpandPolyline(List<Vec3> raw, bool closed, bool smooth, int subdivisions)
        {
            var pts = new List<Vector3>();
            if (raw == null) return pts;
            for (int i = 0; i < raw.Count; i++) pts.Add(raw[i].ToUnity());
            return ExpandPoints(pts, closed, smooth, subdivisions);
        }

        public static List<Vector3> ExpandPoints(List<Vector3> pts, bool closed, bool smooth, int subdivisions)
        {
            var result = new List<Vector3>();
            if (pts == null || pts.Count == 0) return result;
            if (!smooth || pts.Count < 3 || subdivisions < 2)
            {
                return pts;
            }

            int count = pts.Count;
            int segCount = closed ? count : count - 1;
            for (int i = 0; i < segCount; i++)
            {
                Vector3 p0 = pts[(i - 1 + count) % count];
                Vector3 p1 = pts[i];
                Vector3 p2 = pts[(i + 1) % count];
                Vector3 p3 = pts[(i + 2) % count];
                if (!closed)
                {
                    if (i == 0) p0 = p1 + (p1 - p2);
                    if (i == count - 2) p3 = p2 + (p2 - p1);
                }
                for (int s = 0; s < subdivisions; s++)
                {
                    float t = (float)s / subdivisions;
                    result.Add(CatmullRom(p0, p1, p2, p3, t));
                }
            }
            if (!closed) result.Add(pts[count - 1]);
            return result;
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * (
                (2f * p1) +
                (-p0 + p2) * t +
                (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                (-p0 + 3f * p1 - 3f * p2 + p3) * t3
            );
        }
    }
}
