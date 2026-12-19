using FairyGUI;

namespace MapBuilderUI
{
    partial class UI_ContractIcon
    {
        partial void Init()
        {
            MapEditorStyle.StyleChildren(this);

            // 底板挂在图标加载器内，跟随原控制器显隐，换图和列表复用时无需重建。
            var image = (GLoader)_iconObject;
            const float inset = 10, padding = 6;
            image.SetXY(image.x + inset, image.y + inset);
            image.SetSize(image.width - 2 * inset, image.height - 2 * inset);
            image.fill = FillType.Scale;

            var plate = new Shape { touchable = false };
            plate.SetXY(-padding, -padding);
            plate.SetSize(image.width + 2 * padding, image.height + 2 * padding);
            plate.DrawRect(0, MapEditorStyle.Ink, MapEditorStyle.Ink);
            ((Container)image.displayObject).AddChildAt(plate, 0);
        }

        public ContractData Contract;

        public void SetContract(ContractData contract)
        {
            Contract = contract;
            icon = "ui://Res/" + Contract.Icon;
            text = Contract.Name;
        }
    }
}
