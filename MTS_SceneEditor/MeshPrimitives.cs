using System.Collections.Generic;
using UnityEngine;

namespace MTS_SceneEditor
{
    internal static class MeshPrimitives
    {
        public static Mesh BuildBoxMesh(float sx, float sy, float sz)
        {
            float hx = sx * 0.5f;
            float hy = sy * 0.5f;
            float hz = sz * 0.5f;

            var verts = new List<Vector3>(24);
            var norms = new List<Vector3>(24);
            var uvs = new List<Vector2>(24);
            var tris = new List<int>(36);

            // Верх (+Y): (-,-) -> (-,+) -> (+,+) -> (+,-)
            AddQuad(verts, norms, uvs, tris,
                new Vector3(-hx, hy, -hz), new Vector3(-hx, hy, hz),
                new Vector3(hx, hy, hz), new Vector3(hx, hy, -hz),
                Vector3.up);
            // Низ (-Y)
            AddQuad(verts, norms, uvs, tris,
                new Vector3(-hx, -hy, hz), new Vector3(-hx, -hy, -hz),
                new Vector3(hx, -hy, -hz), new Vector3(hx, -hy, hz),
                Vector3.down);
            // Перед (+Z)
            AddQuad(verts, norms, uvs, tris,
                new Vector3(hx, -hy, hz), new Vector3(hx, hy, hz),
                new Vector3(-hx, hy, hz), new Vector3(-hx, -hy, hz),
                Vector3.forward);
            // Зад (-Z)
            AddQuad(verts, norms, uvs, tris,
                new Vector3(-hx, -hy, -hz), new Vector3(-hx, hy, -hz),
                new Vector3(hx, hy, -hz), new Vector3(hx, -hy, -hz),
                Vector3.back);
            // Право (+X)
            AddQuad(verts, norms, uvs, tris,
                new Vector3(hx, -hy, -hz), new Vector3(hx, hy, -hz),
                new Vector3(hx, hy, hz), new Vector3(hx, -hy, hz),
                Vector3.right);
            // Лево (-X)
            AddQuad(verts, norms, uvs, tris,
                new Vector3(-hx, -hy, hz), new Vector3(-hx, hy, hz),
                new Vector3(-hx, hy, -hz), new Vector3(-hx, -hy, -hz),
                Vector3.left);

            var mesh = new Mesh();
            mesh.name = "BoxMesh";
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Рампа: нижний край при z=-0.5, верхняя полка (высота y=+0.5) при z=+0.5 (масштабируется transform.localScale)
        public static Mesh BuildRampMesh()
        {
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            Vector3 bl0 = new Vector3(-0.5f, 0f, -0.5f);
            Vector3 br0 = new Vector3(0.5f, 0f, -0.5f);
            Vector3 bl1 = new Vector3(-0.5f, 0f, 0.5f);
            Vector3 br1 = new Vector3(0.5f, 0f, 0.5f);
            Vector3 tl1 = new Vector3(-0.5f, 1f, 0.5f);
            Vector3 tr1 = new Vector3(0.5f, 1f, 0.5f);

            // Наклонная поверхность
            Vector3 nSlope = Vector3.Cross(tl1 - bl0, br0 - bl0).normalized;
            AddQuad(verts, norms, uvs, tris, bl0, tl1, tr1, br0, nSlope);
            // Задняя вертикальная стенка (+Z)
            AddQuad(verts, norms, uvs, tris, br1, tr1, tl1, bl1, Vector3.forward);
            // Дно (-Y)
            AddQuad(verts, norms, uvs, tris, bl1, bl0, br0, br1, Vector3.down);
            // Левый треугольник (-X)
            AddTri(verts, norms, uvs, tris, bl1, tl1, bl0, Vector3.left);
            // Правый треугольник (+X)
            AddTri(verts, norms, uvs, tris, br0, tr1, br1, Vector3.right);

            var mesh = new Mesh();
            mesh.name = "RampMesh";
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Цилиндр высотой 1 (от y=-0.5 до y=+0.5), радиус 0.5
        public static Mesh BuildCylinderMesh(int sides)
        {
            if (sides < 6) sides = 6;
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            float r = 0.5f;
            for (int i = 0; i < sides; i++)
            {
                float a0 = (float)i / sides * Mathf.PI * 2f;
                float a1 = (float)(i + 1) / sides * Mathf.PI * 2f;
                float x0 = Mathf.Cos(a0) * r, z0 = Mathf.Sin(a0) * r;
                float x1 = Mathf.Cos(a1) * r, z1 = Mathf.Sin(a1) * r;

                Vector3 n0 = new Vector3(Mathf.Cos(a0), 0f, Mathf.Sin(a0));
                Vector3 n1 = new Vector3(Mathf.Cos(a1), 0f, Mathf.Sin(a1));

                int b = verts.Count;
                verts.Add(new Vector3(x0, -0.5f, z0)); norms.Add(n0); uvs.Add(new Vector2((float)i / sides, 0f));
                verts.Add(new Vector3(x0, 0.5f, z0));  norms.Add(n0); uvs.Add(new Vector2((float)i / sides, 1f));
                verts.Add(new Vector3(x1, 0.5f, z1));  norms.Add(n1); uvs.Add(new Vector2((float)(i + 1) / sides, 1f));
                verts.Add(new Vector3(x1, -0.5f, z1)); norms.Add(n1); uvs.Add(new Vector2((float)(i + 1) / sides, 0f));
                tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b); tris.Add(b + 2); tris.Add(b + 3);

                // Верхняя крышка (+Y): (0,0) -> (x1,z1) -> (x0,z0)
                AddTri(verts, norms, uvs, tris,
                    new Vector3(0f, 0.5f, 0f),
                    new Vector3(x1, 0.5f, z1),
                    new Vector3(x0, 0.5f, z0),
                    Vector3.up);
                // Нижняя крышка (-Y): (0,0) -> (x0,z0) -> (x1,z1)
                AddTri(verts, norms, uvs, tris,
                    new Vector3(0f, -0.5f, 0f),
                    new Vector3(x0, -0.5f, z0),
                    new Vector3(x1, -0.5f, z1),
                    Vector3.down);
            }

            var mesh = new Mesh();
            mesh.name = "CylinderMesh";
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Непрерывная лента дорожного полотна (верх при Y точек, низ на Y - thickness)
        public static Mesh BuildRoadPathMesh(List<Vector3> pts, bool closed, float width, float thickness, float uvScale)
        {
            if (pts == null || pts.Count < 2) return null;
            int n = pts.Count;
            float hw = width * 0.5f;

            var leftTop = new Vector3[n];
            var rightTop = new Vector3[n];
            var leftBot = new Vector3[n];
            var rightBot = new Vector3[n];
            var dists = new float[n];

            for (int i = 0; i < n; i++)
            {
                Vector3 right = ComputeMiterRight(pts, i, closed);
                leftTop[i] = pts[i] - right * hw;
                rightTop[i] = pts[i] + right * hw;
                leftBot[i] = leftTop[i] - Vector3.up * thickness;
                rightBot[i] = rightTop[i] - Vector3.up * thickness;
                if (i > 0) dists[i] = dists[i - 1] + Vector3.Distance(pts[i - 1], pts[i]);
            }

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            int segs = closed ? n : n - 1;
            float closingLen = closed ? Vector3.Distance(pts[n - 1], pts[0]) : 0f;

            for (int i = 0; i < segs; i++)
            {
                int j = (i + 1) % n;
                float v0 = dists[i] * uvScale;
                float v1 = (closed && i == n - 1 ? dists[i] + closingLen : dists[j]) * uvScale;
                float uW = width * uvScale;

                // Верх (абсолютно гладкий, без внутренних швов между сегментами)
                Vector3 segFwd = (pts[j] - pts[i]).normalized;
                Vector3 segRight = Vector3.Cross(Vector3.up, segFwd).normalized;
                Vector3 nUp = Vector3.Cross(segFwd, segRight).normalized;
                if (nUp.y < 0f) nUp = -nUp;

                AddQuadUV(verts, norms, uvs, tris,
                    leftTop[i], leftTop[j], rightTop[j], rightTop[i],
                    nUp,
                    new Vector2(0f, v0), new Vector2(0f, v1),
                    new Vector2(uW, v1), new Vector2(uW, v0));

                // Левый борт (-right)
                AddQuadUV(verts, norms, uvs, tris,
                    leftBot[j], leftTop[j], leftTop[i], leftBot[i],
                    -segRight,
                    new Vector2(0f, v1), new Vector2(0.1f, v1),
                    new Vector2(0.1f, v0), new Vector2(0f, v0));

                // Правый борт (+right)
                AddQuadUV(verts, norms, uvs, tris,
                    rightBot[i], rightTop[i], rightTop[j], rightBot[j],
                    segRight,
                    new Vector2(0f, v0), new Vector2(0.1f, v0),
                    new Vector2(0.1f, v1), new Vector2(0f, v1));
            }

            if (!closed)
            {
                Vector3 f0 = (pts[1] - pts[0]).normalized;
                Vector3 fEnd = (pts[n - 1] - pts[n - 2]).normalized;
                AddQuad(verts, norms, uvs, tris,
                    leftBot[0], leftTop[0], rightTop[0], rightBot[0], -f0);
                AddQuad(verts, norms, uvs, tris,
                    rightBot[n - 1], rightTop[n - 1], leftTop[n - 1], leftBot[n - 1], fEnd);
            }

            var mesh = new Mesh();
            mesh.name = "RoadPathMesh";
            if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        public static Mesh BuildCurbsMesh(List<Vector3> pts, bool closed, float roadWidth, float curbWidth, float curbHeight)
        {
            if (pts == null || pts.Count < 2) return null;
            int n = pts.Count;
            float hw = roadWidth * 0.5f;

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            int segs = closed ? n : n - 1;
            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i < segs; i++)
                {
                    int j = (i + 1) % n;
                    Vector3 r0 = ComputeMiterRight(pts, i, closed);
                    Vector3 r1 = ComputeMiterRight(pts, j, closed);

                    float inOff = hw;
                    float outOff = hw + curbWidth;

                    Vector3 aInB = pts[i] + r0 * (side * inOff);
                    Vector3 aOutB = pts[i] + r0 * (side * outOff);
                    Vector3 bInB = pts[j] + r1 * (side * inOff);
                    Vector3 bOutB = pts[j] + r1 * (side * outOff);

                    Vector3 aInT = aInB + Vector3.up * curbHeight;
                    Vector3 aOutT = aOutB + Vector3.up * curbHeight;
                    Vector3 bInT = bInB + Vector3.up * curbHeight;
                    Vector3 bOutT = bOutB + Vector3.up * curbHeight;

                    Vector3 segFwd = (pts[j] - pts[i]).normalized;
                    Vector3 segRight = Vector3.Cross(Vector3.up, segFwd).normalized;

                    if (side > 0)
                    {
                        AddQuad(verts, norms, uvs, tris, aInT, bInT, bOutT, aOutT, Vector3.up);
                        AddQuad(verts, norms, uvs, tris, bInB, bInT, aInT, aInB, -segRight);
                        AddQuad(verts, norms, uvs, tris, aOutB, aOutT, bOutT, bOutB, segRight);
                    }
                    else
                    {
                        AddQuad(verts, norms, uvs, tris, aOutT, bOutT, bInT, aInT, Vector3.up);
                        AddQuad(verts, norms, uvs, tris, aInB, aInT, bInT, bInB, segRight);
                        AddQuad(verts, norms, uvs, tris, bOutB, bOutT, aOutT, aOutB, -segRight);
                    }
                }
            }

            var mesh = new Mesh();
            mesh.name = "CurbsMesh";
            if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        public static Mesh BuildMarkingsMesh(List<Vector3> pts, bool closed, float lineWidth, float yOffset, float dashLen, float gapLen)
        {
            if (pts == null || pts.Count < 2) return null;
            int n = pts.Count;
            int segs = closed ? n : n - 1;
            float hw = lineWidth * 0.5f;

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            for (int i = 0; i < segs; i++)
            {
                Vector3 a = pts[i];
                Vector3 b = pts[(i + 1) % n];
                Vector3 delta = b - a;
                float len = delta.magnitude;
                if (len < 0.2f) continue;
                Vector3 fwd = delta / len;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                float d = 0f;
                float period = dashLen + gapLen;
                while (d < len)
                {
                    float dEnd = Mathf.Min(d + dashLen, len);
                    if (dEnd - d > 0.25f)
                    {
                        Vector3 p0 = a + fwd * d + Vector3.up * yOffset;
                        Vector3 p1 = a + fwd * dEnd + Vector3.up * yOffset;
                        AddQuad(verts, norms, uvs, tris,
                            p0 - right * hw, p1 - right * hw,
                            p1 + right * hw, p0 + right * hw,
                            Vector3.up);
                    }
                    d += period;
                }
            }

            if (verts.Count == 0) return null;
            var mesh = new Mesh();
            mesh.name = "MarkingsMesh";
            if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        public static Vector3 ComputeMiterRight(List<Vector3> pts, int i, bool closed)
        {
            int n = pts.Count;
            Vector3 dPrev = Vector3.zero;
            Vector3 dNext = Vector3.zero;

            if (i > 0) dPrev = pts[i] - pts[i - 1];
            else if (closed) dPrev = pts[0] - pts[n - 1];

            if (i < n - 1) dNext = pts[i + 1] - pts[i];
            else if (closed) dNext = pts[0] - pts[n - 1];

            dPrev.y = 0f;
            dNext.y = 0f;
            if (dPrev.sqrMagnitude > 1e-6f) dPrev.Normalize();
            if (dNext.sqrMagnitude > 1e-6f) dNext.Normalize();

            Vector3 rPrev = dPrev.sqrMagnitude > 1e-6f ? Vector3.Cross(Vector3.up, dPrev).normalized : Vector3.zero;
            Vector3 rNext = dNext.sqrMagnitude > 1e-6f ? Vector3.Cross(Vector3.up, dNext).normalized : Vector3.zero;

            if (rPrev.sqrMagnitude < 1e-6f) return rNext.sqrMagnitude > 1e-6f ? rNext : Vector3.right;
            if (rNext.sqrMagnitude < 1e-6f) return rPrev;

            Vector3 bis = rPrev + rNext;
            if (bis.sqrMagnitude < 1e-4f) return rNext;
            bis.Normalize();
            float dot = Mathf.Max(0.45f, Vector3.Dot(bis, rNext));
            float scale = Mathf.Min(1.8f, 1f / dot);
            return bis * scale;
        }

        public static Texture2D CreateGridTexture(int size, Color bg, Color lineMajor, Color lineMinor)
        {
            return CreateGroundTexture("grid", size, bg, true);
        }

        // Бесшовная процедурная текстура земли (трава / бетон / асфальт / гравий / сетка) без внешних PNG.
        public static Texture2D CreateGroundTexture(string preset, int size, Color baseColor, bool addGrid)
        {
            int s = Mathf.Clamp(size, 64, 512);
            string p = string.IsNullOrEmpty(preset) ? "grass" : preset.Trim().ToLowerInvariant();
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, true);
            tex.name = "GroundTex_" + p;
            var pixels = new Color[s * s];
            int minor = Mathf.Max(1, s / 4);

            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    Color c = baseColor;

                    if (p == "grass")
                    {
                        float n1 = TileHash(x, y, s, 8, 17);
                        float n2 = TileHash(x, y, s, 24, 53);
                        float n3 = PixelHash(x, y, 101);
                        float blade = (n1 * 0.45f + n2 * 0.35f + n3 * 0.20f) - 0.5f;
                        // Лёгкие вариации тёплого и прохладного зелёного, как реальный газон
                        float warm = (TileHash(x, y, s, 16, 211) - 0.5f) * 0.08f;
                        c = new Color(
                            Mathf.Clamp01(baseColor.r + blade * 0.16f + warm),
                            Mathf.Clamp01(baseColor.g + blade * 0.20f + warm * 0.5f),
                            Mathf.Clamp01(baseColor.b + blade * 0.10f - warm * 0.4f),
                            1f);
                        if (n3 > 0.965f) c = Color.Lerp(c, new Color(0.56f, 0.62f, 0.34f, 1f), 0.35f);
                        if (n3 < 0.03f) c = Color.Lerp(c, baseColor * 0.68f, 0.45f);
                    }
                    else if (p == "asphalt")
                    {
                        float coarse = TileHash(x, y, s, 16, 37) - 0.5f;
                        float fine = PixelHash(x, y, 73) - 0.5f;
                        float speck = PixelHash(x, y, 193);
                        float dv = coarse * 0.10f + fine * 0.12f;
                        if (speck > 0.93f) dv += 0.10f;
                        else if (speck < 0.06f) dv -= 0.08f;
                        c = new Color(
                            Mathf.Clamp01(baseColor.r + dv),
                            Mathf.Clamp01(baseColor.g + dv),
                            Mathf.Clamp01(baseColor.b + dv * 1.04f),
                            1f);
                    }
                    else if (p == "concrete")
                    {
                        int half = s / 2;
                        int lx = x % half;
                        int ly = y % half;
                        int cellSeed = ((x / half) * 7 + (y / half) * 13);
                        float slabShift = (PixelHash(cellSeed, 11, 29) - 0.5f) * 0.06f;
                        float grain = (TileHash(x, y, s, 16, 41) - 0.5f) * 0.07f + (PixelHash(x, y, 89) - 0.5f) * 0.06f;
                        float dv = slabShift + grain;
                        c = new Color(
                            Mathf.Clamp01(baseColor.r + dv),
                            Mathf.Clamp01(baseColor.g + dv),
                            Mathf.Clamp01(baseColor.b + dv),
                            1f);
                        if (lx <= 1 || ly <= 1 || lx == half - 1 || ly == half - 1)
                            c = Color.Lerp(c, baseColor * 0.58f, 0.72f);
                        else if (lx == 2 || ly == 2)
                            c = Color.Lerp(c, Color.white, 0.08f);
                    }
                    else if (p == "gravel")
                    {
                        float patch = TileHash(x, y, s, 12, 61) - 0.5f;
                        float stone = PixelHash(x, y, 137);
                        float warm = (TileHash(x, y, s, 20, 179) - 0.5f) * 0.10f;
                        float dv = patch * 0.14f + (stone - 0.5f) * 0.18f;
                        c = new Color(
                            Mathf.Clamp01(baseColor.r + dv + warm),
                            Mathf.Clamp01(baseColor.g + dv + warm * 0.6f),
                            Mathf.Clamp01(baseColor.b + dv - warm * 0.2f),
                            1f);
                        if (stone > 0.94f) c = Color.Lerp(c, new Color(0.76f, 0.74f, 0.68f, 1f), 0.45f);
                    }
                    else
                    {
                        // "grid" — слегка неоднородный фон + выраженная сетка
                        float dv = (PixelHash(x, y, 31) - 0.5f) * 0.04f;
                        c = new Color(
                            Mathf.Clamp01(baseColor.r + dv),
                            Mathf.Clamp01(baseColor.g + dv),
                            Mathf.Clamp01(baseColor.b + dv),
                            1f);
                    }

                    if (addGrid || p == "grid")
                    {
                        bool maj = (x <= 1 || y <= 1 || x >= s - 1 || y >= s - 1);
                        bool min = (x % minor == 0 || y % minor == 0);
                        if (maj) c = Color.Lerp(c, Color.white, p == "grid" ? 0.36f : 0.28f);
                        else if (min) c = Color.Lerp(c, Color.white, p == "grid" ? 0.14f : 0.11f);
                    }
                    pixels[y * s + x] = c;
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(true);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.anisoLevel = 8;
            return tex;
        }

        private static float PixelHash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                h = h ^ (h >> 16);
                return (h & 0x00FFFFFFu) / 16777215f;
            }
        }

