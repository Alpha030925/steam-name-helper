#!/usr/bin/env python3
"""离线刷新内置中文译名词表（开发时手动运行，程序运行时不联网）。

口径（官方优先、人工兜底）：
  1. Steam 商店简体中文官方名；
  2. 商店繁体中文官方名（经 OpenCC t2s 转简体后入表，保持库中显示统一简体）；
  3. 人工精选译名（curated.json）仅在商店简/繁均无中文名时补位。

流程：
  1. 先批量查询全部人工条目的商店简/繁名，确定补位集合；
  2. 按商店搜索（支持简体中文的游戏，相关性排序）分页取 appid，
     用 IStoreBrowseService/GetItems 批量查简中名与英文名；
  3. 同样扫描支持繁体中文的游戏子集，取繁体官方名转简体，
     只补简中通道未收录的 appid；
  4. 全量通道：商店搜索全部游戏（category1=998，不带语言过滤）分页取 appid，
     对前面未收录的逐个查简中名、再查繁体名，捞既不支持简体也不支持繁体、
     但商店页挂了中文名的游戏；
  5. 质量过滤后合并，写出 names.json，并生成差异报告。

带限速、重试（429/5xx 退避）与断点续跑缓存（.cache.json，中断后重跑即可）。
除繁简转换外仅用 Python 标准库；转换依赖 OpenCC（脚本侧依赖，不进 exe）：
  pip install opencc-python-reimplemented   # Apache License

用法：
  python3 tools/refresh-names/refresh_names.py [--target 10000] [--max-scan 60000]
"""

import argparse
import concurrent.futures
import html
import http.client
import json
import re
import sys
import threading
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


_opencc = None


def to_simplified(name: str) -> str:
    """繁体转简体（OpenCC t2s）。首次调用时加载，缺依赖给出明确提示。"""
    global _opencc
    if _opencc is None:
        try:
            from opencc import OpenCC
        except ImportError as exc:
            raise RuntimeError(
                "繁体通道需要 OpenCC：pip install opencc-python-reimplemented"
            ) from exc
        _opencc = OpenCC("t2s")
    return _opencc.convert(name)


def clean(name: str) -> str:
    name = html.unescape(name)
    name = name.replace("™", "").replace("®", "").replace("©", "")
    name = name.replace("\u3000", " ").replace("\xa0", " ")
    return re.sub(r"\s+", " ", name).strip()


# 全中文化口径（用户 2027-01-01 定）：译名只保留汉字、阿拉伯数字（系列号）
# 与中文标点（：！？、，。）；去除中英混排的英文部分、书名号/括号等特殊符号、
# 日文假名。罗马数字系列号转阿拉伯数字（II→2、V→5；单个 I/X 歧义大，按字母去除）。
# 与 Core 的 NameCleaner 规则保持一致，改一处须同步另一处。
_ROMAN = {"II": 2, "III": 3, "IV": 4, "V": 5, "VI": 6, "VII": 7, "VIII": 8,
          "IX": 9, "XI": 11, "XII": 12, "XIII": 13, "XIV": 14, "XV": 15, "XVI": 16}
_ROMAN_RE = re.compile(
    r"(?<![A-Za-z])(XVI|XIV|XIII|XII|XI|XV|IX|VIII|VII|VI|IV|III|II|V)(?![A-Za-z])")
_KEEP_RE = re.compile(r"[^\u4e00-\u9fff0-9：！？、，。 ]")


# 全中文化后会被洗残的知名游戏人工修正（清洗规则的例外表，新增须有通行译名依据）。
CLEAN_OVERRIDES = {
    4570: "战锤40000：战争黎明周年纪念版",
    12480: "第9连队：恐怖之源",
    55150: "战锤40000：星际战士",
    200510: "幽浮：未知敌人",
    271590: "侠盗猎车手5传承版",
    281410: "狼穴尖兵2",
    292140: "最终幻想13之2",
    306130: "上古卷轴在线",
    307960: "捍卫雄鹰：斯大林格勒战役",
    359870: "最终幻想10与10之2高清重制版",
    392160: "星际之旅4：基石",
    768520: "红至日2：幸存者",
    831560: "无双蛇魔4",
    1238020: "质量效应3数字豪华版",
    1257610: "监狱建筑师2",
    1272080: "收获日3",
    1277400: "怪物猎人物语2：破灭之翼",
}


