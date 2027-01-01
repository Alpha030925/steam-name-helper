#!/usr/bin/env python3
"""离线刷新内置中文译名词表（开发时手动运行，程序运行时不联网）。

口径：Steam 商店简体中文官方名为主；人工精选译名（curated.json）
仅在商店无中文名时补位；商店有中文名时用商店名。

流程：
  1. 先批量查询全部人工条目的商店名，确定补位集合；
  2. 按商店搜索（支持简体中文的游戏，相关性排序）分页取 appid，
     用 IStoreBrowseService/GetItems 批量查简中名与英文名；
  3. 质量过滤后与人工补位合并，写出 names.json，并生成差异报告。

带限速、重试（429/5xx 退避）与断点续跑缓存（.cache.json，中断后重跑即可）。
仅用 Python 标准库。

用法：
  python3 tools/refresh-names/refresh_names.py [--target 10000] [--max-scan 60000]
"""

import argparse
import html
import http.client
import json
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
DEFAULT_OUT = REPO / "src/SteamNameHelper.Core/Data/names.json"
USER_AGENT = "Mozilla/5.0 (SteamNameHelper name-table refresh; offline tool)"
CJK = re.compile(r"[\u4e00-\u9fff]")
HTML_ENTITY = re.compile(r"&(#\d+|#x[0-9a-fA-F]+|[a-zA-Z]+);")
# 简体中文里不出现的常见繁体字（商店简中名偶有繁体残留，命中即排除并计数）。
TRADITIONAL_ONLY = set(
    "麼這裡們國遊戲樂愛時會對開關門問間聞聲聽說話語認讓謝識譯讀調談論講請課豐豔麗龍龜鳳齊齒齡"
    "戰鬥爭奪奮獎勵勸務勢勳劍劇劉則剛創刪別劃劑勁動勝勞俠傳傷倫偽體餘傭債傾僑儘歷歸當錄彌彎"
    "後徑徒徠禦復懷懸懺懼戀戲戶拋拜換揮損搖搗搜搞搶攜攝數敵敷斂斃斬斷於施時晉晝會朧條來東"
    "楓業極楷榮構槍槓樣樓標樞機橫樹橋橢檔檢檯檸櫃欄權歡歐欽歎歡歲歷歸殘殭殮殯殲殺殼殿毀"
    "毅毆母毒氫氣氬氭氮氯氰氱氲氳漢決沒沖況泠"
    "師獵製裏邊達遠運還進過選遺邁鄰醫釋鑑鑒開闊闆闇闈闉闊闋闌闍闎闏闐闑闒闓闔闕闖關闞闟闠闡闢闣闤闥"
)


def clean(name: str) -> str:
    name = html.unescape(name)
    name = name.replace("™", "").replace("®", "").replace("©", "")
    name = name.replace("\u3000", " ").replace("\xa0", " ")
    return re.sub(r"\s+", " ", name).strip()


