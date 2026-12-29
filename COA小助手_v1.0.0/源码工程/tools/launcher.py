#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""launcher.py —— 打包入口（极薄，不含业务逻辑）。

业务逻辑已由 tools/build_protected.py 编译到原生扩展
coa_qt / coa_engine（分发时只有 .pyd，无 Python 源码/字节码）。
本文件只显式声明依赖，供 PyInstaller 静态分析收集 Qt 与标准库。
"""
import sys

# 标准库依赖（Cython 编译后的扩展内部 import 无法被 PyInstaller 静态发现）
import argparse  # noqa: F401
import base64  # noqa: F401
import copy  # noqa: F401
import ctypes  # noqa: F401
import ctypes.wintypes  # noqa: F401
import hashlib  # noqa: F401
import hmac  # noqa: F401
import json  # noqa: F401
import os  # noqa: F401
import queue  # noqa: F401
import re  # noqa: F401
import secrets  # noqa: F401
import shutil  # noqa: F401
import struct  # noqa: F401
import subprocess  # noqa: F401
import threading  # noqa: F401
import time  # noqa: F401
import traceback  # noqa: F401
import urllib.error  # noqa: F401
import urllib.parse  # noqa: F401
import urllib.request  # noqa: F401
import zlib  # noqa: F401

# Qt 依赖（触发 PyInstaller 的 PySide6 hooks 收集 Qt DLL / 插件）
from PySide6 import QtCore, QtGui, QtSvg, QtWidgets  # noqa: F401

import coa_engine  # noqa: F401
import coa_qt


if __name__ == "__main__":
    sys.exit(coa_qt.main())
