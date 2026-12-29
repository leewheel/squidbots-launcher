# COA小助手（Conquest of Azeroth 技能循环助手）

面向 **Conquest of Azeroth（COA，Ascension 3.3.5 客户端）** 的桌面技能循环助手：
客户端插件只读采集 `CoAGameParams`（Lua 表），桌面端通过内存只读扫描 + 条件 DSL 求值，向游戏窗口发送真实按键；
不注入 DLL、不修改游戏内存、不读取账号凭据。当前版本 **1.0.0**。

- 插件：`addon/CoAAssistant/` → 部署到 `COA-.../Client/Interface/AddOns/CoAAssistant/`
- 桌面端：`gui/coa_qt.py`（PySide6 深色界面；默认打包启用 Cython 保护）
- 引擎：`engine/coa_engine.py`
- 成品：`dist/COA小助手/COA小助手.exe`（onedir，保持 `_internal/` 同目录）
- 交付/接交文档：`DELIVERY.md`（含共享循环服务端接口约定、防护说明与作者需实现事项）
- 数据：`data/rotations_coa/`（70 个内置脚本，显示在共享循环区）、`data/my_cycles/`（我的循环，含共享添加副本）、`data/shared_cycles/`（服务器共享缓存）、`data/shared_added.json`（“已添加”记录）、`data/keyset_coa.json`、`data/spell_names_coa.json`

## v1.0.0 更新

### 1. 标题与版本
- 窗口/关于/帮助/插件标题统一为 **COA小助手**，不再带“COA 适配版”；版本 `1.0.0`（`APP_VERSION`、TOC、插件、exe 版本资源）。

### 2. 表达式优先级
- **且(& / &&) 高于 或(| / ||)**；`A|B&C` = `A|(B&C)`；
- **C 且（A 或 B）写 `C&(A|B)`**（或 `C&&(A||B)`），必须用英文括号；
- 步骤编辑弹窗、复合表达式弹窗与使用帮助均加了提示。

### 3. 步骤编辑弹窗深色标题栏
- `StepEditDialog` / `ExprPickerDialog` / 复合表达式弹窗补 `apply_dark_title()`，修复标题栏白底。

### 4. 底部仅保留共享循环区
- 移除“当前循环步骤”页签和步骤表；步骤查看/勾选/中文条件在「键位设置」「编辑循环」中完成；
- 下方共享循环区列：`来源 / 循环名称 / 循环说明 / 作者 / 更新时间 / 状态`，含内置脚本与服务器共享循环。

### 5. 内置脚本移入共享循环区（可使用、可编辑）
- `data/rotations_coa/` 的 70 个循环作为内置脚本显示在下方共享循环区：可直接启用/设置键位/勾选步骤；
- 点「编辑」修改后保存为“我的循环”，不修改内置文件；旧版 `my_cycles` 中与内置完全一致的副本不再重复显示。

### 6. 共享循环改为服务器模式
- 共享循环统一保存在服务器；移除本地 `.coashare`“导入共享包”；
- 选项设置新增「共享服务器」（地址 / 令牌 / 测试连接）；
- 「发布到服务器…」：把“我的循环”发布到服务器，可选 **公开源码**（其他玩家可编辑）或 **不公开源码**（加密上传，其他玩家只能使用，不能编辑/复制/导出）；
- 客户端按 `class_token` 拉取列表/内容并增量更新本地缓存；公开源码循环编辑后另存为我的循环；私有循环本地缓存为加密 `.coacyc`；
- 服务端接口协议（`/api/v1/health`、`/api/v1/cycles`、`/api/v1/cycles/<id>`）与 COA 作者需实现的事项见 `DELIVERY.md` 第 3 节。
- **双击共享循环**：弹窗显示「循环简介」（来源/作者/更新时间/源码状态/循环说明 + 步骤概览）并提示“是否添加该循环到「我的循环」？”；添加过的循环在「状态」列显示 **● 已添加**，再次双击不会重复添加；共享循环区新增「添加循环」按钮；
  - 内置脚本 / 公开源码：添加为明文 `.INI` 可编辑副本（自动加 `-我的` 后缀）；
  - 未公开源码：添加为 `COAS1` 加密只读副本 `.coacyc`（可启用/设置键位/勾选步骤，不可编辑/复制/导出/发布，删除只移除本地副本）；
  - 在「我的循环」删除副本后，“● 已添加”标识自动清除；通过「编辑/复制」另存的内置/公开循环同样记为已添加。

### 7. 私有循环与成品保护
- 私有循环：zlib + SHAKE-256 流加密 + HMAC-SHA256 + 随机 salt/nonce，本地缓存/上传/添加的只读副本均为密文；`COAS1` 封包校验防篡改；`shared_added.json` 只存元数据；
- 成品：`tools/build_exe.py` **默认启用 Cython 保护**（`coa_engine`/`coa_qt` 编译为 `.pyd`，无业务 `.py`/`.pyc`，关闭 docstring，MSVC `/O2 /GL /LTCG`）；开发可用 `--no-protect`；
- 详述与边界见 `DELIVERY.md` 第 5 节。

### 8. 测试与构建
```powershell
cd E:\COA\tools\coa_assistant
python -I tools\build_exe.py          # 默认保护；--no-protect 仅开发调试
python -I E:\COA\tools\verify_patches.py --no-db
# 离线测试：逐个运行 tests\test_*.py（QT_QPA_PLATFORM=offscreen）
```

## 使用说明（摘要）

1. 「选项设置」确认客户端目录 → 点「部署插件」把 `CoAAssistant` 部署到 `客户端\Interface\AddOns\CoAAssistant`；
2. 进入游戏登录角色，聊天框 `/reload`（插件自动读取状态、建宏、绑定安全键位）；
3. 打开 `COA小助手.exe` →「参数监控」点「连接 / 探针」→「循环管理」选职业/循环 →「启用循环」→ F9 启动/停止（F8 单发，F10 暂停，F11 中止）；
4. 共享循环：在「选项设置 → 共享服务器」填写 COA 作者提供的服务器地址 → 共享循环区刷新；双击共享循环可查看简介并添加到「我的循环」（已添加的显示 ● 已添加）；发布/编辑见上文。

### 数据生成

`python -I tools/build_coa_data.py` 从 `tools/source/spells_data.json.gz`（COA 服务端表导出）与 COA 客户端 `Spell.dbc`/`SkillLineAbility.dbc` 生成：
`data/classes_coa.json`、`data/keyset_coa.json`、`data/spell_names_coa.json`、`data/rotations_coa/<职业>/*.INI`、`addon/CoAAssistant/CoAKeyData.lua`、`addon/CoAAssistant/CoASpellID.lua`。
生成器按服务端 `.rotation` 的 `Allowed()` 与 `MaxPlayerLevel`（当前 60）过滤主动可学 rank，并应用自身 buff 互斥保护。

### 目录结构

```
coa_assistant/
├─ engine/coa_engine.py         # 引擎：GameParams/条件求值/发键/键位同步/共享客户端/封包
├─ gui/coa_qt.py                # PySide6 桌面端
├─ addon/CoAAssistant/          # 客户端采样与键位插件
├─ data/                        # 内置脚本、我的循环、共享缓存、键位与技能名数据
├─ tools/                       # 数据生成、部署、保护编译、打包、版本信息
├─ tests/                       # 离线测试
├─ DELIVERY.md                  # 交付与交接文档
└─ dist/COA小助手/              # 打包成品（exe + _internal + 使用说明.txt + 交付文档.md）
```
