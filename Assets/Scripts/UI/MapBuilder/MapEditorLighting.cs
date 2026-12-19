using FairyGUI;
using UnityEngine;
using static MapBuilderUI.MapEditorStyle;

namespace MapBuilderUI
{
    partial class UI_MapBuilder
    {
        GComponent lightingTools;
        MapLightingScene lightingScene;
        bool editingFill;
        Vector2 mainHueSat, fillHueSat;
        Light SelectedLight => editingFill ? lightingScene?.Fill : lightingScene?.Main;
        GButton mainTab, fillTab;
        GComponent mainSettings;
        GTextField lightReading, lightHint;
        GSlider lightIntensity, shadowStrength;
        GTextInput lightDirX, lightDirY, lightDirZ;
        GComponent colorPicker, hueMarker, svMarker;
        GGraph svTriangle, colorPreview;
        GTextField colorHex, colorH, colorS, colorV;

        // 取色器几何（colorPicker 局部坐标，200×200）：纯色顶点在正上方、黑右下、白左下。
        Vector2 pureVertex, blackVertex, whiteVertex;
        float pickerHue, pickerSat, pickerVal = 1f;   // 0~1，初值 = 白色（与占位读数 0°/0%/100% 一致）
        int pickerDrag;                               // 0=未拖动 1=在色环上 2=在 SV 三角形上
        int pickerTouchId;
        bool refreshingLighting;                      // 回填 UI 期间挡住 onChanged 回写

        // 面板实时预览，保存时同时捕获两盏灯。切换角色不改动场景。
        void BuildLightingTools()
        {
            lightingTools = Card(this, terrainTools.width, 460, Panel);
            lightingTools.name = "directionalLight";
            SetChildIndexBefore(lightingTools, GetChildIndex(m_upgrid));
            Label(lightingTools, "场景光照", 18, 8, 112, 46, 26, Ink, true);
            mainTab = AddLightTab(false, 136);
            fillTab = AddLightTab(true, 224);
            Label(lightingTools, "03", 318, 10, 36, 42, 21, Quiet);
            Rect(lightingTools, 18, 59, 328, 1, Rule);

            lightIntensity = AddLightSlider(lightingTools, "lightIntensity", "光源亮度", 70, MapLighting.MaxIntensity);
            // GSlider 内置百分比描述的是滑轨占比，亮度直接显示实际值。
            lightIntensity.GetChild("title").visible = false;
            lightReading = Label(lightingTools, "0.00", 282, 70, 64, 34, 19, Green);
            lightReading.align = AlignType.Right;
            lightIntensity.onChanged.Add(ApplyLightIntensity);
            mainSettings = new GComponent();
            lightingTools.AddChild(mainSettings);
            mainSettings.SetXY(0, 112);
            mainSettings.SetSize(364, 92);
            shadowStrength = AddLightSlider(mainSettings, "shadowStrength", "阴影强度", 0, 100);
            shadowStrength.onChanged.Add(ApplyLightShadow);
            Rect(mainSettings, 18, 46, 328, 1, Rule);

            // 光源方向：三个输入框 = 主光源 localEulerAngles 的 X/Y/Z（度）。样式与相机坐标字段一致。
            Label(mainSettings, "光源方向", 18, 55, 92, 34, 20, Ink);
            AddLightDirectionField(0, "X", 114, 55);
            AddLightDirectionField(1, "Y", 192, 55);
            AddLightDirectionField(2, "Z", 270, 55);
            lightHint = Label(lightingTools, "", 18, 124, 328, 56, 18, Quiet);
            Rect(lightingTools, 18, 204, 328, 1, Rule);

            Label(lightingTools, "光源颜色", 18, 213, 165, 36, 21, Green);
            colorHex = Label(lightingTools, "#FFFFFF", 232, 213, 114, 36, 18, Quiet);
            colorHex.name = "colorHex";
            colorHex.align = AlignType.Right;

            colorPicker = new GComponent { name = "colorPicker", opaque = true };
            lightingTools.AddChild(colorPicker);
            colorPicker.SetXY(18, 254);
            colorPicker.SetSize(200, 200);
            var wheel = new GGraph { name = "hueRing", touchable = false };
            wheel.size = colorPicker.size;
            wheel.shape.graphics.meshFactory = new HueRingMesh();
            colorPicker.AddChild(wheel);

            // 初始白色：色相指针对准顶部红色，S/V 指针对准三角形的白色顶点。
            var center = colorPicker.size * 0.5f;
            pureVertex = center + new Vector2(0, -72);
            whiteVertex = center + new Vector2(-36 * Mathf.Sqrt(3), 36);
            blackVertex = center + new Vector2(36 * Mathf.Sqrt(3), 36);
            svTriangle = new GGraph { name = "svTriangle", touchable = false };
            svTriangle.size = colorPicker.size;
            colorPicker.AddChild(svTriangle);
            RebuildSvTriangle();
            hueMarker = AddColorIndicator(colorPicker, "hueMarker", center + new Vector2(0, -90));
            svMarker = AddColorIndicator(colorPicker, "svMarker", whiteVertex);

            colorPicker.onTouchBegin.Add(OnPickerTouchBegin);
            colorPicker.onTouchMove.Add(OnPickerTouchMove);
            colorPicker.onTouchEnd.Add(OnPickerTouchEnd);

            colorPreview = Rect(lightingTools, 236, 260, 110, 58, Color.white, true);
            colorPreview.name = "colorPreview";
            colorH = AddColorValue("H", "0°", 330);
            colorS = AddColorValue("S", "0%", 368);
            colorV = AddColorValue("V", "100%", 406);

            // 切到「地形编辑」页时把主光源的当前设置回填进面板（只在进入本页时刷新，不覆盖正在输入的值）。
            m_state.onChanged.Add(() =>
            {
                pickerDrag = 0;
                if (CurrentPage == EditorPage.TerrainHome) RefreshLightingUI();
            });
            RefreshColorValues();
        }

