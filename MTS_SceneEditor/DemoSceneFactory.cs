using System.Collections.Generic;
using UnityEngine;

namespace MTS_SceneEditor
{
    internal static class DemoSceneFactory
    {
        public static SceneData CreateDemoPoligon(string name)
        {
            var s = new SceneData();
            s.formatVersion = 1;
            s.name = string.IsNullOrEmpty(name) ? "Demo_Poligon" : name;
            s.description = "Тестовый овальный полигон: гладкая дорога, замкнутая КС (3.44 м / 0.34 м), опоры, 2 остановки, депо, маршрут.";
            s.author = "MTS_SceneEditor";

            s.atmosphere = new AtmosphereData
            {
                skyboxPreset = "daytime",
                sunPitch = 42f,
                sunYaw = 325f,
                sunIntensity = 1.1f,
                sunColor = new Col4(1f, 0.96f, 0.86f, 1f),
                ambientColor = new Col4(0.66f, 0.72f, 0.78f, 1f),
                fogEnabled = true,
                fogDensity = 0.0028f,
                fogColor = new Col4(0.76f, 0.84f, 0.92f, 1f)
            };

            s.ground = new GroundData
            {
                enabled = true,
                sizeX = 420f,
                sizeZ = 420f,
                y = -0.06f,
                color = new Col4(0.32f, 0.46f, 0.24f, 1f),
                surfacePreset = "grass",
                texturePath = "",
                uvTile = 48f,
                showGrid = false
            };

            // Строим замкнутый овал: прямые 120 м (z=-60..+60), полукруги R=25 м по 24 сегмента
            float rx = 25f;
            float halfStraight = 60f;
            int arcSegs = 24;

            var roadPts = new List<Vec3>();
            var wirePts = new List<Vec3>();
            var routePts = new List<Vec3>();

            // Восточная прямая (движение к +Z, x = +25)
            for (int i = 0; i < 6; i++)
            {
                float z = Mathf.Lerp(-halfStraight, halfStraight, (float)i / 6f);
                AddLoopPt(roadPts, wirePts, routePts, rx, z);
            }

            // Северная дуга: от (25, 60) через (0, 85) к (-25, 60)
            for (int i = 0; i < arcSegs; i++)
            {
                float a = Mathf.Lerp(0f, Mathf.PI, (float)i / arcSegs);
                float x = Mathf.Cos(a) * rx;
                float z = halfStraight + Mathf.Sin(a) * rx;
                AddLoopPt(roadPts, wirePts, routePts, x, z);
            }

            // Западная прямая (движение к -Z, x = -25)
            for (int i = 0; i < 6; i++)
            {
                float z = Mathf.Lerp(halfStraight, -halfStraight, (float)i / 6f);
                AddLoopPt(roadPts, wirePts, routePts, -rx, z);
            }

            // Южная дуга: от (-25, -60) через (0, -85) к (25, -60)
            for (int i = 0; i < arcSegs; i++)
            {
                float a = Mathf.Lerp(Mathf.PI, Mathf.PI * 2f, (float)i / arcSegs);
                float x = Mathf.Cos(a) * rx;
                float z = -halfStraight + Mathf.Sin(a) * rx;
                AddLoopPt(roadPts, wirePts, routePts, x, z);
            }

            s.roadPaths.Add(new RoadPathData
            {
                id = "road_oval",
                name = "Овальный полигон",
                points = roadPts,
                closedLoop = true,
                smoothCorners = false,
                curveSubdivisions = 1,
                width = 7.6f,
                thickness = 0.16f,
                hasCurbs = true,
                curbWidth = 0.25f,
                curbHeight = 0.14f,
                hasMarkings = true,
                color = new Col4(0.24f, 0.24f, 0.26f, 1f),
                curbColor = new Col4(0.64f, 0.64f, 0.62f, 1f),
                uvScale = 0.125f
            });

            s.wirePaths.Add(new WirePathData
            {
                id = "wire_oval",
                name = "КС Овал",
                nodes = wirePts,
                closedLoop = true,
                wireSpacing = 0.34f,
                wireThickness = 0.022f,
                segmentOverlap = 0.03f,
                generateLeft = true,
                generateRight = true,
                autoPoles = true,
                poleSpacing = 24f,
                poleOffset = 4.20f,
                poleSide = 1,
                poleGroundY = 0f,
                wireColor = new Col4(0.10f, 0.10f, 0.11f, 1f)
            });

            // Асфальтовая площадка в центре (депо-платформа)
            s.roadSlabs.Add(new RoadSlabData
            {
                id = "slab_center",
                name = "Площадка в центре",
                kind = "slab",
                position = new Vec3(0f, -0.09f, 0f),
                rotation = new Vec3(0f, 0f, 0f),
                scale = new Vec3(32f, 0.16f, 52f),
                color = new Col4(0.32f, 0.32f, 0.34f, 1f)
            });

            // Две остановки справа по ходу движения
            s.stops.Add(new StopData
            {
                id = "stop_east",
                name = "Учебное депо",
                position = new Vec3(29.8f, 0f, 18f),
                yawDeg = 180f,
                length = 10f,
                width = 2.6f,
                shelterColor = new Col4(0.16f, 0.44f, 0.78f, 1f)
            });
            s.stops.Add(new StopData
            {
                id = "stop_west",
                name = "Северный парк",
                position = new Vec3(-29.8f, 0f, -15f),
                yawDeg = 0f,
                length = 10f,
                width = 2.6f,
                shelterColor = new Col4(0.18f, 0.56f, 0.36f, 1f)
            });

            // Ангар/диспетчерская и дома (достаточно далеко от трассы)
            s.objects.Add(new SceneObjectData
            {
                id = "obj_depot",
                name = "Здание депо",
                kind = "building",
                position = new Vec3(0f, 4.5f, 0f),
                rotation = new Vec3(0f, 0f, 0f),
                scale = new Vec3(14f, 9f, 24f),
                color = new Col4(0.76f, 0.74f, 0.68f, 1f),
                colliderMode = "box"
            });
            s.objects.Add(new SceneObjectData
            {
                id = "obj_house1",
                name = "Дом 1 (восток)",
                kind = "building",
                position = new Vec3(52f, 9f, -18f),
                scale = new Vec3(16f, 18f, 34f),
                color = new Col4(0.78f, 0.72f, 0.65f, 1f),
                colliderMode = "box"
            });
            s.objects.Add(new SceneObjectData
            {
                id = "obj_house2",
                name = "Дом 2 (восток)",
                kind = "building",
                position = new Vec3(54f, 11f, 32f),
                scale = new Vec3(16f, 22f, 26f),
                color = new Col4(0.68f, 0.73f, 0.77f, 1f),
                colliderMode = "box"
            });
            s.objects.Add(new SceneObjectData
            {
                id = "obj_house3",
                name = "Дом 3 (запад)",
                kind = "building",
                position = new Vec3(-52f, 8f, 14f),
                scale = new Vec3(16f, 16f, 30f),
                color = new Col4(0.80f, 0.77f, 0.70f, 1f),
                colliderMode = "box"
            });
            s.objects.Add(new SceneObjectData
            {
                id = "obj_house4",
                name = "Дом 4 (запад)",
                kind = "building",
                position = new Vec3(-54f, 12f, -34f),
                scale = new Vec3(15f, 24f, 26f),
                color = new Col4(0.74f, 0.67f, 0.64f, 1f),
                colliderMode = "box"
            });

            // Деревья вдоль бульвара и за дорогой
            Vector3[] trees = new Vector3[]
            {
                new Vector3(0f, 0f, 38f), new Vector3(-8f, 0f, 44f), new Vector3(8f, 0f, 44f),
                new Vector3(0f, 0f, -38f), new Vector3(-8f, 0f, -44f), new Vector3(8f, 0f, -44f),
                new Vector3(38f, 0f, -45f), new Vector3(39f, 0f, -30f), new Vector3(39f, 0f, 0f),
                new Vector3(39f, 0f, 38f), new Vector3(-39f, 0f, -45f), new Vector3(-39f, 0f, -2f),
                new Vector3(-39f, 0f, 32f), new Vector3(-39f, 0f, 48f),
                new Vector3(-16f, 0f, 96f), new Vector3(0f, 0f, 98f), new Vector3(16f, 0f, 96f),
                new Vector3(-16f, 0f, -96f), new Vector3(0f, 0f, -98f), new Vector3(16f, 0f, -96f)
            };
            for (int i = 0; i < trees.Length; i++)
            {
                s.objects.Add(new SceneObjectData
                {
                    id = "tree_" + i,
                    name = "Дерево " + (i + 1),
                    kind = "tree",
                    position = Vec3.FromUnity(trees[i]),
                    rotation = new Vec3(0f, i * 41f, 0f),
                    scale = new Vec3(1f, 0.9f + (i % 3) * 0.2f, 1f),
                    color = new Col4(0.24f, 0.46f, 0.20f, 1f),
                    colliderMode = "none"
                });
            }

            // Маршрут для ИИ (и совместимости со стрелками/RoutesMenu)
            s.routes.Add(new RouteData
            {
                id = "route_1",
                name = "1",
                closedLoop = true,
                points = routePts
            });

            // Спавн прямо под контактной сетью на восточной прямой (движение к +Z)
            s.spawn = new SpawnData
            {
                position = new Vec3(25f, 0f, -22f),
                yawDeg = 0f,
                trolleyModel = "T2",
                autoConnectPoles = true,
                spawnHeightOffset = 0.78f
            };

            return s;
        }

