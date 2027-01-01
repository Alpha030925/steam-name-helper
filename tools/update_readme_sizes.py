#!/usr/bin/env python3
"""把双包实际大小回写 README 下载表（发版流程自动调用）。

用法: python tools/update_readme_sizes.py <self-contained.exe> <framework.exe>
只改下载表中两行包体数字，幂等；找不到目标行则报错退出。
"""
import re
import sys
from pathlib import Path

ROWS = [
    ("SteamNameHelper-self-contained.exe", 1),
    ("SteamNameHelper.exe", 2),
]


def mib(path: Path) -> str:
    return f"{path.stat().st_size / 1048576:.2f} MiB"


def main() -> int:
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    sizes = {name: mib(Path(sys.argv[idx])) for name, idx in ROWS}
    readme = Path("README.md")
    text = readme.read_text(encoding="utf-8")
    for name, size in sizes.items():
        pattern = re.compile(
            r"(\[[^\]]*" + re.escape(name) + r"\]\([^)]*\)\s*\|\s*)[\d.]+ MiB"
        )
        text, count = pattern.subn(r"\g<1>" + size, text, count=1)
        if count != 1:
            print(f"::error::README 下载表未找到 {name} 的包体行", file=sys.stderr)
            return 1
        print(f"{name}: {size}")
    readme.write_text(text, encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