        GButton AddLightTab(bool fill, float x)
        {
            var tab = (GButton)UIPackage.CreateObject("MapBuilderUI", "btn");
            lightingTools.AddChild(tab);
            tab.name = fill ? "fillLight" : "mainLight";
            tab.title = fill ? "补光源" : "主光源";
            tab.SetXY(x, 12);
            tab.SetSize(82, 37);
            tab.onClick.Add(() =>
            {
                if (editingFill == fill || pickerDrag != 0) return;
                editingFill = fill;
                RefreshLightingUI();
            });
            return tab;
        }

        // ================= 亮度 / 阴影强度 =================

        void ApplyLightIntensity()
        {
            if (refreshingLighting) return;
            var light = SelectedLight;
            if (light == null) return;
            light.intensity = MapLighting.ClampIntensity((float)lightIntensity.value);
            lightReading.text = light.intensity.ToString("0.00");
        }

        void ApplyLightShadow()
        {
            if (refreshingLighting || editingFill) return;
            var light = lightingScene?.Main;
            if (light == null) return;
            light.shadowStrength = Mathf.Clamp01((float)(shadowStrength.value / 100.0));
        }

        // ================= 光源方向 =================

        void AddLightDirectionField(int axis, string caption, float x, float y)
        {
            Label(mainSettings, caption, x, y, 14, 34, 16, Quiet);
            Rect(mainSettings, x + 14, y + 3, 60, 30, Field, true);
            var input = new GTextInput { name = "lightDir" + caption, singleLine = true };
            mainSettings.AddChild(input);
            input.SetXY(x + 15, y + 3);
            input.SetSize(58, 30);
            Type(input, 16, Green);
            input.align = AlignType.Center;
            input.verticalAlign = VertAlignType.Middle;
            input.text = "0";
            input.onChanged.Add(() => ApplyLightDirection(axis, input.text));
            input.onFocusOut.Add(RefreshLightDirection);
            switch (axis)
            {
                case 0: lightDirX = input; break;
                case 1: lightDirY = input; break;
                default: lightDirZ = input; break;
            }
        }

