using FairyGUI;
using UnityEngine;

namespace MapBuilderUI
{
    // 地编独立配色。保留包内的控制器、点击目标与列表复用机制。
    internal static class MapEditorStyle
    {
        internal static readonly Color Paper = new Color32(246, 244, 237, 255);
        internal static readonly Color Panel = new Color32(246, 244, 237, 190);
        internal static readonly Color Field = new Color32(255, 254, 249, 255);
        internal static readonly Color Ink = new Color32(27, 35, 35, 255);
        internal static readonly Color Green = new Color32(9, 62, 53, 255);
        internal static readonly Color Mint = new Color32(136, 229, 191, 255);
        internal static readonly Color Pale = new Color32(210, 235, 222, 255);
        internal static readonly Color Orange = new Color32(255, 157, 26, 255);
        internal static readonly Color Rule = new Color32(124, 134, 127, 255);
        internal static readonly Color Quiet = new Color32(69, 88, 82, 255);
        internal static readonly Color Shade = new Color32(5, 20, 17, 24);

        internal static GGraph Rect(GComponent parent, float x, float y, float width, float height,
            Color fill, bool border = false)
        {
            var g = new GGraph { touchable = false };
            g.SetXY(x, y);
            g.DrawRect(width, height, border ? 1 : 0, Rule, fill);
            parent.AddChild(g);
            return g;
        }

        internal static GTextField Label(GComponent parent, string title, float x, float y,
            float width, float height, int size, Color color, bool bold = false)
        {
            var t = new GTextField { touchable = false, autoSize = AutoSizeType.Shrink,
                singleLine = true, verticalAlign = VertAlignType.Middle };
            t.SetXY(x, y);
            t.SetSize(width, height);
            Type(t, size, color, bold);
            t.text = title;
            parent.AddChild(t);
            return t;
        }

        internal static void Type(GTextField t, int size, Color color, bool bold = false)
        {
            var f = t.textFormat;
            f.size = size;
            f.color = color;
            f.bold = bold;
            t.textFormat = f;
            t.stroke = 0;
        }

        internal static void Polygon(GComponent p, float x, float y, float w, float h, Color color, params Vector2[] points)
        {
            var g = new GGraph { touchable = false };
            g.SetXY(x, y);
            g.DrawPolygon(w, h, points, color);
            p.AddChild(g);
        }

        internal static GComponent Card(GComponent parent, float w, float h, Color fill, bool solid = true)
        {
            var c = new GComponent { opaque = solid, touchable = solid };
            parent.AddChild(c);
            c.SetSize(w, h);
            Rect(c, 3, 6, w, h, Shade);
            Rect(c, 0, 0, w, h, fill);
            return c;
        }

        internal static void Paint(GGraph g, Color fill, bool border = true)
        {
            // 子页的设计尺寸会整体缩小，单像素描边可能在栅格化时消失。
            int thickness = g.packageItem == null && g.parent?.packageItem != null ? 2 : 1;
            g.DrawRect(g.width, g.height, border ? thickness : 0, Rule, fill);
        }

        // 包内的 dark 按压效果通过 IColorGear 写入灰色，松开时写入白色。
        // 将其作为明暗系数，避免覆盖主题底色。
        sealed class ButtonBackground : GGraph, IColorGear
        {
            Color fill;
            Color tint = Color.white;

            Color IColorGear.color
            {
                get => tint;
                set
                {
                    tint = value;
                    color = fill * tint;
                }
            }

            public void SetFill(Color value)
            {
                fill = value;
                Paint(this, fill * tint, fill == Paper || fill == Field);
            }
        }

        // 并列工具默认使用同一底色，底部操作栏可单独指定撞色。
        internal static void Button(GButton b, int size = 23, Color? fill = null)
        {
            if (b == null) return;
            var bg = b.GetChild("n0") as GGraph;
            var t = b.GetChild("title") as GTextField;
            if (bg == null || t == null) return;
            var surface = bg as ButtonBackground;
            if (surface == null)
            {
                surface = new ButtonBackground { name = bg.name };
                bg.ReplaceMe(surface);
            }
            surface.SetFill(fill ?? Paper);
            t.autoSize = AutoSizeType.Shrink;
            t.singleLine = true;
            Type(t, size, fill == Ink || fill == Green ? Paper : Ink);
        }

        internal static void WavePortrait(UI_WaveInfo row)
        {
            row.GetChild("n61").visible = false; // 旧的白色框.png
            // 保留 headback 的完整点击区域，裁剪仅作用于头像加载器。
            Paint(row.m_headback, new Color32(9, 62, 53, 16), false);
            var loader = (Container)row.m_head.displayObject;
            var clip = new Shape { size = row.m_head.size, touchable = false };
            const float radius = 12;
            clip.DrawRoundRect(0, Color.clear, Color.white, radius, radius, radius, radius);
            loader.AddChild(clip);
            loader.mask = clip;
        }

