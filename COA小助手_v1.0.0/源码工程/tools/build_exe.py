#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""build_exe.py —— 把 PySide6 界面打包成 Windows 可执行程序（PyInstaller）。

产物（默认 onedir 目录分发，启动无需解压，界面优先显示）：
  dist/COA小助手/COA小助手.exe   （双击运行，无控制台，带图标/版本信息）
  dist/COA小助手/_internal/       （Qt/Python 运行库 + Cython 编译后的 .pyd，必须与 exe 同目录）
  dist/COA小助手/使用说明.txt
  dist/COA小助手/交付文档.md
运行：python -I tools/build_exe.py
默认启用源码保护（Cython 编译为原生 .pyd，分发不含业务 .py/.pyc）；
开发调试可加 --no-protect 跳过保护。可选：--onefile 单文件便携版。
"""
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD_DIR = os.path.dirname(HERE)
DIST_DIR = os.path.join(BUILD_DIR, "dist")
PYI_WORK = os.path.join(BUILD_DIR, "_pyi_work")
PYI_OUT = os.path.join(DIST_DIR, "_pyi_out")
RELEASE_DIR = os.path.join(DIST_DIR, "COA小助手")
PROTECTED_DIR = os.path.join(BUILD_DIR, "_protected")
PROTECT_SCRIPT = os.path.join(HERE, "build_protected.py")
LAUNCHER = os.path.join(HERE, "launcher.py")

README_TXT = """COA小助手 v1.0.0
============================================

【三步上手】
  1. 打开「选项设置」→ 确认“客户端目录”→ 点「部署插件」。
  2. 进游戏登录角色，在聊天框输入一次 /reload（插件自动读取状态、建宏、绑定键位）。
  3. 回到本程序：「参数监控」点「连接 / 探针」→「循环管理」选职业和循环 →「启用循环」→ 按 F9 或点右上角「启动循环」。
     默认热键：F9 连发开始/停止，F8 单发一步，F10 暂停，F11 中止。

【界面一览】
  · 循环管理：上方“我的循环”可编辑；下方“共享循环”区含内置脚本与服务器共享循环。
  · 选项设置：客户端目录、插件部署、共享服务器、按键间隔、热键、连发模式、后台按键模式、脱战停止输出。
  · 参数监控：实时参数、任意参数查询、全部参数浏览、运行日志。
  · 使用帮助：程序内「使用帮助」页。

【循环管理】
  · 开始输出：选中循环 →「启用循环」→ F9；双击“我的循环”打开「键位设置」（改期望键位、勾选步骤、绑定本循环触发键）。
  · 编辑循环：选“我的循环”→「编辑」；内置脚本在下方共享循环区，可直接使用，点「编辑」会另存为我的循环。
  · 双击共享循环：弹窗显示「循环简介」并提示是否添加到「我的循环」；添加过的循环在「状态」列显示“● 已添加”。
    内置/公开源码添加为可编辑副本；未公开源码添加为加密只读副本（可启用/设置键位/勾选步骤，不能编辑/复制/导出）。
  · 编辑条件：点「常用条件」直接选或输入搜索（如“近战”“目标血量”“冷却”）；也可点「添加表达式…」选完整表达式/参数。
    参数支持按中文名称或编号搜索（自身/目标/焦点/自定义共 155 项）。
    条件优先级：且(&) 高于 或(|)；要写 C 且（A 或 B）请写 C&(A|B)。
  · 导入/导出：「导入循环…」导入 .INI；「导出循环…」导出 .INI。
  · 发布共享：选中“我的循环”点「发布到服务器…」；可选择公开源码（其他玩家可编辑）或不公开源码（加密后上传，其他玩家只能使用不能编辑/复制/导出）。共享内容不含键位。
  · 共享循环列表：共享循环统一保存在服务器；在「选项设置 → 共享服务器」填写服务器地址（接口由 COA 作者提供）后刷新。内置脚本与服务器公开/私有循环都显示在下方共享循环区。
  · 自动匹配键位：读取游戏已有键位并补齐安全组合键；改键后在游戏内 /reload 生效。
  · 宏管理：查看当前循环所需宏；点「同步宏到游戏」立即校对宏与键位（自动连接游戏，无需启动循环）。

【常见问题】
  · 连接失败/按键没反应：确认角色已进入游戏世界且加载 CoAAssistant；看「参数监控」运行日志；
    权限不一致时右键 COA小助手.exe →「以管理员身份运行」。
  · 改了键位/插件不生效：在游戏内输入 /reload。
  · 没有共享循环：到「选项设置 → 共享服务器」填写服务器地址并保存，再点共享循环区刷新。
  · 共享循环改不了：未公开源码的共享循环只读（添加后也是加密只读副本）；需要修改请联系作者公开源码。
  · 诊断命令：聊天框 /coa（/coa rebind 重绑键位，/coa param 0326 查看参数）。

【文件说明】
  COA小助手.exe         主程序（请保持 _internal 文件夹与 exe 同目录）
  _internal\             运行库与 Cython 编译模块（请勿删除或移动）
  data\rotations_coa\    内置脚本（显示在共享循环区，可编辑另存为我的循环）
  data\my_cycles\        我的循环（可编辑；共享添加副本：公开为 .INI，私有为只读 .coacyc）
  data\shared_cycles\    服务器共享循环本地缓存（私有循环为加密文件）
  data\shared_added.json 共享循环“已添加”记录（不含私有明文）
  data\gui_config.json   程序设置（含共享服务器地址/令牌）
  addon\CoAAssistant\    插件文件（部署时复制到客户端）
  交付文档.md            交付/接交说明（含服务端接口约定与防护说明）
  COA小助手.log          运行日志
