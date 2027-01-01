using System;
using UnityEngine;

namespace MTS_SceneEditor
{
    internal enum GizmoMode
    {
        Move,
        Rotate,
        Scale,
        All
    }

    internal enum GizmoAxis
    {
        None,
        X,
        Y,
        Z,
        All
    }

    internal struct GizmoSnapshot
    {
        public Vector3 position;
        public Vector3 eulerAngles;
        public Vector3 scale;
        public bool allowRotate;
        public bool allowScale;
        public bool allowAllAxis;
    }

    // 3-осевой гизмо в стиле Blender (Красный = X, Зелёный = Y, Синий = Z).
    // Рисуется через OnGUI поверх 3D-геометрии: не зависит от скрытых шейдеров и всегда чётко виден.
    // Поддерживает отдельные стрелки Move, дуги со стрелками и ручками Rotate,
    // стрелки-кубы Scale и универсальный режим All (всё одновременно).
    internal class TransformGizmo
    {
        public GizmoMode Mode = GizmoMode.Move;
        public float MoveSnap;     // 0 = без привязки
        public float RotateSnap;   // 0 = без привязки

        public bool IsDragging { get { return _activeAxis != GizmoAxis.None; } }
        public GizmoAxis ActiveAxis { get { return _activeAxis; } }
        public GizmoAxis HoverAxis { get { return _hoverAxis; } }

        private static readonly Color ColX = new Color(0.96f, 0.24f, 0.24f, 0.97f);
        private static readonly Color ColY = new Color(0.22f, 0.88f, 0.30f, 0.97f);
        private static readonly Color ColZ = new Color(0.26f, 0.58f, 1.00f, 0.97f);
        private static readonly Color ColAll = new Color(0.98f, 0.86f, 0.22f, 0.96f);
        private static readonly Color ColHover = new Color(1.00f, 0.96f, 0.36f, 1.00f);
        private static readonly Color ColBg = new Color(0.05f, 0.05f, 0.08f, 0.82f);

        private static Texture2D _whiteTex;
        private static GUIStyle _axisLabelStyle;
        private static GUIStyle _readoutStyle;

        private const float MoveLenSolo = 112f;
        private const float ScaleLenSolo = 110f;
        private const float RingRadiusSolo = 82f;

        private const float MoveLenAll = 86f;
        private const float RingRadiusAll = 62f;
        private const float ScaleLenAll = 126f;

        private const int RingSegments = 40;
        private const float PickLineDist = 14f;
        private const float PickHandleDist = 17f;
        private const float PickCenterDist = 15f;

        private GizmoAxis _hoverAxis = GizmoAxis.None;
        private GizmoMode _hoverSubMode = GizmoMode.Move;

        private GizmoAxis _activeAxis = GizmoAxis.None;
        private GizmoMode _activeSubMode = GizmoMode.Move;

        private GizmoSnapshot _startSnap;
        private GizmoSnapshot _curSnap;

        private Vector3 _dragOrigin;
        private Vector3 _dragAxisDir;
        private Plane _dragPlane;
        private Vector3 _dragStartHit;
        private Vector2 _dragStartMouse;
        private Vector2 _dragAxisDir2D;
        private float _dragLastAngle;
        private float _dragAccumAngle;
        private string _readoutText = "";

        private static void EnsureAssets()
        {
            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _whiteTex.SetPixel(0, 0, Color.white);
                _whiteTex.Apply(false);
            }
            if (_axisLabelStyle == null)
            {
                _axisLabelStyle = new GUIStyle(GUI.skin.label);
                _axisLabelStyle.fontStyle = FontStyle.Bold;
                _axisLabelStyle.fontSize = 11;
                _axisLabelStyle.alignment = TextAnchor.MiddleCenter;
            }
            if (_readoutStyle == null)
            {
                _readoutStyle = new GUIStyle(GUI.skin.box);
                _readoutStyle.fontSize = 11;
                _readoutStyle.fontStyle = FontStyle.Bold;
                _readoutStyle.alignment = TextAnchor.MiddleLeft;
                _readoutStyle.padding = new RectOffset(6, 6, 3, 3);
            }
        }

        public void CancelDrag()
        {
            _activeAxis = GizmoAxis.None;
            _readoutText = "";
        }

        // Возвращает true, если мышь занята гизмо (клик не должен идти в raycast выбора/расстановки).
        public bool HandleInput(
            Camera cam,
            bool hasTarget,
            GizmoSnapshot snap,
            bool mouseBlockedByUi,
            Action onBeginDrag,
            Action<GizmoSnapshot> onDragUpdate,
            Action<GizmoSnapshot> onEndDrag)
        {
            if (cam == null || !hasTarget)
            {
                _hoverAxis = GizmoAxis.None;
                _activeAxis = GizmoAxis.None;
                _readoutText = "";
                return false;
            }

            Vector2 mouseGui = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);