        static void Combo(GComboBox box)
        {
            Paint((GGraph)box.GetChild("n0"), Field);
            Paint((GGraph)box.GetChild("n1"), Pale);
            Paint((GGraph)box.GetChild("n2"), Mint);
            var title = (GTextField)box.GetChild("title");
            Type(title, box.height > 40 ? 25 : 19, Ink);
            title.autoSize = AutoSizeType.Shrink;
            var arrow = Label(box, "▾", box.width - 23, 0, 21, box.height, 17, Green);
            arrow.AddRelation(box, RelationType.Right_Right);
            var popup = box.dropdown;
            if (popup == null) return;
            Paint((GGraph)popup.GetChild("n0"), Field);
            var list = (GList)popup.GetChild("list");
            popup.onAddedToStage.Add(() =>
            {
                // 弹窗挂在 GRoot，按输入框在根节点中的实际尺寸排版，供 ShowPopup 判断上下空间。
                var root = box.root;
                var size = box.LocalToRoot(box.size, root) - box.LocalToRoot(Vector2.zero, root);
                popup.width = size.x;
                float scale = size.y / box.height;
                float padding = 10 * scale;
                for (int i = 0; i < list.numChildren; i++)
                {
                    var item = (GButton)list.GetChildAt(i);
                    Paint((GGraph)item.GetChild("n0"), Pale, false);
                    Paint((GGraph)item.GetChild("n1"), Mint, false);
                    item.SetSize(size.x, size.y);
                    var caption = (GTextField)item.GetChild("title");
                    caption.autoSize = AutoSizeType.Shrink;
                    caption.SetXY(padding, 0);
                    caption.SetSize(size.x - 2 * padding, size.y);
                    Type(caption, Mathf.Max(1, Mathf.RoundToInt(title.textFormat.size * scale)), Ink);
                }
                list.ResizeToFit(box.visibleItemCount);
            });
        }

        internal static void StyleChildren(GComponent page)
        {
            for (int i = 0; i < page.numChildren; i++)
            {
                var child = page.GetChildAt(i);
                if (child is GTextField t)
                {
                    bool warning = t.color.r > .9f && t.color.g < .2f;
                    Color color = warning ? new Color32(175, 56, 17, 255) :
                        t is GTextInput ? Green : Ink;
                    int limit = page is UI_PathPoint || page is UI_WaveInfo || page is UI_MidInfo ? 24 : 27;
                    Type(t, Mathf.Min(t.textFormat.size, limit), color);
                }
                else if (child is GComboBox box) Combo(box);
                else if (child is GButton b)
                {
                    switch (b.packageItem?.name)
                    {
                        case "btn":
                            Button(b);
                            break;
                        case "contractBtn":
                            Paint((GGraph)b.GetChild("n0"), Mint, false);
                            Paint((GGraph)b.GetChild("n2"), Orange, false);
                            b.titleFontSize = 24;
                            break;
                        case "box":
                            Paint((GGraph)b.GetChild("n30"), Field);
                            Paint((GGraph)b.GetChild("n32"), Green, false);
                            break;
                        case "Sbtn":
                            Paint((GGraph)b.GetChild("n9"), Green, false);
                            Paint((GGraph)b.GetChild("n19"), Mint);
                            break;
                        case "btn_1":
                            b.titleFontSize = 24;
                            b.titleColor = Ink;
                            break;
                    }
                }
                else if (child is GSlider slider)
                {
                    Paint((GGraph)slider.GetChild("n0"), Paper);
                    Paint((GGraph)slider.GetChild("bar"), Mint, false);
                    var caption = (GTextField)slider.GetChild("title");
                    Type(caption, 23, Paper);
                    caption.strokeColor = Ink;
                    caption.stroke = 2;
                }
                else if (child is GGraph g)
                {
                    bool outline = (page is UI_PathInfo && g.name == "n16") ||
                        (page is UI_PathPoint && g.name == "n34") ||
                        ((page is UI_MidInfo || page is UI_WaveInfo) && g.name == "n49");
                    if (outline) g.DrawRect(g.width, g.height, 3, Orange, Color.clear);
                    else if (g.name == "selectBack" || (page is UI_MapInfo && g.name == "n87"))
                        Paint(g, new Color32(9, 27, 25, 165), false);
                    else if (g.width > 300)
                    {
                        g.alpha = 1;
                        bool sidebar = page is UI_PathPage ||
                            ((page is UI_WavePage || page is UI_MidPage) && g.name == "n19");
                        bool row = page is UI_WaveInfo || page is UI_PathInfo ||
                            page is UI_PathPoint || page is UI_MidInfo || page is UI_MidUnitInfo;
                        Paint(g, sidebar ? Panel : row ? new Color32(210, 235, 222, 128) : Paper);
                    }
                    else Paint(g, Field);
                }
            }
        }

        internal static void Setup(UI_MapInfo p)
        {
            StyleChildren(p);
            Paint(p.m_next, Paper);
            Paint((GGraph)p.GetChild("n27"), Green, false);
            Type((GTextField)p.GetChild("n28"), 26, Paper, true);
            p.GetChild("n58").text = "选择地图包";
            p.GetChild("n90").text = "选择地图";
            p.GetChild("n28").text = "地图合约";
            var title = (GTextField)p.GetChild("n28");
            title.autoSize = AutoSizeType.None;
            title.align = AlignType.Center;
            title.SetSize(274, 42);
            title.verticalAlign = VertAlignType.Middle;
        }
    }
}