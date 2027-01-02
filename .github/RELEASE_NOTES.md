## v2.0.2 更新

- 主按钮禁用态修复：灰底灰字清晰可读（此前汉化按钮未选中时几乎看不见），启用保持主色 #2563EB 白字。
- 成功提示横幅数秒后自动消失、切页不残留，警告与错误仍保留到手动关闭。
- 操作日志聚合：批量汉化 / 撤销 / 还原只记一行汇总（成功 / 失败数），失败逐条保留，不再逐款刷屏。
- 备份明细表卡片化（弱分隔线、写入名称加粗）；侧边栏新增汉化进度小卡；详情面板关闭改为右上角小叉；游戏库横向滚动条移除。

## 下载

两个版本功能完全相同，按需选一个下载即可（均为单个 exe、无需解压，放到任意目录双击运行；系统要求 Windows 10 / 11 64 位）：

- **免安装版（推荐）`SteamNameHelper-self-contained.exe`**：内含 .NET 运行时，下载即用，无需预装任何东西。
- **精简版 `SteamNameHelper.exe`**：包体小，但需预装 [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。

不确定选哪个就下免安装版。

> **SmartScreen 提示**：本程序未做代码签名，首次运行时 Windows SmartScreen 可能弹出「Windows 已保护你的电脑」。点击「更多信息」→「仍要运行」即可。这是未签名开源软件的常见提示；源码完全公开，可自行审计或从源码构建。

使用方法、常见问题与词表来源见 [README](https://github.com/Alpha030925/steam-name-helper#readme)。译名不对欢迎[提交纠错](https://github.com/Alpha030925/steam-name-helper/issues/new?template=name-correction.yml)。

---
