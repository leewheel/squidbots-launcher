#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""把 addon/CoAAssistant 部署到 COA 客户端 Interface\AddOns（覆盖旧版）。
运行：python -I tools/deploy_addon.py [--client <COA Client 目录>]
"""
import argparse
import os
import shutil

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(os.path.dirname(HERE), "addon", "CoAAssistant")
DEFAULT_CLIENT = r"E:\COA\COA-20261120\COA-PUBLISH-REPACK\Client"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--client", default=DEFAULT_CLIENT)
    ap.add_argument("--addons", default=None, help="直接指定 AddOns 目录")
    args = ap.parse_args()
    addons = args.addons or os.path.join(args.client, "Interface", "AddOns")
    if not os.path.isdir(addons):
        raise SystemExit("AddOns dir not found: " + addons)
    dst = os.path.join(addons, "CoAAssistant")
    if os.path.isdir(dst):
        shutil.rmtree(dst)
    shutil.copytree(SRC, dst)
    print("deployed ->", dst)
    for f in sorted(os.listdir(dst)):
        print("  ", f, os.path.getsize(os.path.join(dst, f)))


if __name__ == "__main__":
    main()
