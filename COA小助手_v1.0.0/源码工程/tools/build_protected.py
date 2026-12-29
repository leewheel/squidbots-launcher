#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""build_protected.py —— 将核心 Python 模块编译为原生 .pyd（Cython + MSVC）。

保护策略（分发成品中不包含任何业务 Python 源码/字节码）：
  - engine/coa_engine.py → _protected/coa_engine.cp38-win_amd64.pyd
  - gui/coa_qt.py        → _protected/coa_qt.cp38-win_amd64.pyd
  - 关闭 docstring、内嵌签名与代码注释；
  - 源码复制到临时目录后以相对文件名编译，.pyd 中不写入工程绝对路径；
  - 生成的 .c/.obj/.lib/.exp 等中间文件全部留在临时目录，编译结束即删除；
  - MSVC /O2 /GL + /LTCG 全程序优化。

运行：python -I tools/build_protected.py
"""
import os
import shutil
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD_DIR = os.path.dirname(HERE)
PROTECTED_DIR = os.path.join(BUILD_DIR, "_protected")
TARGETS = [
    ("coa_engine", os.path.join(BUILD_DIR, "engine", "coa_engine.py")),
    ("coa_qt", os.path.join(BUILD_DIR, "gui", "coa_qt.py")),
]


def main():
    for name, src in TARGETS:
        if not os.path.isfile(src):
            print("missing source:", src)
            return 2
    try:
        from setuptools import Extension, setup
        from Cython.Build import cythonize
        from Cython.Compiler import Options
    except Exception as e:
        print("Cython/setuptools missing:", repr(e))
        return 3

    shutil.rmtree(PROTECTED_DIR, ignore_errors=True)
    os.makedirs(PROTECTED_DIR, exist_ok=True)
    tmp = tempfile.mkdtemp(prefix="prot_build_")
    src_dir = os.path.join(tmp, "src")
    c_dir = os.path.join(tmp, "c")
    obj_dir = os.path.join(tmp, "obj")
    os.makedirs(src_dir)
    os.makedirs(c_dir)
    os.makedirs(obj_dir)
    old_cwd = os.getcwd()
    try:
        exts = []
        for name, src in TARGETS:
            fn = name + ".py"
            shutil.copyfile(src, os.path.join(src_dir, fn))
            exts.append(Extension(
                name, [fn],
                extra_compile_args=["/O2", "/GL", "/DNDEBUG", "/utf-8"],
                extra_link_args=["/LTCG", "/OPT:REF", "/OPT:ICF"],
            ))
        Options.docstrings = False
        os.chdir(src_dir)
        mods = cythonize(
            exts,
            build_dir=c_dir,
            compiler_directives={
                "language_level": "3",
                "emit_code_comments": False,
                "embedsignature": False,
                "linetrace": False,
                "binding": False,
            },
            force=True,
        )
        setup(
            name="protected",
            ext_modules=mods,
            script_args=["build_ext", "--build-lib", PROTECTED_DIR, "--build-temp", obj_dir],
        )
    finally:
        os.chdir(old_cwd)
        shutil.rmtree(tmp, ignore_errors=True)

    pyds = sorted(f for f in os.listdir(PROTECTED_DIR) if f.endswith(".pyd"))
    if len(pyds) != len(TARGETS):
        print("unexpected outputs:", pyds)
        return 4
    for f in pyds:
        p = os.path.join(PROTECTED_DIR, f)
        print("PROTECTED:", p, os.path.getsize(p), "bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
