# SteamNameHelper

Steam 游戏名汉化工具：将 Steam 游戏库中以英文显示的游戏名称替换为中文名称，便于在库中查找与管理游戏。

## 功能

- 扫描本机 Steam 多个游戏库，列出已安装与未安装/家庭库游戏及其当前显示名。总数只统计真正的游戏：已安装的 DLC、工具、Demo、原声带等非游戏条目会被过滤（与 Steam 客户端口径一致，Demo 不计入），过滤数量与分类见操作日志。
- 预览汉化结果，确认后再应用，可按游戏逐项选择。
- 内置常用游戏中文译名词表（`src/SteamNameHelper.Core/Data/names.json`，随版本持续扩充）。
- 支持自定义译名，可导入、导出，优先级高于内置词表。
- 未收录于词表的游戏，可尝试采用 Steam 商店的简体中文名：可批量查询全部无译名游戏（有界并发），也可在游戏详情面板点「查询商店中文名」只查单个游戏。
- 应用前自动备份原始数据，支持一键还原与撤销上一次应用；备份管理中可展开每份备份，查看涉及的具体游戏（原名 → 汉化名），撤销前也会逐款列出将恢复的游戏。
- 检测 Steam 更新对已汉化名称的覆盖，提示重新汉化。
- 支持亮色 / 暗色主题切换（标题栏开关或设置页），选择会被记住。
- 未汉化清单可导出为 CSV 或 JSON（导出时在保存对话框中选择格式）。

## 界面截图

> 截图待补充：后续版本将在此处放置主界面、预览确认与备份还原等界面的实际截图。

界面分为游戏库、备份管理、操作日志、设置四个页签；主题可在标题栏右侧切换亮色 / 暗色。未检测到 Steam 时，游戏库页会提示手动选择 Steam 安装目录。

## 系统要求

- Windows 10 或 Windows 11（64 位）。
- [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)：打开微软官方下载页后，在「.NET Desktop Runtime」一栏选择 Windows x64 安装程序。

本项目采用**框架依赖（framework-dependent）单文件**发布：发布包解压后只有一个 `SteamNameHelper.exe`，不内含 .NET 运行时，因此包体较小；但运行前必须预先安装上述 Desktop Runtime，否则程序无法启动。若启动时提示缺少运行时，请先完成安装再重新运行。

单文件程序首次启动时，.NET 会把内含的程序集解压到系统临时目录（`%TEMP%\.net\SteamNameHelper\...`）再运行，这是单文件发布的正常行为，稍等片刻即可；程序数据与备份仍保存在 `%LocalAppData%\SteamNameHelper`，不受影响。

## 下载与使用

1. 下载发布包：优先从本仓库的 Releases 页面下载 `SteamNameHelper-win-x64.zip`；若暂无正式 Release，也可从 GitHub Actions 的构建产物（artifact `SteamNameHelper-win-x64-framework-dependent`）中下载。
2. 将压缩包解压到任意目录，运行其中的 `SteamNameHelper.exe`（解压后只有一个 exe，可单独移动或创建快捷方式）。
3. 汉化前请先**完全关闭 Steam 客户端**（包括系统托盘中的 Steam），避免 Steam 正在写入的数据与汉化操作冲突。
4. 在程序中扫描游戏库，勾选需要汉化的游戏，查看预览结果，确认无误后再点击应用。
5. 重新启动 Steam，即可在游戏库中看到中文名称。

备份与程序数据位于 `%LocalAppData%\SteamNameHelper`。如需还原，在程序内使用还原功能即可；删除该目录将同时删除备份与自定义译名，请谨慎操作。

## 工作原理

Steam 客户端显示的游戏名称来自本地数据：各游戏库目录下的 `appmanifest_*.acf` 文件，以及 Steam 安装目录 `appcache` 中的 `appinfo` 缓存。本工具修改的正是这些本地缓存中的显示名，**不修改游戏文件本体**，也不改变游戏的实际内容与存档。

译名按以下优先级选取：

1. **自定义译名**：用户自行设置或导入的译名；
2. **内置词表**：程序随附的 `names.json`；
3. **商店简体中文名**：查询 Steam 商店提供的简体中文名称。

商店查询结果会缓存在本地（`store-cache.json`）：查到的中文名长期有效，重复打开不重复请求；商店确无中文名的游戏会记录负缓存，30 天内批量查询跳过、到期自动重查（详情面板单查可强制刷新）。查询失败（网络/限流）不会写入缓存，下次会重试。

工具支持 `appinfo` 缓存格式 v39–v42。若 Steam 后续升级缓存格式导致不兼容，程序会给出提示，此时请等待工具更新，不要强行操作。

## 风险与注意事项

- Steam 客户端更新、游戏更新或校验文件完整性时，可能覆盖已汉化的名称；届时重新运行本工具汉化即可。
- 每次应用前程序会自动备份原始数据，请勿手动删除 `%LocalAppData%\SteamNameHelper` 中的备份文件，以免无法还原。
- 操作前务必关闭 Steam；若 Steam 在汉化过程中被启动，可能导致修改被覆盖或数据不一致。
- 本工具通过修改 Steam 本地缓存数据实现汉化，与 Steam 客户端条款及相关规定的关系请使用者自行评估；本项目不承诺绝对安全，使用后果由使用者自行承担。
- 建议首次使用时先用少量游戏试运行，确认显示正常后再批量应用。

## 自定义译名导入 / 导出

自定义译名以 JSON 对象形式导入与导出，键为 Steam AppID，值为希望显示的中文名：

```json
{
  "730": "反恐精英 2",
  "2358720": "黑神话：悟空"
}
```

AppID 须为正整数，中文名不能为空、长度不超过 200 个字符。导入时若与现有自定义译名冲突，程序会先列出冲突项供确认，不会直接覆盖。

导入时同 AppID 的自定义译名将覆盖内置词表与商店译名。导出文件可备份或分享给其他使用者导入。

## 从源码构建

需要安装 [.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)（仓库根目录的 `global.json` 指定 SDK 10.0.100 并允许滚动到最新 feature 版本）。在仓库根目录执行：

```powershell
# 构建
dotnet build -c Release

# 运行核心库单元测试
dotnet test tests/SteamNameHelper.Core.Tests -c Release

# 发布框架依赖单文件 win-x64 版本（单个 exe，需预装 .NET 10 Desktop Runtime）
dotnet publish src/SteamNameHelper.App -c Release -r win-x64 --self-contained false -o publish
```

## 许可证

本项目采用 [MIT 许可证](LICENSE)。
