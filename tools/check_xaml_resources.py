#!/usr/bin/env python3
"""静态核查 XAML StaticResource 引用键是否都有定义。

背景：各 View 是独立 BAML，StaticResource 只能解析本文件内定义与
Application.Resources 中的键；引用缺失键会在启动加载 BAML 时抛
XamlParseException 直接崩溃（v1.6.0 SettingsView 引用只定义在
MainWindow.Resources 的 BoolToVisibility 即此因）。编译期不报错，
故用本脚本在 CI 拦截。DynamicResource 缺失不崩，不在此查。
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP_XAML = ROOT / "src/SteamNameHelper.App/App.xaml"


def defined_keys(text: str) -> set[str]:
    return set(re.findall(r'x:Key="([^"]+)"', text))


def static_refs(text: str) -> set[str]:
    # 去掉注释，避免注释里的示例文字误报
    text = re.sub(r"<!--.*?-->", "", text, flags=re.S)
    return set(re.findall(r"\{StaticResource\s+([^\s}]+)\s*\}", text))


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    app_keys = defined_keys(APP_XAML.read_text(encoding="utf-8"))
    problems = []
    for xaml in sorted((ROOT / "src").rglob("*.xaml")):
        text = xaml.read_text(encoding="utf-8")
        local = defined_keys(text)
        for key in sorted(static_refs(text)):
            if key not in local and key not in app_keys:
                problems.append(f"{xaml.relative_to(ROOT)}: StaticResource '{key}' not defined")
    if problems:
        print("XAML static resource check FAILED:")
        print("\n".join(problems))
        return 1
    print("XAML static resource check passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