        private static float TileHash(int x, int y, int size, int cells, int seed)
        {
            int c = Mathf.Max(2, cells);
            float fx = (float)x / size * c;
            float fy = (float)y / size * c;
            int x0 = Mathf.FloorToInt(fx) % c;
            int y0 = Mathf.FloorToInt(fy) % c;
            int x1 = (x0 + 1) % c;
            int y1 = (y0 + 1) % c;
            float tx = fx - Mathf.Floor(fx);
            float ty = fy - Mathf.Floor(fy);
            // Smoothstep
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            float v00 = PixelHash(x0, y0, seed);
            float v10 = PixelHash(x1, y0, seed);
            float v01 = PixelHash(x0, y1, seed);
            float v11 = PixelHash(x1, y1, seed);
            return Mathf.Lerp(Mathf.Lerp(v00, v10, tx), Mathf.Lerp(v01, v11, tx), ty);
        }

        // Точная опора КС: цилиндрическая мачта + консоль + диагональная растяжка +
        // вертикальные изолированные подвесы, приходящие в мировые координаты WireL и WireR с зазором 0 м.
        public static GameObject CreatePoleWithArm(
            string name, Vector3 basePos, Vector3 wireLeftPos, Vector3 wireRightPos,
            Material poleMat, Material metalMat, Material insulatorMat,
            Mesh boxMesh, Mesh cylinderMesh, Transform parent)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = basePos;

