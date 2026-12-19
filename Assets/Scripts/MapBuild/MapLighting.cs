using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

// V1 的四个主光字段保持原样。V2 只增加 Fill，不持久化补光的方向或阴影。
[Serializable]
public struct MapLighting
{
    public const int CurrentVersion = 2;
    public const float MaxIntensity = 2f;

    public int Version;
    public float Intensity;
    public float ShadowStrength;
    [JsonProperty("Color")] public string ColorHex;
    public Vector3 Euler;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public FillLight? Fill;

    [Serializable]
    public struct FillLight
    {
        public float Intensity;
        [JsonProperty("Color")] public string ColorHex;
    }

    // 仅在地图设置页直接保存时使用，此时 MapBuilder.unity 尚未加载。
    public static MapLighting BuilderDefaults => new MapLighting
    {
        Version = CurrentVersion, Intensity = 0.2f, ShadowStrength = 0.8f,
        ColorHex = "#FFFFFF", Euler = new Vector3(50f, -30f, 0f),
        Fill = new FillLight { Intensity = 0.6f, ColorHex = "#FFFFFF" }
    };

    public static MapLighting UpgradeDefaults(MapLighting? saved)
    {
        var result = saved ?? BuilderDefaults;
        if (result.Version == 1)
        {
            result.Fill = BuilderDefaults.Fill;
            result.Version = CurrentVersion;
        }
        return result;
    }

    public static float ClampIntensity(float value) => Mathf.Clamp(value, 0f, MaxIntensity);

    public static Color ToColor(string hex)
    {
        if (!string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out var color))
            return new Color(color.r, color.g, color.b, 1f);
        return Color.white;
    }
}

// 只在 MapInfo.Lighting 上使用。先读完整个子对象，坏字段不影响地图其它部分。
// 不能依靠结构体默认值判缺失，亮度、阴影和三轴角度都允许显式为 0。
public sealed class MapLightingReader : JsonConverter
{
    public override bool CanConvert(Type type) => type == typeof(MapLighting?);
    public override bool CanWrite => false;
    public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        => throw new NotSupportedException();

    public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
    {
        var data = JToken.Load(reader) as JObject;
        if (data == null || data["Version"]?.Type != JTokenType.Integer) return null;
        var version = data["Version"].ToString();
        if (version != "1" && version != "2") return null;
        if (!(data["Euler"] is JObject euler)
            || !Number(data["Intensity"], out float intensity)
            || !Number(data["ShadowStrength"], out float shadow)
            || !Number(euler["x"], out float x) || !Number(euler["y"], out float y)
            || !Number(euler["z"], out float z) || !Hex(data["Color"], out string color))
            return null;

        var result = new MapLighting
        {
            Version = 1, Intensity = MapLighting.ClampIntensity(intensity),
            ShadowStrength = Mathf.Clamp01(shadow), ColorHex = color, Euler = new Vector3(x, y, z)
        };
        if (version == "2")
        {
            if (!(data["Fill"] is JObject fill) || !Number(fill["Intensity"], out float brightness)
                || !Hex(fill["Color"], out string tint)) return null;
            result.Version = MapLighting.CurrentVersion;
            result.Fill = new MapLighting.FillLight
            {
                Intensity = MapLighting.ClampIntensity(brightness), ColorHex = tint
            };
        }
        return result;
    }

    static bool Number(JToken token, out float number)
    {
        number = 0;
        if (token == null || (token.Type != JTokenType.Float && token.Type != JTokenType.Integer))
            return false;
        return float.TryParse(token.ToString(Formatting.None), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out number)
            && !float.IsNaN(number) && !float.IsInfinity(number);
    }

    static bool Hex(JToken token, out string hex)
    {
        hex = token?.Type == JTokenType.String ? (string)token : null;
        return hex != null && hex.Length == 7 && hex[0] == '#'
            && ColorUtility.TryParseHtmlString(hex, out _);
    }
}

// 每次加载地图只绑定一次，亮度变化不会改变角色，也不搜索其它叠加场景。
public sealed class MapLightingScene
{
    public Light Main { get; }
    public Light Fill { get; }

    public MapLightingScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded) return;
        int mainRank = -1;
        foreach (var root in scene.GetRootGameObjects())
        foreach (var light in root.GetComponentsInChildren<Light>())
        {
            if (light.type != LightType.Directional || !light.isActiveAndEnabled) continue;
            // 默认场景的主光开启软阴影，补光不投影。单灯场景也可使用硬阴影或无阴影的主光。
            int rank = light.shadows == LightShadows.Soft ? 4 : light.shadows == LightShadows.Hard ? 2 : 0;
            if (light.name == "Directional Light") rank++;
            if (rank > mainRank)
            {
                if (Main != null && Main.shadows == LightShadows.None && Fill == null) Fill = Main;
                Main = light;
                mainRank = rank;
            }
            else if (light.shadows == LightShadows.None && (Fill == null || light.name == "Directional Light_1"))
                Fill = light;
        }
    }

    public bool Apply(MapLighting? saved)
    {
        if (Main == null || !saved.HasValue) return false;
        var data = saved.Value;
        if (data.Version != 1 && data.Version != MapLighting.CurrentVersion) return false;
        if (data.Version == MapLighting.CurrentVersion && !data.Fill.HasValue) return false;

        Main.intensity = MapLighting.ClampIntensity(data.Intensity);
        Main.shadowStrength = Mathf.Clamp01(data.ShadowStrength);
        Main.color = MapLighting.ToColor(data.ColorHex);
        Main.transform.localEulerAngles = data.Euler;
        if (Fill != null && data.Version == MapLighting.CurrentVersion)
        {
            var fill = data.Fill.Value;
            Fill.intensity = MapLighting.ClampIntensity(fill.Intensity);
            Fill.color = MapLighting.ToColor(fill.ColorHex);
        }
        return true;
    }

    public MapLighting? Capture(MapLighting? previous)
    {
        if (Main == null) return previous;
        var fill = previous?.Fill;
        if (Fill != null)
            fill = new MapLighting.FillLight
            {
                Intensity = MapLighting.ClampIntensity(Fill.intensity),
                ColorHex = "#" + ColorUtility.ToHtmlStringRGB(Fill.color)
            };
        return new MapLighting
        {
            Version = fill.HasValue ? MapLighting.CurrentVersion : 1, Fill = fill,
            Intensity = MapLighting.ClampIntensity(Main.intensity),
            ShadowStrength = Main.shadowStrength, Euler = Main.transform.localEulerAngles,
            ColorHex = "#" + ColorUtility.ToHtmlStringRGB(Main.color)
        };
    }
}