def clean_chinese(name: str) -> str:
    # 全角字母/数字转半角（女神异闻录６→女神异闻录6），全角冒号统一。
    name = "".join(
        chr(ord(ch) - 0xFEE0) if "\uff01" <= ch <= "\uff5e" else ch for ch in name)
    name = name.replace(":", "：").replace("!", "！").replace("?", "？")
    name = _ROMAN_RE.sub(lambda m: str(_ROMAN[m.group(1)]), name)
    name = _KEEP_RE.sub(" ", name)
    name = re.sub(r"\s+", " ", name)
    name = re.sub(r"\s*：\s*", "：", name)
    name = re.sub(r"：{2,}", "：", name)
    return name.strip(" ：！？、，。")


class Fetcher:
    """带缓存、限速与退避重试的请求器；缓存落盘以便断点续跑。"""

    def __init__(self, cache_path: Path, delay: float):
        self.cache_path = cache_path
        self.delay = delay
        self.cache = {}
        if cache_path.exists():
            self.cache = json.loads(cache_path.read_text(encoding="utf-8"))
        self.cache.setdefault("pages", {})   # start -> [appid, ...]（简中搜索）
        self.cache.setdefault("items", {})   # str(appid) -> {zh, en, type, success}
        self.cache.setdefault("pages_tw", {})  # start -> [appid, ...]（繁中搜索）
        self.cache.setdefault("items_tw", {})  # str(appid) -> {tw, en, type, success}
        self.cache.setdefault("pages_all", {})  # start -> [appid, ...]（全量搜索，无语言过滤）
        self.cache.setdefault("pages_all_name", {})  # 同上，按名称排序的第二遍补漏
        self.cache.setdefault("pages_recent", {})  # 全量搜索，按发行日期倒序（增量模式查新游）
        self.requests = 0
        self._save_lock = threading.Lock()

    def save(self, force: bool = False):
        # 缓存文件随扫描增长，节流落盘；中断最多丢失最近几批，续跑会补抓。
        with self._save_lock:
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

    def search_page(self, start: int, count: int = 100, language: str = "schinese") -> list:
        pages = self.cache["pages"] if language == "schinese" else self.cache["pages_tw"]
        key = str(start)
        if key in pages:
            return pages[key]
        url = (
            "https://store.steampowered.com/search/results/?query="
            f"&start={start}&count={count}&l={language}&cc=US"
            f"&supportedlang={language}&category1=998&json=1"
        )
        data = self._get_json(url)
        ids = []
        for item in data.get("items", []):
            match = re.search(r"/apps/(\d+)/", item.get("logo", ""))
            if match:
                ids.append(int(match.group(1)))
        pages[key] = ids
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

    def ensure_items_tw(self, appids: list):
        """确保缓存中有这些 appid 的繁中/英文商店名（每批 200）。"""
        missing = [a for a in appids if str(a) not in self.cache["items_tw"]]
        for i in range(0, len(missing), 200):
            batch = missing[i:i + 200]
            tw = self._get_items(batch, "tchinese")
            # 英文名优先复用简中通道缓存，缺的才再查。
            need_en = [a for a in batch
                       if not self.cache["items"].get(str(a), {}).get("en")]
            en = self._get_items(need_en, "english") if need_en else {}
            for appid in batch:
                t = tw.get(appid) or {}
                english = (self.cache["items"].get(str(appid), {}).get("en")
                           or (en.get(appid) or {}).get("name") or "")
                self.cache["items_tw"][str(appid)] = {
                    "tw": t.get("name") or "",
                    "en": english,
                    "type": t.get("type"),
                    "success": t.get("success"),
                }
            self.save()

    def search_page_all(self, start: int, count: int = 100, save: bool = True,
                        sort: str = "") -> list:
        """全量搜索分页：全部游戏（category1=998），不带语言过滤。

        sort="" 为相关性排序；sort="Name_ASC" 为名称排序。
        相关性排序在分页抓取期间会漂移、产生重叠与遗漏，故全量通道跑两遍：
        先相关性、再名称排序补漏，靠 seen 集合去重。
        """
        pages = self.cache[{"": "pages_all", "Name_ASC": "pages_all_name"}.get(
            sort, "pages_recent")]
        key = str(start)
        if key in pages:
            return pages[key]
        url = (
            "https://store.steampowered.com/search/results/?query="
            f"&start={start}&count={count}&l=english&cc=US"
            "&category1=998&json=1"
            + (f"&sort_by={sort}" if sort else "")
        )
        data = self._get_json(url)
        ids = []
        for item in data.get("items", []):
            match = re.search(r"/apps/(\d+)/", item.get("logo", ""))
            if match:
                ids.append(int(match.group(1)))
        pages[key] = ids
        if save:
            self.save()
        return ids

    def ensure_names(self, appids: list, language: str):
        """只查一种语言的商店名（每批 200，一次请求），保留缓存中已有的英文名。

        全量通道用：先查简中、无效再查繁体，英文名仅对有效候选补查，
        避免每个 appid 都查三遍。
        """
        cache_key = "items" if language == "schinese" else "items_tw"
        field = "zh" if language == "schinese" else "tw"
        missing = [a for a in appids if str(a) not in self.cache[cache_key]]
        for i in range(0, len(missing), 200):
            batch = missing[i:i + 200]
            got = self._get_items(batch, language)
            for appid in batch:
                entry = self.cache[cache_key].setdefault(
                    str(appid), {"en": ""})
                item = got.get(appid) or {}
                entry[field] = item.get("name") or ""
                entry["type"] = item.get("type")
                entry["success"] = item.get("success")
                entry.setdefault("en", "")
            self.save()

    def ensure_english(self, appids: list):
        """为有效候选补查英文名，写入简/繁两个缓存。"""
        # 先在两个缓存间同步已有的英文名，再补查都缺的。
        for appid in appids:
            known = (self.cache["items"].get(str(appid), {}).get("en")
                     or self.cache["items_tw"].get(str(appid), {}).get("en") or "")
            if known:
                for cache_key in ("items", "items_tw"):
                    entry = self.cache[cache_key].get(str(appid))
                    if entry is not None and not entry.get("en"):
                        entry["en"] = known
        missing = [a for a in appids
                   if not self.cache["items"].get(str(a), {}).get("en")
                   and not self.cache["items_tw"].get(str(a), {}).get("en")]
        for i in range(0, len(missing), 200):
            batch = missing[i:i + 200]
            en = self._get_items(batch, "english")
            for appid in batch:
                name = (en.get(appid) or {}).get("name") or ""
                for cache_key in ("items", "items_tw"):
                    entry = self.cache[cache_key].get(str(appid))
                    if entry is not None and not entry.get("en"):
                        entry["en"] = name
            self.save()

    def item(self, appid: int) -> dict:
        return self.cache["items"].get(str(appid), {})

    def item_tw(self, appid: int) -> dict:
        return self.cache["items_tw"].get(str(appid), {})


