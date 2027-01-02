<p align="center"><img src="assets/logo.png" alt="SteamNameHelper logo" width="160" /></p>

# SteamNameHelper

<p align="center">
  <a href="https://github.com/Alpha030925/steam-name-helper/releases/latest"><img src="https://img.shields.io/github/v/release/Alpha030925/steam-name-helper" alt="最新版本" /></a>
  <a href="https://github.com/Alpha030925/steam-name-helper/releases"><img src="https://img.shields.io/github/downloads/Alpha030925/steam-name-helper/total" alt="下载量" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Alpha030925/steam-name-helper" alt="MIT 许可证" /></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue" alt="平台：Windows 10 / 11" />
</p>

**Steam 游戏名汉化工具**：把 Steam 游戏库里的英文游戏名换成纯中文名，找游戏、管理游戏一目了然。

- 📚 **内置词表 201,068 条**，覆盖 Steam 全库约 20.1 万款游戏的 **99.8%**
- 🔄 **每月自动更新**词表（GitHub Actions 增量刷新商店官方中文名，有变化自动发新版）
- 🀄 **纯中文名**：去除中英混排与特殊符号（如「潜水员戴夫」，不是「潜水员戴夫 DAVE THE DIVER」）
- 💾 **备份还原**：写入前自动备份，可一键还原、撤销，备份明细逐款可查
- 🔍 预览确认、逐项勾选、自定义译名导入/导出、状态检测、浅色/深色主题

<p align="center"><img src="assets/before-after.png" alt="汉化前后对比示意图" width="820" /></p>

<p align="center"><em>汉化前后对比（示意图，译名取自内置词表）</em></p>

## 下载

两个版本功能完全相同，按需选一个下载即可（均为单个 exe、无需解压，放到任意目录双击运行；系统要求 Windows 10 / 11 64 位）：

