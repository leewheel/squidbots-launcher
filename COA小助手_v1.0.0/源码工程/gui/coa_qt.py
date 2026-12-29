#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""coa_qt.py —— COA小助手桌面端（PySide6 深色界面）。

界面结构：
  - 顶部品牌栏 + 导航（循环管理 / 选项设置 / 参数监控 / 使用帮助）+ 连接状态 + 启停按钮
  - 循环管理：上方“我的循环”可编辑；下方“共享循环”含内置脚本与服务器共享循环
  - 选项设置：客户端目录、插件部署、共享服务器、按键间隔/按住时长、启停/暂停热键、脱战停止
  - 参数监控：连接/探针、实时 GameParams 卡片、任意参数查询、运行日志
  - 全局启停热键（默认 F9）、暂停热键（默认 F10）

运行：python -I build/gui/coa_qt.py
自检：python -I build/gui/coa_qt.py --selftest [--shot-dir DIR]
"""
import base64
import copy
import ctypes
import hashlib
import json
import os
import queue
import re
import shutil
import sys
import threading
import time

from PySide6.QtCore import QByteArray, QPoint, QRect, QRectF, QSize, Qt, QTimer, QUrl
from PySide6.QtGui import (
    QColor, QDesktopServices, QFont, QFontDatabase, QFontMetrics, QGuiApplication,
    QIcon, QPainter, QPalette, QPixmap,
)
from PySide6.QtSvg import QSvgRenderer
from PySide6.QtWidgets import (
    QAbstractButton, QAbstractItemView, QApplication, QButtonGroup, QCheckBox, QComboBox, QDialog,
    QFileDialog, QFrame, QGridLayout, QHBoxLayout, QHeaderView, QLabel, QLineEdit,
    QCompleter, QListWidget, QListWidgetItem, QMessageBox, QPlainTextEdit, QPushButton,
    QScrollArea, QSizePolicy, QSplitter, QStackedWidget, QTabWidget, QTableWidget,
    QTableWidgetItem, QTextBrowser, QVBoxLayout, QWidget,
)

APP_VERSION = "1.0.0"


def _is_frozen():
    return bool(getattr(sys, "frozen", False))


def _resolve_dirs():
    """返回 (只读资源目录, 可写工作目录)。

    源码运行：都在 build/；PyInstaller 打包后：资源在 _MEIPASS，工作目录在 exe 同级
    （不可写时退回 %LOCALAPPDATA%\\COA 小助手）。
    """
    if _is_frozen():
        res_dir = getattr(sys, "_MEIPASS", os.path.dirname(os.path.abspath(sys.executable)))
        exe_dir = os.path.dirname(os.path.abspath(sys.executable))
        work_dir = exe_dir
        try:
            probe = os.path.join(exe_dir, ".write_test")
            with open(probe, "w") as f:
                f.write("ok")
            os.remove(probe)
        except Exception:
            work_dir = os.path.join(
                os.environ.get("LOCALAPPDATA") or os.path.expanduser("~"), "COA 小助手")
        os.makedirs(work_dir, exist_ok=True)
        return res_dir, work_dir
    here = os.path.dirname(os.path.abspath(__file__))
    build_dir = os.path.dirname(here)
    return build_dir, build_dir


RES_DIR, WORK_DIR = _resolve_dirs()
_SRC_BUILD_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(_SRC_BUILD_DIR, "engine"))

DATA_DIR = os.path.join(WORK_DIR, "data")
os.makedirs(DATA_DIR, exist_ok=True)
os.environ["COA_ASSISTANT_DATA_DIR"] = DATA_DIR

import coa_engine as E  # noqa

KEYSET_PATH = os.path.join(DATA_DIR, "keyset_coa.json")
MY_CYCLES_DIR = os.path.join(DATA_DIR, "my_cycles")
BUILTIN_CYCLES_DIR = os.path.join(DATA_DIR, "rotations_coa")
SHARED_CYCLES_DIR = os.path.join(DATA_DIR, "shared_cycles")
SHARED_META_PATH = os.path.join(DATA_DIR, "shared_cycles_meta.json")
SHARED_ADDED_PATH = os.path.join(DATA_DIR, "shared_added.json")
CONFIG_PATH = os.path.join(DATA_DIR, "gui_config.json")
ADDON_SRC = os.path.join(WORK_DIR, "addon", "CoAAssistant")
ICON_PATH = os.path.join(RES_DIR, "gui", "app.ico")
CLASS_ICON_DIR = os.path.join(RES_DIR, "gui", "class_icons")
THEME_DIR = os.path.join(RES_DIR, "gui", "theme")
THEME_FONT_FILE = os.path.join(THEME_DIR, "ZYHei.ttf")
THEME_FONT_FAMILY = "ZYHei_FRIZQT"
LOGO_PATH = os.path.join(THEME_DIR, "logo_coa.png")
_THEME_FONT_LOADED = False


def load_theme_font(app=None):
    """加载客户端官方中文字体（ZYHei）并设为应用默认字体；字体缺失时回退系统字体。"""
    global _THEME_FONT_LOADED
    a = app if app is not None else QApplication.instance()
    if not _THEME_FONT_LOADED and os.path.isfile(THEME_FONT_FILE):
        try:
            fid = QFontDatabase.addApplicationFont(THEME_FONT_FILE)
            if fid >= 0 and QFontDatabase.applicationFontFamilies(fid):
                _THEME_FONT_LOADED = True
        except Exception:
            pass
    if a is not None:
        try:
            a.setFont(QFont(THEME_FONT_FAMILY, 10))
        except Exception:
            pass
    return THEME_FONT_FAMILY


def ensure_workspace():
    """首次运行（尤其打包版）：把只读资源复制到可写工作目录。"""
    if os.path.normcase(RES_DIR) == os.path.normcase(WORK_DIR):
        return
    src_data = os.path.join(RES_DIR, "data")
    for name in ("keyset_coa.json", "spell_names_coa.json"):
        s = os.path.join(src_data, name)
        d = os.path.join(DATA_DIR, name)
        if os.path.isfile(s) and not os.path.exists(d):
            try:
                shutil.copyfile(s, d)
            except Exception:
                pass
    src_rot = os.path.join(src_data, "rotations_coa")
    dst_rot = os.path.join(DATA_DIR, "rotations_coa")
    if os.path.isdir(src_rot) and not os.path.isdir(dst_rot):
        try:
            shutil.copytree(src_rot, dst_rot)
        except Exception:
            pass
    src_addon = os.path.join(RES_DIR, "addon", "CoAAssistant")
    if os.path.isdir(src_addon) and not os.path.isdir(ADDON_SRC):
        try:
            shutil.copytree(src_addon, ADDON_SRC)
        except Exception:
            pass
    # 升级时同步插件代码文件（保留用户已改写的 CoAKeyData.lua）
    if os.path.isdir(src_addon) and os.path.isdir(ADDON_SRC):
        try:
            for fn in os.listdir(src_addon):
                sp = os.path.join(src_addon, fn)
                if not os.path.isfile(sp):
                    continue
                dp = os.path.join(ADDON_SRC, fn)
                if fn.lower() == "coakeydata.lua" and os.path.isfile(dp):
                    continue
                try:
                    if not os.path.isfile(dp) or open(sp, "rb").read() != open(dp, "rb").read():
                        shutil.copyfile(sp, dp)
                except Exception:
                    pass
        except Exception:
            pass


CLASS_COLORS = {
    "BARBARIAN": "#E07B4A", "WITCHDOCTOR": "#F500FF", "FELSWORN": "#75FA00",
    "WITCHHUNTER": "#8A6BFF", "STORMBRINGER": "#007DED", "KNIGHTOFXOROTH": "#FC4A4A",
    "GUARDIAN": "#C7BFA9", "TEMPLAR": "#FFF0A0", "BLOODMAGE": "#D62828",
    "RANGER": "#BFF06B", "CHRONOMANCER": "#FFED4A", "NECROMANCER": "#45DB9C",
    "PYROMANCER": "#FF6112", "CULTIST": "#B26BFF", "STARCALLER": "#8FFFFF",
    "SUNCLERIC": "#FFB340", "TINKER": "#D9D9D9", "VENOMANCER": "#8FCB2E",
    "REAPER": "#22C9A0", "PRIMALIST": "#E38C59", "RUNEMASTER": "#40C7EB",
}

DEFAULT_CONFIG = {
    "client_dir": E.DEFAULT_CLIENT_DIR,
    "interval_ms": 100,
    "hold_ms": 60,
    "toggle_key": "F9",       # 连发键（开始/停止，旧配置兼容）
    "single_key": "F8",       # 单发键（按一次执行一步）
    "stop_key": "F11",        # 中止键（连发模式 3）
    "pause_key": "F10",       # 插入技能暂停键（可用 ; , | 分隔多个，最多 5 个）
    "pause_time": 5,          # 插入暂停秒数（0 = 再次按下恢复）
    "press_mode": 2,          # 1 按住连发键 / 2 连发键开始停止 / 3 连发键开始+中止键停止
    "start_key": "",          # 启动热键（可选）
    "background_mode": False, # PostMessage 后台按键（失焦也能发键）
    "stop_out_of_combat": True,
    "active_class": "BARBARIAN",
    "active_cycle": "",
    "cycle_keys": {},         # 每循环独立触发键 {"WARRIOR/循环名": {"single": "...", "burst": "..."}}
    "my_cycles_seeded": False,
    "author_name": "",
    "share_server_url": "",
    "share_server_token": "",
}

MONITOR_PARAMS = [
    ("0326", "自身血量%"), ("0346", "主能量%"), ("0463", "主能量值"),
    ("4726", "法力%"), ("4746", "能量%"), ("4766", "符文能量%"),
    ("0611", "姿态/形态"), ("0621", "战斗中"), ("0661", "移动中"),
    ("2011", "目标存在"), ("2021", "目标是友方"), ("2031", "正在攻击目标"),
    ("2426", "目标血量%"), ("2861", "目标距离"), ("3211", "近战范围"),
    ("2551", "近战敌人数"), ("4846", "目标施法剩余"), ("1033", "最近施放法术ID"),
    ("1056", "最近法术已过秒"), ("4011", "焦点存在"),
]


PARAM_CATALOG = [
    ("自身", "0111", "职业 ID-1"), ("自身", "0121", "天赋（最高天赋树）"), ("自身", "0164", "插件运行时间"),
    ("自身", "0326", "自身血量 %"), ("自身", "0433", "自身血量（绝对值）"), ("自身", "0346", "自身主能量 %"),
    ("自身", "0463", "自身主能量值"), ("自身", "0366", "副能量 %"), ("自身", "0533", "副能量值"),
    ("自身", "3221", "能量类型 0法力/1怒气/2集中/3能量/6符文"), ("自身", "4726", "法力 %（COA）"), ("自身", "4746", "能量 %（COA）"),
    ("自身", "4766", "符文能量 %（COA）"), ("自身", "4826", "公共GCD剩余秒（COA）"), ("自身", "0611", "姿态 / 形态"),
    ("自身", "0621", "在战斗中"), ("自身", "0657", "战斗已持续秒"), ("自身", "0661", "在移动中"),
    ("自身", "0711", "在队伍中"), ("自身", "0721", "在团队中"), ("自身", "0833", "正在施放的法术 ID"),
    ("自身", "0856", "当前施法已耗时"), ("自身", "0865", "当前施法剩余时间"), ("自身", "0933", "刚刚施放的法术 ID"),
    ("自身", "0941", "刚刚施法是否成功"), ("自身", "0966", "刚刚施法已过秒"), ("自身", "1033", "最近成功法术 ID"),
    ("自身", "1056", "最近成功法术已过秒"), ("自身", "1065", "最近失败法术已过秒"), ("自身", "1333", "最近失败法术名称码"),
    ("自身", "1363", "最近失败原因名称码"), ("自身", "1433", "最近成功法术名称码"), ("自身", "1441", "副手是盾牌"),
    ("自身", "1566", "COA定时器"), ("自身", "1611", "治疗范围人数"), ("自身", "1621", "低于 90% 占比"),
    ("自身", "1631", "低于 80% 占比"), ("自身", "1641", "低于 60% 占比"), ("自身", "1651", "低于 40% 占比"),
    ("自身", "1111", "宠物存在"), ("自身", "1136", "宠物血量 %"), ("自身", "1141", "宠物能量 %"), ("自身", "0511", "符文/资源 1（鲜血）"), ("自身", "0521", "符文/资源 2（冰霜）"),
    ("自身", "0531", "符文/资源 3（邪恶）"), ("自身", "0541", "符文/资源 4（死亡）"), ("自身", "0551", "主手附魔剩余秒"),
    ("自身", "0561", "副手附魔剩余秒"),
    ("自身", "0731", "最低血量队友序号"), ("自身", "0741", "最低血量队友血量"),
    ("自身", "0751", "坦克队友序号"), ("自身", "0761", "坦克队友血量"), ("自身", "1151", "最低血量团员序号"),
    ("自身", "1161", "最低血量团员血量"), ("自身", "1251", "坦克团员序号"), ("自身", "1261", "坦克团员血量"),
    ("自身", "6022", "刚脱战标记 0x6363"), ("自身", "6061", "队伍/团队人数"), ("自身", "6111", "自身近战暴击 %"),
    ("自身", "6121", "自身法术暴击 %"), ("自身", "6131", "自身移动速度 %"), ("自身", "6222", "自身攻击强度"),
    ("自身", "6242", "自身法术强度"), ("自身", "6262", "自身护甲"), ("自身", "3263", "自身最大血量"),
    ("目标", "2011", "目标存在"), ("目标", "2021", "目标是友方"),
    ("目标", "2031", "正在攻击目标"), ("目标", "2041", "自动射击中"), ("目标", "2115", "自动射击已过秒"),
    ("目标", "2125", "主手攻击已过秒"), ("目标", "2135", "副手攻击已过秒"), ("目标", "2145", "闪避已过秒"),
    ("目标", "2155", "招架已过秒"), ("目标", "2165", "格挡已过秒"), ("目标", "2235", "主手攻击剩余秒"),
    ("目标", "2245", "副手攻击剩余秒"), ("目标", "2262", "近战攻击强度比"), ("目标", "2211", "目标职业 ID"),
    ("目标", "2221", "目标类型"), ("目标", "2333", "目标 ID（NPC entry）"), ("目标", "2341", "目标等级"),
    ("目标", "2351", "目标职责 1坦/2治疗/3输出"), ("目标", "2426", "目标血量 %"), ("目标", "2464", "目标当前血量"),
    ("目标", "2544", "目标最大血量"), ("目标", "2551", "近战敌人数"), ("目标", "2561", "远程敌人数"),
    ("目标", "2626", "目标能量 %"), ("目标", "2664", "目标能量值"), ("目标", "2711", "对目标连击点"),
    ("目标", "2721", "目标是 BOSS"), ("目标", "2746", "目标预计死亡秒"), ("目标", "2811", "目标在队伍"),
    ("目标", "2821", "目标在团队"), ("目标", "2831", "目标是玩家"), ("目标", "2841", "目标是自己"),
    ("目标", "2851", "目标小队序号"), ("目标", "2861", "目标距离"), ("目标", "3211", "目标在近战范围内 1/0"), ("目标", "3231", "目标在冲锋/拦截范围内 1/0"),
    ("目标", "4846", "目标施法剩余时间"), ("目标", "6141", "目标精英/稀有等级 0普通/1精英/2稀有精英/3首领"),
    ("目标", "6151", "目标正在施法 1/0"), ("目标", "2911", "目标的目标类型"),
    ("目标", "2936", "目标的目标血量 %"), ("目标", "2963", "目标施法 ID"), ("目标", "3044", "目标施法名称码"),
    ("目标", "3066", "目标施法已耗时"), ("目标", "3144", "目标的目标施法名称码"), ("目标", "3166", "目标的目标施法已耗时"),
    ("目标", "1733", "目标的目标施法 ID"), ("焦点", "4011", "焦点存在"), ("焦点", "4021", "焦点是友方"),
    ("焦点", "4031", "焦点职业 ID"), ("焦点", "4126", "焦点血量 %"), ("焦点", "4164", "焦点当前血量"),
    ("焦点", "4226", "焦点能量 %"), ("焦点", "4264", "焦点能量值"), ("焦点", "4311", "焦点在队伍"),
    ("焦点", "4321", "焦点在团队"), ("焦点", "4331", "焦点是玩家"), ("焦点", "4341", "焦点是自己"),
    ("焦点", "4351", "焦点的目标类型"), ("焦点", "4361", "焦点距离"), ("焦点", "4426", "焦点的目标血量 %"),
    ("焦点", "4453", "焦点施法 ID"), ("焦点", "4544", "焦点施法名称码"), ("焦点", "4555", "焦点施法已耗时"), ("焦点", "4566", "焦点施法剩余时间"),
    ("焦点", "4644", "焦点的目标施法名称码"), ("焦点", "4666", "焦点的目标施法已耗时"), ("焦点", "4866", "焦点目标施法剩余时间"), ("焦点", "1863", "焦点 ID（NPC entry）"),
    ("自定义", "1244", "自定义参数 1"), ("自定义", "1462", "自定义参数 2"), ("自定义", "1661", "自定义参数 3"),
    ("自定义", "1761", "自定义参数 4"), ("自定义", "1811", "自定义参数 5"), ("自定义", "1821", "自定义参数 6"),
    ("自定义", "1831", "自定义参数 7"), ("自定义", "1911", "自定义参数 8"), ("自定义", "1921", "自定义参数 9"),
    ("自定义", "1931", "自定义参数 10"), ("自定义", "1941", "自定义参数 11"), ("自定义", "1951", "自定义参数 12"),
    ("自定义", "1961", "自定义参数 13"), ("自定义", "1511", "自定义参数 14"), ("自定义", "1521", "自定义参数 15"),
    ("自定义", "1531", "自定义参数 16"), ("自定义", "1541", "自定义参数 17"), ("自定义", "2361", "自定义参数 18"),
    ("自定义", "1741", "自定义参数 19"), ("自定义", "2051", "自定义参数 20"), ("自定义", "2061", "自定义参数 21"),
]

HELP_TEXT = """COA小助手 · 简明使用说明
================================================

【第一次用：三步上手】
  1. 打开「选项设置」→ 确认“客户端目录”→ 点「部署插件」。
  2. 进游戏登录角色，在聊天框输入一次 /reload（插件自动读取状态、建宏、绑定键位）。
  3. 回到本程序：「参数监控」点「连接 / 探针」→「循环管理」选职业和循环 →「启用循环」→ 按 F9 或点右上角「启动循环」。

【界面一览】
  · 循环管理：上方“我的循环”可编辑；下方“共享循环”区含内置脚本与服务器共享循环。
  · 选项设置：客户端目录、插件部署、共享服务器、连发模式、热键、脱战停止。
  · 参数监控：连接状态、实时参数、全部参数查询、运行日志。
  · 使用帮助：本页。

【循环管理】
  · 开始输出：选中循环 →「启用循环」→ F9 开始/停止（F8 单发一步，F10 暂停，F11 中止）。
  · 编辑循环：选“我的循环”→「编辑」；内置脚本可直接使用，点「编辑」会另存为我的循环。
  · 编辑条件：点「常用条件」直接选或输入搜索（如“近战”“目标血量”“冷却”），也可从「添加表达式…」选全部表达式/参数。
    条件优先级：且(&) 高于 或(|)；要写 C 且（A 或 B）请写 C&(A|B)。
  · 导入/导出：「导入循环…」导入 .INI；「导出循环…」导出 .INI。
  · 共享循环：「发布到服务器…」把我的循环发布到共享服务器（不含键位）；可选择公开源码（其他玩家可编辑）或不公开源码（加密只读，其他玩家只能使用，不能编辑/复制/导出）。
    共享列表保存在服务器：「选项设置 → 共享服务器」填写地址后点刷新；内置脚本与服务器公开/私有循环都显示在下方共享循环区。
  · 双击共享循环：弹窗显示循环简介并提示是否添加到「我的循环」；添加过的循环在「状态」列显示“● 已添加”。
    内置/公开源码添加为可编辑副本；未公开源码添加为加密只读副本（可启用/设置键位/勾选步骤，不能编辑/复制/导出）。
  · 键位：双击“我的循环”打开键位设置（共享循环双击是查看简介）；「自动匹配键位」自动读取并补齐安全键位，改完在游戏内 /reload 生效。

【监控条件】
  · 条件分两类：技能/光环/物品表达式（技能可用、冷却、层数、Buff/Debuff 剩余等）和参数 Param[编号]（自身/目标/焦点共 155 项）。
  · 参数按自身/目标/焦点/自定义分类；常用项已放在「常用条件」里，参数下拉支持输入搜索编号或名称。
  · 插件只读取游戏状态（GameParams）并发送真实按键，不注入 DLL、不修改游戏内存。

【常见问题】
  · 连接失败/按键没反应：确认游戏已进世界并加载 CoAAssistant；看「参数监控」运行日志；权限不一致时右键 exe「以管理员身份运行」。
  · 改了键位/插件不生效：在游戏内输入 /reload。
  · 共享循环不能编辑：未公开源码的循环只读（添加后也是加密只读副本）；需要修改请联系原作者公开源码。
  · 诊断命令：/coa（/coa rebind 重绑键位，/coa param 0326 查看参数）。
"""


# --------------------------------------------------------------------------- #
# 数据与配置工具（与 Tk 版保持一致）
# --------------------------------------------------------------------------- #
def load_config():
    cfg = dict(DEFAULT_CONFIG)
    if os.path.isfile(CONFIG_PATH):
        try:
            with open(CONFIG_PATH, encoding="utf-8") as f:
                cfg.update(json.load(f))
        except Exception:
            pass
    return cfg


def save_config(cfg):
    try:
        with open(CONFIG_PATH, "w", encoding="utf-8") as f:
            json.dump(cfg, f, ensure_ascii=False, indent=2)
    except Exception:
        pass


def resolve_gui_client_dir(cfg):
    """优先使用运行中的 Ascension.exe 所在客户端目录，避免配置指向另一份客户端。"""
    pref = (cfg or {}).get("client_dir") or E.DEFAULT_CLIENT_DIR
    try:
        return E.detect_running_client_dir(prefer=pref) or pref
    except Exception:
        return pref


def ensure_my_cycles():
    """内置脚本固定在共享循环区（rotations_coa）；清理旧版复制进 my_cycles 的未修改内置副本。"""
    try:
        os.makedirs(MY_CYCLES_DIR, exist_ok=True)
        if os.path.isdir(BUILTIN_CYCLES_DIR):
            for cn in os.listdir(MY_CYCLES_DIR):
                d = os.path.join(MY_CYCLES_DIR, cn)
                if not os.path.isdir(d):
                    continue
                for fn in os.listdir(d):
                    p = os.path.join(d, fn)
                    if fn.upper().endswith(".INI") and _is_builtin_cycle(p):
                        try:
                            os.remove(p)
                        except Exception:
                            pass
        marker = os.path.join(MY_CYCLES_DIR, ".seeded")
        if os.path.isfile(marker):
            os.remove(marker)
    except Exception:
        pass


def _sha256_text(text):
    return hashlib.sha256(str(text or "").encode("utf-8")).hexdigest()


def _load_shared_meta():
    try:
        with open(SHARED_META_PATH, encoding="utf-8") as f:
            data = json.load(f)
    except Exception:
        data = {}
    if not isinstance(data, dict):
        data = {}
    if not isinstance(data.get("cycles"), dict):
        data["cycles"] = {}
    data.setdefault("version", 1)
    return data


def _save_shared_meta(meta):
    try:
        os.makedirs(os.path.dirname(SHARED_META_PATH) or ".", exist_ok=True)
        tmp = SHARED_META_PATH + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(meta, f, ensure_ascii=False, indent=1)
        os.replace(tmp, SHARED_META_PATH)
        return True
    except Exception:
        return False


def _write_shared_file(cn, filename, text):
    d = os.path.join(SHARED_CYCLES_DIR, cn)
    os.makedirs(d, exist_ok=True)
    path = os.path.join(d, filename)
    with open(path, "wb") as f:
        f.write(str(text).encode("gb18030", "replace"))
    return path


def _write_shared_bytes(cn, filename, raw):
    d = os.path.join(SHARED_CYCLES_DIR, cn)
    os.makedirs(d, exist_ok=True)
    path = os.path.join(d, filename)
    with open(path, "wb") as f:
        f.write(raw)
    return path


def _ensure_shared_file(entry):
    """保证服务器共享循环的本地缓存存在且未被篡改；私有循环以加密二进制落盘。"""
    cn = str(entry.get("class_cn") or "").strip()
    name = str(entry.get("name") or "").strip()
    fname = str(entry.get("file") or (safe_filename(name) + (".coacyc" if not entry.get("source_public") else ".INI")))
    if not cn or not fname:
        return None, None
    path = os.path.join(SHARED_CYCLES_DIR, cn, fname)
    private = bool(entry.get("private")) or not bool(entry.get("source_public"))
    if private:
        sealed_b64 = str(entry.get("sealed") or "")
        want_sha = str(entry.get("sha256") or "").strip()
        if not sealed_b64:
            return None, None
        try:
            raw = base64.b64decode(sealed_b64.encode("ascii"), validate=True)
        except Exception:
            return None, None
        if want_sha and hashlib.sha256(raw).hexdigest() != want_sha:
            return None, None
        try:
            E.open_sealed_bytes(raw)
        except Exception:
            return None, None
        need_write = not os.path.isfile(path)
        if not need_write:
            try:
                need_write = open(path, "rb").read() != raw
            except Exception:
                need_write = True
        if need_write:
            try:
                _write_shared_bytes(cn, fname, raw)
            except Exception:
                return None, None
        return path, entry
    content = str(entry.get("content") or "")
    if not content:
        return None, None
    need_write = not os.path.isfile(path)
    if not need_write:
        try:
            cur_raw = open(path, "rb").read()
        except Exception:
            cur_raw = b""
        try:
            cur_text = cur_raw.decode("gb18030")
        except Exception:
            cur_text = ""
        if cur_text != content or _sha256_text(cur_text) != str(entry.get("sha256") or ""):
            need_write = True
    if need_write:
        try:
            _write_shared_file(cn, fname, content)
        except Exception:
            return None, None
    return path, entry


# --------------------------------------------------------------------------- #
# 共享循环“已添加”记录：把共享/内置循环加入“我的循环”后，在共享列表打标识
# --------------------------------------------------------------------------- #
def _load_added_meta():
    try:
        with open(SHARED_ADDED_PATH, encoding="utf-8") as f:
            data = json.load(f)
    except Exception:
        data = {}
    if not isinstance(data, dict):
        data = {}
    if not isinstance(data.get("items"), dict):
        data["items"] = {}
    data.setdefault("version", 1)
    return data


def _save_added_meta(meta):
    try:
        os.makedirs(os.path.dirname(SHARED_ADDED_PATH) or ".", exist_ok=True)
        tmp = SHARED_ADDED_PATH + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(meta, f, ensure_ascii=False, indent=1)
        os.replace(tmp, SHARED_ADDED_PATH)
        return True
    except Exception:
        return False


def _data_relpath(path):
    try:
        rel = os.path.relpath(os.path.abspath(path), os.path.abspath(DATA_DIR))
        return rel.replace("\\", "/")
    except Exception:
        return os.path.abspath(path).replace("\\", "/")


def _added_local_path(entry):
    rel = str((entry or {}).get("local_file") or "")
    if not rel:
        return ""
    if os.path.isabs(rel):
        return rel
    return os.path.join(DATA_DIR, *rel.split("/"))


def _shared_source_key(cn, meta):
    src = (meta or {}).get("source") or ""
    if src == "builtin":
        path = os.path.abspath((meta or {}).get("path") or "")
        base = os.path.abspath(BUILTIN_CYCLES_DIR)
        if path.startswith(base + os.sep):
            ident = os.path.relpath(path, base).replace("\\", "/")
        else:
            ident = str(meta.get("file") or meta.get("name") or "")
        return "%s|builtin|%s" % (cn, ident)
    if src == "shared":
        ident = str(meta.get("server_id") or meta.get("share_id") or meta.get("name") or "")
        return "%s|shared|%s" % (cn, ident)
    return "%s|%s|%s" % (cn, src, meta.get("name") or "")


def added_info_for_shared(cn, meta):
    """返回共享/内置循环的“已添加”记录；本地副本不存在时返回 None 并清理失效记录。"""
    key = _shared_source_key(cn, meta)
    data = _load_added_meta()
    ent = data.get("items", {}).get(key)
    if not isinstance(ent, dict):
        return None
    lp = _added_local_path(ent)
    if not lp or not os.path.isfile(lp):
        data["items"].pop(key, None)
        _save_added_meta(data)
        return None
    out = dict(ent)
    out["local_path"] = lp
    return out


def is_shared_added(cn, meta):
    return added_info_for_shared(cn, meta) is not None


def _register_added_shared(cn, meta, local_name, local_path, readonly=False):
    key = _shared_source_key(cn, meta)
    data = _load_added_meta()
    data["items"][key] = {
        "class_cn": str(cn or ""),
        "source": (meta or {}).get("source") or "",
        "source_id": key.split("|", 2)[-1],
        "shared_name": (meta or {}).get("name") or "",
        "author": (meta or {}).get("author") or "",
        "source_public": bool((meta or {}).get("source_public")),
        "shared_desc": (meta or {}).get("desc") or "",
        "local_name": str(local_name or ""),
        "local_file": _data_relpath(local_path),
        "readonly": bool(readonly),
        "added_at": time.strftime("%Y-%m-%d %H:%M:%S"),
    }
    _save_added_meta(data)
    return key


def _added_entry_by_local_path(path):
    ap = os.path.abspath(path)
    rel = _data_relpath(path)
    data = _load_added_meta()
    for key, ent in data.get("items", {}).items():
        if not isinstance(ent, dict):
            continue
        if str(ent.get("local_file") or "") == rel or _added_local_path(ent) == ap:
            out = dict(ent)
            out["key"] = key
            return out
    return None


def _update_added_local(old_path, new_path, new_name):
    """我的循环改名/另存后，同步“已添加”记录指向的新文件。"""
    data = _load_added_meta()
    old_rel = _data_relpath(old_path)
    old_ap = os.path.abspath(old_path)
    new_rel = _data_relpath(new_path)
    changed = False
    for ent in data.get("items", {}).values():
        if not isinstance(ent, dict):
            continue
        if str(ent.get("local_file") or "") == old_rel or _added_local_path(ent) == old_ap:
            ent["local_file"] = new_rel
            ent["local_name"] = str(new_name or ent.get("local_name") or "")
            changed = True
    if changed:
        _save_added_meta(data)


def _remove_added_local(path):
    """删除我的循环副本后清理“已添加”记录（共享列表标识随之消失）。"""
    data = _load_added_meta()
    rel = _data_relpath(path)
    ap = os.path.abspath(path)
    removed = False
    for key, ent in list(data.get("items", {}).items()):
        if not isinstance(ent, dict):
            continue
        if str(ent.get("local_file") or "") == rel or _added_local_path(ent) == ap:
            data["items"].pop(key, None)
            removed = True
    if removed:
        _save_added_meta(data)


def add_shared_cycle_to_mine(meta, cn):
    """把共享循环区（内置脚本 / 服务器共享）的一条循环添加进“我的循环”。

    内置与公开源码：写入明文 INI 副本（可编辑）；
    未公开源码：写入 COAS1 加密只读副本（不可编辑/复制/导出），源码仍不公开。
    返回 {ok, name, path, readonly, existed}。
    """
    if not meta or meta.get("source") not in ("builtin", "shared"):
        raise ValueError("只能添加共享循环区中的循环")
    cn = str(cn or "").strip()
    if not cn:
        raise ValueError("缺少职业")
    info = added_info_for_shared(cn, meta)
    if info and os.path.isfile(info.get("local_path") or ""):
        return {"ok": True, "name": info.get("local_name") or meta.get("name"),
                "path": info["local_path"], "readonly": bool(info.get("readonly")),
                "existed": True}
    name = _unique_cycle_name(cn, meta.get("name") or "共享循环", "我的")
    outdir = os.path.join(MY_CYCLES_DIR, cn)
    os.makedirs(outdir, exist_ok=True)
    txt = E.read_text(meta["path"])
    if name != meta.get("name"):
        txt = _rename_cycle_main(txt, name)
    readonly = bool(meta.get("readonly")) or (
        meta.get("source") == "shared" and not meta.get("source_public"))
    if readonly:
        outpath = os.path.join(outdir, safe_filename(name) + ".coacyc")
        with open(outpath, "wb") as f:
            f.write(E.seal_bytes(txt.encode("utf-8")))
    else:
        outpath = os.path.join(outdir, safe_filename(name) + ".INI")
        with open(outpath, "wb") as f:
            f.write(txt.encode("gb18030", "replace"))
    _register_added_shared(cn, meta, name, outpath, readonly=readonly)
    return {"ok": True, "name": name, "path": outpath, "readonly": readonly, "existed": False}


def _is_builtin_cycle(path):
    try:
        cn = os.path.basename(os.path.dirname(path))
        fn = os.path.basename(path)
        bp = os.path.join(BUILTIN_CYCLES_DIR, cn, fn)
        if not os.path.isfile(bp):
            return False
        return open(bp, "rb").read() == open(path, "rb").read()
    except Exception:
        return False


def cycle_meta(path, source=None, shared_entry=None):
    try:
        text = E.read_text(path)
        ini = E.parse_ini_sections(text)
        special = ("MACROS", "IDMAP-USER", "IDMAP", "IDMAP2", "IDMAP-USER2")
        names = [s for s in ini if s not in special]
        name = names[0] if names else os.path.splitext(os.path.basename(path))[0]
        desc = ""
        for k, v in ini.get(name, []):
            if k.lower() == "desc":
                desc = v.strip()
                break
        mtime = time.strftime("%Y-%m-%d %H:%M", time.localtime(os.path.getmtime(path)))
        meta = {"name": name, "desc": desc, "mtime": mtime,
                "file": os.path.basename(path), "path": path}
    except Exception as e:
        meta = {"name": os.path.splitext(os.path.basename(path))[0],
                "desc": "<读取失败: %s>" % e, "mtime": "-",
                "file": os.path.basename(path), "path": path}
    if source is None:
        if os.path.abspath(path).startswith(os.path.abspath(BUILTIN_CYCLES_DIR) + os.sep):
            source = "builtin"
        elif os.path.abspath(path).startswith(os.path.abspath(MY_CYCLES_DIR) + os.sep) and _is_builtin_cycle(path):
            source = "builtin"
        else:
            source = "local"
    if source == "shared":
        se = shared_entry or {}
        source_public = bool(se.get("source_public"))
        meta["name"] = str(se.get("name") or meta.get("name") or "")
        meta["desc"] = str(se.get("desc") if se.get("desc") is not None else meta.get("desc") or "")
        meta["source"] = "shared"
        meta["author"] = str(se.get("author") or "")
        meta["source_public"] = source_public
        meta["visibility"] = "public" if source_public else "private"
        meta["readonly"] = not source_public
        meta["editable"] = source_public
        meta["encrypted"] = not source_public
        meta["server_id"] = str(se.get("server_id") or se.get("share_id") or "")
        meta["share_id"] = str(se.get("share_id") or se.get("server_id") or "")
        meta["imported_at"] = str(se.get("imported_at") or "")
        meta["updated_at"] = str(se.get("updated_at") or meta.get("mtime") or "")
        meta["source_label"] = "共享·公开" if source_public else "共享·私有"
    else:
        meta["source"] = source
        meta["author"] = "COA小助手" if source == "builtin" else ""
        meta["readonly"] = False
        meta["editable"] = True
        meta["source_public"] = source == "builtin"
        meta["visibility"] = "builtin" if source == "builtin" else "local"
        meta["encrypted"] = False
        meta["updated_at"] = meta.get("mtime") or ""
        meta["source_label"] = "内置脚本" if source == "builtin" else "自定义"
        if source == "local" and str(path).lower().endswith(".coacyc"):
            # 未公开源码的共享循环添加到“我的循环”后的加密只读副本
            ent = _added_entry_by_local_path(path) or {}
            meta["readonly"] = True
            meta["editable"] = False
            meta["encrypted"] = True
            meta["source_public"] = False
            meta["visibility"] = "shared_private"
            meta["source_label"] = "共享·私有"
            meta["author"] = str(ent.get("author") or "")
            meta["origin_shared_name"] = str(ent.get("shared_name") or "")
            meta["updated_at"] = str(ent.get("added_at") or meta.get("mtime") or "")
            if ent.get("shared_desc"):
                meta["desc"] = str(ent.get("shared_desc"))
    return meta


def list_class_cycles(cn):
    out = []
    # 我的循环：用户新建/导入/从内置或共享编辑另存的自定义循环
    # （未公开源码的共享循环添加后会以 .coacyc 加密只读副本放在这里）
    d = os.path.join(MY_CYCLES_DIR, cn)
    if os.path.isdir(d):
        for f in sorted(os.listdir(d)):
            if f.upper().endswith(".INI") or f.lower().endswith(".coacyc"):
                p = os.path.join(d, f)
                out.append(cycle_meta(p, source="local"))
    # 内置脚本：位于共享循环区，玩家可直接使用/编辑（编辑另存为我的循环）
    bd = os.path.join(BUILTIN_CYCLES_DIR, cn)
    if os.path.isdir(bd):
        for f in sorted(os.listdir(bd)):
            if f.upper().endswith(".INI"):
                out.append(cycle_meta(os.path.join(bd, f), source="builtin"))
    # 服务器共享循环的本地缓存
    meta = _load_shared_meta()
    shared = []
    for key, entry in meta.get("cycles", {}).items():
        if not isinstance(entry, dict) or str(entry.get("class_cn") or "") != cn:
            continue
        path, ent = _ensure_shared_file(entry)
        if not path:
            continue
        cm = cycle_meta(path, source="shared", shared_entry=ent)
        shared.append(cm)
    shared.sort(key=lambda x: (x.get("name") or ""))
    out.extend(shared)
    return out


def _hotkey_combos_global(cfg):
    combos = set()
    for name in ("toggle_key", "single_key", "stop_key", "start_key"):
        v = (cfg.get(name) or "").strip().upper()
        if v:
            combos.add(v)
    raw = cfg.get("pause_key") or ""
    for part in re.split(r"[;|,，；]", raw):
        part = part.strip().upper()
        if part:
            combos.add(part)
    return combos


def cycle_exists_in_library(ks, token, name):
    if not token or not name:
        return False
    try:
        cn = ((ks or {}).get("classes", {}).get(token) or {}).get("cn", "")
        if not cn:
            return False
        return any(c["name"] == name for c in list_class_cycles(cn))
    except Exception:
        return False


def prune_stale_cycle_keys(cfg, ks):
    """清理不在当前循环库中的循环触发键、与全局热键冲突或重复的触发键。

    返回被清理/调整的描述列表；有变化时已写回 cfg["cycle_keys"]。
    """
    table = cfg.get("cycle_keys")
    if not isinstance(table, dict):
        return []
    globals_ = _hotkey_combos_global(cfg)
    used = set()
    kept = {}
    changed = []
    for ck, pair in table.items():
        if not isinstance(pair, dict):
            changed.append(str(ck))
            continue
        parts = str(ck).split("/", 1)
        if len(parts) != 2 or not cycle_exists_in_library(ks, parts[0], parts[1]):
            changed.append(str(ck))
            continue
        sg = (pair.get("single") or "").strip().upper()
        bg = (pair.get("burst") or "").strip().upper()
        nsg, nbg = sg, bg
        if nsg and (nsg in globals_ or nsg in used):
            changed.append("%s 单发=%s" % (ck, nsg))
            nsg = ""
        if nbg and (nbg in globals_ or nbg in used or (nsg and nbg == nsg)):
            changed.append("%s 连发=%s" % (ck, nbg))
            nbg = ""
        if nsg:
            used.add(nsg)
        if nbg:
            used.add(nbg)
        if nsg or nbg:
            kept[ck] = {"single": nsg, "burst": nbg}
    if kept != table:
        cfg["cycle_keys"] = kept
    return changed


def safe_filename(s):
    for ch in '\\/:*?"<>|':
        s = s.replace(ch, "_")
    return s.strip() or "cycle"


def make_template(name, desc=""):
    return (
        "[%s]\n"
        "Desc=%s\n"
        "TalentLink=\n"
        "BuyPoint=1\n"
        "Condition1=Tab:*(!Param[2011]|(Param[2011]&Param[2426]=0))&Param[0621]\n"
        "Condition2=(宏)攻击:*Param[2011]&!Param[2031]\n"
        "Condition3=战斗怒吼:SpellUsable[战斗怒吼]&!HaveBuff[战斗怒吼]&Param[2011]\n"
    ) % (name, desc)


def parse_cycle_text(text):
    """把编辑框文本解析成 (name, desc, ok, errs, steps)。"""
    ini = E.parse_ini_sections(text)
    special = ("MACROS", "IDMAP-USER", "IDMAP", "IDMAP2", "IDMAP-USER2")
    names = [s for s in ini if s not in special]
    if not names:
        return None, "", False, ["没有找到 [循环名] 段"], 0
    name = names[0]
    desc = ""
    for k, v in ini.get(name, []):
        if k.lower() == "desc":
            desc = v.strip()
            break
    errs = []
    n_steps = 0
    conds = []
    for k, v in ini[name]:
        if not k.lower().startswith("condition"):
            continue
        body = v.strip()
        if ":" not in body:
            continue
        skill, expr = body.split(":", 1)
        conds.append((skill.strip(), expr.strip()))
    for skill, expr in conds:
        try:
            E.parse_expr(expr)
            if not (skill.startswith("{") and skill.endswith("}")):
                n_steps += 1
        except Exception as e:
            errs.append("%s: %s" % (skill, e))
    return name, desc, len(errs) == 0, errs, n_steps


def normalize_cycle_text(text, name, desc):
    """同步第一行段名与 Desc= 行。"""
    lines = text.splitlines()
    for i, line in enumerate(lines):
        s = line.strip()
        if s.startswith("[") and s.endswith("]") and s[1:-1].upper() not in ("MACROS", "IDMAP-USER"):
            lines[i] = "[%s]" % name
            j = i + 1
            found = False
            while j < len(lines) and not lines[j].strip().startswith("["):
                if lines[j].split("=", 1)[0].strip().lower() == "desc":
                    if desc is not None:
                        lines[j] = "Desc=" + desc
                    found = True
                    break
                j += 1
            if not found and desc:
                lines.insert(i + 1, "Desc=" + desc)
            break
    return "\n".join(lines) + ("\n" if text.endswith("\n") else "")


# --------------------------------------------------------------------------- #
# 循环文档（可视化编辑：步骤 + 条件表达式 + 公共GCD 标记）
# --------------------------------------------------------------------------- #
_CYCLE_SPECIAL_SECTIONS = ("MACROS", "IDMAP-USER", "IDMAP", "IDMAP2", "IDMAP-USER2")

EXPR_PICKER_TYPES = [
    ("技能可用", "SpellUsable", "skill", "bool"),
    ("技能不可用", "SpellNotUsable", "skill", "bool"),
    ("技能冷却剩余时间", "SpellCD", "skill", "value"),
    ("技能最近施放已过时间", "SpellPast", "skill", "value"),
    ("上次施法已过时间", "CastPast", "skill", "value"),
    ("当前施法已耗时", "CastingTime", "skill", "value"),
    ("技能层数", "SpellCount", "skill", "value"),
    ("自身 Buff 存在", "HaveBuff", "skill", "bool"),
    ("自身 Buff 不存在", "HaveNoBuff", "skill", "bool"),
    ("自身 Buff 剩余时间", "BuffLeft", "skill", "value"),
    ("自身 Buff 层数", "BuffNum", "skill", "value"),
    ("目标 Buff / Debuff 存在（任意来源）", "HasDebuff", "skill", "bool"),
    ("目标 Buff / Debuff 不存在（任意来源）", "HasNoDebuff", "skill", "bool"),
    ("目标 Buff / Debuff 剩余时间（任意来源）", "DebuffLeft", "skill", "value"),
    ("目标 Buff / Debuff 层数（任意来源）", "DebuffNum", "skill", "value"),
    ("目标 Debuff 存在（任意来源，兼容）", "HasDebuffA", "skill", "bool"),
    ("目标 Debuff 不存在（任意来源，兼容）", "HasNoDebuffA", "skill", "bool"),
    ("目标 Debuff 剩余时间（任意来源，兼容）", "DebuffLeftA", "skill", "value"),
    ("目标 Debuff 层数（任意来源，兼容）", "DebuffNumA", "skill", "value"),
    ("焦点技能可用", "FocusSpellUsable", "skill", "bool"),
    ("焦点 Debuff 存在", "FocusHasDebuff", "skill", "bool"),
    ("焦点 Debuff 不存在", "FocusHasNoDebuff", "skill", "bool"),
    ("焦点 Debuff 剩余时间", "FocusDebuffLeft", "skill", "value"),
    ("焦点 Debuff 层数", "FocusDebuffNum", "skill", "value"),
    ("物品可用", "ItemUsable", "item", "bool"),
    ("物品冷却剩余时间", "ItemCD", "item", "value"),
    ("自身 / 目标 / 焦点 参数（血量、能量、距离、状态…）", "Param", "param", "param"),
]
# 「常用条件」快捷入口：(显示名, 预设表达式字段)
# fn 预设：选择表达式类型；param 预设：选 Param 编号 + 默认判断符/数值（bool/negate 用于成立/不成立）
EXPR_QUICK_PRESETS = [
    ("技能可用", {"fn": "SpellUsable"}),
    ("技能不可用", {"fn": "SpellNotUsable"}),
    ("技能冷却剩余时间", {"fn": "SpellCD", "op": "<=", "val": "1.5"}),
    ("技能最近施放已过时间", {"fn": "SpellPast", "op": ">=", "val": "5"}),
    ("上次施法已过时间", {"fn": "CastPast", "op": ">=", "val": "5"}),
    ("当前施法已耗时", {"fn": "CastingTime", "op": ">=", "val": "0.5"}),
    ("技能层数", {"fn": "SpellCount", "op": ">=", "val": "1"}),
    ("自身 Buff 存在", {"fn": "HaveBuff"}),
    ("自身 Buff 不存在", {"fn": "HaveNoBuff"}),
    ("自身 Buff 剩余时间", {"fn": "BuffLeft", "op": "<=", "val": "3"}),
    ("自身 Buff 层数", {"fn": "BuffNum", "op": ">=", "val": "1"}),
    ("目标 Buff / Debuff 存在", {"fn": "HasDebuff"}),
    ("目标 Buff / Debuff 不存在", {"fn": "HasNoDebuff"}),
    ("目标 Buff / Debuff 剩余时间", {"fn": "DebuffLeft", "op": "<=", "val": "3"}),
    ("目标 Buff / Debuff 层数", {"fn": "DebuffNum", "op": ">=", "val": "1"}),
    ("焦点 Debuff 存在", {"fn": "FocusHasDebuff"}),
    ("焦点 Debuff 剩余时间", {"fn": "FocusDebuffLeft", "op": "<=", "val": "1.5"}),
    ("物品可用", {"fn": "ItemUsable"}),
    ("物品冷却剩余时间", {"fn": "ItemCD", "op": "<=", "val": "1"}),
    ("我的血量 %", {"param": "0326", "op": ">=", "val": "30"}),
    ("我的血量 % 低于", {"param": "0326", "op": "<=", "val": "35"}),
    ("我的主能量 %", {"param": "0346", "op": ">=", "val": "20"}),
    ("我的副能量 %", {"param": "0366", "op": ">=", "val": "20"}),
    ("我的法力 %", {"param": "4726", "op": ">=", "val": "20"}),
    ("我的能量 %", {"param": "4746", "op": ">=", "val": "20"}),
    ("我的符文能量 %", {"param": "4766", "op": ">=", "val": "20"}),
    ("公共GCD剩余秒", {"param": "4826", "op": "<=", "val": "0.3"}),
    ("在战斗中", {"param": "0621", "bool": True}),
    ("不在战斗中", {"param": "0621", "bool": False}),
    ("在移动中", {"param": "0661", "bool": True}),
    ("目标存在", {"param": "2011", "bool": True}),
    ("目标是友方", {"param": "2021", "bool": True}),
    ("目标血量 %", {"param": "2426", "op": ">=", "val": "20"}),
    ("目标血量 % 低于", {"param": "2426", "op": "<=", "val": "20"}),
    ("目标距离", {"param": "2861", "op": "<=", "val": "10"}),
    ("目标在近战范围内", {"param": "3211", "bool": True}),
    ("目标不在近战范围内", {"param": "3211", "bool": False}),
    ("目标在冲锋/拦截范围", {"param": "3231", "bool": True}),
    ("目标施法剩余时间", {"param": "4846", "op": "<=", "val": "1.5"}),
    ("目标正在施法", {"param": "6151", "bool": True}),
    ("目标精英/稀有等级", {"param": "6141", "op": ">=", "val": "1"}),
    ("对目标连击点", {"param": "2711", "op": ">=", "val": "5"}),
    ("焦点存在", {"param": "4011", "bool": True}),
    ("焦点施法剩余时间", {"param": "4566", "op": "<=", "val": "1.5"}),
    ("我的近战暴击 %", {"param": "6111", "op": ">=", "val": "20"}),
    ("我的法术暴击 %", {"param": "6121", "op": ">=", "val": "20"}),
    ("我的移动速度 %", {"param": "6131", "op": ">=", "val": "120"}),
    ("我的攻击强度", {"param": "6222", "op": ">=", "val": "1000"}),
    ("我的法术强度", {"param": "6242", "op": ">=", "val": "500"}),
]

OP_BOOL = ["成立", "不成立"]
OP_VALUE = ["等于 (=)", "不等于 (≠)", "大于 (>)", "大于等于 (≥)", "小于 (<)", "小于等于 (≤)"]
OP_PARAM = ["成立", "不成立", "等于 (=)", "不等于 (≠)", "大于 (>)", "大于等于 (≥)", "小于 (<)", "小于等于 (≤)"]
OP_SYMBOL = {"等于 (=)": "=", "不等于 (≠)": "!=", "大于 (>)": ">",
             "大于等于 (≥)": ">=", "小于 (<)": "<", "小于等于 (≤)": "<="}


def _split_ini_blocks(text):
    """把 INI 文本拆成 [(section_header_or_None, [lines])]，保留原始行。"""
    lines = text.splitlines()
    blocks = []
    cur_h = None
    cur_lines = []
    for ln in lines:
        s = ln.strip()
        if s.startswith("[") and s.endswith("]") and len(s) > 2:
            blocks.append((cur_h, cur_lines))
            cur_h = s[1:-1].strip()
            cur_lines = []
        else:
            cur_lines.append(ln)
    blocks.append((cur_h, cur_lines))
    return blocks


def parse_cycle_doc(text):
    """解析循环文本为可编辑文档（保留 MACROS/IDMAP 等其它段原文）。"""
    nl = "\r\n" if "\r\n" in text else "\n"
    blocks = _split_ini_blocks(text)
    main_idx = None
    for i, (h, _lines) in enumerate(blocks):
        if h is not None and h not in _CYCLE_SPECIAL_SECTIONS:
            main_idx = i
            break
    doc = {"blocks": blocks, "main_idx": main_idx, "name": "", "desc": "",
           "meta_lines": [], "steps": [], "extras": [], "newline": nl,
           "trailing": text.endswith(("\n", "\r"))}
    if main_idx is None:
        return doc
    name, lines = blocks[main_idx]
    doc["name"] = name or ""
    for ln in lines:
        s = ln.strip()
        m = re.match(r"^Condition(\d+)\s*=\s*(.*)$", ln, re.I)
        if m:
            body = m.group(2).strip()
            if ":" not in body:
                doc["extras"].append(body)
                continue
            skill, expr = body.split(":", 1)
            skill = skill.strip()
            expr = expr.strip()
            if not skill or skill.startswith("{") or skill.startswith("$"):
                doc["extras"].append(body)
                continue
            no_gcd = False
            while expr.startswith("*"):
                no_gcd = True
                expr = expr[1:].strip()
            doc["steps"].append({"skill": skill, "expr": expr, "no_gcd": no_gcd})
            continue
        if not s:
            continue
        if s.lower().startswith("desc="):
            doc["desc"] = s.split("=", 1)[1].strip()
        doc["meta_lines"].append(ln)
    return doc


def render_cycle_doc(doc, name=None, desc=None):
    """把编辑后的文档重新拼成循环 INI 文本（GB18030 可保存）。"""
    nl = doc.get("newline") or "\n"
    name = name if name is not None else (doc.get("name") or "新循环")
    desc = desc if desc is not None else (doc.get("desc") or "")
    main_idx = doc.get("main_idx")
    if main_idx is None:
        # 没有主段：新建一个
        doc = dict(doc)
        doc["blocks"] = list(doc.get("blocks") or [])
        doc["blocks"].append((name, []))
        doc["main_idx"] = main_idx = len(doc["blocks"]) - 1
    meta = [ln for ln in (doc.get("meta_lines") or []) if not ln.strip().lower().startswith("desc=")]
    meta_out = ["Desc=" + desc] + meta
    body = []
    for st in doc.get("steps") or []:
        expr = ("*" if st.get("no_gcd") else "") + str(st.get("expr") or "").strip()
        body.append("%s:%s" % (st.get("skill", ""), expr))
    for ex in doc.get("extras") or []:
        body.append(str(ex))
    # 重新编号（动作步骤 + 分组/变量）
    out_lines = list(meta_out)
    if body:
        for i, b in enumerate(body, 1):
            out_lines.append("Condition%d=%s" % (i, b))
    out_blocks = []
    for i, (h, lines) in enumerate(doc["blocks"]):
        if i == main_idx:
            out_blocks.append((name, out_lines))
        else:
            out_blocks.append((h, lines))
    parts = []
    for h, lines in out_blocks:
        if h is not None:
            parts.append("[%s]" % h)
        parts.extend(lines)
        if h is not None and lines and lines[-1].strip() != "":
            parts.append("")
    text = nl.join(parts).rstrip() + nl
    if not doc.get("trailing", True):
        text = text.rstrip("\r\n")
    return text


def _unique_cycle_name(cn, base, author="", reserved=None):
    names = set(c.get("name") for c in list_class_cycles(cn))
    if reserved:
        names.update(reserved)
    base = str(base or "").strip() or "共享循环"
    if base not in names:
        return base
    if author:
        a = safe_filename(str(author).strip())
        cand = "%s-%s" % (base, a)
        if cand not in names:
            return cand
    for i in range(2, 1000):
        cand = "%s (%d)" % (base, i)
        if cand not in names:
            return cand
    return "%s %d" % (base, int(time.time()))


def _rename_cycle_main(text, new_name):
    lines = str(text or "").splitlines()
    special = ("MACROS", "IDMAP-USER", "IDMAP", "IDMAP2", "IDMAP-USER2")
    for i, ln in enumerate(lines):
        t = ln.strip()
        if t.startswith("[") and t.endswith("]") and len(t) > 2 and t[1:-1].strip() not in special:
            lines[i] = "[%s]" % new_name
            break
    out = "\n".join(lines)
    if str(text or "").endswith("\n"):
        out += "\n"
    return out


def build_publish_payload(meta, class_token, class_cn, author, source_public=False):
    """把一条“我的循环”打包为服务器发布负载。

    公开源码：content 为明文 INI，sha256 为 UTF-8 内容哈希；
    不公开源码：sealed 为本地加密后的 base64（服务端只存密文，无法读取明文），
    sha256 为密文原始字节哈希。两条路径都不包含键位。
    """
    nm = str((meta or {}).get("name") or "")
    if not meta:
        raise ValueError("缺少循环")
    if meta.get("readonly") or meta.get("source") != "local":
        raise ValueError("只有“我的循环”可以发布（内置脚本请先编辑另存为我的循环）")
    txt = E.read_text(meta["path"])
    pname, desc, ok, errs, n = parse_cycle_text(txt)
    if pname is None or errs:
        raise ValueError("循环解析错误 %d 条" % len(errs))
    author = str(author or "").strip() or "匿名玩家"
    out = {
        "author": author,
        "class_token": str(class_token or ""),
        "class_cn": str(class_cn or ""),
        "name": pname,
        "desc": str(desc or meta.get("desc") or ""),
        "description": str(desc or meta.get("desc") or ""),
        "source_public": bool(source_public),
        "visibility": "public" if source_public else "private",
        "client_version": APP_VERSION,
    }
    if source_public:
        out["content"] = txt
        out["sha256"] = _sha256_text(txt)
    else:
        sealed_b64 = E.seal_text(txt)
        raw = base64.b64decode(sealed_b64.encode("ascii"))
        out["sealed"] = sealed_b64
        out["sha256"] = hashlib.sha256(raw).hexdigest()
    return out


def publish_cycles_to_server(metas, class_token, class_cn, author,
                             source_public=False, cfg=None):
    """把选中的“我的循环”发布到共享服务器；返回 {ok, published, failed, error}。"""
    server = str((cfg or {}).get("share_server_url") or "").strip()
    token = str((cfg or {}).get("share_server_token") or "").strip()
    res = {"ok": False, "published": [], "failed": [], "error": ""}
    if not server:
        res["error"] = "未配置共享服务器地址（请到「选项设置 → 共享服务器」填写）"
        return res
    if not metas:
        res["error"] = "请勾选至少一条“我的循环”"
        return res
    for c in metas:
        nm = str(c.get("name") or "")
        try:
            payload = build_publish_payload(c, class_token, class_cn, author, source_public)
            obj = E.share_publish_cycle(server, token=token, payload=payload)
            res["published"].append({
                "id": str(obj.get("id") or obj.get("cycle_id") or ""),
                "name": payload["name"],
                "source_public": bool(source_public),
            })
        except Exception as e:
            res["failed"].append((nm, str(e)))
    res["ok"] = bool(res["published"])
    if not res["ok"] and not res["error"]:
        res["error"] = "发布失败：" + ("；".join("%s %s" % x for x in res["failed"][:3]) or "未知错误")
    return res


def refresh_shared_from_server(ks, class_token, cn, cfg=None):
    """从共享服务器拉取当前职业共享循环并更新本地缓存。

    - 公开循环：保存明文 INI，可编辑（编辑后另存为我的循环）；
    - 私有循环：服务器返回 sealed 密文，客户端校验后在本地以 .coacyc 加密缓存，只读。
    """
    server = str((cfg or {}).get("share_server_url") or "").strip()
    token = str((cfg or {}).get("share_server_token") or "").strip()
    res = {"ok": False, "error": "", "added": 0, "updated": 0, "removed": 0,
           "unchanged": 0, "total": 0, "items": []}
    if not server:
        res["error"] = "未配置共享服务器地址（请到「选项设置 → 共享服务器」填写）"
        return res
    if not class_token or not cn:
        res["error"] = "缺少职业信息"
        return res
    try:
        obj = E.share_list_cycles(server, token=token, class_token=class_token)
    except Exception as e:
        res["error"] = str(e)
        return res
    remote = []
    for item in (obj.get("cycles") or []):
        if not isinstance(item, dict):
            continue
        tok = str(item.get("class_token") or "").strip().upper()
        if tok and tok != str(class_token).upper():
            continue
        cid = str(item.get("id") or item.get("cycle_id") or "").strip()
        if not cid:
            continue
        remote.append(item)
    meta = _load_shared_meta()
    entries = meta.setdefault("cycles", {})
    # 当前职业已有缓存（按 server_id 索引）
    existing = {}
    for key, ent in list(entries.items()):
        if not isinstance(ent, dict) or str(ent.get("class_cn") or "") != cn:
            continue
        sid = str(ent.get("server_id") or ent.get("share_id") or "")
        if sid:
            existing[sid] = (key, ent)
    remote_ids = set(str(x.get("id") or x.get("cycle_id") or "") for x in remote)
    # 服务器已下架的缓存循环：仅清理服务器来源条目
    for sid, (key, ent) in list(existing.items()):
        if sid not in remote_ids:
            try:
                fn = str(ent.get("file") or "")
                if fn:
                    fp = os.path.abspath(os.path.join(SHARED_CYCLES_DIR, cn, fn))
                    root = os.path.abspath(SHARED_CYCLES_DIR)
                    if fp.startswith(root + os.sep) and os.path.isfile(fp):
                        os.remove(fp)
            except Exception:
                pass
            entries.pop(key, None)
            res["removed"] += 1
    reserved = set(c["name"] for c in list_class_cycles(cn))
    for item in remote:
        cid = str(item.get("id") or item.get("cycle_id") or "").strip()
        author = str(item.get("author") or "").strip() or "匿名玩家"
        base_name = str(item.get("name") or "").strip() or "共享循环"
        desc = str(item.get("desc") if item.get("desc") is not None else item.get("description") or "")
        updated_at = str(item.get("updated_at") or item.get("updated") or "")
        item_sha = str(item.get("sha256") or "").strip()
        old = existing.get(cid)
        old_entry = old[1] if old else None
        old_path, _ent = _ensure_shared_file(old_entry) if old_entry else (None, None)
        old_remote_sha = str((old_entry or {}).get("remote_sha256") or (old_entry or {}).get("sha256") or "")
        if (old_entry and old_path and item_sha and
                old_remote_sha == item_sha and
                str(old_entry.get("updated_at") or "") == updated_at and
                bool(old_entry.get("source_public")) == bool(item.get("source_public"))):
            res["unchanged"] += 1
            res["items"].append({"id": cid, "name": old_entry.get("name") or base_name,
                                 "updated": False})
            continue
        try:
            content_obj = E.share_get_cycle(server, token=token, cycle_id=cid)
            source_public = bool(content_obj.get("source_public", item.get("source_public", False)))
            want_sha = str(content_obj.get("sha256") or item_sha or "").strip()
            if source_public:
                raw_text = str(content_obj.get("content") or "")
                if not raw_text.strip():
                    raise ValueError("公开循环缺少 content")
                raw_bytes = raw_text.encode("utf-8")
                if want_sha and hashlib.sha256(raw_bytes).hexdigest() != want_sha:
                    raise ValueError("公开循环内容校验失败")
                pname, pdesc, ok, errs, n = parse_cycle_text(raw_text)
                if pname is None or errs:
                    raise ValueError("公开循环解析错误 %d 条" % len(errs))
                local_name = old_entry.get("name") if old_entry else _unique_cycle_name(
                    cn, base_name, author, reserved=reserved)
                reserved.add(local_name)
                doc = parse_cycle_doc(raw_text)
                txt = render_cycle_doc(doc, name=local_name, desc=desc or pdesc)
                fname = safe_filename(local_name) + ".INI"
                wpath = _write_shared_file(cn, fname, txt)
                entry = {
                    "name": local_name, "original_name": base_name,
                    "desc": str(desc or pdesc), "class_token": class_token,
                    "class_cn": cn, "author": author, "server_id": cid,
                    "share_id": cid, "source_public": True, "private": False,
                    "visibility": "public", "imported_at": time.strftime("%Y-%m-%d %H:%M:%S"),
                    "updated_at": updated_at, "file": fname,
                    "remote_sha256": item_sha,
                    "sha256": _sha256_text(txt), "content": txt,
                }
            else:
                sealed_b64 = str(content_obj.get("sealed") or "")
                if not sealed_b64:
                    raise ValueError("私有循环缺少 sealed 密文")
                raw_sealed = base64.b64decode(sealed_b64.encode("ascii"), validate=True)
                if want_sha and hashlib.sha256(raw_sealed).hexdigest() != want_sha:
                    raise ValueError("私有循环密文校验失败")
                plain = E.open_sealed_bytes(raw_sealed).decode("utf-8")
                pname, pdesc, ok, errs, n = parse_cycle_text(plain)
                if pname is None or errs:
                    raise ValueError("私有循环解析错误 %d 条" % len(errs))
                local_name = old_entry.get("name") if old_entry else _unique_cycle_name(
                    cn, base_name, author, reserved=reserved)
                reserved.add(local_name)
                doc = parse_cycle_doc(plain)
                txt = render_cycle_doc(doc, name=local_name, desc=desc or pdesc)
                final_sealed_b64 = E.seal_text(txt)
                final_raw = base64.b64decode(final_sealed_b64.encode("ascii"))
                fname = safe_filename(local_name) + ".coacyc"
                wpath = _write_shared_bytes(cn, fname, final_raw)
                entry = {
                    "name": local_name, "original_name": base_name,
                    "desc": str(desc or pdesc), "class_token": class_token,
                    "class_cn": cn, "author": author, "server_id": cid,
                    "share_id": cid, "source_public": False, "private": True,
                    "visibility": "private", "imported_at": time.strftime("%Y-%m-%d %H:%M:%S"),
                    "updated_at": updated_at, "file": fname,
                    "remote_sha256": item_sha,
                    "sha256": hashlib.sha256(final_raw).hexdigest(),
                    "sealed": final_sealed_b64,
                }
            key = "%s/%s" % (class_token, local_name)
            entries[key] = entry
            if old_entry:
                res["updated"] += 1
            else:
                res["added"] += 1
            res["items"].append({"id": cid, "name": local_name, "updated": True,
                                 "source_public": source_public, "path": wpath})
        except Exception as e:
            res["items"].append({"id": cid, "name": base_name, "updated": False,
                                 "error": str(e)})
    _save_shared_meta(meta)
    res["total"] = len(remote)
    res["ok"] = True
    return res


def remove_shared_cycle(class_token, name):
    meta = _load_shared_meta()
    key = "%s/%s" % (class_token, name)
    entry = meta.get("cycles", {}).pop(key, None)
    if not entry:
        for k, v in list(meta.get("cycles", {}).items()):
            if isinstance(v, dict) and v.get("class_token") == class_token and v.get("name") == name:
                key = k
                entry = meta["cycles"].pop(k)
                break
    if not entry:
        return False
    try:
        cn = str(entry.get("class_cn") or "")
        fn = str(entry.get("file") or "")
        if cn and fn:
            fp = os.path.abspath(os.path.join(SHARED_CYCLES_DIR, cn, fn))
            root = os.path.abspath(SHARED_CYCLES_DIR)
            if fp.startswith(root + os.sep) and os.path.isfile(fp):
                os.remove(fp)
    except Exception:
        pass
    _save_shared_meta(meta)
    return True


def save_my_cycle_text(cn, name, text):
    d = os.path.join(MY_CYCLES_DIR, cn)
    os.makedirs(d, exist_ok=True)
    path = os.path.join(d, safe_filename(name) + ".INI")
    with open(path, "wb") as f:
        f.write(str(text).encode("gb18030", "replace"))
    return path


def make_cycle_ctx(text):
    """轻量循环上下文：给表达式中文说明解析 IDMAP-USER 用。"""
    ini = E.parse_ini_sections(text)
    idmap = {}
    for k, v in ini.get("IDMAP-USER", []):
        ids = []
        for x in v.split(":", 1)[0].split(","):
            x = x.strip()
            if x.isdigit():
                ids.append(int(x))
        if ids:
            idmap[k.strip()] = ids

    class _Ctx:
        pass
    c = _Ctx()
    c.idmap = idmap
    return c


def atom_from_dsl(raw):
    """把简单原子表达式解析成选择器字段；复杂表达式返回 None。"""
    try:
        ast, _f = E.parse_expr(str(raw or "").strip())
    except Exception:
        return None
    neg = False
    if ast[0] == "not":
        neg = True
        ast = ast[1]
    op = ""
    val = ""
    if ast[0] == "cmp":
        op = ast[1]
        rhs = ast[3]
        if rhs[0] == "list":
            return None
        if rhs[0] == "num":
            v = rhs[1]
            val = str(int(v)) if abs(v - int(v)) < 1e-9 else ("%g" % v)
        elif rhs[0] == "str":
            val = str(rhs[1])
        else:
            return None
        ast = ast[2]
    if ast[0] != "call":
        return None
    fn = ast[1]
    args = ast[2]
    if fn.strip().lower() == "param":
        if len(args) != 1 or args[0][0] not in ("num", "str", "word"):
            return None
        pid = str(int(args[0][1])) if args[0][0] == "num" else str(args[0][1]).strip()
        if not pid.isdigit():
            return None
        return {"func": "Param", "param": pid.zfill(4), "args": "", "op": op, "value": val, "negate": neg}
    parts = []
    for a in args:
        if a[0] not in ("num", "str", "word"):
            return None
        if a[0] == "num":
            v = a[1]
            parts.append(str(int(v)) if abs(v - int(v)) < 1e-9 else ("%g" % v))
        else:
            parts.append(str(a[1]).strip())
    return {"func": fn, "param": "", "args": ",".join(parts), "op": op, "value": val, "negate": neg}


def _param_catalog_rows():
    return list(PARAM_CATALOG)


class ExprPickerDialog(QDialog):
    """可视化「选择表达式 / 新增运算项」对话框：选条件和参数，实时生成中文说明。"""

    def __init__(self, parent=None, cycle_ctx=None, initial=None, skill_choices=None, title="选择表达式"):
        super().__init__(parent)
        self.setWindowTitle(title)
        apply_dark_title(self)
        self.resize(680, 500)
        self.setMinimumSize(600, 440)
        self.cycle_ctx = cycle_ctx
        self.result_dsl = None
        self._skill_choices = sorted(set(str(x) for x in (skill_choices or []) if str(x).strip()))
        v = QVBoxLayout(self)
        v.setContentsMargins(16, 14, 16, 14)
        v.setSpacing(10)
        t = QLabel(title)
        t.setObjectName("pageTitle")
        t.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        v.addWidget(t)
        qrow = QHBoxLayout()
        qrow.setSpacing(8)
        qlb = QLabel("常用条件")
        qrow.addWidget(qlb)
        self.cb_quick = QComboBox()
        self.cb_quick.setEditable(True)
        self.cb_quick.setInsertPolicy(QComboBox.NoInsert)
        self.cb_quick.addItem("")
        for _qlabel, _qspec in EXPR_QUICK_PRESETS:
            self.cb_quick.addItem(_qlabel, _qspec)
        self.cb_quick.setCurrentIndex(0)
        self.cb_quick.lineEdit().setPlaceholderText("直接选择或输入搜索（如：近战 / 目标血量 / 冷却 / Buff）")
        try:
            _qc = QCompleter(self.cb_quick.model(), self.cb_quick)
            _qc.setCaseSensitivity(Qt.CaseInsensitive)
            _qc.setFilterMode(Qt.MatchContains)
            self.cb_quick.setCompleter(_qc)
        except Exception:
            pass
        qrow.addWidget(self.cb_quick, 1)
        v.addLayout(qrow)
        grid = QGridLayout()
        grid.setHorizontalSpacing(10)
        grid.setVerticalSpacing(8)
        r = 0
        grid.addWidget(QLabel("表达式类型"), r, 0)
        self.cb_type = QComboBox()
        for label, _fn, _kind, _cmp in EXPR_PICKER_TYPES:
            self.cb_type.addItem(label)
        grid.addWidget(self.cb_type, r, 1)
        r += 1
        self.lb_target = QLabel("技能 / 物品")
        grid.addWidget(self.lb_target, r, 0)
        self.cb_target = QComboBox()
        self.cb_target.setEditable(True)
        for s in self._skill_choices:
            self.cb_target.addItem(s)
        self.cb_target.setEditText("")
        self.cb_target.setInsertPolicy(QComboBox.NoInsert)
        try:
            _tc = QCompleter(self.cb_target.model(), self.cb_target)
            _tc.setCaseSensitivity(Qt.CaseInsensitive)
            _tc.setFilterMode(Qt.MatchContains)
            self.cb_target.setCompleter(_tc)
        except Exception:
            pass
        grid.addWidget(self.cb_target, r, 1)
        r += 1
        self.lb_param = QLabel("参数")
        grid.addWidget(self.lb_param, r, 0)
        self.cb_param = QComboBox()
        self.cb_param.setMaxVisibleItems(25)
        for cat, pid, name in _param_catalog_rows():
            self.cb_param.addItem("「%s」%s   Param[%s]" % (cat, name, pid), pid)
        grid.addWidget(self.cb_param, r, 1)
        self.ed_param_filter = QLineEdit()
        self.ed_param_filter.setPlaceholderText("搜索参数：编号或名称")
        self.ed_param_filter.textChanged.connect(self._filter_params)
        grid.addWidget(self.ed_param_filter, r, 2)
        r += 1
        self.lb_op = QLabel("判断符")
        grid.addWidget(self.lb_op, r, 0)
        self.cb_op = QComboBox()
        grid.addWidget(self.cb_op, r, 1)
        r += 1
        self.lb_val = QLabel("数值")
        grid.addWidget(self.lb_val, r, 0)
        self.ed_value = QLineEdit("1")
        self.ed_value.setPlaceholderText("数值；选“成立/不成立”时无需填写")
        grid.addWidget(self.ed_value, r, 1)
        grid.setColumnStretch(1, 2)
        grid.setColumnStretch(2, 1)
        v.addLayout(grid)

        pcard = QFrame()
        pcard.setObjectName("statusBox")
        pl = QVBoxLayout(pcard)
        pl.setContentsMargins(12, 10, 12, 10)
        pl.setSpacing(4)
        self.lb_raw = QLabel("判断条件表达式：—")
        self.lb_raw.setObjectName("monoLabel")
        self.lb_raw.setWordWrap(True)
        pl.addWidget(self.lb_raw)
        self.lb_desc = QLabel("表达式解释：—")
        self.lb_desc.setWordWrap(True)
        self.lb_desc.setStyleSheet("color: #ffd166;")
        pl.addWidget(self.lb_desc)
        v.addWidget(pcard)
        v.addStretch(1)

        bot = QHBoxLayout()
        bot.addStretch(1)
        btn_cancel = make_btn("取消")
        btn_ok = make_btn("确定", "check", "primary", "#ffffff")
        bot.addWidget(btn_cancel)
        bot.addWidget(btn_ok)
        v.addLayout(bot)
        btn_cancel.clicked.connect(self.reject)
        btn_ok.clicked.connect(self._on_ok)
        self.cb_quick.activated.connect(self._on_quick_activated)
        self.cb_type.currentIndexChanged.connect(self._on_type_changed)
        self.cb_target.currentTextChanged.connect(self._update_preview)
        self.cb_param.currentIndexChanged.connect(self._on_param_changed)
        self.cb_op.currentIndexChanged.connect(self._update_preview)
        self.ed_value.textChanged.connect(self._update_preview)
        if initial:
            self._apply_initial(initial)
        self._on_type_changed()

    def _current_type(self):
        idx = self.cb_type.currentIndex()
        if idx < 0 or idx >= len(EXPR_PICKER_TYPES):
            return EXPR_PICKER_TYPES[0]
        return EXPR_PICKER_TYPES[idx]

    def _on_quick_activated(self, idx=None):
        if idx is None:
            idx = self.cb_quick.currentIndex()
        if idx is None or idx < 0:
            return
        spec = self.cb_quick.itemData(idx)
        if not isinstance(spec, dict):
            return
        fn = spec.get("fn") or "Param"
        init = {"func": fn, "op": spec.get("op", ""), "value": spec.get("val", ""),
                "negate": bool(spec.get("negate"))}
        if fn == "Param":
            # 先清空参数搜索，保证目标参数一定在下拉里
            self.ed_param_filter.blockSignals(True)
            self.ed_param_filter.setText("")
            self.ed_param_filter.blockSignals(False)
            self._fill_params("")
            init["param"] = spec.get("param", "")
            if spec.get("bool") is True:
                init["op"] = ""
                init["negate"] = False
            elif spec.get("bool") is False:
                init["op"] = ""
                init["negate"] = True
        self._apply_initial(init)
        self._on_type_changed()

    def _fill_params(self, text):
        txt = (text or "").strip().lower()
        cur_pid = ""
        try:
            cur_pid = self.cb_param.currentData() or ""
        except Exception:
            pass
        self.cb_param.blockSignals(True)
        self.cb_param.clear()
        for cat, pid, name in _param_catalog_rows():
            label = "「%s」%s   Param[%s]" % (cat, name, pid)
            if (not txt) or (txt in label.lower()) or (txt in pid):
                self.cb_param.addItem(label, pid)
        idx = self.cb_param.findData(cur_pid)
        if idx >= 0:
            self.cb_param.setCurrentIndex(idx)
        elif self.cb_param.count() > 0:
            self.cb_param.setCurrentIndex(0)
        self.cb_param.blockSignals(False)
        try:
            self._on_param_changed()
        except Exception:
            pass

    def _filter_params(self, *_):
        self._fill_params(self.ed_param_filter.text())
        self._update_preview()

    def _apply_initial(self, init):
        fn = init.get("func") or "Param"
        for i, (label, f, _k, _c) in enumerate(EXPR_PICKER_TYPES):
            if f.lower() == str(fn).lower():
                self.cb_type.blockSignals(True)
                self.cb_type.setCurrentIndex(i)
                self.cb_type.blockSignals(False)
                break
        if fn.lower() == "param":
            pid = str(init.get("param") or "").strip()
            if pid.isdigit():
                pid = pid.zfill(4)
            for i in range(self.cb_param.count()):
                if self.cb_param.itemData(i) == pid:
                    self.cb_param.blockSignals(True)
                    self.cb_param.setCurrentIndex(i)
                    self.cb_param.blockSignals(False)
                    break
        else:
            if init.get("args"):
                self.cb_target.setEditText(str(init.get("args")))
        self._pending_initial_op = (init.get("op") or "", bool(init.get("negate")))
        self._pending_initial_val = str(init.get("value") or "")
        self.ed_value.setText(self._pending_initial_val or "1")

    def _on_type_changed(self, *_):
        _label, _fn, kind, cmp_mode = self._current_type()
        is_param = (kind == "param")
        for w in (self.lb_target, self.cb_target):
            w.setVisible(not is_param)
        for w in (self.lb_param, self.cb_param, self.ed_param_filter):
            w.setVisible(is_param)
        cur_txt = self.cb_target.currentText().strip()
        self.cb_target.blockSignals(True)
        self.cb_target.clear()
        if kind == "item":
            self.lb_target.setText("物品槽（1010 手套 / 1013 饰品1 / 1014 饰品2）")
            for it in ("1010", "1013", "1014"):
                self.cb_target.addItem(it)
            if cur_txt in self._skill_choices:
                cur_txt = ""
        else:
            self.lb_target.setText("技能（名称或 ID）")
            for it in self._skill_choices:
                self.cb_target.addItem(it)
            if cur_txt in ("1010", "1013", "1014"):
                cur_txt = ""
        self.cb_target.setEditText(cur_txt)
        self.cb_target.blockSignals(False)
        ops = OP_BOOL if cmp_mode == "bool" else (OP_VALUE if cmp_mode == "value" else OP_PARAM)
        self.cb_op.blockSignals(True)
        self.cb_op.clear()
        for o in ops:
            self.cb_op.addItem(o)
        init_op, init_neg = getattr(self, "_pending_initial_op", ("", False))
        if init_neg:
            self.cb_op.setCurrentIndex(1 if len(ops) > 1 else 0)
        elif init_op:
            idx = 0
            for i, o in enumerate(ops):
                if OP_SYMBOL.get(o) == init_op:
                    idx = i
                    break
            self.cb_op.setCurrentIndex(idx)
        self.cb_op.blockSignals(False)
        self._pending_initial_op = ("", False)
        self.lb_val.setVisible(cmp_mode != "bool")
        self.ed_value.setVisible(cmp_mode != "bool")
        self._update_preview()

    def _on_param_changed(self, *_):
        _label, _fn, _kind, cmp_mode = self._current_type()
        if cmp_mode != "param":
            return
        pid = self.cb_param.currentData() or ""
        try:
            txt = self.cb_param.currentText()
        except Exception:
            txt = ""
        # 布尔参数默认“成立”，数值参数默认“大于等于 1”
        if pid in E.PARAM_BOOL_TEXT:
            self.cb_op.blockSignals(True)
            self.cb_op.setCurrentIndex(1 if "不在" in txt else 0)
            self.cb_op.blockSignals(False)
        else:
            self.cb_op.blockSignals(True)
            self.cb_op.setCurrentIndex(5 if self.cb_op.count() > 5 else 0)
            self.cb_op.blockSignals(False)
        self._update_preview()

    def _build_dsl(self):
        _label, fn, kind, cmp_mode = self._current_type()
        negate = False
        op = ""
        val = self.ed_value.text().strip()
        idx = self.cb_op.currentIndex()
        if cmp_mode == "bool":
            negate = (idx == 1)
        elif cmp_mode == "param":
            if idx == 0:
                negate = False
                op = ""
            elif idx == 1:
                negate = True
                op = ""
            else:
                op = OP_SYMBOL.get(self.cb_op.currentText(), "=")
                if not val:
                    val = "1"
        else:
            op = OP_SYMBOL.get(self.cb_op.currentText(), "=")
            if not val:
                val = "1"
        if fn == "Param":
            pid = self.cb_param.currentData() or ""
            if not pid:
                return ""
            return E.make_atom_dsl("Param", param=pid, op=op, value=val, negate=negate)
        args = self.cb_target.currentText().strip()
        if not args:
            return ""
        return E.make_atom_dsl(fn, args=args, op=op, value=val, negate=negate)

    def _update_preview(self, *_):
        dsl = self._build_dsl()
        if not dsl:
            self.lb_raw.setText("判断条件表达式：—")
            self.lb_desc.setText("表达式解释：请选择参数/填写技能")
            return
        self.lb_raw.setText("判断条件表达式：" + dsl)
        self.lb_desc.setText("表达式解释：" + E.describe_expr(dsl, cycle=self.cycle_ctx))

    def _on_ok(self):
        dsl = self._build_dsl()
        if not dsl:
            msg_warn(self, "提示", "请先选择参数或填写技能/物品")
            return
        try:
            E.parse_expr(dsl)
        except Exception as ex:
            msg_warn(self, "表达式有误", str(ex))
            return
        self.result_dsl = dsl
        self.accept()


class StepEditDialog(QDialog):
    """循环步骤编辑：技能 + 是否占用公共GCD + 选择表达式（中文说明实时展示）。"""

    def __init__(self, parent=None, step=None, cycle_ctx=None, skill_choices=None):
        super().__init__(parent)
        self.setWindowTitle("编辑步骤" if step else "新增步骤")
        apply_dark_title(self)
        self.resize(880, 620)
        self.setMinimumSize(760, 540)
        self.cycle_ctx = cycle_ctx
        self._skill_choices = sorted(set(str(x) for x in (skill_choices or []) if str(x).strip()))
        self.clauses = []
        self.result_step = None
        self._updating = False
        self._cur_idx = -1
        if step:
            full = ("*" if step.get("no_gcd") else "") + str(step.get("expr") or "")
            ng, cl = E.split_condition_clauses(full)
            self.clauses = [list(x) for x in cl]
            init_skill = step.get("skill") or ""
            init_no_gcd = bool(step.get("no_gcd") if "no_gcd" in step else ng)
        else:
            init_skill = ""
            init_no_gcd = False
        v = QVBoxLayout(self)
        v.setContentsMargins(16, 14, 16, 14)
        v.setSpacing(10)

        top = QFrame()
        top.setObjectName("card")
        tl = QGridLayout(top)
        tl.setContentsMargins(12, 10, 12, 10)
        tl.setHorizontalSpacing(10)
        tl.setVerticalSpacing(8)
        tl.addWidget(QLabel("技能名称"), 0, 0)
        self.cb_skill = QComboBox()
        self.cb_skill.setEditable(True)
        for s in self._skill_choices:
            self.cb_skill.addItem(s)
        self.cb_skill.setEditText(init_skill)
        self.cb_skill.setInsertPolicy(QComboBox.NoInsert)
        self.cb_skill.setMinimumWidth(260)
        try:
            _sc = QCompleter(self.cb_skill.model(), self.cb_skill)
            _sc.setCaseSensitivity(Qt.CaseInsensitive)
            _sc.setFilterMode(Qt.MatchContains)
            self.cb_skill.setCompleter(_sc)
        except Exception:
            pass
        tl.addWidget(self.cb_skill, 0, 1)
        self.cb_gcd = QCheckBox("此技能有公共冷却时间（GCD）")
        self.cb_gcd.setChecked(not init_no_gcd)
        self.cb_gcd.setToolTip(
            "勾选说明：取消勾选 = “此技能不需公共冷却时间（GCD）”，\n"
            "表达式会加 * 前缀；英勇打击/顺劈斩/攻击/饰品等无GCD 技能可在 GCD 中继续施放。")
        tl.addWidget(self.cb_gcd, 0, 2)
        tl.setColumnStretch(1, 1)
        v.addWidget(top)

        hint = QLabel("取消勾选“有公共冷却时间(GCD)”= 不占公共GCD（此技能不需公共冷却时间），"
                      "用于英勇打击 / 顺劈斩 / 重殴 / 猛禽一击 / 攻击 / 自动射击 / 饰品 / 手套 / 药水等。")
        hint.setObjectName("muted")
        hint.setWordWrap(True)
        v.addWidget(hint)

        ecard = QFrame()
        ecard.setObjectName("card")
        el = QVBoxLayout(ecard)
        el.setContentsMargins(12, 10, 12, 10)
        el.setSpacing(8)
        eh = QHBoxLayout()
        et = QLabel("条件表达式（点击“添加表达式”从列表选择，自动显示中文说明）")
        et.setObjectName("cardTitle")
        eh.addWidget(et)
        eh.addStretch(1)
        el.addLayout(eh)
        self.tbl = QTableWidget(0, 3)
        self.tbl.setObjectName("stepTable")
        self.tbl.setHorizontalHeaderLabels(["连接", "中文说明", "原始表达式"])
        self.tbl.verticalHeader().setVisible(False)
        self.tbl.verticalHeader().setDefaultSectionSize(28)
        self.tbl.setShowGrid(False)
        self.tbl.setAlternatingRowColors(True)
        self.tbl.setSelectionBehavior(QAbstractItemView.SelectRows)
        self.tbl.setSelectionMode(QAbstractItemView.SingleSelection)
        self.tbl.setEditTriggers(QAbstractItemView.NoEditTriggers)
        th = self.tbl.horizontalHeader()
        th.setHighlightSections(False)
        th.setFixedHeight(28)
        th.setSectionResizeMode(0, QHeaderView.Fixed)
        th.setSectionResizeMode(1, QHeaderView.Stretch)
        th.setSectionResizeMode(2, QHeaderView.Interactive)
        self.tbl.setColumnWidth(0, 54)
        self.tbl.setColumnWidth(2, 300)
        self.tbl.cellDoubleClicked.connect(lambda *_: self._edit_selected())
        el.addWidget(self.tbl, 1)
        row = QHBoxLayout()
        row.setSpacing(6)
        for text, icon, fn in [
            ("添加表达式…", "plus", self._add_clause),
            ("编辑选中…（双击）", "edit", self._edit_selected),
            ("删除选中", "trash", self._del_selected),
            ("上移", "arrow-up", lambda: self._move_selected(-1)),
            ("下移", "arrow-down", lambda: self._move_selected(1)),
            ("切换 且/或", "refresh", self._toggle_join),
        ]:
            b = make_btn(text, icon)
            b.clicked.connect(fn)
            row.addWidget(b)
        row.addStretch(1)
        el.addLayout(row)

        rawrow = QHBoxLayout()
        rawrow.setSpacing(8)
        rawrow.addWidget(QLabel("判断条件表达式"))
        self.ed_raw = QLineEdit()
        self.ed_raw.setFont(QFont("Consolas", 10))
        self.ed_raw.setPlaceholderText("可直接修改原始表达式；以 * 开头表示不需公共GCD")
        rawrow.addWidget(self.ed_raw, 1)
        el.addLayout(rawrow)
        prio = QLabel("优先级：且(&) 高于 或(|)。要写「C 且（A 或 B）」请写 C&(A|B)（也支持 C&&(A||B)）；"
                      "需要分组时用英文括号，中文括号不参与运算。")
        prio.setObjectName("muted")
        prio.setWordWrap(True)
        el.addWidget(prio)

        self.lb_desc = QLabel("表达式解释：—")
        self.lb_desc.setWordWrap(True)
        self.lb_desc.setStyleSheet("color: #ffd166; background: #0c0a07; border: 1px solid #3d2f18; padding: 8px;")
        el.addWidget(self.lb_desc)
        v.addWidget(ecard, 1)

        bot = QHBoxLayout()
        self.lb_status = QLabel("")
        self.lb_status.setObjectName("infoLabel")
        bot.addWidget(self.lb_status, 1)
        btn_cancel = make_btn("取消")
        btn_ok = make_btn("确定", "check", "primary", "#ffffff")
        bot.addWidget(btn_cancel)
        bot.addWidget(btn_ok)
        v.addLayout(bot)

        btn_cancel.clicked.connect(self.reject)
        btn_ok.clicked.connect(self._on_ok)
        self.cb_gcd.toggled.connect(lambda *_: self._update_preview())
        self.ed_raw.editingFinished.connect(self._on_raw_edited)
        self._refresh_table()

    def _body(self):
        return E.compose_condition(False, self.clauses)

    def _full_raw(self):
        body = self._body()
        return ("*" + body) if (not self.cb_gcd.isChecked() and body) else body

    def _refresh_table(self):
        self._updating = True
        try:
            self.tbl.blockSignals(True)
            self.tbl.setRowCount(len(self.clauses))
            for i, (join, raw) in enumerate(self.clauses):
                c0 = QTableWidgetItem("—" if i == 0 else (join or "且"))
                c0.setTextAlignment(Qt.AlignCenter)
                c1 = QTableWidgetItem(E.describe_expr(raw, cycle=self.cycle_ctx))
                c2 = QTableWidgetItem(str(raw))
                c2.setFont(QFont("Consolas", 10))
                c0.setForeground(QColor("#a39374"))
                c1.setForeground(QColor("#f0e3c6"))
                c2.setForeground(QColor("#cdbb93"))
                c1.setToolTip(str(raw))
                self.tbl.setItem(i, 0, c0)
                self.tbl.setItem(i, 1, c1)
                self.tbl.setItem(i, 2, c2)
            if 0 <= self._cur_idx < len(self.clauses):
                self.tbl.selectRow(self._cur_idx)
        finally:
            self.tbl.blockSignals(False)
            self._updating = False
        self._update_preview()

    def _update_preview(self):
        if self._updating:
            return
        full = self._full_raw()
        self.ed_raw.blockSignals(True)
        self.ed_raw.setText(full)
        self.ed_raw.blockSignals(False)
        body = self._body()
        if not body:
            self.lb_desc.setText("表达式解释：未设置条件（总是成立；建议至少添加一条条件）")
            self.lb_status.setText("")
            return
        try:
            E.parse_expr(body)
            ok = True
        except Exception as ex:
            ok = False
            self.lb_desc.setText("表达式有误：%s" % ex)
            self.lb_status.setText("表达式有误：%s" % ex)
            return
        if ok:
            self.lb_desc.setText("表达式解释：" + E.describe_expr(full, cycle=self.cycle_ctx))
            self.lb_status.setText("")

    def _selected(self):
        idx = self.tbl.currentRow()
        if idx is None or idx >= len(self.clauses) or idx < 0:
            # 视觉选中行可能没设 currentRow
            rows = self.tbl.selectionModel().selectedRows() if self.tbl.selectionModel() else []
            idx = rows[0].row() if rows else -1
        return idx

    def _add_clause(self):
        dlg = ExprPickerDialog(self, cycle_ctx=self.cycle_ctx, skill_choices=self._skill_choices,
                               title="添加表达式")
        if dlg.exec() == QDialog.Accepted and dlg.result_dsl:
            self.clauses.append(["且" if self.clauses else "", dlg.result_dsl])
            self._cur_idx = len(self.clauses) - 1
            self._refresh_table()

    def _edit_selected(self):
        idx = self._selected()
        if idx < 0:
            msg_info(self, "提示", "请先选中一条表达式")
            return
        raw = self.clauses[idx][1]
        info = atom_from_dsl(raw)
        if info:
            dlg = ExprPickerDialog(self, cycle_ctx=self.cycle_ctx, initial=info,
                                   skill_choices=self._skill_choices, title="编辑表达式")
            if dlg.exec() == QDialog.Accepted and dlg.result_dsl:
                self.clauses[idx][1] = dlg.result_dsl
                self._cur_idx = idx
                self._refresh_table()
        else:
            self._edit_complex_clause(idx)

    def _edit_complex_clause(self, idx):
        dlg = QDialog(self)
        dlg.setWindowTitle("编辑复合表达式")
        dlg.resize(680, 260)
        apply_dark_title(dlg)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(16, 14, 16, 14)
        v.setSpacing(8)
        v.addWidget(QLabel("该条是复合表达式（含 且/或/分组），可直接修改原始表达式：\n"
                           "优先级：且(&) 高于 或(|)，例如 C&(A|B) 表示 C 且（A 或 B）。"))
        ed = QLineEdit(self.clauses[idx][1])
        ed.setFont(QFont("Consolas", 10))
        v.addWidget(ed)
        lb = QLabel("")
        lb.setWordWrap(True)
        lb.setStyleSheet("color: #ffd166;")
        v.addWidget(lb)
        bot = QHBoxLayout()
        bot.addStretch(1)
        bc = make_btn("取消")
        bo = make_btn("确定", "check", "primary", "#ffffff")
        bot.addWidget(bc)
        bot.addWidget(bo)
        v.addLayout(bot)

        def upd():
            txt = ed.text().strip()
            try:
                E.parse_expr(txt)
                lb.setText("表达式解释：" + E.describe_expr(txt, cycle=self.cycle_ctx))
            except Exception as ex:
                lb.setText("表达式有误：%s" % ex)

        ed.textChanged.connect(upd)
        upd()
        bc.clicked.connect(dlg.reject)

        def ok():
            txt = ed.text().strip()
            try:
                E.parse_expr(txt)
            except Exception as ex:
                msg_warn(dlg, "表达式有误", str(ex))
                return
            self.clauses[idx][1] = txt
            self._cur_idx = idx
            dlg.accept()

        bo.clicked.connect(ok)
        apply_dark_title(dlg)
        if dlg.exec() == QDialog.Accepted:
            self._refresh_table()

    def _del_selected(self):
        idx = self._selected()
        if idx < 0:
            return
        del self.clauses[idx]
        self._cur_idx = min(idx, len(self.clauses) - 1)
        self._refresh_table()

    def _move_selected(self, delta):
        idx = self._selected()
        j = idx + delta
        if idx < 0 or j < 0 or j >= len(self.clauses):
            return
        self.clauses[idx], self.clauses[j] = self.clauses[j], self.clauses[idx]
        self._cur_idx = j
        self._refresh_table()

    def _toggle_join(self):
        idx = self._selected()
        if idx <= 0:
            msg_info(self, "提示", "第一条表达式前面不需要连接词；请选中第 2 条及之后的表达式")
            return
        self.clauses[idx][0] = "或" if self.clauses[idx][0] != "或" else "且"
        self._cur_idx = idx
        self._refresh_table()

    def _on_raw_edited(self):
        text = self.ed_raw.text().strip()
        no_gcd = False
        body = text
        while body.startswith("*"):
            no_gcd = True
            body = body[1:].strip()
        self.cb_gcd.blockSignals(True)
        self.cb_gcd.setChecked(not no_gcd)
        self.cb_gcd.blockSignals(False)
        try:
            E.parse_expr(body)
            ok = True
        except Exception:
            ok = False
        if ok and body:
            _ng, cl = E.split_condition_clauses(body)
            self.clauses = [list(x) for x in cl]
        elif not body:
            self.clauses = []
        else:
            self.clauses = [["", body]]
        self._cur_idx = 0 if self.clauses else -1
        self._refresh_table()

    def _on_ok(self):
        skill = self.cb_skill.currentText().strip()
        if not skill:
            msg_warn(self, "提示", "请填写技能名称")
            return
        body = self._body()
        if body:
            try:
                E.parse_expr(body)
            except Exception as ex:
                msg_warn(self, "表达式有误", str(ex))
                return
        self.result_step = {"skill": skill, "expr": body, "no_gcd": not self.cb_gcd.isChecked()}
        self.accept()


# --------------------------------------------------------------------------- #
# 样式表
# --------------------------------------------------------------------------- #
def logo_pixmap(size=44):
    """品牌 Logo：使用游戏官方 Logo（gui/theme/logo_*.png），缺失时回退程序图标。"""
    for p in (LOGO_PATH, ICON_PATH):
        if os.path.isfile(p):
            pm = QPixmap(p)
            if not pm.isNull():
                return pm.scaled(int(size), int(size), Qt.KeepAspectRatio, Qt.SmoothTransformation)
    return svg_pixmap("zap", "#d9b45b", int(size))


def _build_qss():
    theme = THEME_DIR.replace("\\", "/")
    return r"""
QWidget {
    font-family: "ZYHei_FRIZQT";
    font-size: 10pt;
    color: #e9dcc0;
}
QWidget#root {
    background-color: #080604;
    border: 12px solid transparent;
    border-image: url("@THEME@/frame_gold.png") 32 32 32 32 stretch;
}

QFrame#topbar {
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #1b150e, stop:0.55 #120e09, stop:1 #0d0a07);
    border-bottom: 1px solid #5a4524;
}
QLabel#brandTitle { font-size: 16pt; font-weight: bold; color: #ffd100; }
QLabel#brandSub { font-size: 8pt; color: #a38f68; }
QLabel#pageTitle {
    font-size: 13pt; font-weight: bold; color: #ffe07a;
    border: 10px solid transparent;
    border-image: url("@THEME@/header_gold.png") 12 24 12 24 stretch;
    padding: 0px 12px 0px 12px;
}
QLabel#pageSub { font-size: 9pt; color: #a39374; }
QLabel#muted { color: #a39374; font-size: 9pt; }
QLabel#cardTitle { font-size: 11pt; font-weight: bold; color: #f2d27a; }
QLabel#detailName { font-size: 11pt; font-weight: bold; color: #ffd100; }
QLabel#fieldLabel { color: #b9a780; font-size: 9pt; }
QLabel#actionLabel { color: #ffe9a8; font-size: 10pt; font-weight: bold; }
QLabel#monoLabel { font-family: Consolas; color: #e6c980; }
QLabel#infoLabel { color: #a39374; font-size: 9pt; }
QLabel#infoLabel[state="ok"] { color: #8fdd76; }
QLabel#infoLabel[state="err"] { color: #ff7c6b; }
QLabel[status="ok"] { color: #8fdd76; }
QLabel[status="warn"] { color: #ffc84a; }
QLabel[status="bad"] { color: #ff7c6b; }
QLabel[chip="true"] {
    background: #1a140c; border: 1px solid #4d3b1e; border-radius: 2px;
    padding: 2px 8px; font-size: 9pt; color: #d6c397;
}
QLabel[chip="ok"] {
    background: #14210e; border: 1px solid #476b2a; border-radius: 2px;
    padding: 2px 8px; font-size: 9pt; color: #8fdd76;
}
QLabel[chip="warn"] {
    background: #241a0b; border: 1px solid #6d5120; border-radius: 2px;
    padding: 2px 8px; font-size: 9pt; color: #ffc84a;
}
QLabel[chip="err"] {
    background: #251210; border: 1px solid #6e2e24; border-radius: 2px;
    padding: 2px 8px; font-size: 9pt; color: #ff7c6b;
}

QLabel#connPill {
    border-radius: 2px; padding: 4px 11px; font-size: 9pt; font-weight: bold;
    border: 1px solid #4d3b1e; background: #120e09; color: #b7a37b;
}
QLabel#connPill[state="on"] {
    border: 1px solid #476b2a; background: #14210e; color: #8fdd76;
}

QFrame#card {
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #15110b, stop:1 #0e0b08);
    border: 1px solid #44341a;
    border-top: 1px solid #5d4825;
    border-radius: 2px;
}
QFrame#statusBox { background: #0a0806; border: 1px solid #3d2f18; border-radius: 2px; }
QFrame#runtimeStrip {
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #1c150c, stop:1 #120e09);
    border: 1px solid #5d4620; border-radius: 2px;
}
QFrame#paramCard { background: #0c0a07; border: 1px solid #3d2f18; border-radius: 2px; }
QFrame#paramCard:hover { border: 1px solid #8a6a2f; }
QLabel#paramName { color: #b9a780; font-size: 9pt; }
QLabel#paramId { color: #6f6452; font-size: 8pt; font-family: Consolas; }
QLabel#paramValue { color: #ffe9a8; font-size: 16pt; font-weight: bold; }

QPushButton {
    border: 5px solid transparent;
    border-image: url("@THEME@/btn_dark_up.png") 7 12 7 12 stretch;
    padding: 2px 8px;
    color: #e6cf94;
    font-size: 10pt;
    font-weight: bold;
    min-height: 22px;
}
QPushButton:hover {
    border-image: url("@THEME@/btn_dark_hover.png") 7 12 7 12 stretch;
    color: #ffd100;
}
QPushButton:pressed {
    border-image: url("@THEME@/btn_dark_down.png") 7 12 7 12 stretch;
    color: #ffd100;
}
QPushButton:disabled {
    border-image: url("@THEME@/btn_dark_disabled.png") 7 12 7 12 stretch;
    color: #8b8170;
}
QPushButton[variant="primary"], QPushButton[variant="success"], QPushButton[variant="danger"] {
    border-image: url("@THEME@/btn_primary_up.png") 7 12 7 12 stretch;
    color: #ffd100;
}
QPushButton[variant="primary"]:hover, QPushButton[variant="success"]:hover, QPushButton[variant="danger"]:hover {
    border-image: url("@THEME@/btn_primary_hover.png") 7 12 7 12 stretch;
    color: #fff0b8;
}
QPushButton[variant="primary"]:pressed, QPushButton[variant="success"]:pressed, QPushButton[variant="danger"]:pressed {
    border-image: url("@THEME@/btn_primary_down.png") 7 12 7 12 stretch;
    color: #ffe07a;
}
QPushButton[variant="primary"]:disabled, QPushButton[variant="success"]:disabled, QPushButton[variant="danger"]:disabled {
    border-image: url("@THEME@/btn_primary_disabled.png") 7 12 7 12 stretch;
    color: #9a958a;
}
QPushButton[variant="ghost"] {
    border: none; border-image: none; background: transparent;
    color: #cdb98c; padding: 6px 10px; font-weight: normal;
}
QPushButton[variant="ghost"]:hover {
    background: #1c150d; border: 1px solid #5a4524; padding: 5px 9px; color: #ffd100;
}
QPushButton[variant="ghost"]:pressed { background: #0f0c08; padding: 6px 10px; }
QPushButton[variant="ghost"]:disabled {
    color: #6b6252; border: none; background: transparent; padding: 6px 10px;
}
QPushButton#iconBtn {
    border: 4px solid transparent;
    border-image: url("@THEME@/btn_dark_up.png") 7 12 7 12 stretch;
    padding: 0px;
}
QPushButton#iconBtn:hover { border-image: url("@THEME@/btn_dark_hover.png") 7 12 7 12 stretch; }
QPushButton#navBtn {
    border: 6px solid transparent;
    border-image: url("@THEME@/tab_inactive.png") 8 12 6 12 stretch;
    padding: 3px 14px 6px 14px;
    color: #cdb98c;
    font-size: 10pt;
    font-weight: normal;
    background: transparent;
}
QPushButton#navBtn:hover { color: #ffd100; border-image: url("@THEME@/tab_inactive.png") 8 12 6 12 stretch; }
QPushButton#navBtn:checked {
    border-image: url("@THEME@/tab_active.png") 8 12 6 12 stretch;
    color: #ffd100; font-weight: bold;
}

QLineEdit, QComboBox {
    background: #070605; border: 1px solid #4a381c; border-radius: 2px;
    padding: 6px 9px; color: #f1e4c8; min-height: 18px;
    selection-background-color: #7a2e20; selection-color: #fff2cf;
}
QLineEdit:hover, QComboBox:hover { border-color: #6d5327; }
QLineEdit:focus, QComboBox:focus { border: 1px solid #c39a45; background: #0b0906; }
QLineEdit:disabled { color: #6f6452; background: #0c0a07; }
QComboBox::drop-down { border: none; width: 24px; }
QComboBox::down-arrow { image: url("@THEME@/combo_arrow.png"); width: 14px; height: 14px; }
QComboBox QAbstractItemView {
    background-color: #100d09; color: #e9dcc0; border: 1px solid #6b5226;
    selection-background-color: #3e2e12; selection-color: #ffe6a3; outline: 0;
    padding: 0px; margin: 0px;
}
QComboBoxPrivateContainer {
    background-color: #100d09; border: 1px solid #6b5226; margin: 0px; padding: 0px;
}
QComboBox QAbstractItemView::item {
    background-color: #100d09; color: #e9dcc0; border: none;
    min-height: 26px; padding: 4px 8px;
}
QComboBox QAbstractItemView::item:hover { background-color: #221a0f; color: #ffd100; }
QComboBox QAbstractItemView::item:selected { background-color: #3e2e12; color: #ffe6a3; }

QTabWidget::pane {
    border: 1px solid #44341a; background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #15110b, stop:1 #0e0b08);
    top: -1px;
}
QTabBar::tab {
    background: #120e09; color: #b9a780; border: 1px solid #44341a; border-bottom: none;
    padding: 6px 16px; margin-right: 3px; font-size: 10pt;
}
QTabBar::tab:hover { color: #ffd100; background: #1c150d; }
QTabBar::tab:selected {
    background: #2a1e0c; color: #ffd100; font-weight: bold; border-color: #9a7732;
}

QListWidget { background: transparent; border: none; outline: 0; padding: 2px; }
QListWidget::item {
    height: 42px; padding-left: 10px; border-radius: 2px; margin: 2px 3px;
    color: #d9c9a6; font-size: 10.5pt; border: 1px solid transparent;
}
QListWidget::item:hover { background: #1c150d; color: #ffe6a3; border: 1px solid #4a381c; }
QListWidget::item:selected {
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #4a3413, stop:1 #2a1e0c);
    color: #ffffff; border: 1px solid #9a7732;
}

QTableWidget {
    background: transparent; alternate-background-color: #0f0c08; border: none;
    gridline-color: transparent; outline: 0; color: #e3d5b8;
    selection-background-color: #3a2b11; selection-color: #ffe6a3;
}
QTableWidget::item { padding: 5px 8px; border: none; }
QTableWidget::item:selected { background: #3a2b11; color: #ffe6a3; }
QTableView::indicator, QTableWidget::indicator {
    width: 18px; height: 18px; image: url("@THEME@/check_off.png");
}
QTableView::indicator:checked, QTableWidget::indicator:checked { image: url("@THEME@/check_on.png"); }
QHeaderView { background: transparent; }
QHeaderView::section {
    background: qlineargradient(x1:0, y1:0, x2:0, y2:1, stop:0 #1e1710, stop:1 #17120c);
    color: #d3b97a; border: none;
    border-bottom: 1px solid #5a4524;
    border-right: 1px solid #2f2413;
    padding: 8px 8px;
    font-family: "ZYHei_FRIZQT"; font-size: 9pt; font-weight: bold;
}
QTableCornerButton::section { background: #17120c; border: none; }
QTableWidget#stepTable { font-family: Consolas; }
QTableWidget#keyTable { font-family: "ZYHei_FRIZQT"; }

QPlainTextEdit {
    background: #070605; border: 1px solid #3d2f18; border-radius: 2px;
    padding: 8px; color: #e3d5b8;
    selection-background-color: #7a2e20; selection-color: #fff2cf;
}
QPlainTextEdit#codeEditor { font-family: Consolas; font-size: 10pt; padding: 0px; }
QPlainTextEdit#logView {
    font-family: Consolas; font-size: 9pt; padding: 8px; border: none;
    background: #080604; color: #cfc0a0;
}

QTextBrowser#helpView {
    background: #0d0b08; border: 1px solid #3d2f18; border-radius: 2px;
    padding: 4px; color: #e3d5b8;
}

QScrollArea { background: transparent; border: none; }
QWidget#scrollViewport { background: transparent; }
QWidget#scrollContent { background: transparent; }
QSplitter::handle { background: transparent; }
QSplitter::handle:vertical { height: 8px; }
QSplitter::handle:horizontal { width: 8px; }

QScrollBar:vertical {
    background: #0a0806; width: 16px; margin: 16px 0px 16px 0px;
    border-left: 1px solid #2f2413;
}
QScrollBar::handle:vertical {
    border: 4px solid transparent;
    border-image: url("@THEME@/scroll_knob.png") 5 5 5 5 stretch;
    min-height: 22px; margin: 0px 1px 0px 1px;
}
QScrollBar::add-line:vertical {
    border-image: url("@THEME@/scroll_down.png") 6 6 6 6 stretch;
    height: 16px; subcontrol-position: bottom; subcontrol-origin: margin;
}
QScrollBar::sub-line:vertical {
    border-image: url("@THEME@/scroll_up.png") 6 6 6 6 stretch;
    height: 16px; subcontrol-position: top; subcontrol-origin: margin;
}
QScrollBar::add-page:vertical, QScrollBar::sub-page:vertical { background: transparent; }
QScrollBar:horizontal {
    background: #0a0806; height: 16px; margin: 0px 16px 0px 16px;
    border-top: 1px solid #2f2413;
}
QScrollBar::handle:horizontal {
    border: 4px solid transparent;
    border-image: url("@THEME@/scroll_knob.png") 5 5 5 5 stretch;
    min-width: 22px; margin: 1px 0px 1px 0px;
}
QScrollBar::add-line:horizontal, QScrollBar::sub-line:horizontal { width: 0px; }
QScrollBar::add-page:horizontal, QScrollBar::sub-page:horizontal { background: transparent; }

QFrame#statusbar { background: #0b0906; border-top: 1px solid #3d2f18; }
QFrame#sep { background: #3d2f18; max-height: 1px; min-height: 1px; border: none; }
QFrame#vsep { background: #3d2f18; max-width: 1px; min-width: 1px; border: none; }

QDialog {
    background-color: #0b0907;
    border: 12px solid transparent;
    border-image: url("@THEME@/frame_gold.png") 32 32 32 32 stretch;
}
QMessageBox { background-color: #100d09; border: 1px solid #6b5226; border-image: none; }
QMessageBox QLabel { color: #e9dcc0; font-size: 10pt; }
QMessageBox QPushButton { min-width: 76px; }
QToolTip {
    background-color: #0d0b08; color: #f0e3c6;
    border: 4px solid transparent;
    border-image: url("@THEME@/tooltip_frame.png") 16 16 16 16 stretch;
    padding: 3px 7px;
}
""".replace("@THEME@", theme)


QSS = _build_qss()

# --------------------------------------------------------------------------- #
# 图标（内联 SVG，无第三方资源依赖）
# --------------------------------------------------------------------------- #
_SVG = {
    "list": '<line x1="8" y1="6" x2="21" y2="6"/><line x1="8" y1="12" x2="21" y2="12"/><line x1="8" y1="18" x2="21" y2="18"/><line x1="3" y1="6" x2="3.01" y2="6"/><line x1="3" y1="12" x2="3.01" y2="12"/><line x1="3" y1="18" x2="3.01" y2="18"/>',
    "settings": '<line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/>',
    "activity": '<polyline points="22 12 18 12 15 21 9 3 6 12 2 12"/>',
    "help": '<circle cx="12" cy="12" r="10"/><path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3"/><line x1="12" y1="17" x2="12.01" y2="17"/>',
    "play": '<polygon points="6 3 20 12 6 21 6 3"/>',
    "stop": '<rect x="5" y="5" width="14" height="14" rx="2"/>',
    "plus": '<line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/>',
    "edit": '<path d="M11 4H4a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2v-7"/><path d="M18.5 2.5a2.121 2.121 0 0 1 3 3L12 15l-4 1 1-4 9.5-9.5z"/>',
    "trash": '<polyline points="3 6 5 6 21 6"/><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>',
    "key": '<circle cx="7.5" cy="15.5" r="5.5"/><path d="M21 2l-9.6 9.6"/><path d="M15.5 7.5l3 3L22 7l-3-3"/>',
    "code": '<polyline points="16 18 22 12 16 6"/><polyline points="8 6 2 12 8 18"/>',
    "refresh": '<polyline points="23 4 23 10 17 10"/><polyline points="1 20 1 14 7 14"/><path d="M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15"/>',
    "folder": '<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>',
    "upload": '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="17 8 12 3 7 8"/><line x1="12" y1="3" x2="12" y2="15"/>',
    "search": '<circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/>',
    "check": '<polyline points="20 6 9 17 4 12"/>',
    "copy": '<rect x="9" y="9" width="13" height="13" rx="2" ry="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
    "link": '<path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/>',
    "info": '<circle cx="12" cy="12" r="10"/><line x1="12" y1="16" x2="12" y2="12"/><line x1="12" y1="8" x2="12.01" y2="8"/>',
    "save": '<path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z"/><polyline points="17 21 17 13 7 13 7 21"/><polyline points="7 3 7 8 15 8"/>',
    "zap": '<polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/>',
    "close": '<line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/>',
}


def svg_pixmap(name, color="#cbd5e1", size=18):
    body = _SVG.get(name, _SVG["info"])
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24" '
        'fill="none" stroke="%s" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round">'
        '%s</svg>' % (color, body)
    )
    renderer = QSvgRenderer(QByteArray(svg.encode("utf-8")))
    pm = QPixmap(size, size)
    pm.fill(Qt.transparent)
    p = QPainter(pm)
    renderer.render(p, QRectF(0, 0, size, size))
    p.end()
    return pm


def make_icon(name, color="#cbd5e1"):
    icon = QIcon()
    for s in (16, 20, 24, 32):
        icon.addPixmap(svg_pixmap(name, color, s))
    return icon


def circle_icon(color, size=10):
    pm = QPixmap(size, size)
    pm.fill(Qt.transparent)
    p = QPainter(pm)
    p.setRenderHint(QPainter.Antialiasing)
    p.setPen(Qt.NoPen)
    p.setBrush(QColor(color))
    p.drawEllipse(1, 1, size - 2, size - 2)
    p.end()
    return QIcon(pm)


# 职业徽章图形（24x24 线性图标，与职业色组合渲染，不依赖外部图片）
CLASS_ICON_SVGS = {
    "WARRIOR": '<path d="M4 4l12 12"/><path d="M20 4L8 16"/><path d="M15 18l4 4"/><path d="M9 18l-4 4"/><path d="M17 20l3-3"/><path d="M7 20l-3-3"/>',
    "PALADIN": '<path d="M5 20l9-9"/><path d="M11 5l8 8-3 3-8-8z"/><path d="M8.5 13.5l3 3"/>',
    "HUNTER": '<path d="M5 4c7 2 11 6 15 15"/><path d="M5 4l15 15"/><path d="M3 21L18 6"/><path d="M13.5 6H18v4.5"/>',
    "ROGUE": '<path d="M5 19L18 6l1-4-4 1L2 16z"/><path d="M8 21l-4-4"/><path d="M4 13l6 6"/>',
    "PRIEST": '<ellipse cx="12" cy="7" rx="3.2" ry="4"/><path d="M12 11v11"/><path d="M7 13h10"/>',
    "DEATHKNIGHT": '<path d="M12 2a8 8 0 0 0-8 8c0 3 1.8 5.3 4 6.5V20h8v-3.5c2.2-1.2 4-3.5 4-6.5a8 8 0 0 0-8-8z"/><circle cx="9" cy="11" r="1.5"/><circle cx="15" cy="11" r="1.5"/><path d="M10 20v-3M14 20v-3"/>',
    "SHAMAN": '<polygon points="13 2 4 14 11 14 10 22 20 10 13 10 13 2"/>',
    "MAGE": '<path d="M10 3l1.8 5.2L17 10l-5.2 1.8L10 17l-1.8-5.2L3 10l5.2-1.8z"/><path d="M18 14l.8 2.2L21 17l-2.2.8L18 20l-.8-2.2L15 17l2.2-.8z"/>',
    "WARLOCK": '<path d="M12 2c1.5 4.5 6 6.5 6 11.5a6 6 0 0 1-12 0c0-2.5 1.2-4 2.6-5.4.4 1.4 1.2 2.2 2.4 2.6C11.4 8 10.8 5 12 2z"/>',
    "DRUID": '<circle cx="7" cy="7.5" r="1.7"/><circle cx="12" cy="5.5" r="1.7"/><circle cx="17" cy="7.5" r="1.7"/><circle cx="19.5" cy="12.5" r="1.7"/><circle cx="4.5" cy="12.5" r="1.7"/><path d="M12 11.5c3.3 0 6 2.3 6 5 0 2.3-2.1 4-6 4s-6-1.7-6-4c0-2.7 2.7-5 6-5z"/>',
    "MONK": '<circle cx="12" cy="12" r="8"/><path d="M8 12h8M12 8v8"/>',
    "DEMONHUNTER": '<path d="M4 4c3 1 5 3 6 6"/><path d="M20 4c-3 1-5 3-6 6"/><path d="M5 14c2-3 5-4 7-4s5 1 7 4c-2 3-5 4-7 4s-5-1-7-4z"/><circle cx="12" cy="14" r="1.8"/>',
    "BARBARIAN": '<path d="M5 20L17 8"/><path d="M12 3c4 0 7 2 9 5l-5 5-6-6z"/><path d="M8 10C6 11 4 11 2 9l3-2 3 1"/>',
    "WITCHDOCTOR": '<path d="M5 4h14v8c0 5-3 8-7 8s-7-3-7-8z"/><circle cx="9" cy="10" r="1.4"/><circle cx="15" cy="10" r="1.4"/><path d="M10 15h4"/>',
    "FELSWORN": '<path d="M4 3c3 1 5.5 3.5 6.5 7"/><path d="M20 3c-3 1-5.5 3.5-6.5 7"/><path d="M4.5 14c2-3 4.8-4.5 7.5-4.5s5.5 1.5 7.5 4.5c-2 3-4.8 4.5-7.5 4.5s-5.5-1.5-7.5-4.5z"/><circle cx="12" cy="14" r="2"/>',
    "WITCHHUNTER": '<circle cx="12" cy="12" r="7"/><circle cx="12" cy="12" r="2.2"/><path d="M12 2v4M12 18v4M2 12h4M18 12h4"/>',
    "STORMBRINGER": '<path d="M7 14.5a4 4 0 0 1 .6-8 5.2 5.2 0 0 1 9.8 1.3 3.6 3.6 0 0 1 .4 7H7z"/><path d="M12 14l-2 4h3l-2 4"/>',
    "KNIGHTOFXOROTH": '<path d="M12 3l8 3v6c0 5-4 8-8 9-4-1-8-4-8-9V6z"/><path d="M12 7v9M9 10.5h6"/>',
    "GUARDIAN": '<path d="M12 3l8 3v6c0 5-4 8-8 9-4-1-8-4-8-9V6z"/><path d="M9 12l2.2 2.2L15.5 10"/>',
    "TEMPLAR": '<path d="M5 20l9-9"/><path d="M11 5l8 8-3 3-8-8z"/><path d="M8.5 13.5l3 3"/>',
    "BLOODMAGE": '<path d="M12 2.5c3.5 5 6.5 8 6.5 12a6.5 6.5 0 0 1-13 0c0-4 3-7 6.5-12z"/><path d="M9.5 14.5c0 1.5 1.1 2.5 2.5 2.5"/>',
    "RANGER": '<path d="M5 4c7 2 11 6 15 15"/><path d="M5 4l15 15"/><path d="M3 21L18 6"/><path d="M13.5 6H18v4.5"/>',
    "CHRONOMANCER": '<path d="M6 3h12M6 21h12M7 3c0 4 2 6 5 9-3 3-5 5-5 9M17 3c0 4-2 6-5 9 3 3 5 5 5 9"/>',
    "NECROMANCER": '<path d="M12 2a8 8 0 0 0-8 8c0 3 1.8 5.3 4 6.5V20h8v-3.5c2.2-1.2 4-3.5 4-6.5a8 8 0 0 0-8-8z"/><circle cx="9" cy="11" r="1.5"/><circle cx="15" cy="11" r="1.5"/><path d="M10 20v-3M14 20v-3"/>',
    "PYROMANCER": '<circle cx="12" cy="14" r="5"/><path d="M12 2c2 2.5 3 5 2.5 7.5"/><path d="M8 11c1-1.8 2.4-3 4.5-3.5"/>',
    "CULTIST": '<path d="M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12z"/><circle cx="12" cy="12" r="3"/>',
    "STARCALLER": '<polygon points="12 2 15 9 22 9.5 17 14 18.5 21 12 17.5 5.5 21 7 14 2 9.5 9 9 12 2"/>',
    "SUNCLERIC": '<circle cx="12" cy="12" r="4"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3M4.9 4.9L7 7M17 17l2.1 2.1M19.1 4.9L17 7M7 17l-2.1 2.1"/>',
    "TINKER": '<path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"/>',
    "VENOMANCER": '<path d="M9 3h6M10 3v6L4.5 18a2 2 0 0 0 1.8 3h11.4a2 2 0 0 0 1.8-3L14 9V3"/><path d="M7.5 15h9"/>',
    "REAPER": '<path d="M4 21L18 5"/><path d="M19 4c-5-2-11 0-15 5 4-2 8-3 12-2"/>',
    "PRIMALIST": '<path d="M5 19c0-8 5-13 14-14 1 9-4 15-12 15-1 0-2-.4-2-1z"/><path d="M5 19c3-5 7-8 12-10"/>',
    "RUNEMASTER": '<polygon points="12 2 21 12 12 22 3 12 12 2"/><path d="M12 7v10M9 10l3-3 3 3"/>',
}

_CLASS_ICON_CACHE = {}


def class_icon(token, size=24):
    """职业图标：优先读取游戏官方职业图标（gui/class_icons/<TOKEN>.png），缺失时回退内置 SVG 徽章。"""
    key = (token, int(size))
    if key in _CLASS_ICON_CACHE:
        return _CLASS_ICON_CACHE[key]
    size = int(size)
    path = os.path.join(CLASS_ICON_DIR, token + ".png")
    if os.path.isfile(path):
        src = QPixmap(path)
        if not src.isNull():
            icon = QIcon()
            for s in sorted(set((size, int(size * 1.5), size * 2, 64))):
                pm = src.scaled(s, s, Qt.KeepAspectRatio, Qt.SmoothTransformation)
                if not pm.isNull():
                    icon.addPixmap(pm)
            if not icon.isNull():
                _CLASS_ICON_CACHE[key] = icon
                return icon
    # 回退：按职业色生成的矢量徽章
    color = CLASS_COLORS.get(token, "#9fb0c4")
    glyph = CLASS_ICON_SVGS.get(token, '<circle cx="12" cy="12" r="5"/>')
    c = QColor(color)
    if not c.isValid():
        c = QColor("#cdbb93")
    bg1 = c.darker(240).name()
    bg2 = c.darker(340).name()
    ink = "#ffffff" if c.lightness() > 205 else c.lighter(128).name()
    s2 = int(size) * 2
    svg = (
        '<svg xmlns="http://www.w3.org/2000/svg" width="%d" height="%d" viewBox="0 0 24 24">'
        '<defs><linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">'
        '<stop offset="0" stop-color="%s"/><stop offset="1" stop-color="%s"/></linearGradient></defs>'
        '<rect x="1.2" y="1.2" width="21.6" height="21.6" rx="6.2" fill="url(#bg)" '
        'stroke="%s" stroke-opacity="0.78" stroke-width="1.1"/>'
        '<g fill="none" stroke="%s" stroke-width="1.85" stroke-linecap="round" '
        'stroke-linejoin="round">%s</g></svg>'
        % (s2, s2, bg1, bg2, c.name(), ink, glyph)
    )
    renderer = QSvgRenderer(QByteArray(svg.encode("utf-8")))
    pm = QPixmap(s2, s2)
    pm.fill(Qt.transparent)
    p = QPainter(pm)
    p.setRenderHint(QPainter.Antialiasing)
    renderer.render(p, QRectF(0, 0, s2, s2))
    p.end()
    pm.setDevicePixelRatio(2.0)
    icon = QIcon(pm)
    _CLASS_ICON_CACHE[key] = icon
    return icon


def class_pixmap(token, size=24):
    return class_icon(token, size).pixmap(size, size)


def repolish(w):
    try:
        w.style().unpolish(w)
        w.style().polish(w)
        w.update()
    except Exception:
        pass


def set_prop(w, key, value):
    w.setProperty(key, value)
    repolish(w)


def apply_dark_title(widget):
    """Windows 10/11 深色标题栏（DWM 属性 20/19）。"""
    try:
        hwnd = int(widget.winId())
        val = ctypes.c_int(1)
        for attr in (20, 19):
            res = ctypes.windll.dwmapi.DwmSetWindowAttribute(
                hwnd, attr, ctypes.byref(val), ctypes.sizeof(val))
            if res == 0:
                break
    except Exception:
        pass


def _center_on_parent(dlg, parent, adjust=False):
    try:
        if adjust:
            dlg.adjustSize()
        pg = parent.frameGeometry()
        dg = dlg.frameGeometry()
        dg.moveCenter(pg.center())
        dlg.move(dg.topLeft())
    except Exception:
        pass


def make_btn(text, icon_name=None, variant=None, icon_color="#cbd5e1", tooltip=None, size=16):
    b = QPushButton(text)
    if icon_name and not text:
        b.setIcon(make_icon(icon_name, icon_color))
        b.setIconSize(QSize(size, size))
    if variant:
        b.setProperty("variant", variant)
    if tooltip:
        b.setToolTip(tooltip)
    b.setCursor(Qt.PointingHandCursor)
    return b


def make_chip(text="", state="true"):
    lb = QLabel(text)
    lb.setProperty("chip", state)
    lb.setAlignment(Qt.AlignCenter)
    return lb


def set_chip(lb, text, state="true"):
    lb.setText(text)
    if lb.property("chip") != state:
        set_prop(lb, "chip", state)


def make_sep(vertical=False):
    f = QFrame()
    f.setObjectName("vsep" if vertical else "sep")
    if vertical:
        f.setFixedWidth(1)
    else:
        f.setFixedHeight(1)
    return f


def _box(parent, title, text, icon, buttons, default_idx=0):
    box = QMessageBox(parent)
    box.setWindowTitle(title)
    box.setText(text)
    box.setIcon(icon)
    box.setTextInteractionFlags(Qt.TextSelectableByMouse)
    added = []
    for label, role in buttons:
        added.append(box.addButton(label, role))
    if added:
        box.setDefaultButton(added[min(default_idx, len(added) - 1)])
    apply_dark_title(box)
    box.exec()
    clicked = box.clickedButton()
    for i, b in enumerate(added):
        if clicked is b:
            return i
    return -1


def msg_info(parent, title, text):
    _box(parent, title, text, QMessageBox.Information, [("确定", QMessageBox.AcceptRole)])


def msg_warn(parent, title, text):
    _box(parent, title, text, QMessageBox.Warning, [("确定", QMessageBox.AcceptRole)])


def msg_error(parent, title, text):
    _box(parent, title, text, QMessageBox.Critical, [("确定", QMessageBox.AcceptRole)])


def ask_yes_no(parent, title, text):
    r = _box(parent, title, text, QMessageBox.Question,
             [("确定", QMessageBox.YesRole), ("取消", QMessageBox.NoRole)], 0)
    return r == 0


_HOTKEY_KEY_PAT = r"(?:[A-Z0-9]|F(?:[1-9]|1[0-2])|TAB|SPACE|ENTER|ESC)"


def valid_hotkey(combo, allow_single=True):
    """校验单个热键：可选单修饰键 ALT/CTRL/SHIFT + 主键；ALT-F4 禁用。"""
    v = str(combo or "").strip().upper()
    if not v or v == "ALT-F4":
        return False
    pat = r"^(?:(?:ALT|CTRL|SHIFT)-)?%s$" % _HOTKEY_KEY_PAT
    if not re.match(pat, v):
        return False
    if not allow_single and "-" not in v:
        return False
    return True


class HotkeyEdit(QLineEdit):
    """按键捕获输入框：聚焦后直接按组合键即可填入，无需手输。

    allow_single=False 时必须带单修饰键（用于技能/宏键位）；
    multi=True 时按顺序追加最多 5 个组合键（分号分隔，Backspace 删最后一个）。
    """

    MOD_KEYS = (Qt.Key_Control, Qt.Key_Alt, Qt.Key_Shift, Qt.Key_Meta, Qt.Key_AltGr)

    def __init__(self, initial="", allow_single=True, multi=False,
                 placeholder=None, parent=None):
        super().__init__(initial, parent)
        self.allow_single = allow_single
        self.multi = multi
        self._base_placeholder = placeholder or (
            "按下组合键（最多5个）" if multi else "点击后直接按下组合键…")
        self.setPlaceholderText(self._base_placeholder)
        self.setAlignment(Qt.AlignCenter)
        self.setClearButtonEnabled(True)

    @staticmethod
    def _key_name(key):
        if Qt.Key_A <= key <= Qt.Key_Z:
            return chr(ord("A") + key - Qt.Key_A)
        if Qt.Key_0 <= key <= Qt.Key_9:
            return chr(ord("0") + key - Qt.Key_0)
        if Qt.Key_F1 <= key <= Qt.Key_F12:
            return "F%d" % (key - Qt.Key_F1 + 1)
        return ""

    @staticmethod
    def _mod_names(modifiers):
        mods = []
        if modifiers & Qt.ControlModifier:
            mods.append("CTRL")
        if modifiers & Qt.AltModifier:
            mods.append("ALT")
        if modifiers & Qt.ShiftModifier:
            mods.append("SHIFT")
        return mods

    def keyPressEvent(self, ev):
        key = ev.key()
        mods = self._mod_names(ev.modifiers())
        if key in self.MOD_KEYS:
            if mods:
                self.setPlaceholderText("%s + 按主键…" % "-".join(mods))
            ev.accept()
            return
        if key == Qt.Key_Backspace or key == Qt.Key_Delete:
            if self.multi and key == Qt.Key_Backspace and self.text().strip():
                parts = [x for x in re.split(r"[;|,，；]", self.text()) if x.strip()]
                parts = parts[:-1]
                self.setText(";".join(parts))
            else:
                self.clear()
            self.setPlaceholderText(self._base_placeholder)
            ev.accept()
            return
        name = self._key_name(key)
        if not name:
            if key in (Qt.Key_Return, Qt.Key_Enter, Qt.Key_Escape):
                super().keyPressEvent(ev)
            else:
                ev.accept()
            return
        if not mods:
            if not self.allow_single:
                self.setPlaceholderText("需按住 CTRL / ALT / SHIFT 再按主键")
                ev.accept()
                return
            combo = name
        else:
            if len(mods) > 1:
                self.setPlaceholderText("只支持单个修饰键（CTRL / ALT / SHIFT）")
                ev.accept()
                return
            combo = "%s-%s" % (mods[0], name)
        if combo == "ALT-F4":
            ev.accept()
            return
        if self.multi:
            parts = [x for x in re.split(r"[;|,，；]", self.text()) if x.strip()]
            if combo in parts:
                parts.remove(combo)
            parts.append(combo)
            parts = parts[-5:]
            self.setText(";".join(parts))
        else:
            self.setText(combo)
        self.setPlaceholderText(self._base_placeholder)
        ev.accept()

    def keyReleaseEvent(self, ev):
        super().keyReleaseEvent(ev)
        if ev.key() in self.MOD_KEYS and not (ev.modifiers() & (
                Qt.ControlModifier | Qt.AltModifier | Qt.ShiftModifier)):
            self.setPlaceholderText(self._base_placeholder)


def ask_text(parent, title, label, initial="", capture=False, allow_single=True, multi=False):
    dlg = QDialog(parent)
    dlg.setWindowTitle(title)
    dlg.setMinimumWidth(480)
    v = QVBoxLayout(dlg)
    v.setContentsMargins(20, 18, 20, 16)
    v.setSpacing(12)
    lb = QLabel(label)
    lb.setWordWrap(True)
    v.addWidget(lb)
    if capture:
        ed = HotkeyEdit(initial, allow_single=allow_single, multi=multi)
        ed.selectAll()
        v.addWidget(ed)
        hint = QLabel("直接按下组合键即可自动填入（如 CTRL-F1、ALT-1、SHIFT-3、F9）；Backspace 清除。")
        hint.setObjectName("muted")
        hint.setWordWrap(True)
        v.addWidget(hint)
    else:
        ed = QLineEdit(initial)
        ed.selectAll()
        v.addWidget(ed)
    row = QHBoxLayout()
    row.setSpacing(8)
    row.addStretch(1)
    btn_cancel = make_btn("取消")
    btn_ok = make_btn("确定", variant="primary")
    btn_ok.setDefault(True)
    row.addWidget(btn_cancel)
    row.addWidget(btn_ok)
    v.addLayout(row)
    btn_cancel.clicked.connect(dlg.reject)
    btn_ok.clicked.connect(dlg.accept)
    apply_dark_title(dlg)
    _center_on_parent(dlg, parent, adjust=True)
    if dlg.exec() == QDialog.Accepted:
        return ed.text().strip()
    return None


class ToggleSwitch(QAbstractButton):
    """自绘开关（替代 QCheckBox，避免深色下原生指示器不可见）。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setCheckable(True)
        self.setFixedSize(44, 24)
        self.setCursor(Qt.PointingHandCursor)

    def paintEvent(self, ev):
        p = QPainter(self)
        p.setRenderHint(QPainter.Antialiasing)
        p.setPen(Qt.NoPen)
        p.setBrush(QColor("#9a7430" if self.isChecked() else "#33291a"))
        p.drawRoundedRect(QRectF(1, 2, 42, 20), 10, 10)
        p.setBrush(QColor("#ffffff"))
        kx = 24 if self.isChecked() else 4
        p.drawEllipse(QRectF(kx, 4, 16, 16))
        p.end()


class LineNumberArea(QWidget):
    def __init__(self, editor):
        super().__init__(editor)
        self.editor = editor

    def sizeHint(self):
        return QSize(self.editor.line_number_area_width(), 0)

    def paintEvent(self, event):
        self.editor.line_number_area_paint_event(event)


class CodeEditor(QPlainTextEdit):
    """带行号的纯文本编辑器（循环 INI 编辑用）。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setObjectName("codeEditor")
        font = QFont("Consolas", 11)
        self.setFont(font)
        self.setLineWrapMode(QPlainTextEdit.NoWrap)
        self.setTabStopDistance(QFontMetrics(font).horizontalAdvance(" ") * 4)
        self.line_number_area = LineNumberArea(self)
        self.blockCountChanged.connect(self.update_line_number_area_width)
        self.updateRequest.connect(self.update_line_number_area)
        self.update_line_number_area_width(0)

    def line_number_area_width(self):
        digits = max(2, len(str(max(1, self.blockCount()))))
        return 14 + self.fontMetrics().horizontalAdvance("9") * digits

    def update_line_number_area_width(self, _=0):
        self.setViewportMargins(self.line_number_area_width(), 0, 0, 0)

    def update_line_number_area(self, rect, dy):
        if dy:
            self.line_number_area.scroll(0, dy)
        else:
            self.line_number_area.update(0, rect.y(), self.line_number_area.width(), rect.height())
        if rect.contains(self.viewport().rect()):
            self.update_line_number_area_width(0)

    def resizeEvent(self, event):
        super().resizeEvent(event)
        cr = self.contentsRect()
        self.line_number_area.setGeometry(
            QRect(cr.left(), cr.top(), self.line_number_area_width(), cr.height()))

    def line_number_area_paint_event(self, event):
        p = QPainter(self.line_number_area)
        p.fillRect(event.rect(), QColor("#0a0806"))
        block = self.firstVisibleBlock()
        block_number = block.blockNumber()
        top = int(self.blockBoundingGeometry(block).translated(self.contentOffset()).top())
        bottom = top + int(self.blockBoundingRect(block).height())
        cur_line = self.textCursor().blockNumber()
        while block.isValid() and top <= event.rect().bottom():
            if block.isVisible() and bottom >= event.rect().top():
                num = str(block_number + 1)
                p.setFont(self.font())
                p.setPen(QColor("#ffd100") if block_number == cur_line else QColor("#6f6452"))
                p.drawText(0, top, self.line_number_area.width() - 8,
                           self.fontMetrics().height(), Qt.AlignRight, num)
            block = block.next()
            top = bottom
            bottom = top + int(self.blockBoundingRect(block).height())
            block_number += 1
        p.end()


# --------------------------------------------------------------------------- #
# 主窗口
# --------------------------------------------------------------------------- #
def keydata_entries_span(src, cidx):
    """返回 CoAKeyData.lua 中职业 cidx 的 entries = { ... } 内容区间 (start, end)。

    COA 条目内嵌套 ids = { ... }，普通非贪婪正则会被 ids 的右括号提前截断，
    这里用括号配平扫描，支持字符串转义。
    """
    m = re.search(r"\[%d\]\s*=\s*\{" % int(cidx), src)
    if not m:
        return None
    e = src.find("entries", m.end(), m.end() + 500)
    if e < 0:
        return None
    brace = src.find("{", e, e + 60)
    if brace < 0:
        return None
    depth = 0
    in_str = False
    esc = False
    i = brace
    n = len(src)
    while i < n:
        ch = src[i]
        if in_str:
            if esc:
                esc = False
            elif ch == "\\":
                esc = True
            elif ch == '"':
                in_str = False
        else:
            if ch == '"':
                in_str = True
            elif ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    return brace + 1, i
        i += 1
    return None


class MainWindow(QWidget):
    def __init__(self):
        super().__init__()
        self.setObjectName("root")
        load_theme_font()
        self.setWindowTitle("COA小助手 v%s" % APP_VERSION)
        self.resize(1320, 830)
        self.setMinimumSize(1120, 700)
        self.setAttribute(Qt.WA_StyledBackground, True)
        if os.path.isfile(ICON_PATH):
            self.setWindowIcon(QIcon(ICON_PATH))

        self.cfg = load_config()
        try:
            wg = self.cfg.get("window_geometry")
            if wg and self.restoreGeometry(QByteArray.fromBase64(wg.encode("ascii", "ignore"))):
                pass
        except Exception:
            pass
        self.ks = {"classes": {}}
        self.names = {}
        self._data_loaded = False
        self.gp = None
        self.cycle = None
        self.cycle_path = None
        self.token = self.cfg.get("active_class") or "BARBARIAN"
        self.running = False
        self.paused = False
        self._pause_until = 0.0
        self._run_gen = 0
        self._closing = False
        self.runner_thread = None
        self.events = queue.Queue()
        self.log_lines = []
        self.overlay = {}
        self.hotkey_enabled = True
        self._active_disabled = set()
        self._active_cycle_ck = ""
        self._updating_steps = False
        self._updating_keydlg = False
        self._classes = []
        self._tick_n = 0
        self._conn_state = "off"
        self._conn_pid = None
        self._wow_alive = False
        self._game_exit_logged = False
        self._dark_title_done = False

        self.toggle_vk = 0
        self.pause_vk = 0
        self._hotkey_state = {}
        self._apply_hotkeys()

        self._build_ui()
        self._select_page("cycles")
        self.cycle_class_label.setText("· 正在加载…")
        self._on_cycle_selection()
        self._update_bottom()
        self._set_conn("off")

        threading.Thread(target=self._hotkey_loop, daemon=True).start()
        self._timer = QTimer(self)
        self._timer.timeout.connect(self._ui_tick)
        self._timer.start(100)
        # 界面优先：先显示窗口，再延迟加载循环库/职业数据并自动探针
        QTimer.singleShot(60, self._init_data)

    def _sync_running_client_dir(self):
        """若运行中的 Ascension.exe 位于另一份客户端目录，自动切换并落盘。"""
        pref = self.cfg.get("client_dir") or E.DEFAULT_CLIENT_DIR
        try:
            run = E.detect_running_client_dir(prefer=pref)
        except Exception:
            run = ""
        if run and os.path.normcase(os.path.normpath(run)) != os.path.normcase(os.path.normpath(pref)):
            old = pref
            self.cfg["client_dir"] = run
            try:
                self.var_client.setText(run)
            except Exception:
                pass
            save_config(self.cfg)
            self._log("检测到运行中的 Ascension.exe 客户端目录：%s（已从 %s 切换）" % (old, run))
            return True
        return False

    def _init_data(self):
        """窗口显示后再加载数据（首次运行还会释放打包资源）。"""
        if self._closing:
            return
        try:
            ensure_workspace()
            self._sync_running_client_dir()
            ensure_my_cycles()
            self.ks = E.load_keyset(KEYSET_PATH)
            self.names = E.load_names_map()
        except Exception as e:
            self._log("加载循环库失败: %r" % (e,))
        try:
            self._prune_cycle_keys()
        except Exception as e:
            self._log("清理循环触发键失败: %r" % (e,))
        self._refresh_classes()
        self._refresh_cycles()
        self._update_bottom()
        self._refresh_settings_status()
        self._data_loaded = True
        if (self.cfg.get("share_server_url") or "").strip():
            QTimer.singleShot(250, lambda: self.do_refresh_shared_server(silent=True))
        try:
            self._wow_alive = E.game_running()
        except Exception:
            self._wow_alive = False
        QTimer.singleShot(700, self._auto_probe)

    def _prune_cycle_keys(self):
        changed = prune_stale_cycle_keys(self.cfg, self.ks)
        if changed:
            save_config(self.cfg)
            self._log("已清理失效/冲突的循环触发键：%s" % "、".join(changed[:8]))
        return changed

    # ---------------- 窗口 ----------------
    def showEvent(self, ev):
        super().showEvent(ev)
        if not self._dark_title_done:
            apply_dark_title(self)
            self._dark_title_done = True

    def closeEvent(self, ev):
        self._closing = True
        self.running = False
        try:
            self.cfg["window_geometry"] = bytes(self.saveGeometry().toBase64()).decode("ascii")
        except Exception:
            pass
        try:
            save_config(self.cfg)
        except Exception:
            pass
        ev.accept()

    # ---------------- 构建界面 ----------------
    def _build_ui(self):
        root = QVBoxLayout(self)
        root.setContentsMargins(12, 10, 12, 10)
        root.setSpacing(0)
        root.addWidget(self._build_topbar())

        self.stack = QStackedWidget()
        self.pages = {}
        self.page_keys = ["cycles", "settings", "monitor", "help"]
        self.pages["cycles"] = self._build_cycles_page()
        self.pages["settings"] = self._build_settings_page()
        self.pages["monitor"] = self._build_monitor_page()
        self.pages["help"] = self._build_help_page()
        for k in self.page_keys:
            self.stack.addWidget(self.pages[k])
        root.addWidget(self.stack, 1)

        root.addWidget(self._build_statusbar())

    def _build_topbar(self):
        bar = QFrame()
        bar.setObjectName("topbar")
        bar.setFixedHeight(68)
        h = QHBoxLayout(bar)
        h.setContentsMargins(16, 0, 14, 0)
        h.setSpacing(10)

        logo = QLabel()
        logo.setFixedSize(46, 46)
        logo.setAlignment(Qt.AlignCenter)
        logo.setPixmap(logo_pixmap(44))
        h.addWidget(logo)

        brand = QVBoxLayout()
        brand.setContentsMargins(0, 0, 0, 0)
        brand.setSpacing(0)
        t = QLabel("COA小助手")
        t.setObjectName("brandTitle")
        s = QLabel("技能循环助手 · v%s" % APP_VERSION)
        s.setObjectName("brandSub")
        brand.addWidget(t)
        brand.addWidget(s)
        h.addLayout(brand)
        h.addSpacing(16)

        self.nav_group = QButtonGroup(self)
        self.nav_group.setExclusive(True)
        self.nav_btns = {}
        nav_meta = [
            ("cycles", "循环管理", "list"),
            ("settings", "选项设置", "settings"),
            ("monitor", "参数监控", "activity"),
            ("help", "使用帮助", "help"),
        ]
        for key, label, icon_name in nav_meta:
            b = QPushButton(label)
            b.setObjectName("navBtn")
            b.setCheckable(True)
            b.setCursor(Qt.PointingHandCursor)
            b.clicked.connect(lambda _=False, k=key: self._select_page(k))
            self.nav_group.addButton(b)
            self.nav_btns[key] = b
            h.addWidget(b)
        h.addStretch(1)

        self.conn_pill = QLabel("● 未连接")
        self.conn_pill.setObjectName("connPill")
        self.conn_pill.setProperty("state", "off")
        self.conn_pill.setAlignment(Qt.AlignCenter)
        h.addWidget(self.conn_pill)

        btn_about = make_btn("关于", "info", "ghost", "#93a6ba")
        btn_about.clicked.connect(self.do_about)
        h.addWidget(btn_about)

        self.btn_header_start = make_btn("启动循环 (F9)", "play", "success", "#ffffff", size=15)
        self.btn_header_start.clicked.connect(lambda: self.do_toggle_start())
        h.addWidget(self.btn_header_start)
        return bar

    def _build_cycles_page(self):
        page = QWidget()
        h = QHBoxLayout(page)
        h.setContentsMargins(16, 14, 16, 10)
        h.setSpacing(14)

        # 左侧职业
        side = QFrame()
        side.setObjectName("card")
        side.setFixedWidth(204)
        sv = QVBoxLayout(side)
        sv.setContentsMargins(8, 12, 8, 8)
        sv.setSpacing(6)
        sh = QHBoxLayout()
        sh.setContentsMargins(6, 0, 6, 0)
        title = QLabel("职业")
        title.setObjectName("cardTitle")
        sh.addWidget(title)
        sh.addStretch(1)
        self.class_count_label = QLabel("10")
        self.class_count_label.setObjectName("muted")
        sh.addWidget(self.class_count_label)
        sv.addLayout(sh)
        self.class_list = QListWidget()
        self.class_list.setIconSize(QSize(24, 24))
        self.class_list.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
        self.class_list.currentRowChanged.connect(self._on_class_select)
        sv.addWidget(self.class_list, 1)
        h.addWidget(side)

        # 右侧
        right = QVBoxLayout()
        right.setContentsMargins(0, 0, 0, 0)
        right.setSpacing(10)

        hdr = QHBoxLayout()
        hdr.setSpacing(8)
        self.cycle_class_icon = QLabel()
        self.cycle_class_icon.setFixedSize(26, 26)
        self.cycle_class_icon.setAlignment(Qt.AlignCenter)
        hdr.addWidget(self.cycle_class_icon)
        t = QLabel("我的循环")
        t.setObjectName("pageTitle")
        t.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        hdr.addWidget(t)
        self.cycle_class_label = QLabel("")
        self.cycle_class_label.setObjectName("muted")
        hdr.addWidget(self.cycle_class_label)
        hdr.addStretch(1)
        self.btn_add = make_btn("新增", "plus")
        self.btn_add.clicked.connect(self.do_add_cycle)
        self.btn_copy = make_btn("复制", "copy")
        self.btn_copy.clicked.connect(self.do_copy_cycle)
        self.btn_edit = make_btn("编辑", "edit")
        self.btn_edit.clicked.connect(self.do_edit_cycle)
        self.btn_del = make_btn("删除", "trash")
        self.btn_del.clicked.connect(self.do_del_cycle)
        self.btn_auto_match = make_btn("自动匹配键位", "key",
                                       tooltip="读取游戏里已设置的技能键位（含动作条），匹配到当前职业全部循环；未绑定的技能自动分配空闲键（写回并自动备份）")
        self.btn_auto_match.clicked.connect(lambda: self.do_auto_match_keys(parent=self))
        self.btn_macros = make_btn("宏管理", "code")
        self.btn_macros.clicked.connect(self.do_show_macros)
        self.btn_enable = make_btn("启用循环", "check", "primary", "#ffffff")
        self.btn_enable.clicked.connect(self.do_enable_cycle)
        self.btn_reload_cycles = make_btn("", "refresh", "ghost", "#d9b45b", "刷新循环列表")
        self.btn_reload_cycles.setObjectName("iconBtn")
        self.btn_reload_cycles.setFixedSize(36, 34)
        self.btn_reload_cycles.clicked.connect(self._refresh_cycles)
        for b in (self.btn_add, self.btn_copy, self.btn_edit, self.btn_del, self.btn_auto_match,
                  self.btn_macros, self.btn_enable, self.btn_reload_cycles):
            hdr.addWidget(b)
        right.addLayout(hdr)

        hdr2 = QHBoxLayout()
        hdr2.setSpacing(8)
        self.btn_import = make_btn("导入循环…", "folder",
                                   tooltip="从 .INI 循环文件导入到当前职业的我的循环（可编辑）")
        self.btn_import.clicked.connect(self.do_import_cycle)
        self.btn_export = make_btn("导出循环…", "save",
                                   tooltip="把选中的我的循环导出为 .INI 文件（不含键位）")
        self.btn_export.clicked.connect(self.do_export_cycle)
        self.btn_share = make_btn("发布共享…", "link",
                                  tooltip="把我的循环发布到共享服务器（可选择是否公开源码），并刷新共享列表")
        self.btn_share.clicked.connect(self.do_open_share_dialog)
        for b in (self.btn_import, self.btn_export, self.btn_share):
            hdr2.addWidget(b)
        hdr2.addStretch(1)
        self.cycle_hint = QLabel("我的循环可编辑 · 共享循环在下方")
        self.cycle_hint.setObjectName("muted")
        hdr2.addWidget(self.cycle_hint)
        right.addLayout(hdr2)

        split = QSplitter(Qt.Vertical)
        split.setChildrenCollapsible(False)
        split.setHandleWidth(8)

        # 循环表
        table_card = QFrame()
        table_card.setObjectName("card")
        tc = QVBoxLayout(table_card)
        tc.setContentsMargins(1, 1, 1, 1)
        self.tv_cycles = QTableWidget(0, 6)
        self.tv_cycles.setHorizontalHeaderLabels(
            ["循环名称", "状态", "循环说明", "评分", "来源", "修改时间"])
        self.tv_cycles.verticalHeader().setVisible(False)
        self.tv_cycles.verticalHeader().setDefaultSectionSize(38)
        self.tv_cycles.setShowGrid(False)
        self.tv_cycles.setAlternatingRowColors(True)
        self.tv_cycles.setSelectionBehavior(QAbstractItemView.SelectRows)
        self.tv_cycles.setSelectionMode(QAbstractItemView.SingleSelection)
        self.tv_cycles.setEditTriggers(QAbstractItemView.NoEditTriggers)
        self.tv_cycles.setFocusPolicy(Qt.NoFocus)
        self.tv_cycles.setIconSize(QSize(18, 18))
        self.tv_cycles.setToolTip("我的循环（自定义）可编辑；内置脚本与共享循环在下方共享循环区")
        hh = self.tv_cycles.horizontalHeader()
        hh.setHighlightSections(False)
        hh.setFixedHeight(34)
        hh.setSectionResizeMode(0, QHeaderView.Interactive)
        hh.setSectionResizeMode(1, QHeaderView.Fixed)
        hh.setSectionResizeMode(2, QHeaderView.Stretch)
        hh.setSectionResizeMode(3, QHeaderView.Fixed)
        hh.setSectionResizeMode(4, QHeaderView.Fixed)
        hh.setSectionResizeMode(5, QHeaderView.Fixed)
        self.tv_cycles.setColumnWidth(0, 215)
        self.tv_cycles.setColumnWidth(1, 86)
        self.tv_cycles.setColumnWidth(3, 56)
        self.tv_cycles.setColumnWidth(4, 132)
        self.tv_cycles.setColumnWidth(5, 152)
        self.tv_cycles.itemSelectionChanged.connect(self._on_my_cycle_selection)
        self.tv_cycles.cellDoubleClicked.connect(lambda *_: self.do_show_keys())
        tc.addWidget(self.tv_cycles)
        split.addWidget(table_card)

        # 底部：共享循环区（内置脚本 + 服务器共享循环；无页签）
        self._sel_source = "my"
        self._refreshing = False
        shared_tab = QWidget()
        shared_tab.setObjectName("sharedPanel")
        sv = QVBoxLayout(shared_tab)
        sv.setContentsMargins(12, 10, 12, 10)
        sv.setSpacing(8)
        shead = QHBoxLayout()
        shead.setSpacing(8)
        stitle = QLabel("共享循环")
        stitle.setObjectName("detailName")
        shead.addWidget(stitle)
        self.shared_chip = make_chip("共享 0 条")
        shead.addWidget(self.shared_chip)
        self.shared_hint = QLabel("双击循环查看简介并添加；公开源码可编辑，未公开源码只读")
        self.shared_hint.setObjectName("muted")
        shead.addWidget(self.shared_hint)
        shead.addStretch(1)
        self.btn_shared_publish = make_btn("发布到服务器…", "upload",
                                            tooltip="把我的循环发布到共享服务器（可选择公开源码或不公开源码）")
        self.btn_shared_publish.clicked.connect(self.do_open_share_dialog)
        self.btn_shared_add = make_btn("添加循环", "plus",
                                       tooltip="把选中的内置/共享循环添加到「我的循环」（也可双击循环查看简介并添加）")
        self.btn_shared_add.clicked.connect(lambda: self.do_open_shared_cycle_info())
        self.btn_shared_keys = make_btn("设置键位", "key",
                                        tooltip="为选中的内置/共享循环设置按键和勾选步骤")
        self.btn_shared_keys.clicked.connect(lambda: self.do_show_keys())
        self.btn_shared_remove = make_btn("移除缓存", "trash",
                                          tooltip="从本机移除服务器共享循环缓存（不影响服务器与原作者）")
        self.btn_shared_remove.clicked.connect(self.do_remove_shared_cycle)
        self.btn_shared_refresh = make_btn("", "refresh", "ghost", "#d9b45b", "刷新共享循环（含服务器同步）")
        self.btn_shared_refresh.setObjectName("iconBtn")
        self.btn_shared_refresh.setFixedSize(36, 34)
        self.btn_shared_refresh.clicked.connect(self.do_refresh_shared_server)
        for b in (self.btn_shared_publish, self.btn_shared_add, self.btn_shared_keys,
                  self.btn_shared_remove, self.btn_shared_refresh):
            shead.addWidget(b)
        sv.addLayout(shead)

        self.shared_stack = QStackedWidget()
        self.tv_shared = QTableWidget(0, 6)
        self.tv_shared.setHorizontalHeaderLabels(["来源", "循环名称", "循环说明", "作者", "更新时间", "状态"])
        self.tv_shared.verticalHeader().setVisible(False)
        self.tv_shared.verticalHeader().setDefaultSectionSize(34)
        self.tv_shared.setShowGrid(False)
        self.tv_shared.setAlternatingRowColors(True)
        self.tv_shared.setSelectionBehavior(QAbstractItemView.SelectRows)
        self.tv_shared.setSelectionMode(QAbstractItemView.SingleSelection)
        self.tv_shared.setEditTriggers(QAbstractItemView.NoEditTriggers)
        self.tv_shared.setFocusPolicy(Qt.NoFocus)
        self.tv_shared.setIconSize(QSize(18, 18))
        self.tv_shared.setToolTip("双击查看循环简介并提示是否添加到我的循环；已添加的循环在「状态」列显示 ● 已添加")
        sh = self.tv_shared.horizontalHeader()
        sh.setHighlightSections(False)
        sh.setFixedHeight(32)
        sh.setSectionResizeMode(0, QHeaderView.Fixed)
        sh.setSectionResizeMode(1, QHeaderView.Interactive)
        sh.setSectionResizeMode(2, QHeaderView.Stretch)
        sh.setSectionResizeMode(3, QHeaderView.Fixed)
        sh.setSectionResizeMode(4, QHeaderView.Fixed)
        sh.setSectionResizeMode(5, QHeaderView.Fixed)
        self.tv_shared.setColumnWidth(0, 108)
        self.tv_shared.setColumnWidth(1, 205)
        self.tv_shared.setColumnWidth(3, 112)
        self.tv_shared.setColumnWidth(4, 142)
        self.tv_shared.setColumnWidth(5, 88)
        self.tv_shared.itemSelectionChanged.connect(self._on_shared_selection)
        self.tv_shared.cellDoubleClicked.connect(self.do_open_shared_cycle_info)
        self.shared_stack.addWidget(self.tv_shared)
        shared_empty = QWidget()
        sev = QVBoxLayout(shared_empty)
        sev.setContentsMargins(16, 16, 16, 16)
        self.shared_empty_label = QLabel(
            "暂无共享循环\n\n内置脚本会在首次运行后显示在这里；\n"
            "服务器共享循环请先在「选项设置 → 共享服务器」填写地址，再点刷新")
        self.shared_empty_label.setObjectName("muted")
        self.shared_empty_label.setAlignment(Qt.AlignCenter)
        sev.addStretch(1)
        sev.addWidget(self.shared_empty_label)
        sev.addStretch(1)
        self.shared_stack.addWidget(shared_empty)
        sv.addWidget(self.shared_stack, 1)
        split.addWidget(shared_tab)
        split.setStretchFactor(0, 3)
        split.setStretchFactor(1, 2)
        split.setSizes([330, 250])

        right.addWidget(split, 1)
        h.addLayout(right, 1)
        return page

    def _build_settings_page(self):
        page = QWidget()
        outer = QVBoxLayout(page)
        outer.setContentsMargins(0, 0, 0, 0)
        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.NoFrame)
        scroll.viewport().setObjectName("scrollViewport")
        content = QWidget()
        content.setObjectName("scrollContent")
        content.setAttribute(Qt.WA_StyledBackground, True)
        v = QVBoxLayout(content)
        v.setContentsMargins(22, 18, 22, 22)
        v.setSpacing(14)

        t = QLabel("选项设置")
        t.setObjectName("pageTitle")
        t.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        sub = QLabel("客户端目录、插件部署、按键节奏与全局热键")
        sub.setObjectName("pageSub")
        v.addWidget(t)
        v.addWidget(sub)

        # 卡片 1：客户端与插件
        card1 = QFrame()
        card1.setObjectName("card")
        c1 = QVBoxLayout(card1)
        c1.setContentsMargins(16, 14, 16, 14)
        c1.setSpacing(12)
        h1 = QHBoxLayout()
        ct = QLabel("客户端与插件")
        ct.setObjectName("cardTitle")
        h1.addWidget(ct)
        h1.addStretch(1)
        btn_refresh1 = make_btn("刷新状态", "refresh", "ghost", "#93a6ba")
        btn_refresh1.clicked.connect(self._refresh_settings_status)
        h1.addWidget(btn_refresh1)
        c1.addLayout(h1)

        row = QHBoxLayout()
        row.setSpacing(8)
        lb = QLabel("魔兽世界目录")
        lb.setObjectName("fieldLabel")
        lb.setFixedWidth(104)
        row.addWidget(lb)
        self.var_client = QLineEdit(self.cfg.get("client_dir", E.DEFAULT_CLIENT_DIR))
        self.var_client.setPlaceholderText("选择 3.3.5 客户端目录，例如 E:\\COA\\World of Warcraft_HD")
        row.addWidget(self.var_client, 1)
        btn_browse = make_btn("浏览…", "folder")
        btn_browse.clicked.connect(self._browse_client)
        row.addWidget(btn_browse)
        btn_deploy = make_btn("部署插件", "upload", "primary", "#ffffff")
        btn_deploy.clicked.connect(self.do_deploy)
        row.addWidget(btn_deploy)
        c1.addLayout(row)

        status_box = QFrame()
        status_box.setObjectName("statusBox")
        sg = QGridLayout(status_box)
        sg.setContentsMargins(12, 10, 12, 10)
        sg.setHorizontalSpacing(12)
        sg.setVerticalSpacing(6)
        sg.setColumnMinimumWidth(0, 92)
        sg.setColumnStretch(1, 1)
        self.lbl_client_status = QLabel("-")
        self.lbl_deploy_status = QLabel("-")
        self.lbl_bind_path = QLabel("-")
        self.lbl_bind_counts = QLabel("-")
        self.lbl_diag = QLabel("-")
        rows = [
            ("客户端目录", self.lbl_client_status),
            ("插件部署", self.lbl_deploy_status),
            ("绑定缓存", self.lbl_bind_path),
            ("实际绑定", self.lbl_bind_counts),
            ("插件诊断", self.lbl_diag),
        ]
        for i, (label, val) in enumerate(rows):
            k = QLabel(label)
            k.setObjectName("fieldLabel")
            sg.addWidget(k, i, 0)
            val.setTextInteractionFlags(Qt.TextSelectableByMouse)
            val.setWordWrap(True)
            sg.addWidget(val, i, 1)
        c1.addWidget(status_box)
        v.addWidget(card1)

        # 卡片 2：共享循环服务器
        card_srv = QFrame()
        card_srv.setObjectName("card")
        cs = QVBoxLayout(card_srv)
        cs.setContentsMargins(16, 14, 16, 14)
        cs.setSpacing(10)
        cts = QLabel("共享服务器")
        cts.setObjectName("cardTitle")
        cs.addWidget(cts)
        srow = QHBoxLayout()
        srow.setSpacing(8)
        sul = QLabel("服务器地址")
        sul.setObjectName("fieldLabel")
        sul.setFixedWidth(104)
        srow.addWidget(sul)
        self.var_share_url = QLineEdit(self.cfg.get("share_server_url") or "")
        self.var_share_url.setPlaceholderText("例如：https://coa.example.com（服务端接口由 COA 作者提供）")
        srow.addWidget(self.var_share_url, 1)
        stl = QLabel("访问令牌")
        stl.setObjectName("fieldLabel")
        srow.addWidget(stl)
        self.var_share_token = QLineEdit(self.cfg.get("share_server_token") or "")
        self.var_share_token.setPlaceholderText("可选；Bearer Token")
        self.var_share_token.setFixedWidth(190)
        srow.addWidget(self.var_share_token)
        btn_share_test = make_btn("测试连接", "link")
        btn_share_test.clicked.connect(self.do_test_share_server)
        srow.addWidget(btn_share_test)
        cs.addLayout(srow)
        self.lbl_share_status = QLabel("未配置服务器时只显示本机内置脚本")
        self.lbl_share_status.setObjectName("muted")
        cs.addWidget(self.lbl_share_status)
        shint = QLabel("共享循环保存在服务器：本程序只负责拉取列表、发布/更新与本地缓存；"
                       "私有循环在客户端加密后再上传，服务端不持有明文。")
        shint.setObjectName("muted")
        shint.setWordWrap(True)
        cs.addWidget(shint)
        v.addWidget(card_srv)

        # 卡片 3：按键与运行
        card2 = QFrame()
        card2.setObjectName("card")
        c2 = QVBoxLayout(card2)
        c2.setContentsMargins(16, 14, 16, 14)
        c2.setSpacing(12)
        ct2 = QLabel("按键与运行")
        ct2.setObjectName("cardTitle")
        c2.addWidget(ct2)

        g = QGridLayout()
        g.setHorizontalSpacing(12)
        g.setVerticalSpacing(10)
        g.setColumnMinimumWidth(0, 104)
        g.setColumnMinimumWidth(2, 104)

        def _field_label(txt):
            x = QLabel(txt)
            x.setObjectName("fieldLabel")
            return x

        self.var_interval = QLineEdit(str(self.cfg.get("interval_ms", 100)))
        self.var_interval.setFixedWidth(110)
        self.var_hold = QLineEdit(str(self.cfg.get("hold_ms", 60)))
        self.var_hold.setFixedWidth(110)
        self.var_toggle = HotkeyEdit(self.cfg.get("toggle_key", "F9"))
        self.var_toggle.setFixedWidth(130)
        self.var_single = HotkeyEdit(self.cfg.get("single_key", "F8"))
        self.var_single.setFixedWidth(130)
        self.var_stop = HotkeyEdit(self.cfg.get("stop_key", "F11"))
        self.var_stop.setFixedWidth(130)
        self.var_start = HotkeyEdit(self.cfg.get("start_key", ""))
        self.var_start.setFixedWidth(130)
        self.var_pause = HotkeyEdit(self.cfg.get("pause_key", "F10"), multi=True,
                                    placeholder="按下组合键（最多5个）")
        self.var_pause.setFixedWidth(240)
        self.var_pause_time = QLineEdit(str(self.cfg.get("pause_time", 5)))
        self.var_pause_time.setFixedWidth(80)
        for ed in (self.var_interval, self.var_hold, self.var_pause_time):
            ed.setAlignment(Qt.AlignCenter)

        g.addWidget(_field_label("按键间隔 (ms)"), 0, 0)
        g.addWidget(self.var_interval, 0, 1, Qt.AlignLeft)
        g.addWidget(_field_label("按住时长 (ms)"), 0, 2)
        g.addWidget(self.var_hold, 0, 3, Qt.AlignLeft)
        g.addWidget(_field_label("连发键"), 1, 0)
        g.addWidget(self.var_toggle, 1, 1, Qt.AlignLeft)
        g.addWidget(_field_label("单发键"), 1, 2)
        g.addWidget(self.var_single, 1, 3, Qt.AlignLeft)
        g.addWidget(_field_label("中止键"), 2, 0)
        g.addWidget(self.var_stop, 2, 1, Qt.AlignLeft)
        g.addWidget(_field_label("启动热键"), 2, 2)
        g.addWidget(self.var_start, 2, 3, Qt.AlignLeft)
        g.addWidget(_field_label("插入暂停键"), 3, 0)
        g.addWidget(self.var_pause, 3, 1, 1, 3, Qt.AlignLeft)
        g.addWidget(_field_label("暂停时间 (秒)"), 4, 0)
        g.addWidget(self.var_pause_time, 4, 1, Qt.AlignLeft)
        g.addWidget(_field_label("连发模式"), 4, 2)
        self.cb_press_mode = QComboBox()
        self.cb_press_mode.addItems([
            "按住连发键自动连续施法",
            "按连发键开始 / 停止自动连续施法",
            "按连发键开始，中止键停止（推荐）",
        ])
        try:
            mi = max(1, min(3, int(self.cfg.get("press_mode", 2)))) - 1
        except Exception:
            mi = 1
        self.cb_press_mode.setCurrentIndex(mi)
        self.cb_press_mode.setFixedWidth(320)
        g.addWidget(self.cb_press_mode, 4, 3, Qt.AlignLeft)
        g.setColumnStretch(4, 1)
        hint_hot = QLabel("热键输入框：点一下后直接按组合键自动填入（如 F9 / CTRL-F9 / ALT-1）；单发/中止/暂停/启动可留空；暂停键可连续按最多 5 个，Backspace 删最后一个；未启用循环时单发/连发热键无效")
        hint_hot.setObjectName("muted")
        hint_hot.setWordWrap(True)
        g.addWidget(hint_hot, 5, 1, 1, 4)
        way = QLabel("前台 SendInput（不注入 DLL、只读 GameParams）；开启下方后台模式后改用 PostMessage，切到其他窗口也能发键")
        way.setObjectName("muted")
        way.setWordWrap(True)
        g.addWidget(_field_label("发键方式"), 6, 0)
        g.addWidget(way, 6, 1, 1, 4)
        c2.addLayout(g)

        sw_row = QHBoxLayout()
        sw_row.setSpacing(10)
        self.sw_stopcombat = ToggleSwitch()
        self.sw_stopcombat.setChecked(bool(self.cfg.get("stop_out_of_combat", True)))
        sw_row.addWidget(self.sw_stopcombat)
        sw_txt = QLabel("脱战停止输出（默认开启：无目标/目标死亡/友方目标时等待；选中敌对目标后脱战也按循环输出开怪；本次连发进过战斗后再脱战自动停止循环）")
        sw_row.addWidget(sw_txt)
        sw_row.addStretch(1)
        c2.addLayout(sw_row)

        sw_row2 = QHBoxLayout()
        sw_row2.setSpacing(10)
        self.sw_background = ToggleSwitch()
        self.sw_background.setChecked(bool(self.cfg.get("background_mode", False)))
        sw_row2.addWidget(self.sw_background)
        sw_txt2 = QLabel("后台按键模式（PostMessage 发给游戏窗口；切窗口/失焦时也能输出）")
        sw_txt2.setObjectName("muted")
        sw_row2.addWidget(sw_txt2)
        sw_row2.addStretch(1)
        c2.addLayout(sw_row2)

        save_row = QHBoxLayout()
        save_row.setSpacing(8)
        btn_save = make_btn("保存设置", "save", "primary", "#ffffff")
        btn_save.clicked.connect(self.do_save_settings)
        save_row.addWidget(btn_save)
        btn_refresh2 = make_btn("刷新状态", "refresh")
        btn_refresh2.clicked.connect(self._refresh_settings_status)
        save_row.addWidget(btn_refresh2)
        save_row.addStretch(1)
        save_hint = QLabel("修改后点保存立即生效；运行中修改间隔需重新启动循环")
        save_hint.setObjectName("muted")
        save_row.addWidget(save_hint)
        c2.addLayout(save_row)
        v.addWidget(card2)

        # 卡片 3：说明
        card3 = QFrame()
        card3.setObjectName("card")
        c3 = QVBoxLayout(card3)
        c3.setContentsMargins(16, 14, 16, 14)
        c3.setSpacing(6)
        ct3 = QLabel("插件与键位说明")
        ct3.setObjectName("cardTitle")
        c3.addWidget(ct3)
        notes = QLabel(
            "· 插件键位是运行时自动分配的：被占用的键会顺延到下一个空闲键，不会覆盖你自己的按键设置。\n"
            "· 实际键位保存在 客户端\\WTF\\Account\\<账号>\\bindings-cache.wtf，本程序与引擎实时读取。\n"
            "· 部署插件后需要进入游戏（或游戏内 /reload）插件才会重新执行；/coa 可查看插件诊断。"
        )
        notes.setObjectName("muted")
        notes.setWordWrap(True)
        notes.setStyleSheet("line-height: 160%;")
        c3.addWidget(notes)
        v.addWidget(card3)
        v.addStretch(1)

        scroll.setWidget(content)
        outer.addWidget(scroll)
        self._refresh_settings_status()
        return page

    def _build_monitor_page(self):
        page = QWidget()
        v = QVBoxLayout(page)
        v.setContentsMargins(22, 18, 22, 16)
        v.setSpacing(12)

        hdr = QHBoxLayout()
        hdr.setSpacing(8)
        t = QLabel("参数监控")
        t.setObjectName("pageTitle")
        t.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        hdr.addWidget(t)
        sub = QLabel("只读采样游戏内存中的 GameParams")
        sub.setObjectName("pageSub")
        hdr.addWidget(sub)
        hdr.addStretch(1)
        self.btn_connect = make_btn("连接 / 探针", "link")
        self.btn_connect.clicked.connect(self.do_probe)
        hdr.addWidget(self.btn_connect)
        self.btn_start = make_btn("启动循环 (F9)", "play", "success", "#ffffff", size=15)
        self.btn_start.clicked.connect(lambda: self.do_toggle_start())
        hdr.addWidget(self.btn_start)
        v.addLayout(hdr)

        # 运行状态条
        strip = QFrame()
        strip.setObjectName("runtimeStrip")
        sr = QHBoxLayout(strip)
        sr.setContentsMargins(12, 9, 12, 9)
        sr.setSpacing(10)
        self.action_label = QLabel("当前动作：—")
        self.action_label.setObjectName("actionLabel")
        sr.addWidget(self.action_label)
        sr.addWidget(make_sep(vertical=True))
        self.cur_cycle_label = QLabel("当前循环：未启用")
        self.cur_cycle_label.setObjectName("muted")
        sr.addWidget(self.cur_cycle_label)
        sr.addStretch(1)
        self.monitor_conn_label = QLabel("未连接")
        self.monitor_conn_label.setObjectName("monoLabel")
        sr.addWidget(self.monitor_conn_label)
        v.addWidget(strip)

        # 参数卡片
        pcard = QFrame()
        pcard.setObjectName("card")
        pv = QVBoxLayout(pcard)
        pv.setContentsMargins(14, 12, 14, 12)
        pv.setSpacing(10)
        ph = QHBoxLayout()
        pt = QLabel("实时 GameParams")
        pt.setObjectName("cardTitle")
        ph.addWidget(pt)
        ph.addStretch(1)
        ph_hint = QLabel("每 300ms 刷新")
        ph_hint.setObjectName("muted")
        ph.addWidget(ph_hint)
        pv.addLayout(ph)

        grid = QGridLayout()
        grid.setHorizontalSpacing(8)
        grid.setVerticalSpacing(8)
        self.param_labels = {}
        for i, (pid, name) in enumerate(MONITOR_PARAMS):
            r, c = divmod(i, 5)
            card = QFrame()
            card.setObjectName("paramCard")
            cv = QVBoxLayout(card)
            cv.setContentsMargins(11, 7, 11, 7)
            cv.setSpacing(0)
            top = QHBoxLayout()
            top.setSpacing(4)
            nlb = QLabel(name)
            nlb.setObjectName("paramName")
            top.addWidget(nlb)
            top.addStretch(1)
            idlb = QLabel(pid)
            idlb.setObjectName("paramId")
            top.addWidget(idlb)
            cv.addLayout(top)
            val = QLabel("—")
            val.setObjectName("paramValue")
            cv.addWidget(val)
            self.param_labels[pid] = val
            grid.addWidget(card, r, c)
            grid.setColumnStretch(c, 1)
        pv.addLayout(grid)

        qrow = QHBoxLayout()
        qrow.setSpacing(8)
        ql = QLabel("任意参数查询 ID")
        ql.setObjectName("fieldLabel")
        qrow.addWidget(ql)
        self.var_qid = QLineEdit("0326")
        self.var_qid.setFixedWidth(96)
        self.var_qid.setAlignment(Qt.AlignCenter)
        self.var_qid.setStyleSheet("font-family: Consolas;")
        qrow.addWidget(self.var_qid)
        btn_q = make_btn("查询", "search")
        btn_q.clicked.connect(self.do_query_param)
        qrow.addWidget(btn_q)
        self.param_query_label = QLabel("")
        self.param_query_label.setObjectName("monoLabel")
        qrow.addWidget(self.param_query_label)
        btn_all = make_btn("全部参数…", "list")
        btn_all.clicked.connect(self.do_show_all_params)
        qrow.addWidget(btn_all)
        qrow.addStretch(1)
        pv.addLayout(qrow)
        v.addWidget(pcard)

        # 日志
        lcard = QFrame()
        lcard.setObjectName("card")
        lv = QVBoxLayout(lcard)
        lv.setContentsMargins(14, 12, 14, 12)
        lv.setSpacing(8)
        lh = QHBoxLayout()
        lt = QLabel("运行日志")
        lt.setObjectName("cardTitle")
        lh.addWidget(lt)
        lh.addStretch(1)
        btn_clear = make_btn("清空", None, "ghost")
        btn_clear.clicked.connect(self._clear_log)
        lh.addWidget(btn_clear)
        lv.addLayout(lh)
        self.log_view = QPlainTextEdit()
        self.log_view.setObjectName("logView")
        self.log_view.setReadOnly(True)
        self.log_view.setMaximumBlockCount(800)
        self.log_view.setPlaceholderText("运行日志将在此显示…")
        lv.addWidget(self.log_view, 1)
        v.addWidget(lcard, 1)
        return page

    def _build_help_page(self):
        page = QWidget()
        v = QVBoxLayout(page)
        v.setContentsMargins(22, 18, 22, 16)
        v.setSpacing(12)
        t = QLabel("使用帮助")
        t.setObjectName("pageTitle")
        t.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        sub = QLabel("首次使用、循环编写、键位机制与常见问题")
        sub.setObjectName("pageSub")
        v.addWidget(t)
        v.addWidget(sub)
        view = QTextBrowser()
        view.setObjectName("helpView")
        view.setOpenExternalLinks(False)
        view.document().setDocumentMargin(18)
        view.setHtml(_help_html())
        v.addWidget(view, 1)
        return page

    def _build_statusbar(self):
        bar = QFrame()
        bar.setObjectName("statusbar")
        bar.setFixedHeight(30)
        h = QHBoxLayout(bar)
        h.setContentsMargins(14, 0, 14, 0)
        h.setSpacing(8)
        self.status_left = QLabel("")
        self.status_left.setObjectName("muted")
        h.addWidget(self.status_left)
        h.addStretch(1)
        self.status_right = QLabel("")
        self.status_right.setObjectName("muted")
        h.addWidget(self.status_right)
        return bar

    def _select_page(self, key):
        if key not in self.pages:
            return
        self.stack.setCurrentWidget(self.pages[key])
        for k, b in self.nav_btns.items():
            b.setChecked(k == key)
        if key == "settings":
            self._refresh_settings_status()

    # ---------------- 循环管理 ----------------
    def _refresh_classes(self):
        self.class_list.blockSignals(True)
        self.class_list.clear()
        self._classes = []
        classes = sorted(self.ks["classes"].items(), key=lambda kv: kv[1].get("index", 99))
        for token, info in classes:
            self._classes.append(token)
            cn = info.get("cn", token)
            item = QListWidgetItem(class_icon(token, 24), cn)
            item.setData(Qt.UserRole, token)
            item.setSizeHint(QSize(0, 42))
            item.setToolTip(cn)
            self.class_list.addItem(item)
        self.class_count_label.setText(str(len(self._classes)))
        try:
            i = self._classes.index(self.token)
        except ValueError:
            i = 0
            if self._classes:
                self.token = self._classes[0]
        if self._classes:
            self.class_list.setCurrentRow(i)
        self.class_list.blockSignals(False)

    def _on_class_select(self, row):
        if row < 0 or row >= len(self._classes):
            return
        token = self._classes[row]
        if token == self.token:
            return
        self.token = token
        self.cfg["active_class"] = token
        save_config(self.cfg)
        self._refresh_cycles()
        self._update_bottom()

    def _selected_cycle_meta(self):
        if getattr(self, "_sel_source", "my") == "shared":
            try:
                row = self.tv_shared.currentRow()
                if row >= 0:
                    item = self.tv_shared.item(row, 0)
                    if item is not None and item.data(Qt.UserRole):
                        return item.data(Qt.UserRole)
                rows = self.tv_shared.selectionModel().selectedRows() if self.tv_shared.selectionModel() else []
                if rows:
                    item = self.tv_shared.item(rows[0].row(), 0)
                    if item is not None and item.data(Qt.UserRole):
                        return item.data(Qt.UserRole)
            except Exception:
                pass
            return None
        row = self.tv_cycles.currentRow()
        if row < 0:
            return None
        item = self.tv_cycles.item(row, 0)
        if item is None:
            return None
        return item.data(Qt.UserRole)

    def _refresh_cycles(self):
        prev = self._selected_cycle_meta() if hasattr(self, "tv_shared") else None
        prev_key = None
        if prev:
            prev_key = (prev.get("source"), prev.get("name"))
        self._refreshing = True
        try:
            self.tv_cycles.blockSignals(True)
            self.tv_shared.blockSignals(True)
            self.tv_cycles.setRowCount(0)
            self.tv_shared.setRowCount(0)
            cn = self.ks["classes"].get(self.token, {}).get("cn", "")
            cyc = list_class_cycles(cn)
            my_cyc = [c for c in cyc if c.get("source") == "local"]
            shared_cyc = [c for c in cyc if c.get("source") in ("builtin", "shared")]
            self._my_cycles = my_cyc
            self._shared_cycles = shared_cyc
            self.cycle_class_label.setText(
                "· %s · 我的 %d 条 · 共享 %d 条" % (cn, len(my_cyc), len(shared_cyc)) if cn else "")
            self.cycle_class_icon.setPixmap(class_pixmap(self.token, 24) if self.token else QPixmap())
            active = self.cfg.get("active_cycle") or ""
            active_here = (self.cfg.get("active_class") == self.token)
            sel_row = 0
            for i, c in enumerate(my_cyc):
                self.tv_cycles.insertRow(i)
                enabled = bool(active_here and active and c["name"] == active)
                is_ro = bool(c.get("readonly"))
                name_item = QTableWidgetItem(class_icon(self.token, 18), c["name"])
                name_item.setData(Qt.UserRole, c)
                if is_ro:
                    name_item.setForeground(QColor("#c7a6ff") if not enabled else QColor("#ffd100"))
                    name_item.setToolTip("来自共享循环的只读副本（未公开源码）：可启用/设置键位/勾选步骤，不能编辑/复制/导出")
                if enabled:
                    f = name_item.font()
                    f.setBold(True)
                    name_item.setFont(f)
                    name_item.setForeground(QColor("#ffd100"))
                    sel_row = i
                if enabled:
                    status_txt = "● 已启用"
                elif is_ro:
                    status_txt = "只读"
                else:
                    status_txt = ""
                status_item = QTableWidgetItem(status_txt)
                status_item.setTextAlignment(Qt.AlignCenter)
                if enabled:
                    status_item.setForeground(QColor("#8fdd76"))
                elif is_ro:
                    status_item.setForeground(QColor("#c7a6ff"))
                    status_item.setToolTip("未公开源码的共享循环只读副本（删除只移除本地副本）")
                desc_item = QTableWidgetItem(c["desc"])
                desc_item.setToolTip(c["desc"])
                score_item = QTableWidgetItem("—")
                score_item.setTextAlignment(Qt.AlignCenter)
                src_item = QTableWidgetItem(c.get("source_label") or "自定义")
                src_item.setTextAlignment(Qt.AlignCenter)
                src_item.setForeground(QColor("#c7a6ff") if is_ro else QColor("#cdbb93"))
                if is_ro:
                    src_item.setToolTip("未公开源码的共享循环只读副本（来源：%s）" % (c.get("origin_shared_name") or c["name"]))
                mtime_item = QTableWidgetItem(c["mtime"])
                mtime_item.setTextAlignment(Qt.AlignCenter)
                for col, it in enumerate((name_item, status_item, desc_item, score_item, src_item, mtime_item)):
                    self.tv_cycles.setItem(i, col, it)
            self.cycle_count = len(my_cyc)
            for i, c in enumerate(shared_cyc):
                self.tv_shared.insertRow(i)
                enabled = bool(active_here and active and c["name"] == active)
                src = c.get("source")
                src_txt = c.get("source_label") or ("内置脚本" if src == "builtin" else "共享·私有")
                added = added_info_for_shared(cn, c)
                src_item = QTableWidgetItem(src_txt)
                src_item.setData(Qt.UserRole, c)
                if src == "builtin":
                    src_item.setForeground(QColor("#ffd166"))
                    tip_src = "内置脚本：可直接启用/设置键位；双击查看简介并添加到我的循环；编辑会另存为我的循环，不改动内置脚本"
                    tip_name = "内置脚本（可编辑：保存为我的循环）"
                    color = QColor("#ffe6a3")
                elif c.get("source_public"):
                    src_item.setForeground(QColor("#8fd0ff"))
                    tip_src = "服务器共享（公开源码）：双击查看简介并添加到我的循环；可查看/编辑/复制/导出"
                    tip_name = "服务器共享·公开源码（作者：%s）｜可编辑" % (c.get("author") or "未知")
                    color = QColor("#8fd0ff")
                else:
                    src_item.setForeground(QColor("#c7a6ff"))
                    tip_src = "服务器共享（私有源码）：双击查看简介并添加只读副本；可启用/设置键位/勾选步骤，不能编辑/复制/导出"
                    tip_name = "服务器共享·私有源码（作者：%s）｜只读" % (c.get("author") or "未知")
                    color = QColor("#c7a6ff")
                src_item.setTextAlignment(Qt.AlignCenter)
                src_item.setToolTip(tip_src)
                name_item = QTableWidgetItem(class_icon(self.token, 18), c["name"])
                name_item.setForeground(QColor("#ffd100") if enabled else color)
                name_item.setToolTip(tip_name + "；双击查看简介")
                if enabled:
                    f = name_item.font()
                    f.setBold(True)
                    name_item.setFont(f)
                desc_item = QTableWidgetItem(c["desc"])
                desc_item.setToolTip(c["desc"])
                author_item = QTableWidgetItem(c.get("author") or "—")
                author_item.setTextAlignment(Qt.AlignCenter)
                mtime_item = QTableWidgetItem(c.get("updated_at") or c.get("imported_at") or c.get("mtime") or "")
                mtime_item.setTextAlignment(Qt.AlignCenter)
                if added:
                    status_item = QTableWidgetItem("● 已添加")
                    status_item.setForeground(QColor("#8fdd76"))
                    f = status_item.font()
                    f.setBold(True)
                    status_item.setFont(f)
                    status_item.setToolTip("已添加到「我的循环」：%s" % (added.get("local_name") or ""))
                else:
                    status_item = QTableWidgetItem("未添加")
                    status_item.setForeground(QColor("#7a6f5c"))
                    status_item.setToolTip("双击该循环查看简介，并可添加到「我的循环」")
                status_item.setTextAlignment(Qt.AlignCenter)
                for col, it in enumerate((src_item, name_item, desc_item, author_item, mtime_item, status_item)):
                    self.tv_shared.setItem(i, col, it)
            self.shared_chip.setText("共享 %d 条" % len(shared_cyc))
            self.shared_stack.setCurrentIndex(0 if shared_cyc else 1)

            # 恢复/确定选中项
            self._sel_source = "my"
            if prev_key:
                p_src, pname = prev_key
                if p_src != "local":
                    for i, c in enumerate(shared_cyc):
                        if c.get("name") == pname:
                            self._sel_source = "shared"
                            self.tv_shared.selectRow(i)
                            self.tv_shared.setCurrentCell(i, 1)
                            self.tv_cycles.clearSelection()
                            break
                elif pname:
                    for i, c in enumerate(my_cyc):
                        if c.get("name") == pname:
                            sel_row = i
                            break
            if self._sel_source == "my" and my_cyc:
                self.tv_cycles.selectRow(sel_row)
                self.tv_cycles.setCurrentCell(sel_row, 0)
            elif self._sel_source == "shared":
                self.tv_cycles.clearSelection()
            elif shared_cyc:
                self._sel_source = "shared"
                self.tv_shared.selectRow(0)
                self.tv_shared.setCurrentCell(0, 1)
        finally:
            self.tv_cycles.blockSignals(False)
            self.tv_shared.blockSignals(False)
            self._refreshing = False
        self._on_cycle_selection()
        self._update_bottom()

    def _on_my_cycle_selection(self, *_):
        if getattr(self, "_refreshing", False):
            return
        if self.tv_cycles.currentRow() < 0:
            rows = self.tv_cycles.selectionModel().selectedRows() if self.tv_cycles.selectionModel() else []
            if not rows:
                return
        self._sel_source = "my"
        self.tv_shared.blockSignals(True)
        self.tv_shared.clearSelection()
        self.tv_shared.blockSignals(False)
        self._on_cycle_selection()

    def _on_shared_selection(self, *_):
        if getattr(self, "_refreshing", False):
            return
        if self.tv_shared.currentRow() < 0:
            rows = self.tv_shared.selectionModel().selectedRows() if self.tv_shared.selectionModel() else []
            if not rows:
                return
        self._sel_source = "shared"
        self.tv_cycles.blockSignals(True)
        self.tv_cycles.clearSelection()
        self.tv_cycles.blockSignals(False)
        self._on_cycle_selection()

    def _on_cycle_selection(self, *_):
        meta = self._selected_cycle_meta()
        has = meta is not None
        readonly = bool(meta and meta.get("readonly"))
        source = meta.get("source") if meta else ""
        self.btn_del.setEnabled(has and source == "local")
        self.btn_enable.setEnabled(has)
        for b in (self.btn_copy, self.btn_edit, self.btn_export):
            b.setEnabled(has and not readonly)
        if has and readonly:
            tip = "该循环未公开源码（只读）：只能启用、设置键位、勾选步骤，不能编辑/复制/导出"
            self.btn_copy.setToolTip(tip)
            self.btn_edit.setToolTip(tip)
            self.btn_export.setToolTip(tip)
        elif source == "builtin":
            self.btn_copy.setToolTip("复制内置脚本为我的循环")
            self.btn_edit.setToolTip("编辑内置脚本（保存为我的循环，不改动内置脚本）")
            self.btn_export.setToolTip("导出为 .INI（不含键位）")
        elif source == "shared" and meta and meta.get("source_public"):
            self.btn_copy.setToolTip("复制公开源码共享循环为我的循环")
            self.btn_edit.setToolTip("编辑公开源码共享循环（保存为我的循环）")
            self.btn_export.setToolTip("导出公开源码共享循环为 .INI")
        else:
            self.btn_copy.setToolTip("")
            self.btn_edit.setToolTip("")
            self.btn_export.setToolTip("把选中的我的循环导出为 .INI 文件（不含键位）")
        self.btn_share.setEnabled(True)
        if hasattr(self, "btn_shared_keys"):
            self.btn_shared_keys.setEnabled(bool(meta and source in ("builtin", "shared")))
            self.btn_shared_remove.setEnabled(bool(meta and source == "shared"))
            if hasattr(self, "btn_shared_add"):
                is_shared_row = bool(meta and source in ("builtin", "shared"))
                self.btn_shared_add.setEnabled(is_shared_row)
                if is_shared_row:
                    added = added_info_for_shared(
                        self.ks["classes"].get(self.token, {}).get("cn", ""), meta)
                    if added:
                        self.btn_shared_add.setToolTip("该循环已添加到「我的循环」：%s（双击可再次查看简介）" % (
                            added.get("local_name") or ""))
                    else:
                        self.btn_shared_add.setToolTip("打开循环简介并添加到「我的循环」（也可双击循环）")

    def _shared_meta_at_row(self, row):
        if not isinstance(row, int) or isinstance(row, bool):
            return None
        if row < 0 or row >= self.tv_shared.rowCount():
            return None
        it = self.tv_shared.item(row, 0)
        if it is None:
            return None
        m = it.data(Qt.UserRole)
        return m if isinstance(m, dict) else None

    def _cycle_intro_text(self, meta):
        """循环简介正文：作者说明 + 步骤/技能概览。"""
        desc = str(meta.get("desc") or "").strip()
        lines = [desc if desc else "（作者未填写循环说明）"]
        try:
            cyc = E.Cycle(meta["path"])
            skills = []
            for st in cyc.steps:
                sk = str(st.get("skill") or "").strip()
                if sk and sk not in skills:
                    skills.append(sk)
            lines.append("")
            lines.append("包含步骤：%d 步" % len(cyc.steps))
            if skills:
                txt = "、".join(skills[:24])
                if len(skills) > 24:
                    txt += "…"
                lines.append("涉及技能：" + txt)
        except Exception as e:
            lines.append("")
            lines.append("（循环内容读取失败：%s）" % e)
        return "\n".join(lines)

    def do_open_shared_cycle_info(self, row=None, col=None):
        """双击共享循环 / 点“添加循环”：弹窗显示循环简介并提示是否添加到我的循环。"""
        meta = None
        if self._shared_meta_at_row(row):
            meta = self._shared_meta_at_row(row)
            self.tv_shared.blockSignals(True)
            self.tv_shared.selectRow(row)
            self.tv_shared.setCurrentCell(row, 1)
            self.tv_shared.blockSignals(False)
            self._sel_source = "shared"
            self.tv_cycles.blockSignals(True)
            self.tv_cycles.clearSelection()
            self.tv_cycles.blockSignals(False)
            self._on_cycle_selection()
        if meta is None:
            meta = self._selected_cycle_meta()
        if not meta or meta.get("source") not in ("builtin", "shared"):
            msg_info(self, "提示", "请先在「共享循环」列表中选择一条内置脚本或共享循环")
            return
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        src = meta.get("source")
        readonly = bool(meta.get("readonly"))
        if src == "builtin":
            source_line = "内置脚本（COA小助手）"
            src_chip = "内置脚本"
            chip_state = "true"
            src_tip = "可编辑：保存时另存为我的循环，不改动内置脚本"
        elif meta.get("source_public"):
            source_line = "共享循环 · 公开源码（可编辑）"
            src_chip = "共享·公开"
            chip_state = "ok"
            src_tip = "公开源码：添加后可在「我的循环」中编辑/启用"
        else:
            source_line = "共享循环 · 未公开源码（只读）"
            src_chip = "共享·私有"
            chip_state = "warn"
            src_tip = "未公开源码：添加为只读副本，不能编辑/复制/导出"
        added = added_info_for_shared(cn, meta)

        dlg = QDialog(self)
        dlg.setWindowTitle("循环简介")
        dlg.resize(640, 560)
        dlg.setMinimumSize(560, 480)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(18, 16, 18, 16)
        v.setSpacing(10)

        head = QHBoxLayout()
        head.setSpacing(8)
        ico = QLabel()
        ico.setPixmap(class_pixmap(self.token, 26))
        ico.setFixedSize(28, 28)
        ico.setAlignment(Qt.AlignCenter)
        head.addWidget(ico)
        title = QLabel(meta.get("name") or "共享循环")
        title.setObjectName("pageTitle")
        title.setWordWrap(True)
        head.addWidget(title, 1)
        head.addWidget(make_chip(src_chip, chip_state))
        if readonly:
            head.addWidget(make_chip("只读", "warn"))
        else:
            head.addWidget(make_chip("可编辑", "ok"))
        v.addLayout(head)

        body = QFrame()
        body.setObjectName("statusBox")
        grid = QGridLayout(body)
        grid.setContentsMargins(12, 10, 12, 10)
        grid.setHorizontalSpacing(12)
        grid.setVerticalSpacing(6)
        grid.setColumnMinimumWidth(0, 84)
        grid.setColumnStretch(1, 1)
        rows = [
            ("来源", source_line),
            ("作者", meta.get("author") or "—"),
            ("更新时间", meta.get("updated_at") or meta.get("imported_at") or meta.get("mtime") or "—"),
            ("源码状态", src_tip),
            ("添加状态", ("● 已添加到「我的循环」：%s" % (added.get("local_name") or "")) if added else "未添加"),
        ]
        for i, (k, val) in enumerate(rows):
            kl = QLabel(k)
            kl.setObjectName("fieldLabel")
            grid.addWidget(kl, i, 0)
            vl = QLabel(str(val))
            vl.setWordWrap(True)
            vl.setTextInteractionFlags(Qt.TextSelectableByMouse)
            if k == "添加状态" and added:
                vl.setStyleSheet("color: #8fdd76; font-weight: bold;")
            elif k == "源码状态" and readonly:
                vl.setStyleSheet("color: #ffc84a;")
            grid.addWidget(vl, i, 1)
        v.addWidget(body)

        dlabel = QLabel("循环说明")
        dlabel.setObjectName("cardTitle")
        v.addWidget(dlabel)
        memo = QPlainTextEdit()
        memo.setReadOnly(True)
        memo.setPlainText(self._cycle_intro_text(meta))
        memo.setMinimumHeight(170)
        memo.setToolTip("循环说明与步骤概览")
        v.addWidget(memo, 1)

        prompt = QLabel("")
        prompt.setObjectName("infoLabel")
        if added:
            prompt.setText("● 该循环已添加到「我的循环」：%s" % (added.get("local_name") or ""))
            prompt.setProperty("state", "ok")
        else:
            prompt.setText("是否添加该循环到「我的循环」？")
            prompt.setProperty("state", "")
        prompt.setWordWrap(True)
        v.addWidget(prompt)

        bot = QHBoxLayout()
        bot.setSpacing(8)
        tip = QLabel("未公开源码的循环会以加密只读副本加入，可启用/设置键位/勾选步骤，不能编辑。"
                     if readonly else "添加后可在「我的循环」中启用、设置键位和编辑。")
        tip.setObjectName("muted")
        tip.setWordWrap(True)
        bot.addWidget(tip, 1)
        btn_cancel = make_btn("关闭" if added else "取消")
        btn_ok = make_btn("已添加" if added else "确定", "check", "primary", "#ffffff")
        if added:
            btn_ok.setEnabled(False)
        bot.addWidget(btn_cancel)
        bot.addWidget(btn_ok)
        v.addLayout(bot)

        def do_add():
            try:
                res = add_shared_cycle_to_mine(meta, cn)
            except Exception as e:
                msg_error(dlg, "添加失败", str(e))
                return
            if res.get("readonly"):
                self._log("已添加共享循环：%s → 我的循环「%s」（未公开源码，只读副本）" % (
                    meta.get("name"), res["name"]))
            else:
                self._log("已添加共享循环：%s → 我的循环「%s」" % (meta.get("name"), res["name"]))
            dlg.accept()
            self._sel_source = "my"
            self._refresh_cycles()
            for i, c in enumerate(getattr(self, "_my_cycles", [])):
                if c.get("name") == res["name"]:
                    self._sel_source = "my"
                    self.tv_cycles.selectRow(i)
                    self.tv_cycles.setCurrentCell(i, 0)
                    break
            self._on_cycle_selection()

        btn_cancel.clicked.connect(dlg.reject)
        btn_ok.clicked.connect(do_add)
        apply_dark_title(dlg)
        _center_on_parent(dlg, self)
        dlg.exec()

    def do_refresh_shared_server(self, silent=False):
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        res = refresh_shared_from_server(self.ks, self.token, cn, self.cfg)
        if res.get("ok"):
            self._log("共享循环已刷新：%s（新增 %d、更新 %d、移除 %d、未变 %d，共 %d）" % (
                cn, res.get("added", 0), res.get("updated", 0),
                res.get("removed", 0), res.get("unchanged", 0), res.get("total", 0)))
            errs = [x for x in res.get("items") or [] if x.get("error")]
            for x in errs[:4]:
                self._log("共享循环拉取失败：%s %s" % (x.get("name") or x.get("id"), x.get("error")))
            if hasattr(self, "lbl_share_status") and self.cfg.get("share_server_url"):
                self.lbl_share_status.setText("已连接 %s · 共享循环 %d 条" % (
                    self.cfg.get("share_server_url"), res.get("total", 0)))
                set_prop(self.lbl_share_status, "status", "ok" if not errs else "warn")
            self._refresh_cycles()
            if not silent and errs:
                msg_warn(self, "部分共享循环拉取失败",
                         "\n".join("%s：%s" % (x.get("name") or x.get("id"), x.get("error")) for x in errs[:5]))
        else:
            err = res.get("error") or "刷新失败"
            self._log("刷新共享循环失败：%s" % err)
            if hasattr(self, "lbl_share_status"):
                self.lbl_share_status.setText(err)
                set_prop(self.lbl_share_status, "status", "bad" if self.cfg.get("share_server_url") else "warn")
            self._refresh_cycles()
            if not silent:
                msg_warn(self, "刷新共享循环", err)
        return res

    def do_remove_shared_cycle(self):
        c = self._selected_cycle_meta()
        if not c or c.get("source") != "shared":
            msg_info(self, "提示", "请先在「共享循环」列表中选择一条服务器共享循环（内置脚本不可移除）")
            return
        if not ask_yes_no(self, "移除共享缓存",
                          "确定从本机移除共享循环缓存「%s」？\n（不影响服务器与原作者；下次刷新会重新拉取）" % c["name"]):
            return
        if not remove_shared_cycle(self.token, c["name"]):
            msg_error(self, "移除失败", "共享缓存中找不到该循环记录")
            return
        if self.cfg.get("active_cycle") == c["name"] and self.cfg.get("active_class") == self.token:
            self.cfg["active_cycle"] = ""
            save_config(self.cfg)
        self._log("已移除共享循环缓存：%s" % c["name"])
        self._sel_source = "my"
        self._refresh_cycles()

    def _effective_keyset(self, token=None):
        token = token or self.token
        ks = copy.deepcopy(self.ks)
        client_dir = resolve_gui_client_dir(self.cfg)
        self.overlay = E.load_binding_overlay(client_dir, class_token=token)
        hit, miss = E.apply_bind_overlay(ks, token, self.overlay)
        return ks, hit, miss

    def _current_disabled(self, token, cycle_name):
        return E.get_disabled_steps(token, cycle_name)

    def _set_step_enabled(self, token, cycle_name, num, enabled):
        """技能勾选：取消勾选后运行该循环时跳过此步骤，并持久化到 data/cycle_disabled.json。"""
        cur = E.get_disabled_steps(token, cycle_name)
        if enabled:
            cur.discard(int(num))
        else:
            cur.add(int(num))
        ok = E.set_disabled_steps(token, cycle_name, cur)
        if not ok:
            self._log("保存技能勾选失败：%s / %s" % (token, cycle_name))
        if (E.cycle_control_key(token, cycle_name) == self._active_cycle_ck):
            self._active_disabled.clear()
            self._active_disabled.update(cur)
        return cur

    # 新增/编辑循环
    def do_add_cycle(self):
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        self._open_cycle_editor(None, cn)

    def do_edit_cycle(self):
        c = self._selected_cycle_meta()
        if not c:
            msg_info(self, "提示", "请先在列表中选择一条循环")
            return
        if c.get("readonly"):
            msg_info(self, "共享循环未公开源码",
                     "该循环未公开源码（只读）：只能使用、设置键位、勾选步骤，不能编辑。\n如需修改，请联系原作者公开源码后再添加。")
            return
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        self._open_cycle_editor(c, cn)

    def do_copy_cycle(self):
        c = self._selected_cycle_meta()
        if not c:
            msg_info(self, "提示", "请先在列表中选择一条循环")
            return
        if c.get("readonly"):
            msg_info(self, "共享循环未公开源码", "该循环未公开源码（只读），不能复制/编辑。")
            return
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        try:
            txt = E.read_text(c["path"])
        except Exception as e:
            msg_error(self, "读取失败", repr(e))
            return
        self._open_cycle_editor(None, cn, initial_text=txt,
                                initial_name=c["name"] + " - 副本",
                                initial_desc=c["desc"], origin_meta=c)

    def do_del_cycle(self):
        c = self._selected_cycle_meta()
        if not c:
            msg_info(self, "提示", "请先在列表中选择一条循环")
            return
        if c.get("source") == "builtin":
            msg_info(self, "内置脚本", "内置脚本不能删除；如需修改请点「编辑」另存为我的循环。")
            return
        if c.get("source") == "shared":
            self.do_remove_shared_cycle()
            return
        if c.get("readonly"):
            ask_msg = "确定删除共享循环只读副本「%s」？\n%s\n（仅移除本地副本，不影响服务器与共享循环区）" % (
                c["name"], c["path"])
        else:
            ask_msg = "确定删除循环「%s」？\n%s" % (c["name"], c["path"])
        if not ask_yes_no(self, "删除循环", ask_msg):
            return
        try:
            os.remove(c["path"])
        except Exception as e:
            msg_error(self, "删除失败", repr(e))
            return
        _remove_added_local(c["path"])
        if self.cfg.get("active_cycle") == c["name"] and self.cfg.get("active_class") == self.token:
            self.cfg["active_cycle"] = ""
            save_config(self.cfg)
        self._log("已删除循环：%s" % c["name"])
        self._refresh_cycles()

    def _switch_class_token(self, token):
        if token not in self._classes:
            return False
        row = self._classes.index(token)
        self.class_list.blockSignals(True)
        self.class_list.setCurrentRow(row)
        self.class_list.blockSignals(False)
        self.token = token
        self.cfg["active_class"] = token
        save_config(self.cfg)
        self._refresh_cycles()
        self._update_bottom()
        return True

    def do_import_cycle(self):
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        if not cn:
            return
        p, _ = QFileDialog.getOpenFileName(
            self, "导入循环 INI", "",
            "循环文件 (*.INI *.ini);;所有文件 (*.*)")
        if not p:
            return
        try:
            txt = E.read_text(p)
        except Exception as e:
            msg_error(self, "读取失败", repr(e))
            return
        pname, desc, ok, errs, n = parse_cycle_text(txt)
        if pname is None:
            msg_error(self, "导入失败", "没有找到 [循环名] 段")
            return
        if errs:
            if not ask_yes_no(self, "存在解析错误",
                              "循环有 %d 个条件解析错误：\n%s\n\n仍然导入？" % (
                                  len(errs), "\n".join(errs[:5]))):
                return
        name = pname
        existing = [c for c in list_class_cycles(cn) if c["name"] == pname]
        overwrite_path = None
        if existing:
            c0 = existing[0]
            if c0.get("source") != "local" or c0.get("readonly"):
                name = _unique_cycle_name(cn, pname, "导入")
            elif ask_yes_no(self, "覆盖同名循环", "当前职业已存在同名循环「%s」：\n%s\n\n覆盖该循环？" % (pname, c0["path"])):
                overwrite_path = c0["path"]
            else:
                name = _unique_cycle_name(cn, pname, "导入")
        try:
            if overwrite_path:
                outpath = overwrite_path
                with open(outpath, "wb") as f:
                    f.write(txt.encode("gb18030", "replace"))
            else:
                txt2 = txt
                if name != pname:
                    txt2 = render_cycle_doc(parse_cycle_doc(txt), name=name, desc=desc)
                outpath = save_my_cycle_text(cn, name, txt2)
        except Exception as e:
            msg_error(self, "导入失败", repr(e))
            return
        self._log("已导入循环：%s -> %s（步骤 %d，错误 %d）" % (name, outpath, n, len(errs)))
        self._refresh_cycles()

    def do_export_cycle(self):
        c = self._selected_cycle_meta()
        if not c:
            msg_info(self, "提示", "请先在列表中选择一条循环")
            return
        if c.get("readonly"):
            msg_info(self, "共享循环未公开源码", "该循环未公开源码（只读），不能导出。")
            return
        p, _ = QFileDialog.getSaveFileName(
            self, "导出循环 INI", safe_filename(c["name"]) + ".INI",
            "循环文件 (*.INI *.ini);;所有文件 (*.*)")
        if not p:
            return
        try:
            txt = E.read_text(c["path"])
            with open(p, "wb") as f:
                f.write(txt.encode("gb18030", "replace"))
            self._log("已导出循环：%s -> %s" % (c["name"], p))
            msg_info(self, "导出成功", "已导出到：\n%s" % p)
        except Exception as e:
            msg_error(self, "导出失败", repr(e))

    def do_open_share_dialog(self):
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        if not cn:
            return
        token = self.token
        dlg = QDialog(self)
        dlg.setWindowTitle("发布共享循环 · " + cn)
        dlg.resize(920, 620)
        dlg.setMinimumSize(780, 500)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(16, 14, 16, 14)
        v.setSpacing(10)
        head = QHBoxLayout()
        ht = QLabel("发布共享循环")
        ht.setObjectName("pageTitle")
        ht.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        head.addWidget(ht)
        hs = QLabel("共享循环保存在服务器；这里把“我的循环”发布到服务器，其他玩家在下方共享循环区拉取")
        hs.setObjectName("pageSub")
        head.addWidget(hs, 1)
        v.addLayout(head)

        srv_row = QHBoxLayout()
        srv_row.setSpacing(8)
        srv_lbl = QLabel("服务器")
        srv_lbl.setObjectName("fieldLabel")
        srv_row.addWidget(srv_lbl)
        srv_txt = QLabel(self.cfg.get("share_server_url") or "未配置（请到「选项设置 → 共享服务器」填写）")
        srv_txt.setObjectName("muted")
        srv_txt.setTextInteractionFlags(Qt.TextSelectableByMouse)
        srv_row.addWidget(srv_txt, 1)
        btn_srv_refresh = make_btn("刷新共享列表", "refresh")
        srv_row.addWidget(btn_srv_refresh)
        v.addLayout(srv_row)

        arow = QHBoxLayout()
        arow.setSpacing(8)
        alb = QLabel("作者署名")
        alb.setObjectName("fieldLabel")
        arow.addWidget(alb)
        ed_author = QLineEdit(self.cfg.get("author_name") or "")
        ed_author.setPlaceholderText("发布后在共享循环上显示的作者名（必填）")
        ed_author.setFixedWidth(260)
        arow.addWidget(ed_author)
        self.chk_share_public = QCheckBox("公开源码（其他玩家可查看并编辑；不勾选=加密只读）")
        self.chk_share_public.setChecked(False)
        arow.addWidget(self.chk_share_public)
        arow.addStretch(1)
        v.addLayout(arow)

        vtip = QLabel("不公开源码：循环内容在客户端加密后再上传（服务端只存密文），其他玩家只能使用/设置键位/勾选步骤，"
                      "不能编辑、复制或导出；公开源码：上传明文 INI，其他玩家可编辑（保存为对方自己的循环）。共享内容不含键位。")
        vtip.setObjectName("muted")
        vtip.setWordWrap(True)
        v.addWidget(vtip)

        mtitle = QLabel("我的循环（可发布；内置脚本请先编辑另存为我的循环）")
        mtitle.setObjectName("cardTitle")
        v.addWidget(mtitle)
        mcard = QFrame()
        mcard.setObjectName("card")
        ml = QVBoxLayout(mcard)
        ml.setContentsMargins(1, 1, 1, 1)
        tv_mine = QTableWidget(0, 4)
        tv_mine.setHorizontalHeaderLabels(["选择", "循环名称", "来源", "说明"])
        tv_mine.verticalHeader().setVisible(False)
        tv_mine.verticalHeader().setDefaultSectionSize(30)
        tv_mine.setShowGrid(False)
        tv_mine.setAlternatingRowColors(True)
        tv_mine.setSelectionBehavior(QAbstractItemView.SelectRows)
        tv_mine.setEditTriggers(QAbstractItemView.NoEditTriggers)
        mh = tv_mine.horizontalHeader()
        mh.setSectionResizeMode(0, QHeaderView.Fixed)
        mh.setSectionResizeMode(1, QHeaderView.Interactive)
        mh.setSectionResizeMode(2, QHeaderView.Fixed)
        mh.setSectionResizeMode(3, QHeaderView.Stretch)
        tv_mine.setColumnWidth(0, 48)
        tv_mine.setColumnWidth(1, 210)
        tv_mine.setColumnWidth(2, 70)
        ml.addWidget(tv_mine)
        v.addWidget(mcard, 1)

        mbtns = QHBoxLayout()
        mbtns.setSpacing(8)
        btn_all = make_btn("全选", "check")
        btn_none = make_btn("全不选")
        btn_publish = make_btn("发布到服务器", "upload", "primary", "#ffffff")
        btn_close = make_btn("关闭")
        for b in (btn_all, btn_none, btn_publish):
            mbtns.addWidget(b)
        mbtns.addStretch(1)
        mbtns.addWidget(btn_close)
        v.addLayout(mbtns)

        self.lbl_share_dialog_status = QLabel("")
        self.lbl_share_dialog_status.setObjectName("infoLabel")
        v.addWidget(self.lbl_share_dialog_status)

        mine_metas = []

        def refresh_tables():
            nonlocal mine_metas
            mine_metas = []
            tv_mine.setRowCount(0)
            for c in list_class_cycles(cn):
                if c.get("source") != "local" or c.get("readonly"):
                    continue
                mine_metas.append(c)
                r = tv_mine.rowCount()
                tv_mine.insertRow(r)
                chk = QTableWidgetItem("")
                chk.setFlags(Qt.ItemIsUserCheckable | Qt.ItemIsEnabled | Qt.ItemIsSelectable)
                chk.setCheckState(Qt.Unchecked)
                chk.setData(Qt.UserRole, r)
                chk.setTextAlignment(Qt.AlignCenter)
                tv_mine.setItem(r, 0, chk)
                tv_mine.setItem(r, 1, QTableWidgetItem(c["name"]))
                src = QTableWidgetItem(c.get("source_label") or "自定义")
                src.setTextAlignment(Qt.AlignCenter)
                tv_mine.setItem(r, 2, src)
                desc = QTableWidgetItem(c.get("desc") or "")
                desc.setToolTip(c.get("desc") or "")
                tv_mine.setItem(r, 3, desc)

        def check_all(state):
            for r in range(tv_mine.rowCount()):
                it = tv_mine.item(r, 0)
                if it:
                    it.setCheckState(state)

        def selected_metas():
            out = []
            for r in range(tv_mine.rowCount()):
                it = tv_mine.item(r, 0)
                if it and it.checkState() == Qt.Checked and r < len(mine_metas):
                    out.append(mine_metas[r])
            return out

        def save_author():
            self.cfg["author_name"] = ed_author.text().strip()
            save_config(self.cfg)

        def do_publish():
            author = ed_author.text().strip()
            if not author:
                msg_warn(dlg, "缺少作者署名", "请先填写作者署名再发布到服务器。")
                return
            metas = selected_metas()
            if not metas:
                msg_warn(dlg, "请选择循环", "请勾选至少一条“我的循环”。")
                return
            if not (self.cfg.get("share_server_url") or "").strip():
                msg_warn(dlg, "未配置共享服务器",
                         "请先到「选项设置 → 共享服务器」填写服务器地址并保存。")
                return
            save_author()
            public = bool(self.chk_share_public.isChecked())
            self.lbl_share_dialog_status.setText("正在发布…")
            QApplication.processEvents()
            try:
                res = publish_cycles_to_server(metas, token, cn, author, public, self.cfg)
            except Exception as e:
                res = {"ok": False, "published": [], "failed": [(x.get("name"), str(e)) for x in metas],
                       "error": str(e)}
            if res.get("ok"):
                self._log("已发布共享循环到服务器：%s（作者 %s，%s，成功 %d，失败 %d）" % (
                    cn, author, "公开源码" if public else "不公开源码",
                    len(res.get("published") or []), len(res.get("failed") or [])))
                self.lbl_share_dialog_status.setText("发布成功 %d 条，正在刷新共享列表…" % len(res["published"]))
                QApplication.processEvents()
                self.do_refresh_shared_server(silent=True)
                msg = "已发布 %d 条循环到服务器：\n%s\n\n源码状态：%s\n共享包不含键位；其他玩家在下方共享循环区拉取。" % (
                    len(res["published"]),
                    "、".join(x["name"] for x in res["published"][:6]),
                    "公开源码（可编辑）" if public else "不公开源码（加密只读）")
                if res.get("failed"):
                    msg += "\n\n失败 %d 条：%s" % (
                        len(res["failed"]), "；".join("%s %s" % x for x in res["failed"][:4]))
                msg_info(dlg, "发布完成", msg)
                self.lbl_share_dialog_status.setText("发布完成，共享循环已刷新")
            else:
                self.lbl_share_dialog_status.setText(res.get("error") or "发布失败")
                msg_error(dlg, "发布失败", (res.get("error") or "发布失败") +
                          (("\n" + "；".join("%s %s" % x for x in (res.get("failed") or [])[:4])) if res.get("failed") else ""))

        def do_refresh_from_dialog():
            self.do_refresh_shared_server()
            refresh_tables()
            self.lbl_share_dialog_status.setText("共享列表已刷新")

        btn_all.clicked.connect(lambda: check_all(Qt.Checked))
        btn_none.clicked.connect(lambda: check_all(Qt.Unchecked))
        btn_publish.clicked.connect(do_publish)
        btn_srv_refresh.clicked.connect(do_refresh_from_dialog)
        btn_close.clicked.connect(dlg.accept)
        refresh_tables()
        apply_dark_title(dlg)
        _center_on_parent(dlg, self)
        dlg.exec()
        save_author()

    def _editor_skill_choices(self, doc, ctx):
        vals = []
        try:
            steps_map = self.ks.get("classes", {}).get(self.token, {}).get("steps", {})
            vals.extend(steps_map.keys())
        except Exception:
            pass
        try:
            vals.extend((ctx.idmap or {}).keys())
        except Exception:
            pass
        for st in (doc or {}).get("steps") or []:
            if st.get("skill"):
                vals.append(st.get("skill"))
        return sorted(set(str(x).strip() for x in vals
                          if str(x).strip() and not str(x).startswith(("{", "$"))))

    def _open_cycle_editor(self, meta, cn, initial_text=None, initial_name=None, initial_desc=None,
                           origin_meta=None):
        if meta and meta.get("readonly"):
            msg_info(self, "共享循环未公开源码", "该循环未公开源码（只读），只能使用/设置键位/勾选步骤，不能编辑。")
            return
        dlg = QDialog(self)
        dlg.setWindowTitle(("编辑循环" if meta else "新增循环") + " · " + cn)
        dlg.resize(1120, 740)
        dlg.setMinimumSize(920, 600)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(18, 16, 18, 16)
        v.setSpacing(10)

        if meta:
            base_text = E.read_text(meta["path"])
        elif initial_text is not None:
            base_text = initial_text
        else:
            base_text = make_template("新循环", "")
        doc = parse_cycle_doc(base_text)
        init_name = meta["name"] if meta else (initial_name or doc.get("name") or "")
        init_desc = meta["desc"] if meta else (initial_desc if initial_desc is not None else (doc.get("desc") or ""))

        head = QHBoxLayout()
        ht = QLabel("编辑循环" if meta else "新增循环")
        ht.setObjectName("pageTitle")
        ht.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        head.addWidget(ht)
        hs = QLabel("选择表达式编辑 · 中文条件说明 · 保存为 GB18030")
        hs.setObjectName("pageSub")
        head.addWidget(hs)
        head.addStretch(1)
        btn_talent = make_btn("推荐天赋", "link", "ghost", "#93a6ba")
        head.addWidget(btn_talent)
        ch = make_chip("职业：%s" % cn, "true")
        head.addWidget(ch)
        v.addLayout(head)

        fcard = QFrame()
        fcard.setObjectName("card")
        fl = QHBoxLayout(fcard)
        fl.setContentsMargins(14, 10, 14, 10)
        fl.setSpacing(10)
        nlb = QLabel("循环名称")
        nlb.setObjectName("fieldLabel")
        fl.addWidget(nlb)
        var_name = QLineEdit(init_name)
        var_name.setPlaceholderText("例如：80狂暴战单群一体")
        var_name.setFixedWidth(250)
        fl.addWidget(var_name)
        dlb = QLabel("说明")
        dlb.setObjectName("fieldLabel")
        fl.addWidget(dlb)
        var_desc = QLineEdit(init_desc)
        var_desc.setPlaceholderText("可选：这条循环的用途/适用天赋")
        fl.addWidget(var_desc, 1)
        v.addWidget(fcard)

        tb = QHBoxLayout()
        tb.setSpacing(6)
        btn_add_step = make_btn("新增步骤", "plus")
        btn_edit_step = make_btn("编辑步骤…（双击）", "edit")
        btn_del_step = make_btn("删除步骤", "trash")
        btn_up = make_btn("上移", "arrow-up")
        btn_down = make_btn("下移", "arrow-down")
        btn_raw = make_btn("高级源码…", "code")
        for b in (btn_add_step, btn_edit_step, btn_del_step, btn_up, btn_down, btn_raw):
            tb.addWidget(b)
        tb.addStretch(1)
        tb_hint = QLabel("“公共GCD”可勾选：勾选=有GCD；取消=无GCD（此技能不需公共冷却时间，表达式加 *）")
        tb_hint.setObjectName("muted")
        tb.addWidget(tb_hint)
        v.addLayout(tb)

        ctx_ref = {"ctx": make_cycle_ctx(base_text)}
        skill_choices = self._editor_skill_choices(doc, ctx_ref["ctx"])

        tcard = QFrame()
        tcard.setObjectName("card")
        tl = QVBoxLayout(tcard)
        tl.setContentsMargins(1, 1, 1, 1)
        tv = QTableWidget(0, 6)
        tv.setObjectName("stepTable")
        tv.setHorizontalHeaderLabels(["#", "技能 / 动作", "键位", "公共GCD", "条件说明（中文）", "原始表达式"])
        tv.verticalHeader().setVisible(False)
        tv.verticalHeader().setDefaultSectionSize(30)
        tv.setShowGrid(False)
        tv.setAlternatingRowColors(True)
        tv.setSelectionBehavior(QAbstractItemView.SelectRows)
        tv.setSelectionMode(QAbstractItemView.SingleSelection)
        tv.setEditTriggers(QAbstractItemView.NoEditTriggers)
        th = tv.horizontalHeader()
        th.setHighlightSections(False)
        th.setFixedHeight(30)
        th.setSectionResizeMode(0, QHeaderView.Fixed)
        th.setSectionResizeMode(1, QHeaderView.Interactive)
        th.setSectionResizeMode(2, QHeaderView.Interactive)
        th.setSectionResizeMode(3, QHeaderView.Fixed)
        th.setSectionResizeMode(4, QHeaderView.Stretch)
        th.setSectionResizeMode(5, QHeaderView.Interactive)
        tv.setColumnWidth(0, 40)
        tv.setColumnWidth(1, 140)
        tv.setColumnWidth(2, 104)
        tv.setColumnWidth(3, 78)
        tv.setColumnWidth(5, 320)
        tl.addWidget(tv)
        v.addWidget(tcard, 1)

        bot = QHBoxLayout()
        bot.setSpacing(8)
        info = QLabel("")
        info.setObjectName("infoLabel")
        bot.addWidget(info, 1)
        btn_import = make_btn("从文件导入", "folder")
        btn_export = make_btn("导出…", "save")
        btn_validate = make_btn("校验", "check")
        btn_cancel = make_btn("取消")
        btn_save = make_btn("保存", "save", "primary", "#ffffff")
        for b in (btn_import, btn_export, btn_validate, btn_cancel, btn_save):
            bot.addWidget(b)
        v.addLayout(bot)

        state = {"updating": False}

        def set_info(text, state_name=None):
            info.setText(text)
            info.setProperty("state", state_name or "")
            repolish(info)

        def current_key_text(skill):
            try:
                ks_eff, _hit, _miss = self._effective_keyset()
                steps_map = ks_eff.get("classes", {}).get(self.token, {}).get("steps", {})
                inf = steps_map.get(skill)
                if not inf:
                    return "—"
                k = inf.get("key")
                if not k:
                    for vv in (inf.get("variants") or []):
                        if vv.get("key"):
                            k = vv.get("key")
                            break
                return k or "—"
            except Exception:
                return "—"

        def refresh_steps(select_row=None):
            state["updating"] = True
            try:
                tv.blockSignals(True)
                steps = doc.get("steps") or []
                tv.setRowCount(len(steps))
                mono = QFont("Consolas", 10)
                for row, st in enumerate(steps):
                    full = ("*" if st.get("no_gcd") else "") + str(st.get("expr") or "").strip()
                    desc = E.describe_expr(full, cycle=ctx_ref["ctx"]) if full.lstrip("*").strip() else "总是成立"
                    raw = QTableWidgetItem(full)
                    raw.setFont(mono)
                    raw.setForeground(QColor("#cdbb93"))
                    raw.setToolTip(desc)
                    dsc = QTableWidgetItem(desc)
                    dsc.setForeground(QColor("#f0e3c6"))
                    dsc.setToolTip("原始表达式：" + full)
                    gcd = QTableWidgetItem("无" if st.get("no_gcd") else "有")
                    gcd.setFlags(Qt.ItemIsUserCheckable | Qt.ItemIsEnabled | Qt.ItemIsSelectable)
                    gcd.setCheckState(Qt.Unchecked if st.get("no_gcd") else Qt.Checked)
                    gcd.setData(Qt.UserRole, row)
                    gcd.setTextAlignment(Qt.AlignCenter)
                    gcd.setToolTip("勾选=此技能有公共冷却时间(GCD)；取消勾选=不需公共GCD（可在GCD中施放）")
                    gcd.setForeground(QColor("#ffd166") if not st.get("no_gcd") else QColor("#8fdd76"))
                    num = QTableWidgetItem(str(row + 1))
                    num.setTextAlignment(Qt.AlignCenter)
                    num.setForeground(QColor("#a39374"))
                    sk = QTableWidgetItem(str(st.get("skill") or ""))
                    sk.setForeground(QColor("#f0e3c6"))
                    key = QTableWidgetItem(current_key_text(st.get("skill")))
                    key.setTextAlignment(Qt.AlignCenter)
                    key.setFont(mono)
                    key.setForeground(QColor("#ffd166") if key.text() != "—" else QColor("#7a6f5c"))
                    for col, it in enumerate((num, sk, key, gcd, dsc, raw)):
                        tv.setItem(row, col, it)
                if select_row is not None and 0 <= select_row < len(steps):
                    tv.selectRow(select_row)
                    tv.setCurrentCell(select_row, 1)
                elif steps and tv.currentRow() < 0:
                    tv.selectRow(0)
            finally:
                tv.blockSignals(False)
                state["updating"] = False

        def sel_row():
            if tv.selectionModel():
                rows = tv.selectionModel().selectedRows()
                if rows:
                    return rows[0].row()
            r = tv.currentRow()
            return r if 0 <= r < len(doc.get("steps") or []) else -1

        def on_step_item_changed(item):
            if state["updating"] or item is None or item.column() != 3:
                return
            row = item.row()
            steps = doc.get("steps") or []
            if row < 0 or row >= len(steps):
                return
            steps[row]["no_gcd"] = (item.checkState() != Qt.Checked)
            refresh_steps(select_row=row)

        def add_step():
            d2 = StepEditDialog(dlg, None, ctx_ref["ctx"], skill_choices)
            if d2.exec() == QDialog.Accepted and d2.result_step:
                doc.setdefault("steps", []).append(d2.result_step)
                sk = d2.result_step.get("skill")
                if sk and sk not in skill_choices:
                    skill_choices.append(sk)
                    skill_choices.sort()
                refresh_steps(len(doc["steps"]) - 1)
                set_info("已添加步骤：%s" % sk, "ok")

        def edit_step(row=None):
            r = sel_row() if row is None else row
            steps = doc.get("steps") or []
            if r < 0 or r >= len(steps):
                msg_info(dlg, "提示", "请先选择一行步骤")
                return
            d2 = StepEditDialog(dlg, steps[r], ctx_ref["ctx"], skill_choices)
            if d2.exec() == QDialog.Accepted and d2.result_step:
                steps[r] = d2.result_step
                sk = d2.result_step.get("skill")
                if sk and sk not in skill_choices:
                    skill_choices.append(sk)
                    skill_choices.sort()
                refresh_steps(r)

        def del_step():
            r = sel_row()
            steps = doc.get("steps") or []
            if r < 0 or r >= len(steps):
                msg_info(dlg, "提示", "请先选择要删除的步骤")
                return
            sk = steps[r].get("skill")
            if not ask_yes_no(dlg, "删除步骤", "确定删除步骤 #%d「%s」？" % (r + 1, sk)):
                return
            del steps[r]
            refresh_steps(min(r, len(steps) - 1) if steps else None)
            set_info("已删除步骤：%s" % sk, "ok")

        def move_step(delta):
            r = sel_row()
            steps = doc.get("steps") or []
            j = r + delta
            if r < 0 or j < 0 or j >= len(steps):
                return
            steps[r], steps[j] = steps[j], steps[r]
            refresh_steps(j)

        def do_talent():
            txt = render_cycle_doc(doc, var_name.text().strip() or doc.get("name") or "新循环",
                                   var_desc.text().strip())
            m = re.search(r"(?im)^\s*TalentLink\s*=\s*(\S+)\s*$", txt)
            url = m.group(1) if m else ""
            if not url:
                url = "https://fourcourtjester.github.io/CoAC-Hourglass/#/"
                QDesktopServices.openUrl(QUrl(url))
                set_info("本循环未设置 TalentLink，已打开 CoAC-Hourglass：%s" % url, "ok")
                return
            if not re.match(r"^https?://", url, re.I):
                url = "http://" + url
            QDesktopServices.openUrl(QUrl(url))
            set_info("已在浏览器打开推荐天赋：%s" % url, "ok")

        def open_raw():
            rd = QDialog(dlg)
            rd.setWindowTitle("高级源码（INI） · " + (var_name.text().strip() or cn))
            rd.resize(980, 660)
            rv = QVBoxLayout(rd)
            rv.setContentsMargins(14, 12, 14, 12)
            rv.setSpacing(8)
            rtip = QLabel("高级模式：直接编辑完整 INI（含 [MACROS] / [IDMAP-USER] / 条件组）。"
                          "应用后会同步回可视化步骤列表；建议优先用“选择表达式”编辑条件。")
            rtip.setObjectName("muted")
            rtip.setWordWrap(True)
            rv.addWidget(rtip)
            rc = QFrame()
            rc.setObjectName("card")
            rl = QVBoxLayout(rc)
            rl.setContentsMargins(1, 1, 1, 1)
            red = CodeEditor()
            rl.addWidget(red)
            red.setPlainText(render_cycle_doc(
                doc, var_name.text().strip() or doc.get("name") or "新循环", var_desc.text().strip()))
            rv.addWidget(rc, 1)
            rinfo = QLabel("")
            rinfo.setObjectName("infoLabel")
            rv.addWidget(rinfo)
            rbot = QHBoxLayout()
            rbot.addStretch(1)
            r_val = make_btn("校验", "check")
            r_cancel = make_btn("取消")
            r_apply = make_btn("应用到可视化", "check", "primary", "#ffffff")
            for b in (r_val, r_cancel, r_apply):
                rbot.addWidget(b)
            rv.addLayout(rbot)

            def r_validate(show=True):
                pname, d, ok, errs, n = parse_cycle_text(red.toPlainText())
                if pname is None:
                    if show:
                        rinfo.setText("校验失败：" + "；".join(errs))
                    return False
                if errs:
                    if show:
                        rinfo.setText("步骤 %d，解析错误 %d：%s" % (n, len(errs), "；".join(errs[:3])))
                    return False
                if show:
                    rinfo.setText("校验通过：循环 [%s]，动作步骤 %d" % (pname, n))
                return True

            def r_apply():
                txt2 = red.toPlainText()
                pname, d, ok, errs, n = parse_cycle_text(txt2)
                if pname is None or errs:
                    if not ask_yes_no(rd, "存在解析错误",
                                      "循环有 %d 个条件解析错误：\n%s\n\n仍然应用？" % (
                                          len(errs), "\n".join(errs[:5]))):
                        return
                new_doc = parse_cycle_doc(txt2)
                doc.clear()
                doc.update(new_doc)
                if pname:
                    var_name.setText(pname)
                if d:
                    var_desc.setText(d)
                ctx_ref["ctx"] = make_cycle_ctx(txt2)
                for st in doc.get("steps") or []:
                    sk = st.get("skill")
                    if sk and sk not in skill_choices:
                        skill_choices.append(sk)
                skill_choices.sort()
                rd.accept()

            r_val.clicked.connect(lambda: r_validate(True))
            r_cancel.clicked.connect(rd.reject)
            r_apply.clicked.connect(r_apply)
            apply_dark_title(rd)
            _center_on_parent(rd, dlg)
            if rd.exec() == QDialog.Accepted:
                refresh_steps(0 if doc.get("steps") else None)
                set_info("已应用高级源码：动作步骤 %d" % len(doc.get("steps") or []), "ok")

        def do_import():
            p, _ = QFileDialog.getOpenFileName(
                dlg, "导入循环 INI", "",
                "循环文件 (*.INI *.ini);;所有文件 (*.*)")
            if not p:
                return
            txt2 = E.read_text(p)
            name, desc, ok, errs, n = parse_cycle_text(txt2)
            new_doc = parse_cycle_doc(txt2)
            doc.clear()
            doc.update(new_doc)
            ctx_ref["ctx"] = make_cycle_ctx(txt2)
            if name:
                var_name.setText(name)
                var_desc.setText(desc)
            for st in doc.get("steps") or []:
                sk = st.get("skill")
                if sk and sk not in skill_choices:
                    skill_choices.append(sk)
            skill_choices.sort()
            refresh_steps(0 if doc.get("steps") else None)
            set_info("已导入 %s（步骤 %d，错误 %d）" % (os.path.basename(p), n, len(errs)),
                     "ok" if not errs else "err")

        def do_validate():
            name = var_name.text().strip() or doc.get("name") or "新循环"
            txt = render_cycle_doc(doc, name, var_desc.text().strip())
            pname, desc, ok, errs, n = parse_cycle_text(txt)
            if pname is None:
                set_info("校验失败：" + "；".join(errs), "err")
                return False
            if errs:
                set_info("校验：步骤 %d，解析错误 %d：%s" % (
                    n, len(errs), "；".join(errs[:3])), "err")
                return False
            with_gcd = sum(1 for st in (doc.get("steps") or []) if not st.get("no_gcd"))
            no_gcd = sum(1 for st in (doc.get("steps") or []) if st.get("no_gcd"))
            set_info("校验通过：循环 [%s]，动作步骤 %d（有GCD %d / 无GCD %d）" % (
                pname, n, with_gcd, no_gcd), "ok")
            if desc and not var_desc.text().strip():
                var_desc.setText(desc)
            return True

        def do_save():
            name = var_name.text().strip()
            if not name:
                msg_warn(dlg, "提示", "请填写循环名称")
                return
            desc = var_desc.text().strip()
            txt = render_cycle_doc(doc, name, desc)
            pname, d, ok, errs, n = parse_cycle_text(txt)
            if pname is None or errs:
                if not ask_yes_no(dlg, "存在解析错误",
                                  "循环有 %d 个条件解析错误：\n%s\n\n仍然保存？" % (
                                      len(errs), "\n".join(errs[:5]))):
                    return
            outdir = os.path.join(MY_CYCLES_DIR, cn)
            os.makedirs(outdir, exist_ok=True)
            is_local = bool(meta and meta.get("source") == "local")
            if is_local:
                outpath = meta["path"]
                if os.path.basename(outpath) != safe_filename(name) + ".INI":
                    outpath = os.path.join(outdir, safe_filename(name) + ".INI")
            else:
                # 内置脚本 / 共享循环（公开源码）：编辑保存为我的循环，不改动内置文件与服务器缓存
                # 同名会与内置/共享循环冲突（键位与启用按名称定位），自动加后缀保证唯一
                if any(c["name"] == name for c in list_class_cycles(cn)):
                    name = _unique_cycle_name(cn, name, "我的")
                    var_name.setText(name)
                    txt = render_cycle_doc(doc, name, desc)
                outpath = os.path.join(outdir, safe_filename(name) + ".INI")
                if os.path.exists(outpath):
                    legacy_builtin_copy = bool(meta and meta.get("source") == "builtin" and _is_builtin_cycle(outpath))
                    if not legacy_builtin_copy and not ask_yes_no(
                            dlg, "覆盖确认", "已存在同名文件：\n%s\n覆盖？" % outpath):
                        return
            try:
                with open(outpath, "wb") as f:
                    f.write(txt.encode("gb18030", "replace"))
            except Exception as e:
                msg_error(dlg, "保存失败", repr(e))
                return
            if is_local and meta["path"] != outpath and os.path.exists(meta["path"]):
                try:
                    os.remove(meta["path"])
                except Exception:
                    pass
            if is_local and meta and meta["path"] != outpath:
                _update_added_local(meta["path"], outpath, name)
            origin = meta if (meta and meta.get("source") in ("builtin", "shared")) else origin_meta
            if origin and origin.get("source") in ("builtin", "shared"):
                _register_added_shared(cn, origin, name, outpath, readonly=False)
            if not is_local and meta:
                self._log("已另存为我的循环：%s（来源：%s，原文件保留）" % (name, meta.get("source_label") or meta.get("source")))
            self._log("已保存循环：%s -> %s" % (name, outpath))
            dlg.accept()
            self._refresh_cycles()

        def do_export():
            name = var_name.text().strip() or "cycle"
            p, _ = QFileDialog.getSaveFileName(
                dlg, "导出循环 INI", safe_filename(name) + ".INI",
                "循环文件 (*.INI *.ini);;所有文件 (*.*)")
            if not p:
                return
            try:
                txt = render_cycle_doc(doc, name, var_desc.text().strip())
                with open(p, "wb") as f:
                    f.write(txt.encode("gb18030", "replace"))
                set_info("已导出到 %s" % p, "ok")
            except Exception as e:
                msg_error(dlg, "导出失败", repr(e))

        btn_add_step.clicked.connect(add_step)
        btn_edit_step.clicked.connect(lambda: edit_step())
        btn_del_step.clicked.connect(del_step)
        btn_up.clicked.connect(lambda: move_step(-1))
        btn_down.clicked.connect(lambda: move_step(1))
        btn_raw.clicked.connect(open_raw)
        tv.cellDoubleClicked.connect(lambda r, c: edit_step(r))
        tv.itemChanged.connect(on_step_item_changed)
        btn_import.clicked.connect(do_import)
        btn_export.clicked.connect(do_export)
        btn_talent.clicked.connect(do_talent)
        btn_validate.clicked.connect(do_validate)
        btn_cancel.clicked.connect(dlg.reject)
        btn_save.clicked.connect(do_save)
        refresh_steps(0 if doc.get("steps") else None)
        set_info("共 %d 个动作步骤；双击步骤或点“编辑步骤”可用选择表达式方式修改条件与公共GCD"
                 % len(doc.get("steps") or []))
        apply_dark_title(dlg)
        _center_on_parent(dlg, self)
        dlg.exec()

    # 启用 / 按键 / 宏
    def do_enable_cycle(self):
        c = self._selected_cycle_meta()
        if not c:
            msg_info(self, "提示", "请先在列表中选择一条循环")
            return
        self.cfg["active_class"] = self.token
        self.cfg["active_cycle"] = c["name"]
        save_config(self.cfg)
        self._log("已启用循环：%s / %s" % (
            self.ks["classes"].get(self.token, {}).get("cn", self.token), c["name"]))
        self._refresh_cycles()
        self._update_bottom()

    def _cycle_key_id(self, c=None):
        c = c or self._selected_cycle_meta()
        if not c:
            return ""
        token = self.cfg.get("active_class") if (c is self._selected_cycle_meta() and False) else self.token
        return "%s/%s" % (self.token, c["name"])

    def _get_cycle_trigger(self, c, kind):
        ck = self._cycle_key_id(c)
        pair = (self.cfg.get("cycle_keys") or {}).get(ck) or {}
        return pair.get(kind, "") or ""

    def _active_cycle_id(self):
        return "%s/%s" % (self.cfg.get("active_class") or self.token,
                          self.cfg.get("active_cycle") or "")

    def _activate_cycle_ck(self, ck):
        parts = str(ck).split("/", 1)
        if len(parts) != 2:
            return False
        token, name = parts
        if token not in self.ks.get("classes", {}):
            return False
        if not cycle_exists_in_library(self.ks, token, name):
            self._log("忽略失效的循环触发键：%s / %s（该循环不在当前循环库中）" % (token, name))
            try:
                if prune_stale_cycle_keys(self.cfg, self.ks):
                    save_config(self.cfg)
            except Exception:
                pass
            return False
        self.token = token
        self.cfg["active_class"] = token
        self.cfg["active_cycle"] = name
        save_config(self.cfg)
        try:
            row = self._classes.index(token)
            self.class_list.blockSignals(True)
            self.class_list.setCurrentRow(row)
            self.class_list.blockSignals(False)
        except Exception:
            pass
        self._refresh_cycles()
        self._update_bottom()
        return True

    def do_show_keys(self):
        c = self._selected_cycle_meta()
        if not c:
            msg_info(self, "提示", "请先在列表中选择一条循环")
            return
        dlg = QDialog(self)
        dlg.setWindowTitle("键位设置 · " + c["name"])
        dlg.resize(980, 620)
        dlg.setMinimumSize(820, 480)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(16, 14, 16, 14)
        v.setSpacing(10)

        head = QHBoxLayout()
        hico = QLabel()
        hico.setPixmap(class_pixmap(self.token, 26))
        head.addWidget(hico)
        ht = QLabel("键位设置")
        ht.setObjectName("pageTitle")
        ht.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        head.addWidget(ht)
        ks, hit, miss = self._effective_keyset()
        ov = self.overlay or {}
        hsub = QLabel("键位来源：%s  ｜  实际绑定命中 %d / 总计 %d" % (
            ov.get("path") or "未找到 bindings-cache.wtf", hit, hit + miss))
        if c.get("readonly"):
            hsub.setText(hsub.text() + "  ｜  共享循环·未公开源码（作者：%s）：只能设置键位/勾选步骤" % (
                c.get("author") or "未知"))
        elif c.get("source") == "builtin":
            hsub.setText(hsub.text() + "  ｜  内置脚本：可设置键位/勾选步骤，编辑会另存为我的循环")
        elif c.get("source") == "shared":
            hsub.setText(hsub.text() + "  ｜  共享循环·公开源码（作者：%s）：可设置键位/勾选步骤/编辑" % (
                c.get("author") or "未知"))
        game_tok = ""
        try:
            game_tok = E._sync_game_class_from_savedvars(
                resolve_gui_client_dir(self.cfg),
                "CoAAssistant.lua", ov.get("path"))
        except Exception:
            game_tok = ""
        if game_tok and game_tok != self.token:
            game_cn = self.ks.get("classes", {}).get(game_tok, {}).get("cn", game_tok)
            cur_cn = self.ks.get("classes", {}).get(self.token, {}).get("cn", self.token)
            hsub.setText(hsub.text() + "  ｜  注意：游戏角色是「%s」，与当前所选「%s」不一致！" % (game_cn, cur_cn))
            hsub.setStyleSheet("color: #ff7c6b;")
        hsub.setObjectName("pageSub")
        hsub.setWordWrap(True)
        head.addWidget(hsub, 1)
        v.addLayout(head)
        trig_box = QFrame()
        trig_box.setObjectName("statusBox")
        trig_lay = QHBoxLayout(trig_box)
        trig_lay.setContentsMargins(12, 8, 12, 8)
        trig_lay.setSpacing(8)
        tl1 = QLabel("本循环单发键")
        tl1.setObjectName("fieldLabel")
        trig_lay.addWidget(tl1)
        ed_single = HotkeyEdit(self._get_cycle_trigger(c, "single"),
                               placeholder="留空用全局（按键填写）")
        ed_single.setFixedWidth(150)
        trig_lay.addWidget(ed_single)
        tl2 = QLabel("连发键")
        tl2.setObjectName("fieldLabel")
        trig_lay.addWidget(tl2)
        ed_burst = HotkeyEdit(self._get_cycle_trigger(c, "burst"),
                              placeholder="留空用全局（按键填写）")
        ed_burst.setFixedWidth(150)
        trig_lay.addWidget(ed_burst)
        btn_save_trig = make_btn("保存触发键", "save")
        trig_lay.addWidget(btn_save_trig)
        trig_hint = QLabel("点框后直接按键填入；每个循环可单独绑定单发/连发键，留空用全局")
        trig_hint.setObjectName("muted")
        trig_lay.addWidget(trig_hint, 1)

        def save_trigger_keys():
            sg = ed_single.text().strip().upper()
            bg = ed_burst.text().strip().upper()
            bad = []
            for nm, val in (("单发键", sg), ("连发键", bg)):
                if val and not valid_hotkey(val, allow_single=True):
                    bad.append("%s=%s" % (nm, val))
            if bad:
                msg_warn(dlg, "热键格式有误", "无法解析：" + "，".join(bad) + "\n示例：F9 / CTRL-F9")
                return
            ck = self._cycle_key_id(c)
            globals_ = _hotkey_combos_global(self.cfg)
            for nm, val in (("单发键", sg), ("连发键", bg)):
                if val and val in globals_:
                    bad.append("%s=%s（与全局热键重复）" % (nm, val))
            for ok, opair in (self.cfg.get("cycle_keys") or {}).items():
                if ok == ck or not isinstance(opair, dict):
                    continue
                ovals = {(opair.get("single") or "").strip().upper(),
                         (opair.get("burst") or "").strip().upper()}
                for nm, val in (("单发键", sg), ("连发键", bg)):
                    if val and val in ovals:
                        bad.append("%s=%s（已被循环 %s 使用）" % (nm, val, ok))
            if bad:
                msg_warn(dlg, "热键冲突",
                         "以下循环触发键不可用：\n" + "\n".join(bad) +
                         "\n\n循环触发键不能与全局热键或其它循环重复，请更换后再保存。")
                return
            table = self.cfg.setdefault("cycle_keys", {})
            if sg or bg:
                table[ck] = {"single": sg, "burst": bg}
            else:
                table.pop(ck, None)
            save_config(self.cfg)
            self._log("已设置循环触发键：%s/%s 单发=%s 连发=%s" % (
                self.token, c["name"], sg or "-", bg or "-"))
            set_prop(trig_box, "status", "ok")

        btn_save_trig.clicked.connect(save_trigger_keys)
        v.addWidget(trig_box)
        note = QLabel("勾选/取消勾选可启用/禁用技能步骤（取消后运行本循环会跳过该步，立即生效）。\n"
                      "键位采用单修饰键 ALT- / CTRL- / SHIFT- + A-Z 0-9 F1-F12；被占用时插件自动顺延到下一个空闲键。\n"
                      "双击任意行可修改期望键位；需要按游戏里已设置的键位自动匹配时，关闭本窗口后点工具栏「自动匹配键位」。")
        note.setObjectName("muted")
        note.setWordWrap(True)
        v.addWidget(note)

        card = QFrame()
        card.setObjectName("card")
        cl = QVBoxLayout(card)
        cl.setContentsMargins(1, 1, 1, 1)
        tv = QTableWidget(0, 8)
        tv.setObjectName("keyTable")
        tv.setHorizontalHeaderLabels(["启用", "#", "技能 / 动作", "类型", "实际键位", "期望键位", "公共GCD", "条件说明（中文）"])
        tv.verticalHeader().setVisible(False)
        tv.verticalHeader().setDefaultSectionSize(34)
        tv.setShowGrid(False)
        tv.setAlternatingRowColors(True)
        tv.setSelectionBehavior(QAbstractItemView.SelectRows)
        tv.setSelectionMode(QAbstractItemView.SingleSelection)
        tv.setEditTriggers(QAbstractItemView.NoEditTriggers)
        tv.setFocusPolicy(Qt.NoFocus)
        hh = tv.horizontalHeader()
        hh.setHighlightSections(False)
        hh.setFixedHeight(32)
        hh.setSectionResizeMode(0, QHeaderView.Fixed)
        hh.setSectionResizeMode(1, QHeaderView.Fixed)
        hh.setSectionResizeMode(2, QHeaderView.Interactive)
        hh.setSectionResizeMode(3, QHeaderView.Fixed)
        hh.setSectionResizeMode(4, QHeaderView.Fixed)
        hh.setSectionResizeMode(5, QHeaderView.Fixed)
        hh.setSectionResizeMode(6, QHeaderView.Fixed)
        hh.setSectionResizeMode(7, QHeaderView.Stretch)
        tv.setColumnWidth(0, 48)
        tv.setColumnWidth(1, 40)
        tv.setColumnWidth(2, 170)
        tv.setColumnWidth(3, 56)
        tv.setColumnWidth(4, 100)
        tv.setColumnWidth(5, 100)
        tv.setColumnWidth(6, 66)
        cl.addWidget(tv)
        v.addWidget(card, 1)

        rowinfo = []
        all_step_nums = []
        desired = self._read_keydata_desired()
        mono = QFont("Consolas", 10)
        disabled_set = set(self._current_disabled(self.token, c["name"]))

        def style_key_row(r, off):
            for col in range(8):
                it = tv.item(r, col)
                if not it:
                    continue
                if col == 0:
                    continue
                if off:
                    it.setForeground(QColor("#7a6f5c"))
                elif col == 4:
                    txt = it.text()
                    it.setForeground(QColor("#ffd166") if txt != "（未映射）" else QColor("#7a6f5c"))
                elif col == 5:
                    it.setForeground(QColor("#ffc857"))
                elif col == 6:
                    it.setForeground(QColor("#8fdd76") if it.text() == "无" else QColor("#cdbb93"))
                elif col == 7:
                    it.setForeground(QColor("#f0e3c6"))
                elif col == 2:
                    it.setForeground(QColor("#f0e3c6"))
                else:
                    it.setForeground(QColor("#cdbb93"))

        try:
            cyc = E.Cycle(c["path"])
            steps_map = ks["classes"].get(self.token, {}).get("steps", {})
            for st in cyc.steps:
                inf = E.step_info_for_cycle(cyc, steps_map, st["skill"])
                if not inf:
                    skill = st["skill"]
                    if skill.startswith("(宏)"):
                        mname = skill[3:]
                        body = cyc.macros.get(mname) or cyc.macros.get(skill) or ""
                        inf = {"kind": "macro", "macro_name": mname, "body": body, "key": ""}
                    elif not skill.startswith(("{", "$")):
                        ids = list(cyc.idmap.get(skill) or self.names.get(skill) or [])
                        if not ids and str(skill).isdigit():
                            ids = [int(skill)]
                        inf = {"kind": "spell", "spell": skill, "ids": ids, "key": ""}
                kind = inf.get("kind", "")
                if kind == "none" or not inf.get("key"):
                    key = "（未映射）"
                else:
                    key = inf["key"]
                extra = inf.get("macro_name") or inf.get("spell") or ""
                want = desired.get((kind, extra), inf.get("key") or "-") if kind != "none" else "-"
                no_gcd = bool(st.get("force") or st.get("no_gcd"))
                try:
                    cdesc = E.describe_expr(st["expr"], cycle=cyc)
                except Exception:
                    cdesc = str(st["expr"])
                r = tv.rowCount()
                tv.insertRow(r)
                off = st["num"] in disabled_set
                chk = QTableWidgetItem("")
                chk.setFlags(Qt.ItemIsUserCheckable | Qt.ItemIsEnabled | Qt.ItemIsSelectable)
                chk.setCheckState(Qt.Unchecked if off else Qt.Checked)
                chk.setData(Qt.UserRole, st["num"])
                chk.setTextAlignment(Qt.AlignCenter)
                vals = ["", str(st["num"]), str(st["skill"]), kind or "-", key, want or "-",
                        "无" if no_gcd else "有", cdesc]
                for col, txt in enumerate(vals):
                    it = chk if col == 0 else QTableWidgetItem(txt)
                    if col in (0, 1, 3, 4, 5, 6):
                        it.setTextAlignment(Qt.AlignCenter)
                    if col in (4, 5):
                        it.setFont(mono)
                    if kind == "macro" and inf.get("body"):
                        it.setToolTip(inf.get("body"))
                    if col == 7:
                        it.setToolTip("宏名/说明：%s\n原始表达式：%s" % (extra, st["expr"]))
                    tv.setItem(r, col, it)
                style_key_row(r, off)
                rowinfo.append((kind, extra, st["skill"], st["num"]))
                all_step_nums.append(st["num"])
        except Exception as e:
            msg_error(dlg, "解析失败", repr(e))

        def apply_disabled(newset, log_it=True):
            nonlocal disabled_set
            disabled_set = set(int(x) for x in newset)
            ok = E.set_disabled_steps(self.token, c["name"], disabled_set)
            if not ok:
                self._log("保存技能勾选失败：%s / %s" % (self.token, c["name"]))
            if E.cycle_control_key(self.token, c["name"]) == self._active_cycle_ck:
                self._active_disabled.clear()
                self._active_disabled.update(disabled_set)
            self._updating_keydlg = True
            tv.blockSignals(True)
            try:
                for r, ri in enumerate(rowinfo):
                    off = ri[3] in disabled_set
                    it = tv.item(r, 0)
                    if it:
                        it.setCheckState(Qt.Unchecked if off else Qt.Checked)
                    style_key_row(r, off)
            finally:
                tv.blockSignals(False)
                self._updating_keydlg = False
            if log_it:
                self._log("已保存技能勾选：%s / %s 禁用 %d 步" % (
                    self.token, c["name"], len(disabled_set)))
            return disabled_set

        def on_key_item_changed(item):
            if self._updating_keydlg or item is None or item.column() != 0:
                return
            num = item.data(Qt.UserRole)
            if num is None:
                return
            ns = set(disabled_set)
            if item.checkState() == Qt.Checked:
                ns.discard(int(num))
            else:
                ns.add(int(num))
            apply_disabled(ns)

        tv.itemChanged.connect(on_key_item_changed)

        def change_key(row=None, col=None):
            if col == 0:
                return
            r = row if row is not None else tv.currentRow()
            if r < 0:
                msg_info(dlg, "提示", "请先选择一行")
                return
            kind, extra, skill, _num = rowinfo[r] if r < len(rowinfo) else ("", "", "", 0)
            if kind not in ("macro", "spell") or not extra:
                msg_info(dlg, "提示", "该步骤没有可修改的键位")
                return
            old = tv.item(r, 5).text() if tv.item(r, 5) else "-"
            nk = ask_text(
                dlg, "修改键位",
                "为 %s（%s）设置期望键位。\n"
                "点下面输入框后直接按下组合键即可自动填入：ALT- / CTRL- / SHIFT- + A-Z 0-9 F1-F12。\n"
                "如该键已被你占用，插件会顺延到下一个空闲键；游戏内 /reload 生效。" % (skill, extra),
                old if old and old != "-" else "ALT-X",
                capture=True, allow_single=False)
            if nk is None:
                return
            nk = nk.strip().upper()
            if not valid_hotkey(nk, allow_single=False):
                msg_warn(dlg, "无效键位",
                         "请使用单修饰键组合：ALT-/CTRL-/SHIFT- + A-Z 0-9 F1-F12（不能 ALT-F4，且只支持单修饰键）")
                return
            cidx = self.ks["classes"].get(self.token, {}).get("index", 0)
            added = False
            if (kind, extra) in desired or extra in steps_map:
                ok, msg = self._write_keydata_desired(cidx, kind, extra, nk)
            else:
                ids = list(cyc.idmap.get(skill) or self.names.get(skill) or [])
                if not ids and str(skill).isdigit():
                    ids = [int(skill)]
                body = ""
                if kind == "macro":
                    mn = extra
                    body = cyc.macros.get(mn) or cyc.macros.get(skill) or ""
                ok, msg, entry = self._add_keydata_entry(
                    cidx, kind, extra, nk, ids=ids, body=body, skill=skill)
                if ok:
                    steps_map[skill] = entry
                    try:
                        self.ks["classes"][self.token]["steps"][skill] = entry
                    except Exception:
                        pass
                    desired[(kind, extra)] = nk
                    added = True
            if not ok:
                msg_error(dlg, "修改失败", msg)
                return
            if tv.item(r, 5):
                tv.item(r, 5).setText(nk)
            self._log("%s：%s (%s) %s -> %s（游戏内 /reload 生效）" % (
                "已添加键位条目" if added else "已修改期望键位", skill, extra, old, nk))
            self._sync_deployed_keydata()

        tv.cellDoubleClicked.connect(lambda row, col: change_key(row, col))

        bot = QHBoxLayout()
        bot.setSpacing(8)
        btn_all = make_btn("全选", "check")
        btn_all.clicked.connect(lambda: apply_disabled(set()))
        bot.addWidget(btn_all)
        btn_none = make_btn("全不选")
        btn_none.clicked.connect(lambda: apply_disabled(set(all_step_nums)))
        bot.addWidget(btn_none)
        btn_mod = make_btn("修改键位…（双击行）", "key")
        btn_mod.clicked.connect(lambda: change_key())
        bot.addWidget(btn_mod)
        btn_copy = make_btn("复制键位表", "copy")
        bot.addWidget(btn_copy)
        bot.addStretch(1)
        btn_close = make_btn("关闭", None, "primary")
        btn_close.clicked.connect(dlg.accept)
        bot.addWidget(btn_close)
        v.addLayout(bot)

        def copy_map():
            lines = []
            for r in range(tv.rowCount()):
                lines.append("\t".join(
                    (tv.item(r, c).text() if tv.item(r, c) else "") for c in range(8)))
            QGuiApplication.clipboard().setText("\n".join(lines))
            self._log("已复制键位表（%d 行）到剪贴板" % len(lines))

        btn_copy.clicked.connect(copy_map)
        apply_dark_title(dlg)
        _center_on_parent(dlg, self)
        dlg.exec()

    def _auto_assign_keydata(self, cidx):
        """把当前职业全部技能/宏条目重新分配到空闲组合键（避开 bindings-cache 中用户占用键）。"""
        p = os.path.join(ADDON_SRC, "CoAKeyData.lua")
        try:
            src = E.read_text(p)
        except Exception as e:
            return False, repr(e), 0, {}
        span = keydata_entries_span(src, cidx)
        if not span:
            return False, "CoAKeyData.lua 中找不到职业块 %d" % cidx, 0, {}
        bstart, bend = span
        block = src[bstart:bend]
        ent_re = re.compile(r'kind\s*=\s*"(macro|spell)",\s*key\s*=\s*"([^"]+)",\s*name\s*=\s*"([^"]+)"')
        ents = ent_re.findall(block)
        if not ents:
            return False, "当前职业没有可分配的技能/宏条目", 0, {}
        own_actions = set()
        for kind, _key, name in ents:
            own_actions.add(("MACRO " if kind == "macro" else "SPELL ") + name)
        user_used = set()
        all_used = set()
        token = None
        for tk, tv in (getattr(self, "ks", {}) or {}).get("classes", {}).items():
            if isinstance(tv, dict) and tv.get("index") == cidx:
                token = tk
                break
        bpath = E.find_bindings_cache(resolve_gui_client_dir(self.cfg), class_token=token)
        if bpath:
            try:
                for line in E.read_text(bpath).splitlines():
                    parts = line.strip().split(None, 2)
                    if len(parts) != 3 or parts[0].lower() != "bind":
                        continue
                    bk = parts[1].strip().upper()
                    act = parts[2].strip()
                    if not bk or bk.startswith("BUTTON"):
                        continue
                    if act in own_actions:
                        continue
                    all_used.add(bk)
                    user_used.add(bk)
            except Exception:
                pass
        tiers = ("ALT-", "CTRL-", "SHIFT-")
        bases = list("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789") + ["F%d" % i for i in range(1, 13)]
        prefer = [t + b for t in tiers for b in bases if (t + b) != "ALT-F4" and (t + b) not in all_used]
        if len(prefer) < len(ents):
            prefer = [t + b for t in tiers for b in bases if (t + b) != "ALT-F4" and (t + b) not in user_used]
        if len(prefer) < len(ents):
            return False, ("空闲键位不足：需要 %d 个，当前仅剩 %d 个（你占用的组合键太多）。\n"
                           "请先在游戏内释放部分 ALT/CTRL/SHIFT 组合键，或继续手动指定部分键位。"
                           % (len(ents), len(prefer))), 0, {}
        mapping = {}
        idx = [0]

        def repl(mo):
            kind, _oldkey, name = mo.group(1), mo.group(2), mo.group(3)
            nk = prefer[idx[0]]
            idx[0] += 1
            mapping[(kind, name)] = nk
            return 'kind = "%s", key = "%s", name = "%s"' % (kind, nk, name)

        newblock = ent_re.sub(repl, block)
        newsrc = src[:bstart] + newblock + src[bend:]
        try:
            with open(p, "w", encoding="utf-8", newline="\n") as f:
                f.write(newsrc)
        except Exception as e:
            return False, repr(e), 0, {}
        return True, "", len(ents), mapping

    def do_auto_match_keys(self, parent=None):
        """自动匹配键位：优先读取游戏里已设置的技能键位（含动作条），未绑定的补空闲键并写回备份。"""
        game_tok = ""
        try:
            game_tok = E._sync_game_class_from_savedvars(
                resolve_gui_client_dir(self.cfg),
                "CoAAssistant.lua", (self.overlay or {}).get("path"))
        except Exception:
            game_tok = ""
        if game_tok and game_tok != self.token:
            game_cn = self.ks.get("classes", {}).get(game_tok, {}).get("cn", game_tok)
            cur_cn = self.ks.get("classes", {}).get(self.token, {}).get("cn", self.token)
            msg_warn(parent or self, "职业不一致",
                     "插件记录游戏当前角色职业是「%s」，但小助手当前选的是「%s」。\n\n"
                     "自动匹配键位只会改写当前所选职业的键位表；请先在左侧切换到游戏正在玩的职业「%s」，再操作。"
                     % (game_cn, cur_cn, game_cn))
            return None
        return self.do_sync_keys(parent=parent, dialog_title="自动匹配键位")

    def _read_keydata_desired(self):
        """读取 CoAKeyData.lua 中当前职业的期望键位 {(kind, name): key}。"""
        out = {}
        try:
            src = E.read_text(os.path.join(ADDON_SRC, "CoAKeyData.lua"))
            cidx = self.ks["classes"].get(self.token, {}).get("index", 0)
            span = keydata_entries_span(src, cidx)
            block = src[span[0]:span[1]] if span else ""
            for mm in re.finditer(r'kind\s*=\s*"(macro|spell)",\s*key\s*=\s*"([^"]+)",\s*name\s*=\s*"([^"]+)"', block):
                kind, key, name = mm.groups()
                out.setdefault((kind, name), key)
        except Exception:
            pass
        return out

    def _write_keydata_desired(self, cidx, kind, name, new_key):
        """修改 build/addon/CoAAssistant/CoAKeyData.lua 中该职业某条目的期望键位。"""
        p = os.path.join(ADDON_SRC, "CoAKeyData.lua")
        try:
            src = E.read_text(p)
        except Exception as e:
            return False, repr(e)
        span = keydata_entries_span(src, cidx)
        if not span:
            return False, "CoAKeyData.lua 中找不到职业块 %d" % cidx
        bstart, bend = span
        block = src[bstart:bend]
        pat = re.compile(r'(kind\s*=\s*"%s",\s*key\s*=\s*")([^"]*)(",\s*name\s*=\s*"%s")' % (
            re.escape(kind), re.escape(name)))
        mm = pat.search(block)
        if not mm:
            return False, "找不到条目 %s / %s" % (kind, name)
        blobk = block[:mm.start()] + mm.group(1) + new_key + mm.group(3) + block[mm.end():]
        newsrc = src[:bstart] + blobk + src[bend:]
        try:
            with open(p, "w", encoding="utf-8", newline="\n") as f:
                f.write(newsrc)
        except Exception as e:
            return False, repr(e)
        return True, ""

    @staticmethod
    def _lua_quote(s):
        return '"' + str(s or "").replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n") + '"'

    def _add_keydata_entry(self, cidx, kind, name, new_key, ids=None, body=None, skill=None):
        """为自定义/共享循环里未在 CoAKeyData 中的步骤新增键位条目（并写回 keyset）。"""
        if kind not in ("macro", "spell") or not name:
            return False, "无效条目", {}
        p = os.path.join(ADDON_SRC, "CoAKeyData.lua")
        try:
            src = E.read_text(p)
        except Exception as e:
            return False, repr(e), {}
        span = keydata_entries_span(src, cidx)
        if not span:
            return False, "CoAKeyData.lua 中找不到职业块 %d" % cidx, {}
        bstart, bend = span
        block = src[bstart:bend]
        esc_name = re.escape(name)
        exists_pat = re.compile(r'kind\s*=\s*"%s",\s*key\s*=\s*"[^"]*",\s*name\s*=\s*"%s"' % (
            re.escape(kind), esc_name))
        if exists_pat.search(block):
            ok, msg = self._write_keydata_desired(cidx, kind, name, new_key)
            return ok, msg, {}
        ids_list = [int(x) for x in (ids or []) if str(x).isdigit()]
        if kind == "spell":
            entry_line = '    { kind = "spell", key = %s, name = %s, ids = {%s} },' % (
                self._lua_quote(new_key), self._lua_quote(name),
                ",".join(str(x) for x in ids_list))
            entry = {"key": new_key, "kind": "spell", "spell": name,
                     "ids": ids_list, "names": [name]}
        else:
            entry_line = '    { kind = "macro", key = %s, name = %s, body = %s },' % (
                self._lua_quote(new_key), self._lua_quote(name), self._lua_quote(body or ""))
            entry = {"key": new_key, "kind": "macro", "macro_name": name,
                     "body": body or "", "spell": name}
        # 插到 entries 块末尾（保持闭合前的缩进）
        tail = block.rstrip()
        insert_at = bstart + len(tail)
        # tail 以 "  " 之类的缩进结尾时放到其前面
        trailing_ws = block[len(tail):]
        newsrc = src[:insert_at] + "\n" + entry_line + src[insert_at:]
        try:
            with open(p, "w", encoding="utf-8", newline="\n") as f:
                f.write(newsrc)
        except Exception as e:
            return False, repr(e), {}
        # 更新 keyset_coa.json，使引擎/键位表立即可用
        try:
            with open(KEYSET_PATH, encoding="utf-8") as f:
                ks_data = json.load(f)
            cls = ks_data.setdefault("classes", {}).setdefault(self.token, {})
            steps = cls.setdefault("steps", {})
            steps[skill or name] = dict(entry)
            tmp = KEYSET_PATH + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump(ks_data, f, ensure_ascii=False, indent=1)
            os.replace(tmp, KEYSET_PATH)
        except Exception as e:
            return False, "写入 keyset_coa.json 失败: %r" % (e,), {}
        return True, "", entry

    def _sync_deployed_keydata(self):
        """如果客户端已部署插件，把 CoAKeyData.lua 同步过去（/reload 生效）。"""
        client_dir = resolve_gui_client_dir(self.cfg) or self.var_client.text().strip()
        dst = os.path.join(client_dir, "Interface", "AddOns", "CoAAssistant", "CoAKeyData.lua")
        if os.path.isdir(os.path.dirname(dst)):
            try:
                shutil.copyfile(os.path.join(ADDON_SRC, "CoAKeyData.lua"), dst)
                self._log("已同步 CoAKeyData.lua 到客户端插件目录（游戏内 /reload 生效）")
            except Exception as e:
                self._log("同步 CoAKeyData.lua 失败: %r" % (e,))

    def _control_keys_for_sync(self):
        keys = []
        cfg = self.cfg
        for name in ("toggle_key", "single_key", "stop_key", "start_key"):
            v = (cfg.get(name) or "").strip().upper()
            if v:
                keys.append(v)
        raw = cfg.get("pause_key") or ""
        for part in re.split(r"[;|,，；]", raw):
            part = part.strip().upper()
            if part:
                keys.append(part)
        for pair in (cfg.get("cycle_keys") or {}).values():
            if isinstance(pair, dict):
                for k in (pair.get("single"), pair.get("burst")):
                    if k:
                        keys.append(str(k).strip().upper())
        return keys

    def do_sync_keys(self, parent=None, update_tv=None, rowinfo=None, dialog_title="键位同步"):
        """键位同步：学习用户手改/游戏实际绑定，同步到当前职业全部循环的 CoAKeyData/keyset/插件。"""
        parent = parent or self
        if self.running:
            msg_warn(parent, dialog_title, "请先停止循环，再同步键位。")
            return None
        token = self.token
        cls = self.ks.get("classes", {}).get(token, {})
        cidx = cls.get("index", 0)
        cn = cls.get("cn", token)
        res = E.sync_class_keys(
            token, cidx,
            os.path.join(ADDON_SRC, "CoAKeyData.lua"),
            KEYSET_PATH,
            resolve_gui_client_dir(self.cfg),
            os.path.join(DATA_DIR, "key_sync_state.json"),
            os.path.join(DATA_DIR, "backups"),
            control_keys=self._control_keys_for_sync(),
            plugin_dir_name="CoAAssistant",
            write=True,
        )
        if not res.get("ok"):
            self._log("%s失败：%s" % (dialog_title, res.get("error")))
            msg_error(parent, dialog_title + "失败", str(res.get("error")))
            return res
        n_ent = res.get("changed_entries", 0)
        n_ks = res.get("changed_keyset", 0)
        blocked = res.get("blocked") or []
        backup = res.get("backup") or ""
        changes = res.get("changes") or []
        ks_changes = res.get("keyset_changes") or []
        lines = []
        for eid, oldk, newk in changes[:12]:
            lines.append("  %s: %s -> %s" % (eid, oldk or "-", newk))
        changed_eids = set(x[0] for x in changes)
        for _sk, eid, oldk, newk in ks_changes[:8]:
            if eid not in changed_eids:
                lines.append("  循环键位 %s: %s -> %s" % (eid, oldk or "-", newk))
        if len(changes) > 12:
            lines.append("  ……")
        mismatch_note = ""
        if res.get("overlay_class_match") is False:
            game_cn = self.ks.get("classes", {}).get(res.get("overlay_class") or "", {}).get("cn", res.get("overlay_class") or "")
            cur_cn = self.ks.get("classes", {}).get(self.token, {}).get("cn", self.token)
            mismatch_note = ("注意：当前客户端账号存档属于「%s」，与当前所选「%s」不一致，"
                             "已跳过该账号的键位覆盖；请确认游戏角色或切到对应职业后 /reload 再试。" % (game_cn, cur_cn))
            self._log(mismatch_note)
        try:
            game_tok = E._sync_game_class_from_savedvars(
                resolve_gui_client_dir(self.cfg),
                "CoAAssistant.lua", (self.overlay or {}).get("path"))
        except Exception:
            game_tok = ""
        if game_tok and game_tok != self.token:
            game_cn = self.ks.get("classes", {}).get(game_tok, {}).get("cn", game_tok)
            cur_cn = self.ks.get("classes", {}).get(self.token, {}).get("cn", self.token)
            mismatch_note = "注意：插件记录游戏当前角色职业是「%s」，与当前所选「%s」不一致，同步结果可能不适用。" % (game_cn, cur_cn)
            self._log(mismatch_note)
        ab_count = int(res.get("actionbar_count") or 0)
        if ab_count:
            ab_note = "已读取插件导出的动作条键位映射 %d 个。" % ab_count
        else:
            ab_note = ("未读取到动作条键位映射：如果你是在游戏里把技能拖到动作条按键上，"
                       "请先在游戏内 /reload（或退出角色）让插件导出动作条映射，再点「自动匹配键位」。")
        summary = "%s：%s（%d 条技能）：写回键位表 %d 条、更新循环键位 %d 处、跳过冲突 %d 个、动作条映射 %d 个" % (
            dialog_title, cn, res.get("entries", 0), n_ent, n_ks, len(blocked), ab_count)
        self._log(summary)
        for ln in lines:
            self._log("  " + ln.strip())
        if blocked:
            self._log("  " + "；".join(blocked[:6]))
        changed_any = bool(n_ent or n_ks or res.get("deployed"))
        if changed_any:
            try:
                self.ks = E.load_keyset(KEYSET_PATH)
            except Exception:
                pass
            if update_tv is not None and rowinfo is not None:
                mapping = res.get("mapping") or {}
                for r, ri in enumerate(rowinfo):
                    kind, extra = ri[0], ri[1]
                    nk = mapping.get("%s:%s" % (kind, extra))
                    if nk and update_tv.item(r, 5):
                        update_tv.item(r, 5).setText(nk)
            if self._selected_cycle_meta():
                self._refresh_cycles()
        if not changed_any and not res.get("dry_changes"):
            body = summary + "\n\n没有需要变更的键位（当前职业键位已与同步状态一致）。"
        else:
            body = summary
            if lines:
                body += "\n\n" + "\n".join(lines[:12])
            if blocked:
                body += "\n\n跳过冲突：\n" + "\n".join(blocked[:6])
            if backup:
                body += "\n\n旧文件已备份到：\n" + backup
            body += "\n\n已同步到 keyset 与客户端插件 CoAKeyData.lua；请游戏内 /reload 或重登角色生效。"
        body += "\n\n" + ab_note
        if mismatch_note:
            body += "\n\n" + mismatch_note
        msg_info(parent, dialog_title, body)
        return res

    def do_show_macros(self):
        meta = self._selected_cycle_meta()
        if not meta:
            msg_info(self, "宏管理", "请先在「循环管理」列表中选择一个循环，再查看该循环需要的宏。")
            return
        try:
            cyc = E.Cycle(meta["path"])
        except Exception as e:
            msg_error(self, "循环解析失败", repr(e))
            return
        ks, _hit, _miss = self._effective_keyset()
        steps_map = ks["classes"].get(self.token, {}).get("steps", {})
        macros = E.collect_cycle_macros(cyc, steps_map)

        dlg = QDialog(self)
        dlg.setWindowTitle("宏管理 - %s" % meta["name"])
        dlg.resize(1020, 660)
        dlg.setMinimumSize(840, 520)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(16, 14, 16, 14)
        v.setSpacing(10)

        head = QHBoxLayout()
        ht = QLabel("宏管理")
        ht.setObjectName("pageTitle")
        ht.setSizePolicy(QSizePolicy.Maximum, QSizePolicy.Preferred)
        head.addWidget(ht)
        cn = self.ks["classes"].get(self.token, {}).get("cn", "")
        hs = QLabel("职业：%s  ·  当前循环：%s  ·  需要 %d 个宏（插件登录/重载时自动创建、原地更新并绑定键位，无需手动添加或拖到动作条）" %
                    (cn, meta["name"], len(macros)))
        hs.setObjectName("pageSub")
        hs.setWordWrap(True)
        head.addWidget(hs, 1)
        v.addLayout(head)

        status = QLabel("")
        status.setObjectName("muted")

        if not macros:
            card = QFrame()
            card.setObjectName("card")
            cl = QVBoxLayout(card)
            cl.setContentsMargins(20, 24, 20, 24)
            lbl = QLabel("当前循环不需要宏：所有步骤都直接绑定到技能/物品/动作，无需宏。")
            lbl.setAlignment(Qt.AlignCenter)
            lbl.setStyleSheet("color:#cdbb93; font-size:11pt;")
            cl.addWidget(lbl)
            v.addWidget(card, 1)
            bot = QHBoxLayout()
            bot.addStretch(1)
            btn_close = make_btn("关闭", None, "primary")
            btn_close.clicked.connect(dlg.accept)
            bot.addWidget(btn_close)
            v.addLayout(bot)
            apply_dark_title(dlg)
            _center_on_parent(dlg, self)
            dlg.exec()
            return

        card = QFrame()
        card.setObjectName("card")
        cl = QVBoxLayout(card)
        cl.setContentsMargins(1, 1, 1, 1)
        tv = QTableWidget(0, 4)
        tv.setObjectName("macroTable")
        tv.setHorizontalHeaderLabels(["宏名", "实际键位", "对应步骤", "内容预览"])
        tv.verticalHeader().setVisible(False)
        tv.verticalHeader().setDefaultSectionSize(34)
        tv.setShowGrid(False)
        tv.setAlternatingRowColors(True)
        tv.setSelectionBehavior(QAbstractItemView.SelectRows)
        tv.setSelectionMode(QAbstractItemView.SingleSelection)
        tv.setEditTriggers(QAbstractItemView.NoEditTriggers)
        tv.setFocusPolicy(Qt.NoFocus)
        hh = tv.horizontalHeader()
        hh.setHighlightSections(False)
        hh.setFixedHeight(32)
        hh.setSectionResizeMode(0, QHeaderView.Fixed)
        hh.setSectionResizeMode(1, QHeaderView.Fixed)
        hh.setSectionResizeMode(2, QHeaderView.Interactive)
        hh.setSectionResizeMode(3, QHeaderView.Stretch)
        tv.setColumnWidth(0, 110)
        tv.setColumnWidth(1, 120)
        tv.setColumnWidth(2, 240)
        cl.addWidget(tv)
        v.addWidget(card, 3)

        body_title = QLabel("选择一个宏查看完整内容")
        body_title.setObjectName("pageSub")
        v.addWidget(body_title)
        body_card = QFrame()
        body_card.setObjectName("card")
        bl = QVBoxLayout(body_card)
        bl.setContentsMargins(1, 1, 1, 1)
        body_edit = QPlainTextEdit()
        body_edit.setObjectName("macroBody")
        body_edit.setReadOnly(True)
        body_edit.setLineWrapMode(QPlainTextEdit.NoWrap)
        body_edit.setMinimumHeight(170)
        try:
            body_edit.setFont(QFont(THEME_FONT_FAMILY, 10))
        except Exception:
            pass
        bl.addWidget(body_edit)
        v.addWidget(body_card, 2)

        def _cur_macro():
            r = tv.currentRow()
            if r < 0 or r >= len(macros):
                return None
            return macros[r]

        def _show_current():
            m = _cur_macro()
            if not m:
                body_title.setText("选择一个宏查看完整内容")
                body_edit.setPlainText("")
                return
            steps_txt = "、".join(m.get("steps") or [m.get("skill", "")])
            body_title.setText("宏名：%s    键位：%s    对应步骤：%s" % (
                m.get("macro_name") or "-", m.get("key") or "（未绑定）", steps_txt))
            body_edit.setPlainText(E.clean_macro_body(m.get("body")))

        def copy_current(*_args):
            m = _cur_macro()
            if not m:
                return
            text = E.clean_macro_body(m.get("body"))
            try:
                QApplication.clipboard().setText(text)
            except Exception:
                pass
            status.setText("已复制宏 %s（%d 字节）到剪贴板" % (
                m.get("macro_name") or "", len(text.encode("utf-8"))))
            self._log("复制宏 %s（%s）" % (m.get("macro_name") or "", m.get("skill") or ""))

        def copy_all():
            parts = []
            for m in macros:
                steps_txt = "、".join(m.get("steps") or [m.get("skill", "")])
                parts.append("===== %s | %s | 步骤：%s =====\n%s" % (
                    m.get("macro_name") or "", m.get("key") or "未绑定",
                    steps_txt, E.clean_macro_body(m.get("body"))))
            text = "\n\n".join(parts)
            try:
                QApplication.clipboard().setText(text)
            except Exception:
                pass
            status.setText("已复制当前循环全部 %d 个宏（%d 字节）" % (
                len(macros), len(text.encode("utf-8"))))
            self._log("复制当前循环全部宏：%s（%d 个）" % (meta["name"], len(macros)))

        def refresh_macro_view():
            nonlocal macros
            try:
                ks2, _h2, _m2 = self._effective_keyset()
                steps2 = ks2["classes"].get(self.token, {}).get("steps", {})
                macros = E.collect_cycle_macros(cyc, steps2)
            except Exception:
                return
            by_name = {}
            for m in macros:
                by_name[m.get("macro_name") or ""] = m
            for r in range(tv.rowCount()):
                it0 = tv.item(r, 0)
                if not it0:
                    continue
                m = by_name.get(it0.text())
                if not m:
                    continue
                key = m.get("key") or "（未绑定）"
                it1 = tv.item(r, 1)
                if it1 is not None:
                    it1.setText(key)
                    it1.setForeground(QColor("#ffd166") if key != "（未绑定）" else QColor("#7a6f5c"))
            _show_current()

        def add_to_game():
            if self.gp is None:
                # 宏管理直接连接游戏，不需要先启动循环（do_probe 失败时会给出原因）
                self.do_probe()
            if self.gp is None:
                return
            res = self.gp.request_add_macros(timeout=2.0, sync_bind=True)
            if not res.get("ok") and "未响应" in (res.get("error") or ""):
                # /reload 会重建 Lua 表：旧缓存地址可能仍可读但插件已不再监听，重连一次再试
                try:
                    gp2 = E.GameParams(process="Ascension.exe")
                    gp2.refresh()
                    self.gp = gp2
                    self._set_conn("on", gp2.pid)
                    self.monitor_conn_label.setText(
                        "pid=%d  ·  base=0x%X  ·  stride=%d" % (
                            gp2.pid, gp2.base or 0, gp2.stride))
                    self._log("宏管理重新连接游戏成功：pid=%d base=0x%X stride=%d" % (
                        gp2.pid, gp2.base or 0, gp2.stride))
                    res = self.gp.request_add_macros(timeout=2.0, sync_bind=True)
                except Exception as e:
                    self._log("宏管理重新连接失败：%s" % (e,))
            if not res.get("ok"):
                msg_warn(dlg, "同步宏到游戏", res.get("error") or "同步失败")
                self._log("同步宏到游戏失败：%s" % (res.get("error") or ""))
                return
            refresh_macro_view()
            txt = ("已同步当前职业的宏与键位：新建 %d 个，更新 %d 个，已存在 %d 个，失败 %d 个。\n\n"
                   "插件宏由插件自动创建、原地更新并绑定键位，无需手动添加到游戏宏，"
                   "也无需把宏拖到动作条；直接启动循环即可使用。") % (
                res.get("created", 0), res.get("updated", 0),
                res.get("existed", 0), res.get("failed", 0))
            status.setText("已同步宏与键位：新建 %d，更新 %d，已存在 %d，失败 %d" % (
                res.get("created", 0), res.get("updated", 0),
                res.get("existed", 0), res.get("failed", 0)))
            self._log("同步宏到游戏：created=%d updated=%d existed=%d failed=%d" % (
                res.get("created", 0), res.get("updated", 0),
                res.get("existed", 0), res.get("failed", 0)))
            msg_info(dlg, "同步宏到游戏", txt)

        for m in macros:
            steps_txt = "、".join(m.get("steps") or [m.get("skill", "")])
            key = m.get("key") or "（未绑定）"
            lines = E.clean_macro_body(m.get("body")).splitlines()
            preview = " ； ".join([x.strip() for x in lines[:3] if x.strip()])
            if len(lines) > 3:
                preview += " …"
            if len(preview) > 72:
                preview = preview[:72] + "…"
            r = tv.rowCount()
            tv.insertRow(r)
            it0 = QTableWidgetItem(m.get("macro_name") or "-")
            it0.setForeground(QColor("#f0e3c6"))
            it1 = QTableWidgetItem(key)
            it1.setTextAlignment(Qt.AlignCenter)
            it1.setFont(QFont("Consolas", 10))
            it1.setForeground(QColor("#ffd166") if key != "（未绑定）" else QColor("#7a6f5c"))
            it2 = QTableWidgetItem(steps_txt)
            it2.setForeground(QColor("#cdbb93"))
            it3 = QTableWidgetItem(preview)
            it3.setForeground(QColor("#cdbb93"))
            for col, it in enumerate((it0, it1, it2, it3)):
                tv.setItem(r, col, it)
        tv.currentCellChanged.connect(lambda *_: _show_current())
        tv.cellDoubleClicked.connect(lambda *_: copy_current())
        tv.blockSignals(True)
        tv.selectRow(0)
        tv.blockSignals(False)
        _show_current()

        bot = QHBoxLayout()
        btn_add = make_btn("同步宏到游戏", None, "primary")
        btn_add.clicked.connect(add_to_game)
        btn_copy = make_btn("复制当前宏", None, None)
        btn_copy.clicked.connect(copy_current)
        btn_all = make_btn("复制全部宏", None, None)
        btn_all.clicked.connect(copy_all)
        btn_close = make_btn("关闭", None, None)
        btn_close.clicked.connect(dlg.accept)
        bot.addWidget(status, 1)
        bot.addWidget(btn_add)
        bot.addWidget(btn_copy)
        bot.addWidget(btn_all)
        bot.addWidget(btn_close)
        v.addLayout(bot)
        apply_dark_title(dlg)
        _center_on_parent(dlg, self)
        dlg.exec()

    # ---------------- 选项设置 ----------------
    def _browse_client(self):
        d = QFileDialog.getExistingDirectory(
            self, "选择魔兽世界客户端目录", self.var_client.text().strip() or "E:\\")
        if d:
            self.var_client.setText(d)

    def _refresh_settings_status(self):
        if not hasattr(self, "lbl_client_status"):
            return
        raw_dir = self.var_client.text().strip()
        client_dir = resolve_gui_client_dir({"client_dir": raw_dir})
        addon_dst = os.path.join(client_dir, "Interface", "AddOns", "CoAAssistant")
        deployed = os.path.isfile(os.path.join(addon_dst, "CoAAssistant.toc")) and \
            os.path.isfile(os.path.join(addon_dst, "CoAAssistant.lua"))
        ov = E.load_binding_overlay(client_dir, class_token=getattr(self, "token", None))
        bind_path = ov.get("path") or ""

        self.lbl_client_status.setText("%s  （%s）%s" % (
            client_dir, "目录存在" if os.path.isdir(client_dir) else "目录不存在",
            "  · 运行中客户端" if raw_dir and os.path.normcase(os.path.normpath(client_dir)) !=
            os.path.normcase(os.path.normpath(raw_dir)) else ""))
        set_prop(self.lbl_client_status, "status", "ok" if os.path.isdir(client_dir) else "bad")
        self.lbl_deploy_status.setText("已部署  ->  %s" % addon_dst if deployed
                                       else "未部署  ->  %s" % addon_dst)
        set_prop(self.lbl_deploy_status, "status", "ok" if deployed else "warn")
        self.lbl_bind_path.setText(bind_path or "未找到 bindings-cache.wtf")
        set_prop(self.lbl_bind_path, "status", "ok" if bind_path else "warn")
        try:
            ab_ov = E._sync_load_actionbar_overlay(
                client_dir, "CoAAssistant.lua", bind_path, savedvars_path=ov.get("savedvars_path"),
                class_token=getattr(self, "token", None))
            ab_n = len(ab_ov.get("spell") or {}) + len(ab_ov.get("macro") or {})
        except Exception:
            ab_n = 0
        self.lbl_bind_counts.setText("账号 %s ｜ MACRO %d 个，SPELL %d 个，动作条 %d 个" % (
            ov.get("account") or "-", len(ov.get("macro", {})), len(ov.get("spell", {})), ab_n))
        set_prop(self.lbl_bind_counts, "status",
                 "ok" if (ov.get("macro") or ov.get("spell") or ab_n) else "warn")

        diag_lines = []
        accdir = os.path.join(client_dir, "WTF", "Account")
        if os.path.isdir(accdir):
            for acc in os.listdir(accdir):
                p = os.path.join(accdir, acc, "SavedVariables", "CoAAssistant.lua")
                if os.path.isfile(p):
                    try:
                        txt = E.read_text(p)
                        m = re.search(r'"time=([^"]+)"', txt)
                        m2 = re.search(r'"bind ok=(\d+) fail=(\d+) created=(\d+)', txt)
                        if m2:
                            diag_lines.append("%s: bind ok=%s fail=%s created=%s" % ((acc,) + m2.groups()))
                        elif m:
                            diag_lines.append("%s: 已有 SavedVariables（time=%s）" % (acc, m.group(1)))
                    except Exception:
                        pass
        self.lbl_diag.setText("\n".join(diag_lines) if diag_lines else "暂无诊断数据（进游戏加载插件后生成）")
        set_prop(self.lbl_diag, "status", "ok" if diag_lines else "")
        if hasattr(self, "lbl_share_status"):
            url = (self.var_share_url.text().strip() if hasattr(self, "var_share_url")
                   else self.cfg.get("share_server_url") or "")
            if url:
                self.lbl_share_status.setText("已配置共享服务器：%s（点「测试连接」验证）" % url)
                set_prop(self.lbl_share_status, "status", "")
            else:
                self.lbl_share_status.setText("未配置服务器时只显示本机内置脚本")
                set_prop(self.lbl_share_status, "status", "")

    def do_test_share_server(self):
        url = self.var_share_url.text().strip()
        token = self.var_share_token.text().strip()
        if not url:
            msg_warn(self, "共享服务器", "请先填写共享服务器地址（服务端接口由 COA 作者提供）。")
            return
        self.cfg["share_server_url"] = url
        self.cfg["share_server_token"] = token
        save_config(self.cfg)
        try:
            obj = E.share_health(url, token=token)
            name = str(obj.get("name") or obj.get("server") or "共享服务器")
            self.lbl_share_status.setText("连接成功：%s（%s）" % (name, url))
            set_prop(self.lbl_share_status, "status", "ok")
            self._log("共享服务器测试成功：%s" % url)
            msg_info(self, "连接成功", "已连接共享服务器：%s\n%s" % (name, url))
        except Exception as e:
            self.lbl_share_status.setText("连接失败：%s" % e)
            set_prop(self.lbl_share_status, "status", "bad")
            self._log("共享服务器测试失败：%s（%s）" % (url, e))
            msg_warn(self, "连接失败", str(e))

    def do_deploy(self):
        client_dir = self.var_client.text().strip()
        if not os.path.isdir(client_dir):
            msg_error(self, "部署失败", "客户端目录不存在：\n" + client_dir)
            return
        addons = os.path.join(client_dir, "Interface", "AddOns")
        if not os.path.isdir(addons):
            msg_error(self, "部署失败", "找不到插件目录：\n" + addons)
            return
        dst = os.path.join(addons, "CoAAssistant")
        try:
            if os.path.isdir(dst):
                shutil.rmtree(dst)
            shutil.copytree(ADDON_SRC, dst)
            self._log("插件已部署到：%s（游戏内 /reload 生效）" % dst)
        except Exception as e:
            msg_error(self, "部署失败", repr(e))
            return
        self.cfg["client_dir"] = client_dir
        save_config(self.cfg)
        self._refresh_settings_status()
        msg_info(self, "部署完成", "插件已部署到：\n%s\n\n进入游戏或 /reload 后生效。" % dst)

    def do_save_settings(self):
        old = dict(self.cfg)
        client_dir = self.var_client.text().strip()

        def _to_int(txt, default):
            try:
                return int(float(txt))
            except Exception:
                return default

        interval = _to_int(self.var_interval.text(), 100)
        hold = _to_int(self.var_hold.text(), 25)
        pause_time = _to_int(self.var_pause_time.text(), 5)
        self.cfg["client_dir"] = client_dir
        self.cfg["interval_ms"] = max(30, min(2000, interval))
        self.cfg["hold_ms"] = max(10, min(200, hold))
        self.cfg["toggle_key"] = self.var_toggle.text().strip().upper()
        self.cfg["single_key"] = self.var_single.text().strip().upper()
        self.cfg["stop_key"] = self.var_stop.text().strip().upper()
        self.cfg["start_key"] = self.var_start.text().strip().upper()
        self.cfg["pause_key"] = self.var_pause.text().strip().upper()
        self.cfg["pause_time"] = max(0, min(120, pause_time))
        self.cfg["press_mode"] = int(self.cb_press_mode.currentIndex()) + 1
        self.cfg["background_mode"] = bool(self.sw_background.isChecked())
        self.cfg["stop_out_of_combat"] = bool(self.sw_stopcombat.isChecked())
        self.cfg["share_server_url"] = self.var_share_url.text().strip()
        self.cfg["share_server_token"] = self.var_share_token.text().strip()
        bad = []
        for name, val in (("连发键", self.cfg["toggle_key"]), ("单发键", self.cfg["single_key"]),
                          ("中止键", self.cfg["stop_key"]), ("启动热键", self.cfg["start_key"])):
            if val and not valid_hotkey(val, allow_single=True):
                bad.append("%s=%s" % (name, val))
        for part in self._pause_combos():
            if not valid_hotkey(part, allow_single=True):
                bad.append("插入暂停键=%s" % part)
        if bad:
            self.cfg = old
            msg_warn(self, "热键格式有误",
                     "以下热键无法解析或含多个修饰键：\n" + "\n".join(bad) +
                     "\n\n支持的格式：F9 / Q / CTRL-F9 / ALT-F1 / SHIFT-3（单修饰键）")
            return
        self.var_interval.setText(str(self.cfg["interval_ms"]))
        self.var_hold.setText(str(self.cfg["hold_ms"]))
        self.var_pause_time.setText(str(self.cfg["pause_time"]))
        self._prune_cycle_keys()
        save_config(self.cfg)
        self._apply_hotkeys()
        self._refresh_settings_status()
        self._update_bottom()
        self._log("设置已保存：间隔 %dms 按住 %dms 连发键=%s 单发键=%s 中止键=%s 暂停=%s(%ss) 模式=%d 后台=%s 脱战停止=%s" % (
            self.cfg["interval_ms"], self.cfg["hold_ms"], self.cfg["toggle_key"] or "-",
            self.cfg["single_key"] or "-", self.cfg["stop_key"] or "-",
            self.cfg["pause_key"] or "-", self.cfg["pause_time"], self.cfg["press_mode"],
            self.cfg["background_mode"], self.cfg["stop_out_of_combat"]))

    def _pause_combos(self):
        raw = self.cfg.get("pause_key", "") or ""
        parts = [p.strip().upper() for p in re.split(r"[;|,，；]", raw) if p.strip()]
        return parts[:5]

    def _apply_hotkeys(self):
        self.toggle_vk = 0
        self.pause_vk = 0
        try:
            self._hot = {
                "toggle": (self.cfg.get("toggle_key", "F9") or "").strip().upper(),
                "single": (self.cfg.get("single_key", "") or "").strip().upper(),
                "stop": (self.cfg.get("stop_key", "") or "").strip().upper(),
                "start": (self.cfg.get("start_key", "") or "").strip().upper(),
                "pause": self._pause_combos(),
                "mode": int(self.cfg.get("press_mode", 2)),
            }
        except Exception:
            self._hot = {"toggle": "F9", "single": "", "stop": "", "start": "",
                         "pause": [], "mode": 2}
        self._hotkey_state = {}

    # ---------------- 监控 ----------------
    def do_query_param(self):
        if self.gp is None:
            self.param_query_label.setText("未连接")
            return
        try:
            pid = int(self.var_qid.text())
            v = self.gp.param(pid)
            self.param_query_label.setText("Param[%04d] = %s" % (pid, _fmt_val(v)))
        except Exception as e:
            self.param_query_label.setText("查询失败: %r" % (e,))

    def do_show_all_params(self):
        dlg = QDialog(self)
        dlg.setWindowTitle("全部参数（参考参数表 · 实时刷新）")
        dlg.resize(860, 640)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(16, 14, 16, 14)
        v.setSpacing(10)
        top = QHBoxLayout()
        top.setSpacing(8)
        tl = QLabel("参数分组")
        tl.setObjectName("fieldLabel")
        top.addWidget(tl)
        cb = QComboBox()
        cb.addItems(["全部", "自身", "目标", "焦点", "自定义"])
        top.addWidget(cb)
        top.addStretch(1)
        hint = QLabel("双击一行复制条件表达式 Param[编号]")
        hint.setObjectName("muted")
        top.addWidget(hint)
        v.addLayout(top)
        card = QFrame()
        card.setObjectName("card")
        cl = QVBoxLayout(card)
        cl.setContentsMargins(1, 1, 1, 1)
        tv = QTableWidget(0, 4)
        tv.setHorizontalHeaderLabels(["分组", "参数ID", "含义", "当前值"])
        tv.verticalHeader().setVisible(False)
        tv.verticalHeader().setDefaultSectionSize(30)
        tv.setShowGrid(False)
        tv.setAlternatingRowColors(True)
        tv.setSelectionBehavior(QAbstractItemView.SelectRows)
        tv.setSelectionMode(QAbstractItemView.SingleSelection)
        tv.setEditTriggers(QAbstractItemView.NoEditTriggers)
        hh = tv.horizontalHeader()
        hh.setHighlightSections(False)
        hh.setFixedHeight(30)
        hh.setSectionResizeMode(0, QHeaderView.Fixed)
        hh.setSectionResizeMode(1, QHeaderView.Fixed)
        hh.setSectionResizeMode(2, QHeaderView.Stretch)
        hh.setSectionResizeMode(3, QHeaderView.Fixed)
        tv.setColumnWidth(0, 64)
        tv.setColumnWidth(1, 78)
        tv.setColumnWidth(3, 120)
        cl.addWidget(tv)
        v.addWidget(card, 1)
        status = QLabel("")
        status.setObjectName("muted")
        v.addWidget(status)

        def rebuild():
            grp = cb.currentText()
            tv.setRowCount(0)
            for g, pid, name in PARAM_CATALOG:
                if grp != "全部" and g != grp:
                    continue
                r = tv.rowCount()
                tv.insertRow(r)
                vals = [g, pid, name, "—"]
                for col, txt in enumerate(vals):
                    it = QTableWidgetItem(txt)
                    if col in (0, 1, 3):
                        it.setTextAlignment(Qt.AlignCenter)
                    if col == 1:
                        it.setFont(QFont("Consolas", 10))
                    tv.setItem(r, col, it)

        def refresh_values():
            gp = self.gp
            if gp is None:
                return
            for r in range(tv.rowCount()):
                pid_it = tv.item(r, 1)
                val_it = tv.item(r, 3)
                if not pid_it or not val_it:
                    continue
                try:
                    val_it.setText(_fmt_val(gp.param(int(pid_it.text()))))
                except Exception:
                    val_it.setText("err")

        def copy_row(row, _col=0):
            it = tv.item(row, 1)
            if not it:
                return
            expr = "Param[%s]" % it.text()
            QGuiApplication.clipboard().setText(expr)
            status.setText("已复制：%s" % expr)

        tv.cellDoubleClicked.connect(copy_row)
        cb.currentTextChanged.connect(lambda _t: (rebuild(), refresh_values()))
        timer = QTimer(dlg)
        timer.timeout.connect(refresh_values)
        timer.start(300)
        rebuild()
        refresh_values()
        apply_dark_title(dlg)
        _center_on_parent(dlg, self)
        dlg.exec()
        timer.stop()

    def _clear_log(self):
        self.log_view.clear()

    # ---------------- 连接 / 运行 ----------------
    def _set_conn(self, state, pid=None):
        self._conn_state = state
        if state == "on" and pid is not None:
            self._conn_pid = pid
            self._game_exit_logged = False
            self.conn_pill.setText("● 已连接  pid=%d" % pid)
        elif state == "on":
            self._game_exit_logged = False
            self.conn_pill.setText("● 已连接")
        else:
            self._conn_pid = None
            self.conn_pill.setText("● 未连接")
            self.monitor_conn_label.setText("未连接")
        set_prop(self.conn_pill, "state", "on" if state == "on" else "off")

    def _auto_probe(self):
        """启动后只尝试一次自动连接；失败时保持静默，绝不后台反复扫描。"""
        if self._closing:
            return
        try:
            self._wow_alive = E.game_running()
            if not self._wow_alive:
                self._set_conn("off")
                self.monitor_conn_label.setText("未连接（Ascension.exe 未运行）")
                return
            try:
                if self._sync_running_client_dir():
                    self._refresh_settings_status()
            except Exception:
                pass
            if self.gp is None:
                self.gp = E.GameParams(process="Ascension.exe")
                self._set_conn("on", self.gp.pid)
                self.monitor_conn_label.setText(
                    "pid=%d  ·  base=0x%X  ·  stride=%d" % (
                        self.gp.pid, self.gp.base or 0, self.gp.stride))
                self._log("自动连接成功：pid=%d base=0x%X stride=%d" % (
                    self.gp.pid, self.gp.base or 0, self.gp.stride))
        except Exception as e:
            self.gp = None
            self._set_conn("off")
            em = str(e)
            if "OpenProcess" in em or "Errno 5" in em or "权限" in em:
                self.monitor_conn_label.setText("检测到游戏但权限不一致：请以管理员身份运行本助手")
                self._log("自动连接失败：游戏进程权限高于本助手，请以管理员身份重新运行 COA 小助手")
            else:
                self.monitor_conn_label.setText("未连接（进入世界后点“连接 / 探针”）")

    def do_probe(self):
        """用户手动连接/探针。失败只提示一次，不进入任何后台重试循环。"""
        self._wow_alive = E.game_running()
        if not self._wow_alive:
            self.gp = None
            self._set_conn("off")
            self.monitor_conn_label.setText("未连接（Ascension.exe 未运行）")
            self._log("连接失败: Ascension.exe not running")
            msg_warn(self, "连接失败",
                     "游戏未运行（Ascension.exe 未启动）。\n\n"
                     "请先启动 COA 客户端并点击「进入世界」进入游戏，再点「连接 / 探针」。")
            return
        try:
            if self._sync_running_client_dir():
                self._refresh_settings_status()
        except Exception:
            pass
        try:
            gp = E.GameParams(process="Ascension.exe")
            gp.refresh()
            self.gp = gp
            self._set_conn("on", gp.pid)
            self.monitor_conn_label.setText(
                "pid=%d  ·  base=0x%X  ·  stride=%d" % (
                    gp.pid, gp.base or 0, gp.stride))
            self._log("已连接 pid=%d base=0x%X stride=%d" % (
                gp.pid, gp.base or 0, gp.stride))
            self._refresh_params()
        except Exception as e:
            self.gp = None
            self._set_conn("off")
            self._log("连接失败: %s" % (e,))
            em = str(e)
            if "OpenProcess" in em or "Errno 5" in em or "权限" in em:
                self.monitor_conn_label.setText("权限不一致：请以管理员身份运行本助手")
                detail = ("权限不一致：游戏进程以管理员权限运行，本助手也必须以管理员身份运行。\n"
                          "请退出本程序，右键 COA小助手.exe →「以管理员身份运行」。")
            elif "not running" in em:
                detail = "游戏未运行（Ascension.exe 未启动）。"
            else:
                detail = "可能仍在角色选择/读条界面，插件尚未写入 GameParams；请先进入游戏世界。"
            msg_warn(self, "连接失败",
                     "无法连接运行中的 COA 客户端（Ascension.exe）：\n%s\n\n%s" % (e, detail))

    def _handle_game_exit(self, reason="游戏已退出"):
        """游戏进程消失：自动停止循环并断开连接，不反复重连/报错。"""
        was_running = self.running
        had_conn = (self.gp is not None) or (self._conn_state == "on")
        self._wow_alive = False
        self._hotkey_state = {}
        if self.running:
            self.running = False
            self.paused = False
            self._pause_until = 0.0
            self._run_gen += 1
        self.gp = None
        self._set_conn("off")
        self.monitor_conn_label.setText("游戏已退出（未连接）")
        if was_running:
            self.action_label.setText("当前动作：游戏已退出，已停止循环")
        if (had_conn or was_running) and not self._game_exit_logged:
            self._game_exit_logged = True
            self._log("%s，连接已断开%s" % (reason, "，循环已自动停止" if was_running else ""))
        self._update_bottom()

    def _handle_game_lost(self, err):
        """Ascension.exe 还在但 GameParams 暂不可用（读条/reload/角色选择）：停止循环并等待手动连接。"""
        was_running = self.running
        self._hotkey_state = {}
        if self.running:
            self.running = False
            self.paused = False
            self._pause_until = 0.0
            self._run_gen += 1
        self.gp = None
        self._set_conn("off")
        self.monitor_conn_label.setText("未连接（GameParams 暂不可用：请进入世界后点“连接 / 探针”）")
        if was_running:
            self.action_label.setText("当前动作：GameParams 丢失，循环已停止")
        self._log("读取 GameParams 失败：%s%s" % (
            err, "，循环已自动停止" if was_running else "；进入世界后请点“连接 / 探针”"))
        self._update_bottom()

    def _hotkey_hint(self, text):
        """热键被门控/启动失败时的可见反馈：写日志并在左侧动作栏显示原因（不弹窗、不发键）。"""
        self._log(text)
        try:
            self.action_label.setText("当前动作：%s" % text)
        except Exception:
            pass

    def _prepare_active_cycle(self, silent=False):
        token = self.cfg.get("active_class") or self.token
        cname = (self.cfg.get("active_cycle") or "").strip()
        if not cname:
            if silent:
                self._hotkey_hint("未启用循环：请在「循环管理」选择循环并点击「启用循环」")
            else:
                msg_info(self, "提示", "请先在「循环管理」选择循环并点击「启用循环」")
            return False
        if self.gp is None or not E.game_running():
            if self.gp is not None:
                self.gp = None
                self._set_conn("off")
            self.do_probe()
        if self.gp is None:
            return False
        cn = self.ks["classes"].get(token, {}).get("cn", "")
        found = None
        for m in list_class_cycles(cn):
            if m["name"] == cname:
                found = m["path"]
                break
        if not found:
            if silent:
                self._hotkey_hint("已启用的循环「%s」不在当前循环库中，请重新在「循环管理」选择并启用" % cname)
            else:
                msg_error(self, "找不到循环", "找不到循环「%s」" % cname)
            return False
        path = found
        try:
            cyc = E.Cycle(path)
        except Exception as e:
            if silent:
                self._hotkey_hint("循环解析失败，已忽略热键")
            else:
                msg_error(self, "循环解析失败", repr(e))
            return False
        ks, hit, miss = self._effective_keyset(token)
        ov = self.overlay or {}
        if ov.get("class_match") is False:
            game_tok = ov.get("class_name") or ""
            game_cn = self.ks["classes"].get(game_tok, {}).get("cn", game_tok or "未知")
            cur_cn = self.ks["classes"].get(self.token, {}).get("cn", self.token)
            self._log("职业不一致：客户端插件存档属于「%s」，当前所选是「%s」，已阻止启动；"
                      "请切换职业或在游戏内 /reload" % (game_cn, cur_cn))
            if silent:
                try:
                    self.action_label.setText(
                        "当前动作：职业不一致（游戏=%s，助手=%s），已阻止启动" % (game_cn, cur_cn))
                except Exception:
                    pass
            if not silent:
                msg_warn(self, "职业不一致",
                         "客户端插件记录的当前角色职业是「%s」，但小助手当前选的是「%s」。\n\n"
                         "为避免按错键，请先在左侧切换到游戏正在玩的职业，或在游戏内 /reload 后重试。"
                         % (game_cn, cur_cn))
            return False
        if hit == 0:
            self._log("警告：未读取到当前职业实际绑定（账号=%s 职业=%s），将使用静态键位；"
                      "请在游戏内确认新插件已加载（/reload）" % (
                          ov.get("account") or "-", ov.get("class_name") or "-"))
        self.cycle = cyc
        self.cycle_path = path
        self.token = token
        self.cfg["active_class"] = token
        self.cfg["active_cycle"] = cname
        save_config(self.cfg)
        self._run_keyset = ks
        self._run_cover = (hit, hit + miss)
        self._active_cycle_ck = E.cycle_control_key(token, cname)
        self._active_disabled = E.get_disabled_steps(token, cname)
        return True

    def do_toggle_start(self, from_hotkey=False):
        if self.running:
            self.running = False
            self.paused = False
            self._pause_until = 0.0
            self._run_gen += 1
            self._log("停止循环")
            self._update_bottom()
            return
        if not self._prepare_active_cycle(silent=from_hotkey):
            return
        self.running = True
        self.paused = False
        self._pause_until = 0.0
        self._run_gen += 1
        gen = self._run_gen
        try:
            interval = max(0.03, float(self.cfg.get("interval_ms", 100)) / 1000.0)
        except Exception:
            interval = 0.1
        hold_ms = float(self.cfg.get("hold_ms", 60))
        hit, total = getattr(self, "_run_cover", (0, 0))
        self._wow_hwnd = None
        step_nums = set(st["num"] for st in self.cycle.steps)
        enabled_n = len(step_nums - set(self._active_disabled))
        self._log("启动循环：%s / %s（步骤 %d，启用 %d，键位覆盖 %d/%d，间隔 %.0fms，发键=%s）" % (
            self.ks["classes"].get(self.token, {}).get("cn", self.token), self.cycle.name,
            len(self.cycle.steps), enabled_n, hit, total, interval * 1000,
            "后台PostMessage" if self.cfg.get("background_mode") else "前台SendInput"))
        self.runner_thread = threading.Thread(
            target=self._runner_loop, args=(gen, interval, hold_ms), daemon=True)
        self.runner_thread.start()
        self._update_bottom()

    def _send_action_key(self, key, hold_ms, gp=None):
        gp = gp or self.gp
        if gp is None:
            raise RuntimeError("未连接")
        if self.cfg.get("background_mode"):
            if not getattr(self, "_wow_hwnd", None):
                try:
                    self._wow_hwnd = E.find_wow_hwnd(gp.pid)
                except Exception:
                    self._wow_hwnd = 0
            if not self._wow_hwnd:
                raise RuntimeError("找不到魔兽窗口句柄")
            E.send_combo_background(key, hold_ms, hwnd=self._wow_hwnd)
            return True
        if E.foreground_pid() != gp.pid:
            return False
        E.send_combo(key, hold_ms)
        return True

    def do_single_step(self):
        if not self.running:
            self._hotkey_hint("循环未启动，单发键已忽略")
            return
        if not self._prepare_active_cycle(silent=True):
            return
        if not self.cfg.get("background_mode") and E.foreground_pid() != self.gp.pid:
            self._log("单发键：游戏窗口不在前台，已忽略")
            return
        try:
            self.gp.refresh()
            ev = E.Evaluator(self.gp, self.cycle, self.names, self._run_keyset,
                             disabled_steps=self._active_disabled)
            res = ev.choose(self.token)
            if res:
                skill, key, kind = res
                hold_ms = float(self.cfg.get("hold_ms", 60))
                self._send_action_key(key, hold_ms)
                self._log("单发按键 %-12s -> %s (%s)" % (key, skill, kind))
                self.action_label.setText("单发：%s    按键：%s" % (skill, key))
            else:
                self.action_label.setText("单发：<停手/无可用步骤>")
        except Exception as e:
            self._log("单发失败: %r" % (e,))

    def do_insert_pause(self):
        if not self.running:
            return
        try:
            pt = float(self.cfg.get("pause_time", 5))
        except Exception:
            pt = 5.0
        if pt <= 0:
            self.paused = not self.paused
            self._log("暂停" if self.paused else "继续")
        else:
            self._pause_until = time.time() + pt
            self._log("插入技能暂停 %.1f 秒" % pt)
        self._post("state", None)

    def _runner_loop(self, gen, interval, hold_ms):
        last = None
        last_wait_fg = False
        ooc_wait = False
        # 脱战停止：本次连发是否确认进过战斗（见引擎 CombatTracker）
        tracker = E.CombatTracker(bool(self.cfg.get("stop_out_of_combat")))
        last_tkey = None
        no_target_notified = None
        pause_notified = False
        last_press_at = 0.0
        last_err_log = 0.0
        unsafe_warned = set()
        while self.running and self._run_gen == gen and not self._closing:
            gp = self.gp
            if gp is None:
                self._post("game_exit", None)
                break
            try:
                gp.refresh()
                if self.paused or time.time() < self._pause_until:
                    if not pause_notified:
                        pause_notified = True
                        if self.paused:
                            self._post("action", "当前动作：已暂停（再按暂停键继续）")
                        else:
                            self._post("action", "当前动作：插入暂停中（剩余 %.1f 秒）" % max(0.0, self._pause_until - time.time()))
                    time.sleep(interval)
                    continue
                if pause_notified:
                    pause_notified = False
                    self._post("log", "暂停结束，继续循环")
                if not self.cfg.get("background_mode"):
                    if E.foreground_pid() != gp.pid:
                        if not last_wait_fg:
                            last_wait_fg = True
                            self._post("action", "当前动作：等待游戏窗口在前台")
                        time.sleep(interval)
                        continue
                    last_wait_fg = False
                # 换目标：重置步骤记录，便于日志重新提示
                try:
                    tk = E.target_key(gp)
                except Exception:
                    tk = None
                if tk != last_tkey:
                    last_tkey = tk
                    last = None
                # 脱战停止：先看战斗状态（目标死了/没目标时也要能停）
                evc = tracker.update(gp)
                if evc == "enter":
                    ooc_wait = False
                    self._post("log", "进入战斗（Param[0621]=1），继续循环输出")
                elif evc == "leftover":
                    self._post("log", "上一只怪的战斗标记已清除，继续按循环输出")
                elif evc == "stop":
                    self._post("log", "检测到脱战（Param[0621]=0），自动停止循环；选中下一个目标后按连发键继续")
                    self._post("stop_auto", None)
                    break
                ooc = bool(tracker.enabled and tracker.prev_in is False)
                # 目标闸门：只看有没有可打的目标，不看是否在战斗中（选中目标即开始输出）
                gate = E.target_gate(gp, self.cycle)
                if gate != "ok":
                    if no_target_notified != gate:
                        no_target_notified = gate
                        msg, hint = E.TARGET_GATE_TEXT[gate]
                        self._post("log", msg)
                        self._post("action", hint)
                    last = "__no_target__"
                    time.sleep(interval)
                    continue
                if no_target_notified:
                    no_target_notified = None
                    self._post("log", "已选择目标，开始循环")
                    last = None
                if ooc and not ooc_wait:
                    ooc_wait = True
                    self._post("log", "当前脱战且有目标：按循环开怪/输出，进入战斗后继续")
                # 读条中 / GCD 未进队列窗口 / 刚按过键（同 GCD 内）都不按新键；脱战同样生效
                if E.casting_left(gp) > 0.05:
                    time.sleep(min(interval, 0.05))
                    continue
                # 公共 GCD 窗口：有 GCD 步骤等真实 GCD 进队列窗口且距上次 GCD 按键 ≥0.55s；
                # 带 '*' 标记的无 GCD 步骤在 GCD 中仍可执行（由 Evaluator(gcd_ready=...) 放行）
                _now = time.time()
                _gcd_ready = (E.gcd_left(gp) <= 0.30) and (_now - last_press_at >= 0.55)
                ev = E.Evaluator(gp, self.cycle, self.names, self._run_keyset,
                                 disabled_steps=self._active_disabled, gcd_ready=_gcd_ready)
                res = ev.choose(self.token)
                if res:
                    skill, key, kind = res
                    if E.is_unsafe_combo(key):
                        ku = str(key).upper()
                        if ku not in unsafe_warned:
                            unsafe_warned.add(ku)
                            self._post("log", "旧键位以 W/A/S/D/Q/E 为基础键，已拒绝发送（请脱战 /reload 让插件重绑）：%s" % key)
                        time.sleep(interval)
                        continue
                    if (skill, key) != last:
                        self._post("log", "按键 %-14s -> %s (%s)" % (key, skill, kind))
                        self._post("action", "当前动作：%s    按键：%s（%s）" % (skill, key, "脱战开怪" if ooc else "战斗中"))
                        last = (skill, key)
                    if self._send_action_key(key, hold_ms, gp):
                        if ev.last_step is not None and not E.is_no_gcd_step(ev.last_step):
                            last_press_at = time.time()
                        time.sleep(max(0.08, hold_ms / 1000.0 + 0.04))
                        continue
                else:
                    if last != "__idle__":
                        if ooc:
                            self._post("action", "当前动作：脱战（等待目标进入技能范围 / 技能可用）")
                        else:
                            self._post("action", "当前动作：<停手/无可用步骤>")
                        last = "__idle__"
            except Exception as e:
                if not E.game_running():
                    self._post("game_exit", None)
                    break
                if self.gp is None:
                    self._post("game_exit", None)
                    break
                now = time.time()
                if now - last_err_log >= 2.0:
                    last_err_log = now
                    self._post("log", "读取 GameParams 失败：%r，等待恢复" % (e,))
                time.sleep(min(0.5, interval))
                continue
            time.sleep(interval)

    def _hotkey_loop(self):
        while not self._closing:
            try:
                hk = getattr(self, "_hot", None)
                if not hk or not self.hotkey_enabled:
                    time.sleep(0.05)
                    continue
                if not getattr(self, "_wow_alive", False) and self.gp is None:
                    self._hotkey_state = {}
                    time.sleep(0.1)
                    continue
                st = self._hotkey_state

                def _edge(name, combo):
                    if not combo:
                        st[name] = False
                        return False, False
                    try:
                        now = E.combo_down(combo)
                    except Exception:
                        now = False
                    was = bool(st.get(name))
                    st[name] = now
                    return (now and not was), now

                e, down = _edge("toggle", hk.get("toggle"))
                mode = hk.get("mode", 2)
                if e:
                    if mode == 1:
                        self._post("burst_down", None)
                    elif mode == 2:
                        self._post("toggle", None)
                    else:
                        self._post("burst_start", None)
                elif mode == 1:
                    prev_down = bool(st.get("toggle_prev_down"))
                    if prev_down and not down:
                        self._post("burst_up", None)
                st["toggle_prev_down"] = down
                e, _ = _edge("start", hk.get("start"))
                if e:
                    self._post("toggle", None)
                e, _ = _edge("single", hk.get("single"))
                if e:
                    self._post("single", None)
                e, _ = _edge("stop", hk.get("stop"))
                if e:
                    self._post("stop", None)
                for i, combo in enumerate(hk.get("pause") or []):
                    e, _ = _edge("pause%d" % i, combo)
                    if e:
                        self._post("insert_pause", None)
                globals_ = _hotkey_combos_global(self.cfg)
                seen_cyc = set()
                ck_table = self.cfg.get("cycle_keys") or {}
                for ck, pair in list(ck_table.items()):
                    if not isinstance(pair, dict):
                        continue
                    for ckind in ("single", "burst"):
                        combo = (pair.get(ckind) or "").strip().upper()
                        if not combo:
                            continue
                        if combo in globals_ or combo in seen_cyc:
                            continue
                        seen_cyc.add(combo)
                        st_name = "cyc|%s|%s" % (ck, ckind)
                        e, down = _edge(st_name, combo)
                        if e:
                            self._post("cycle_key", (ck, ckind))
                        elif ckind == "burst" and mode == 1:
                            prev_down = bool(st.get(st_name + "_prev"))
                            if prev_down and not down:
                                self._post("cycle_key", (ck, "burst_up"))
                        if ckind == "burst":
                            st[st_name + "_prev"] = down
            except Exception:
                pass
            time.sleep(0.05)

    # ---------------- 事件 / 刷新 ----------------
    def _post(self, kind, payload):
        self.events.put((kind, payload))

    def _log(self, s):
        line = time.strftime("[%H:%M:%S] ") + str(s)
        self.log_lines.append(line)
        if len(self.log_lines) > 800:
            self.log_lines = self.log_lines[-800:]
        try:
            with open(os.path.join(WORK_DIR, "COA小助手.log"), "a", encoding="utf-8") as f:
                f.write(time.strftime("%Y-%m-%d ") + line + "\n")
        except Exception:
            pass
        try:
            if hasattr(self, "log_view"):
                self.log_view.appendPlainText(line)
        except Exception:
            pass

    def _update_bottom(self):
        cn = self.ks["classes"].get(self.cfg.get("active_class") or self.token, {}).get("cn", "-")
        cyc = self.cfg.get("active_cycle") or "未启用"
        paused_now = self.paused or (self.running and time.time() < getattr(self, "_pause_until", 0))
        state = "运行中" if self.running else "空闲"
        if paused_now:
            state = "已暂停"
        tkey = self.cfg.get("toggle_key", "F9") or "-"
        skey = self.cfg.get("single_key", "") or "-"
        stkey = self.cfg.get("stop_key", "") or "-"
        pkey = self.cfg.get("pause_key", "") or "-"
        self.status_left.setText(
            "当前循环：%s / %s   ｜   %s   ｜   连发 %s · 单发 %s · 中止 %s · 暂停 %s" % (
                cn, cyc, state, tkey, skey, stkey, pkey))
        bg = bool(self.cfg.get("background_mode"))
        self.status_right.setText("发键：%s  ·  不注入 DLL" % (
            "后台 PostMessage" if bg else "前台 SendInput"))
        self.cur_cycle_label.setText("当前循环：%s / %s" % (cn, cyc))
        self.monitor_conn_label.setToolTip("当前状态：%s" % state)
        if self.running:
            text = "停止循环 (%s)" % tkey if tkey != "-" else "停止循环"
            variant = "danger"
        else:
            text = "启动循环 (%s)" % tkey if tkey != "-" else "启动循环"
            variant = "success"
        for b in (self.btn_header_start, getattr(self, "btn_start", None)):
            if b is None:
                continue
            b.setText(text)
            if b.property("variant") != variant:
                set_prop(b, "variant", variant)
        if self.paused:
            self.action_label.setText("当前动作：已暂停（再按暂停键继续）")

    def _refresh_params(self):
        if self.gp is None:
            return
        for pid, _name in MONITOR_PARAMS:
            try:
                v = self.gp.param(int(pid))
                self.param_labels[pid].setText(_fmt_val(v))
            except Exception:
                pass

    def _ui_tick(self):
        if self._closing:
            return
        self._tick_n += 1
        while True:
            try:
                kind, payload = self.events.get_nowait()
            except queue.Empty:
                break
            if kind == "log":
                self._log(payload)
            elif kind == "action":
                self.action_label.setText(payload)
            elif kind == "state":
                self._update_bottom()
            elif kind == "toggle":
                self.do_toggle_start(from_hotkey=True)
            elif kind == "burst_down":
                if not self.running:
                    self.do_toggle_start(from_hotkey=True)
            elif kind == "burst_up":
                if self.running:
                    self.do_toggle_start()
            elif kind == "burst_start":
                if not self.running:
                    self.do_toggle_start(from_hotkey=True)
            elif kind == "stop":
                if self.running:
                    self.do_toggle_start()
            elif kind == "stop_auto":
                self.running = False
                self.paused = False
                self._pause_until = 0.0
                self._run_gen += 1
                self.action_label.setText("当前动作：已脱战自动停止")
                self._update_bottom()
            elif kind == "game_exit":
                self._handle_game_exit("游戏已退出")
            elif kind == "single":
                self.do_single_step()
            elif kind == "insert_pause":
                self.do_insert_pause()
            elif kind == "cycle_key":
                try:
                    ck, action = payload
                except Exception:
                    ck, action = "", ""
                if not (self.cfg.get("active_cycle") or "").strip():
                    self._hotkey_hint("循环触发键：未启用循环，已忽略")
                elif action == "single":
                    if not self.running:
                        self._hotkey_hint("循环触发键：循环未启动，已忽略单发")
                    elif self._activate_cycle_ck(ck):
                        self.do_single_step()
                elif action == "burst_up":
                    if self.running and self._active_cycle_id() == ck:
                        self.do_toggle_start()
                elif action == "burst":
                    if self.running:
                        same = (self._active_cycle_id() == ck)
                        self.do_toggle_start()
                        if not same and self._activate_cycle_ck(ck):
                            self.do_toggle_start(from_hotkey=True)
                    else:
                        if self._activate_cycle_ck(ck):
                            self.do_toggle_start(from_hotkey=True)
        if self._tick_n % 10 == 0:
            try:
                alive = E.game_running()
            except Exception:
                alive = False
            self._wow_alive = alive
            if not alive and (self.gp is not None or self.running):
                self._handle_game_exit("游戏已退出")
        if self.gp is not None and self._tick_n % 3 == 0:
            try:
                self.gp.refresh()
                pid = self.gp.pid
                if self._conn_state != "on" or self._conn_pid != pid:
                    self._set_conn("on", pid)
                self.monitor_conn_label.setText(
                    "pid=%d  ·  base=0x%X  ·  stride=%d" % (
                        pid, self.gp.base or 0, self.gp.stride))
                if self.stack.currentWidget() is self.pages["monitor"]:
                    self._refresh_params()
            except Exception as e:
                if not E.game_running():
                    self._handle_game_exit("游戏已退出")
                else:
                    self._handle_game_lost(repr(e))
        elif self.gp is None and self._conn_state == "on":
            self._set_conn("off")

    # ---------------- 关于 ----------------
    def do_about(self):
        dlg = QDialog(self)
        dlg.setWindowTitle("关于")
        dlg.setFixedWidth(500)
        v = QVBoxLayout(dlg)
        v.setContentsMargins(24, 22, 24, 18)
        v.setSpacing(10)
        top = QHBoxLayout()
        top.setSpacing(14)
        logo = QLabel()
        logo.setPixmap(logo_pixmap(64))
        top.addWidget(logo)
        tv = QVBoxLayout()
        tv.setSpacing(2)
        t = QLabel("COA小助手")
        t.setObjectName("cardTitle")
        ver = QLabel("版本 v%s  ·  技能循环助手" % APP_VERSION)
        ver.setObjectName("muted")
        tv.addWidget(t)
        tv.addWidget(ver)
        top.addLayout(tv)
        top.addStretch(1)
        v.addLayout(top)
        v.addWidget(make_sep())
        body = QLabel(
            "针对 Conquest of Azeroth（COA，Ascension 3.3.5 客户端）的技能循环助手：\n"
            "· 21 职业 70 专精循环、技能勾选、键位设置与自动匹配键位\n"
            "· 支持单发 / 连发 / 中止 / 插入暂停、每循环触发键、后台按键模式\n"
            "· 参数监控、宏管理、使用帮助")
        body.setWordWrap(True)
        body.setTextInteractionFlags(Qt.TextSelectableByMouse)
        v.addWidget(body)
        row = QHBoxLayout()
        row.addStretch(1)
        btn = make_btn("确定", None, "primary")
        btn.clicked.connect(dlg.accept)
        row.addWidget(btn)
        v.addLayout(row)
        apply_dark_title(dlg)
        _center_on_parent(dlg, self, adjust=True)
        dlg.exec()


def _fmt_val(v):
    try:
        f = float(v)
        if abs(f - round(f)) < 1e-9:
            return str(int(round(f)))
        return ("%.2f" % f).rstrip("0").rstrip(".")
    except Exception:
        return str(v)


def _help_html():
    def ul(items):
        return "<ul>" + "".join("<li>%s</li>" % x for x in items) + "</ul>"

    html = [
        '<html><head><style>'
        'body { color:#e6d8bc; font-family:"ZYHei_FRIZQT"; font-size:10.5pt; line-height:165%; }'
        'h1 { color:#ffe07a; font-size:17pt; margin:0 0 2px 0; }'
        'h2 { color:#ffd100; font-size:12.5pt; margin:16px 0 4px 0; }'
        'ol, ul { margin:3px 0 3px 18px; padding:0; }'
        'li { margin:2px 0; }'
        'b { color:#ffe6a3; }'
        'table { border-collapse:collapse; margin:4px 0; }'
        'td { padding:3px 12px 3px 0; vertical-align:top; }'
        'td.k { color:#ffd166; white-space:nowrap; }'
        '.sub { color:#a39374; font-size:9.5pt; }'
        '.tip { background:#120e09; border:1px solid #4a381c; padding:8px 10px; margin:6px 0; }'
        '</style></head><body>',
        '<h1>COA小助手 · 使用帮助</h1>',
        '<div class="sub">COA小助手 v' + APP_VERSION + ' · 第一次使用照着下面三步做即可</div>',
        '<h2>一、三步上手</h2>',
        '<ol>',
        '<li>打开 <b>选项设置</b> → 确认“客户端目录”→ 点 <b>部署插件</b>。</li>',
        '<li>进游戏登录角色，在聊天框输入一次 <b>/reload</b>（插件自动读取状态、建宏、绑定键位）。</li>',
        '<li>回到本程序：<b>参数监控</b> 点 <b>连接 / 探针</b> → <b>循环管理</b> 选职业和循环 → <b>启用循环</b> → 按 <b>F9</b> 或点右上角 <b>启动循环</b>。</li>',
        '</ol>',
        '<div class="tip">连上后右上角状态显示“已连接”。进游戏前先部署插件；没加载插件时本程序收不到任何状态。</div>',
        '<h2>二、界面一览</h2>',
        '<table>',
        '<tr><td class="k">循环管理</td><td>上方“我的循环”可编辑；下方“共享循环”区含内置脚本与服务器共享循环。</td></tr>',
        '<tr><td class="k">选项设置</td><td>客户端目录、插件部署、共享服务器、连发模式、热键、脱战停止。</td></tr>',
        '<tr><td class="k">参数监控</td><td>连接状态、实时参数卡片、任意参数查询、运行日志。</td></tr>',
        '<tr><td class="k">使用帮助</td><td>本页。</td></tr>',
        '</table>',
        '<h2>三、循环管理</h2>',
        ul([
            '<b>开始输出</b>：选中循环 → 点 <b>启用循环</b> → 按 F9 开始/停止；F8 单发一步，F10 暂停，F11 中止。',
            '<b>编辑循环</b>：选“我的循环”→ 点 <b>编辑</b>；双击步骤可改技能、条件、公共 GCD。',
            '<b>内置脚本</b>：显示在下方共享循环区，可直接使用；点 <b>编辑</b> 修改后另存为我的循环，不改动内置脚本。',
            '<b>编辑条件</b>：点 <b>常用条件</b> 直接选或输入搜索（如“近战”“目标血量”“冷却”）；也可点 <b>添加表达式…</b> 从完整列表选表达式或参数。',
            '<b>且/或优先级</b>：<b>且(&) 高于 或(|)</b>；要写“C 且（A 或 B）”请写 <b>C&amp;(A|B)</b>（也支持 C&amp;&amp;(A||B)）。',
            '<b>导入 / 导出</b>：工具栏 <b>导入循环…</b> 读取 .INI；<b>导出循环…</b> 把选中的循环导出为 .INI。',
            '<b>发布共享</b>：选中“我的循环”点 <b>发布到服务器…</b>，填写作者署名并选择是否公开源码。公开源码=其他玩家可查看/编辑；不公开=客户端加密后上传，其他玩家只能使用/设置键位/勾选步骤，不能编辑/复制/导出。',
            '<b>共享循环列表</b>：在「选项设置 → 共享服务器」填写服务器地址后点刷新；共享循环统一保存在服务器，本程序只做拉取和本地缓存。',
            '<b>双击共享循环</b>：弹窗显示 <b>循环简介</b>（循环说明与步骤概览）并提示 <b>是否添加该循环</b>；添加过的循环在「状态」列显示 <b>● 已添加</b>。内置/公开源码添加为可编辑副本；未公开源码添加为加密只读副本。',
            '<b>键位</b>：双击“我的循环”打开 <b>键位设置</b>（可改期望键位、勾选步骤、绑定本循环触发键）；点 <b>自动匹配键位</b> 自动读取游戏已有键位并补齐安全组合键。',
            '<b>宏管理</b>：查看当前循环所需宏；点 <b>同步宏到游戏</b> 立即校对宏和键位。',
        ]),
        '<h2>四、监控条件</h2>',
        ul([
            '条件分两类：<b>技能 / 光环 / 物品表达式</b>（技能可用、冷却、层数、Buff/Debuff 剩余等）和 <b>参数 Param[编号]</b>（自身 / 目标 / 焦点 / 自定义共 155 项）。',
            '常用参数已放进 <b>常用条件</b> 下拉，可直接选或输入中文搜索；参数下拉也可输入编号或名称过滤。',
            '新增条件覆盖 COA 可读状态：血量/能量/副能量/法力/能量/符文能量、近战与冲锋范围、目标施法剩余、焦点施法剩余、暴击、攻强、法强、护甲、移速、精英等级、队伍人数等。',
            'COA 客户端没有“技能充能数 / 充能时间 / 目标毒免疫 / 旧职业专属符文图腾”这类接口，因此这些条件不提供。',
        ]),
        '<h2>五、常见问题</h2>',
        ul([
            '<b>连接失败 / 按键没反应</b>：确认游戏已进世界并加载 CoAAssistant；看「参数监控」运行日志；权限不一致时右键 COA小助手.exe →「以管理员身份运行」。',
            '<b>改了键位 / 插件不生效</b>：在游戏内输入 <b>/reload</b>。',
            '<b>共享循环不能编辑</b>：未公开源码的循环只读（添加后也是加密只读副本）；需要修改请联系作者公开源码。',
            '<b>没有共享循环</b>：到「选项设置 → 共享服务器」填写 COA 作者提供的服务器地址并保存，然后点共享循环区刷新。',
            '<b>诊断命令</b>：聊天框输入 <b>/coa</b> 查看插件状态（<b>/coa rebind</b> 重绑键位，<b>/coa param 0326</b> 查看单个参数）。',
            '本工具不注入 DLL、不修改游戏内存；只读取插件写入的参数并向游戏窗口发送真实按键。',
        ]),
        '</body></html>',
    ]
    return "".join(html)


# --------------------------------------------------------------------------- #
# 入口
# --------------------------------------------------------------------------- #
def _run_selftest(win, shot_dir=None, tries=0):
    if not getattr(win, "_data_loaded", False) and tries < 50:
        QTimer.singleShot(100, lambda: _run_selftest(win, shot_dir, tries + 1))
        return
    lines = []
    for key in ("settings", "monitor", "help", "cycles"):
        win._select_page(key)
        QApplication.processEvents()
        win._select_page(key)
        QApplication.processEvents()
        if shot_dir:
            try:
                os.makedirs(shot_dir, exist_ok=True)
                path = os.path.join(shot_dir, "qt_%s.png" % key)
                win.grab().save(path)
                lines.append("shot=%s" % path)
            except Exception as e:
                lines.append("shot_fail=%r" % (e,))
    win._refresh_cycles()
    QApplication.processEvents()
    res = "selftest ok: classes=%d token=%s cycles=%d log_lines=%d work_dir=%s" % (
        len(win._classes), win.token, getattr(win, "cycle_count", 0),
        len(win.log_lines), WORK_DIR)
    out = [res] + lines
    try:
        with open(os.path.join(WORK_DIR, "selftest.txt"), "w", encoding="utf-8") as f:
            f.write("\n".join(out) + "\n")
    except Exception:
        pass
    if sys.stdout is not None:
        print("\n".join(out))
    win.close()
    QApplication.quit()


def main():
    try:
        ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID("COAHelper")
    except Exception:
        pass

    def _excepthook(exc_type, exc, tb):
        import traceback
        msg = "".join(traceback.format_exception(exc_type, exc, tb))
        try:
            with open(os.path.join(WORK_DIR, "COA小助手_error.log"), "a", encoding="utf-8") as f:
                f.write(time.strftime("%Y-%m-%d %H:%M:%S ") + msg + "\n")
        except Exception:
            pass
        if sys.__stderr__ is not None:
            try:
                sys.__stderr__.write(msg)
            except Exception:
                pass

    sys.excepthook = _excepthook

    try:
        QGuiApplication.setHighDpiScaleFactorRoundingPolicy(
            Qt.HighDpiScaleFactorRoundingPolicy.PassThrough)
    except Exception:
        pass
    app = QApplication(sys.argv)
    app.setApplicationName("COA小助手")
    app.setStyle("Fusion")
    try:
        pal = app.palette()
        for role, col in (
            (QPalette.Window, "#0d0a07"), (QPalette.Base, "#100d09"),
            (QPalette.AlternateBase, "#0f0c08"), (QPalette.Text, "#e9dcc0"),
            (QPalette.WindowText, "#e6d8bc"), (QPalette.Button, "#15110b"),
            (QPalette.ButtonText, "#e6cf94"), (QPalette.ToolTipBase, "#0d0a07"),
            (QPalette.ToolTipText, "#f0e3c6"),
        ):
            pal.setColor(role, QColor(col))
        app.setPalette(pal)
    except Exception:
        pass
    load_theme_font(app)
    app.setStyleSheet(QSS)

    win = MainWindow()
    win.show()

    if "--selftest" in sys.argv:
        shot_dir = None
        if "--shot-dir" in sys.argv:
            try:
                shot_dir = sys.argv[sys.argv.index("--shot-dir") + 1]
            except Exception:
                shot_dir = None
        QTimer.singleShot(400, lambda: _run_selftest(win, shot_dir))
        app.exec()
        return 0
    app.exec()
    return 0


if __name__ == "__main__":
    sys.exit(main())