        // 只替换正在输入的轴，另外两轴保留完整精度。输入过程中避免反复读取 Unity 重新分解的欧拉角。
        Vector3 editingEuler;
        void ApplyLightDirection(int axis, string text)
        {
            if (refreshingLighting || editingFill || !TryAngle(text, out float angle)) return;
            var light = lightingScene?.Main;
            if (light == null) return;
            editingEuler[axis] = angle % 360f;
            light.transform.localEulerAngles = editingEuler;
        }

        // ================= 取色器（色环 + SV 三角形） =================

        float RingOuter => colorPicker.width * 0.5f;
        float RingInner => RingOuter * 0.8f;      // 与 HueRingMesh 的内径系数一致
        float RingMid => (RingOuter + RingInner) * 0.5f;

        void OnPickerTouchBegin(EventContext context)
        {
            if (SelectedLight == null || pickerDrag != 0) return;
            var local = colorPicker.GlobalToLocal(context.inputEvent.position);
            pickerDrag = HitTestPicker(local);
            if (pickerDrag == 0) return;
            pickerTouchId = context.inputEvent.touchId;
            context.CaptureTouch();     // 拖出 200×200 之外仍要收到 onTouchMove
            context.StopPropagation();  // 不冒泡给卡片/页面
            ApplyPickerPoint(local);
        }

        void OnPickerTouchMove(EventContext context)
        {
            if (pickerDrag == 0 || pickerTouchId != context.inputEvent.touchId) return;
            ApplyPickerPoint(colorPicker.GlobalToLocal(context.inputEvent.position));
        }

        void OnPickerTouchEnd(EventContext context)
        {
            if (pickerTouchId == context.inputEvent.touchId) pickerDrag = 0;
        }

        /// <summary>点落在色环带里 → 1；落在 SV 三角形里 → 2；其余 → 0。</summary>
        int HitTestPicker(Vector2 local)
        {
            var delta = local - colorPicker.size * 0.5f;
            float radius = delta.magnitude;
            if (radius >= RingInner - 2f && radius <= RingOuter + 2f) return 1;
            if (TryBarycentric(local, out float a, out float b, out float c)
                && a >= 0f && b >= 0f && c >= 0f) return 2;
            return 0;
        }

        /// <summary>拖动更新：色环改色相，三角形改 S/V（拖出三角形时投影回边上，指针不会跳走）。</summary>
        void ApplyPickerPoint(Vector2 local)
        {
            if (pickerDrag == 1)
            {
                var delta = local - colorPicker.size * 0.5f;
                // 顶点在正上方 = 色相 0（红），与 HueRingMesh 的 dir = (sinθ, -cosθ) 对应；
                // 写成 atan2(y, x) 会整体转 90° 且镜像。
                pickerHue = Mathf.Repeat(Mathf.Atan2(delta.x, -delta.y) / (2f * Mathf.PI), 1f);
                RebuildSvTriangle();
            }
            else if (pickerDrag == 2)
            {
                if (!TryBarycentric(local, out float a, out float b, out float c)) return;
                a = Mathf.Max(0f, a); b = Mathf.Max(0f, b); c = Mathf.Max(0f, c);
                float sum = a + b + c;
                if (sum <= 1e-6f) return;
                a /= sum; b /= sum; c /= sum;
                pickerVal = Mathf.Clamp01(a + c);                                 // V = 纯色权重 + 白色权重
                if (pickerVal > 1e-5f) pickerSat = Mathf.Clamp01(a / (a + c));        // S = 纯色 / (纯色 + 白)
            }
            RefreshColorValues();
            ApplyLightColor();
        }