            Vector3 wireMid = (wireLeftPos + wireRightPos) * 0.5f;
            float maxWireY = Mathf.Max(wireLeftPos.y, wireRightPos.y);
            float armY = maxWireY + 0.34f;
            float topY = armY + 0.62f;
            float botY = basePos.y - 0.25f;
            float postH = Mathf.Max(4.2f, topY - botY);

            // Вертикальная круглая железобетонная опора
            var post = new GameObject("Post");
            post.transform.SetParent(root.transform, false);
            post.transform.position = new Vector3(basePos.x, (botY + topY) * 0.5f, basePos.z);
            post.transform.localScale = new Vector3(0.24f, postH, 0.24f);
            AttachMesh(post, cylinderMesh, poleMat, true);

            AttachWireArmToPole(root.transform, basePos, wireLeftPos, wireRightPos,
                metalMat, insulatorMat, boxMesh, cylinderMesh, "Arm1");

            return root;
        }

        // Добавляет консоль + диагональную растяжку + изолированные подвесы к УЖЕ СУЩЕСТВУЮЩЕМУ столбу
        // (используется для подвески 2 и более пар проводов КС на один общий столб!).
        public static void AttachWireArmToPole(
            Transform poleRoot, Vector3 basePos, Vector3 wireLeftPos, Vector3 wireRightPos,
            Material metalMat, Material insulatorMat,
            Mesh boxMesh, Mesh cylinderMesh, string armName)
        {
            if (poleRoot == null) return;

            Vector3 wireMid = (wireLeftPos + wireRightPos) * 0.5f;
            float maxWireY = Mathf.Max(wireLeftPos.y, wireRightPos.y);
            float armY = maxWireY + 0.34f;
            float topY = armY + 0.62f;

            // Если вторая линия выше существующей мачты — аккуратно наращиваем высоту Post
            Transform post = poleRoot.Find("Post");
            if (post != null)
            {
                float curTop = post.position.y + post.localScale.y * 0.5f;
                if (topY > curTop + 0.05f)
                {
                    float botY = post.position.y - post.localScale.y * 0.5f;
                    float newH = topY - botY;
                    post.position = new Vector3(basePos.x, (botY + topY) * 0.5f, basePos.z);
                    post.localScale = new Vector3(post.localScale.x, newH, post.localScale.z);
                }
            }

            Vector3 toMidH = new Vector3(wireMid.x - basePos.x, 0f, wireMid.z - basePos.z);
            float midDist = toMidH.magnitude;
            if (midDist < 0.2f) return;
            Vector3 dir = toMidH / midDist;

            float projL = Vector3.Dot(new Vector3(wireLeftPos.x - basePos.x, 0f, wireLeftPos.z - basePos.z), dir);
            float projR = Vector3.Dot(new Vector3(wireRightPos.x - basePos.x, 0f, wireRightPos.z - basePos.z), dir);
            float armEndDist = Mathf.Max(midDist, Mathf.Max(projL, projR)) + 0.22f;

            var armGo = new GameObject(string.IsNullOrEmpty(armName) ? "Arm" : armName);
            armGo.transform.SetParent(poleRoot, false);

            Vector3 armStart = new Vector3(basePos.x, armY, basePos.z);
            Vector3 armEnd = armStart + dir * armEndDist;
            CreateBeam("Console", armStart, armEnd, 0.065f, 0.065f, metalMat, boxMesh, armGo.transform);

            Vector3 braceStart = new Vector3(basePos.x, topY - 0.08f, basePos.z);
            Vector3 braceEnd = armStart + dir * (armEndDist * 0.84f);
            CreateBeam("Brace", braceStart, braceEnd, 0.028f, 0.028f, metalMat, boxMesh, armGo.transform);

            CreateWireDropHanger("HangerL", armStart, dir, projL, wireLeftPos, armY, metalMat, insulatorMat, boxMesh, cylinderMesh, armGo.transform);
            CreateWireDropHanger("HangerR", armStart, dir, projR, wireRightPos, armY, metalMat, insulatorMat, boxMesh, cylinderMesh, armGo.transform);
        }