def evaluate(item: dict):
    """简中通道质量过滤。返回 (chinese, english, None) 或 (None, None, 排除原因)。

    商店简中名偶含繁体字形（发行商填了繁体名）：用 OpenCC 转简体后入表，
    不再整条排除（旧版手写繁体字表误含简繁同形字，会误杀正常简中名）。
    """
    if item.get("success") != 1 or not item.get("zh"):
        return None, None, "查不到/下架"
    if item.get("type") != 0:
        return None, None, "非游戏(type≠0)"
    raw_zh, raw_en = item["zh"], item.get("en", "")
    if "<" in raw_zh or ">" in raw_zh:
        return None, None, "含HTML标签"
    chinese, english = clean(raw_zh), clean(raw_en)
    if not chinese or "\ufffd" in chinese:
        return None, None, "乱码/空"
    if not CJK.search(chinese):
        return None, None, "无汉字(商店无中文名)"
    chinese = clean_chinese(clean(to_simplified(chinese)))
    if not CJK.search(chinese):
        return None, None, "全中文化后无汉字"
    if chinese == english:
        return None, None, "中文名=英文名(原名已含中文)"
    if len(chinese) > 40:
        return None, None, "过长>40字"
    if not english:
        english = chinese
    return chinese, english, None


def evaluate_tw(item: dict):
    """繁体通道质量过滤：繁体官方名转简体后走与简中通道相同的规则。

    返回 (chinese_simplified, english, None) 或 (None, None, 排除原因)。
    """
    if item.get("success") != 1 or not item.get("tw"):
        return None, None, "查不到/下架"
    if item.get("type") != 0:
        return None, None, "非游戏(type≠0)"
    raw_tw, raw_en = item["tw"], item.get("en", "")
    if "<" in raw_tw or ">" in raw_tw:
        return None, None, "含HTML标签"
    traditional, english = clean(raw_tw), clean(raw_en)
    if not traditional or "\ufffd" in traditional:
        return None, None, "乱码/空"
    if not CJK.search(traditional):
        return None, None, "无汉字(商店无中文名)"
    chinese = clean_chinese(clean(to_simplified(traditional)))
    if not chinese or not CJK.search(chinese):
        return None, None, "转换后无汉字"
    if chinese == english:
        return None, None, "中文名=英文名(原名已含中文)"
    if len(chinese) > 40:
        return None, None, "过长>40字"
    if to_simplified(chinese) != chinese:
        return None, None, "转换后仍有繁体残留"
    if not english:
        english = chinese
    return chinese, english, None


