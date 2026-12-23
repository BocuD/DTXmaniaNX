using DTXMania.Core;
using DTXMania.UI.Config;
using DTXMania.UI.Item;

namespace DTXMania;

internal sealed class PlayfieldConfigPage : PlayerConfigPage
{
    public PlayfieldConfigPage(ConfigList list, EPlayer player) : base(list, player)
    {
    }

    public override List<CItemBase> Build()
    {
        List<CItemBase> items = [];

        items.Add(BackItem());
        items.Add(SizeItem());
        items.Add(PositionXItem());
        items.Add(PositionYItem());

        return items;
    }

    private CItemInteger SizeItem()
    {
        CItemInteger item = Integer("Size", CConstants.PLAYFIELDSIZE_MIN, CConstants.PLAYFIELDSIZE_MAX,
            "演奏画面の大きさを変更します。",
            "Change the size of the playfield (50% to 200%).",
            () => CDTXMania.ConfigIni.nPlayfieldSize[Idx], v => CDTXMania.ConfigIni.nPlayfieldSize[Idx] = v);
        item.formatValue = () => $"{item.nCurrentValue}%";
        return item;
    }

    private CItemInteger PositionXItem()
    {
        CItemInteger item = Integer("PositionX", CConstants.PLAYFIELDX_MIN, CConstants.PLAYFIELDX_MAX,
            "演奏画面を左右に移動します。+で右に移動します。",
            "Move the playfield left or right (-500 to +500). Positive moves it right.",
            () => CDTXMania.ConfigIni.nPlayfieldX[Idx], v => CDTXMania.ConfigIni.nPlayfieldX[Idx] = v);
        item.formatValue = () => item.nCurrentValue.ToString("+0;-0;0");
        return item;
    }

    private CItemInteger PositionYItem()
    {
        CItemInteger item = Integer("PositionY", CConstants.PLAYFIELDY_MIN, CConstants.PLAYFIELDY_MAX,
            "演奏画面を上下に移動します。+で上に移動します。",
            "Move the playfield up or down (-200 to +200). Positive moves it up.",
            () => CDTXMania.ConfigIni.nPlayfieldY[Idx], v => CDTXMania.ConfigIni.nPlayfieldY[Idx] = v);
        item.formatValue = () => item.nCurrentValue.ToString("+0;-0;0");
        return item;
    }
}
