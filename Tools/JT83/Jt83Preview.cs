using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

// Headless UV inspection. This renders the imported meshes and PNGs with a simple diffuse light.
// It is not a screenshot of Unity's Standard shader.
public static class Jt83Preview
{
    const int Cell = 220, Width = Cell * 5, Height = Cell * 4;
    static readonly Quaternion View = Quaternion.Euler(-54, 0, 0) * Quaternion.Euler(0, 24, 0);
    static readonly Vector3 Light = new Vector3(-.32f, .86f, -.4f).normalized;

    static float Cross(Vector3 a, Vector3 b) => a.x * b.y - b.x * a.y;

    static void Draw(GameObject model, int cell, Color32[] pixels, float[] depths)
    {
        var mesh = model.GetComponent<MeshFilter>().sharedMesh;
        var pos = mesh.vertices;
        var normals = mesh.normals;
        var uv = mesh.uv;
        var center = new Vector3(cell % 5 + .5f, 3 - cell / 5 + .55f, 0) * Cell;
        for (int i = 0; i < pos.Length; i++) pos[i] = center + (View * pos[i]) * (Cell * .67f);
        var materials = model.GetComponent<MeshRenderer>().sharedMaterials;
        for (int s = 0; s < materials.Length; s++)
        {
            var mat = materials[s];
            var tex = new Texture2D(2, 2);
            if (!tex.LoadImage(File.ReadAllBytes(AssetDatabase.GetAssetPath(mat.mainTexture))))
                throw new InvalidDataException(mat.name);
            var indices = mesh.GetTriangles(s);
            for (int k = 0; k < indices.Length; k += 3)
            {
                int a = indices[k], b = indices[k+1], c = indices[k+2];
                var ab = pos[b] - pos[a];
                var ac = pos[c] - pos[a];
                float area = Cross(ab, ac);
                if (area >= -.0001f) continue;
                var lo = Vector3.Min(pos[a], Vector3.Min(pos[b], pos[c]));
                var hi = Vector3.Max(pos[a], Vector3.Max(pos[b], pos[c]));
                for (int y = Mathf.Max(0, (int)lo.y); y < Mathf.Min(Height, hi.y); y++)
                for (int x = Mathf.Max(0, (int)lo.x); x < Mathf.Min(Width, hi.x); x++)
                {
                    var delta = new Vector3(x+.5f, y+.5f) - pos[a];
                    float v = Cross(delta, ac)/area, w = Cross(ab, delta)/area, u = 1-v-w;
                    if (u < -.00001f || v < -.00001f || w < -.00001f) continue;
                    int index = y*Width+x;
                    float z = pos[a].z + ab.z*v + ac.z*w;
                    if (z > depths[index]) continue;
                    var st = Vector2.Scale(uv[a]*u + uv[b]*v + uv[c]*w, mat.mainTextureScale) + mat.mainTextureOffset;
                    var color = tex.GetPixelBilinear(st.x, st.y) * mat.color;
                    if (mat.IsKeywordEnabled("_ALPHATEST_ON") && color.a < mat.GetFloat("_Cutoff")) continue;
                    var normal = (normals[a]*u + normals[b]*v + normals[c]*w).normalized;
                    pixels[index] = color * (.54f + .64f * Mathf.Max(0, Vector3.Dot(normal, Light)));
                    depths[index] = z;
                }
            }
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }

    public static void Run()
    {
        var pixels = Enumerable.Repeat(new Color32(27, 33, 41, 255), Width*Height).ToArray();
        var depths = Enumerable.Repeat(float.MaxValue, pixels.Length).ToArray();
        var paths = Directory.GetFiles("Assets/jt83", "*.prefab").OrderBy(p => p, StringComparer.Ordinal).ToArray();
        if (paths.Length > 20) throw new InvalidDataException("Preview holds 20 models");
        for (int i = 0; i < paths.Length; i++)
            Draw(AssetDatabase.LoadAssetAtPath<GameObject>(paths[i].Replace('\\','/')), i, pixels, depths);
        var sheet = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        sheet.SetPixels32(pixels);
        sheet.Apply();
        File.WriteAllBytes("preview.png", sheet.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(sheet);
        Debug.Log("[TileSkinJT83] UV inspection sheet generated");
    }
}
