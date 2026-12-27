# 启动器更新与发版规则（AGENTS.md）

> 本文件是 **squidbots-launcher 仓库的更新规则正本**，由多轮实战教训整理而成。
> 与 `G:\WOW-COA\AGENTS.md` 冲突时，以根目录那份为准；本文件只做"启动器专用"的细化与展开。
>
> 适用范围：`G:\WOW-COA\Launcher\squidbots-launcher\` 下的一切改动、打包、部署、发版，
> 以及启动器内置更新器（`launcher/src/release-update.cjs`）的行为约束。
>
> 最后校准：2026-12-11（版本 1.0.202612102120 发版当天）。

---

## 零、先把两种"更新"分清

这里的"更新"有两个完全不同的东西，混了就会做错事：

| | **A. 启动器自身更新（发版）** | **B. 启动器执行的整合包更新（更新器行为）** |
| :--- | :--- | :--- |
| 对象 | 启动器 exe 本体 | 玩家手里的 Client / Server / 面板 / SQL |
| 触发 | 我打包 → 部署 → 发 GitHub Release | 玩家点「检查更新」，或塞本地 zip |
| 代码 | `launcher/src/**`、`public/**` | `launcher/src/release-update.cjs`、`mpq-inject.cjs` |
| 规则章节 | 第一 ~ 十章 | 第十一章 |
| 产物 | `dist\CoA-Launcher-<版本>.exe` | `CoA-Update-<日期>-full.zip`（另见 `Document\更新包发布流程.md`） |

**更新包（B）的打包发布流程不在本文件**，正本在 `G:\WOW-COA\Document\更新包发布流程.md`
与 skill `coa-update-package`。本文件只在"启动器代码必须配合包结构"的交叉点上做规定。

---

## 一、十条铁律（改任何一行代码前先读）

1. **改了 `launcher/src/**` 或 `launcher/public/**` 不重新打包 exe，等于没修。** 玩家拿到的还是旧 exe。
2. **打包与部署会覆盖已部署的 exe**，动手前先问老大；他说「发布 / 推送 / 推上去」才是发版授权。
3. **打包必须 `NODE_OPTIONS="" npm run dist:obf`**（`stage-app` 要清空 `build` 目录，会被 node 删除守卫拦）。
4. **部署后必须 `sha256sum` 比对**，并三重核对 `build/app/src/*.cjs`、`dist/win-unpacked/resources/app.asar`。
5. **推送一律走 SSH**（`git push git@github.com:leewheel/squidbots-launcher.git main`），本机 git HTTPS 走不通。
6. **发版前先查线上最后一版 tag 是什么**，本地部署过的版本可能从未发过 Release，不要假设"线上 = 本地"。
7. **发版说明只写玩家向、零技术名词**（禁 上游 / 合并 / merge / commit / PR / rev / md5 / SQL / 门禁）。
8. **先上传成功、核完 digest，再删旧 Release 与旧 tag**。线上永远只留最新一份。
9. **发完必须手动 purge jsDelivr**，否则老启动器查不到更新；purge 后要实取 CDN 验证版本号。
10. **收尾必须清临时文件（含 PAT）、停自己拉起的后台、写工作日志**。

---

## 二、改代码阶段的规则

### 2.1 注释与署名（强制）

所有改动都要留痕，头尾成对：

```js
//By leewheel 20261211 这里为什么改、改掉了什么病
//End By leewheel
```

- 注释一律中文；说明"病根"而不是"我改了这行"。
- 复杂逻辑（MPQ 表结构、Electron 安全上下文、更新流程顺序）必须写清**为什么**，下次才不再踩。

### 2.2 面板（PlayerbotsDashboard）三处同源

面板不是只在一个地方：

| 位置 | 作用 |
| :--- | :--- |
| `G:\WOW-COA\Launcher\squidbots-launcher\PlayerbotsDashboard\` | 启动器仓库里的源（随 exe 走 `coa-data` / 打包） |
| `G:\WOW-COA\COA-PUBLISH-REPACK\CoA-Bots\Tools\Dashboard\` | 发布端真正跑的那份 |
| `G:\WOW-COA\Document\update-packages\<日期>\...\CoA-Bots\Tools\Dashboard\` | 当日更新包里的那份 |

**改一处等于没改**：三处 `worldmap.json` 的 sha1 必须一致；改完跑 `python Tempfiles/check_i18n_after_merge.py`，
结论必须全 PASS。语言默认值 `let lang = "zh"`、localStorage 键名含 `-zh` 是红线，不许被打回英文。

### 2.3 自检与单测

```bash
cd launcher
npm test        # node --test "test/*.test.cjs"
```

- 已知例外：`addon-sync.test.cjs` 的「Close the game first」在本机会挂（游戏/客户端在跑），与 UI 改动无关。
- 涉及 MPQ 的改动，至少跑一遍 `mpq-inject` 相关单测（12 项），并做一次"坏档 → 自愈"的实弹闭环。

### 2.4 改 MPQ / 更新器代码的额外要求

- 判"源码 bug"之前，先用**真实的档**跑一遍实际后果，不能只看代码形态就改。
- 改 `mpq-inject.cjs` 的 header/表结构后，必须用真实 66MB / 81MB 档验证：
  `inspectArchive` 的 `needFull` / `headerBroken` / `bloat` 全 `false`，条目数与注入前一致。
- `rebuildTables` 只重建 hash/block 两张表、内容零搬运；`repackArchive` 禁止对大档无条件调用。

---

## 三、打包规则

### 3.1 一条命令

```bash
cd G:/WOW-COA/Launcher/squidbots-launcher/launcher
NODE_OPTIONS="" npm run dist:obf
```

它依次做：拷字体 → 同步 coa-data → 写版本号 → 组装 `build/app`（混淆 17 个脚本）→
electron-builder 打 portable → `prove-launcher.cjs` 自检（隐藏窗口跑首页）→ 写 `launcher-release.json`。

- 耗时约 1 分钟（不含上传）。
- 产物：`dist\CoA-Launcher-<版本>.exe`，约 395 MB。
- **绝不用 `npm run dist`**（那是 NSIS 安装包，不是便携版）。

### 3.2 版本号规则

- 格式 `1.0.yyyymmddHHMM`，由 `scripts/bump-version.cjs` 每次构建自动写入 `package.json`。
- 同一分钟连打会撞号 → 脚本自动顺延一分钟，保证每构建一次号必不同。
- **便携版解压目录 `CoALauncherLite-<版本>` 必须带版本号**：否则新 exe 会复用旧解压内容，
  出现「exe 换了、跑的还是老代码」。这条是实弹教训，别改成固定目录名。
- 需要复现某次构建号时可设 `COA_VERSION_TIME`（ISO 时间字符串）。

### 3.3 打包后的三重核对（缺一不可）

```bash
# ① 源码侧
grep -l headerBroken build/app/src/*.cjs
grep -c 127.0.0.1 build/app/src/dashboard.cjs

# ② 成品 asar 侧（混淆后的真身）
grep -a -c headerBroken dist/win-unpacked/resources/app.asar
grep -a -c bug_211      dist/win-unpacked/resources/app.asar

# ③ 发版清单
cat ../launcher-release.json   # version / asset / size / sha256 / notes
```

混淆后函数名会变，但**字符串与注释性的标记串仍在**，所以用标记串核对是可靠判据。

---

## 四、部署规则

### 4.1 唯一部署目标

```
G:\WOW-COA\COA-PUBLISH-REPACK\CoA启动器.exe      ← 覆盖式，玩家拿到的就是这个
```

- **不是** `COA-PUBLISH-REPACK\Server\`（那里放 worldserver.exe 等编译产物）。
- **不是** 当日更新包 `server\`（同理）。

### 4.2 部署三步

```bash
# ① 确认没在跑（在跑就覆盖不了，也容易读到半截文件）
tasklist | grep -ci "征服艾泽拉斯 单机启动器\|CoA启动器"    # 必须 0

# ② 覆盖 + 比哈希
sha256sum "G:/WOW-COA/COA-PUBLISH-REPACK/CoA启动器.exe"    # 部署前
cp -f dist/CoA-Launcher-<版本>.exe "G:/WOW-COA/COA-PUBLISH-REPACK/CoA启动器.exe"
sha256sum "G:/WOW-COA/COA-PUBLISH-REPACK/CoA启动器.exe"    # 部署后，必须等于清单里的 sha256

# ③ 告知老大可以测了
```

部署完**不要自己去点启动器测界面**——那是老大的活；我只负责把产物放到位并说明测什么。

---

## 五、发版说明规则（最容易翻车的一环）

### 5.1 说明的来源

`scripts/write-launcher-release.cjs` 读 `launcher/dist/release-notes.txt` 写进 `launcher-release.json` 的 `notes`。

### 5.2 🔴 残留坑（实弹）

`dist/release-notes.txt` **不会随版本自动清空**。上一版留下的文案会被原样沿用，
结果玩家看到的更新说明与本次修复毫无关系（2026-12-10：打包沿用了 18:27 那版的"保留服务器参数"文案）。

**改完说明不需要重打 exe**，只重跑清单：

```bash
cd launcher
NODE_OPTIONS="" node scripts/write-launcher-release.cjs
```

### 5.3 写法要求

- **只写玩家向**：说明"修好了什么、你会感觉到什么变化"，不写实现细节、不提文件名、不写版本机制。
- 推荐四段结构：**一句总览 → 修好 A（现象+现在怎样）→ 修好 B → 更新方式**。
- 没修的说「已知问题」，不用 ⚠ 符号（雅黑缺字形）。
- 每条都要能对上真实改动，**不许写"优化了体验"这类空话**。

---

## 六、提交与推送

### 6.1 提交前缀与粒度

| 改动 | 前缀 | 示例 |
| :--- | :--- | :--- |
| 启动器本体 | `Launcher:` | `Launcher: 修面板空白、修更新后卡验证成功、补丁档头部坏了能自愈` |
| 玩家面板 | `PlayerbotsDashboard:` | `PlayerbotsDashboard: 补齐举报面板中文词条、8 个区域名汉化` |

- 一个提交只做一件事。面板汉化与启动器修复**分开提交**，回滚时才好切。
- 提交信息正文写"病根 + 现象"，不要只写"修复 bug"。

### 6.2 🔴 推送通道：只走 SSH

本机 git HTTPS 对 GitHub 是**彻底不通**的，三种失败形态都试过：

| 方式 | 结果 |
| :--- | :--- |
| 带代理（`127.0.0.1:17985`） | `schannel: server closed abruptly (missing close_notify)` |
| 代理 + `http.sslBackend=openssl` | `CONNECT tunnel failed, response 502`（代理只放行 `api.github.com`） |
| 去掉代理直连 | `Connection was reset` |

但 `curl` 直连 `api.github.com` 是 200、`ssh -T git@github.com` 正常 —— 所以：

```bash
git push git@github.com:leewheel/squidbots-launcher.git main
```

不要用 `-u` 改 tracking（远端仍保持 https，只是推送时显式给 SSH 地址）。

### 6.3 推完必须核

```bash
git fetch git@github.com:leewheel/squidbots-launcher.git main -q
git rev-list --left-right --count FETCH_HEAD...HEAD    # 必须是 0	0
```

---

## 七、Release 发版

### 7.1 发版前必查（防"假设线上=本地"）

```bash
PAT=<从 git credential-manager 取>
curl -H "Authorization: Bearer $PAT" https://api.github.com/repos/leewheel/squidbots-launcher/releases
```

看清线上最后一版是哪个 tag。实弹：本地部署过 `1.0.202612101950`，但线上最后发布的是 `1.0.202612101708`
—— 1950 那次只部署了、从未发版。跳过这一步就会把"从哪一版升上来"讲错。

### 7.2 标准五步

```bash
# ① 建草稿（tag 命名必须 COA-LAUNCHER-<版本>，body 用 launcher-release.json 的 notes）
POST /repos/leewheel/squidbots-launcher/releases   {tag_name, target_commitish:main, draft:true}

# ② 上传资产（395 MB，实测约 10 分钟）
env -u HTTPS_PROXY -u HTTP_PROXY -u https_proxy -u http_proxy \
  curl -sS --max-time 900 -X POST \
  "https://uploads.github.com/repos/leewheel/squidbots-launcher/releases/<id>/assets?name=CoA-Launcher-<版本>.exe" \
  -H "Authorization: Bearer $PAT" -H "Content-Type: application/octet-stream" \
  --data-binary @dist/CoA-Launcher-<版本>.exe

# ③ 核 digest（不核不发布）
GET /releases/<id>/assets   →  assets[].digest == "sha256:<本地 sha256>"

# ④ 发布
PATCH /releases/<id>   {"draft": false}

# ⑤ 删旧（只留最新）
NODE_OPTIONS="" GITHUB_TOKEN=$PAT node scripts/prune-releases.cjs   # 或手动 DELETE release + tag
```

### 7.3 上传参数铁律

- 必须 `--data-binary @文件`（自动带 Content-Length）；不要用流式/分块库。
  `requests` 流式会留 `state=starter` 的僵尸资产；`urllib` 大文件每 8KB 发 SSL 包会被 RST。
- 必须 `env -u HTTPS_PROXY …`：代理会让上传失败或极慢。
- 上传 395 MB 属正常量级，**不要因为慢就中断重传**，重传会多出一个资产。

### 7.4 删旧的两条纪律

- **先确认新资产 `state: uploaded` 且 digest 一致**，再删旧的；顺序反了玩家就无包可下。
- Release 与 tag **都要删**（只删 Release 会留下一堆空 tag 污染 list）：

```bash
DELETE /repos/leewheel/squidbots-launcher/releases/<旧id>            # 204
DELETE /repos/leewheel/squidbots-launcher/git/refs/tags/<旧tag>       # 204
```

---

## 八、jsDelivr 缓存

启动器查更新读的是 `cdn.jsdelivr.net/gh/leewheel/squidbots-launcher@main/launcher-release.json`。
不 purge 的话老玩家查不到新版。

```bash
# ① 刷新
curl "https://purge.jsdelivr.net/gh/leewheel/squidbots-launcher@main/launcher-release.json"
#    → {"status":"finished", ...}

# ② 实取验证（不能只看 purge 返回）
curl "https://cdn.jsdelivr.net/gh/leewheel/squidbots-launcher@main/launcher-release.json"
#    → version 必须是刚发的版本，asset / sha256 与本地一致
```

---

## 九、发版收尾清单（逐条打勾，缺一条不算完）

- [ ] `launcher-release.json` 的 `version / asset / size / sha256` 与本地 exe 一致
- [ ] Release 是 `draft: false`，资产 `state: uploaded`，digest 一致
- [ ] 线上只剩这一版 Release，旧 tag 已删
- [ ] jsDelivr 实取返回新版本号
- [ ] `COA-PUBLISH-REPACK\CoA启动器.exe` 的 sha256 == Release 资产的 sha256
- [ ] 仓库工作区干净（`git status --porcelain` 无输出），远端 `0 0`
- [ ] 临时文件已删：**尤其是 `_gh_pat.txt` 这类 PAT 文件**
- [ ] 没有自己拉起的后台进程/端口残留
- [ ] 已把"改了哪些文件、为什么、怎么验"写进 `.workbuddy/memory/YYYY-MM-DD.md`

---

## 十、常见故障与判据（都真实发生过）

| 现象 | 病根 | 判据 / 修法 |
| :--- | :--- | :--- |
| 机器人面板一片空白 | Electron 44（Chromium 138）在 `conquest://` 这个 secure 上下文里对 `localhost` 做了额外处理，取不到页面；面板 python 服务只绑 IPv4 | iframe 一律 `http://127.0.0.1:<port>/`；对照实验：同条件 `127.0.0.1` 能渲染、`localhost` 空白 |
| 玩家卡在「验证成功」进不去 | ① 补丁档 header 的 `HiBlockTablePos64` 越界（旧版启动器重建档时带过来的）；② 客户端 `Cache\WDB` 没清 | `inspectArchive.headerBroken`；修法是 `rebuildTables` 只重建两表 + 更新后清 Cache |
| exe 换了、跑的仍是老代码 | 便携版解压目录名固定 | `portable.unpackDirName` 必须含版本号 |
| 包里有 DBC，玩家档里没有 | hash 表只有 256 槽 / block 表无空项 | `injectMany` 的 `allowCreate` + 扩表；扩表前必须过"名单认领覆盖度"安全门 |
| 更新说明与本次修复对不上 | `dist/release-notes.txt` 是上一版残留 | 重写后只跑 `write-launcher-release.cjs`，不重打 exe |
| `git push` 报 schannel / 502 / reset | HTTPS 通道不通 | 改 SSH 推送（见 6.2） |
| 线上最后一版比本地旧 | 部署了但没发版 | 发版前先查 releases（见 7.1） |
| `npm test` 的 addon-sync 挂 | 游戏/客户端在跑，安全保护按设计拦下 | 不是回归，别为此改代码 |

---

## 十一、启动器「执行更新」时的行为规则（`release-update.cjs`）

这一章是**启动器更新"别人的东西"**时必须遵守的口径，改更新器代码前逐条确认没破坏。

### 11.1 核心口径：先核验，不同才动

> 老大原话：「先对文件做核验，MPQ 里面和要注入的分析，**不同的再注入，相同的不去替换**」。

- DBC 注入走 `injectMany` 的逐条 `readBlockPlain` + `sameContent` 比对；相同则不动表，标 `unchanged`。
- 这条是"更新卡死"的真正解法：以前无条件重压，大档十几分钟；现在 3149 条全同 → 5.3 秒完成。

### 11.2 包结构硬约束

- **永久禁止在包里出现任何整档 `*.mpq`**（`client/data/mpq/` 下只能有 `<档名>/` 目录形式的条目补丁，
  打包后必须断言 zip 里 `*.mpq` 零命中）。
- DBC 条目放在 `client/data/mpq/patch-ZZN.mpq/DBFilesClient/*.dbc`（目录形式），
  由更新器逐条注入玩家本地档——**玩家侧永远不该出现松散 DBC**，这是设计如此，不是缺陷。
- 地图贴图放 `client/data/mpq/patch-ZZM.mpq/interface/worldmap/*.blp`。

### 11.3 DBC 双落地（少一半等于没更新）

`applyDbcTree` 同时做两件事：

1. **客户端**：注入 `Client\Data\<补丁档>`；
2. **服务端**：**平铺**到 `<DataDir\>\dbc\<表名>.dbc`（服务端不递归子目录，
   曾经拷成 `dbc\patch-ZZN.mpq\Spell.dbc`，玩家服务端一张都读不到）。

任一侧失败 → `throw`，**更新中止**，不许只记警告放过。

### 11.4 顺序与收尾

1. 备份被覆盖文件 → 2. 覆盖/注入 → 3. SQL 导入 → 4. `dbcheck` 数据表核对 →
5. `configs.patch.json` **逐键**写参数（不是整份覆盖配置；缺参数会导致服务端起不来，必须中止）→
6. 逐文件大小核对 + 世界服 exe md5 核对 → 7. 成功才清备份，失败留 `.coa-removed-addons` 供恢复 →
8. **清客户端 `Cache`**（bug_211，不清玩家会卡登录）。

### 11.5 断点与增量

- 每装完一个包就记账；中途失败重开只补剩下的。
- 累积包只下最后一个（SQL 与包要按数字排序应用）。
- 启动器自更新走 `<root>\LauncherUpdate\Update.exe`，替换 exe 的唯一入口，不许自己写替换逻辑。

---

## 十二、禁止事项

- ❌ 改完 `src/**` / `public/**` 不重新打包就宣布修好。
- ❌ 用 `npm run dist`（NSIS）冒充便携版发布。
- ❌ 部署前不查进程是否在跑、部署后不比 sha256。
- ❌ 发版说明沿用上一版文案，或写技术名词/文件名。
- ❌ 资产 digest 没核就 `draft:false`，或先删旧再传新。
- ❌ 发完不 purge jsDelivr。
- ❌ 把 PAT 留在 `Tempfiles/` 或写进任何被 git 跟踪的文件。
- ❌ 在包里塞整档 MPQ，或让玩家侧出现松散 DBC。
- ❌ 更新器里"注入失败只记警告继续走"。
- ❌ 自己点启动器做界面验证代替老大（我把产物放到位、说清测什么即可）。

---

## 十三、标准发版流程（照抄即可）

```bash
# ── 0. 改完代码、自检
cd G:/WOW-COA/Launcher/squidbots-launcher/launcher
npm test

# ── 1. 打包
NODE_OPTIONS="" npm run dist:obf
# 产物 dist/CoA-Launcher-<版本>.exe；记下 sha256

# ── 2. 三重核对
grep -l <修复标记> build/app/src/*.cjs
grep -a -c <修复标记> dist/win-unpacked/resources/app.asar

# ── 3. 写/改发版说明（玩家向）
#    编辑 launcher/dist/release-notes.txt
NODE_OPTIONS="" node scripts/write-launcher-release.cjs

# ── 4. 部署到发布端
cp -f dist/CoA-Launcher-<版本>.exe "G:/WOW-COA/COA-PUBLISH-REPACK/CoA启动器.exe"
sha256sum "G:/WOW-COA/COA-PUBLISH-REPACK/CoA启动器.exe"

# ── 5. 提交与推送（SSH）
cd ..
git add -A && git commit -m "Launcher: <病根+现象>"
git push git@github.com:leewheel/squidbots-launcher.git main

# ── 6. Release：草稿 → 上传 → 核 digest → 发布 → 删旧 tag
#    （PAT 从 git credential-manager get 取，用完立即删）

# ── 7. purge jsDelivr + 实取验证版本号

# ── 8. 收尾：删临时/PAT、查后台、写日志
```