        // Усиленный столб для стрелки КС: утолщённая мачта, консоль, 2 растяжки и подвесная траверса на обе поперечины стрелки.
        public static GameObject CreateSwitchPole(
            string name, Vector3 basePos, Vector3 barRearWorld, Vector3 barFrontWorld,
            Material poleMat, Material metalMat, Material insulatorMat,
            Mesh boxMesh, Mesh cylinderMesh, Transform parent)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = basePos;

            Vector3 mid = (barRearWorld + barFrontWorld) * 0.5f;
            float topBarY = Mathf.Max(barRearWorld.y, barFrontWorld.y);
            float armY = topBarY + 0.42f;
            float topY = armY + 0.85f;
            float botY = basePos.y - 0.30f;
            float postH = Mathf.Max(4.8f, topY - botY);

            var post = new GameObject("Post");
            post.transform.SetParent(root.transform, false);
            post.transform.position = new Vector3(basePos.x, (botY + topY) * 0.5f, basePos.z);
            post.transform.localScale = new Vector3(0.28f, postH, 0.28f);
            AttachMesh(post, cylinderMesh, poleMat, true);

            Vector3 armStart = new Vector3(basePos.x, armY, basePos.z);
            Vector3 toMidH = new Vector3(mid.x - basePos.x, 0f, mid.z - basePos.z);
            float midDist = toMidH.magnitude;
            if (midDist < 0.25f) return root;
            Vector3 dir = toMidH / midDist;