            // Продолжение активного перетаскивания
            if (_activeAxis != GizmoAxis.None)
            {
                if (Input.GetMouseButton(0))
                {
                    bool fine = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                    UpdateActiveDrag(cam, _activeSubMode, mouseGui, fine);
                    if (onDragUpdate != null) onDragUpdate(_curSnap);
                    return true;
                }
                else
                {
                    GizmoSnapshot finalSnap = _curSnap;
                    _activeAxis = GizmoAxis.None;
                    _readoutText = "";
                    if (onEndDrag != null) onEndDrag(finalSnap);
                    return true;
                }
            }

            if (mouseBlockedByUi || Input.GetMouseButton(1))
            {
                _hoverAxis = GizmoAxis.None;
                return false;
            }

            GizmoMode hitMode;
            _hoverAxis = HitTestAll(cam, snap, mouseGui, out hitMode);
            _hoverSubMode = hitMode;

            if (_hoverAxis != GizmoAxis.None && Input.GetMouseButtonDown(0))
            {
                _activeAxis = _hoverAxis;
                _activeSubMode = hitMode;
                _startSnap = snap;
                _curSnap = snap;
                _dragOrigin = snap.position;
                _dragStartMouse = mouseGui;
                _dragAccumAngle = 0f;
                _readoutText = "";

                if (_activeAxis != GizmoAxis.All)
                {
                    _dragAxisDir = AxisWorldVector(_activeAxis);
                    BuildMoveDragPlane(cam, _dragOrigin, _dragAxisDir, Input.mousePosition);
                    Vector2 c2;
                    Vector2 e2;
                    if (ProjectAxis(cam, _dragOrigin, _dragAxisDir, GetAxisLen(_activeSubMode), out c2, out e2))
                    {
                        Vector2 d2 = e2 - c2;
                        _dragAxisDir2D = d2.sqrMagnitude > 1f ? d2.normalized : Vector2.right;
                        Vector2 rel = mouseGui - c2;
                        _dragLastAngle = Mathf.Atan2(rel.y, rel.x) * Mathf.Rad2Deg;
                    }
                    else
                    {
                        _dragAxisDir2D = Vector2.right;
                        _dragLastAngle = 0f;
                    }
                }
                else
                {
                    _dragPlane = new Plane(-cam.transform.forward, _dragOrigin);
                    Ray r = cam.ScreenPointToRay(Input.mousePosition);
                    float enter;
                    _dragStartHit = _dragPlane.Raycast(r, out enter) ? r.GetPoint(enter) : _dragOrigin;
                    _dragAxisDir2D = (Vector2.right + Vector2.down).normalized;
                }

                if (onBeginDrag != null) onBeginDrag();
                return true;
            }

