using System.IO;
using UnityEngine;

// Original test artwork for the measured UV islands. Only used with --substitute.
static class BridgePanels
{
    static readonly Color Steel = new Color(.48f, .52f, .55f);
    static readonly Color Amber = new Color(.92f, .60f, .24f);
    static readonly Color Ink = new Color(.12f, .145f, .17f);

    static float Seam(float distance)
    {
        if (distance < .016f) return .28f;
        if (distance < .035f) return 1.24f;
        return 1;
    }

    static Color Plate(float x, float y, int style)
    {
        float a = Mathf.Abs(x), b = Mathf.Abs(y);
        float edge = Mathf.Max(a, b);
        Color c = Steel * (style >= 3 ? 1.18f : .82f);
        if (edge > 1) return Ink * 1.75f;
        if (edge > .86f)
        {
            c = Steel * (y > .86f || x < -.86f ? 1.32f : .88f);
            if (a < .4f && b > .9f && style == 1)
                c = Mathf.Repeat(x * 6 + y * 4, 1) < .5f ? Ink : Amber;
            return c * Seam(1 - edge);
        }
        float bolt = (a - .74f) * (a - .74f) + (b - .74f) * (b - .74f);
        if (bolt < .004f) return bolt < .0016f ? Steel * 1.24f : Ink;
        if (style >= 2)
        {
            float inner = Mathf.Max(edge, (a+b) * .59f);
            if (inner < .67f) c *= style == 2 ? .81f : 1.06f;
            c *= Seam(Mathf.Abs(inner - .67f));
        }
        if ((style == 4 || style == 5) && b > .50f && b < .58f && a < .44f)
            c = style == 4 ? Amber : Ink;
        if (style == 5) c *= Seam(a);
        return c * Seam(.86f - edge);
    }

    static Color Surface(float u, float v, bool common)
    {
        if (common)
        {
            float x = (u - .1214f) / .1195f, y = (v - .8783f) / .1195f;
            float d = Mathf.Max(Mathf.Abs(x), Mathf.Abs(y));
            if (d > .95f) return Ink;
            if (d > .78f) return Mathf.Repeat((x + y) * 2, 1) > .52f ? Ink : Amber;
            if (Mathf.Abs(x) < .06f || Mathf.Abs(y) < .06f) return Steel;
            if (Mathf.Repeat((x + y) * 4, 1) < .19f || Mathf.Repeat((x - y) * 4, 1) < .19f)
                return Steel * .72f;
            return Color.clear;
        }
        if (u > .495f && v > .825f)
        {
            float edge = Mathf.Max(Mathf.Abs(u-.581f), Mathf.Abs(v-.910f));
            if (edge > .079f) return Steel * 1.24f;
            if (edge > .068f) return Steel * .75f;
            if (edge > .056f) return Ink;
            if (edge > .045f) return Steel * 1.14f;
            return Steel * .72f;
        }
        if (u > .495f || v < .50f)
        {
            float rib = Mathf.Repeat((u - .496f) * 48, 1);
            float strip = Mathf.Repeat((v - .668f) * 12, 1);
            if (strip < .1f) return rib < .4f ? Ink : Amber * .8f;
            return rib < .4f ? Ink : Steel * (rib < .52f ? 1.05f : .55f);
        }
        if (v > .82f)
        {
            if (u < .165f) return Plate((u - .0843f)/.056f, (v - .9075f)/.056f, 4);
            if (u < .325f) return Plate((u - .244f)/.059f, (v - .9075f)/.059f, 5);
            // Slats and crossbars already exist in the mesh. Shade their separate UV strips.
            float frame = Mathf.Max(Mathf.Abs(u-.4125f), Mathf.Abs(v-.9065f));
            if (frame > .067f) return Ink * 1.9f;
            if (frame > .056f) return Steel * 1.13f;
            if (v < .885f) return Steel * .76f;
            if (u < .399f || u > .414f) return Ink * 1.8f;
            return Steel * (u < .404f ? .75f : 1.12f);
        }
        if (v > .657f)
            return u < .32f ? Plate((u - .084f)/.0547f, (v - .7376f)/.0547f, 0)
                            : Plate((u - .40165f)/.0547f, (v - .7376f)/.0547f, 1);
        return u < .165f ? Plate((u - .0857f)/.059f, (v - .5798f)/.059f, 3)
                         : Plate((u - .2462f)/.059f, (v - .5798f)/.059f, 2);
    }

    public static void Write(string path, bool common)
    {
        int size = common ? 512 : 1024;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        try
        {
            var pixels = new Color32[size * size];
            var rng = new System.Random(817);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                if (common ? x > 128 || y < 384 : x > 695 || y < 510)
                {
                    pixels[y*size+x] = common ? Color.clear : Ink;
                    continue;
                }
                var color = Surface((x+.5f)/size, (y+.5f)/size, common);
                if (color.a > 0)
                {
                    color *= .93f + .07f * Mathf.PerlinNoise(x/13f, y/13f) + .07f * (float)rng.NextDouble();
                    color.a = 1;
                }
                pixels[y*size+x] = color;
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            File.WriteAllBytes(path, texture.EncodeToPNG());
        }
        finally { Object.DestroyImmediate(texture); }
    }
}