            Vector3 armEnd = armStart + dir * (midDist + 0.55f);
            CreateBeam("ConsoleMain", armStart, armEnd, 0.085f, 0.085f, metalMat, boxMesh, root.transform);
            // Верхняя тяга + нижний подкос
            CreateBeam("BraceTop", new Vector3(basePos.x, topY - 0.06f, basePos.z), armStart + dir * (midDist + 0.32f), 0.032f, 0.032f, metalMat, boxMesh, root.transform);
            CreateBeam("BraceLow", new Vector3(basePos.x, armY - 0.72f, basePos.z), armStart + dir * (midDist * 0.46f), 0.042f, 0.042f, metalMat, boxMesh, root.transform);

            // Продольная траверса над стрелкой и два изолированных подвеса к поперечинам стрелки
            Vector3 rearTop = new Vector3(barRearWorld.x, armY, barRearWorld.z);
            Vector3 frontTop = new Vector3(barFrontWorld.x, armY, barFrontWorld.z);
            CreateBeam("SwitchRailTop", rearTop, frontTop, 0.05f, 0.05f, metalMat, boxMesh, root.transform);
            Vector3 midTop = new Vector3(mid.x, armY, mid.z);
            CreateBeam("SwitchBridge", armStart + dir * midDist, midTop, 0.045f, 0.045f, metalMat, boxMesh, root.transform);

