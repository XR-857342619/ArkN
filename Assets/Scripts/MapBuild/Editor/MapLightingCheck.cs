using System;
using Newtonsoft.Json.Linq;
using UnityEditor.SceneManagement;
using UnityEngine;

// Unity -batchmode -nographics -executeMethod MapLightingCheck.Run -quit
public static class MapLightingCheck
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("仅限批处理");
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/MapBuilder.unity", OpenSceneMode.Additive);
        try
        {
            var lights = new MapLightingScene(scene);
            var main = lights.Main;
            var fill = lights.Fill;
            Check(main && fill && main.shadows == LightShadows.Soft && fill.shadows == LightShadows.None,
                "主光、补光角色错误");
            var rotation = fill.transform.localRotation;
            float shadow = fill.shadowStrength;
            var old = JsonHelper.FromJson<MapInfo>("{}");
            Check(!old.Lighting.HasValue && !lights.Apply(old.Lighting), "旧图应使用场景光照");
            var defaults = MapLighting.UpgradeDefaults(old.Lighting);
            Check(main.intensity == defaults.Intensity && main.shadowStrength == defaults.ShadowStrength &&
                  fill.intensity == defaults.Fill.Value.Intensity &&
                  main.color == MapLighting.ToColor(defaults.ColorHex) &&
                  fill.color == MapLighting.ToColor(defaults.Fill.Value.ColorHex) &&
                  main.transform.localRotation == Quaternion.Euler(defaults.Euler), "设置页默认值与场景不一致");

            var v1 = JsonHelper.FromJson<MapInfo>(
                @"{""Lighting"":{""Version"":1,""Intensity"":0,""ShadowStrength"":0,""Color"":""#FF0000"",""Euler"":{""x"":0,""y"":0,""z"":0}}}");
            Check(lights.Apply(v1.Lighting) && main.intensity == 0 && main.shadowStrength == 0 &&
                  main.color == Color.red && fill.intensity == defaults.Fill.Value.Intensity, "V1 或零值读取错误");
            Check(MapLighting.UpgradeDefaults(v1.Lighting).Intensity == 0, "V1 升级时主光被重置");

            fill.color = Color.blue;
            fill.intensity = 2f;
            var json = JsonHelper.ToJson(old.WithLighting(lights.Capture(null)));
            Check(!old.Lighting.HasValue, "保存快照修改了原有地图缓存");
            var saved = JsonHelper.FromJson<MapInfo>(json);
            lights.Apply(defaults);
            Check(lights.Apply(saved.Lighting) && main.color == Color.red && main.intensity == 0 &&
                  fill.color == Color.blue && fill.intensity == 2f &&
                  fill.transform.localRotation == rotation && fill.shadowStrength == shadow, "双灯读写错误");
            var rebound = new MapLightingScene(scene);
            Check(rebound.Main == main && rebound.Fill == fill, "改变亮度后角色漂移");

            var data = (JObject)JObject.Parse(json)["Lighting"];
            foreach (string field in new[] { "Intensity", "Color", "ShadowStrength", "Euler", "Fill", "Fill.Color",
                "Fill.Intensity", "Euler.y" })
            {
                var partial = data.DeepClone();
                partial.SelectToken(field).Parent.Remove();
                Check(!Read(partial).HasValue, "残缺字段未被忽略 " + field);
            }
            data["Intensity"] = 9;
            data["Fill"]["Intensity"] = -1;
            var limited = Read(data).Value;
            Check(limited.Intensity == 2 && limited.Fill.Value.Intensity == 0, "亮度越界");
            data["Version"] = 99;
            Check(!Read(data).HasValue, "未知版本未被忽略");
            data["Version"] = 2;
            data["Intensity"] = "NaN";
            Check(!Read(data).HasValue, "非法数值未被忽略");
            Debug.Log("[MapLightingCheck] PASS");
        }
        finally
        {
            EditorSceneManager.CloseScene(scene, true);
        }
    }

    static MapLighting? Read(JToken token)
        => JsonHelper.FromJson<MapInfo>("{\"Lighting\":" + token + "}").Lighting;
}