        /// <summary>三角形重心坐标：a ↔ 纯色顶点、b ↔ 黑、c ↔ 白。</summary>
        bool TryBarycentric(Vector2 point, out float a, out float b, out float c)
        {
            a = b = c = 0f;
            var v0 = blackVertex - pureVertex;
            var v1 = whiteVertex - pureVertex;
            var v2 = point - pureVertex;
            float d00 = Vector2.Dot(v0, v0), d01 = Vector2.Dot(v0, v1), d11 = Vector2.Dot(v1, v1);
            float d20 = Vector2.Dot(v2, v0), d21 = Vector2.Dot(v2, v1);
            float den = d00 * d11 - d01 * d01;
            if (Mathf.Abs(den) < 1e-6f) return false;
            b = (d11 * d20 - d01 * d21) / den;
            c = (d00 * d21 - d01 * d20) / den;
            a = 1f - b - c;
            return true;
        }

        /// <summary>SV 三角形顶点色 = 当前色相的纯色 / 黑 / 白（点序与顶点数组必须一一对应）。</summary>
        void RebuildSvTriangle()
        {
            if (svTriangle == null) return;
            svTriangle.shape.DrawPolygon(new[] { pureVertex, blackVertex, whiteVertex },
                new Color32[] { Color.HSVToRGB(pickerHue, 1f, 1f), Color.black, Color.white });
        }