            return false;
        }

        public void Draw(Camera cam, bool hasTarget, GizmoSnapshot snap)
        {
            if (cam == null || !hasTarget) return;
            EnsureAssets();

            Vector3 origin = _activeAxis != GizmoAxis.None ? _curSnap.position : snap.position;
            Vector3 sp = cam.WorldToScreenPoint(origin);
            if (sp.z <= 0.1f) return;

            GizmoMode effMode = GetEffectiveDrawMode(snap);
            Vector2 center = new Vector2(sp.x, Screen.height - sp.y);

            if (effMode == GizmoMode.All)
            {
                if (snap.allowRotate)
                {
                    DrawRotateRings(cam, origin, RingRadiusAll, true);
                }
                if (snap.allowScale)
                {
                    DrawScaleHandles(cam, origin, ScaleLenAll, true);
                }
                DrawMoveArrows(cam, origin, MoveLenAll, true);
                DrawCenterHandle(center, snap.allowAllAxis || snap.allowScale, GizmoMode.Move);
            }
            else if (effMode == GizmoMode.Rotate)
            {
                DrawRotateRings(cam, origin, RingRadiusSolo, false);
                DrawDot(center, 9f, ColBg);
                DrawDot(center, 5f, Color.white);
            }
            else if (effMode == GizmoMode.Scale)
            {
                DrawScaleHandles(cam, origin, ScaleLenSolo, false);
                DrawCenterHandle(center, true, GizmoMode.Scale);
            }
            else
            {
                DrawMoveArrows(cam, origin, MoveLenSolo, false);
                DrawCenterHandle(center, snap.allowAllAxis, GizmoMode.Move);
            }

            if (_activeAxis != GizmoAxis.None && !string.IsNullOrEmpty(_readoutText))
            {
                Vector2 m = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
                GUI.Box(new Rect(m.x + 18f, m.y - 26f, 195f, 24f), _readoutText, _readoutStyle);
            }
        }

        private void DrawCenterHandle(Vector2 center, bool interactive, GizmoMode targetMode)
        {
            if (!interactive)
            {
                DrawDot(center, 8f, ColBg);
                DrawDot(center, 5f, Color.white);
                return;
            }
            bool hi = IsHighlighted(targetMode, GizmoAxis.All) || IsHighlighted(GizmoMode.Scale, GizmoAxis.All);
            Color c = hi ? ColHover : ColAll;
            DrawSquare2D(center, hi ? 16f : 13f, ColBg);
            DrawSquare2D(center, hi ? 12f : 9f, c);
        }

        private void DrawMoveArrows(Camera cam, Vector3 origin, float len, bool compact)
        {
            GizmoAxis[] axes;
            Color[] cols;
            SortAxesBackToFront(cam, origin, len, out axes, out cols);

            for (int i = 0; i < 3; i++)
            {
                GizmoAxis ax = axes[i];
                Vector2 c2;
                Vector2 e2;
                if (!ProjectAxis(cam, origin, AxisWorldVector(ax), len, out c2, out e2)) continue;
                bool hi = IsHighlighted(GizmoMode.Move, ax);
                Color c = hi ? ColHover : cols[i];
                float thick = hi ? 5.6f : (compact ? 3.8f : 4.2f);
                float headLen = hi ? 22f : (compact ? 16f : 19f);
                float headHalfW = hi ? 9.5f : (compact ? 6.8f : 8.2f);

                DrawLine2D(c2, e2, thick + 2.6f, ColBg);
                DrawLine2D(c2, e2, thick, c);

                // Заполненный наконечник стрелы (с тёмной обводкой)
                Vector2 d = (e2 - c2).normalized;
                Vector2 tip = e2 + d * (headLen * 0.35f);
                DrawFilledArrowHead2D(d, tip, headLen + 3f, headHalfW + 1.8f, ColBg);
                DrawFilledArrowHead2D(d, tip - d * 1.2f, headLen, headHalfW, c);

                if (!compact)
                {
                    DrawAxisBadge(tip + d * 14f, ax.ToString(), c);
                }
            }
        }

        private void DrawScaleHandles(Camera cam, Vector3 origin, float len, bool compact)
        {
            GizmoAxis[] axes;
            Color[] cols;
            SortAxesBackToFront(cam, origin, len, out axes, out cols);

            for (int i = 0; i < 3; i++)
            {
                GizmoAxis ax = axes[i];
                Vector2 c2;
                Vector2 e2;
                if (!ProjectAxis(cam, origin, AxisWorldVector(ax), len, out c2, out e2)) continue;
                bool hi = IsHighlighted(GizmoMode.Scale, ax);
                Color c = hi ? ColHover : cols[i];
                Vector2 d = (e2 - c2).normalized;
                Vector2 n = new Vector2(-d.y, d.x);
                float thick = hi ? 5.0f : (compact ? 2.8f : 3.8f);

                // В универсальном режиме выносим стержень Scale за пределы стрелок Move
                Vector2 startDraw = compact ? (c2 + d * (MoveLenAll + 16f)) : c2;
                if (Vector2.Dot(e2 - startDraw, d) > 3f)
                {
                    DrawLine2D(startDraw, e2, thick + 2.4f, ColBg);
                    DrawLine2D(startDraw, e2, thick, c);
                }

                // Стрелочный шеврон (аналог стрелки) прямо перед кубом Scale
                Vector2 chevTip = e2 + d * (hi ? 16f : 13f);
                DrawFilledArrowHead2D(d, chevTip, hi ? 11f : 9f, hi ? 7f : 5.8f, ColBg);
                DrawFilledArrowHead2D(d, chevTip - d * 0.8f, hi ? 9f : 7.2f, hi ? 5.6f : 4.6f, c);

                // Крупная ручка-куб для захвата мышью
                float boxSz = hi ? 18f : (compact ? 14f : 15f);
                DrawSquare2D(e2, boxSz + 4f, ColBg);
                DrawSquare2D(e2, boxSz, c);
                // Внутренний контрастный штрих вдоль оси (визуальная "стрелка растяжения")
                DrawLine2D(e2 - d * (boxSz * 0.30f), e2 + d * (boxSz * 0.30f), 2.0f, ColBg);
                DrawLine2D(e2 - n * (boxSz * 0.14f) + d * (boxSz * 0.12f), e2 + d * (boxSz * 0.30f), 1.8f, ColBg);
                DrawLine2D(e2 + n * (boxSz * 0.14f) + d * (boxSz * 0.12f), e2 + d * (boxSz * 0.30f), 1.8f, ColBg);

                DrawAxisBadge(chevTip + d * 12f, ax.ToString(), c);
            }
        }

        private void DrawRotateRings(Camera cam, Vector3 origin, float radiusPx, bool compact)
        {
            GizmoAxis[] axes = new GizmoAxis[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z };
            Color[] cols = new Color[] { ColX, ColY, ColZ };
            float worldR = GetWorldScale(cam, origin, radiusPx);

            for (int aIdx = 0; aIdx < 3; aIdx++)
            {
                GizmoAxis axis = axes[aIdx];
                bool hi = IsHighlighted(GizmoMode.Rotate, axis);
                Color c = hi ? ColHover : cols[aIdx];
                float thick = hi ? 4.8f : (compact ? 2.6f : 3.4f);

                Vector3 u, v;
                GetRingBasis(axis, out u, out v);

                Vector2 prev = Vector2.zero;
                bool hasPrev = false;
                for (int i = 0; i <= RingSegments; i++)
                {
                    float ang = (float)i / RingSegments * Mathf.PI * 2f;
                    Vector3 wp = origin + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * worldR;
                    Vector3 sp = cam.WorldToScreenPoint(wp);
                    if (sp.z <= 0.1f) { hasPrev = false; continue; }
                    Vector2 cur = new Vector2(sp.x, Screen.height - sp.y);
                    if (hasPrev)
                    {
                        DrawLine2D(prev, cur, thick + 2.0f, ColBg);
                        DrawLine2D(prev, cur, thick, c);
                    }
                    prev = cur;
                    hasPrev = true;
                }

                // Аналог стрелок на дуге вращения: крупная ручка-узел + двусторонние наконечники вдоль касательной!
                float knobAngle = GetRotateKnobAngle(axis);
                Vector3 knobW = origin + (u * Mathf.Cos(knobAngle) + v * Mathf.Sin(knobAngle)) * worldR;
                Vector3 tangW = (-u * Mathf.Sin(knobAngle) + v * Mathf.Cos(knobAngle)).normalized;

                Vector3 spK = cam.WorldToScreenPoint(knobW);
                Vector3 spT = cam.WorldToScreenPoint(knobW + tangW * (worldR * 0.35f));
                if (spK.z > 0.1f && spT.z > 0.1f)
                {
                    Vector2 k2 = new Vector2(spK.x, Screen.height - spK.y);
                    Vector2 t2 = new Vector2(spT.x, Screen.height - spT.y);
                    Vector2 dir = (t2 - k2);
                    if (dir.sqrMagnitude > 1f)
                    {
                        dir.Normalize();
                        float span = hi ? 22f : (compact ? 16f : 19f);
                        float hLen = hi ? 12f : (compact ? 8.5f : 10f);
                        float hW = hi ? 6.5f : (compact ? 4.8f : 5.6f);

                        // Двусторонняя касательная стрелка поворота
                        DrawLine2D(k2 - dir * span, k2 + dir * span, hi ? 4.4f : 3.4f, ColBg);
                        DrawLine2D(k2 - dir * span, k2 + dir * span, hi ? 2.6f : 2.0f, c);
                        DrawFilledArrowHead2D(dir, k2 + dir * (span + 5f), hLen, hW, c);
                        DrawFilledArrowHead2D(-dir, k2 - dir * (span + 5f), hLen, hW, c);
                    }

                    // Крупный маркер с буквой оси прямо на кольце
                    float badgeR = hi ? 21f : (compact ? 17f : 19f);
                    DrawAxisBadgeLarge(k2, axis.ToString(), c, badgeR);
                }
            }
        }

        private bool IsHighlighted(GizmoMode mode, GizmoAxis axis)
        {
            if (_activeAxis != GizmoAxis.None)
            {
                return _activeSubMode == mode && _activeAxis == axis;
            }
            return _hoverSubMode == mode && _hoverAxis == axis;
        }

        private GizmoMode GetEffectiveDrawMode(GizmoSnapshot snap)
        {
            if (Mode == GizmoMode.All) return GizmoMode.All;
            if (Mode == GizmoMode.Rotate && !snap.allowRotate) return GizmoMode.Move;
            if (Mode == GizmoMode.Scale && !snap.allowScale) return GizmoMode.Move;
            return Mode;
        }

        private float GetAxisLen(GizmoMode subMode)
        {
            if (Mode == GizmoMode.All)
            {
                if (subMode == GizmoMode.Scale) return ScaleLenAll;
                if (subMode == GizmoMode.Rotate) return RingRadiusAll;
                return MoveLenAll;
            }
            if (subMode == GizmoMode.Scale) return ScaleLenSolo;
            if (subMode == GizmoMode.Rotate) return RingRadiusSolo;
            return MoveLenSolo;
        }

        private static float GetRotateKnobAngle(GizmoAxis axis)
        {
            // Разносим ручки X / Y / Z по разным сторонам, чтобы не слипались в кадре
            if (axis == GizmoAxis.X) return 0.45f;
            if (axis == GizmoAxis.Y) return 2.15f;
            return 3.85f;
        }

        private static void GetRingBasis(GizmoAxis axis, out Vector3 u, out Vector3 v)
        {
            Vector3 n = AxisWorldVector(axis);
            u = (axis == GizmoAxis.Y ? Vector3.right : Vector3.up);
            v = Vector3.Cross(n, u).normalized;
            u = Vector3.Cross(v, n).normalized;
        }

        private static void SortAxesBackToFront(Camera cam, Vector3 origin, float len, out GizmoAxis[] axes, out Color[] cols)
        {
            axes = new GizmoAxis[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z };
            cols = new Color[] { ColX, ColY, ColZ };
            float[] depths = new float[3];
            for (int i = 0; i < 3; i++)
            {
                Vector3 tipW = origin + AxisWorldVector(axes[i]) * GetWorldScale(cam, origin, len);
                depths[i] = cam.WorldToScreenPoint(tipW).z;
            }
            for (int i = 0; i < 2; i++)
            {
                for (int j = i + 1; j < 3; j++)
                {
                    if (depths[j] > depths[i])
                    {
                        float td = depths[i]; depths[i] = depths[j]; depths[j] = td;
                        GizmoAxis ta = axes[i]; axes[i] = axes[j]; axes[j] = ta;
                        Color tc = cols[i]; cols[i] = cols[j]; cols[j] = tc;
                    }
                }
            }
        }

        private void BuildMoveDragPlane(Camera cam, Vector3 origin, Vector3 axis, Vector3 mouseScreen)
        {
            Vector3 toCam = (cam.transform.position - origin).normalized;
            Vector3 planeNormal = Vector3.Cross(axis, Vector3.Cross(toCam, axis));
            if (planeNormal.sqrMagnitude < 1e-4f) planeNormal = toCam;
            else planeNormal.Normalize();

            _dragPlane = new Plane(planeNormal, origin);
            Ray ray = cam.ScreenPointToRay(mouseScreen);
            float enter;
            _dragStartHit = _dragPlane.Raycast(ray, out enter) ? ray.GetPoint(enter) : origin;
        }

        private void UpdateActiveDrag(Camera cam, GizmoMode subMode, Vector2 mouseGui, bool fine)
        {
            float sens = fine ? 0.2f : 1f;

            if (subMode == GizmoMode.Move)
            {
                Ray ray = cam.ScreenPointToRay(Input.mousePosition);
                float enter;
                if (!_dragPlane.Raycast(ray, out enter)) return;
                Vector3 hit = ray.GetPoint(enter);
                Vector3 delta = (hit - _dragStartHit) * sens;

                if (_activeAxis == GizmoAxis.All)
                {
                    Vector3 np = _startSnap.position + delta;
                    if (MoveSnap > 0f && !fine)
                    {
                        np.x = SnapVal(np.x, MoveSnap);
                        np.y = SnapVal(np.y, MoveSnap);
                        np.z = SnapVal(np.z, MoveSnap);
                    }
                    _curSnap.position = np;
                    _readoutText = string.Format("XYZ: {0:0.00}, {1:0.00}, {2:0.00}", np.x, np.y, np.z);
                }
                else
                {
                    float proj = Vector3.Dot(delta, _dragAxisDir);
                    if (MoveSnap > 0f && !fine) proj = SnapVal(proj, MoveSnap);
                    _curSnap.position = _startSnap.position + _dragAxisDir * proj;
                    _readoutText = string.Format("Move {0}: {1:+0.00;-0.00;0.00} м", _activeAxis, proj);
                }
            }
            else if (subMode == GizmoMode.Rotate)
            {
                Vector3 sp = cam.WorldToScreenPoint(_dragOrigin);
                Vector2 c2 = new Vector2(sp.x, Screen.height - sp.y);
                Vector2 rel = mouseGui - c2;
                float angleNow = Mathf.Atan2(rel.y, rel.x) * Mathf.Rad2Deg;
                float diff = Mathf.DeltaAngle(_dragLastAngle, angleNow);
                _dragLastAngle = angleNow;

                float sign = Vector3.Dot(cam.transform.forward, _dragAxisDir) >= 0f ? 1f : -1f;
                _dragAccumAngle += diff * sign * sens;

                float applied = _dragAccumAngle;
                if (RotateSnap > 0f && !fine) applied = SnapVal(applied, RotateSnap);

                Vector3 e = _startSnap.eulerAngles;
                if (_activeAxis == GizmoAxis.X) e.x = NormalizeAngle(e.x + applied);
                else if (_activeAxis == GizmoAxis.Y) e.y = NormalizeAngle(e.y + applied);
                else if (_activeAxis == GizmoAxis.Z) e.z = NormalizeAngle(e.z + applied);
                _curSnap.eulerAngles = e;
                _readoutText = string.Format("Rot {0}: {1:+0.0;-0.0;0.0}°", _activeAxis, applied);
            }
            else if (subMode == GizmoMode.Scale)
            {
                Vector2 md = (mouseGui - _dragStartMouse) * sens;
                float px = _activeAxis == GizmoAxis.All
                    ? (md.x - md.y) * 0.7f
                    : Vector2.Dot(md, _dragAxisDir2D);
                float factor = Mathf.Max(0.05f, 1f + px / 90f);

                Vector3 sc = _startSnap.scale;
                if (_activeAxis == GizmoAxis.All)
                {
                    sc *= factor;
                }
                else if (_activeAxis == GizmoAxis.X) sc.x = Mathf.Max(0.05f, sc.x * factor);
                else if (_activeAxis == GizmoAxis.Y) sc.y = Mathf.Max(0.05f, sc.y * factor);
                else if (_activeAxis == GizmoAxis.Z) sc.z = Mathf.Max(0.05f, sc.z * factor);

                _curSnap.scale = sc;
                _readoutText = string.Format("Scale {0}: ×{1:0.00}", _activeAxis, factor);
            }
        }

        private GizmoAxis HitTestAll(Camera cam, GizmoSnapshot snap, Vector2 mouseGui, out GizmoMode hitMode)
        {
            hitMode = GizmoMode.Move;
            Vector3 sp = cam.WorldToScreenPoint(snap.position);
            if (sp.z <= 0.1f) return GizmoAxis.None;
            Vector2 center = new Vector2(sp.x, Screen.height - sp.y);

            GizmoMode effMode = GetEffectiveDrawMode(snap);

            if (effMode == GizmoMode.All)
            {
                // 1) Приоритет: жёлтый центр (Move XYZ)
                if ((snap.allowAllAxis || snap.allowScale) && Vector2.Distance(mouseGui, center) <= PickCenterDist)
                {
                    hitMode = snap.allowAllAxis ? GizmoMode.Move : GizmoMode.Scale;
                    return GizmoAxis.All;
                }
                // 2) Кубы-стрелки Scale на концах
                if (snap.allowScale)
                {
                    GizmoAxis scTip = HitTestTipsOnly(cam, snap.position, ScaleLenAll, mouseGui, PickHandleDist + 2f);
                    if (scTip != GizmoAxis.None) { hitMode = GizmoMode.Scale; return scTip; }
                }
                // 3) Крупные ручки-стрелки Rotate на кольцах
                if (snap.allowRotate)
                {
                    GizmoAxis rtKnob = HitTestRotateKnobs(cam, snap.position, RingRadiusAll, mouseGui, PickHandleDist + 2f);
                    if (rtKnob != GizmoAxis.None) { hitMode = GizmoMode.Rotate; return rtKnob; }
                }
                // 4) Стрелки Move
                GizmoAxis mv = HitTestAxes(cam, snap.position, MoveLenAll, mouseGui, PickLineDist);
                if (mv != GizmoAxis.None) { hitMode = GizmoMode.Move; return mv; }
                // 5) Дуги Rotate
                if (snap.allowRotate)
                {
                    GizmoAxis rt = HitTestRotateRings(cam, snap.position, RingRadiusAll, mouseGui, PickLineDist - 1f);
                    if (rt != GizmoAxis.None) { hitMode = GizmoMode.Rotate; return rt; }
                }
                return GizmoAxis.None;
            }

            hitMode = effMode;

            if (effMode == GizmoMode.Rotate)
            {
                GizmoAxis kHit = HitTestRotateKnobs(cam, snap.position, RingRadiusSolo, mouseGui, PickHandleDist + 4f);
                if (kHit != GizmoAxis.None) return kHit;
                return HitTestRotateRings(cam, snap.position, RingRadiusSolo, mouseGui, PickLineDist + 1f);
            }

            if ((snap.allowAllAxis || effMode == GizmoMode.Scale) && Vector2.Distance(mouseGui, center) <= PickCenterDist)
            {
                return GizmoAxis.All;
            }

            float len = effMode == GizmoMode.Scale ? ScaleLenSolo : MoveLenSolo;
            GizmoAxis tipHit = HitTestTipsOnly(cam, snap.position, len, mouseGui, PickHandleDist + 3f);
            if (tipHit != GizmoAxis.None) return tipHit;
            return HitTestAxes(cam, snap.position, len, mouseGui, PickLineDist);
        }

        private GizmoAxis HitTestTipsOnly(Camera cam, Vector3 origin, float len, Vector2 mouseGui, float maxDist)
        {
            float best = maxDist;
            GizmoAxis hit = GizmoAxis.None;
            GizmoAxis[] axList = new GizmoAxis[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z };
            for (int i = 0; i < 3; i++)
            {
                Vector2 c2, e2;
                if (!ProjectAxis(cam, origin, AxisWorldVector(axList[i]), len, out c2, out e2)) continue;
                float d = Vector2.Distance(mouseGui, e2);
                if (d < best) { best = d; hit = axList[i]; }
            }
            return hit;
        }

        private GizmoAxis HitTestAxes(Camera cam, Vector3 origin, float len, Vector2 mouseGui, float maxDist)
        {
            float best = maxDist;
            GizmoAxis hit = GizmoAxis.None;
            GizmoAxis[] axList = new GizmoAxis[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z };
            for (int i = 0; i < 3; i++)
            {
                Vector2 c2, e2;
                if (!ProjectAxis(cam, origin, AxisWorldVector(axList[i]), len, out c2, out e2)) continue;
                float d = DistPointToSegment(mouseGui, c2, e2);
                if (d < best) { best = d; hit = axList[i]; }
            }
            return hit;
        }

        private GizmoAxis HitTestRotateKnobs(Camera cam, Vector3 origin, float radiusPx, Vector2 mouseGui, float maxDist)
        {
            float worldR = GetWorldScale(cam, origin, radiusPx);
            float best = maxDist;
            GizmoAxis hit = GizmoAxis.None;
            GizmoAxis[] axList = new GizmoAxis[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z };
            for (int i = 0; i < 3; i++)
            {
                Vector3 u, v;
                GetRingBasis(axList[i], out u, out v);
                float a = GetRotateKnobAngle(axList[i]);
                Vector3 wp = origin + (u * Mathf.Cos(a) + v * Mathf.Sin(a)) * worldR;
                Vector3 sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0.1f) continue;
                Vector2 kp = new Vector2(sp.x, Screen.height - sp.y);
                float d = Vector2.Distance(mouseGui, kp);
                if (d < best) { best = d; hit = axList[i]; }
            }
            return hit;
        }

        private GizmoAxis HitTestRotateRings(Camera cam, Vector3 origin, float radiusPx, Vector2 mouseGui, float maxDist)
        {
            float best = maxDist;
            GizmoAxis hit = GizmoAxis.None;
            GizmoAxis[] axes = new GizmoAxis[] { GizmoAxis.X, GizmoAxis.Y, GizmoAxis.Z };
            for (int i = 0; i < 3; i++)
            {
                float d = DistanceToRing(cam, origin, axes[i], radiusPx, mouseGui);
                if (d < best) { best = d; hit = axes[i]; }
            }
            return hit;
        }

        private float DistanceToRing(Camera cam, Vector3 origin, GizmoAxis axis, float radiusPx, Vector2 mouseGui)
        {
            Vector3 u, v;
            GetRingBasis(axis, out u, out v);
            float worldR = GetWorldScale(cam, origin, radiusPx);
            float best = 9999f;
            Vector2 prev = Vector2.zero;
            bool hasPrev = false;

            for (int i = 0; i <= RingSegments; i++)
            {
                float a = (float)i / RingSegments * Mathf.PI * 2f;
                Vector3 wp = origin + (u * Mathf.Cos(a) + v * Mathf.Sin(a)) * worldR;
                Vector3 sp = cam.WorldToScreenPoint(wp);
                if (sp.z <= 0.1f) { hasPrev = false; continue; }
                Vector2 cur = new Vector2(sp.x, Screen.height - sp.y);
                if (hasPrev)
                {
                    float d = DistPointToSegment(mouseGui, prev, cur);
                    if (d < best) best = d;
                }
                prev = cur;
                hasPrev = true;
            }
            return best;
        }

        private static bool ProjectAxis(Camera cam, Vector3 origin, Vector3 axisWorld, float pixelLen, out Vector2 start, out Vector2 end)
        {
            start = Vector2.zero;
            end = Vector2.zero;
            Vector3 sp0 = cam.WorldToScreenPoint(origin);
            if (sp0.z <= 0.1f) return false;

            float worldLen = GetWorldScale(cam, origin, pixelLen);
            Vector3 sp1 = cam.WorldToScreenPoint(origin + axisWorld * worldLen);
            if (sp1.z <= 0.05f) return false;

            start = new Vector2(sp0.x, Screen.height - sp0.y);
            end = new Vector2(sp1.x, Screen.height - sp1.y);
            return (end - start).sqrMagnitude > 2f;
        }

        private static float GetWorldScale(Camera cam, Vector3 worldPos, float targetPixels)
        {
            float dist = Mathf.Max(0.5f, Vector3.Dot(worldPos - cam.transform.position, cam.transform.forward));
            float frustumHeight = 2f * dist * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            return targetPixels * (frustumHeight / Mathf.Max(1f, Screen.height));
        }

        private static Vector3 AxisWorldVector(GizmoAxis axis)
        {
            if (axis == GizmoAxis.X) return Vector3.right;
            if (axis == GizmoAxis.Y) return Vector3.up;
            if (axis == GizmoAxis.Z) return Vector3.forward;
            return Vector3.zero;
        }

        private static float DistPointToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float sq = ab.sqrMagnitude;
            if (sq < 1e-4f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / sq);
            return Vector2.Distance(p, a + ab * t);
        }

        private static float SnapVal(float v, float step)
        {
            return Mathf.Round(v / step) * step;
        }

        private static float NormalizeAngle(float deg)
        {
            float a = deg % 360f;
            if (a > 180f) a -= 360f;
            if (a < -180f) a += 360f;
            return (float)Math.Round(a, 1);
        }

        private static void DrawLine2D(Vector2 a, Vector2 b, float width, Color color)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.8f) return;
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            Color prevC = GUI.color;
            Matrix4x4 prevM = GUI.matrix;
            GUI.color = color;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), _whiteTex);
            GUI.matrix = prevM;
            GUI.color = prevC;
        }

        private static void DrawFilledArrowHead2D(Vector2 dir, Vector2 tip, float length, float halfWidth, Color color)
        {
            Vector2 n = new Vector2(-dir.y, dir.x);
            int slices = 5;
            for (int i = 0; i < slices; i++)
            {
                float t0 = (float)i / slices;
                float t1 = (float)(i + 1) / slices;
                Vector2 pMid = tip - dir * (length * (t0 + t1) * 0.5f);
                float segLen = (length / slices) + 1.2f;
                float w = Mathf.Max(1.6f, halfWidth * 2f * t1);
                Vector2 a = pMid - dir * (segLen * 0.5f);
                Vector2 b = pMid + dir * (segLen * 0.5f);
                DrawLine2D(a, b, w, color);
            }
            // Подчищаем основание, чтобы треугольник был идеально ровным
            Vector2 baseMid = tip - dir * length;
            DrawLine2D(baseMid - n * (halfWidth * 0.96f), baseMid + n * (halfWidth * 0.96f), 2.0f, color);
        }

        private static void DrawSquare2D(Vector2 center, float size, Color color)
        {
            Color prevC = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size), _whiteTex);
            GUI.color = prevC;
        }

        private static void DrawDot(Vector2 center, float size, Color color)
        {
            DrawSquare2D(center, size, color);
        }

        private static void DrawAxisBadge(Vector2 pos, string label, Color color)
        {
            DrawAxisBadgeLarge(pos, label, color, 18f);
        }

        private static void DrawAxisBadgeLarge(Vector2 pos, string label, Color color, float size)
        {
            float half = size * 0.5f;
            Color prevC = GUI.color;
            GUI.color = ColBg;
            GUI.DrawTexture(new Rect(pos.x - half - 1.5f, pos.y - half - 1.5f, size + 3f, size + 3f), _whiteTex);
            GUI.color = color;
            GUI.Label(new Rect(pos.x - half, pos.y - half, size, size), label, _axisLabelStyle);
            GUI.color = prevC;
        }
    }
}
