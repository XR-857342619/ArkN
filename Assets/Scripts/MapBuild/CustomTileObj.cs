using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// 直接读取局部空间的 Y-up OBJ。只读取同目录同名 PNG，不解析文件中给出的路径。
internal static class CustomTileObj
{
    static float Number(string value)
    {
        var f = float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (float.IsNaN(f) || Mathf.Abs(f) > 10000) throw new InvalidDataException("坐标越界");
        return f;
    }

    static int Index(string value, int count)
    {
        int i = int.Parse(value, CultureInfo.InvariantCulture);
        i = i > 0 ? i - 1 : count + i;
        if (i < 0 || i >= count) throw new InvalidDataException("OBJ 索引越界");
        return i;
    }

    static void ReadMesh(string path, Mesh mesh, bool textured)
    {
        if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("OBJ 超过 8 MiB");
        var points = new List<Vector3>();
        var coords = new List<Vector2>();
        var normals = new List<Vector3>();
        var vertices = new List<Vector3>();
        var uv = new List<Vector2>();
        var outputNormals = new List<Vector3>();
        var triangles = new List<int>();
        var unique = new Dictionary<(int, int, int), int>();
        int line = 0;
        foreach (var raw in File.ReadLines(path))
        {
            line++;
            if (raw.Length > 8192) throw new InvalidDataException("OBJ 行过长");
            var words = raw.Split('#')[0].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            switch (words[0])
            {
                case "v":
                case "vn":
                    var value = new Vector3(-Number(words[1]), Number(words[2]), Number(words[3]));
                    if (words[0] == "v") points.Add(value);
                    else normals.Add(value.normalized);
                    break;
                case "vt":
                    coords.Add(new Vector2(Number(words[1]), Number(words[2])));
                    break;
                case "f":
                    if (words.Length < 4 || words.Length > 65) throw new InvalidDataException("面需有 3～64 个顶点");
                    int first = 0, prev = 0;
                    for (int i = 1; i < words.Length; i++)
                    {
                        var part = words[i].Split('/');
                        int v = Index(part[0], points.Count);
                        int t = part.Length > 1 && part[1].Length > 0 ? Index(part[1], coords.Count) : -1;
                        int n = part.Length > 2 ? Index(part[2], normals.Count) : -1;
                        if (t < 0 && textured) throw new InvalidDataException("带贴图的面缺少 UV，行 " + line);
                        if (!unique.TryGetValue((v, t, n), out int index))
                        {
                            index = vertices.Count;
                            unique.Add((v, t, n), index);
                            vertices.Add(points[v]);
                            uv.Add(t < 0 ? Vector2.zero : coords[t]);
                            if (n >= 0) outputNormals.Add(normals[n]);
                        }
                        if (i == 1) first = index;
                        if (i >= 3)
                        {
                            triangles.Add(first);
                            triangles.Add(index);
                            triangles.Add(prev);
                        }
                        prev = index;
                    }
                    break;
            }
            if (points.Count + coords.Count + normals.Count > 600000 || triangles.Count > 300000)
                throw new InvalidDataException("OBJ 网格过大");
        }
        if (triangles.Count == 0) throw new InvalidDataException("OBJ 没有面");
        if (vertices.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(triangles, 0);
        if (outputNormals.Count == vertices.Count) mesh.SetNormals(outputNormals);
        else mesh.RecalculateNormals();
    }

    static uint Dimension(byte[] bytes, int i) =>
        (uint)(bytes[i] << 24 | bytes[i + 1] << 16 | bytes[i + 2] << 8 | bytes[i + 3]);

    public static GameObject Load(string path, Transform parent)
    {
        var png = Path.ChangeExtension(path, ".png");
        var name = Path.GetFileNameWithoutExtension(path);
        var mesh = new Mesh { name = name };
        Material material = null;
        Texture2D texture = null;
        GameObject go = null;
        try
        {
            bool textured = File.Exists(png);
            ReadMesh(path, mesh, textured);
            var shader = Resources.Load<Shader>("CustomTileUnlit");
            if (!shader) throw new InvalidDataException("缺少 CustomTileUnlit");
            material = new Material(shader) { name = name };
            if (textured)
            {
                if ((File.GetAttributes(png) & FileAttributes.ReparsePoint) != 0 || new FileInfo(png).Length > 16 * 1024 * 1024) throw new InvalidDataException("PNG 超过 16 MiB 或为链接");
                var bytes = File.ReadAllBytes(png);
                if (bytes.Length < 33 || Dimension(bytes, 0) != 0x89504e47 || Dimension(bytes, 4) != 0x0d0a1a0a ||
                    Dimension(bytes, 8) != 13 || Dimension(bytes, 12) != 0x49484452 ||
                    Dimension(bytes, 16) > 2048 || Dimension(bytes, 20) > 2048)
                    throw new InvalidDataException("需要最大 2048×2048 的 PNG");
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = name };
                if (!texture.LoadImage(bytes, true)) throw new InvalidDataException("PNG 解码失败");
                material.mainTexture = texture;
            }
            go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }
        catch
        {
            CustomTileSkins.Discard(go);
            CustomTileSkins.Discard(mesh);
            CustomTileSkins.Discard(material);
            CustomTileSkins.Discard(texture);
            throw;
        }
    }
}
