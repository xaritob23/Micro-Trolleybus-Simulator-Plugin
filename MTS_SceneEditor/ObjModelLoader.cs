using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace MTS_SceneEditor
{
    internal static class ObjModelLoader
    {
        private static readonly Dictionary<string, Mesh> MeshCache = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Texture2D> TexCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        public static void ClearCaches()
        {
            foreach (var kv in MeshCache)
            {
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            }
            MeshCache.Clear();

            foreach (var kv in TexCache)
            {
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            }
            TexCache.Clear();
        }

        public static Mesh LoadObj(string filePath, bool mirrorX, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(filePath) || !IOFile.Exists(filePath))
            {
                error = "OBJ файл не найден: " + filePath;
                return null;
            }

            string cacheKey = IOPath.GetFullPath(filePath) + "|mx=" + (mirrorX ? "1" : "0");
            Mesh cached;
            if (MeshCache.TryGetValue(cacheKey, out cached) && cached != null)
            {
                return cached;
            }

            try
            {
                var pos = new List<Vector3>();
                var nor = new List<Vector3>();
                var uvs = new List<Vector2>();
                var outV = new List<Vector3>();
                var outN = new List<Vector3>();
                var outUV = new List<Vector2>();
                var tris = new List<int>();
                var map = new Dictionary<Vector3Int, int>();
                bool hasAllNormals = true;
                char[] sep = new char[] { ' ', '\t' };

                string[] lines = IOFile.ReadAllLines(filePath);
                for (int li = 0; li < lines.Length; li++)
                {
                    string line = lines[li].Trim();
                    if (line.Length < 2 || line[0] == '#') continue;
                    string[] p = line.Split(sep, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length < 2) continue;

                    string head = p[0];
                    if (head == "v" && p.Length >= 4)
                    {
                        float x = ParseFloat(p[1]);
                        pos.Add(new Vector3(mirrorX ? -x : x, ParseFloat(p[2]), ParseFloat(p[3])));
                    }
                    else if (head == "vn" && p.Length >= 4)
                    {
                        float x = ParseFloat(p[1]);
                        nor.Add(new Vector3(mirrorX ? -x : x, ParseFloat(p[2]), ParseFloat(p[3])));
                    }
                    else if (head == "vt" && p.Length >= 2)
                    {
                        float v = p.Length >= 3 ? ParseFloat(p[2]) : 0f;
                        uvs.Add(new Vector2(ParseFloat(p[1]), v));
                    }
                    else if (head == "f" && p.Length >= 4)
                    {
                        int n = p.Length - 1;
                        int[] idx = new int[n];
                        for (int i = 0; i < n; i++)
                        {
                            string[] q = p[i + 1].Split('/');
                            int vi = ResolveIndex(q[0], pos.Count);
                            int ti = (q.Length > 1 && q[1].Length > 0) ? ResolveIndex(q[1], uvs.Count) : -1;
                            int ni = (q.Length > 2 && q[2].Length > 0) ? ResolveIndex(q[2], nor.Count) : -1;

                            var key = new Vector3Int(vi, ti, ni);
                            int id;
                            if (!map.TryGetValue(key, out id))
                            {
                                id = outV.Count;
                                map[key] = id;
                                outV.Add(pos[vi]);
                                outUV.Add(ti >= 0 ? uvs[ti] : Vector2.zero);
                                if (ni >= 0) outN.Add(nor[ni]);
                                else { outN.Add(Vector3.up); hasAllNormals = false; }
                            }
                            idx[i] = id;
                        }

                        for (int k = 1; k < n - 1; k++)
                        {
                            tris.Add(idx[0]);
                            if (mirrorX)
                            {
                                tris.Add(idx[k + 1]);
                                tris.Add(idx[k]);
                            }
                            else
                            {
                                tris.Add(idx[k]);
                                tris.Add(idx[k + 1]);
                            }
                        }
                    }
                }

                if (outV.Count == 0 || tris.Count == 0)
                {
                    error = "OBJ пустой или без граней: " + IOPath.GetFileName(filePath);
                    return null;
                }

                var mesh = new Mesh();
                mesh.name = IOPath.GetFileNameWithoutExtension(filePath);
                if (outV.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(outV);
                mesh.SetUVs(0, outUV);
                mesh.SetTriangles(tris, 0, true);
                if (hasAllNormals && outN.Count == outV.Count) mesh.SetNormals(outN);
                else mesh.RecalculateNormals();
                mesh.RecalculateBounds();

                MeshCache[cacheKey] = mesh;
                return mesh;
            }
            catch (Exception ex)
            {
                error = "Ошибка чтения OBJ '" + IOPath.GetFileName(filePath) + "': " + ex.Message;
                return null;
            }
        }

        public static Texture2D LoadTexture(string filePath, bool repeat)
        {
            if (string.IsNullOrEmpty(filePath) || !IOFile.Exists(filePath)) return null;
            string key = IOPath.GetFullPath(filePath) + "|r=" + (repeat ? "1" : "0");
            Texture2D cached;
            if (TexCache.TryGetValue(key, out cached) && cached != null) return cached;

            try
            {
                byte[] bytes = IOFile.ReadAllBytes(filePath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                if (!tex.LoadImage(bytes, false))
                {
                    UnityEngine.Object.Destroy(tex);
                    return null;
                }
                tex.name = IOPath.GetFileNameWithoutExtension(filePath);
                tex.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.anisoLevel = 4;
                TexCache[key] = tex;
                return tex;
            }
            catch
            {
                return null;
            }
        }

        private static float ParseFloat(string s)
        {
            return float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static int ResolveIndex(string s, int count)
        {
            int idx = int.Parse(s, CultureInfo.InvariantCulture);
            int resolved = idx < 0 ? count + idx : idx - 1;
            if (resolved < 0 || resolved >= count)
            {
                throw new IndexOutOfRangeException("индекс " + idx + " вне диапазона 1.." + count);
            }
            return resolved;
        }
    }
}
