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

增量模式另维护「新增未译清单」untranslated-new.json：枚举到的未收录游戏若
商店无简/繁官方中文名，记入清单（appid、英文名、发现日期、来源与排名），
累积去重；人工补译入 curated.json 或商店官方名出现后，下次增量运行自动
从清单移除。人工补译流程：对着清单逐条译名写入 curated.json 即可，
无需重新枚举。清单变化只提交、不单独发版（见 refresh-names.yml）。

带限速、重试（429/5xx 退避）与断点续跑缓存（.cache.json，中断后重跑即可）。
除繁简转换外仅用 Python 标准库；转换依赖 OpenCC（脚本侧依赖，不进 exe）：
  pip install opencc-python-reimplemented   # Apache License

用法：
  python3 tools/refresh-names/refresh_names.py [--target 10000] [--max-scan 60000]
"""

import argparse
import concurrent.futures
import datetime
import gzip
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

def write_names_table(out: Path, text: str) -> None:
    """写出词表源文件 names.json，并同步生成 gzip 压缩版 names.json.gz。

    程序嵌入的是压缩版（约 17 MB → 5 MB），源文件保留可读可审计；
    gzip 头 mtime 固定为 0，保证同内容生成同字节、无无谓 diff。
    """
    out.write_text(text, encoding="utf-8")
    gz_path = out.with_suffix(out.suffix + ".gz")
    gz_path.write_bytes(gzip.compress(text.encode("utf-8"), compresslevel=9, mtime=0))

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
# 日文汉字变体转简体（OpenCC t2s 不处理日本新字体，清洗后会残留异体字）。
_JAPANESE_KANJI = str.maketrans({
    "竜": "龙", "満": "满", "伝": "传", "弾": "弹", "囲": "围", "変": "变",
    "黒": "黑", "姫": "姬", "剣": "剑", "霊": "灵", "辺": "边", "続": "续",
    "酔": "醉", "標": "标", "鍛": "锻", "礎": "础", "楯": "盾", "枠": "框",
    "組": "组", "営": "营", "絵": "绘", "気": "气", "発": "发", "県": "县",
    "桜": "樱", "沢": "泽", "広": "广", "応": "应", "対": "对", "戦": "战",
    "単": "单", "売": "卖", "読": "读", "書": "书", "帰": "归", "実": "实",
    "将": "将", "囲": "围", "碁": "棋", "謎": "谜", "雛": "雏", "蟲": "虫",
    "魔": "魔", "島": "岛", "国": "国", "万": "万", "円": "圆", "駅": "驿",
    "関": "关", "開": "开", "閉": "闭", "間": "间", "聞": "闻", "声": "声",
    "楽": "乐", "薬": "药", "医": "医", "圧": "压", "塩": "盐", "円": "圆",
})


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
    # v1.4.1 洗残审计：商店名英文主名+中文后缀/副标题，清洗后只剩后缀或数字头。
    972660: "灵魂摆渡人告别版",
    1007400: "孤胆枪手2：传奇",
    1201240: "死神：勇敢灵魂",
    1237950: "星球大战：前线2",
    1238880: "战地：硬仗终极版",
    1295500: "战锤40000：战区",
    1354910: "微缩大陆：三维找茬",
    1423600: "蓝色反射：帝",
    1485590: "无尽地牢终极版",
    1491180: "生存角色扮演2：神庙废墟",
    1491190: "生存角色扮演3：失落时空",
    1540330: "蒙巴4：埃及珠宝",
    1611910: "战锤40000：混沌之门恶魔猎人",
    1622710: "海之号角2：失落王国的骑士",
    1663560: "经典游戏档案15：冲绳岛生活",
    1677840: "三维彩色迷宫",
    1713060: "经典游戏档案39：自由克劳迪亚4永远的羁绊",
    1729140: "雇佣受死",
    1793420: "悬浮车3077：地下赛车",
    1798010: "洛克人网络对战合集1",
    1798020: "洛克人网络对战合集2",
    1843310: "放克融合",
    1860410: "虚拟主播大师",
    1884300: "死亡微笑1与2",
    1962700: "深海迷航2：异星水域",
    2073450: "艾莉似乎在测试二维跑酷射击游戏",
    2127430: "降神八",
    2153760: "要塞4",
    2183900: "战锤40000：星际战士2",
    2186680: "战锤40000：行商浪人",
    2187230: "友谊万岁",
    2213330: "微缩大陆2：三维找茬2",
    2321180: "洗牌第2集：被神与魔同时盯上的男人",
    2330870: "陷阱大师2",
    2334040: "阴阳街终极版",
    2353320: "失业青年新生活",
    2407900: "送货机器人",
    2459490: "这宏伟的人生2",
    2486180: "心灵的阴影",
    2510130: "汽车销售店模拟器",
    2536720: "化现号",
    2564660: "前线1942：第二次世界大战的战役",
    2612700: "都市朋克2011与爱的重拳",
    2659980: "觉醒之魂",
    2674810: "龙之信条2角色编辑与保存",
    2704580: "伊甸园的守护者2",
    2766140: "群雄2",
    2793370: "新干线0号",
    2852190: "怪物猎人物语3：命运双龙",
    2880730: "与你直到世界尽头：我的病娇猫娘女友",
    2900640: "摄影冒险2",
    2932920: "迷央十丁目",
    3197190: "2025年新年模拟器",
    3236710: "益智任务：不朽版",
    3240220: "侠盗猎车手5增强版",
    3314060: "模拟人生经典合集",
    3314070: "模拟人生2经典合集",
    3357930: "待办清单783",
    3478470: "差一点就是命运之恋",
    3582440: "战争工业2",
    3595800: "新时代任侠特区：摩天楼黑白抗争",
    3636960: "暴煞狂想2",
    3650420: "六号线：在线协力异变探寻",
    3710600: "战锤40000：黑暗异端",
    3802140: "磁带妖怪2002",
    3850870: "骑士学院2",
    3914200: "交错与重叠的平行线",
    4002350: "地牢漫步4：虫毒的魔虫姬",
    4021140: "夜之安魂曲3",
    4262800: "飞行员6174：轨道生存记",
    4330520: "四号区：封锁",
    4507990: "卧龙2：凤火连天",
    4534000: "行星资源优化与货运基建技术员模拟器",
    4767480: "堕落之主2",
    4775980: "三维拼图：破碎之心",
    4830160: "现代幻想和竹岚镇的伙伴们",
    4878830: "寻猫8：奇幻植物王国",
    4903900: "寻猫9：寻宝猫咪",
    4966560: "三维灵魂画手",
    5245350: "世界史大战",
    5341350: "月见星球经典重制版",
    5404720: "日本事故物件监视协会4",
    5444590: "黎明任务5：天空众神",
    5464010: "神秘2：被遗忘的知识",
    5577720: "来自群马县的少女2",
    5667230: "2021重制版",
    5863430: "三维数独",
    5888710: "疯狂汽车高清重制版",
    623670: "萌翻牌特别版",
    990890: "桌面足球",
    1181520: "犬鸣隧道",
    1305690: "终极地牢：红",
    1333110: "嘟嘟王国",
    1478420: "波可地牢",
    1498600: "猫娘",
    1704060: "虚拟主播模拟器",
    1715370: "尼弗尔之日",
    1788750: "梅达阿比：普西尼之谜",
    1854740: "雏酱大交换：以物易物午餐",
    1902710: "奇怪的角色扮演游戏",
    3993620: "猫咪寻宝：动物园",
    4001610: "美少女游戏模拟器",
    4797970: "问答队模拟器",
    1499030: "东方辉针城",
    1924730: "漫才大赛之路",
    2052380: "三维美少女足汤",
    2195250: "足球24",
    2669320: "足球25",
    3328700: "三维密室逃脱：中国房间",
    3404940: "三维桌宠",
    3411050: "三维密室逃脱：侦探谜案",
    3612480: "三维密室逃脱：庄园",
    3821830: "三维剧本杀：焦黑的你",
    4175140: "三维密室逃脱：遗产的诅咒",
    5441150: "三维弹球：95星轨弹珠",
    # 乐高2K竞速：品牌字母 K 被清洗后剩「乐高2竞速」，人工定名去品牌。
    1451810: "乐高竞速",
}


_DAMAGED_SUFFIXES = (
    "周年纪念版", "高清重制版", "经典重制版", "经典合集", "增强版", "重制版",
    "完全版", "终极版", "豪华版", "典藏版", "传承版", "决定版", "高清版",
    "复刻版", "特别版", "标准版", "完整版", "合集", "版")


def is_damaged(chinese: str) -> bool:
    """清洗后只剩后缀/单字/数字头的洗残名（英文主名被带走）。"""
    cjk = len(CJK.findall(chinese))
    if cjk <= 1:
        return True
    if re.match(r"^\d+[\s：]", chinese):
        return True
    return any(chinese.endswith(suf) and len(CJK.findall(chinese[:-len(suf)])) <= 1
               for suf in _DAMAGED_SUFFIXES)


def clean_chinese(name: str) -> str:
    # 全角字母/数字转半角（女神异闻录６→女神异闻录6），全角冒号统一。
    name = "".join(
        chr(ord(ch) - 0xFEE0) if "\uff01" <= ch <= "\uff5e" else ch for ch in name)
    name = name.replace(":", "：").replace("!", "！").replace("?", "？")
    name = name.translate(_JAPANESE_KANJI)
    # 千分位逗号不是分隔符（战锤40,000），先去掉再清洗，避免洗成「40 000」。
    name = re.sub(r"(?<=\d),(?=\d{3}(?!\d))", "", name)
    # 3D/2D 是维度不是系列号，转中文避免洗成数字头（3D找茬→三维找茬）。
    name = re.sub(r"(?<![A-Za-z0-9])3D(?![A-Za-z0-9])", "三维", name, flags=re.I)
    name = re.sub(r"(?<![A-Za-z0-9])2D(?![A-Za-z0-9])", "二维", name, flags=re.I)
    name = _ROMAN_RE.sub(lambda m: str(_ROMAN[m.group(1)]), name)
    name = _KEEP_RE.sub(" ", name)
    name = re.sub(r"\s+", " ", name)
    # 汉字间空格多为假名/符号被删后的残留（真 三国无双→真三国无双），去掉；
    # 汉字与数字间空格保留（刀塔 2、文明 4 的既有口径）。
    name = re.sub(r"(?<=[\u4e00-\u9fff]) (?=[\u4e00-\u9fff])", "", name)
    # 英文主名带走后剩下的重复数字头（SiNKR 2 / 冰钩 2→冰钩 2）。
    name = re.sub(r"^(\d+) (?=.*[\s：]\1(?=$|[\s：]))", "", name)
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


UNTRANSLATED_DESCRIPTION = (
    "新增未译清单：每月增量刷新枚举到的未收录游戏，商店无简/繁官方中文名时"
    "记入此处（累积去重）。人工补译：逐条把译名写入 curated.json，"
    "下次增量运行会自动从本清单移除；商店官方中文名出现时同样自动移除。"
    "entries 按发现日期倒序、同日按来源排名升序（recent 为发行日期倒序排名，"
    "schinese/tchinese-subset 为对应子集相关性排名）。"
)


def _beijing_today() -> str:
    return (datetime.datetime.now(datetime.timezone.utc)
            + datetime.timedelta(hours=8)).date().isoformat()


def update_untranslated(existing: list, discovered: dict, covered_ids: set,
                        today: str):
    """合并未译清单（纯函数，便于本地验证）。

    existing: 上次清单条目 [{appId, english, firstSeen, source, rank}]；
    discovered: 本轮枚举到且无官方中文名的 {appId: {english, source, rank}}；
    covered_ids: 已入词表（人工补译或官方名出现）的 appid，须从清单移除。
    返回 (entries, added_count, removed_count)；旧条目保留首次发现日期，
    本轮未再枚举到的旧条目不删除（可能只是超出本轮扫描范围）。
    """
    entries = {}
    removed = 0
    for entry in existing:
        appid = entry["appId"]
        if appid in covered_ids:
            removed += 1
            continue
        entries[appid] = dict(entry)
    added = 0
    for appid, info in discovered.items():
        if appid in covered_ids:
            continue
        if appid in entries:
            if info.get("english"):
                entries[appid]["english"] = info["english"]
            continue
        entries[appid] = {"appId": appid, "english": info.get("english", ""),
                          "firstSeen": today, "source": info.get("source", ""),
                          "rank": info.get("rank")}
        added += 1
    ordered = sorted(
        entries.values(),
        key=lambda e: (e.get("rank") if e.get("rank") is not None else 1 << 30,
                        e["appId"]))
    # 发现日期倒序为主序（stable sort 保留同日内的排名序）。
    ordered.sort(key=lambda e: e.get("firstSeen", ""), reverse=True)
    return ordered, added, removed


def _untranslated_candidate(item: dict, english: str) -> bool:
    """无官方中文名且值得人工补译：商店查得到、是游戏、英文名无汉字。

    纯数字名（如 2048）无需汉化，不入清单；英文名本身含汉字的
    （原名已是中文）同样不入。
    """
    if item.get("success") != 1 or item.get("type") != 0:
        return False
    english = clean(english or "")
    return bool(english) and not CJK.search(english) \
        and bool(re.search(r"[A-Za-z]", english))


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
    注意枚举口径：商店搜索枚举不到测试服/增强版独立 appid/遗留版等条目，
    成人向标题也不自动收录；这类靠 curated.json 人工补录（v1.5.1 已补
    用户清单 36 条 + 成人向跳过 377 条 + Sakura/关键词搜索补漏），
    增量刷新只负责其官方名出现时的替换与新游增补。
    """
    curated = {e["appId"]: {**e, "chinese": clean_chinese(e["chinese"])}
               for e in json.loads(args.curated.read_text(encoding="utf-8"))}
    previous = {e["appId"]: e for e in json.loads(args.out.read_text(encoding="utf-8"))}
    state_path = HERE / "state.json"
    state = json.loads(state_path.read_text(encoding="utf-8"))
    merged = dict(previous)
    fetcher = Fetcher(args.cache, args.delay)
    added_zh, added_tw, replaced_curated = {}, {}, []
    discovered_untranslated = {}  # appId -> {english, source, rank}，无官方中文名者

    # 人工条目复查：补位条目若商店已有中文名，按官方优先替换。
    fetcher.ensure_items(sorted(curated))
    fetcher.ensure_items_tw(sorted(curated))
    for appid, entry in curated.items():
        chinese, english, _ = evaluate(fetcher.item(appid))
        source = "zh"
        if not chinese:
            chinese, english, _ = evaluate_tw(fetcher.item_tw(appid))
            source = "tw"
        if not chinese or (is_damaged(chinese) and appid not in CLEAN_OVERRIDES):
            # 商店名洗残（如只剩「终极版」）时人工译名优先，不被官方名覆盖。
            merged[appid] = {"appId": appid, "english": entry["english"],
                             "chinese": CLEAN_OVERRIDES.get(appid, entry["chinese"])}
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
    zh_rank = {appid: i + 1 for i, appid in enumerate(zh_ids)}
    candidates = [a for a in zh_ids if a not in merged]
    fetcher.ensure_items(candidates)
    for appid in candidates:
        chinese, english, _ = evaluate(fetcher.item(appid))
        if chinese:
            added_zh[appid] = {"appId": appid, "english": english, "chinese": chinese}
        elif _untranslated_candidate(fetcher.item(appid),
                                     fetcher.item(appid).get("en", "")):
            discovered_untranslated.setdefault(appid, {
                "english": clean(fetcher.item(appid).get("en", "")),
                "source": "schinese-subset", "rank": zh_rank[appid]})
    merged.update(added_zh)
    print(f"增量简中：子集 {len(zh_ids)}，未收录 {len(candidates)}，新增 {len(added_zh)}",
          flush=True)

    # 2) 繁体子集未收录者。
    tw_ids = _scan_search_ids(
        lambda s: fetcher.search_page(s, language="tchinese"), args.max_scan_tw)
    tw_rank = {appid: i + 1 for i, appid in enumerate(tw_ids)}
    candidates = [a for a in tw_ids if a not in merged]
    fetcher.ensure_items_tw(candidates)
    for appid in candidates:
        chinese, english, _ = evaluate_tw(fetcher.item_tw(appid))
        if chinese:
            added_tw[appid] = {"appId": appid, "english": english, "chinese": chinese}
        elif _untranslated_candidate(fetcher.item_tw(appid),
                                     fetcher.item_tw(appid).get("en", "")):
            discovered_untranslated.setdefault(appid, {
                "english": clean(fetcher.item_tw(appid).get("en", "")),
                "source": "tchinese-subset", "rank": tw_rank[appid]})
    merged.update(added_tw)
    print(f"增量繁中：子集 {len(tw_ids)}，未收录 {len(candidates)}，新增 {len(added_tw)}",
          flush=True)

    # 3) 近期新游（发行日期倒序）：补既不支持简/繁但商店挂中文名的新游。
    recent_ids = _scan_search_ids(
        lambda s: fetcher.search_page_all(s, sort="Released_DESC"), args.max_scan_all)
    recent_rank = {appid: i + 1 for i, appid in enumerate(recent_ids)}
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
    # 近期新游中仍无官方中文名者入未译清单（补英文名供人工补译）；
    # recent 来源的发行日期排名最能反映新旧，覆盖子集来源的记录。
    still_untranslated = [a for a in candidates if a not in merged]
    fetcher.ensure_english(still_untranslated)
    for appid in still_untranslated:
        english = (fetcher.item(appid).get("en")
                   or fetcher.item_tw(appid).get("en") or "")
        if _untranslated_candidate(fetcher.item(appid), english):
            discovered_untranslated[appid] = {
                "english": clean(english), "source": "recent",
                "rank": recent_rank[appid]}
    print(f"增量新游：近期 {len(recent_ids)}，未收录 {len(candidates)}，"
          f"新增简中 {len(recent_zh)}、繁体转换 {len(recent_tw)}", flush=True)

    # 未译清单合并：累积去重；已入词表（人工补译/官方名出现）者自动移除。
    existing_untranslated = []
    if args.untranslated.exists():
        existing_untranslated = json.loads(
            args.untranslated.read_text(encoding="utf-8")).get("entries", [])
    untranslated_entries, untranslated_added, untranslated_removed = \
        update_untranslated(existing_untranslated, discovered_untranslated,
                            set(merged), _beijing_today())
    args.untranslated.write_text(
        json.dumps({"description": UNTRANSLATED_DESCRIPTION,
                    "entries": untranslated_entries},
                   ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"未译清单：本轮新发现 {untranslated_added}，自动移除 "
          f"{untranslated_removed}，现存 {len(untranslated_entries)}", flush=True)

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
    write_names_table(args.out, "\n".join(lines) + "\n")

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
        "untranslatedAdded": untranslated_added,
        "untranslatedRemoved": untranslated_removed,
        "untranslatedTotal": len(untranslated_entries),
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
    parser.add_argument("--untranslated", type=Path,
                        default=HERE / "untranslated-new.json",
                        help="新增未译清单路径（增量模式维护；验证时可指向临时文件）")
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
    for entry in merged.values():
        entry["chinese"] = CLEAN_OVERRIDES.get(
            entry["appId"], clean_chinese(entry["chinese"]))
    entries = [merged[a] for a in sorted(merged)]

    # 6) 写出词表（一行一条，便于 diff）与差异报告。
    lines = ["["]
    for i, entry in enumerate(entries):
        comma = "," if i < len(entries) - 1 else ""
        lines.append("  " + json.dumps(entry, ensure_ascii=False) + comma)
    lines.append("]")
    write_names_table(args.out, "\n".join(lines) + "\n")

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