class Fetcher:
    """带缓存、限速与退避重试的请求器；缓存落盘以便断点续跑。"""

    def __init__(self, cache_path: Path, delay: float):
        self.cache_path = cache_path
        self.delay = delay
        self.cache = {}
        if cache_path.exists():
            self.cache = json.loads(cache_path.read_text(encoding="utf-8"))
        self.cache.setdefault("pages", {})   # start -> [appid, ...]
        self.cache.setdefault("items", {})   # str(appid) -> {zh, en, type, success}
        self.requests = 0

    def save(self, force: bool = False):
        # 缓存文件随扫描增长，节流落盘；中断最多丢失最近几批，续跑会补抓。
        self._save_count = getattr(self, "_save_count", 0) + 1
        if force or self._save_count % 20 == 0:
            self.cache_path.write_text(
                json.dumps(self.cache, ensure_ascii=False), encoding="utf-8")

    def _get_json(self, url: str):
        last_error = None
        for attempt in range(6):
            try:
                req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
                with urllib.request.urlopen(req, timeout=60) as resp:
                    self.requests += 1
                    return json.loads(resp.read().decode("utf-8"))
            except urllib.error.HTTPError as exc:
                last_error = exc
                if exc.code not in (429, 500, 502, 503, 504):
                    raise
                wait = min(60, 2 ** attempt * 2)
                print(f"  HTTP {exc.code}，{wait}s 后重试（{attempt + 1}/6）", flush=True)
                time.sleep(wait)
            except (urllib.error.URLError, TimeoutError, ConnectionError,
                    http.client.HTTPException, json.JSONDecodeError) as exc:
                last_error = exc
                wait = min(60, 2 ** attempt * 2)
                print(f"  请求失败 {exc}，{wait}s 后重试（{attempt + 1}/6）", flush=True)
                time.sleep(wait)
            finally:
                time.sleep(self.delay)
        raise RuntimeError(f"请求多次失败：{url}") from last_error

    def search_page(self, start: int, count: int = 100) -> list:
        key = str(start)
        if key in self.cache["pages"]:
            return self.cache["pages"][key]
        url = (
            "https://store.steampowered.com/search/results/?query="
            f"&start={start}&count={count}&l=schinese&cc=US"
            "&supportedlang=schinese&category1=998&json=1"
        )
        data = self._get_json(url)
        ids = []
        for item in data.get("items", []):
            match = re.search(r"/apps/(\d+)/", item.get("logo", ""))
            if match:
                ids.append(int(match.group(1)))
        self.cache["pages"][key] = ids
        self.save()
        return ids

    def _get_items(self, appids: list, language: str) -> dict:
        payload = {
            "ids": [{"appid": appid} for appid in appids],
            "context": {"language": language, "country_code": "US"},
            "data_request": {},
        }
        url = (
            "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json="
            + urllib.parse.quote(json.dumps(payload))
        )
        data = self._get_json(url)
        return {
            item.get("appid"): item
            for item in data.get("response", {}).get("store_items", [])
        }

    def ensure_items(self, appids: list):
        """确保缓存中有这些 appid 的简中/英文商店名（每批 200）。"""
        missing = [a for a in appids if str(a) not in self.cache["items"]]
        for i in range(0, len(missing), 200):
            batch = missing[i:i + 200]
            zh = self._get_items(batch, "schinese")
            en = self._get_items(batch, "english")
            for appid in batch:
                z = zh.get(appid) or {}
                e = en.get(appid) or {}
                self.cache["items"][str(appid)] = {
                    "zh": z.get("name") or "",
                    "en": e.get("name") or "",
                    "type": z.get("type"),
                    "success": z.get("success"),
                }
            self.save()

    def item(self, appid: int) -> dict:
        return self.cache["items"].get(str(appid), {})


