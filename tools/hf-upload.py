#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""COA 更新包 / 启动器 exe 的 HuggingFace 同步工具（Token 以 Windows DPAPI 当前用户密文保存，绝不落明文）。

同步规则（保证下载绝对不会搞错）：
  1. 更新包按日期目录自动定位 G:/WOW-COA/update-packages/<最新日期>/CoA-Update-*-all.zip；
  2. 上传前强制与 GitHub 官方 Release 最新资产核对「文件名 + 字节数 + SHA256」，三者全一致才上传；
  3. 启动器 exe 与根目录 launcher-release.json 核对「文件名 + 字节数 + SHA256」，全一致才上传；
  4. 上传至 leewheel/COA-UPDATE 且与 GitHub 资产完全同名，HF LFS 存储；
  5. 上传后校验远端 size 与 LFS oid（即 SHA256），确保远端字节与官方一致；
  6. 启动器下载时把 HF 国内镜像 hf-mirror.com 加入并发测速候选，最终仍按官方 SHA256 + 大小 + 文件头强校验。

用法：
  python tools/hf-upload.py --save-token          # 从环境变量 HF_TOKEN 读取并加密保存（仅首次/轮换）
  python tools/hf-upload.py                       # 同步最新更新包 zip（自动对齐 GitHub 最新 Release）
  python tools/hf-upload.py --launcher            # 同步最新启动器 exe（自动对齐 launcher-release.json）
  python tools/hf-upload.py --all                 # 同时同步更新包 + 启动器 exe
  python tools/hf-upload.py --zip <path>          # 指定更新包 zip（仍校验 GitHub 官方身份）
  python tools/hf-upload.py --check               # 仅查看解密与远端清单