"""


def main():
    onefile = "--onefile" in sys.argv
    # 默认启用源码保护（Cython 编译为 .pyd，分发不含业务源码/字节码）；开发调试可加 --no-protect
    protect = "--no-protect" not in sys.argv
    mode_args = ["--onefile"] if onefile else ["--onedir"]
    if protect:
        r = subprocess.call([sys.executable, "-I", PROTECT_SCRIPT], cwd=BUILD_DIR)
        if r != 0:
            print("build_protected failed:", r)
            return r
        path_args = ["--paths", PROTECTED_DIR]
    else:
        path_args = [
            "--paths", os.path.join(BUILD_DIR, "engine"),
            "--paths", os.path.join(BUILD_DIR, "gui"),
        ]
    pyi = [sys.executable, "-m", "PyInstaller"]
    args = [
        "--noconfirm", "--clean", *mode_args, "--windowed",
        "--name", "COAHelper",
        "--icon", os.path.join(BUILD_DIR, "gui", "app.ico"),
        "--version-file", os.path.join(BUILD_DIR, "tools", "version_info.txt"),
        *path_args,
        "--hidden-import", "coa_engine",
        "--hidden-import", "coa_qt",
        "--add-data", os.path.join(BUILD_DIR, "data", "keyset_coa.json") + ";data",
        "--add-data", os.path.join(BUILD_DIR, "data", "spell_names_coa.json") + ";data",
        "--add-data", os.path.join(BUILD_DIR, "data", "rotations_coa") + ";data/rotations_coa",
        "--add-data", os.path.join(BUILD_DIR, "addon", "CoAAssistant") + ";addon/CoAAssistant",
        "--add-data", os.path.join(BUILD_DIR, "gui", "app.ico") + ";gui",
        "--add-data", os.path.join(BUILD_DIR, "gui", "class_icons") + ";gui/class_icons",
        "--add-data", os.path.join(BUILD_DIR, "gui", "theme") + ";gui/theme",
        "--distpath", PYI_OUT,
        "--workpath", PYI_WORK,
        "--specpath", PYI_WORK,
        LAUNCHER,
    ]
    print("running:", " ".join(pyi + args[:7]), "...", "mode=" + ("onefile" if onefile else "onedir"))
    r = subprocess.call(pyi + args, cwd=BUILD_DIR)
    if r != 0:
        print("PyInstaller failed:", r)
        return r
    os.makedirs(RELEASE_DIR, exist_ok=True)
    dst_exe = os.path.join(RELEASE_DIR, "COA小助手.exe")
    internal_dst = os.path.join(RELEASE_DIR, "_internal")

    if onefile:
        src_exe = os.path.join(PYI_OUT, "COAHelper.exe")
        if not os.path.isfile(src_exe):
            print("exe not found:", src_exe)
            return 2
        if os.path.isfile(dst_exe):
            os.remove(dst_exe)
        if os.path.isdir(internal_dst):
            shutil.rmtree(internal_dst)
        shutil.move(src_exe, dst_exe)
    else:
        src_dir = os.path.join(PYI_OUT, "COAHelper")
        src_exe = os.path.join(src_dir, "COAHelper.exe")
        src_internal = os.path.join(src_dir, "_internal")
        if not os.path.isfile(src_exe) or not os.path.isdir(src_internal):
            print("onedir output not found:", src_dir)
            return 2
        if os.path.isfile(dst_exe):
            os.remove(dst_exe)
        if os.path.isdir(internal_dst):
            shutil.rmtree(internal_dst)
        shutil.move(src_exe, dst_exe)
        shutil.move(src_internal, internal_dst)

    if not onefile:
        leaked = []
        for root, _dirs, files in os.walk(internal_dst):
            for f in files:
                if f.lower() in ("coa_qt.py", "coa_engine.py", "coa_qt.pyc", "coa_engine.pyc"):
                    leaked.append(os.path.relpath(os.path.join(root, f), internal_dst))
        if leaked:
            print("source leaked into _internal:", leaked)
            return 6
        if protect:
            pyd_names = sorted(f for f in os.listdir(internal_dst)
                               if f.endswith(".pyd") and (f.startswith("coa_qt") or f.startswith("coa_engine")))
            if len(pyd_names) < 2:
                print("protected pyd modules missing in _internal:", pyd_names)
                return 5
            print("PROTECTED PYDS:", pyd_names)
        else:
            print("BUILD MODE: unprotected (--no-protect; not for delivery)")

    with open(os.path.join(RELEASE_DIR, "使用说明.txt"), "w", encoding="utf-8-sig") as f:
        f.write(README_TXT)
    delivery = os.path.join(BUILD_DIR, "DELIVERY.md")
    if os.path.isfile(delivery):
        try:
            shutil.copyfile(delivery, os.path.join(RELEASE_DIR, "交付文档.md"))
        except Exception as e:
            print("DELIVERY DOC WARNING:", e)
    try:
        shutil.rmtree(PYI_OUT, ignore_errors=True)
    except Exception:
        pass
    print("BUILT:", dst_exe, os.path.getsize(dst_exe), "bytes",
          "mode=" + ("onefile" if onefile else "onedir"))
    try:
        rc = subprocess.call(
            [sys.executable, "-I", os.path.join(HERE, "make_shortcut.py"), dst_exe],
            cwd=BUILD_DIR,
        )
        if rc != 0:
            print("SHORTCUT WARNING: exit", rc)
    except Exception as e:
        print("SHORTCUT WARNING:", e)
    return 0


if __name__ == "__main__":
    sys.exit(main())