            CreateSimpleDrop("DropRear", rearTop, barRearWorld, metalMat, insulatorMat, boxMesh, cylinderMesh, root.transform);
            CreateSimpleDrop("DropFront", frontTop, barFrontWorld, metalMat, insulatorMat, boxMesh, cylinderMesh, root.transform);

            return root;
        }

        private static void CreateSimpleDrop(
            string name, Vector3 top, Vector3 bot,
            Material metalMat, Material insulatorMat,
            Mesh boxMesh, Mesh cylinderMesh, Transform parent)
        {
            CreateBeam(name + "_Rod", top, bot, 0.022f, 0.022f, metalMat, boxMesh, parent);
            var ins = new GameObject(name + "_Ins");
            ins.transform.SetParent(parent, false);
            ins.transform.position = Vector3.Lerp(top, bot, 0.45f);
            ins.transform.localScale = new Vector3(0.08f, 0.095f, 0.08f);
            AttachMesh(ins, cylinderMesh, insulatorMat, false);
        }

        private static void CreateWireDropHanger(
            string name, Vector3 armStart, Vector3 armDir, float proj,
            Vector3 wirePos, float armY,
            Material metalMat, Material insulatorMat,
            Mesh boxMesh, Mesh cylinderMesh, Transform parent)
        {
            Vector3 armAttach = armStart + armDir * proj;
            Vector3 dropTop = new Vector3(wirePos.x, armY, wirePos.z);

            // Если на повороте провод чуть в стороне от оси консоли — добавляем поперечную планку
            float lateral = Vector3.Distance(new Vector3(armAttach.x, 0f, armAttach.z), new Vector3(dropTop.x, 0f, dropTop.z));
            if (lateral > 0.04f)
            {
                CreateBeam(name + "_Bridge", armAttach, dropTop, 0.036f, 0.036f, metalMat, boxMesh, parent);
            }

            // Вертикальный стержень строго от консоли вниз к самому проводу (0.000 м зазор)
            Vector3 dropBot = new Vector3(wirePos.x, wirePos.y + 0.008f, wirePos.z);
            CreateBeam(name + "_Rod", dropTop, dropBot, 0.020f, 0.020f, metalMat, boxMesh, parent);

            // Керамический изолятор посередине подвеса
            Vector3 insPos = Vector3.Lerp(dropTop, dropBot, 0.42f);
            var ins = new GameObject(name + "_Ins");
            ins.transform.SetParent(parent, false);
            ins.transform.position = insPos;
            ins.transform.localScale = new Vector3(0.075f, 0.09f, 0.075f);
            AttachMesh(ins, cylinderMesh, insulatorMat, false);

            // Зажим-бугель прямо на проводе
            var clamp = new GameObject(name + "_Clamp");
            clamp.transform.SetParent(parent, false);
            clamp.transform.position = new Vector3(wirePos.x, wirePos.y + 0.022f, wirePos.z);
            clamp.transform.localScale = new Vector3(0.045f, 0.045f, 0.045f);
            AttachMesh(clamp, boxMesh, metalMat, false);
        }

        public static void CreateBeam(
            string name, Vector3 a, Vector3 b, float width, float height,
            Material mat, Mesh boxMesh, Transform parent)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 0.01f) return;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = (a + b) * 0.5f;
            Vector3 upHint = Mathf.Abs(Vector3.Dot(d / len, Vector3.up)) > 0.96f ? Vector3.forward : Vector3.up;
            go.transform.rotation = Quaternion.LookRotation(d / len, upHint);
            go.transform.localScale = new Vector3(width, height, len);
            AttachMesh(go, boxMesh, mat, false);
        }

        // Вариант CreateBeam в ЛОКАЛЬНЫХ координатах родителя (критично для повёрнутых/смещённых префабов, например стрелок КС!).
        public static void CreateLocalBeam(
            string name, Vector3 localA, Vector3 localB, float width, float height,
            Material mat, Mesh boxMesh, Transform parent)
        {
            Vector3 d = localB - localA;
            float len = d.magnitude;
            if (len < 0.01f) return;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = (localA + localB) * 0.5f;
            Vector3 upHint = Mathf.Abs(Vector3.Dot(d / len, Vector3.up)) > 0.96f ? Vector3.forward : Vector3.up;
            go.transform.localRotation = Quaternion.LookRotation(d / len, upHint);
            go.transform.localScale = new Vector3(width, height, len);
            AttachMesh(go, boxMesh, mat, false);
        }

        public static void AttachMesh(GameObject go, Mesh mesh, Material mat, bool addBoxCollider)
        {
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            if (addBoxCollider)
            {
                go.AddComponent<BoxCollider>();
            }
        }

        private static void AddQuad(
            List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> t,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal)
        {
            AddQuadUV(v, n, u, t, p0, p1, p2, p3, normal,
                new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(1f, 1f), new Vector2(1f, 0f));
        }

        private static void AddQuadUV(
            List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> t,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal,
            Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3)
        {
            int b = v.Count;
            v.Add(p0); v.Add(p1); v.Add(p2); v.Add(p3);
            n.Add(normal); n.Add(normal); n.Add(normal); n.Add(normal);
            u.Add(uv0); u.Add(uv1); u.Add(uv2); u.Add(uv3);
            t.Add(b); t.Add(b + 1); t.Add(b + 2);
            t.Add(b); t.Add(b + 2); t.Add(b + 3);
        }

        private static void AddTri(
            List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> t,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 normal)
        {
            int b = v.Count;
            v.Add(p0); v.Add(p1); v.Add(p2);
            n.Add(normal); n.Add(normal); n.Add(normal);
            u.Add(new Vector2(0f, 0f)); u.Add(new Vector2(0f, 1f)); u.Add(new Vector2(1f, 0f));
            t.Add(b); t.Add(b + 1); t.Add(b + 2);
        }
    }
}