        public static SceneData CreateEmptyGrid(string name)
        {
            var s = new SceneData();
            s.formatVersion = 1;
            s.name = string.IsNullOrEmpty(name) ? "Empty_Grid" : name;
            s.description = "Пустая сетка со стартовым прямым участком дороги и КС (60 м).";
            s.author = "MTS_SceneEditor";

            s.atmosphere = new AtmosphereData
            {
                skyboxPreset = "daytime",
                sunPitch = 45f,
                sunYaw = 320f,
                sunIntensity = 1.05f,
                sunColor = new Col4(1f, 0.96f, 0.86f, 1f),
                ambientColor = new Col4(0.68f, 0.72f, 0.78f, 1f),
                fogEnabled = false
            };

            s.ground = new GroundData
            {
                enabled = true,
                sizeX = 400f,
                sizeZ = 400f,
                y = -0.06f,
                color = new Col4(0.56f, 0.58f, 0.56f, 1f),
                surfacePreset = "concrete",
                showGrid = true,
                uvTile = 40f
            };

            s.roadPaths.Add(new RoadPathData
            {
                id = "road_start",
                name = "Стартовая дорога",
                points = new List<Vec3> { new Vec3(0f, 0f, -30f), new Vec3(0f, 0f, 30f) },
                closedLoop = false,
                width = 7.6f,
                thickness = 0.16f,
                hasCurbs = true,
                hasMarkings = true
            });

            s.wirePaths.Add(new WirePathData
            {
                id = "wire_start",
                name = "Стартовая КС",
                nodes = new List<Vec3> { new Vec3(0f, 3.44f, -30f), new Vec3(0f, 3.44f, 30f) },
                closedLoop = false,
                wireSpacing = 0.34f,
                wireThickness = 0.022f,
                autoPoles = true,
                poleSpacing = 24f,
                poleOffset = 4.20f,
                poleSide = 1
            });

            s.spawn = new SpawnData
            {
                position = new Vec3(0f, 0f, -15f),
                yawDeg = 0f,
                trolleyModel = "T2",
                autoConnectPoles = true,
                spawnHeightOffset = 0.78f
            };

            return s;
        }

