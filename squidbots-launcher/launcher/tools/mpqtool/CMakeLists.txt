# ===========================================================================
# mpqtool 构建配置
#
# StormLib 作为外部静态库链接进来：源码目录与 .lib 路径由命令行传入，
# 这样 CI 或本机换目录都不用改脚本。
#
#   cmake -S tools/mpqtool -B Tempfiles/mpqtool-build ^
#         -G "Visual Studio 18 2026" -A x64 ^
#         -DSTORMLIB_SOURCE_DIR=G:/WoWTools/StormLib ^
#         -DSTORMLIB_LIB=G:/WOW-COA/Tempfiles/stormlib-build/Release/StormLib.lib
#   cmake --build Tempfiles/mpqtool-build --config Release
#
# By leewheel 20261212
# End By leewheel
# ===========================================================================

cmake_minimum_required(VERSION 3.25)
project(mpqtool LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# 和 StormLib 保持一致的静态 CRT，产出物不依赖 VC 运行库
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded")

if(NOT STORMLIB_SOURCE_DIR)
    message(FATAL_ERROR "必须传入 -DSTORMLIB_SOURCE_DIR=<StormLib 源码目录>")
endif()
if(NOT STORMLIB_LIB)
    message(FATAL_ERROR "必须传入 -DSTORMLIB_LIB=<StormLib.lib 全路径>")
endif()

add_executable(mpqtool mpqtool.cpp)

# 源码里有中文注释，按 UTF-8 读，避免 936 代码页的 C4819
if(MSVC)
    target_compile_options(mpqtool PRIVATE /utf-8 /W3)
endif()

target_include_directories(mpqtool PRIVATE "${STORMLIB_SOURCE_DIR}/src")

# StormLib.h 里有 MSVC 的自动链接：#pragma comment(lib, "StormLibRAS.lib")。
# 我们是直接给 .lib 全路径，不经过它的 CMake target，所以必须手动关掉自动链接，
# 否则链接器会去找一个根本不存在的 StormLibRAS.lib。
target_compile_definitions(mpqtool PRIVATE __STORMLIB_NO_STATIC_LINK__)

target_link_libraries(mpqtool PRIVATE "${STORMLIB_LIB}")

# StormLib 的 FileStream.cpp 用了 wininet（HTTP 流），链接器要能找到它
if(WIN32)
    target_link_libraries(mpqtool PRIVATE shlwapi winmm wininet)
endif()