def _scan_search_ids(fetch_page, max_entries: int) -> list:
    """分页收集搜索结果 appid（去重保序），空页或达上限停止；4 线程预取。"""
    ids, seen, start = [], set(), 0
    while start < max_entries:
        starts = list(range(start, min(start + 2000, max_entries), 100))
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
            pages = list(pool.map(fetch_page, starts))
        empty = False
        for page in pages:
            if not page:
                empty = True
                break
            for appid in page:
                if appid not in seen:
                    seen.add(appid)
                    ids.append(appid)
        if empty:
            break
        start += 2000
    return ids


def run_incremental(args) -> int:
    """增量刷新（每月自动运行）：以现有词表为底，只查未收录的游戏。

    不依赖大缓存文件（36 MB 的 .cache.json 不入仓，actions/cache 月度运行
    也会因 7 天未访问被淘汰）：状态就是 names.json 本身 + state.json 的
    来源构成计数。查三处新来源：
      1. 支持简体中文子集里未收录的（新游 + 此前无中文名、后来补了本地化的）；
      2. 支持繁体中文子集里未收录的；
      3. 按发行日期倒序的近期新游（既不支持简/繁、但商店页挂中文名的）。
    已有条目不删除；仅人工补位条目在商店出现中文名时按官方优先替换。
    """
    curated = {e["appId"]: {**e, "chinese": clean_chinese(e["chinese"])}
               for e in json.loads(args.curated.read_text(encoding="utf-8"))}
    previous = {e["appId"]: e for e in json.loads(args.out.read_text(encoding="utf-8"))}
    state_path = HERE / "state.json"
    state = json.loads(state_path.read_text(encoding="utf-8"))
    merged = dict(previous)
    fetcher = Fetcher(args.cache, args.delay)
    added_zh, added_tw, replaced_curated = {}, {}, []

    # 人工条目复查：补位条目若商店已有中文名，按官方优先替换。
    fetcher.ensure_items(sorted(curated))
    fetcher.ensure_items_tw(sorted(curated))
    for appid, entry in curated.items():
        chinese, english, _ = evaluate(fetcher.item(appid))
        source = "zh"
        if not chinese:
            chinese, english, _ = evaluate_tw(fetcher.item_tw(appid))
            source = "tw"
        if not chinese:
            merged.setdefault(appid, {"appId": appid, "english": entry["english"],
                                      "chinese": entry["chinese"]})
            continue
        old = merged.get(appid)
        if old is None or old["chinese"] == entry["chinese"]:
            if old is not None and old["chinese"] != chinese:
                replaced_curated.append(appid)
                state["curatedFallback"] -= 1
                state["simplifiedStoreEntries" if source == "zh"
                      else "traditionalConvertedEntries"] += 1
            merged[appid] = {"appId": appid, "english": english, "chinese": chinese}

    # 1) 简体子集未收录者。
    zh_ids = _scan_search_ids(lambda s: fetcher.search_page(s), args.max_scan)
    candidates = [a for a in zh_ids if a not in merged]
    fetcher.ensure_items(candidates)
    for appid in candidates:
        chinese, english, _ = evaluate(fetcher.item(appid))
        if chinese:
            added_zh[appid] = {"appId": appid, "english": english, "chinese": chinese}
    merged.update(added_zh)
    print(f"增量简中：子集 {len(zh_ids)}，未收录 {len(candidates)}，新增 {len(added_zh)}",
          flush=True)

    # 2) 繁体子集未收录者。
    tw_ids = _scan_search_ids(
        lambda s: fetcher.search_page(s, language="tchinese"), args.max_scan_tw)
    candidates = [a for a in tw_ids if a not in merged]
    fetcher.ensure_items_tw(candidates)
    for appid in candidates:
        chinese, english, _ = evaluate_tw(fetcher.item_tw(appid))
        if chinese:
            added_tw[appid] = {"appId": appid, "english": english, "chinese": chinese}
    merged.update(added_tw)
    print(f"增量繁中：子集 {len(tw_ids)}，未收录 {len(candidates)}，新增 {len(added_tw)}",
          flush=True)

    # 3) 近期新游（发行日期倒序）：补既不支持简/繁但商店挂中文名的新游。
    recent_ids = _scan_search_ids(
        lambda s: fetcher.search_page_all(s, sort="Released_DESC"), args.max_scan_all)
    candidates = [a for a in recent_ids if a not in merged]
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
        list(pool.map(lambda lang: fetcher.ensure_names(candidates, lang),
                      ["schinese", "tchinese"]))
    recent_zh, recent_tw = {}, {}
    zh_valid = [a for a in candidates if evaluate(fetcher.item(a))[0]]
    fetcher.ensure_english(zh_valid)
    for appid in zh_valid:
        chinese, english, _ = evaluate(fetcher.item(appid))
        if chinese:
            recent_zh[appid] = {"appId": appid, "english": english, "chinese": chinese}
    tw_valid = [a for a in candidates
                if a not in recent_zh and evaluate_tw(fetcher.item_tw(a))[0]]
    fetcher.ensure_english(tw_valid)
    for appid in tw_valid:
        chinese, english, _ = evaluate_tw(fetcher.item_tw(appid))
        if chinese:
            recent_tw[appid] = {"appId": appid, "english": english, "chinese": chinese}
    merged.update(recent_zh)
    merged.update(recent_tw)
    print(f"增量新游：近期 {len(recent_ids)}，未收录 {len(candidates)}，"
          f"新增简中 {len(recent_zh)}、繁体转换 {len(recent_tw)}", flush=True)

    fetcher.save(force=True)
    # 存量条目同样过全中文化清洗（口径变更后首次增量运行即完成全表清洗）。
    for entry in merged.values():
        entry["chinese"] = CLEAN_OVERRIDES.get(
            entry["appId"], clean_chinese(entry["chinese"]))
    entries = [merged[a] for a in sorted(merged)]
    lines = ["["]
    for i, entry in enumerate(entries):
        comma = "," if i < len(entries) - 1 else ""
        lines.append("  " + json.dumps(entry, ensure_ascii=False) + comma)
    lines.append("]")
    args.out.write_text("\n".join(lines) + "\n", encoding="utf-8")

    state["simplifiedStoreEntries"] += len(added_zh) + len(recent_zh)
    state["traditionalConvertedEntries"] += len(added_tw) + len(recent_tw)
    state["total"] = len(entries)
    if args.out == DEFAULT_OUT:  # 小样本验证写临时文件时不污染正式状态
        state_path.write_text(json.dumps(state, ensure_ascii=False) + "\n",
                              encoding="utf-8")
    report = {
        "mode": "incremental",
        "total": len(entries),
        "simplifiedStoreEntries": state["simplifiedStoreEntries"],
        "traditionalConvertedEntries": state["traditionalConvertedEntries"],
        "curatedFallback": state["curatedFallback"],
        "addedSimplified": len(added_zh) + len(recent_zh),
        "addedTraditional": len(added_tw) + len(recent_tw),
        "replacedCurated": len(replaced_curated),
        "requests": fetcher.requests,
    }
    args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2),
                           encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", type=int, default=0,
                        help="词表总条数目标；0=不设上限，尽量扫完支持简中的全部游戏")
    parser.add_argument("--max-scan", type=int, default=100000, help="简中通道最多扫描的搜索结果数")
    parser.add_argument("--max-scan-tw", type=int, default=100000, help="繁中通道最多扫描的搜索结果数")
    parser.add_argument("--max-scan-all", type=int, default=300000, help="全量通道最多扫描的搜索结果数")
    parser.add_argument("--skip-full", action="store_true", help="跳过全量通道（只扫简/繁子集）")
    parser.add_argument("--incremental", action="store_true",
                        help="增量模式：以现有词表为底，只查未收录游戏（每月自动刷新用）；"
                             "此时 --max-scan/--max-scan-tw 为简/繁子集扫描上限，"
                             "--max-scan-all 为近期新游扫描上限")
    parser.add_argument("--delay", type=float, default=0.35, help="请求间隔秒数")
    parser.add_argument("--curated", type=Path, default=HERE / "curated.json")
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT)
    parser.add_argument("--cache", type=Path, default=HERE / ".cache.json")
    parser.add_argument("--report", type=Path, default=HERE / "last-report.json")
    args = parser.parse_args()
    if args.incremental:
        return run_incremental(args)

    curated = {e["appId"]: {**e, "chinese": clean_chinese(e["chinese"])}
               for e in json.loads(args.curated.read_text(encoding="utf-8"))}
    previous = {}
    if args.out.exists():
        previous = {e["appId"]: e for e in json.loads(args.out.read_text(encoding="utf-8"))}

    fetcher = Fetcher(args.cache, args.delay)

    # 1) 人工条目先查商店简/繁名，确定补位集合（简中 > 繁体转换 > 人工）。
    fetcher.ensure_items(sorted(curated))
    fetcher.ensure_items_tw(sorted(curated))
    fallback, covered, covered_tw = {}, {}, {}
    for appid, entry in curated.items():
        chinese, english, _ = evaluate(fetcher.item(appid))
        if chinese:
            covered[appid] = {"appId": appid, "english": english, "chinese": chinese,
                              "curatedChinese": entry["chinese"]}
            continue
        chinese, english, _ = evaluate_tw(fetcher.item_tw(appid))
        if chinese:
            covered_tw[appid] = {"appId": appid, "english": english, "chinese": chinese,
                                 "curatedChinese": entry["chinese"]}
        else:
            fallback[appid] = {"appId": appid, "english": entry["english"],
                               "chinese": entry["chinese"]}
    print(f"人工条目 {len(curated)}：简中覆盖 {len(covered)}，繁体转换覆盖 {len(covered_tw)}，"
          f"人工补位 {len(fallback)}", flush=True)

    # 2) 扫描支持简中的游戏，直到商店条目 + 人工补位达到目标。
    store = {}
    filters = {}
    residue = set()  # 商店简中名含繁体字形的 appid（转换后入表，统计救回数）
    scanned = 0
    seen = set()
    start = 0
    while (args.target == 0 or len(store) + len(fallback) < args.target) \
            and scanned < args.max_scan:
        ids = fetcher.search_page(start) + fetcher.search_page(start + 100)
        if not ids:
            print(f"简中搜索 start={start} 无结果，停止扫描", flush=True)
            break
        fresh = [a for a in ids if a not in seen]
        seen.update(ids)
        scanned += len(ids)
        fetcher.ensure_items(fresh)
        for appid in fresh:
            raw_zh = clean(fetcher.item(appid).get("zh") or "")
            if raw_zh and CJK.search(raw_zh) and to_simplified(raw_zh) != raw_zh:
                residue.add(appid)
            chinese, english, reason = evaluate(fetcher.item(appid))
            if chinese:
                store[appid] = {"appId": appid, "english": english, "chinese": chinese}
            else:
                filters[reason] = filters.get(reason, 0) + 1
        print(f"简中扫描 {scanned}，商店有效 {len(store)}，合计 {len(store) + len(fallback)}",
              flush=True)
        start += 200

    # 3) 扫描支持繁中的游戏，繁体官方名转简体，只补简中通道未收录的 appid。
    store_tw = {}
    filters_tw = {}
    scanned_tw = 0
    seen_tw = set()
    start = 0
    while scanned_tw < args.max_scan_tw:
        ids = (fetcher.search_page(start, language="tchinese")
               + fetcher.search_page(start + 100, language="tchinese"))
        if not ids:
            print(f"繁中搜索 start={start} 无结果，停止扫描", flush=True)
            break
        fresh = [a for a in ids if a not in seen_tw]
        seen_tw.update(ids)
        scanned_tw += len(ids)
        fetcher.ensure_items_tw(fresh)
        for appid in fresh:
            if appid in store:
                continue  # 已有简中商店名，不动
            chinese, english, reason = evaluate_tw(fetcher.item_tw(appid))
            if chinese:
                store_tw[appid] = {"appId": appid, "english": english, "chinese": chinese}
            else:
                filters_tw[reason] = filters_tw.get(reason, 0) + 1
        print(f"繁中扫描 {scanned_tw}，繁体转换新增 {len(store_tw)}", flush=True)
        start += 200

    # 4) 合并：简中商店 > 繁体转换 > 人工补位（已收录的不重复）。
    merged = dict(store)
    # 人工条目中商店有中文名但不在搜索子集内的（如不支持简中语言的游戏），也要收录商店名。
    for appid, entry in covered.items():
        merged.setdefault(appid, {k: entry[k] for k in ("appId", "english", "chinese")})
    simplified_count = len(merged)
    for appid, entry in store_tw.items():
        merged.setdefault(appid, entry)
    for appid, entry in covered_tw.items():
        merged.setdefault(appid, {k: entry[k] for k in ("appId", "english", "chinese")})
    traditional_count = len(merged) - simplified_count
    rescued = len(residue & set(merged))
    for appid, entry in fallback.items():
        merged.setdefault(appid, entry)

    # 5) 全量通道：全部游戏分页，对未收录的查简中名、再查繁体名。
    full_zh, full_tw = {}, {}
    filters_all = {}
    scanned_all = 0
    seen_all = set()
    checked_all = 0
    if not args.skip_full:
        # 两遍：相关性排序 + 名称排序补漏（相关性分页会漂移重叠）。
        for sort in ("", "Name_ASC"):
            pages_key = "pages_all_name" if sort else "pages_all"
            scanned_this = 0
            # 预取全部搜索分页（4 线程；聚合请求率仍受每请求 delay 约束，429 退避不变）。
            block = 4000
            for block_start in range(0, args.max_scan_all, block):
                starts = [s for s in range(block_start, block_start + block, 100)
                          if str(s) not in fetcher.cache[pages_key]]
                if starts:
                    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                        list(pool.map(
                            lambda s: fetcher.search_page_all(s, save=False, sort=sort), starts))
                    fetcher.save(force=True)
                if any(not fetcher.cache[pages_key].get(str(s), [])
                       for s in range(block_start, block_start + block, 100)):
                    print(f"全量搜索分页预取到 start={block_start} 出现空页，停止预取",
                          flush=True)
                    break
                print(f"全量搜索分页已预取到 {block_start + block}", flush=True)

            start = 0
            while scanned_this < args.max_scan_all:
                ids = (fetcher.search_page_all(start, sort=sort)
                       + fetcher.search_page_all(start + 100, sort=sort))
                if not ids:
                    print(f"全量搜索 start={start} 无结果，停止扫描", flush=True)
                    break
                fresh = [a for a in ids if a not in seen_all]
                seen_all.update(ids)
                scanned_all += len(ids)
                scanned_this += len(ids)
                candidates = [a for a in fresh if a not in merged]
                checked_all += len(candidates)
                # 简/繁名并行查（繁体只对简中无效者用，多查的极少）；
                # 有效候选补英文名后复核。
                with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
                    list(pool.map(
                        lambda lang: fetcher.ensure_names(candidates, lang),
                        ["schinese", "tchinese"]))
                zh_valid, zh_invalid = [], []
                for appid in candidates:
                    chinese, _, reason = evaluate(fetcher.item(appid))
                    if chinese:
                        zh_valid.append(appid)
                    else:
                        zh_invalid.append((appid, reason))
                fetcher.ensure_english(zh_valid)
                for appid in zh_valid:
                    chinese, english, reason = evaluate(fetcher.item(appid))
                    if chinese:
                        full_zh[appid] = {"appId": appid, "english": english,
                                          "chinese": chinese}
                    else:
                        zh_invalid.append((appid, reason))
                tw_valid = []
                for appid, zh_reason in zh_invalid:
                    chinese, _, _ = evaluate_tw(fetcher.item_tw(appid))
                    if chinese:
                        tw_valid.append(appid)
                    else:
                        key = f"简:{zh_reason}"
                        filters_all[key] = filters_all.get(key, 0) + 1
                fetcher.ensure_english(tw_valid)
                for appid in tw_valid:
                    chinese, english, reason = evaluate_tw(fetcher.item_tw(appid))
                    if chinese:
                        full_tw[appid] = {"appId": appid, "english": english,
                                          "chinese": chinese}
                    else:
                        key = f"繁:{reason}"
                        filters_all[key] = filters_all.get(key, 0) + 1
                print(f"全量扫描 {scanned_all}（唯一 {len(seen_all)}），"
                      f"新增简中 {len(full_zh)}、繁体转换 {len(full_tw)}", flush=True)
                start += 200
        for appid, entry in full_zh.items():
            merged.setdefault(appid, entry)
        for appid, entry in full_tw.items():
            merged.setdefault(appid, entry)

    fetcher.save(force=True)
    entries = [merged[a] for a in sorted(merged)]

    # 6) 写出词表（一行一条，便于 diff）与差异报告。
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
        "simplifiedStoreEntries": simplified_count + len(full_zh),
        "traditionalConvertedEntries": traditional_count + len(full_tw),
        "curatedFallback": len(fallback),
        "curatedCoveredByStore": len(covered),
        "curatedCoveredByTraditional": len(covered_tw),
        "coveredExamples": [
            {"appId": a, "curated": covered[a]["curatedChinese"],
             "store": covered[a]["chinese"]}
            for a in sorted(covered)[:10]
        ],
        "coveredByTraditionalExamples": [
            {"appId": a, "curated": covered_tw[a]["curatedChinese"],
             "storeTraditionalConverted": covered_tw[a]["chinese"]}
            for a in sorted(covered_tw)[:10]
        ],
        "traditionalResidueRescued": rescued,
        "traditionalResidueTotal": len(residue),
        "scanned": scanned,
        "filters": filters,
        "scannedTraditional": scanned_tw,
        "filtersTraditional": filters_tw,
        "scannedAll": scanned_all,
        "uniqueAll": len(seen_all),
        "checkedAll": checked_all,
        "fullAddedSimplified": len(full_zh),
        "fullAddedTraditional": len(full_tw),
        "filtersAll": filters_all,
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