def evaluate(item: dict):
    """质量过滤。返回 (chinese, english, None) 或 (None, None, 排除原因)。"""
    if item.get("success") != 1 or not item.get("zh"):
        return None, None, "查不到/下架"
    if item.get("type") != 0:
        return None, None, "非游戏(type≠0)"
    raw_zh, raw_en = item["zh"], item.get("en", "")
    if HTML_ENTITY.search(raw_zh) or "<" in raw_zh or ">" in raw_zh:
        # 实体清洗后仍可用则保留，否则排除；含尖括号视为脏数据。
        if "<" in raw_zh or ">" in raw_zh:
            return None, None, "含HTML标签"
    chinese, english = clean(raw_zh), clean(raw_en)
    if not chinese or "\ufffd" in chinese:
        return None, None, "乱码/空"
    if not CJK.search(chinese):
        return None, None, "无汉字(商店无中文名)"
    if chinese == english:
        return None, None, "中文名=英文名(原名已含中文)"
    if len(chinese) > 40:
        return None, None, "过长>40字"
    if any(ch in TRADITIONAL_ONLY for ch in chinese):
        return None, None, "繁体残留"
    if not english:
        english = chinese
    return chinese, english, None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", type=int, default=0,
                        help="词表总条数目标；0=不设上限，尽量扫完支持简中的全部游戏")
    parser.add_argument("--max-scan", type=int, default=100000, help="最多扫描的搜索结果数")
    parser.add_argument("--delay", type=float, default=0.35, help="请求间隔秒数")
    parser.add_argument("--curated", type=Path, default=HERE / "curated.json")
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT)
    parser.add_argument("--cache", type=Path, default=HERE / ".cache.json")
    parser.add_argument("--report", type=Path, default=HERE / "last-report.json")
    args = parser.parse_args()

    curated = {e["appId"]: e for e in json.loads(args.curated.read_text(encoding="utf-8"))}
    previous = {}
    if args.out.exists():
        previous = {e["appId"]: e for e in json.loads(args.out.read_text(encoding="utf-8"))}

    fetcher = Fetcher(args.cache, args.delay)

    # 1) 人工条目先查商店名，确定补位集合。
    fetcher.ensure_items(sorted(curated))
    fallback, covered = {}, {}
    for appid, entry in curated.items():
        chinese, english, _ = evaluate(fetcher.item(appid))
        if chinese:
            covered[appid] = {"appId": appid, "english": english, "chinese": chinese,
                              "curatedChinese": entry["chinese"]}
        else:
            fallback[appid] = {"appId": appid, "english": entry["english"],
                               "chinese": entry["chinese"]}
    print(f"人工条目 {len(curated)}：商店有中文名覆盖 {len(covered)}，人工补位 {len(fallback)}",
          flush=True)

    # 2) 扫描支持简中的游戏，直到商店条目 + 人工补位达到目标。
    store = {}
    filters = {}
    scanned = 0
    seen = set()
    start = 0
    while (args.target == 0 or len(store) + len(fallback) < args.target) \
            and scanned < args.max_scan:
        ids = fetcher.search_page(start) + fetcher.search_page(start + 100)
        if not ids:
            print(f"搜索 start={start} 无结果，停止扫描", flush=True)
            break
        fresh = [a for a in ids if a not in seen]
        seen.update(ids)
        scanned += len(ids)
        fetcher.ensure_items(fresh)
        for appid in fresh:
            chinese, english, reason = evaluate(fetcher.item(appid))
            if chinese:
                store[appid] = {"appId": appid, "english": english, "chinese": chinese}
            else:
                filters[reason] = filters.get(reason, 0) + 1
        print(f"扫描 {scanned}，商店有效 {len(store)}，合计 {len(store) + len(fallback)}",
              flush=True)
        start += 200

    fetcher.save(force=True)

    # 3) 合并：商店为主，人工补位（商店已收录的不重复）。
    merged = dict(store)
    # 人工条目中商店有中文名但不在搜索子集内的（如不支持简中语言的游戏），也要收录商店名。
    for appid, entry in covered.items():
        merged.setdefault(appid, {k: entry[k] for k in ("appId", "english", "chinese")})
    for appid, entry in fallback.items():
        merged.setdefault(appid, entry)
    entries = [merged[a] for a in sorted(merged)]

    # 4) 写出词表（一行一条，便于 diff）与差异报告。
    lines = ["["]
    for i, entry in enumerate(entries):
        comma = "," if i < len(entries) - 1 else ""
        lines.append("  " + json.dumps(entry, ensure_ascii=False) + comma)
    lines.append("]")
    args.out.write_text("\n".join(lines) + "\n", encoding="utf-8")

    added = [a for a in merged if a not in previous]
    removed = [a for a in previous if a not in merged]
    renamed = [a for a in merged
               if a in previous and merged[a]["chinese"] != previous[a]["chinese"]]
    report = {
        "total": len(entries),
        "storeEntries": len(store),
        "curatedFallback": len(fallback),
        "curatedCoveredByStore": len(covered),
        "coveredExamples": [
            {"appId": a, "curated": covered[a]["curatedChinese"],
             "store": covered[a]["chinese"]}
            for a in sorted(covered)[:10]
        ],
        "scanned": scanned,
        "filters": filters,
        "diffVsPrevious": {
            "added": len(added), "removed": len(removed), "renamed": len(renamed),
            "renamedExamples": [
                {"appId": a, "before": previous[a]["chinese"],
                 "after": merged[a]["chinese"]}
                for a in sorted(renamed)[:10]
            ],
        },
        "requests": fetcher.requests,
    }
    args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2),
                           encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))
    if args.target and len(entries) < args.target:
        print(f"警告：最终 {len(entries)} 条，未达目标 {args.target}（已扫 {scanned}）",
              file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