        private static void AddLoopPt(List<Vec3> road, List<Vec3> wire, List<Vec3> route, float x, float z)
        {
            road.Add(new Vec3(Round2(x), 0f, Round2(z)));
            wire.Add(new Vec3(Round2(x), 3.44f, Round2(z)));
            route.Add(new Vec3(Round2(x), 0.35f, Round2(z)));
        }

        private static float Round2(float v)
        {
            return Mathf.Round(v * 100f) * 0.01f;
        }

        // Создаёт сцену на основе встроенной карты Старого города (_OldCity, buildIndex = 2),
        // где вся геометрия города сохраняется, а контактная сеть переделывается на нашу.
        public static SceneData CreateOldCityBase(string sceneName)
        {
            var s = new SceneData();
            s.name = string.IsNullOrEmpty(sceneName) ? "OldCity_Custom" : sceneName;
            s.baseMap = "_OldCity";
            s.description = "Карта Старого города (_OldCity) с переделанной на нашу контактной сетью.";
            s.author = "MTS_SceneEditor";

            s.atmosphere = new AtmosphereData
            {
                skyboxPreset = "daytime",
                sunPitch = 45f,
                sunYaw = 320f,
                sunIntensity = 1.05f,
                sunColor = new Col4(1f, 0.96f, 0.86f, 1f),
                ambientColor = new Col4(0.68f, 0.72f, 0.78f, 1f),
                fogEnabled = true,
                fogDensity = 0.0022f,
                fogColor = new Col4(0.76f, 0.84f, 0.92f, 1f)
            };

            s.ground = new GroundData
            {
                enabled = false,
                sizeX = 400f,
                sizeZ = 400f,
                y = -0.06f,
                color = new Col4(0.32f, 0.46f, 0.24f, 1f),
                surfacePreset = "grass",
                uvTile = 48f,
                showGrid = false
            };

            // (0,0,0) = при первом входе автоматически подтянем точку спавна из самого _OldCity
            s.spawn = new SpawnData
            {
                position = new Vec3(0f, 0f, 0f),
                yawDeg = 0f,
                trolleyModel = "T2",
                autoConnectPoles = true,
                spawnHeightOffset = 0.78f
            };
            s.EnsureLists();
            return s;
        }
    }
}