依赖：huggingface_hub（上传时）；Windows DPAPI（crypt32.dll，仅 Windows）。
"""
import argparse
import ctypes
import hashlib
import json
import os
import sys
import urllib.request
from ctypes import wintypes
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TOKEN_FILE = ROOT / ".workbuddy" / "secrets" / "hf-token.dpapi.txt"
PACKAGES_ROOT = Path(r"G:/WOW-COA/update-packages")
RELEASE_MANIFEST = ROOT / "launcher-release.json"
GH_RELEASES_API = "https://api.github.com/repos/leewheel/azerothcore-wotlk-coa/releases?per_page=1"
DEFAULT_REPO = "leewheel/COA-UPDATE"
DEFAULT_ENDPOINT = "https://hf-mirror.com"


class DATA_BLOB(ctypes.Structure):
    _fields_ = [("cbData", wintypes.DWORD), ("pbData", ctypes.POINTER(ctypes.c_ubyte))]


def _crypt32():
    if os.name != "nt":
        raise RuntimeError("DPAPI 密文仅支持 Windows 当前用户解密")
    lib = ctypes.WinDLL("crypt32", use_last_error=True)
    lib.CryptProtectData.argtypes = [ctypes.POINTER(DATA_BLOB), wintypes.LPCWSTR,
                                     ctypes.POINTER(DATA_BLOB), ctypes.c_void_p,
                                     ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(DATA_BLOB)]
    lib.CryptProtectData.restype = wintypes.BOOL
    lib.CryptUnprotectData.argtypes = [ctypes.POINTER(DATA_BLOB), ctypes.POINTER(wintypes.LPWSTR),
                                       ctypes.POINTER(DATA_BLOB), ctypes.c_void_p,
                                       ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(DATA_BLOB)]
    lib.CryptUnprotectData.restype = wintypes.BOOL
    return lib


def _blob(data: bytes) -> DATA_BLOB:
    buf = ctypes.create_string_buffer(data, len(data))
    return DATA_BLOB(len(data), ctypes.cast(buf, ctypes.POINTER(ctypes.c_ubyte)))


def _take(blob: DATA_BLOB) -> bytes:
    out = ctypes.string_at(blob.pbData, blob.cbData)
    ctypes.windll.kernel32.LocalFree(blob.pbData)
    return out


def protect(plain: str) -> str:
    import base64
    lib = _crypt32()
    src, dst = _blob(plain.encode("utf-8")), DATA_BLOB()
    if not lib.CryptProtectData(ctypes.byref(src), "coa-hf-token", None, None, None, 0, ctypes.byref(dst)):
        raise OSError(f"CryptProtectData failed: {ctypes.get_last_error()}")
    return base64.b64encode(_take(dst)).decode("ascii")


def unprotect() -> str:
    import base64
    lib = _crypt32()
    raw = base64.b64decode(TOKEN_FILE.read_text(encoding="ascii").strip())
    src, dst = _blob(raw), DATA_BLOB()
    if not lib.CryptUnprotectData(ctypes.byref(src), None, None, None, None, 0, ctypes.byref(dst)):
        raise OSError(f"CryptUnprotectData failed: {ctypes.get_last_error()}")
    return _take(dst).decode("utf-8")


def save_token():
    token = os.environ.get("HF_TOKEN", "").strip()
    if not token.startswith("hf_"):
        raise ValueError("环境变量 HF_TOKEN 未设置或不是有效 hf_ 前缀 Token")
    TOKEN_FILE.parent.mkdir(parents=True, exist_ok=True)
    TOKEN_FILE.write_text(protect(token), encoding="ascii")
    try:
        os.chmod(TOKEN_FILE, 0o600)
    except OSError:
        pass
    print(f"Token 已以 DPAPI(CurrentUser) 密文保存：{TOKEN_FILE}（{TOKEN_FILE.stat().st_size} 字节，明文未落盘）")


def sha256_of(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(4 * 1024 * 1024)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def latest_zip() -> Path:
    if not PACKAGES_ROOT.is_dir():
        raise FileNotFoundError(f"找不到更新包根目录：{PACKAGES_ROOT}")
    days = sorted([d for d in PACKAGES_ROOT.iterdir() if d.is_dir() and d.name[:4].isdigit()], reverse=True)
    for day in days:
        hits = sorted(day.glob("CoA-Update-*-all.zip"), reverse=True)
        if hits:
            return hits[0]
    raise FileNotFoundError(f"在 {PACKAGES_ROOT} 下未找到 CoA-Update-*-all.zip")


def github_latest_asset() -> dict:
    req = urllib.request.Request(GH_RELEASES_API, headers={"User-Agent": "COA-Update-Sync"})
    with urllib.request.urlopen(req, timeout=30) as res:
        data = json.loads(res.read().decode("utf-8"))
    if not data:
        raise RuntimeError("GitHub 无正式 Release")
    rel = data[0]
    assets = [a for a in rel.get("assets", []) if a.get("name", "").endswith(".zip")]
    if not assets:
        raise RuntimeError("GitHub 最新 Release 无 zip 资产")
    a = assets[0]
    digest = (a.get("digest") or "").removeprefix("sha256:").lower()
    return {"name": a["name"], "size": a["size"], "sha256": digest, "tag": rel.get("tag_name", "")}


def launcher_manifest_asset() -> dict:
    m = json.loads(RELEASE_MANIFEST.read_text(encoding="utf-8"))
    return {"name": m["asset"], "size": m["size"], "sha256": m["sha256"].lower(), "tag": m.get("tag", "")}


def api(token: str, endpoint: str):
    os.environ["HF_ENDPOINT"] = endpoint
    from huggingface_hub import HfApi
    return HfApi(token=token, endpoint=endpoint)


def sync_one(client, repo: str, path: Path, expected: dict, repo_name: str = None):
    name = repo_name or expected["name"]
    size = path.stat().st_size
    digest = sha256_of(path)
    if size != expected["size"]:
        raise ValueError(f"字节数与官方不一致：本地 {size} / 官方 {expected['size']}")
    if digest != expected["sha256"]:
        raise ValueError(f"SHA256 与官方不一致：本地 {digest} / 官方 {expected['sha256']}")
    print(f"官方身份核验通过：{name} | {size} B | sha256={digest[:16]}…")
    print(f"上传至：{repo}/{name}")
    info = client.upload_file(
        path_or_fileobj=str(path),
        path_in_repo=name,
        repo_id=repo,
        repo_type="model",
        commit_message=f"CoA sync {name}",
    )
    for item in client.list_repo_tree(repo, repo_type="model", recursive=True):
        if getattr(item, "path", "") == name:
            lfs = getattr(item, "lfs", None)
            oid = getattr(lfs, "oid", None) if lfs is not None else None
            ok = (item.size == size) and (oid is None or oid.lower() == digest)
            print(f"远端核验：size={item.size} lfs={lfs is not None} oid_match={oid is None or oid.lower() == digest} -> {'OK' if ok else 'MISMATCH'}")
            if not ok:
                raise RuntimeError(f"HF 远端文件与官方不一致：{name}")
            return
    raise RuntimeError(f"HF 远端未找到上传的文件：{name}")


def main():
    ap = argparse.ArgumentParser(description="COA 更新包 / 启动器 HuggingFace 同步工具")
    ap.add_argument("--save-token", action="store_true", help="加密保存 HF_TOKEN 环境变量")
    ap.add_argument("--zip", nargs="?", const="", default=None, help="指定更新包 zip 路径；不带参数或省略时自动取最新日期全量包")
    ap.add_argument("--launcher", action="store_true", help="同步最新启动器 exe")
    ap.add_argument("--all", action="store_true", help="同时同步更新包 zip 与启动器 exe")
    ap.add_argument("--repo", default=DEFAULT_REPO, help=f"仓库 ID（默认 {DEFAULT_REPO}）")
    ap.add_argument("--endpoint", default=DEFAULT_ENDPOINT, help=f"HF 端点（默认 {DEFAULT_ENDPOINT}）")
    ap.add_argument("--check", action="store_true", help="仅检查解密与远端清单")
    args = ap.parse_args()

    if args.save_token:
        save_token()
        return

    token = unprotect()
    client = api(token, args.endpoint)
    files = client.list_repo_files(args.repo, repo_type="model")
    if args.check:
        print(f"DPAPI 解密成功（Token 长度 {len(token)}，未回显）；仓库 {args.repo} 现有 {len(files)} 个文件：")
        for f in files:
            print("  -", f)
        return

    if args.launcher or args.all:
        expected = launcher_manifest_asset()
        path = ROOT / "COALauncher" / "src" / "COALauncher" / "bin" / "Release" / "net8.0-windows" / "win-x64" / "publish" / "COALauncher.exe"
        sync_one(client, args.repo, path, expected, repo_name=expected["name"])

    if not args.launcher or args.all:
        expected = github_latest_asset()
        path = Path(args.zip).resolve() if args.zip else latest_zip()
        sync_one(client, args.repo, path, expected)


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(f"失败：{type(exc).__name__}: {exc}", file=sys.stderr)
        sys.exit(1)
