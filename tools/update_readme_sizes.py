#!/usr/bin/env python3
"""把包体实际大小回写 README 下载表（发版流程自动调用）。

用法: python tools/update_readme_sizes.py <SteamNameHelper.exe>
只改下载表中的包体数字，幂等；找不到目标行则报错退出。
"""
import re
import sys
from pathlib import Path

NAME = "SteamNameHelper.exe"


def mib(path: Path) -> str:
    return f"{path.stat().st_size / 1048576:.2f} MiB"


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    size = mib(Path(sys.argv[1]))
    readme = Path("README.md")
    text = readme.read_text(encoding="utf-8")
    pattern = re.compile(
        r"(\[[^\]]*" + re.escape(NAME) + r"\]\([^)]*\)\s*\|\s*)[\d.]+ MiB"
    )
    text, count = pattern.subn(r"\g<1>" + size, text, count=1)
    if count != 1:
        print(f"::error::README 下载表未找到 {NAME} 的包体行", file=sys.stderr)
        return 1
    print(f"{NAME}: {size}")
    readme.write_text(text, encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
