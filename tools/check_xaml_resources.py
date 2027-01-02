#!/usr/bin/env python3
"""静态核查 XAML 中编译期不报错、运行时才崩的引用与枚举值。

背景一：各 View 是独立 BAML，StaticResource 只能解析本文件内定义与
Application.Resources 中的键；引用缺失键会在启动加载 BAML 时抛
XamlParseException 直接崩溃（v1.6.0 SettingsView 引用只定义在
MainWindow.Resources 的 BoolToVisibility 即此因）。

背景二：依赖 TypeConverter 的属性字符串（如 ui:SymbolIcon 的 Symbol
枚举名）编译期不校验，非法值在启动加载 BAML 时经
TypeConverterMarkupExtension 转换失败抛 XamlParseException
（v1.8.1 LibraryView 的 Symbol="Language24" 即此因：WPF-UI 4.3.0
的 SymbolRegular 枚举并无此成员，应为 Translate24）。

故用本脚本在 CI 拦截两类问题。DynamicResource 缺失不崩，不在此查。
新增 Symbol 图标前，必须先核对所用 WPF-UI 版本 SymbolRegular 枚举
确有该成员，再把名字加入下方 VERIFIED_SYMBOLS。
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP_XAML = ROOT / "src/SteamNameHelper.App/App.xaml"

# 已逐一核对存在于 WPF-UI 4.3.0 Wpf.Ui.Controls.SymbolRegular 枚举
# （经程序集元数据核实，2027-01-02）。未列入的名字一律拦截。
VERIFIED_SYMBOLS = {
    "ArrowSync24",
    "ArrowUndo24",
    "Broom24",
    "Copy24",
    "Database24",
    "Delete24",
    "Desktop24",
    "Dismiss24",
    "DocumentBulletList24",
    "Games24",
    "Eraser24",
    "Folder24",
    "FolderOpen24",
    "HardDrive24",
    "Image24",
    "Info24",
    "PaintBrush24",
    "Search24",
    "Settings24",
    "Translate24",
}

# WPF-UI 4.3.0 枚举属性的合法成员（经程序集元数据核实）。
# 键为 XAML 属性名，值为该属性类型枚举的全部成员。
ENUM_ATTRS = {
    # Wpf.Ui.Controls.ControlAppearance
    "Appearance": {
        "Primary", "Secondary", "Info", "Dark", "Light",
        "Danger", "Success", "Caution", "Transparent",
    },
    # Wpf.Ui.Controls.InfoBarSeverity
    "Severity": {"Informational", "Success", "Warning", "Error"},
    # Wpf.Ui.Appearance.ApplicationTheme
    "Theme": {"Unknown", "Dark", "Light", "HighContrast"},
    # Wpf.Ui.Controls.NumberBoxSpinButtonPlacementMode
    "SpinButtonPlacementMode": {"Hidden", "Compact", "Inline"},
}


def strip_comments(text: str) -> str:
    return re.sub(r"<!--.*?-->", "", text, flags=re.S)


def defined_keys(text: str) -> set[str]:
    return set(re.findall(r'x:Key="([^"]+)"', text))


def static_refs(text: str) -> set[str]:
    return set(re.findall(r"\{StaticResource\s+([^\s}]+)\s*\}", text))


def attr_values(text: str, attr: str) -> list[str]:
    return re.findall(rf'\b{re.escape(attr)}="([^"]*)"', text)


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    app_keys = defined_keys(APP_XAML.read_text(encoding="utf-8"))
    problems = []
    for xaml in sorted((ROOT / "src").rglob("*.xaml")):
        text = strip_comments(xaml.read_text(encoding="utf-8"))
        rel = xaml.relative_to(ROOT)
        local = defined_keys(text)
        for key in sorted(static_refs(text)):
            if key.startswith("{x:Type"):
                continue
            if key not in local and key not in app_keys:
                problems.append(f"{rel}: StaticResource '{key}' not defined")
        for symbol in attr_values(text, "Symbol"):
            if symbol.startswith("{"):
                continue
            if symbol not in VERIFIED_SYMBOLS:
                problems.append(
                    f"{rel}: Symbol '{symbol}' not in verified "
                    "WPF-UI SymbolRegular list (check the enum, "
                    "then add it to VERIFIED_SYMBOLS)"
                )
        # 背景三：隐式样式（无 x:Key）的键就是 TargetType 本身，
        # BasedOn="{StaticResource {x:Type 同类型}}" 会自引用、顶掉
        # WPF-UI 控件模板（v1.9.1 按钮变黑框、开关变横条即此因）。
        # 拦截隐式样式自引用 BasedOn，以及给 ui: 控件加隐式样式。
        # 仅查 App.xaml 资源字典：元素本地 Style（如 <ui:Button.Style>）
        # 不进字典，BasedOn 同类型解析到的是 WPF-UI 原样式，属正确写法。
        styles = re.finditer(r"<Style\b([^>]*)>", text) if xaml == APP_XAML else []
        for style in styles:
            attrs = style.group(1)
            if "x:Key" in attrs:
                continue
            target = re.search(r'TargetType="([^"]+)"', attrs)
            if not target:
                continue
            if target.group(1).startswith("ui:"):
                problems.append(
                    f"{rel}: implicit Style TargetType='{target.group(1)}' "
                    "shadows the WPF-UI template; use root FontFamily "
                    "inheritance or a keyed style instead"
                )
            based = re.search(
                r'BasedOn="\{StaticResource \{x:Type ([^}]+)\}\}"', attrs)
            if based and based.group(1) == target.group(1):
                problems.append(
                    f"{rel}: implicit Style TargetType='{target.group(1)}' "
                    "BasedOn itself via StaticResource {x:Type ...}; "
                    "the base template is lost at runtime"
                )
        for attr, members in ENUM_ATTRS.items():
            for value in attr_values(text, attr):
                if value.startswith("{"):
                    continue
                if value not in members:
                    problems.append(
                        f"{rel}: {attr}='{value}' is not a valid "
                        f"WPF-UI enum member {sorted(members)}"
                    )
    if problems:
        print("XAML static check FAILED:")
        print("\n".join(problems))
        return 1
    print("XAML static check passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
