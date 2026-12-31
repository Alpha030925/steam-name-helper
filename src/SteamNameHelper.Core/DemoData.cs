namespace SteamNameHelper.Core;

/// <summary>
/// 演示数据：无 Steam 环境也能预览界面。真实知名游戏名与 appid，
/// 混合已安装/未安装、个别当前名已是中文、个别无译名的小众英文名。
/// AppInfoPath/ManifestPath/LibraryPath 均为 null。
/// </summary>
public static class DemoData
{
    public static IReadOnlyList<GameEntry> CreateGames()
    {
        // (appid, 英文名, 当前名, 已安装)
        (uint AppId, string English, string Current, bool Installed)[] rows =
        {
            (730, "Counter-Strike 2", "Counter-Strike 2", true),
            (570, "Dota 2", "Dota 2", true),
            (578080, "PUBG: BATTLEGROUNDS", "绝地求生", true),
            (271590, "Grand Theft Auto V", "Grand Theft Auto V", true),
            (292030, "The Witcher 3: Wild Hunt", "巫师 3：狂猎", true),
            (1091500, "Cyberpunk 2077", "赛博朋克 2077", true),
            (1174180, "Red Dead Redemption 2", "Red Dead Redemption 2", false),
            (1245620, "ELDEN RING", "艾尔登法环", true),
            (2358720, "Black Myth: Wukong", "黑神话：悟空", true),
            (413150, "Stardew Valley", "星露谷物语", true),
            (105600, "Terraria", "Terraria", false),
            (252490, "Rust", "Rust", false),
            (359550, "Tom Clancy's Rainbow Six Siege", "Tom Clancy's Rainbow Six Siege", false),
            (1172470, "Apex Legends", "Apex Legends", true),
            (440, "Team Fortress 2", "Team Fortress 2", false),
            (620, "Portal 2", "传送门 2", true),
            (400, "Portal", "Portal", false),
            (550, "Left 4 Dead 2", "求生之路 2", true),
            (1086940, "Baldur's Gate 3", "博德之门 3", false),
            (814380, "Sekiro: Shadows Die Twice", "只狼：影逝二度", true),
            (367520, "Hollow Knight", "空洞骑士", true),
            (1145360, "Hades", "哈迪斯", false),
            (405640, "Pony Island", "Pony Island", true),
            (510420, "The Hex", "The Hex", false),
        };

        return rows
            .Select(row => new GameEntry
            {
                AppId = row.AppId,
                CurrentName = row.Current,
                EnglishName = row.English,
                Installed = row.Installed,
                LibraryPath = null,
                ManifestPath = null,
                AppInfoPath = null,
                InAppInfo = true,
                AppType = "game",
            })
            .ToList();
    }
}