        /// <summary>局部状态 → 指针 / 色块 / #RRGGBB / H·S·V 读数（不写灯）。</summary>
        void RefreshColorValues()
        {
            var color = PickedColor();
            if (colorPreview != null) Paint(colorPreview, color);
            if (colorHex != null) colorHex.text = "#" + ColorUtility.ToHtmlStringRGB(color);
            if (colorH != null) colorH.text = Mathf.RoundToInt(pickerHue * 360f) + "°";
            if (colorS != null) colorS.text = Mathf.RoundToInt(pickerSat * 100f) + "%";
            if (colorV != null) colorV.text = Mathf.RoundToInt(pickerVal * 100f) + "%";

            // 色环指针：与 HueRingMesh 同一套 dir，半径取环带中径
            float angle = pickerHue * 2f * Mathf.PI;
            PlaceMarker(hueMarker, colorPicker.size * 0.5f
                + new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle)) * RingMid);
            // SV 指针：V*S 纯色 + (1-V) 黑 + V*(1-S) 白 —— 正好是重心坐标
            float wa = pickerVal * pickerSat, wb = 1f - pickerVal, wc = pickerVal * (1f - pickerSat);
            PlaceMarker(svMarker, pureVertex * wa + blackVertex * wb + whiteVertex * wc);
        }

        Color PickedColor()
        {
            var color = Color.HSVToRGB(pickerHue, pickerSat, pickerVal);
            color.a = 1f;
            return color;
        }

        static void PlaceMarker(GComponent marker, Vector2 point)
        {
            if (marker != null) marker.xy = point - marker.size * 0.5f;
        }

        void ApplyLightColor()
        {
            if (refreshingLighting) return;
            var light = SelectedLight;
            if (light == null) return;
            var hueSat = new Vector2(pickerHue, pickerSat);
            if (editingFill) fillHueSat = hueSat;
            else mainHueSat = hueSat;
            light.color = PickedColor();
        }

        // ================= 场景 → 面板 回填（不写存档） =================

        void RefreshLightingUI()
        {
            bool hasMain = lightingScene?.Main != null;
            bool hasFill = lightingScene?.Fill != null;
            if (!hasFill) editingFill = false;
            mainTab.touchable = hasMain;
            fillTab.touchable = hasFill;
            mainTab.alpha = hasMain ? 1f : 0.5f;
            fillTab.alpha = hasFill ? 1f : 0.5f;
            Button(mainTab, 18, hasMain && !editingFill ? Green : Paper);
            Button(fillTab, 18, editingFill ? Green : Paper);

            refreshingLighting = true;
            try { SyncLightingFields(SelectedLight); }
            finally { refreshingLighting = false; }
        }

        /// <summary>仅回填光源方向（方向输入框失焦时用，不动颜色/滑条）。</summary>
        void RefreshLightDirection()
        {
            if (refreshingLighting || editingFill || lightingScene?.Main == null) return;
            refreshingLighting = true;
            try { SyncDirectionFields(lightingScene.Main); }
            finally { refreshingLighting = false; }
        }

        void SyncLightingFields(Light light)
        {
            bool available = light != null;
            bool main = available && !editingFill;
            lightIntensity.touchable = colorPicker.touchable = available;
            mainSettings.visible = shadowStrength.touchable = main;
            SetDirectionEditable(main);
            lightHint.visible = !main;
            lightHint.text = available ? "阴影强度和方向仅主光源可调" : "当前场景没有可用的方向光";
            lightIntensity.value = available ? MapLighting.ClampIntensity(light.intensity) : 0;
            lightReading.text = available ? lightIntensity.value.ToString("0.00") : "—";
            if (main)
            {
                SyncDirectionFields(light);
                shadowStrength.value = Mathf.Clamp01(light.shadowStrength) * 100f;
            }
            SyncColorFromLight(available ? light.color : Color.white);
        }

        void SyncDirectionFields(Light light)
        {
            editingEuler = light.transform.localEulerAngles;
            lightDirX.text = FormatAngle(editingEuler.x);
            lightDirY.text = FormatAngle(editingEuler.y);
            lightDirZ.text = FormatAngle(editingEuler.z);
        }

        void SyncColorFromLight(Color color)
        {
            Color.RGBToHSV(color, out float h, out float s, out float v);
            // 灰色和黑色不能完整反推 H/S，分别保留两盏灯上次选择的指针位置。
            var previous = editingFill ? fillHueSat : mainHueSat;
            pickerHue = s > 0.001f ? Mathf.Repeat(h, 1f) : previous.x;
            pickerSat = v > 0.001f ? Mathf.Clamp01(s) : previous.y;
            pickerVal = Mathf.Clamp01(v);
            RebuildSvTriangle();
            RefreshColorValues();
        }

        void SetDirectionEditable(bool editable)
        {
            foreach (var field in new[] { lightDirX, lightDirY, lightDirZ })
            {
                if (field == null) continue;
                field.editable = field.touchable = field.focusable = editable;
            }
        }

        /// <summary>角度显示归一到 [-180, 180)。</summary>
        static string FormatAngle(float angle)
        {
            return (Mathf.Repeat(angle + 180f, 360f) - 180f).ToString("0.#");
        }

        static bool TryAngle(string text, out float value)
        {
            return float.TryParse(text, System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.CurrentCulture, out value)
                   && !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // ================= 控件（纯 UI 构建） =================

        GSlider AddLightSlider(GComponent parent, string id, string caption, float y, float max)
        {
            Label(parent, caption, 18, y, 92, 34, 20, Ink);
            // 复用地编包的滑条模板，单独设置外观，不改动波次预览。
            var slider = UIPackage.CreateObjectFromURL(m_WavePage.m_progressBar.resourceURL).asSlider;
            slider.name = id;
            parent.AddChild(slider);
            slider.SetXY(114, y);
            slider.SetSize(162, 34);
            slider.titleType = ProgressTitleType.Percent;
            slider.wholeNumbers = false;
            slider.min = 0;
            slider.max = max;
            slider.value = 0;

            var rail = (GGraph)slider.GetChild("n0");
            rail.SetXY(5, 14);
            rail.DrawRect(slider.width - 10, 6, 0, Rule, Rule);
            var bar = (GGraph)slider.GetChild("bar");
            bar.y = rail.y;
            bar.DrawRect(bar.width, rail.height, 0, Green, Green);
            var grip = slider.GetChild("grip").asCom;
            grip.SetSize(16, 26);
            grip.SetXY(bar.x + bar.width - grip.width / 2, 4);
            foreach (GGraph face in grip.GetChildren())
            {
                var fill = face.name == "n0" ? Mint : face.name == "n1" ? Paper : Green;
                face.DrawRect(grip.width, grip.height, 2, Green, fill);
            }
            var value = (GTextField)slider.GetChild("title");
            value.SetXY(168, 0);
            value.SetSize(64, 34);
            value.align = AlignType.Right;
            value.verticalAlign = VertAlignType.Middle;
            Type(value, 19, Green);
            return slider;
        }

        GTextField AddColorValue(string channel, string value, float y)
        {
            Label(lightingTools, channel, 236, y, 24, 34, 16, Quiet);
            var reading = Label(lightingTools, value, 262, y, 84, 34, 19, Ink);
            reading.name = "color" + channel;
            reading.align = AlignType.Right;
            if (channel != "V") Rect(lightingTools, 236, y + 37, 110, 1, Rule);
            return reading;
        }

        static GComponent AddColorIndicator(GComponent parent, string id, Vector2 point)
        {
            var marker = new GComponent { name = id, touchable = false };
            marker.SetSize(16, 16);
            marker.xy = point - marker.size / 2;
            parent.AddChild(marker);
            for (int i = 0; i < 2; i++)
            {
                var circle = new GGraph { touchable = false };
                marker.AddChild(circle);
                circle.SetXY(i * 2, i * 2);
                circle.SetSize(16 - i * 4, 16 - i * 4);
                circle.shape.DrawEllipse(2, Color.clear, i == 0 ? Ink : Color.white, Color.clear, 0, 360);
            }
            return marker;
        }

        // 圆环由连续的彩色扇段组成，随 FairyGUI 的面板一起缩放。
        sealed class HueRingMesh : IMeshFactory
        {
            public void OnPopulateMesh(VertexBuffer vb)
            {
                const int segments = 180;
                var center = vb.contentRect.center;
                float radius = vb.contentRect.width / 2;
                for (int i = 0; i <= segments; i++)
                {
                    float hue = (float)i / segments;
                    float angle = hue * 2 * Mathf.PI;
                    var dir = new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle));
                    Color32 color = Color.HSVToRGB(hue, 1, 1);
                    int n = vb.currentVertCount;
                    vb.AddVert(center + dir * (radius * 0.8f), color);
                    vb.AddVert(center + dir * radius, color);
                    if (i == 0) continue;
                    vb.AddTriangle(n - 2, n - 1, n + 1);
                    vb.AddTriangle(n - 2, n + 1, n);
                }
            }
        }

        void LayoutLightingTools()
        {
            const float gap = 16;
            float y = terrainTools.y + terrainTools.height + gap;
            float below = (WorkArea.yMax - y) / lightingTools.height;
            float between = terrainTools.x - (operations.x + operations.width) - 2 * gap;
            float beside = Mathf.Min(between / lightingTools.width, WorkArea.height / lightingTools.height);

            // 优先在地形工具下方对齐；矮窗口横排时，也为左侧编辑工具留出间距。
            bool horizontal = below < 0.9f && beside > below;
            float fit = Mathf.Clamp01(horizontal ? beside : below);
            // 竖排（挂在「地形工具」正下方）时**横向锁定 1**：渲染宽度必须和上方地形工具面板一致，
            // 两块卡片的左右边缘才对得齐。之前是等比缩放，1920×1080 下 below≈0.956，
            // 于是卡片渲染成 364×0.956≈348，比地形工具窄了 16px。
            // 竖排只在 below ≥ 0.9 时才会用，所以这里的纵向压缩 ≤10%（且卡片已压到 460 高，
            // 1080p 下 below≈1 基本不压缩）。横排时两张卡片本来就不叠在一起，仍用等比缩放。
            float scaleX = horizontal ? fit : 1f;
            float scaleY = fit;
            lightingTools.SetScale(scaleX, scaleY);
            float right = horizontal ? terrainTools.x - gap : WorkArea.xMax;
            lightingTools.SetXY(right - lightingTools.width * scaleX, horizontal ? terrainTools.y : y);
        }
    }
}
