"""The armory: character sheets read from the game databases (armory.py), the server's DBC files (dbc.py)
and item icons taken from the game client on demand (icons.py)."""
import re

#By leewheel 20261206 后端异常提示的中文化：数据库连不上、控制台超时这类英文原文会直接显示在玩家面板上，
#  各模块（market / enchanters 等）在写 error 字段时统一走这个函数，匹配不到的保留原文，不丢信息。
ERROR_ZH = (
    ("Type at least two letters of a character name.", "角色名至少输入两个字母。"),
    ("A character name is letters, with one space at most.", "角色名只能由字母组成，最多一个空格。"),
    ("No character by that name.", "没有叫这个名字的角色。"),
    ("The database is not answering: is MySQL running?", "数据库没有响应：MySQL 是否已启动？"),
    ("The game database did not answer: ", "游戏数据库没有响应："),
    ("The database is not answering", "数据库没有响应"),
    ("The world console did not answer in time.", "世界控制台没有及时响应。"),
    ("The world console closed the connection", "世界控制台断开了连接"),
    ("The world console refused the repack account", "世界控制台拒绝了重打包账号"),
    ("The server did not answer.", "服务器没有响应。"),
    ("The server did not create it: ", "服务器没有创建成功："),
    ("The server did not run it (is the player online?).", "服务器没有执行该操作（玩家是否在线？）。"),
    ("The password did not arrive. Try again.", "密码没有收到，请重试。"),
    ("The account exists, as a player: the server refused its level. ", "该账号已存在且是玩家账号：服务器拒绝了它的权限等级。"),
    ("The dashboard did not answer.", "仪表盘没有响应。"),
    ("status file is ", "状态文件已经 "),
    (" s old; is the server running?", " 秒没有更新；服务器是否在运行？"),
    ("No such file or directory", "找不到文件或目录"),
    ("Can't connect to MySQL server", "连接不上 MySQL 服务器"),
    #By leewheel 20261206 括号保持 ASCII 成对，别一边中文全角一边半角
    ("(mysql.exe exit code ", "(mysql.exe 返回码 "),
    ("Unknown database", "数据库不存在"),
    ("Table '", "数据表 '"),
    ("doesn't exist", "不存在"),
    ("Access denied for user", "用户无权访问"),
    #By leewheel 20261206 pvp_build.py 的兜底报错（上游原文是法语）也换成中文，别在 PvP 页出现法文
    ("mysql : connexion impossible", "连接不上 MySQL 数据库"),
    ("characters illisible : impossible de contrôler les noms", "读不出角色数据表，无法校验团队名"),
    ("contrôle : ", "校验："),
    ("chaîne(s) suspecte(s), rien n'est écrit", "条可疑文本，本页数据未写入"),
    #End By leewheel
    #By leewheel 20261206 面板各页会直接显示给玩家的其余英文提示
    ("The log folder cannot be read.", "日志文件夹读不出来。"),
    ("The dashboard is busy. Try again in a moment.", "仪表盘正忙，请稍后再试。"),
    ("The armory could not start: ", "装备库启动失败："),
    ("The GM tools are turned off in dashboard.json (gmTools).", "GM 工具在 dashboard.json 里关掉了（gmTools）。"),
    ("The world console is turned off in dashboard.json (gmTools, console).", "世界控制台在 dashboard.json 里关掉了（gmTools、console）。"),
    #By leewheel 2026年12月14日 上游 3.4.9 新增的 GM 页/控制台报错中文
    ("The GM tools are turned off on this server.", "这台服务器关闭了 GM 工具。"),
    ("Your GM level does not allow this.", "你的 GM 权限不足，无法进行此操作。"),
    ("Sign in with a game master account.", "请用游戏管理员账号登录。"),
    ("The world console refused the account given by ", "世界控制台拒绝了指定的账号："),
    ("Pick a place in the list.", "请从列表中选择一个地点。"),
    #End By leewheel
    ("unknown action", "未知操作"),
    ("unknown host", "未知来源"),
    ("The server's settings are changed in the launcher (Management tab): it writes them again at every start. ",
     "服务器配置请在启动器的「管理」里改：启动器每次起服都会重写这些文件。"),
    ("\"settingsPage\": true in dashboard.json brings this page back for a server run without the launcher.",
     "如果想让这一页在没有启动器时也能用，把 dashboard.json 里的 \"settingsPage\" 设为 true。"),
    #End By leewheel
)

#By leewheel 20261206 内部工具名+退出码这类纯技术串一律不外露：把 "<tool>.py: code N" 整段换成中文。
_TOOL_CODE = re.compile(r"(?:[A-Za-z0-9_\-]+\.(?:py|js|cjs)|pvp_build|gen_art)\s*:?\s+code\s+(\d+)")


def error_zh(text):
    """把后端英文报错换成中文；按顺序做子串替换，未命中的部分保持原样。"""
    text = str(text or "")
    if not text:
        return text
    for en, zh in ERROR_ZH:
        text = text.replace(en, zh)
    return _TOOL_CODE.sub(lambda m: "内部工具执行失败（返回码 %s）" % m.group(1), text)


#By leewheel 20261206 接口出口用的一次性清洗：递归替换所有 error 字符串，
#  realms 那种 counts.error 嵌在列表里的也能覆盖；其余字段（国度名、区名）一律不动。
def errors_zh(payload):
    if isinstance(payload, dict):
        return {k: (error_zh(v) if k == "error" and isinstance(v, str) else errors_zh(v)) for k, v in payload.items()}
    if isinstance(payload, list):
        return [errors_zh(v) for v in payload]
    return payload
#End By leewheel
#End By leewheel
