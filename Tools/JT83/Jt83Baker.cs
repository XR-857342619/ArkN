using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class Jt83Baker
{
    [Serializable] class Job { public Model[] models; public Art[] art; public bool substitute; }
    [Serializable] class Model { public string id; public float[] positions, normals, uv; public Slot[] slots; }
    [Serializable] class Slot { public string material; public int[] triangles; }
    [Serializable] class Art
    {
        public string name;
        public float[] color, offset, scale;
        public float metallic, smoothness, cutoff;
        public bool cutout;
    }

    const string Folder = "Assets/jt83";
    const string ArtFolder = "Assets/JT83Art";

    static Material MakeMaterial(Art art, bool substitute)
    {
        string path = ArtFolder + "/" + art.name;
        if (substitute) BridgePanels.Write(path + ".png", art.name == "MT_Bridge_Common");
        AssetDatabase.ImportAsset(path + ".png", ImportAssetOptions.ForceSynchronousImport);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path + ".png");
        importer.alphaIsTransparency = art.cutout;
        importer.sRGBTexture = true;
        importer.mipmapEnabled = true;
        importer.maxTextureSize = 4096;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        importer.SaveAndReimport();
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path + ".png");
        var shader = Shader.Find("Standard");
        if (!tex || !shader) throw new InvalidDataException("Missing texture or Standard shader: " + path);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path + ".mat");
        bool create = !mat;
        if (create) mat = new Material(shader);
        mat.shader = shader;
        mat.mainTexture = tex;
        mat.mainTextureOffset = new Vector2(art.offset[0], art.offset[1]);
        mat.mainTextureScale = new Vector2(art.scale[0], art.scale[1]);
        mat.color = new Color(art.color[0], art.color[1], art.color[2], art.color[3]);
        mat.SetFloat("_Glossiness", art.smoothness);
        mat.SetFloat("_Metallic", art.metallic);
        mat.SetFloat("_Mode", art.cutout ? 1 : 0);
        mat.SetFloat("_Cutoff", art.cutoff);
        mat.SetOverrideTag("RenderType", art.cutout ? "TransparentCutout" : "");
        if (art.cutout) mat.EnableKeyword("_ALPHATEST_ON");
        else mat.DisableKeyword("_ALPHATEST_ON");
        mat.renderQueue = art.cutout ? 2450 : -1;
        if (create) AssetDatabase.CreateAsset(mat, path + ".mat");
        else EditorUtility.SetDirty(mat);
        return mat;
    }

    static Vector3[] Vectors(float[] f)
    {
        var values = new Vector3[f.Length / 3];
        for (int i = 0; i < values.Length; i++)
            values[i] = new Vector3(f[i*3], f[i*3+1], f[i*3+2]);
        return values;
    }

    public static void Build()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Run Tools/JT83/build.py");
        var job = JsonUtility.FromJson<Job>(File.ReadAllText("jt83.json"));
        var materials = job.art.ToDictionary(a => a.name, a => MakeMaterial(a, job.substitute));
        foreach (var model in job.models)
        {
            string path = Folder + "/" + model.id;
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path + ".asset");
            bool create = !mesh;
            if (create) mesh = new Mesh { name = model.id };
            mesh.Clear();
            mesh.vertices = Vectors(model.positions);
            mesh.normals = Vectors(model.normals);
            mesh.uv = Enumerable.Range(0, mesh.vertexCount)
                .Select(i => new Vector2(model.uv[2*i], model.uv[2*i+1])).ToArray();
            mesh.subMeshCount = model.slots.Length;
            for (int i = 0; i < model.slots.Length; i++)
                mesh.SetTriangles(model.slots[i].triangles, i);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            if (create) AssetDatabase.CreateAsset(mesh, path + ".asset");
            else EditorUtility.SetDirty(mesh);
            var go = new GameObject(model.id);
            try
            {
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterials =
                    model.slots.Select(s => materials[s.material]).ToArray();
                if (!PrefabUtility.SaveAsPrefabAsset(go, path + ".prefab"))
                    throw new InvalidDataException(path);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }
        AssetDatabase.SaveAssets();
        if (Directory.GetFiles(Folder, "*.prefab").Length != job.models.Length)
            throw new InvalidDataException("Stale prefabs in isolated project");
        Jt83Preview.Run();
        var output = CustomTilePack.Export(Folder);
        File.WriteAllText("output.txt", output);
        Debug.Log("[TileSkinJT83] " + output);
    }
}
