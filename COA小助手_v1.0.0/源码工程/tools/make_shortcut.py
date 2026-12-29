#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""把 COA 小助手快捷方式同步到桌面「小助手」文件夹。"""
import base64
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD_DIR = os.path.dirname(HERE)
DIST_DIR = os.path.join(BUILD_DIR, "dist")
APP_NAME = "COA小助手"
SHORTCUT_ALIASES = ("COA小助手",)
DEFAULT_EXE = os.path.join(DIST_DIR, APP_NAME, APP_NAME + ".exe")


def _ps_quote(text):
    return text.replace("'", "''")


def create_desktop_shortcut(exe_path=None, app_name=APP_NAME):
    if os.name != "nt":
        return None
    exe_path = os.path.abspath(exe_path or DEFAULT_EXE)
    if not os.path.isfile(exe_path):
        raise FileNotFoundError(exe_path)
    work_dir = os.path.dirname(exe_path)
    lnk_name = app_name + ".lnk"
    old_names = ", ".join("'%s.lnk'" % _ps_quote(n) for n in SHORTCUT_ALIASES)
    ps = (
        "$ProgressPreference = 'SilentlyContinue';"
        "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8;"
        "$ws = New-Object -ComObject WScript.Shell;"
        "$desktop = [Environment]::GetFolderPath('Desktop');"
        "$folder = Join-Path $desktop '小助手';"
        "if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null };"
        "$exe = '%s';"
        "foreach ($n in @(%s)) {"
        "  $old = Join-Path $desktop $n;"
        "  if (Test-Path -LiteralPath $old) {"
        "    $so = $ws.CreateShortcut($old);"
        "    if ($so.TargetPath -and ($so.TargetPath -ieq $exe)) { Remove-Item -LiteralPath $old -Force }"
        "  }"
        "};"
        "$lnk = Join-Path $folder '%s';"
        "$s = $ws.CreateShortcut($lnk);"
        "$s.TargetPath = $exe;"
        "$s.WorkingDirectory = '%s';"
        "$s.IconLocation = $exe + ',0';"
        "$s.Description = '%s';"
        "$s.WindowStyle = 1;"
        "$s.Save();"
        "Write-Output $lnk"
    ) % (
        _ps_quote(exe_path),
        old_names,
        _ps_quote(lnk_name),
        _ps_quote(work_dir),
        _ps_quote(app_name),
    )
    enc = base64.b64encode(ps.encode("utf-16le")).decode("ascii")
    out = subprocess.check_output(
        ["powershell", "-NoProfile", "-NonInteractive", "-EncodedCommand", enc],
        stderr=subprocess.DEVNULL,
    )
    lines = [x.strip() for x in out.decode("utf-8", errors="replace").splitlines() if x.strip()]
    return lines[-1] if lines else None


if __name__ == "__main__":
    exe = sys.argv[1] if len(sys.argv) > 1 else None
    path = create_desktop_shortcut(exe)
    print("SHORTCUT:", path)