| 版本 | 下载 | 大小 | 说明 |
| --- | --- | ---: | --- |
| **免安装版（推荐）** | [⬇ SteamNameHelper-self-contained.exe](https://github.com/Alpha030925/steam-name-helper/releases/latest/download/SteamNameHelper-self-contained.exe) | 69.88 MiB | 内含 .NET 运行时，**下载即用**，无需预装任何东西 |
| 精简版 | [⬇ SteamNameHelper.exe](https://github.com/Alpha030925/steam-name-helper/releases/latest/download/SteamNameHelper.exe) | 12.23 MiB | 包体小，但需预装 [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0) |

不确定选哪个就下免安装版。全部下载与校验值见 [Releases 页面](https://github.com/Alpha030925/steam-name-helper/releases)（保留最近两个版本，最新版出问题可回退上一版）。精简版若启动时提示缺少运行时，改下免安装版，或到微软官方下载页的「.NET Desktop Runtime」一栏安装 Windows x64 版本后再运行。

> **SmartScreen 提示**：本程序未做代码签名，首次运行时 Windows SmartScreen 可能弹出「Windows 已保护你的电脑」。点击「更多信息」→「仍要运行」即可。这是未签名开源软件的常见提示；源码完全公开，可自行审计或从源码构建。

## 功能

- 扫描本机 Steam 多个游戏库，列出已安装与未安装/家庭库游戏及其当前显示名。总数只统计游戏本体：已安装的 DLC、工具、Demo、原声带等非游戏条目会被过滤，过滤数量与分类、已安装/未安装构成见操作日志。
- 预览汉化结果，确认后再应用，可按游戏逐项选择。
- 内置中文译名词表 201,068 条（来源与覆盖统计见下方「工作原理与词表来源」），汉化过程完全离线；联网行为只有可选的检查更新与游戏封面图（均可在设置页关闭）。
- 支持自定义译名，可导入、导出，优先级高于内置词表。
- 应用前自动备份原始数据，支持一键还原与撤销；备份管理中可展开每份备份，查看涉及的具体游戏（原名 → 汉化名），撤销前也会逐款列出将恢复的游戏。
- 状态只分「已汉化 / 未汉化」；Steam 更新把名称改回官方名后显示未汉化，提示重新汉化。
- 支持浅色 / 深色主题切换（在设置页切换），选择会被记住。
- 应用内检查更新：启动时自动检查 GitHub Releases 最新版（可在设置页关闭，也可手动检查），有新版时提示并提供下载页入口。仅请求版本信息，不上传任何数据；关闭后不再请求版本信息。
- 固定显示中文（可选，默认关闭）：首次汉化完成后将提示开启，亦可在设置中开启。开启后注册 Windows 计划任务，在登录时及每 6 小时于后台检查一次，恢复被 Steam 下载或更新覆盖的中文名称；检查完成后自动退出，不保持后台运行。设置中可查看上次检查记录，日志位于数据目录 `repair.log`。
- 拼音搜索：搜索框支持中文名拼音全拼与首字母（如输入 `hsh`、`heishenhua` 找「黑神话」），与名称/AppId 搜索并存。
- 简体/繁体显示：设置页可切换中文显示脚本，繁体模式下拟显示名转繁体（双语括号内英文不受影响）。
- 备份自动清理：默认保留最近 10 次备份，超限自动删最旧（最近一次永不清理），可在设置页调整或关闭。
- 游戏封面图：选中游戏时详情面板显示封面，优先读取 Steam 本地缓存，缺失时从 Steam CDN 拉取并缓存到本地；可在设置页关闭，关闭后不联网取图。检查更新与封面图是仅有的两项联网行为，均可关闭，全部关闭后完全离线。
- 译名纠错入口：游戏详情面板「报告译名问题」一键打开 GitHub 纠错表单并预填 AppId/英文名/当前译名。

## 界面

界面采用左侧边栏导航，分为游戏库、备份管理、操作日志、设置四页；未检测到 Steam 时，游戏库页会提示手动选择 Steam 安装目录。以下为真实使用截图：

<p align="center"><img src="assets/app-screenshot.jpg" alt="SteamNameHelper v2.0.0 游戏库页：左侧边栏导航" width="820" /></p>

<p align="center"><em>游戏库页（v2.0.0 侧边栏新版，冒烟测试真实截图）：扫描后逐项预览当前名称与拟显示名称，底部汇总汉化状态</em></p>

<p align="center"><img src="assets/steam-library.jpg" alt="汉化后的 Steam 游戏库列表，游戏名均为中文" width="420" /></p>

<p align="center"><em>汉化后重启 Steam，游戏库列表即为纯中文名</em></p>

## 使用方法

1. 按上方「下载」区的直达链接下载任一版本 exe（推荐免安装版），无需解压。首次运行若被 SmartScreen 拦截，点「更多信息」→「仍要运行」。
2. 把 exe 放到任意目录后双击运行（可单独移动或创建快捷方式）。
3. 汉化前请先**完全关闭 Steam 客户端**（包括系统托盘中的 Steam），避免 Steam 正在写入的数据与汉化操作冲突。
4. 在程序中扫描游戏库，勾选需要汉化的游戏，查看预览结果，确认无误后再点击应用。
5. 重新启动 Steam，即可在游戏库中看到中文名称。

备份与程序数据位于 `%LocalAppData%\SteamNameHelper`。单文件程序首次启动时，.NET 会把内含的程序集解压到系统临时目录（`%TEMP%\.net\SteamNameHelper\...`）再运行，这是单文件发布的正常行为，稍等片刻即可。

## 常见问题

**会封号吗？安全吗？**
本工具只修改 Steam 本地缓存中的显示名，不修改游戏文件本体，不注入游戏进程，汉化过程不联网、不上传数据，每次应用前自动备份、可一键还原。但它毕竟是非官方行为，本项目不承诺绝对安全，与 Steam 客户端条款及相关规定的关系请使用者自行评估，使用后果由使用者自行承担。建议首次使用先拿少量游戏试运行，确认显示正常后再批量应用。

**汉化后下载游戏，或 Steam 更新后，名字变回英文了？**
Steam 下载完成、更新游戏或刷新缓存时会把官方名写回本地数据，覆盖汉化名——这是所有同类工具的共同现象。重新打开本工具扫描，显示「未汉化」的游戏再点一次汉化即可，备份都在，不会丢失。

**工具显示的游戏总数和 Steam 库里的数字对不上？**
工具只统计游戏本体，已安装的 DLC、工具、Demo、原声带等非游戏条目会被过滤；家庭库共享的游戏也会计入。过滤数量与分类、已安装/未安装构成可在操作日志中查看。

**程序找不到 Steam 怎么办？**
在游戏库页按提示手动选择 Steam 安装目录即可。

**某个译名不对，或者游戏没有译名？**
可以先在程序里添加自定义译名立即生效；也欢迎[提交译名纠错](https://github.com/Alpha030925/steam-name-helper/issues/new?template=name-correction.yml)，核实后会进入内置词表，造福所有人。

**如何还原或卸载？**
还原：在程序内使用还原功能即可恢复原始名称。卸载：删除 exe，再删除 `%LocalAppData%\SteamNameHelper` 目录（内含备份与自定义译名，删除后无法再用备份还原，请先确认已还原）。

## 工作原理与词表来源

Steam 客户端显示的游戏名称来自本地数据：各游戏库目录下的 `appmanifest_*.acf` 文件，以及 Steam 安装目录 `appcache` 中的 `appinfo` 缓存。本工具修改的正是这些本地缓存中的显示名，**不修改游戏文件本体**，也不改变游戏的实际内容与存档。工具支持 `appinfo` 缓存格式 v39–v42；若 Steam 后续升级缓存格式导致不兼容，程序会给出提示，此时请等待工具更新，不要强行操作。

译名按以下优先级选取：自定义译名 > 内置词表。内置词表（`src/SteamNameHelper.Core/Data/names.json`）按 appid 与英文名对应入表，构成如下：

| 来源 | 条数 | 说明 |
| --- | ---: | --- |
| Steam 商店简体中文官方名 | 25,795 | 商店接口批量获取，官方名优先 |
| 商店繁体中文官方名（转简体） | 1,437 | 无简中名时以繁中名经 OpenCC 转简体补位 |
| 人工译名补位 | 173,836 | 商店无中文名的游戏，通行译名优先、无通行译名的准确意译 |
| **合计** | **201,068** | 覆盖 Steam 全库约 20.1 万款游戏的 **99.8%** |

- **全中文化清洗**：所有译名统一清洗为纯中文——只保留汉字、数字系列号与中文标点，去除中英混排的英文部分、书名号/括号等特殊符号与日文假名，罗马数字转阿拉伯数字（如「文明 6」）。清洗规则在刷新脚本与程序加载层双重执行，自动更新进来的新条目同样全中文。
- **每月自动更新**：GitHub Actions 每月 1 号北京时间 10:00 增量刷新（简/繁子集与近期新游，只查未收录游戏），有新增时自动升补丁版本号、构建、发布新 Release 并清理更旧的 Release（保留最近两个版本可回退，tag 保留）；无变化不发版。商店后来补上官方中文名时，刷新会自动以官方名替换人工译名。刷新脚本开源在 `tools/refresh-names/`，数据来源与合并过程可复现、可审计。
- **剩余未覆盖约 0.2%**：主要为纯数字标题（如「2048」，本身无需汉化）、低质刷量标题、商店已下架/查不到的条目，均为有意不收录。未收录的游戏可自行添加自定义译名，或导入他人分享的译名文件。

## 风险与注意事项

- 操作前务必完全关闭 Steam；若 Steam 在汉化过程中被启动，可能导致修改被覆盖或数据不一致。
- 每次应用前程序会自动备份原始数据，请勿手动删除 `%LocalAppData%\SteamNameHelper` 中的备份文件，以免无法还原。
- Steam 客户端更新、游戏更新或校验文件完整性时，可能覆盖已汉化的名称；届时重新运行本工具汉化即可（见上方常见问题）。

## 自定义译名导入 / 导出

自定义译名以 JSON 对象形式导入与导出，键为 Steam AppID，值为希望显示的中文名：

```json
{
  "730": "反恐精英 2",
  "2358720": "黑神话：悟空"
}
```

AppID 须为正整数，中文名不能为空、长度不超过 200 个字符。导入时若与现有自定义译名冲突，程序会先列出冲突项供确认，不会直接覆盖；同 AppID 的自定义译名将覆盖内置词表译名。导出文件可备份或分享给其他使用者导入。

## 参与贡献

- **译名纠错 / 补译**：[提交译名纠错 Issue](https://github.com/Alpha030925/steam-name-helper/issues/new?template=name-correction.yml)，填游戏名、AppID（如知道）和建议译名即可，核实后进入内置词表。
- **报告 Bug**：[提交 Bug Issue](https://github.com/Alpha030925/steam-name-helper/issues/new?template=bug-report.yml)，请附上复现步骤；程序崩溃时可附 `%LocalAppData%\SteamNameHelper\crash.log` 的内容。
- **提交代码**：Fork 后改代码，提交前在仓库根目录跑通 `dotnet test tests/SteamNameHelper.Core.Tests -c Release`，再提 Pull Request 说明改了什么、怎么验证的。

## 从源码构建

需要安装 [.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)（仓库根目录的 `global.json` 指定 SDK 10.0.100 并允许滚动到最新 feature 版本）。在仓库根目录执行：

```powershell
# 构建
dotnet build -c Release

# 运行核心库单元测试
dotnet test tests/SteamNameHelper.Core.Tests -c Release

# 发布精简版（框架依赖单文件，需预装 .NET 10 Desktop Runtime）
dotnet publish src/SteamNameHelper.App -c Release -r win-x64 --self-contained false -o publish

# 发布免安装版（自包含单文件，内含运行时，下载即用）
dotnet publish src/SteamNameHelper.App -c Release -r win-x64 --self-contained true -p:EnableCompressionInSingleFile=true -o publish-self-contained
```

内置词表源文件为 `src/SteamNameHelper.Core/Data/names.json`（可读可审计），
程序嵌入的是同目录 gzip 压缩版 `names.json.gz`（约 17 MB → 5 MB），
运行时解压加载；两文件由刷新脚本同步生成，单元测试校验逐字节一致。

## 词表刷新（开发）

内置词表由离线脚本生成，汉化过程不联网（检查更新与封面图除外，均可关闭）。刷新需 Python 3 与 OpenCC
（繁简转换，脚本侧依赖，不进 exe；`pip install opencc-python-reimplemented`，Apache License）：

```bash
python3 tools/refresh-names/refresh_names.py
```

脚本先扫描商店中支持简体中文与繁体中文的游戏，再全量扫描全部游戏
（相关性 + 名称排序两遍分页补漏，覆盖约 20.1 万款），批量获取官方中文名并做质量过滤，
按「简中官方名 > 繁体官方名（转简体）> 人工译名」的优先级与
`tools/refresh-names/curated.json` 的人工译名合并，写回 `names.json` 并输出差异报告
（含各来源构成）。带限速、重试与断点续跑缓存，中断后重跑即可。

词表每月自动更新的机制见上方「工作原理与词表来源」；也可在 Actions 页手动触发
`refresh-names.yml` 工作流。

## 致谢

- [WPF-UI](https://github.com/lepoco/wpfui)：界面组件库。
- [OpenCC](https://github.com/BYVoid/OpenCC)：繁简转换（词表刷新脚本使用）。
- [.NET](https://dotnet.microsoft.com/) 与 WPF：运行与界面框架。

## 许可证

本项目采用 [MIT 许可证](LICENSE)。
