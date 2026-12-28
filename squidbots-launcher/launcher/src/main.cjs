'use strict';
// CoA Launcher Lite, main process: the game (install, update, addons, play) and a local server
// (repack + bot package: services, updates, backups, upgrades). No account, no store, no web API:
// every download is a signed static file.
const { app, BrowserWindow, ipcMain, dialog, shell, protocol, net, session, clipboard, Tray, Menu, Notification, nativeImage, screen } = require('electron');
const path = require('node:path');
const os = require('node:os');
const fs = require('node:fs/promises');
const netSocket = require('node:net');
const { pathToFileURL } = require('node:url');
const { loadConfig } = require('./config.cjs');
const { readSettings, writeSettings } = require('./settings.cjs');
const { ClientUpdater } = require('./client-updater.cjs');
const { AddonManager } = require('./addons.cjs');
const { requireGameClosed, configureRealmlist, realmlistStatus, launch } = require('./game.cjs');
const { ServerControl, portOpen, normalizeServerRoot, serverDirIn } = require('./server-control.cjs');
const dirIntegrity = require('./dir-integrity.cjs');
//By leewheel 2026-11-05 启动时的目录布局检查（中文路径 / Client、Server 缺失或空目录）
const { checkLayout } = require('./layout-check.cjs');
//End By leewheel
const { ServerConfig } = require('./server-config.cjs');
const { ServerBackup } = require('./server-backup.cjs');
const { ServerUpgrade, inspect: inspectRepack, suggestFolder } = require('./server-upgrade.cjs');
const { BotsPackage } = require('./bots.cjs');
const assembler = require('./assembler.cjs');
const { peekUpdates } = require('./updates.cjs');
const fs_exists = folder => require('node:fs').existsSync(folder);
const { runChecks, summary } = require('./verify.cjs');
const { FIXES, playerbotsConfVersion } = require('./repack-checks.cjs');
const { Dashboard } = require('./dashboard.cjs');
const network = require('./network.cjs');
const repackImport = require('./repack-import.cjs');
const { cleanFeed } = require('./feed.cjs');
const repackUpdate = require('./repack-update.cjs');
const addonSync = require('./addon-sync.cjs');
const manastormClient = require('./manastorm-client.cjs');
const components = require('./components.cjs');
const sqlConsole = require('./sql-console.cjs');
const realmCards = require('./realm-cards.cjs');
const botAchievements = require('./bot-achievements.cjs');
const tweaks = require('./repack-tweaks.cjs');
const live = require('./live.cjs');
//By leewheel 2026年11月9日 省电模式：国度无人 10 分钟后让机器人休眠（开关挂在 Settings\repack.json 与各国的 realm.json）
const eco = require('./eco.cjs');
const modules = require('./modules.cjs');
const realms = require('./realms.cjs');
//By leewheel 2026年11月19日 国度级维护（备份 / 恢复 / 重置世界）：只碰这个国度自己的角色库与机器人库，世界库共用不动
const realmMaintenance = require('./realm-maintenance.cjs');
//By leewheel 2026年12月7日 角色转服：把某账号在【一个国度】的角色搬到【另一个国度】。
//  只搬角色个人数据（角色本体/金币/装备/背包仓库/任务/成就/天赋/宠物/邮件/COA 各系统进度），
//  【绝不搬公会、好友、组队、私人频道、竞技场队伍等社交关系】——由表清单天然保证。
//  执行时要求源/目标国度都停止（世界服正加载角色时改库会把数据弄坏）。
const realmTransfer = require('./realm-transfer.cjs');
//By leewheel 2026年11月16日 「By Me Some Token」打赏弹窗的二维码：现场生成，不读任何图片文件
const payment = require('./payment.cjs');
//End By leewheel
const { mysqlLender } = require('./mysql-lender.cjs');
const { fixManage } = require('./manage-fix.cjs');
//By leewheel 2026-11-03 服务端/客户端更新 + 首次运行目录整形
const releaseUpdate = require('./release-update.cjs');
//By leewheel 2026年11月8日 基线：整合包“已包含到哪个版本”的记录，替代旧的“猜 exe 时间”
const releaseBaseline = require('./release-baseline.cjs');
//By leewheel 2026年11月6日 BUG 反馈：格式对齐参考启动器（product 必须是 COA）
const bugReport = require('./bug-report.cjs');
//By leewheel 2026年11月6日 启动器自替换：老版启动器只会把 client\ 铺到 Client\，从那里把新 exe 装到根目录
const launcherSwap = require('./launcher-swap.cjs');
//By leewheel 2026年11月6日 数据库导入日志（逐条 OK/FAIL，多个更新包追加在同一个文件里）
const sqlLog = require('./sql-log.cjs');
//By leewheel 2026年12月2日 引入上游 0.5.3：网络异常状态保护（代理/杀软回 0、600、999 时不再弹错误框、请求不再卡死）
const netGuard = require('./net-guard.cjs');
//By leewheel 2026年12月2日 引入上游 0.5.3：更新备份清理（每份约 15 GB，堆几份就把硬盘撑满 → 更新报 code 17 失败）
const updateBackups = require('./update-backups.cjs');
//By leewheel 2026年11月8日 更新阶段名（玩家看得懂的中文）+ 阶段内进度区间。
// 根因记录：applyUpdate 的 onLine 原来把 phase 写死成 'apply'，每输出一行日志
// （例如“注入 patch-ZZN.mpq ← ……”）就把“注入客户端补丁档 / 导入数据库”的指示灯抢回去，
// 于是玩家看到的永远是“停止服务器（保存角色）”那盏灯亮着、进度条对不上。
// 现在 onPhase 只由真正的阶段切换调用，日志行沿用当前阶段；阶段内按真实条数推进百分比。
const RELEASE_PHASE_LABEL = {
  download: '下载更新包',
  extract: '解压更新包',
  apply: '停止服务器（保存角色）',
  server: '写入服务端文件',
  configs: '覆盖配置',
  client: '写入客户端文件',
  runtime: '分发机器人面板（Runtime / CoA-Bots）',
  'mpq-entries': '注入客户端补丁档',
  dbc: '处理 DBC',
  sql: '导入数据库',
  //By leewheel 2026年11月9日 导完库按包里的表清单核一遍（老大要求：要能说清“更新失败到底缺了什么”）
  dbcheck: '核对数据表',
  launcher: '更新启动器',
  'config-patch': '写入新配置参数',
  //By leewheel 2026年11月8日 收尾核对：文件是否真的换成包里的了（大小 + exe 的 md5）
  verify: '核对文件落地',
  next: '当前补丁完成，继续下一个',
  done: '更新完成',
};
// 阶段内进度区间（与界面 RELEASE_STEPS 的权重保持一致）
const RELEASE_PHASE_SPAN = {
  'mpq-entries': [66, 80],
  sql: [86, 96],
};
const spanPct = (phase, done, total) => {
  const span = RELEASE_PHASE_SPAN[phase];
  if (!span || !total || done <= 0) return null;
  return Math.min(span[1], span[0] + Math.round((span[1] - span[0]) * (done / total)));
};
const { normalizeLayout, readMarker: readLayoutMarker, isNormalized: isLayoutNormalized } = require('./layout-fix.cjs');
//By leewheel 2026年11月4日 配置文件随整合包放在 Server\configs，启动时没有就生成默认；目录一律相对启动器所在目录
const portableConfig = require('./portable-config.cjs');
const { portableDir, ensureConfigFile, settingsFileOf, migrateSettings } = portableConfig;
let releaseBusy = false;
//By leewheel 2026-11-05 整条补丁队列期间一直占用，防止队列中途被"开始更新"再插一个补丁进来
let releaseQueueBusy = false;
//End By leewheel
let releaseAbort = null;
//By leewheel 2026年11月5日 更新状态必须由主进程记住：界面关掉再打开时靠它判断“是不是正在更新/已经更新完”，
// 否则重开界面还能再点一次“开始更新”，重复下载甚至重复归档（老大明确说这绝对不行）。
const releaseState = { busy: false, version: '', phase: '', message: '', pct: 0, done: false, error: '', result: null, at: '' };

//By leewheel 2026年11月5日 SQL 待办（数据库没起来时先记下来，之后自动补导）
function pendingSqlFile(root) { return path.join(root, '.coa-launcher', 'pending-sql.json'); }
async function savePendingSql(root, sqlRoot, version) {
  try {
    await fs.mkdir(path.join(root, '.coa-launcher'), { recursive: true });
    await fs.writeFile(pendingSqlFile(root), JSON.stringify({ sqlRoot, version, at: new Date().toISOString() }, null, 2), 'utf8');
  } catch { /* 记不下来也不能影响更新本身 */ }
}
async function clearPendingSql(root) {
  try { await fs.rm(pendingSqlFile(root), { force: true }); } catch { /* 忽略 */ }
}
async function retryPendingSql() {
  const root = launcherRootFolder();
  //By leewheel 2026年11月11日 补导 SQL 也要用同一个服务端目录判定，否则给错目录就整库导不进去
  const serverRoot = serverDirIn(root);
  let pending = null;
  try { pending = JSON.parse(await fs.readFile(pendingSqlFile(root), 'utf8')); } catch { return null; }
  if (!pending?.sqlRoot || !fs_exists(pending.sqlRoot)) { await clearPendingSql(root); return null; }
  const conns = releaseUpdate.readDbConfig(serverRoot);
  try { const control = serverControl(); if (control) await control.start('mysql'); } catch { /* 起不来就再等下次 */ }
  try {
    const pendingRun = { startedAt: Date.now(), ok: 0, failed: 0 };
    const done = await releaseUpdate.importSqlTree(serverRoot, pending.sqlRoot, {
      conns, waitMs: 45000,
      onLine: line => send('repack:notice', { key: 'sql.pending', text: String(line).slice(0, 200) }),
      //By leewheel 2026年11月6日 补导也走“清单 + 逐条日志”，和更新时同一个 sql-import.log
      onPlan: plan => {
        pendingRun.total = plan.length;
        Object.assign(pendingRun, sqlLog.startRun(root, { version: pending.version || '', origin: '启动时补导', files: plan }));
      },
      onFileStart: file => send('repack:notice', { key: 'sql.pendingFile', text: `正在补导 ${file.index}/${file.total}：${file.label}` }),
      onFileDone: file => {
        if (file.ok) pendingRun.ok++; else pendingRun.failed++;
        sqlLog.recordFile(root, file);
      },
    });
    if (pendingRun.total) sqlLog.finishRun(root, pendingRun, { failed: done.failures || [] });
    //By leewheel 2026年11月6日 补导也可能有个别脚本失败：有失败就**保留待办**（别当成功清掉），并每轮提示
    const stillFailing = done.failures || [];
    if (stillFailing.length) {
      send('repack:notice', { key: 'sql.pendingPartial', text: `还有 ${stillFailing.length} 个数据脚本没导成功，下次启动继续补导` });
      return done;
    }
    await clearPendingSql(root);
    send('repack:notice', { key: 'sql.pendingDone', text: `待办的数据库脚本已补导（${done.length} 个）` });
    return done;
  } catch (error) {
    send('repack:notice', { key: 'sql.pendingWait', text: `数据库脚本仍待补导：${error.message}` });
    return null;
  }
}
// The repack's own updates (squidbots-updates releases): the signed list, the run in progress, its last result.
const update = { manifest: null, error: null, busy: false, phase: null, last: null };
let feed = null;
// Who is online on the community server: Discord's public widget (only when the server owner enabled it).
async function discordWidget(id) {
  try {
    const response = await net.fetch(`https://discord.com/api/guilds/${id}/widget.json`, { signal: AbortSignal.timeout(10000) });
    if (!response.ok) return null;
    const data = await response.json();
    const name = value => String(value ?? '').slice(0, 40);
    return {
      name: name(data.name), online: Number(data.presence_count) || 0,
      invite: /^https:\/\/discord\.com\/invite\/[\w-]+$/.test(data.instant_invite || '') ? data.instant_invite : '',
      members: (Array.isArray(data.members) ? data.members : []).slice(0, 8).map(member => ({ name: name(member.username), status: ['online', 'idle', 'dnd'].includes(member.status) ? member.status : 'online' })),
    };
  } catch { return null; }
}

// The news feed is read at start and every 30 minutes; the home page gets it as soon as it changes.
async function refreshFeed() {
  if (!config.feedUrl) return null;
  try {
    const { data } = await fetchSigned(new URL(config.feedUrl), { key: config.keys.server, fetchImpl: (u, o) => net.fetch(String(u), o), signal: AbortSignal.timeout(20000), maxBytes: 1024 * 1024, redirect: 'follow' });
    const next = cleanFeed(data);
    if (next.discord?.id) next.discord.live = await discordWidget(next.discord.id);
    if (JSON.stringify(next) !== JSON.stringify(feed)) { feed = next; send('feed:update', feed); }
  } catch {}
  return feed;
}
const { fetchSigned } = require('./signing.cjs');
const { createLauncherUpdates } = require('./launcher-updates.cjs');
const clientTools = require('./client-tools.cjs');
const support = require('./support.cjs');
const { safePath, statOrNull } = require('./release-format.cjs');

const SCHEME = 'conquest';
const APP_URL = `${SCHEME}://launcher/index.html`;
const publicRoot = path.resolve(__dirname, '../public');
const smokeArg = process.argv.find(arg => arg.startsWith('--smoke='));
const smokeDir = smokeArg ? path.resolve(smokeArg.slice('--smoke='.length)) : '';

if (process.env.COA_LAUNCHER_PROFILE) app.setPath('userData', path.resolve(process.env.COA_LAUNCHER_PROFILE));
app.setName('CoA Launcher Lite');
if (process.platform === 'win32') app.setAppUserModelId('org.coa.launcher-lite');
protocol.registerSchemesAsPrivileged([{ scheme: SCHEME, privileges: { standard: true, secure: true, supportFetchAPI: true } }]);

let config;
//By leewheel 2026年11月4日 自动查更新的函数在 app ready 块里创建（要用到那里的 serverPath/inspectRepack/netFetch），
// 但启动定时器在块外：用这个模块级变量转交，别再把函数写在块里然后在外面直接引用（老大实弹报
// “ReferenceError: autoCheckRelease is not defined”）。
let autoCheckRelease = null;
// 同一次运行只查一次（多次调用共用同一个 Promise）
let releaseAutoPromise = null;
let settings;
let settingsFile;
let window = null;
let launcherUpdates = null;
let game = null;
let busyFiles = false;
let saveChain = Promise.resolve();
let updater = null;
let addons = null;
let repackUpdater = null;
let bots = null;
let control = null;
let tools = null;
const upgrade = new ServerUpgrade({ notify: update => upgradeNotify(update) });
const upgradeState = { running: false, step: '', log: [] };
const dashboard = new Dashboard();

const send = (channel, payload) => { if (window && !window.isDestroyed()) window.webContents.send(channel, payload); };
const text = (value, max = 200) => String(value ?? '').slice(0, max);

//By leewheel 20261201 修「世界服一跑起来就带起勾了随服启动的国度」这个功能完全没生效的问题。
// 原因：真正干活的 followWorldStart 原来定义在 registerIpc() 里面（局部 const），而每 5 秒轮询
// 世界服状态的 setInterval 在 app.whenReady() 那一层，根本看不到它 —— 一执行就是
// ReferenceError: followWorldStart is not defined，被 .catch() 静静吞掉，所以国度和以前一样不跟。
// 改法：在模块作用域先占一个变量，registerIpc() 里把真正的实现赋给它，轮询处调用这个变量。
// 这样既不动原有的启动顺序与防重入逻辑（realmsAuto），也不会再有作用域问题。
let followWorldStart = async () => {};
//End By leewheel

//By leewheel 2026年11月9日 老大要求：GitHub 上已经有新版启动器时，老启动器**不许再装更新包**，
// 必须先把启动器升到最新。所有“会把文件写进 Server\ / Client\”的入口都先过这里。
// 注意 gate() 在“查不到”（断网等）时是放行的：不能因为连不上 GitHub 就把玩家锁死装不了包。
async function assertLauncherFresh() {
  if (!launcherUpdates) return;
  const gate = await launcherUpdates.gate().catch(() => ({ blocked: false }));
  if (!gate.blocked) return;
  const error = new Error(gate.message);
  error.code = 'LAUNCHER_OUTDATED';
  error.launcherVersion = gate.version || '';
  throw error;
}

function persist(next) {
  const run = saveChain.then(async () => { settings = await writeSettings(settingsFile, next); return settings; });
  saveChain = run.catch(() => {});
  return run;
}

//By leewheel 2026年11月4日 发布版的客户端与服务端一律相对启动器所在目录解析（规则见 portable-config.cjs）：
// 设置里存相对名（Client、Server），残留的绝对目录一旦不存在就自动回到同级的 Client\、Server\。
const PUBLISHED_REL = portableConfig.PUBLISHED_REL;
const toStoredPath = folder => portableConfig.toStoredPath(folder, launcherRootFolder());
const areaFolder = area => portableConfig.resolveArea(area, settings?.installPaths?.[area] || '', launcherRootFolder(), fs_exists);
//By leewheel 2026年11月4日 保存目录统一走这里，发布版内的目录自动落成相对写法
async function saveInstallPath(area, folder) {
  await persist({ ...settings, installPaths: { ...settings.installPaths, [area]: toStoredPath(folder) } });
}
//End By leewheel

//By leewheel 2026年11月6日 版本号以包内 package.json 为准：便携版 exe 的版本资源可能是旧的，
// app.getVersion() 会读到旧值（实弹：界面还显示 1.0.1104），所以优先读包里的 package.json。
function appVersion() {
  // 优先读包内 package.json（app.getAppPath() 指向 app.asar），app.getVersion() 只作兜底：
  // 便携版 exe 的版本资源可能是旧的，实弹界面还显示 1.0.1104。
  try {
    const file = path.join(app.getAppPath(), 'package.json');
    const parsed = JSON.parse(require('node:fs').readFileSync(file, 'utf8'));
    if (parsed?.version) return String(parsed.version);
  } catch { /* 读不到就用 Electron 的 */ }
  return app.getVersion();
}
//By leewheel 2026年11月6日 下载速度显示：KB/s 或 MB/s；剩余时间写成“x分y秒”
//By leewheel 2026年12月1日 速度显示取整到「整 MB」：原来保留一位小数，速度在 7.3/7.6/8.1 之间
// 来回跳，肉眼就是闪烁。下载速度本来就是个大概值，整数足够玩家判断快慢，显示稳才是第一位的。
function formatSpeed(kbps) {
  const value = Number(kbps) || 0;
  if (value >= 1024) return `${Math.max(1, Math.round(value / 1024))} MB/s`;
  // 不到 1 MB/s 按 10 KB 取整，末位不再乱跳
  return `${Math.max(10, Math.round(value / 10) * 10)} KB/s`;
}
//By leewheel 2026年12月1日 剩余时间同样要粗：原来精确到秒，每秒都在变。现在近处取 5 秒、远处取 10 秒/整分。
function formatLeft(seconds) {
  const value = Math.max(0, Math.round(Number(seconds) || 0));
  if (value < 60) return `${Math.max(5, Math.round(value / 5) * 5)} 秒`;
  // 1~10 分钟：秒数取 10 的倍数（「5 分 20 秒」），不会每秒都在变
  if (value < 600) {
    const minutes = Math.floor(value / 60);
    const rest = Math.round((value % 60) / 10) * 10;
    if (rest >= 60) return `${minutes + 1} 分钟`;
    return rest ? `${minutes} 分 ${rest} 秒` : `${minutes} 分钟`;
  }
  return `${Math.round(value / 60)} 分钟`;
}

//By leewheel 2026年11月6日 镜像测速结果缓存（6 小时）：下载前按上次测速的顺序试源；
// 缓存过期或换了资产就重新测一次（在后台做，不挡下载）。
const MIRROR_CACHE_MS = 6 * 60 * 60 * 1000;
async function rankedMirrors(assetUrl) {
  const cached = settings?.mirrorRanking;
  if (cached?.url === assetUrl && Array.isArray(cached.list) && Date.now() - Number(cached.at || 0) < MIRROR_CACHE_MS) {
    const prefixes = releaseUpdate.mirrorsFromRanking(cached.list, null);
    if (prefixes?.length) return prefixes;
  }
  try {
    const list = await releaseUpdate.rankMirrors(assetUrl, { fetchImpl: netFetch, mirrors: config.downloadMirrors });
    const prefixes = releaseUpdate.mirrorsFromRanking(list, null) || [];
    await persist({ ...settings, mirrorRanking: { url: assetUrl, at: Date.now(), list } });
    return prefixes.length ? prefixes : config.downloadMirrors;
  } catch {
    return config.downloadMirrors;
  }
}

const gamePath = () => areaFolder('game');const addonPath = () => areaFolder('addon');
// The game the server takes its data from: the game folder, or else the client the Play tab shows (server edition).
const gameDataPath = () => [gamePath(), addonPath()].find(item => item && fs_exists(item)) || '';
const serverPath = () => areaFolder('server');
//By leewheel 2026年11月8日 机器人面板的根是**整合包根目录**，不是 Server\：
// 它要的是 <根>\Runtime\python\python.exe 与 <根>\CoA-Bots\Tools\Dashboard\squidbots.py，
// 而 database/配置又按 <根>\Server\configs\... 去找。以前这里传的是 serverPath()，
// 全部路径都对不上 → available 永远 false → 主页那张「机器人仪表盘」卡从来不出现（老大实弹）。
const dashboardRoot = () => launcherRootFolder();
const realmlist = () => settings.realmlist || config.game.realmlists[0].address;

//By leewheel 2026年11月6日 把系统分辨率写进 Client\WTF\Config.wtf 的 gxResolution：
//  - 主显示器的**物理**分辨率（size × scaleFactor），否则 4K 屏在 150% 缩放时会被写小；
//  - 只在启动器启动时和点“开始游戏”前各做一次；文件不存在就跳过，值没变不写，改前留 .bak。
//By leewheel 2026年11月30日 把客户端语言钉成 zhCN（只动 Config.wtf 里的 SET locale 这一行）。
// 背景：官方 11-29 更新把 WTF\Config.wtf 重置回 enUS，客户端跑英文语言后
// 技能名/物品名读 DBC 的 enUS 槽（英文）、.loc 也找不到对应文件，整片变英文。
// 返回 true = 改过了（需要提示玩家重启客户端才生效）。
function ensureChineseLocale(clientRoot) {
  const wtf = path.join(clientRoot, 'WTF');
  const conf = path.join(wtf, 'Config.wtf');
  if (!fs_exists(wtf)) return false;
  let text = '';
  if (fs_exists(conf)) {
    try { text = fs.readFileSync(conf, 'utf8'); } catch { return false; }
    // 已经是 zhCN 就不写盘（避免每次启动都动一次文件）
    if (/^\s*SET\s+locale\s+"zhCN"\s*$/im.test(text)) return false;
  } else {
    try { fs.mkdirSync(wtf, { recursive: true }); } catch { return false; }
  }
  const line = 'SET locale "zhCN"';
  if (/^\s*SET\s+locale\s+"[^"]*"\s*$/im.test(text)) {
    text = text.replace(/^\s*SET\s+locale\s+"[^"]*"\s*$/im, line);
  } else {
    if (text && !text.endsWith('\n')) text += '\r\n';
    text += line + '\r\n';
  }
  try {
    if (fs_exists(conf)) { try { fs.copyFileSync(conf, conf + '.locale.bak'); } catch {} }
    fs.writeFileSync(conf, text, 'utf8');
    return true;
  } catch { return false; }
}

//By leewheel 2026年12月1日 说明：中文语音包暂不启用。
//  玩家反馈「NPC 没有语音」，根因是 locale 钉成 zhCN 后语音只从 Data\zhCN\ 取，
//  而整合包为避开旧中文 DBC 把整个 zhCN 改名成 zhCN.disabled，语音也跟着失效。
//  曾试过把 3 个语音包挪回 Data\zhCN\，但这一套中文语音本身有严重问题（时间轴/口型错位），
//  老大要重做，改好之前一律留在 zhCN.disabled 不加载 —— 这里不提供任何自动搬动逻辑。
//By leewheel 2026年12月2日 修复 bug_156：文字资源必须搬回 Data\zhCN\，语音包仍禁用。
//  根因（已实测取证，不是推断）：
//    ① 客户端 WTF\Config.wtf 里 SET locale "zhCN"，客户端只去 Data\zhCN\ 找语言资源；
//    ② 整合包为规避「旧中文 DBC 覆盖服务端汉化」的担心，把整个 zhCN 改名成 zhCN.disabled；
//    ③ Data\zhCN\ 不存在 ⇒ 客户端静默回落英文 ⇒ 所有技能/任务/NPC 全英文，玩家看不见我们的汉化。
//  两个担心的实测结论：
//    ① zhCN 那套 MPQ 里 DBC 是「同一份」：locale-zhCN.MPQ 与 locale-enUS.MPQ 的 Spell.dbc
//       md5 完全一致（ac49655d469215be7f09079a796c5cb5），条数都是 244893，不存在"旧中文 DBC 覆盖"问题；
//    ② 加载顺序取自 Ascension.exe 里 PatchFiles.h 的字符串表：
//       ... → patch-* .MPQ（根目录通配）→ patch-%s.MPQ（locale 目录）
//       ⇒ 根目录的 patch-ZZN.mpq / patch-T.MPQ 后加载，永远盖过 Data\zhCN\patch-zhCN*.MPQ，
//         COA 的 244893 条技能不会退回 zhCN 那套 4 万多条。
//  语音包（*speech-zhCN.MPQ）继续留在 zhCN.disabled，绝不搬动。
const ZHCN_TEXT_PACKS = [
  'base-zhCN.MPQ',
  'locale-zhCN.MPQ',
  'expansion-locale-zhCN.MPQ',
  'lichking-locale-zhCN.MPQ',
  'backup-zhCN.MPQ',
  'patch-zhCN.MPQ',
  'patch-zhCN-2.MPQ',
  'patch-zhCN-3.MPQ',
];
// 把 zhCN.disabled 里的文字资源搬回 Data\zhCN\。只搬不删，目标已存在就跳过（玩家的可能更新）。
// 返回搬动个数，失败静默（下一次启动再试）。
//By leewheel 2026年12月2日 修复 bug_163：这个函数改成导出，并且**每次启动都要调**（checkPaths / 启动自检）。
//  2026-12-02 全服更新失败实弹：补丁档 patch-zhCN-3.MPQ 的注入目标是 Client\Data\zhCN\patch-zhCN-3.MPQ，
//  而玩家的 Data\zhCN\ 目录是空的（文字包全在 zhCN.disabled 里，要等到「开游戏」那一刻才搬），
//  更新器找不到目标档就整次中止。所以文字包的搬迁必须在启动器启动时就做，不能拖到开游戏。
function ensureChineseText(base) {
  try {
    const data = path.join(base, 'Data');
    const from = path.join(data, 'zhCN.disabled');
    const to = path.join(data, 'zhCN');
    if (!fs.existsSync(from)) return 0;
    let moved = 0;
    for (const name of ZHCN_TEXT_PACKS) {
      const src = path.join(from, name);
      if (!fs.existsSync(src)) continue;
      const dst = path.join(to, name);
      if (fs.existsSync(dst)) continue;
      fs.mkdirSync(to, { recursive: true });
      fs.renameSync(src, dst);
      moved++;
    }
    return moved;
  } catch { return 0; }
}
//End By leewheel
//By leewheel 2026年11月6日 目录自动识别：返回本次自动填上的目录说明（空数组 = 没动）。
// 规则：
//  - 已经能解析出有效的客户端/服务端（设置里存过且目录存在）就不管，绝不覆盖玩家自己的选择；
//  - 先看启动器同级：Client、Server、Game、客户端、服务端；
//  - 再看同级子目录（最多两层），找 Ascension.exe / Wow.exe（客户端）与 worldserver.exe（服务端）；
//  - 找到就写进 settings.installPaths，存相对名，整合包挪位置也不失效。
async function autoDetectInstallPaths(root) {
  if (!root) return [];
  const detected = [];
  const clientOkay = !!areaFolder('game') && fs_exists(areaFolder('game'));
  const serverOkay = !!areaFolder('server') && fs_exists(path.join(areaFolder('server'), 'worldserver.exe'));
  if (clientOkay && serverOkay) return [];
  const names = new Set(['client', 'server', 'game', '客户端', '服务端']);
  const candidates = [];
  const push = (dir, depth) => { if (dir && !candidates.some(item => item.dir === dir)) candidates.push({ dir, depth }); };
  for (const name of names) {
    for (const entry of await fs.readdir(root, { withFileTypes: true }).catch(() => [])) {
      if (!entry.isDirectory()) continue;
      if (entry.name.toLowerCase() === name || entry.name === name) push(path.join(root, entry.name), 0);
    }
  }
  for (const entry of await fs.readdir(root, { withFileTypes: true }).catch(() => [])) {
    if (!entry.isDirectory()) continue;
    const first = path.join(root, entry.name);
    push(first, 1);
    for (const child of await fs.readdir(first, { withFileTypes: true }).catch(() => [])) {
      if (child.isDirectory()) push(path.join(first, child.name), 2);
    }
  }
  const isClient = dir => ['Ascension.exe', 'Wow.exe', 'WoW.exe'].some(name => fs_exists(path.join(dir, name)));
  const isServer = dir => fs_exists(path.join(dir, 'worldserver.exe'));
  if (!clientOkay) {
    const hit = candidates.find(item => isClient(item.dir)) || (fs_exists(path.join(root, 'Client')) ? { dir: path.join(root, 'Client') } : null);
    if (hit) {
      await saveInstallPath('game', hit.dir);
      await saveInstallPath('addon', hit.dir);
      detected.push(`客户端 ${toStoredPath(hit.dir)}`);
    }
  }
  if (!serverOkay) {
    const hit = candidates.find(item => isServer(item.dir));
    if (hit) { await saveInstallPath('server', hit.dir); detected.push(`服务端 ${toStoredPath(hit.dir)}`); }
  }
  return detected;
}

function syncDisplayResolution(clientRoot) {  if (!clientRoot) return { changed: false, reason: '没有客户端目录' };
  try {
    const display = screen.getPrimaryDisplay();
    const width = Math.round(display.size.width * (display.scaleFactor || 1));
    const height = Math.round(display.size.height * (display.scaleFactor || 1));
    const result = require('./resolution.cjs').syncResolution(clientRoot, { width, height });
    if (result.changed) send('repack:notice', { key: 'game.resolution', text: `已把游戏分辨率设为 ${result.wanted}（原来是 ${result.previous || '未设置'}）` });
    return result;
  } catch (error) {
    return { changed: false, reason: String(error?.message || error) };
  }
}

//By leewheel 2026-11-02 发布版目录布局：启动器与 Client\、Server\ 两个目录同级。
// 三种放法都认：①便携版单 exe（PORTABLE_EXECUTABLE_DIR 给出真实所在目录）；
// ②解包目录形态（启动器\ 里是 exe + resources，Client、Server 在其上级）；
// ③exe 直接与 Client、Server 并排。
function launcherRootCandidates() {
  const list = [];
  if (process.env.PORTABLE_EXECUTABLE_DIR) list.push(path.resolve(process.env.PORTABLE_EXECUTABLE_DIR));
  const exeDir = app.isPackaged ? path.dirname(app.getPath('exe')) : path.join(__dirname, '..');
  list.push(path.resolve(exeDir));
  list.push(path.resolve(exeDir, '..'));
  return [...new Set(list)];
}
// 第一个含 Client 或 Server 的候选目录就是发布根目录；都没有时退回 exe 所在目录。
function launcherRootFolder() {
  const candidates = launcherRootCandidates();
  const found = candidates.find(root => fs_exists(path.join(root, 'Client')) || fs_exists(path.join(root, 'Server')));
  return found || candidates[0];
}

//By leewheel 2026年11月9日 退出时替换新版启动器，全进程只许派一次。
// 强制重启（launcher-updates 的 attemptInstall）已经派了一个带 --restart 的替换器并 app.exit(0)，
// 若 will-quit / 强杀兜底再派一个，两个替换进程会抢着改同一个文件名（互相 EBUSY 重试），
// 其中一个还可能把已就位的 .new.exe 删掉。所以这里统一走一道闸：已经在“安装中”就不再插手。
function queueSwapOnQuit(where) {
  if (launcherUpdates?.status?.phase === 'installing') return false;
  try {
    if (!launcherSwap.swapOnQuit(launcherRootFolder())) return false;
    closingLog(`已安排替换新版启动器（${where}）`);
    return true;
  } catch { return false; }
}

//By leewheel 2026年11月8日 核心版本：优先显示「最近一次成功更新的版本」。
// repack.json 里的 coreVersion 是打包时写死的，玩家更新一百次也不会变 —— 老大截图里
// 更新完还挂着 coa-publish-20261103 就是这个原因。last-update.json 才是真实进度。
//By leewheel 2026年11月8日 别再自己写一套正则：直接复用 releaseBaseline.dateOf。
// 原来只认 `COA-UPDATE-数字` 和纯数字两种写法，`coa-publish-20261106`（整合包 RELEASE.json 的
// releaseId）匹配不上，函数就把整串原样返回 —— 老大截图上「核心」那栏显示的就是这条原始 ID。
function updateVersionLabel(value) {
  const raw = String(value || '').trim();
  if (!raw) return '';
  const date = releaseBaseline.dateOf(raw);
  if (!date) return raw;
  const text = String(date); // 20261106
  return `${text.slice(0, 4)}.${text.slice(4, 6)}.${text.slice(6, 8)}`;
}

async function coreVersionLabel(folder) {
  //By leewheel 2026年11月8日 核心版本要能反映“更新到底成功没有”，所以取两个记录的较新者：
  //  ① 最近一次成功更新的版本（.coa-launcher\last-update.json）
  //  ② 整合包基线（.coa-launcher\baseline.json / Server\RELEASE.json）
  // 只看 ① 的话，本地包更新记成 "COA-UPDATE" 这种没日期的串就会一直顶在旧值；
  // 只看 ② 的话，更新完 RELEASE.json 不跟着动，玩家会以为没更新。取日期大的那个最贴合事实。
  const candidates = [];
  try {
    const file = path.join(launcherRootFolder(), '.coa-launcher', 'last-update.json');
    const data = JSON.parse(require('node:fs').readFileSync(file, 'utf8'));
    const label = updateVersionLabel(data.version || data.tag);
    const at = new Date(data.at || '');
    const atDate = Number.isNaN(at.getTime()) ? 0
      : Number(`${at.getFullYear()}${String(at.getMonth() + 1).padStart(2, '0')}${String(at.getDate()).padStart(2, '0')}`);
    // 版本串里带年份才算数（老记录的 version 只是 "COA-UPDATE"，没有日期）
    const date = releaseBaseline.dateOf(label) || atDate;
    if (date) candidates.push({ label: /\d{4}/.test(label) ? label : `${at.getFullYear()}.${String(at.getMonth() + 1).padStart(2, '0')}.${String(at.getDate()).padStart(2, '0')}`, date });
  } catch {}
  try {
    const baseline = releaseBaseline.readBaseline({
      root: launcherRootFolder(),
      serverRoot: folder || serverPath() || '',
    });
    if (baseline.date) candidates.push({ label: updateVersionLabel(baseline.version), date: baseline.date });
  } catch {}
  //By leewheel 20261212 磁盘上的 RELEASE.json / repack.json 也算一个候选：
  // 基线被空壳 Release 顶高、历史记录又落后时，光靠前两条会把核心那栏钉在旧日期上
  // （老大截图：包里明明是 12.11，卡片还写 2026.12.09，于是以为"更新没生效"）。
  try {
    const disk = releaseBaseline.readDiskRelease(folder || serverPath() || '');
    if (disk.date) candidates.push({ label: updateVersionLabel(disk.version), date: disk.date });
  } catch {}
  //By leewheel 2026年11月8日 第三候选：更新历史里最后一条真正装过的版本。
  // last-update.json 缺失/写坏（老大机器上就是这个状态：历史有 11.08、核心那栏却显示旧的整合包 ID）
  // 时，靠它也能把“已经装到哪一版”如实显示出来。
  try {
    const installed = await releaseUpdate.installedVersion(launcherRootFolder());
    const date = releaseBaseline.dateOf(installed);
    if (date) candidates.push({ label: updateVersionLabel(installed), date });
  } catch {}
  if (candidates.length) {
    candidates.sort((a, b) => b.date - a.date);
    const best = candidates[0];
    if (/\d{4}/.test(best.label)) return best.label;
  }
  return folder && repackUpdater ? repackUpdater.installedVersion(folder) : '';
}
//By leewheel 2026-11-05 启动时的目录检查，结果缓存一次，随 bootstrap 交给主页显示
// 便携版只认 PORTABLE_EXECUTABLE_DIR 给出的真实目录：Electron 会把 exe 解压到 %TEMP% 下运行，
// 用那个临时路径判断中文（用户目录常带中文）会误报，也会把 Client/Server 误判成缺失。
let layoutCheck = null;
function startupLayout() {
  if (layoutCheck) return layoutCheck;
  const root = launcherRootFolder();
  const paths = [root];
  if (process.env.PORTABLE_EXECUTABLE_DIR) paths.push(path.resolve(process.env.PORTABLE_EXECUTABLE_DIR));
  layoutCheck = checkLayout({
    paths: [...new Set(paths)],
    folders: { Client: path.join(root, 'Client'), Server: path.join(root, 'Server') },
  });
  return layoutCheck;
}
//End By leewheel
const publishedFolders = () => Object.fromEntries(Object.entries(PUBLISHED_REL).map(([area, rel]) => [area, path.join(launcherRootFolder(), rel)]));

//By leewheel 2026年11月5日 数据库自动更新必须关掉：开着时服务端启动会去跑 SQL 更新器，
// 更新器一失败（待办目录缺失/权限/库版本对不上）整个服务端就起不来——老大实弹。
// 老大点名的三个参数（只改这三个）：
//   worldserver.conf      → Updates.EnableDatabases = 0
//   authserver.conf       → Updates.EnableDatabases = 0
//   modules\playerbots.conf → Playerbots.Updates.EnableDatabases = 0
//By leewheel 2026年11月6日 这三条规则连同“数据库端口对齐”一起搬进 src/db-config.cjs（启动前也要跑）。
// 调用点：启动器启动、自动更新完成、点“启动服务器”、点“启动数据库”、每次启动 world/auth 前。
//By leewheel 2026年11月5日 游戏内时间设置：读/写 configs\modules\coa.conf 的 CoA.Clock.*
// mode 0 = 跟随电脑本地时间；mode 1 = 每天固定时刻（hour:minute）。改完重启服务器生效。
function clockConfFile(serverRoot) { return path.join(serverRoot, 'configs', 'modules', 'coa.conf'); }
function clockValue(text, key, fallback) {
  const match = new RegExp(`^\\s*${key.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\s*=\\s*([^\\r\\n#]+)`, 'm').exec(text);
  if (!match) return fallback;
  const value = Number(String(match[1]).trim());
  return Number.isFinite(value) ? value : fallback;
}
async function readClock(serverRoot) {
  let text = '';
  try { text = await fs.readFile(clockConfFile(serverRoot), 'utf8'); } catch { return { mode: 0, hour: 8, minute: 0, configured: false }; }
  return {
    mode: clockValue(text, 'CoA.Clock.Mode', 0) === 1 ? 1 : 0,
    hour: clockValue(text, 'CoA.Clock.Hour', 8),
    minute: clockValue(text, 'CoA.Clock.Minute', 0),
    configured: true,
  };
}
async function writeClock(serverRoot, options) {
  const file = clockConfFile(serverRoot);
  let text = '';
  try { text = await fs.readFile(file, 'utf8'); } catch { throw new Error('找不到 configs\\modules\\coa.conf'); }
  const hadBom = text.charCodeAt(0) === 0xFEFF;
  let body = hadBom ? text.slice(1) : text;
  const mode = Number(options.mode) === 1 ? 1 : 0;
  const hour = Math.min(23, Math.max(0, Number.isFinite(Number(options.hour)) ? Number(options.hour) : 8));
  const minute = Math.min(59, Math.max(0, Number.isFinite(Number(options.minute)) ? Number(options.minute) : 0));
  const put = (source, key, value) => {
    const pattern = new RegExp(`^\\s*${key.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\s*=.*$`, 'm');
    if (pattern.test(source)) return source.replace(pattern, `${key} = ${value}`);
    return `${source.replace(/\s*$/, '')}\r\n${key} = ${value}\r\n`;
  };
  body = put(body, 'CoA.Clock.Mode', mode);
  body = put(body, 'CoA.Clock.Hour', hour);
  body = put(body, 'CoA.Clock.Minute', minute);
  await fs.writeFile(file, body, 'utf8');
  return { mode, hour, minute, configured: true };
}

//By leewheel 2026年11月6日 配置检查统一走 db-config.cjs：
// 数据库端口对齐整合包自带 MySQL + 关掉三处数据库自动更新 + 去 BOM（老整合包写死 3395 的坑就出在这）。
async function enforceDbUpdatesOff(serverRoot, { notify = true } = {}) {
  let changed = [];
  try {
    changed = await require('./db-config.cjs').ensureDatabaseConfig(serverRoot);
  } catch { return []; }
  if (changed.length && notify) send('repack:notice', { key: 'db.updatesOff', text: `已修正服务端配置：${changed.join('；')}` });
  return changed;
}
//End By leewheel

//By leewheel 2026年11月6日 重建机器人（核心内置 mod-playerbots 版）。
// 参考启动器用的是 CoA-Bots/coa_bots.py purge-bots；我们的机器人编进核心里，没有那个脚本，
// 所以按模块自带的开关做：AiPlayerbot.DeleteRandomBotAccounts=1 → 启动一次 worldserver 让它删掉随机机器人账号
// → 轮询 acore_auth.account 直到清空 → 停服 → 开关改回 0。玩家的角色不受影响。
function builtInBots(serverRoot) {
  return !!serverRoot && !config.server?.bots && fs_exists(path.join(serverRoot, 'configs', 'modules', 'playerbots.conf'));
}
async function writeConfValue(file, key, value) {
  const text = await fs.readFile(file, 'utf8');
  const pattern = new RegExp(`^([ \\t]*${key.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}[ \\t]*=[ \\t]*).*$`, 'm');
  if (!pattern.test(text)) throw new Error(`${path.basename(file)} 里没有 ${key}`);
  await fs.writeFile(file, text.replace(pattern, (all, head) => `${head}${value}`), 'utf8');
}
function confNumber(text, key, fallback) {
  const match = new RegExp(`^[ \\t]*${key.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}[ \\t]*=[ \\t]*([^\\r\\n#]+)`, 'm').exec(text);
  const value = match ? Number(String(match[1]).trim().replace(/^"|"$/g, '')) : NaN;
  return Number.isFinite(value) ? value : fallback;
}
async function purgeBuiltInBots() {
  const root = serverPath();
  const confFile = path.join(root, 'configs', 'modules', 'playerbots.conf');
  const conf = await fs.readFile(confFile, 'utf8');
  const conns = releaseUpdate.readDbConfig(root);
  const quote = text => (text.match(/^\s*AiPlayerbot\.RandomBotAccountPrefix\s*=\s*"([^"]*)"/m) || [])[1] || 'RNDBOT';
  const prefix = quote(conf).replace(/'/g, "''");
  const count = async () => {
    const value = await releaseUpdate.mysqlQuery(root, `SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE '${prefix}%'`, conns.auth || conns.world);
    return Number(value) || 0;
  };
  //By leewheel 2026年11月6日 这里不能在 requireControl 定义之前引用它（老大的实弹：点“重新生成机器人”
  // 报 requireControl is not defined）。直接用模块内的 serverControl() 取控制对象并自己判空。
  const control = serverControl();
  if (!control) throw new Error('请先选择服务器目录。');
  const world = control.services.find(service => /world/i.test(service.id));
  // 这里已经在 withMysql() 里跑（MySQL 由启动器自动拉起，跑完按“原来没开就关掉”的规则还原），
  // 所以只需要再启动一次 worldserver 让它执行删除动作。
  const before = await count().catch(() => -1);
  send('repack:notice', { key: 'bots.purgeStart', text: `正在重建机器人：当前随机机器人账号 ${before < 0 ? '未知' : before} 个` });
  if (before === 0) {
    await writeConfValue(confFile, 'AiPlayerbot.DeleteRandomBotAccounts', '0');
    send('repack:notice', { key: 'bots.purgeDone', text: '没有随机机器人账号需要删除；重新启动服务器会生成新的机器人' });
    return { before, after: 0 };
  }
  await writeConfValue(confFile, 'AiPlayerbot.DeleteRandomBotAccounts', '1');
  let after = before;
  try {
    await control.start(world.id);
    const deadline = Date.now() + 45 * 60 * 1000;
    let last = before;
    while (Date.now() < deadline) {
      await new Promise(resolve => setTimeout(resolve, 5000));
      const now = await count().catch(() => last);
      if (now !== last) { last = now; send('repack:notice', { key: 'bots.purgeProgress', text: `正在删除随机机器人账号：还剩 ${now} 个` }); }
      if (now === 0) break;
      const state = (await control.status()).find(service => service.id === world.id);
      if (!state || state.state === 'stopped') break;   // 世界服自己退出/挂掉就别死等
    }
    after = await count().catch(() => -1);
  } finally {
    await control.stop(world.id).catch(() => {});
    await writeConfValue(confFile, 'AiPlayerbot.DeleteRandomBotAccounts', '0');
  }
  send('repack:notice', { key: 'bots.purgeDone', text: `机器人已重建：删除 ${before < 0 ? '?' : before} 个随机机器人账号（剩余 ${after < 0 ? '?' : after}）；重新启动服务器后会生成新的机器人` });
  return { before, after };
}

const isPublishedFolder = folder => !!folder && Object.values(publishedFolders()).some(item => path.resolve(item).toLowerCase() === path.resolve(folder).toLowerCase());
// 首次运行时，把同级的 Client、Server 自动填进设置（玩家已经手动选过的不覆盖）。
//By leewheel 2026年11月4日 一律按 resolveArea 的结果落盘：换盘、改目录名、来自另一份整合包的旧绝对路径，
// 都会在启动时修回相对写法；哪儿都找不到的目录保持原样，页面才能提示玩家目录不存在。
async function detectPublishedFolders() {
  const paths = { ...settings.installPaths };
  let changed = false;
  for (const area of ['game', 'addon', 'server']) {
    const stored = paths[area] || '';
    const effective = areaFolder(area);
    if (!effective || !fs_exists(effective)) continue;
    const portableForm = toStoredPath(effective);
    if (portableForm !== stored) { paths[area] = portableForm; changed = true; }
  }
  if (!changed) return false;
  await persist({ ...settings, installPaths: paths }).catch(() => {});
  return true;
}
//End By leewheel

function upgradeNotify(update) {
  if (update.line !== undefined) { upgradeState.log.push(update.line); if (upgradeState.log.length > 400) upgradeState.log.shift(); }
  if (update.step) upgradeState.step = update.step;
  send('server:upgrade', { ...update, running: upgradeState.running });
}

//By leewheel 2026年11月9日 服务“自己挂了”的侦测：主页那个「为什么起不来」按钮靠它出现。
// 只报真正异常的那种停止：从 running **直接**变 stopped。
//   · 玩家主动停 → 状态先经过 stopping，跳过不报；
//   · 正在加载中（starting）被叫停或启动失败 → starting 直落 stopped 也跳过：
//     启动失败由 startOnce 的报错（带具体原因）上报，这里再报就是重复弹窗，
//     主动叫停更不能报成「服务自己挂了」（2026-11-11 修复「点停止却弹启动失败」）；
//   · 崩溃 → running 直落 stopped，2 秒后复查仍是 stopped 才确认（避免正常的重启瞬间误报）。
const lastServiceStates = new Map();
let serviceFailTimer = null;
function noteServiceStates(list) {
  if (!Array.isArray(list)) return;
  let suspicious = null;
  for (const item of list) {
    const before = lastServiceStates.get(item.id);
    lastServiceStates.set(item.id, item.state);
    //By leewheel 2026年11月11日 starting 也跳过：启动失败已由 startOnce 的报错上报（带具体原因），
    // 这里再报一次就是重复弹窗；而且「停止一个还在加载中的服务」时，状态从 starting 直落
    // stopped 是玩家主动操作的结果，绝不能报成「服务自己挂了」。
    if (!before || before === 'starting' || before === 'stopping' || before === 'stopped') continue;
    if (item.state === 'stopped') suspicious = item.id;
  }
  if (!suspicious) return;
  clearTimeout(serviceFailTimer);
  serviceFailTimer = setTimeout(async () => {
    try {
      const control = serverControl();
      if (!control) return;
      const now = await control.status().catch(() => []);
      if (now.find(item => item.id === suspicious)?.state !== 'stopped') return;
      const diagnosis = await require('./diagnostics.cjs').diagnoseAll(control, { lastExits: control.lastExits || new Map() }).catch(() => null);
      const line = diagnosis ? require('./diagnostics.cjs').quickLine(diagnosis) : '';
      send('server:failed', { id: suspicious, message: line || '服务自己停止了', at: Date.now() });
    } catch { /* 诊断失败不能影响状态刷新 */ }
  }, 2500);
  if (typeof serviceFailTimer.unref === 'function') serviceFailTimer.unref();
}

function serverControl() {
  if (!config.server || !serverPath()) return null;
  const ports = inspectRepack(serverPath()).ports;
  const services = config.server.services.map(service => ({ ...service, port: ports[service.id] || service.port }));
  const key = `${path.resolve(serverPath())}|${services.map(service => service.port).join(',')}`;
  if (!control || control.key !== key) {
    control = new ServerControl({ root: serverPath(), services, commands: config.server.commands, notify: status => { send('repack:services', status); noteServiceStates(status); }, onAuthStarted: () => realms.onlineRunning(serverPath()) });
    control.key = key;
  }
  control.withBots = settings.modules?.squidbots !== false;
  return control;
}

//By leewheel 2026年11月8日 更新（远程补丁 / 本地包）专用的服务控制：
// 不看“服务器目录”设置，直接按整合包自己的 <root>\Server 建对象。
// 老大实弹（2026-11-08 12:54 安装本地包）：那条路径既没停服、也没启动 MySQL，
// 直接拿 mysql\admin-client.ini 去连 3396，15 秒后报“连不上数据库”。
function updateServerControl(serverRoot) {
  if (!config.server?.services?.length) return null;
  //By leewheel 2026年11月11日 只认真正的服务端目录（<整合包>\Server）：传进来整合包根时会话里所有
  // mysql\bin\mysqld.exe 都解析到 <整合包>\mysql\bin（不存在），起库直接报“缺少文件”。
  const root = normalizeServerRoot(serverRoot);
  //By leewheel 2026年11月9日 更新路径也用整合包自己的端口（my.ini 优先），别再按 config 里写死的 3396 拉 mysqld：
  // 否则 my.ini 说 3395、这里按 3396 起库，更新完世界服照样连不上。
  const ports = inspectRepack(root).ports;
  const services = config.server.services.map(service => ({ ...service, port: ports[service.id] || service.port }));
  const control = new ServerControl({ root, services, commands: config.server.commands, notify: () => {} });
  control.key = `update|${path.resolve(root)}`;
  return control;
}

//By leewheel 2026年11月19日 更新前的端口守卫（移植自上游 acf9637 的做法）：
// 更新会先停服再导库；整合包脚本按 exe 路径认「自己的 MySQL」，一旦本包要用的端口被**别的目录**的程序占着
// （原包与它的副本、另一套同端口的服），更新包的 SQL 就可能灌进别人的库。
// 所以在动手之前先问一遍：端口的主人是不是本包目录里的程序。不是就当场中止，一个文件都不改。
async function assertUpdatePortsFree(serverRoot) {
  const guard = updateServerControl(serverRoot);
  if (!guard) return;
  const foreign = await guard.foreignListeners().catch(() => []);
  if (!foreign.length) return;
  const list = foreign
    .map(item => `端口 ${item.port}（${item.name}${item.file ? `，被 ${item.file} 占用` : ''}）`)
    .join('；');
  throw new Error(`这次更新没有开始：本服要用的${list}。那是本包目录以外的程序（常见情况是另一个整合包或它的副本还在跑）。请先把那个服正常关掉再更新，否则更新包的数据库脚本可能灌进它的库里。本次没有改动任何文件。`);
}

//By leewheel 2026年11月11日 安装目录完整性（老大要求）：玩家没按规定放文件时，启动器必须当场说清楚缺什么，
// 而不是等他点「启动服务器」以后收到一句找不到 msyqld.exe 的谜语。
// 判定规则在 dir-integrity.cjs：Server\ 必须有 authserver.exe、worldserver.exe 和完整的 mysql、configs；
// Client\ 必须是完整客户端（主程序 + 基础 MPQ + 补丁 MPQ + 语言目录）。
function integrityReport() {
  const root = launcherRootFolder();
  //By leewheel 2026年11月11日 必须查「启动服务器」真正会用的那个目录（设置里的 Server），
  // 玩家把服务端放到别的盘时，查启动器旁边的 Server\ 会白报警。
  const server = serverPath() || serverDirIn(root);
  const client = areaFolder('game') || path.join(root, 'Client');
  return dirIntegrity.checkIntegrity({ server, client, executable: config?.game?.clientExecutable || '' });
}
function assertServerIntegrity(root) {
  const target = root || serverPath() || serverDirIn(launcherRootFolder());
  dirIntegrity.assertServerReady(target);
  return target;
}
//End By leewheel

//By leewheel 2026年11月8日 动文件之前先把数据库弄活：连不上就当场中止，一个文件都不换。
// 旧实现把“启动 MySQL 失败”用 .catch(() => {}) 吞掉，玩家只看到“连不上数据库”，
// 根本不知道启动器其实一步都没做——这就是老大说的“启动器根本没有去启动 MySQL”。
// 返回**一条连接串集合**（worldserver.conf 里那三条），调用方只用一个变量接，不要再多套一层对象。
async function ensureUpdateDatabase(serverRootInput, note = () => {}) {
  //By leewheel 2026年11月11日 一律先按布局纠正目录：传进来整合包根时，readDbConfig/readMysqlIni
  // 都会去 <整合包>\my.ini 找配置（不存在），起库也会去找 <整合包>\mysql\bin\mysqld.exe。
  const serverRoot = normalizeServerRoot(serverRootInput);
  if (path.resolve(String(serverRootInput || '')) !== path.resolve(serverRoot)) note(`服务端目录已纠正为 ${serverRoot}`);
  const conns = releaseUpdate.readDbConfig(serverRoot);
  const probe = conns.world || conns.auth || conns.characters || null;
  //By leewheel 2026年11月11日 报错文案必须说清「读的是哪个文件、连的是哪个端口」。
  // 原来兜底写的是 mysql 目录下那个客户端配置里的地址，玩家看到只会一脸懵，
  // 还会以为启动器把那个客户端配置当成了数据库地址。真实来源是 Server\my.ini（端口）+ worldserver.conf（用户与库名）。
  const mine = releaseUpdate.readMysqlIni(serverRoot);
  const where = probe
    ? `${probe.host}:${probe.port}（用户 ${probe.user}）`
    : `Server\\my.ini 里的端口（${mine ? mine.port : '没读到'}）`;
  // 已经能连：不用动
  if (await releaseUpdate.waitForMysql(serverRoot, { conn: probe, timeoutMs: 2000 })) return conns;
  const control = updateServerControl(serverRoot);
  if (!control) throw new Error('启动器没有读到服务定义，无法自动启动数据库：请手动运行 Server\\1.MySQL.bat 后重试。更新中止（文件未提交）');
  const port = inspectRepack(serverRoot).ports.mysql || mine?.port || 3396;
  //By leewheel 2026年11月11日 日志里印**绝对路径**：原来写死成 Server\mysql\bin\mysqld.exe，
  // 玩家看不出启动器到底去哪个目录拉库，出问题时只能猜（老大 2026-11-11 晚截图就是这个疑问）。
  note(`正在启动数据库（${path.join(serverRoot, 'mysql', 'bin', 'mysqld.exe')} --defaults-file=${path.join(serverRoot, 'my.ini')}，端口 ${port}）`);
  let startError = '';
  try {
    await control.start('mysql');
    note('数据库已启动');
  } catch (error) {
    // 不吞：把真实原因写进更新日志，下一句的失败提示才有依据
    startError = String(error?.message || error).replace(/\s+/g, ' ').trim();
    note(`数据库启动失败：${startError.slice(0, 180)}`);
  }
  let ready = await releaseUpdate.waitForMysql(serverRoot, {
    conn: probe,
    timeoutMs: 150000,
    onLine: line => note(String(line).slice(0, 180)),
  });
  //By leewheel 2026年11月11日 世界服连接串里的账号在玩家的库里不一定存在
  // （老包写 acore、整合包 mysql\admin-client.ini 里是 trinity）。
  // 连不上就借那个账号再试一轮，端口仍以 Server\my.ini 为准，别让玩家卡在这一步无从下手。
  if (!ready) {
    const client = releaseUpdate.readAdminClient(serverRoot);
    const altPort = mine?.port || port;
    if (client.user && probe && client.user !== probe.user) {
      note(`换用 Server\\my.ini 的端口 ${altPort} + mysql\\admin-client.ini 的账号（${client.user}）重试`);
      const alt = { host: client.host || '127.0.0.1', port: altPort, user: client.user, pass: client.pass || '', db: probe.db };
      ready = await releaseUpdate.waitForMysql(serverRoot, { conn: alt, timeoutMs: 30000, onLine: line => note(String(line).slice(0, 180)) });
      if (ready) {
        const fixed = {};
        for (const key of Object.keys(conns)) fixed[key] = { ...conns[key], user: alt.user, pass: alt.pass, port: altPort };
        return fixed;
      }
    }
  }
  if (!ready) {
    //By leewheel 2026年11月11日 起库这一步自己报错时，把它原样抛给玩家 —— 那才是能动手解决的线索。
    // 只报一句“连不上数据库”等于把真实原因藏起来（玩家反馈的就是这一句，谁也看不出要改什么）。
    const hint = startError ? `数据库没能启动：${startError}` : `连不上数据库 ${where}`;
    throw new Error(`${hint}。手动可运行 Server\\1.MySQL.bat 起库，再重新更新。更新中止（文件未提交、数据库未改动）`);
  }
  return conns;
}

function serverTools() {
  if (!config.server || !serverPath()) throw new Error('Choose the server folder first.');
  if (!tools || tools.root !== path.resolve(serverPath())) {
    const backup = new ServerBackup(serverPath(), { notify: status => send('server:task', status) });
    tools = { root: path.resolve(serverPath()), config: new ServerConfig(serverPath()), backup };
  }
  return tools;
}

async function clientInfo() {
  const folder = gamePath();
  const installed = !!folder && !!(await statOrNull(path.join(folder, config.game.clientExecutable)).catch(() => null))?.isFile();
  return {
    path: folder, installed, running: !!game, executable: config.game.clientExecutable, realmlist: realmlist(),
    version: installed && updater ? await updater.installedVersion(folder) : '',
    progress: updater?.status || { phase: 'idle', message: '' },
    updatesEnabled: !!updater,
  };
}

// A CoA patch of the game since its tables were extracted for this server: read at most every 10 minutes
// (names, sizes and dates of the game archives). Only for data the launcher extracted itself.
let clientDrift = { key: '', at: 0, changed: false };
async function assemblyInfo(folder) {
  const asm = assembler.state(folder);
  // The game the data were taken from (the Game folder of the settings is often empty on a server-only PC).
  const client = [asm.client, gameDataPath()].find(item => item && fs_exists(item)) || '';
  if (!client || !asm.extracted || asm.needed) return { ...asm, clientChanged: false };
  const key = `${path.resolve(folder)}|${path.resolve(client)}`;
  if (clientDrift.key !== key || Date.now() - clientDrift.at > 10 * 60 * 1000) clientDrift = { key, at: Date.now(), changed: await assembler.clientChanged(folder, client) };
  // Files the player changed and chose to keep: no banner while they stay as kept (a reminder in Verification).
  // Screenshot tours: the banner of a changed game, without touching the game.
  if (smokeDir && process.env.COA_SMOKE_CLIENT_CHANGED) clientDrift.changed = true;
  const kept = clientDrift.changed && assembler.clientKept(folder, client);
  return { ...asm, clientChanged: clientDrift.changed && !kept, clientKept: kept, client };
}

// The world reads the navigation maps as bots need them and keeps those it read: maps finished after it started
// are all in use only after a restart. Started = the process time the repack's supervisor wrote (.state/world.json).
function mmapsNeedRestart(folder, asm) {
  if (!asm.applies || !asm.mmaps?.complete || asm.mmaps.running) return false;
  try {
    const finished = require('node:fs').statSync(path.join(folder, 'Data', 'mmaps')).mtimeMs;
    const record = JSON.parse(require('node:fs').readFileSync(path.join(folder, '.state', 'world.json'), 'utf8'));
    if (!record?.pid || !record.created) return false;
    process.kill(Number(record.pid), 0);
    const started = Number(record.created) / 10000 - 11644473600000;
    return started < finished;
  } catch { return false; }
}

// The bots' navigation maps we publish (manifest.json signed, one zip per map), read at most every 30 minutes.
let mmapsList = { at: 0, data: null };
async function publishedMmaps() {
  if (!config.server?.mmapsUrl) return null;
  if (mmapsList.data && Date.now() - mmapsList.at < 30 * 60 * 1000) return mmapsList.data;
  const { data } = await fetchSigned(new URL('manifest.json', config.server.mmapsUrl), { key: config.keys.server, fetchImpl: netFetch, signal: AbortSignal.timeout(20000), maxBytes: 1024 * 1024, redirect: 'follow' });
  if (data?.format !== 1 || !data.maps || typeof data.maps !== 'object') throw new Error('The list of navigation maps is malformed.');
  mmapsList = { at: Date.now(), data };
  return data;
}
// Only an assembler that knows the command (packages from 2.8.1 on).
function canFetchMmaps(folder) {
  try { return require('node:fs').readFileSync(path.join(folder, 'Assembler', 'coa_assemble.py'), 'utf8').includes('mmaps-fetch'); } catch { return false; }
}
// The maps whose maps/vmaps here are those we built them from are downloaded; the others stay to be built here.
async function downloadMmaps(folder, onEvent) {
  const data = await publishedMmaps();
  if (!data) return false;
  const file = path.join(folder, '.state', 'mmaps-manifest.json');
  await fs.mkdir(path.dirname(file), { recursive: true });
  await fs.writeFile(file, JSON.stringify(data));
  // The assembler says how far it is between two maps only; a large map (150 MB) would show 0 % for a minute, so
  // the bytes of the map being downloaded (its .part file) are added every second and a half.
  const known = { done: 0, total: 0, text: '' };
  const cache = path.join(folder, 'Data', '.work-mmaps-download');
  const live = setInterval(async () => {
    if (!known.total) return;
    const names = await fs.readdir(cache).catch(() => []);
    const sizes = await Promise.all(names.filter(name => name.endsWith('.part')).map(name => fs.stat(path.join(cache, name)).then(stat => stat.size, () => 0)));
    // Never backwards: a map just finished is no longer a .part, and not yet counted by the assembler.
    known.shown = Math.max(known.shown || 0, Math.min(known.total, known.done + sizes.reduce((sum, size) => sum + size, 0)));
    onEvent({ event: 'progress', step: 'mmaps-fetch', done: known.shown, total: known.total, text: known.text });
  }, 1500);
  try {
    await assembler.fetchMmaps(folder, file, config.server.mmapsUrl, event => {
      if (event.event === 'progress') {
        Object.assign(known, { done: event.done || 0, total: event.total || 0, text: event.text || '' });
        known.shown = Math.max(known.shown || 0, known.done);
        onEvent({ ...event, done: known.shown });
      } else if (event.event === 'log') onEvent(event);
    });
  } finally { clearInterval(live); await fs.rm(file, { force: true }); }
  return true;
}
let mmapsFetching = false;

async function serverInfo() {
  if (!config.server) return null;
  const folder = serverPath();
  const found = serverControl();
  //By leewheel 20261208 bug_192 下面 realmsOn 和 realms 原来各调一次 realms.status()：同一次 serverInfo() 里
  // 要跑两遍 netstat + tasklist（首页每 5~10 秒刷一次，纯属白烧，国度的归属判定也白算两遍）。
  // 一次读回来两个字段共用。注意 status() 现在还会算国度的内存（见 realms.cjs），更不该读两遍。
  const realmList = folder ? (await realms.status(folder, { live: false }).catch(() => ({ realms: [] }))).realms : [];
  //End By leewheel
  return {
    path: folder,
    installed: !!folder && !!(await statOrNull(path.join(folder, config.server.requiredExecutable)).catch(() => null)),
    version: await coreVersionLabel(folder),
    progress: repackUpdater?.status || { phase: 'idle' },
    updatesEnabled: !!repackUpdater,
    services: found ? await found.status() : config.server.services.map(service => ({ id: service.id, name: service.name, port: service.port, state: 'unknown' })),
    ports: folder ? inspectRepack(folder).ports : null,
    details: folder ? inspectRepack(folder) : null,
    // A package without game data: what the assembler still has to do here (data from the client, database, mmaps).
    assembly: folder ? await assemblyInfo(folder) : { applies: false },
    mmapsRestart: folder ? mmapsNeedRestart(folder, assembler.state(folder)) : false,
    driveBus: folder ? await driveBus(folder) : '',
    bots: bots ? { name: config.server.bots.name, description: config.server.bots.description, ...(await bots.info(folder)) } : null,
    //By leewheel 2026-11-02 发布版：机器人模块直接编译在核心里（没有单独的 CoA Bots 包），页面显示“核心已内置”
    botsBuiltIn: !!folder && !config.server.bots && fs_exists(path.join(folder, 'configs', 'modules', 'playerbots.conf')),
    //By leewheel 2026-11-03 机器人版本：读 playerbots.conf 固定行（打包时由 sync-bot-version.cjs 写入）
    botVersion: folder ? playerbotsConfVersion(folder) : '',
    //By leewheel 2026年11月8日 玩家判断“到底更新成功没有”的唯一依据：最近一次成功更新的版本与时间。
    // 核心那栏原来读的是 Settings/repack.json 的 coreVersion（打包时写死，更新包不会改），
    // 所以永远显示 coa-publish-20261103；这里改成读 .coa-launcher/last-update.json。
    // ⚠️ 本文件的 fs 是 node:fs/promises，**没有 readFileSync**：用同步 API 会抛 TypeError
    // 又被 catch 吞掉，lastUpdate 恒为 null —— 我已经踩过一次（老大截图：更新完核心还是旧号）。
    lastUpdate: (() => {
      try {
        const file = path.join(launcherRootFolder(), '.coa-launcher', 'last-update.json');
        const data = JSON.parse(require('node:fs').readFileSync(file, 'utf8'));
        return { version: String(data.version || ''), at: String(data.at || ''), sql: Array.isArray(data.sql) ? data.sql.length : 0 };
      } catch { return null; }
    })(),
    //By leewheel 2026年11月6日 内置机器人的“重建机器人”也要能用：没有外部命令时走模块自带的一次性删除开关
    canPurgeBots: !!config.server.commands.purgeBots || builtInBots(folder),
    // The extra realms whose world runs or starts: the home page counts the server as running with them alone.
    //By leewheel 20261208 bug_192 把国度的内存也带给首页信息条（realms.status() 现在自己算好），
    // 否则信息条上只有 MySQL 和登录服有数字，正在跑的国度反而没有，玩家以为它没起来。
    //By leewheel 2026年12月8日 老大：「我在国度里勾选了什么，信息条就该显示什么国度，不要始终显示 CoA」。
    // 原来只收 running/starting：国度刚点启动、正在排队（queued）或勾了「随服务器启动」还没轮到它时，
    // 这里空着，信息条就只剩 CoA 那条误判出来的加载灯。现在把这些"玩家已经勾了、马上要起"的国度也带上，
    // 界面按勾选显示国度，CoA 那条由 serviceChips() 判断为陪衬后藏掉。
    realmsOn: realmList.filter(realm => ['running', 'starting', 'queued'].includes(realm.state) || (realm.autostart && realm.state !== 'absent' && realm.state !== 'disabled')).map(realm => ({ key: realm.key, state: realm.state, memory: realm.memory || 0 })),
    //End By leewheel
    //End By leewheel
    //By leewheel 2026年11月19日 首页把**每一个**国度都列出来（含未创建/已关闭/停止），点一下进国度页。
    // 只读文件、不连库（live:false），不会拖慢首页。
    realms: realmList
      .filter(realm => realm.state !== 'absent')
      .map(realm => ({ key: realm.key, name: realm.name || '', state: realm.state, worldPort: realm.worldPort })),
  };
}

// The launcher, system folders and the user's own folders are never valid game or server folders.
function assertFolder(folder) {
  const target = path.resolve(folder).toLowerCase();
  //By leewheel 2026-11-02 发布版自带的 Client\、Server\ 就在启动器目录内，必须放行
  if (isPublishedFolder(folder)) return;
  const launcherRoot = path.resolve(app.isPackaged ? path.dirname(app.getPath('exe')) : path.join(__dirname, '..')).toLowerCase();
  const forbidden = [path.parse(target).root, app.getPath('home'), app.getPath('desktop'), app.getPath('documents'), process.env.WINDIR, process.env.ProgramFiles, process.env['ProgramFiles(x86)'], app.getPath('userData')]
    .filter(Boolean).map(item => path.resolve(item).toLowerCase());
  if (forbidden.includes(target)) throw new Error('Choose a dedicated folder, for example C:\\Games\\Conquest.');
  if (target === launcherRoot || target.startsWith(launcherRoot + path.sep) || launcherRoot.startsWith(target + path.sep)) throw new Error('The game cannot live inside the launcher folder.');
}

// MySQL and the worldserver need a disk of this PC: on a network drive (a NAS, \\server\share) they lose or lock their files.
async function assertLocalDrive(folder) {
  const target = path.resolve(folder);
  const network = 'The server needs a disk of this PC: a network drive (NAS, shared folder) breaks MySQL. Choose a folder on C: or another local disk.';
  if (target.startsWith('\\\\')) throw new Error(network);
  const letter = /^[A-Za-z]:/.test(target) ? target[0] : '';
  if (!letter) return;
  const type = await new Promise(resolve => require('node:child_process').execFile('powershell.exe', ['-NoProfile', '-Command', `[System.IO.DriveInfo]::new('${letter}').DriveType`], { windowsHide: true, timeout: 15000 }, (error, out) => resolve(error ? '' : String(out).trim())));
  if (type === 'Network') throw new Error(network);
}

// The bus of the server's disk (USB for an external drive, where MySQL can freeze): read once per drive letter.
//By leewheel 2026-11-02 改成不阻塞：第一次查询在后台进行（PowerShell 要几秒），期间返回空值，首页不会为空等它
const driveBuses = new Map();
function driveBus(folder) {
  const letter = /^[A-Za-z]:/.test(path.resolve(folder)) ? path.resolve(folder)[0].toUpperCase() : '';
  if (!letter) return Promise.resolve('');
  const known = driveBuses.get(letter);
  if (known?.value !== undefined) return Promise.resolve(known.value);
  if (!known) {
    const entry = { value: undefined };
    driveBuses.set(letter, entry);
    require('node:child_process').execFile('powershell.exe', ['-NoProfile', '-Command', `(Get-Partition -DriveLetter ${letter} | Get-Disk).BusType`], { windowsHide: true, timeout: 15000 }, (error, out) => { entry.value = error ? '' : String(out).trim(); });
  }
  return Promise.resolve('');
}

// With the bots comes their in-game addon (SquidBots Lite): installed once per game folder, when both the
// bots and the game are there. A player who removes it later is not asked again.
async function offerBotsAddon() {
  const id = config.server?.bots?.addon;
  if (!id || !addons || !bots || game || busyFiles || updater?.busy) return '';
  const info = await clientInfo();
  if (!info.installed || !serverPath() || !(await bots.info(serverPath())).installed) return '';
  const marker = await safePath(info.path, '.coa-launcher/bots-addon.json', { internal: true });
  if (await statOrNull(marker)) return '';
  const pkg = (await addons.list(info.path)).packages.find(item => item.id === id);
  if (!pkg) return '';
  let installed = '';
  if (pkg.status === 'available') {
    busyFiles = true;
    try { await addons.install(info.path, [id]); installed = pkg.name; } finally { busyFiles = false; }
  }
  await fs.mkdir(path.dirname(marker), { recursive: true });
  await fs.writeFile(marker, JSON.stringify({ addon: id, at: new Date().toISOString() }));
  return installed;
}

async function exclusiveFiles(action) {
  if (busyFiles || updater?.busy) throw new Error('Another file operation is running. Wait for it to finish.');
  if (game) throw new Error('Close the game first.');
  busyFiles = true;
  try { await requireGameClosed(config.game.processNames, gamePath()); return await action(); }
  finally { busyFiles = false; }
}

async function gameFolder() {
  const info = await clientInfo();
  if (!info.installed) throw new Error('Install or locate the game first.');
  return info.path;
}

//By leewheel 20261212 启动即自救：旧版启动器注入 MPQ 时把档头的高位块表偏移留在了旧位置，
// 客户端读档直接报"文件损坏"，整个整合包起不来（2026-12-12 线上实弹）。
// 这里在后台静默扫一遍客户端 Data，只把错的那个 8 字节归零 —— 不读清单、不动任何条目内容，
// 也不阻塞界面；没装游戏、缺组件、修不了，全部静默跳过，不影响启动。
async function autoHealMpq() {
  if (smokeDir) return;   // 冒烟测试不碰玩家文件
  try {
    const folder = await gameFolder();
    const doctor = require('./mpq-doctor.cjs');
    const healed = await doctor.healHeaders(path.join(folder, 'Data'));
    if (healed.length) console.log('[mpq] 已自动修正档头偏移：' + healed.join('、'));
  } catch { /* 没装游戏或缺 mpqtool.exe 都不影响启动 */ }
}

// Is the realm the player chose answering? (its login port, 3724 unless the address says otherwise)
function probe(address) {
  const [host, port] = address.split(':');
  return new Promise(resolve => {
    const socket = netSocket.connect({ host, port: Number(port) || 3724, timeout: 1500 });
    const done = ok => { socket.destroy(); resolve(ok); };
    socket.once('connect', () => done(true));
    socket.once('timeout', () => done(false));
    socket.once('error', () => done(false));
  });
}

function publicConfig() {
  return {
    appName: config.appName,
    edition: config.edition,
    hasFeed: !!config.feedUrl,
    hasMmaps: !!config.server?.mmapsUrl,
    // The repack updater: core, bots and addon come from one signed update; the old bots channel is not offered.
    hasUpdates: !!config.server?.updatesUrl,
    hasBeta: !!config.server?.betaUpdatesUrl,
    hasMultirace: !!config.server?.multirace,
    hasTestChannel: !!(config.game.testManifestUrl || config.server?.testManifestUrl || config.server?.bots?.testManifestUrl),
    game: { name: config.game.name, realmlists: config.game.realmlists, updatesOnly: config.game.updatesOnly, baseClient: config.game.baseClient ? { note: config.game.baseClient.note } : null, hasClient: !!config.game.manifestUrl, hasAddons: !!config.game.addonCatalogUrl, signed: !!config.keys.game },
    server: config.server ? { repackSource: config.server.repackSource, repackSourceUrl: !!config.server.repackSourceUrl, hosted: !!config.server.manifestUrl, description: config.server.description, hasBots: !!config.server.bots, botsName: config.server.bots?.name || '' } : null,
    discord: !!config.discordUrl,
  };
}

// MySQL started only for one operation on a stopped server (a backup, the SQL console, the characters, the network
// choice, the bots installer, the preparation...) is stopped again when it ends, so the home page never shows
// « 1 service of 3 running » that the player did not start. Left as it was when it already ran, or when a world,
// the authserver or a realm runs.
const mysqlState = async () => (serverControl() ? await serverControl().status().catch(() => []) : []);
const anyRealmRunning = async () => (serverPath() ? (await realms.status(serverPath(), { live: false })).realms.some(realm => ['running', 'starting'].includes(realm.state)) : false);
const lendMysql = mysqlLender({ status: mysqlState, start: async id => { await serverControl()?.start(id); }, stopAll: async () => { await serverControl()?.stopAll(); }, realmRunning: anyRealmRunning });
// The same, for an operation that starts MySQL by itself (the assembler, the repack's scripts).
const afterMysql = mysqlLender({ status: mysqlState, start: async () => {}, stopAll: async () => { await serverControl()?.stopAll(); }, realmRunning: anyRealmRunning });
const LENDS_MYSQL = new Set(['chars:list', 'chars:export', 'chars:import', 'sql:run', 'backup:create', 'backup:restore', 'bots:install', 'transfer:realmList', 'transfer:plan', 'transfer:run', 'transfer:list', 'transfer:restore']);
const LEAVES_MYSQL = new Set(['network:save']);

function handle(channel, action) {
  ipcMain.handle(channel, async (event, ...args) => {
    // Only the launcher page itself may call in.
    if (!window || event.sender !== window.webContents || event.senderFrame !== window.webContents.mainFrame || event.senderFrame.url !== APP_URL) return { ok: false, error: 'Request refused.' };
    const run = LENDS_MYSQL.has(channel) && serverControl() ? () => lendMysql(() => action(...args)) : LEAVES_MYSQL.has(channel) && serverControl() ? () => afterMysql(() => action(...args)) : () => action(...args);
    try { return { ok: true, value: await run() }; }
    catch (error) { return { ok: false, error: error.message || 'Something went wrong.', code: error.code, folders: error.folders }; }
  });
}

function registerIpc() {
  //By leewheel 2026-11-05 smoke 测试跑在临时英文目录、也没有 Client/Server，不能让启动告警干扰截图测试
  //By leewheel 20261206 bootstrap 是首屏唯一阻塞项，单独计时：clientInfo 与 startupLayout 各自多久。
  handle('bootstrap', async () => {
    const t0 = Date.now();
    const client = await clientInfo();
    const t1 = Date.now();
    const layout = smokeDir ? { chinesePath: false, badFolders: [] } : startupLayout();
    const t2 = Date.now();
    launcherLog(`[boot] bootstrap clientInfo ${t1 - t0}ms / startupLayout ${t2 - t1}ms / 合计 ${t2 - t0}ms`);
    //By leewheel 2026年12月9日 老大实弹：「国度」标签在启动后有十几秒不出现，看着像被删了。
    // 它原来要等 realms:status（带 live 统计，最慢十几秒）才渲染，而首屏早就在等 bootstrap。
    // 这里只做一次极廉价的文件判断（服务器目录里有没有国度定义），首帧就能决定标签显隐，
    // 等 realms 状态回来再以它为准。读不到就返回 false，绝不让首屏卡在这上面。
    const realmsPresent = (() => {
      const folder = serverPath();
      if (!folder) return false;
      try {
        // ⚠️ 本文件的 fs 是 node:fs/promises，没有 readdirSync/existsSync，必须显式取同步模块
        const sync = require('node:fs');
        const dir = path.join(folder, 'Royaumes');
        return sync.readdirSync(dir, { withFileTypes: true }).some(entry => {
          if (!entry.isDirectory()) return false;
          return sync.existsSync(path.join(dir, entry.name, 'realm.json'));
        });
      } catch { return false; }
    })();
    //End By leewheel
    return { config: publicConfig(), settings, client, version: appVersion(), launcherUpdate: launcherUpdates.status, smoke: !!smokeDir, whatsNew: whatsNew(), layout, realmsPresent };
  });
  //End By leewheel
  //By leewheel 2026年11月7日 端口检查与强制关闭（启动器启动时自动扫一次，界面给按钮）
  handle('ports:scan', async () => (serverControl() ? serverControl().scanPorts() : []));
  handle('ports:kill', async port => (serverControl() ? serverControl().killPortOwner(Number(port)) : null));
  //By leewheel 2026年11月16日 「By Me Some Token」：每次调用都现画一张二维码（PNG data URL），
  // 界面不落地任何图片文件，也就不存在“把老截图打进包里”这回事。
  //By leewheel 2026年11月17日 二维码内容改成“扫码看这段话”。第一版把中文直接塞进二维码，
  // 微信扫出来只说「不支持显示二维码中的文字」，所以改成指向仓库里的 TOKEN.md 页面（见 payment.cjs 的 QR_URL）。
  handle('token:qr', async () => ({ dataUrl: await payment.qrDataUrl(), url: payment.QR_URL, text: payment.QR_TEXT }));
  //By leewheel 2026年11月17日 「可以」之后出的**收款码**（wxp:// 微信个人收款码），与第一屏那个码是两份内容。
  handle('token:pay', async () => ({ dataUrl: await payment.payQrDataUrl(), url: payment.PAY_URL }));
  //End By leewheel
  handle('whatsnew:seen', async () => { await persist({ ...settings, lastSeenVersion: appVersion() }); return true; });
  handle('window', action => {
    if (action === 'minimize') window.minimize();
    else if (action === 'maximize') window.isMaximized() ? window.unmaximize() : window.maximize();
    else if (action === 'close') window.close();
  });
  handle('settings:save', async patch => {
    if (!patch || typeof patch !== 'object') throw new Error('Invalid settings.');
    const next = { ...settings };
    for (const key of ['language', 'theme', 'channel', 'startPage', 'realmlist', 'minimizeOnLaunch', 'reduceMotion', 'autoCheckAddons', 'betaUpdates', 'hideCloseNotice', 'trayOnClose', 'notifications', 'startWithWindows', 'startServerOnOpen', 'restartWorldOnCrash', 'dailyBackup']) if (Object.hasOwn(patch, key)) next[key] = patch[key];
    // Start with Windows: the launcher opens in the background (in the notification area) at logon.
    if (Object.hasOwn(patch, 'startWithWindows') && app.isPackaged) app.setLoginItemSettings({ openAtLogin: patch.startWithWindows === true, args: ['--hidden'] });
    const switching = Object.hasOwn(patch, 'channel') && patch.channel !== settings.channel;
    if (switching && (busyFiles || upgradeState.running || updater?.busy || repackUpdater?.busy || bots?.updater.busy || bots?.child)) throw new Error('Wait for the current operation to finish.');
    const saved = await persist(next);
    if (switching) createUpdaters();
    return saved;
  });
  handle('realm:probe', async () => ({ address: realmlist(), online: await probe(realmlist()) }));

  // ---- the game ----
  handle('client:info', clientInfo);
  handle('client:locate', async () => {
    const result = smokeDir && process.env.COA_SMOKE_GAME_DIR ? { filePaths: [process.env.COA_SMOKE_GAME_DIR] } : await dialog.showOpenDialog(window, { title: `定位你的游戏目录（内含 ${config.game.clientExecutable}）`, properties: ['openDirectory'], defaultPath: gamePath() || undefined });
    if (result.canceled || !result.filePaths[0]) return null;
    const folder = path.resolve(result.filePaths[0]);
    assertFolder(folder);
    if (!(await statOrNull(path.join(folder, config.game.clientExecutable)))?.isFile()) throw new Error(`This folder does not contain ${config.game.clientExecutable}.`);
    await safePath(folder, 'Interface/AddOns/.probe', { internal: true });
    await saveInstallPath('game', folder);
    return clientInfo();
  });
  handle('client:chooseInstall', async () => {
    if (config.game.updatesOnly) throw new Error('This launcher only updates an existing game: download the game first, then show its folder.');
    const result = await dialog.showOpenDialog(window, { title: '选择游戏安装目录', properties: ['openDirectory', 'createDirectory'], defaultPath: gamePath() || 'C:\\' });
    if (result.canceled || !result.filePaths[0]) return null;
    const folder = path.resolve(result.filePaths[0]);
    assertFolder(folder);
    const entries = await fs.readdir(folder);
    if (entries.length && !entries.some(name => name.toLowerCase() === config.game.clientExecutable.toLowerCase() || name === '.coa-launcher')) throw new Error(`Choose an empty folder, or an existing game folder containing ${config.game.clientExecutable}.`);
    if (serverPath() && path.resolve(serverPath()).toLowerCase() === folder.toLowerCase()) throw new Error('The server and the game need two different folders.');
    await saveInstallPath('game', folder);
    return clientInfo();
  });
  handle('client:check', async force => {
    if (!updater) return { needsUpdate: false, disabled: true };
    if (busyFiles) throw new Error('Another file operation is running.');
    return updater.check(gamePath(), { force: force === true, components: settings.components.game });
  });
  handle('client:update', async force => {
    //By leewheel 2026年11月9日 客户端更新同样过闸门：新包的文件布局要靠新版启动器落地
    await assertLauncherFresh();
    if (!updater) throw new Error('No game release is configured.');
    if (!gamePath()) throw new Error('Choose a folder for the game first.');
    if (busyFiles) throw new Error('Another file operation is running.');
    if (game) throw new Error('Close the game first.');
    if (config.game.updatesOnly && !(await statOrNull(path.join(gamePath(), config.game.clientExecutable)))?.isFile()) throw new Error(`This folder does not contain ${config.game.clientExecutable}.`);
    busyFiles = true;
    let result;
    try {
      await clientTools.backupSettings(gamePath(), { automatic: true }).catch(() => null);
      result = await updater.update(gamePath(), { force: force === true, components: settings.components.game });
      await configureRealmlist(gamePath(), realmlist());
    } finally { busyFiles = false; }
    const addonInstalled = await offerBotsAddon().catch(() => '');
    return { ...result, client: await clientInfo(), addonInstalled };
  });
  handle('client:pause', () => updater?.cancel());
  handle('client:components', async choice => {
    if (!choice || typeof choice !== 'object') throw new Error('Invalid selection.');
    await persist({ ...settings, components: { ...settings.components, game: choice } });
    return settings.components.game || {};
  });
  handle('client:settingsBackups', async () => clientTools.listSettingsBackups(await gameFolder()));
  handle('client:backupSettings', async () => {
    const result = await clientTools.backupSettings(await gameFolder());
    if (!result) throw new Error('This game folder has no WTF folder yet: start the game once.');
    return result;
  });
  handle('client:restoreSettings', async id => exclusiveFiles(async () => clientTools.restoreSettings(await gameFolder(), text(id, 40))));
  handle('client:clearCache', async () => exclusiveFiles(async () => clientTools.clearCache(await gameFolder())));
  handle('client:openFolder', async () => {    if (!gamePath()) throw new Error('No game folder selected yet.');
    const error = await shell.openPath(gamePath());
    if (error) throw new Error(error);
  });
  handle('game:launch', async () => {
    const info = await clientInfo();
    if (!info.installed) throw new Error('Install or locate the game first.');
    if (game) throw new Error('The game is already running.');
    await requireGameClosed(config.game.processNames, info.path).catch(() => { throw new Error('The game is already running from this folder.'); });
    if (busyFiles || updater?.busy) throw new Error('Wait for the current update to finish.');
    await configureRealmlist(info.path, realmlist());
    game = await launch(info.path, config.game.clientExecutable, () => { game = null; send('game:exit'); });
    if (settings.minimizeOnLaunch && !smokeDir) window.minimize();
    return { running: true };
  });

  // ---- addons ----
  handle('addons:list', async force => {
    if (!addons) return { packages: [], others: [], disabled: true };
    const info = await clientInfo();
    return addons.list(info.installed ? info.path : '', force === true);
  });
  handle('addons:install', async (ids, replaceManual) => exclusiveFiles(async () => {
    if (!addons) throw new Error('No addon catalog is configured.');
    if (!Array.isArray(ids) || !ids.length || ids.length > 200 || ids.some(id => typeof id !== 'string')) throw new Error('Invalid addon selection.');
    const folder = await gameFolder();
    await clientTools.backupSettings(folder, { automatic: true }).catch(() => null);
    return addons.install(folder, ids, { replaceManual: replaceManual === true, onProgress: (done, total) => send('addons:progress', { done, total }) });
  }));
  handle('addons:uninstall', async id => exclusiveFiles(async () => addons.uninstall(await gameFolder(), text(id, 80))));
  handle('addons:openFolder', async () => {
    const folder = await safePath(await gameFolder(), 'Interface/AddOns', { internal: true });
    await fs.mkdir(folder, { recursive: true });
    const error = await shell.openPath(folder);
    if (error) throw new Error(error);
  });

  // ---- local server ----
  const requireServer = () => { if (!config.server) throw new Error('No local server is configured.'); };
  const requireControl = () => { const found = serverControl(); if (!found) throw new Error('Choose the server folder first.'); return found; };
  //By leewheel 2026年11月9日 服务起不来时的完整原因诊断（老大要求：主页出现醒目按钮 → 弹窗说清具体错误）。
  // 只读：读日志尾部、查端口归属、看文件在不在，不动任何东西。界面上「为什么起不来」弹窗调这个。
  handle('server:diagnose', async () => {
    const control = serverControl();
    if (!control) throw new Error('还没有选择服务器目录');
    return require('./diagnostics.cjs').diagnoseAll(control, { lastExits: control.lastExits || new Map() });
  });
  handle('repack:info', serverInfo);
  handle('news:list', async () => {
    const out = [];
    for (const [area, source] of [['client', updater], ['server', repackUpdater], ['bots', bots?.updater]]) {
      if (!source) continue;
      try { const release = await source.peek(); out.push({ area, version: release.version, publishedAt: release.publishedAt, notes: release.notes, files: release.files, bytes: release.bytes }); } catch {}
    }
    const botsNews = out.find(item => item.area === 'bots');
    if (botsNews && serverPath()) {
      try {
        const text = await fs.readFile(path.join(serverPath(), config.server.bots.folder, 'CHANGELOG.md'), 'utf8');
        const sections = text.split(/^(?=## )/m).filter(part => part.startsWith('## '));
        if (sections[0]) botsNews.changelog = sections[0].slice(0, 12000);
      } catch {}
    }
    return out;
  });
  // ---- verification of the server (core, bots, services, database, files)
  handle('verify:run', async deep => {
    if (!config.server || !serverPath()) throw new Error('Choose the server folder first.');
    if (deep === true && (busyFiles || upgradeState.running)) throw new Error('Another file operation is running.');
    if (deep === true) busyFiles = true;
    try {
      const found = serverControl();
      const checks = await runChecks({ root: serverPath(), inspect: inspectRepack, control: found, backup: serverTools().backup, repack: repackUpdater, botsPackage: bots, deep: deep === true });
      // The bots' navigation maps, built once from the player's game: rebuilt only on demand (bots walking oddly).
      const asm = assembler.state(serverPath());
      if (asm.applies && !asm.needed && asm.mmaps.done > 0) checks.push({ group: 'bots', id: 'bots.mmaps', state: 'info', data: { done: asm.mmaps.done, total: asm.mmaps.total || asm.mmaps.done }, action: asm.mmaps.running ? '' : 'mmaps-rebuild' });
      // A newer set of our navigation maps than the one here (or than maps built here): offered, never forced.
      if (asm.applies && !asm.needed && canFetchMmaps(serverPath())) {
        const published = await publishedMmaps().catch(() => null);
        if (published?.version && published.version !== asm.mmaps.published) checks.push({ group: 'bots', id: 'bots.mmapsUpdate', state: 'info', data: { version: published.version }, action: asm.mmaps.running || mmapsFetching ? '' : 'mmaps-update' });
      }
      // Game files modified and kept by the player: the server data do not match them.
      const drift = asm.applies && !asm.needed ? await assemblyInfo(serverPath()) : null;
      if (drift?.clientKept) checks.push({ group: 'core', id: 'client.kept', state: 'warn', data: {}, action: 'assemble-refresh' });
      // The map data (tables, terrain, vmaps) taken again from the game: after a game patch with a new zone.
      else if (drift) checks.push({ group: 'bots', id: 'data.refresh', state: drift.clientChanged ? 'warn' : 'info', data: {}, action: asm.mmaps.running ? '' : 'assemble-refresh' });
      return { checks, summary: summary(checks), at: new Date().toISOString(), deep: deep === true };
    } finally { if (deep === true) busyFiles = false; }
  });
  // A safe fix from the list of known problems, then the quick checks again.
  handle('verify:fix', async id => {
    const fix = FIXES[text(id, 40)];
    if (!fix) throw new Error('Unknown fix.');
    if (!config.server || !serverPath()) throw new Error('Choose the server folder first.');
    if (busyFiles || upgradeState.running) throw new Error('Another operation is running.');
    const found = serverControl();
    await fix({ root: serverPath(), control: found, mysqlQuery: sql => serverTools().backup.query(sql) });
    const checks = await runChecks({ root: serverPath(), inspect: inspectRepack, control: found, backup: serverTools().backup, repack: repackUpdater, botsPackage: bots });
    return { checks, summary: summary(checks), at: new Date().toISOString(), deep: false };
  });
  // For the support: RELEASE.json and CoA-Bots\release.json, as the first answer on Discord always asks.
  handle('verify:versions', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const info = inspectRepack(serverPath());
    const read = async file => { try { return JSON.parse((await fs.readFile(path.join(serverPath(), file), 'utf8')).replace(/^\uFEFF/, '')); } catch { return null; } };
    const core = await read('RELEASE.json');
    const botsRelease = await read('CoA-Bots/release.json');
    const lines = [
      `启动器：${config.appName} ${appVersion()}`,
      `核心：${core?.releaseId || info.release || '?'}${core?.releaseDate ? `（${core.releaseDate}）` : ''}`,
      `核心文件：${repackUpdater ? (await repackUpdater.installedVersion(serverPath())) || '非启动器安装' : '-'}`,
      //By leewheel 2026-11-03 核心内置机器人时，版本从 playerbots.conf 固定行读出
      botsRelease ? `CoA Bots：${botsRelease.version}，适用于 ${botsRelease.release}${botsRelease.built ? `（构建于 ${botsRelease.built}）` : ''}` : `CoA Bots：未安装独立包（核心已内置机器人模块）${playerbotsConfVersion(serverPath()) ? `，机器人版本 v${playerbotsConfVersion(serverPath())}` : ''}`,
      `通道：${settings.channel}`,
    ];
    clipboard.writeText(lines.join('\n'));
    return lines.join('\n');
  });
  // ---- the SquidBots dashboard of the bots package
  handle('dashboard:status', () => dashboard.status(dashboardRoot()));
  handle('dashboard:start', async () => { if (!serverPath()) throw new Error('Choose the server folder first.'); return dashboard.start(dashboardRoot()); });
  handle('dashboard:stop', async () => { dashboard.stop(); return dashboard.status(dashboardRoot()); });
  handle('dashboard:open', async realm => {
    const status = await dashboard.status(dashboardRoot());
    if (!status.running) throw new Error('Start the dashboard first.');
    // The game folder chosen in "Your game" goes along (?client=), so the dashboard can fill it in (map extraction).
    const page = new URL(status.url);
    if (addonPath() && fs_exists(addonPath())) page.searchParams.set('client', addonPath());
    // A realm's card opens the dashboard on that realm (dashboard 2.8 and later; older ones ignore it).
    if (/^[a-z]{3,12}$/.test(String(realm || ''))) page.searchParams.set('realm', realm);
    // In the player's own browser (bookmarks, tabs); the launcher's window only if Windows cannot open one.
    try { await shell.openExternal(page.toString()); } catch { openDashboardWindow(page.toString()); }
  });
  //By leewheel 2026年12月2日 机器人仪表盘直接嵌在启动器窗口里看（老大 2026-12-02：不通过浏览器打开）。
  // 面板是 CoA-Bots 附带的本机 python 服务（默认 127.0.0.1:8088），iframe 嵌进来即可；
  // 会挡住嵌入的响应头（X-Frame-Options / CSP frame-ancestors）在 net-guard.cjs 里已对回环地址摘掉。
  // 没装面板、或者没启动时如实回报，前端据此给「启动面板」按钮，而不是给玩家一块白屏。
  handle('dashboard:embed', async realm => {
    const status = await dashboard.status(dashboardRoot());
    if (!status.available) return { available: false, running: false, url: '', reason: 'missing' };
    if (!status.running) return { available: true, running: false, url: '', reason: 'stopped', port: status.port || 0 };
    const page = new URL(status.url);
    // 与 dashboard:open 保持一致：带上「你的游戏」目录，面板的地图提取页面能直接填好
    if (addonPath() && fs_exists(addonPath())) page.searchParams.set('client', addonPath());
    // 某个国度的卡片点进来时按那个国度看（面板 2.8 起支持，旧版忽略这个参数）
    if (/^[a-z]{3,12}$/.test(String(realm || ''))) page.searchParams.set('realm', realm);
    return { available: true, running: true, url: page.toString(), port: status.port || 0, version: status.version || '' };
  });
  // ---- COA 数据信息（群友做的 COA 中文资料站，随启动器一起发，离线可看）
  //By leewheel 2026年12月2日 站点文件由 scripts/sync-coa-data.cjs 同步到 launcher/coa-data，
  // electron-builder 用 extraResources 原样打进安装包的 resources\coa-data（不进 asar，静态文件才能被直接读取）。
  handle('coa:data', () => {
    const root = coaDataRoot();
    const entry = path.join(root, 'index.html');
    return { available: fs_exists(entry), url: 'conquest://launcher/coa-data/index.html' };
  });
  // ---- who can join: this PC only, or other PCs (LAN / Internet)
  handle('network:get', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    return { network: await network.readNetwork(serverPath()), lan: network.lanAddresses(), ports: inspectRepack(serverPath()).ports };
  });
  handle('network:save', async value => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const result = await network.saveNetwork(serverPath(), { mode: text(value?.mode, 10), address: text(value?.address, 253), name: text(value?.name, 32) });
    return { ...result, running: (await serverControl().status()).some(service => service.state === 'running') };
  });
  handle('network:firewall', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const ports = inspectRepack(serverPath()).ports;
    const extra = (await realms.status(serverPath(), { live: false }).catch(() => ({ realms: [] }))).realms.map(realm => realm.worldPort).filter(Boolean);
    return network.openFirewall(serverPath(), { auth: ports.auth || 3724, world: ports.world || 8085, extra });
  });
  handle('updates:peek', () => (config.server ? peekUpdates({ folder: serverPath(), repack: repackUpdater, bots }) : { core: null, bots: null }));
  handle('repack:choose', async () => {
    requireServer();
    const result = smokeDir && process.env.COA_SMOKE_SERVER_DIR ? { filePaths: [process.env.COA_SMOKE_SERVER_DIR] }
      : await dialog.showOpenDialog(window, { title: '选择你的服务器目录', properties: ['openDirectory', 'createDirectory'], defaultPath: serverPath() || 'C:\\' });
    if (result.canceled || !result.filePaths[0]) return null;
    let folder = path.resolve(result.filePaths[0]);
    // The folder the zip was unpacked into often holds the repack one level down (CoA-Repack-Bots-2.0\…).
    if (!inspectRepack(folder).repack) {
      const inner = (await fs.readdir(folder, { withFileTypes: true }).catch(() => [])).filter(entry => entry.isDirectory()).map(entry => path.join(folder, entry.name)).filter(sub => inspectRepack(sub).repack);
      if (inner.length === 1) folder = inner[0];
    }
    // Only a complete repack is taken (an empty folder too, to install into). An update package or any other
    // folder is refused with what to choose instead.
    if (!inspectRepack(folder).repack && (await fs.readdir(folder).catch(() => [])).length) {
      const names = (await fs.readdir(folder).catch(() => [])).map(name => name.toLowerCase());
      const update = names.includes('update') || names.includes('payload') || /update/i.test(path.basename(folder)) || names.some(name => name.startsWith('coa-update-'));
      throw new Error(update
        ? 'This is an update package, not the full repack. Choose the folder of the full repack you unpacked (the one with Start_All_Server.bat, Core and mysql inside), or import the full repack zip.'
        : 'This folder is not a complete repack: choose the one with Start_All_Server.bat, Core and mysql inside (or an empty folder).');
    }
    assertFolder(folder);
    await assertLocalDrive(folder);
    if (gamePath() && path.resolve(gamePath()).toLowerCase() === folder.toLowerCase()) throw new Error('The server and the game need two different folders.');
    // The folder left and the one chosen both stay in the list of instances.
    settings.instances = [...new Set([serverPath(), folder].filter(Boolean).map(item => path.normalize(item)).concat(settings.instances))].slice(0, 12);
    await saveInstallPath('server', folder);
    return serverInfo();
  });
  // ---- instances: several server folders, one current. A new one starts in an empty folder; with
  // "other ports" it gets free ports so it can run next to the others.
  const remember = folder => { if (folder) settings.instances = [...new Set([path.normalize(folder), ...settings.instances])].slice(0, 12); };
  handle('instance:list', async () => {
    const current = serverPath() ? path.normalize(serverPath()) : '';
    const all = [...new Set([current, ...settings.instances].filter(Boolean))];
    return all.map(folder => { const info = inspectRepack(folder); return { path: folder, current: folder === current, exists: fs_exists(folder), repack: info.repack, release: info.release, bots: info.bots?.version || '', ports: info.ports }; });
  });
  handle('instance:create', async options => {
    requireServer();
    if (busyFiles || upgradeState.running) throw new Error('Another operation is running.');
    const result = await dialog.showOpenDialog(window, { title: '为新服务器选择一个空文件夹', properties: ['openDirectory', 'createDirectory'], defaultPath: serverPath() ? path.dirname(serverPath()) : 'C:\\' });
    if (result.canceled || !result.filePaths[0]) return null;
    const folder = path.resolve(result.filePaths[0]);
    assertFolder(folder);
    await assertLocalDrive(folder);
    if ((await fs.readdir(folder).catch(() => [])).length) throw new Error('Choose an empty folder: the new server is installed there.');
    let ports = null;
    if (options?.otherPorts === true) {
      // Ports nobody listens on and no other instance uses: 3307/3724/8085/3443 + n.
      const taken = new Set();
      for (const other of [serverPath(), ...settings.instances].filter(Boolean)) for (const port of Object.values(inspectRepack(other).ports || {})) if (port) taken.add(port);
      const { portOpen } = require('./dashboard.cjs');
      for (let step = 1; step < 40 && !ports; step++) {
        const candidate = { mysqlPort: 3307 + step, authPort: 3724 + step, worldPort: 8085 + step, raPort: 3443 + step };
        const values = Object.values(candidate);
        if (values.some(port => taken.has(port))) continue;
        if ((await Promise.all(values.map(port => portOpen(port)))).some(Boolean)) continue;
        ports = candidate;
      }
      if (!ports) throw new Error('No free set of ports was found.');
      // Settings/repack.json is only installed when missing: written now, it is the one the new server keeps.
      await fs.mkdir(path.join(folder, 'Settings'), { recursive: true });
      await fs.writeFile(path.join(folder, 'Settings', 'repack.json'), JSON.stringify({ ...ports, raUsername: 'local', raPassword: 'local' }, null, 4));
    }
    remember(serverPath());
    remember(folder);
    await saveInstallPath('server', folder);
    return { info: await serverInfo(), ports };
  });
  handle('instance:switch', async folder => {
    requireServer();
    if (busyFiles || upgradeState.running) throw new Error('Another operation is running.');
    const target = path.normalize(text(folder, 400));
    if (!settings.instances.includes(target)) throw new Error('Unknown instance.');
    remember(serverPath());
    await saveInstallPath('server', target);
    return serverInfo();
  });
  handle('instance:forget', async folder => {
    const target = path.normalize(text(folder, 400));
    if (serverPath() && path.normalize(serverPath()) === target) throw new Error('This is the current server.');
    await persist({ ...settings, instances: settings.instances.filter(item => item !== target) });
    return true;
  });
  // ---- a repack the player downloaded (Jealous's zip): checked, then unpacked into an empty folder
  let pendingImport = null;
  // The full repack from the feed: an empty folder chosen first, the zip downloaded (resumed, checked
  // by its sha256 from the signed feed), unpacked there, then removed. Every update comes after that.
  let installAbort = null;
  // The package of the feed downloaded and unpacked into an empty folder; the zip is not kept once unpacked (several GB).
  const installPackage = async target => {
    const entry = feed?.repack;
    if (!entry?.sha256 || !entry.bytes) throw new Error('The full server is not on the channel yet.');
    installAbort = new AbortController();
    const file = path.join(app.getPath('userData'), 'updates', `${entry.sha256}.zip`);
    try {
      await fs.mkdir(path.dirname(file), { recursive: true });
      await require('./downloader.cjs').downloadObject({ url: new URL(entry.url), size: entry.bytes, sha256: entry.sha256, destination: file, signal: installAbort.signal, fetchImpl: netFetch, redirect: 'follow', onBytes: have => send('repack:import', { phase: 'download', done: have, total: entry.bytes }) })
        .catch(error => { throw new Error(installAbort.signal.aborted ? 'Download stopped. It goes on from there next time.' : error.message); });
      const content = await repackImport.inspectZip(file);
      if (content.missing.length) throw new Error('This zip is not a full repack.');
      await repackImport.extractZip(file, target, { top: content.top, total: content.entries, onProgress: (done, total) => send('repack:import', { phase: 'extract', done, total }) });
      if (!inspectRepack(target).repack) throw new Error('The unpacked folder is not a complete repack.');
      await fs.rm(file, { force: true });
    } finally { installAbort = null; send('repack:import', { phase: 'idle' }); }
  };
  handle('repack:downloadInstall', async () => {
    requireServer();
    //By leewheel 2026年11月9日 首次安装整包也算“装包”，有新版启动器就先用新版
    await assertLauncherFresh();
    const entry = feed?.repack;
    if (!entry?.sha256 || !entry.bytes) throw new Error('The full server is not on the channel yet.');
    // This server comes without game data: it is prepared from the game, so the game folder comes first.
    if (!gameDataPath()) throw new Error('Choose your game folder first: the server takes its game data from it.');
    if (busyFiles || upgradeState.running || update.busy) throw new Error('Another operation is running.');
    const result = smokeDir && process.env.COA_SMOKE_IMPORT_DIR ? { filePaths: [process.env.COA_SMOKE_IMPORT_DIR] } : await dialog.showOpenDialog(window, { title: '为服务器选择一个空文件夹', properties: ['openDirectory', 'createDirectory'], defaultPath: 'C:\\' });
    if (result.canceled || !result.filePaths[0]) return null;
    const target = path.resolve(result.filePaths[0]);
    assertFolder(target);
    await assertLocalDrive(target);
    if ((await fs.readdir(target).catch(() => [])).length) throw new Error('Choose an empty folder: the new server is installed there.');
    // The bar shows at once: the folder checks and the first bytes take a few seconds.
    send('repack:import', { phase: 'download', done: 0, total: entry.bytes });
    busyFiles = true;
    try {
      await installPackage(target);
      await network.applyNetwork(target).catch(() => {});
      settings.instances = [...new Set([serverPath(), target].filter(Boolean).map(item => path.normalize(item)).concat(settings.instances))].slice(0, 12);
      await saveInstallPath('server', target);
    } finally { busyFiles = false; }
    // No game data in the package: it is taken from the player's client now (the folder stays installed if this fails).
    if (assembler.state(target).needed && gameDataPath()) await assembleServer().catch(error => send('assemble:progress', { event: 'error', message: error.message }));
    return serverInfo();
  });
  handle('repack:downloadCancel', () => { installAbort?.abort(); return true; });
  // ---- assembly of a data-free package from the player's client (see assembler.cjs)
  let assembling = false;
  // The preparation starts MySQL for the database and the bots: it is stopped again at the end if it was not running.
  const assembleServer = steps => afterMysql(() => assembleServerOnce(steps));
  // inside: run as one step of a reinstall, which holds the upgrade lock itself.
  const assembleServerOnce = async (steps, { inside = false } = {}) => {
    const folder = serverPath();
    if (!folder) throw new Error('Install the server first.');
    const client = gameDataPath() || (fs_exists(assembler.state(folder).client || '#') ? assembler.state(folder).client : '');
    if (!client) throw new Error('Show the launcher your game folder first (Play tab): the data comes from it.');
    if (assembling || busyFiles || (upgradeState.running && !inside) || update.busy) throw new Error('Another operation is running.');
    if (game) throw new Error('Close the game first.');
    assembling = true;
    assembler.busy.add(path.resolve(folder));
    await fixManage(folder).catch(() => {});
    try {
      // Only what is left (a run cut by a closed launcher goes on where it stopped; the extraction is not redone).
      const todo = steps || assembler.state(folder).missing;
      if (todo.length) {
        // The import of the world package: its tables counted every 20 s, and a warning when nothing moved for 15 min.
        let watch = null;
        const stopWatch = () => { clearInterval(watch); watch = null; };
        const onEvent = event => {
          const world = event.event === 'step' && event.step === 'db' && /world package/i.test(event.text || '');
          // The assembler of the 2.8 package says « about 2 min »: on most PCs it is longer.
          send('assemble:progress', world ? { ...event, text: 'Importing the public CoA world package (5 to 20 minutes, depending on the disk)' } : event);
          if (event.event !== 'step') return;
          if (world && !watch) {
            let last = { done: -1, total: 0 };
            let since = Date.now();
            watch = setInterval(async () => {
              const seen = await assembler.worldImport(folder);
              if (!watch) return;
              // MySQL not answering counts as not moving.
              if (seen && seen.done !== last.done) { last = seen; since = Date.now(); }
              const stuck = Date.now() - since > 15 * 60 * 1000;
              send('assemble:progress', { event: 'progress', step: 'db', done: Math.max(0, last.done), total: last.total || undefined,
                warning: stuck ? 'Nothing has moved for 15 minutes. A server folder on an external (USB) drive or an antivirus scanning MySQL can block it: close the launcher, move the server to an internal disk or allow its folder in the antivirus, then prepare again (the database starts over).' : '' });
            }, 20000);
          } else stopWatch();
        };
        // The last line of the tool at work (a map, a model, a table), so a long step is seen moving.
        const logs = path.join(folder, 'Assembler', 'logs');
        let shown = '';
        const detail = setInterval(async () => {
          const names = await fs.readdir(logs).catch(() => []);
          const found = (await Promise.all(names.filter(name => name.endsWith('.log')).map(async name => ({ name, at: (await statOrNull(path.join(logs, name)).catch(() => null))?.mtimeMs || 0 })))).sort((a, b) => b.at - a.at)[0];
          if (!found || Date.now() - found.at > 60000) return;
          const handle = await fs.open(path.join(logs, found.name), 'r').catch(() => null);
          if (!handle) return;
          try {
            const { size } = await handle.stat();
            const buffer = Buffer.alloc(Math.min(size, 4096));
            await handle.read(buffer, 0, buffer.length, size - buffer.length);
            const line = buffer.toString('utf8').split(/[\r\n]+/).map(item => item.trim()).filter(item => item && !item.startsWith('{') && !item.startsWith('}') && !item.startsWith('"')).pop() || '';
            if (line && line !== shown) { shown = line; send('assemble:progress', { event: 'detail', text: line.slice(0, 100) }); }
          } finally { await handle.close().catch(() => {}); }
        }, 3000);
        try { await assembler.assemble(folder, client, onEvent, todo); } finally { stopWatch(); clearInterval(detail); }
      }
      // The bots go in at once, on the new database.
      // A new database (first one, or one built again after a cut) needs them again even when their files are there.
      if (!steps && bots && (todo.includes('db') || !(await bots.info(folder)).installed)) {
        send('assemble:progress', { event: 'step', step: 'bots', text: 'Installing CoA Bots' });
        // Like « Install the bots »: the installer shipped in the package, on the repack's MySQL.
        if (!inspectRepack(folder).started) await requireControl().start('mysql');
        if (config.server?.updatesUrl) await bots.runInstaller(folder);
        else await bots.install(folder);
      }
      // The game the data came from is the game of this server: its addon (SquidBots Lite) goes in it now.
      if (!addonPath()) await saveInstallPath('addon', client);
      if (addonPath() && path.resolve(addonPath()).toLowerCase() === path.resolve(client).toLowerCase()) {
        send('assemble:progress', { event: 'step', step: 'bots', text: 'Installing the SquidBots Lite addon' });
        await addonSync.install(folder, client, path.join(app.getPath('userData'), 'addon-backups')).catch(error => send('assemble:progress', { event: 'log', text: `Addon not installed: ${error.message}` }));
      }
      // The bots' navigation maps: about an hour, in the background (they go on if the launcher closes). Built once:
      // taking the data again after a game patch never starts them over (Verification has a button for that).
      if (!steps) {
        // A new server downloads our navigation maps (minutes) instead of building them (hours on a small PC). A server
        // that has its own already keeps them; what does not match this game is built here afterwards, as before.
        if (config.server.mmapsUrl && assembler.state(folder).mmaps.done === 0 && canFetchMmaps(folder)) {
          send('assemble:progress', { event: 'step', step: 'mmaps', text: 'Downloading the navigation maps of the bots (about 1.9 GB)' });
          await downloadMmaps(folder, event => send('assemble:progress', event.event === 'progress' ? { ...event, step: 'mmaps' } : event))
            .catch(error => send('assemble:progress', { event: 'log', text: `Navigation maps not downloaded (${error.message}): they are built here.` }));
        }
        await assembler.startMmaps(folder);
      }
    } finally { assembling = false; assembler.busy.delete(path.resolve(folder)); send('assemble:progress', { event: 'idle' }); }
    return serverInfo();
  };
  handle('assemble:run', () => assembleServer());
  // After a CoA patch of the game: its tables, terrain and vmaps extracted again (the database and the bots stay).
  // stop: asked from Verification, the server (and its realms) is stopped first instead of refusing.
  handle('assemble:refreshData', async ({ stop = false } = {}) => {
    const running = async () => (await requireControl().status()).some(service => /world/i.test(service.id) && service.state !== 'stopped' && service.state !== 'foreign')
      || (await realms.status(serverPath(), { live: false })).realms.some(realm => ['running', 'starting'].includes(realm.state));
    if (stop && await running()) { await realms.stopAll(serverPath()); await requireControl().stopAll(); }
    if (await running()) throw new Error('Stop the server first: its game data are replaced.');
    try { const done = await assembleServer(['dbc', 'maps', 'vmaps']); assembler.forgetKept(serverPath()); return done; } finally { clientDrift = { key: '', at: 0, changed: false }; }
  });
  handle('assemble:status', () => assembler.state(serverPath()));
  // "Keep my modified files": the game as it is now is accepted, at the player's own risk.
  handle('assemble:keepClient', async () => {
    const info = await assemblyInfo(serverPath());
    if (!info.client) throw new Error('No game folder is known for this server.');
    assembler.keepClient(serverPath(), info.client);
    return serverInfo();
  });
  handle('assemble:mmaps', async () => { await assembler.startMmaps(serverPath()); return assembler.state(serverPath()); });
  handle('assemble:mmapsPause', () => assembler.stopMmaps(serverPath()));
  // Our latest navigation maps instead of those here (Verification): the build in progress is paused first, what is
  // not published for this game is built after.
  handle('assemble:mmapsUpdate', async () => {
    const folder = serverPath();
    if (!folder || !canFetchMmaps(folder)) throw new Error('Update the server first: this one cannot download the navigation maps.');
    if (assembling || mmapsFetching) throw new Error('Another operation is running.');
    mmapsFetching = true;
    try {
      assembler.stopMmaps(folder);
      await downloadMmaps(folder, event => send('assemble:mmaps', event));
      mmapsList.at = 0;
    } finally { mmapsFetching = false; }
    if (!assembler.state(folder).mmaps.complete) await assembler.startMmaps(folder);
    return assembler.state(folder);
  });
  handle('assemble:mmapsRebuild', async () => { await assembler.rebuildMmaps(serverPath()); return assembler.state(serverPath()); });
  handle('feed:get', () => feed || refreshFeed());
  handle('update:state', () => repackUpdateState());
  handle('notes:list', () => patchNotes());
  handle('notes:open', async index => { const link = notesCache.list[Number(index)]?.url; if (link) await shell.openExternal(link); });
  handle('update:refresh', () => refreshRepackUpdate());
  // ---- components published on their own (addon, dashboard): no full update, the server is not touched
  handle('components:state', () => componentsState());
  handle('components:refresh', () => refreshComponents());
  handle('components:install', async name => {
    const id = text(name, 20);
    const offer = componentLists[id];
    if (!serverPath() || !offer) throw new Error('No new version of this component.');
    if (componentsBusy) throw new Error('A component is already being installed.');
    if (offer.minLauncher && repackUpdate.compareVersions(appVersion(), offer.minLauncher) < 0) throw new Error(`This needs launcher ${offer.minLauncher} or newer: update the launcher first (Settings > About).`);
    if (components.blocker(serverPath(), offer)) throw new Error(`This needs CoA Bots ${offer.minBots} or newer on the server: update the server first.`);
    if (update.busy) throw new Error('An update is running.');
    componentsBusy = true;
    let restart = false;
    try {
      if (id === 'dashboard') { restart = (await dashboard.status(dashboardRoot())).running; if (restart) dashboard.stop(); }
      const dirs = { cacheDir: path.join(app.getPath('userData'), 'updates'), backupDir: path.join(app.getPath('userData'), 'component-backups'), fetchImpl: netFetch };
      const version = await components.install(serverPath(), offer, dirs);
      let game = '';
      // The addon goes on into the game, as at every start (only when the game is closed).
      if (id === 'addon' && addonPath()) game = await addonSync.gameRunning() ? 'running' : (await addonInstall().then(() => 'installed').catch(() => 'failed'));
      if (restart) await dashboard.start(dashboardRoot()).catch(() => {});
      componentsBusy = false;
      return { version, game, state: componentsState() };
    } finally { componentsBusy = false; send('components:state', componentsState()); }
  });
  // One heavy server operation at a time (update, restore of a backup, upgrade, recreating the bots): two of them
  // together would stop, start or rewrite the same server under each other.
  let serverJob = '';
  let updateAbort = null;
  const serverBusy = () => serverJob || (update.busy ? 'an update' : '') || (upgradeState.running ? 'an upgrade' : '');
  const assertServerFree = () => { const busy = serverBusy(); if (busy) throw new Error(`Wait until ${busy} is done.`); };
  const oneServerJob = async (name, work) => {
    assertServerFree();
    serverJob = name;
    try { return await work(); } finally { serverJob = ''; }
  };
  // Download, check, apply. Each step stops at the first error; the tool says whether anything was changed.
  handle('update:run', async () => {
    // The launcher first: a new launcher (found now if it was not looked for yet) is installed before any repack update.
    //By leewheel 2026年11月9日 改成统一闸门：只要有新版启动器就拒绝装包（不再看“是不是刚好在下载”）：
    // 原来只在 downloading/downloaded 时拦，忽略过版本或下载失败后又能装上，等于没拦。
    if (!demoUpdate()) await assertLauncherFresh();
    if (demoUpdate()) {
      update.busy = true;
      const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
      const events = [{ event: 'phase', phase: 'download', total: 73608202 }, { event: 'bytes', done: 31000000, total: 73608202 }, { event: 'bytes', done: 73608202, total: 73608202 },
        { event: 'phase', phase: 'check' }, { event: 'step', text: 'Checks (nothing is written yet)' }, { event: 'step', text: 'Backup: Backups\\2.4-20261020-2140' }, { event: 'info', text: 'backup made and checked in 41 s' },
        { event: 'step', text: 'Files (1834 operations, each written in the journal before it is done)' }, { event: 'progress', text: '912/1834 Core/worldserver.exe', done: 912, total: 1834 },
        { event: 'step', text: 'CoA Bots installer (settings merge, bot database, addon)' }, { event: 'step', text: 'Test start (server with bots): up to 10 minutes' }];
      for (const event of events) { send('update:event', event); await wait(1300); }
      const result = process.env.COA_SMOKE_UPDATE_RESULT || 'ok';
      update.last = result === 'ok' ? { code: 0, error: null, details: [], log: [], command: 'apply' }
        : { code: Number(result), error: { code: Number(result), text: result === '17' ? '[17] Not enough free disk space on the drive of the repack: free 6745 MB, needed 6968 MB. Nothing was changed.' : result === '50' ? '[50] The test start failed. Your backup is intact: undo with the command below, or send the lines below to the CoA Bots support.' : '[40] The update failed (disk full); the repack was put back as it was. Nothing was lost.' }, details: ['ERROR: Map file maps/0004331.map is missing', 'backup kept: Backups\\2.4-20261020-2140'], log: [], command: 'apply' };
      update.busy = false;
      return repackUpdateState();
    }
    const folder = serverPath();
    // The signed list is read again first: « Try again » after a damaged package takes the package published since.
    if (!update.busy) await refreshRepackUpdate().catch(() => {});
    const state = repackUpdateState();
    if (update.busy) throw new Error('An update is already running.');
    assertServerFree();
    if (state.state !== 'available') throw new Error('No update to install for this server.');
    if (update.manifest?.minLauncher && repackUpdate.compareVersions(appVersion(), update.manifest.minLauncher) < 0) throw new Error(`This update needs launcher ${update.manifest.minLauncher} or newer: update the launcher first (Settings > About).`);
    update.busy = true;
    const phase = (name, extra = {}) => { update.phase = name; send('update:event', { event: 'phase', phase: name, ...extra }); };
    // A server that was running is started again once the update ended well (the tool stops it for the update).
    const wasRunning = await serverControl()?.status().then(services => services.some(service => /world/i.test(service.id) && service.state === 'running')).catch(() => false);
    //By leewheel 2026年12月2日 修复 bug_163：装包之前先把中文文字包搬回 Data\zhCN\。
    // 2026-12-02 全服更新失败实弹：包里带了 client\data\mpq\zhCN\patch-zhCN-3.MPQ 的条目补丁，
    // 而玩家客户端 Data\zhCN\ 是空的（文字包还躺在 zhCN.disabled 里，要等开游戏才搬），
    // 更新器找不到目标档 → 「补丁档不存在，无法注入：zhCN/patch-zhCN-3.MPQ。更新中止」。
    // 语音包（*speech-zhCN.MPQ）不在 ZHCN_TEXT_PACKS 里，仍然一个都不碰。
    try {
      const moved = ensureChineseText(launcherRootFolder());
      if (moved) console.log(`[update] 已把 ${moved} 个中文文字资源搬回 Data\\zhCN\\（语音包仍禁用）`);
    } catch { /* 搬不动就让更新器自己的兜底逻辑处理 */ }
    try {
      dashboard.stop();
      // The extra realms use the same worldserver and MySQL: stopped before the update, started again after it.
      // A realm still saving stops the update before anything is changed (MySQL must stay up for it).
      await realms.stopAll(serverPath()).catch(error => { throw Object.assign(new Error(error.message), { launcherCode: 'realm' }); });
      //By leewheel 2026年12月2日 引入上游 0.5.3：更新前先清掉更旧的更新备份。
      // 每份备份约 15 GB（冷备数据库 + 被替换的文件 + CoA-Bots），「撤销更新」只用到最新那一份，
      // 旧的留着纯占空间 —— 实测玩家硬盘被堆满后，更新直接报 code 17「磁盘空间不足」失败。
      // 规则：只留最新一份；带 after-* 目录（撤销后另存的游玩进度）的任何一份都不动；先改名成 .deleting 再删，
      // 半路中断也只会剩个 .deleting 目录，不会留下半份坏备份。全程写 logs\launcher-backups.log。
      const freed = await updateBackups.removeOlder(folder).catch(() => []);
      if (freed.length) {
        const gb = Math.round(freed.reduce((sum, item) => sum + item.bytes, 0) / 1073741824 * 10) / 10;
        send('update:event', { event: 'info', text: `已清理 ${freed.length} 份旧的更新备份，释放约 ${gb} GB：${freed.map(item => item.name).join('、')}` });
      }
      const wanted = repackUpdate.forRelease(update.manifest, state.here?.release);
      phase('download', { total: repackUpdate.packageSize(wanted) });
      const controller = new AbortController();
      updateAbort = controller;
      const zip = await repackUpdate.fetchPackage(wanted, path.join(app.getPath('userData'), 'updates'), { fetchImpl: netFetch, signal: controller.signal, onBytes: have => send('update:event', { event: 'bytes', done: have, total: repackUpdate.packageSize(wanted) }) })
        .catch(error => { throw Object.assign(new Error(error.message), { launcherCode: controller.signal.aborted ? 'cancelled' : 'download' }); });
      updateAbort = null;
      phase('unpack');
      await repackUpdate.unpack(zip, folder, update.manifest.package.folder, (done, total) => send('update:event', { event: 'unpack', done, total })).catch(error => { throw Object.assign(new Error(error.message), { launcherCode: 'unpack' }); });
      // A package without game data: the core's public SQL are fetched now, checked by coa_update.py right after.
      await repackUpdate.fillSql(folder, update.manifest.package.folder, event => send('update:event', event)).catch(error => { throw Object.assign(new Error(error.message), { launcherCode: 'unpack' }); });
      phase('check');
      let result = await runUpdateTool(folder, update.manifest.package.folder, 'check', []);
      if (!result.code) {
        phase('apply');
        const client = addonPath() && fs_exists(addonPath()) ? ["--client", addonPath()] : ['--no-addon'];
        result = await runUpdateTool(folder, update.manifest.package.folder, 'apply', client);
      }
      update.last = result;
      if (!result.code && !result.error) await cleanAchievementsOnce(folder).catch(error => send('update:event', { event: 'warn', text: `Bot achievements not cleaned: ${error.message}` }));
      //By leewheel 20261210 修复 bug_211「9 号更新之后很多人卡在验证成功、进不了世界」
      // 病根：包把客户端 DBC 整批换掉（patch-ZZN.mpq 里 130 张），却没人清客户端的 Cache\WDB。
      // 客户端拿旧 WDB 索引去套新表：认证过了、正在取角色列表那一步对不上，就永久卡在「验证成功」。
      // 开发机测不出来，是因为这里的 Cache 是新生成或早清过的；玩家手里都是几版之前的老缓存。
      // 只要这一次更新确实往客户端塞了补丁档（patch-* / 语言档 / content），就在应用成功后清一次缓存。
      // Cache 是纯缓存，客户端下次启动自己重建；不清的代价是玩家卡登录，两种坏处里取轻的。
      if (!result.code && !result.error) {
        try {
          const packageRoot = path.join(folder, update.manifest.package.folder);
          const mpqDir = path.join(packageRoot, 'client', 'data', 'mpq');
          const touchesClient = fs_exists(mpqDir) && (await fs.readdir(mpqDir))
            .some(name => /^(?:patch-|enUS|zhCN|content)$/i.test(name));
          if (touchesClient) {
            const target = await gameFolder();
            const wiped = await clientTools.clearCache(target);
            if (wiped && (wiped.freed || wiped.kept)) {
              //By leewheel 20261213 物品名缓存要留着（bug_218）：删了它，收藏界面那几万个物品要重新逐条问服务端，
              // 队列来不及回，整页显示成未知物品。这里把"留了几份"一起告诉玩家，省得以为缓存没清干净。
              const keptText = wiped.kept ? `，物品名缓存保留 ${wiped.kept} 份` : '';
              send('update:event', { event: 'info', text: `客户端缓存已清（释放 ${Math.round(wiped.freed / 1048576)} MB${keptText}）：新内容要清掉它才不会卡在进入游戏。` });
            }
          }
        } catch (error) {
          send('update:event', { event: 'warn', text: `客户端缓存没清掉：${String((error && error.message) || error).slice(0, 160)}` });
        }
      }
      //End By leewheel
    } catch (error) {
      // Cancelled by the player: nothing was changed, the update is offered again (and its download goes on where it stopped).
      update.last = error.launcherCode === 'cancelled' ? null : { code: 1, error: { code: error.launcherCode || 'launcher', text: error.message }, details: [], log: [], command: 'run' };
      if (error.launcherCode === 'cancelled') realms.startMarked(folder).catch(() => {});
    } finally {
      updateAbort = null;
      update.busy = false;
      update.phase = null;
    }
    if (wasRunning && update.last && !update.last.code && !update.last.error) {
      //By leewheel 2026年11月9日 更新后重启世界：不再用 .catch(() => {}) 静默吞掉失败。
      // 更新工具自己的“试启动”刚停下时，manager 会拒绝立刻再启（“still finishing”），
      // 以前这种情况等于更新完整套流程走完、服务器却停在关闭状态，玩家还以为更新成功。
      const startAgain = async (tries = 12) => {
        for (let attempt = 1; ; attempt += 1) {
          try { return await requireControl().startAll(); } catch (error) {
            if (attempt >= tries || !/still finishing/i.test(String(error?.message || error))) throw error;
            await new Promise(resolve => setTimeout(resolve, 5000));
          }
        }
      };
      network.applyNetwork(folder).catch(() => {}).then(() => modules.keepRotationOff(folder)).then(() => quietLogs(folder)).then(() => startAgain()).then(() => realms.startMarked(folder))
        .catch(error => {
          const text = `更新完成，但服务器没有自动重新启动：${String(error?.message || error).slice(0, 180)}`;
          send('update:event', { event: 'warn', text });
          try { fs.appendFileSync(requireControl().logFile('world'), `\n==== ${new Date().toISOString()} ${text} ====\n`); } catch { /* 日志只是留痕，写不进去也不该再抛 */ }
        });
    }
    const state2 = repackUpdateState();
    send('update:state', state2);
    return state2;
  });
  //By leewheel 2026年12月2日 引入上游 0.5.3：手动清理旧的更新备份（更新报 code 17「磁盘空间不足」时的自救手段）。
  // 与更新前自动清理同一条规则：只留最新一份给「撤销更新」，带 after-* 的不动。
  handle('update:freeBackups', async () => {
    const folder = serverPath();
    if (!folder) throw new Error('请先选择服务端目录。');
    if (update.busy) throw new Error('正在更新中，请等这次更新结束。');
    const removed = await updateBackups.removeOlder(folder);
    return { removed: removed.length, bytes: removed.reduce((sum, item) => sum + item.bytes, 0), state: repackUpdateState() };
  });
  // 只读：列出可以被清理的旧备份（供界面上显示能省多少空间）
  handle('update:oldBackups', async () => {
    const folder = serverPath();
    if (!folder) return { count: 0, bytes: 0, names: [] };
    try { return updateBackups.summary(folder); } catch { return { count: 0, bytes: 0, names: [] }; }
  });
  // Only while it downloads: once unpacked, the tool's own steps run to their end (or put everything back).
  handle('update:cancel', () => { if (update.phase === 'download' && updateAbort) updateAbort.abort(); return update.phase === 'download'; });
  // Undo (the latest backup of the update) or the end of a cut update: with the tool already in the repack.
  // The last update that can be undone: the update tool still in the repack and its backup (Backups\<version>-<date>).
  handle('update:undoInfo', async () => {
    const folder = serverPath();
    if (!folder || !(await packageInRepack(folder))) return { available: false };
    const names = (await fs.readdir(path.join(folder, 'Backups')).catch(() => [])).filter(name => /^\d+(\.\d+)*[\w.-]*-\d{8}-\d{6}$/.test(name) && fs_exists(path.join(folder, 'Backups', name, 'backup.json')));
    const last = names.sort((a, b) => a.slice(-15).localeCompare(b.slice(-15))).pop();
    if (!last) return { available: false };
    const [, version, day, time] = /^(.+)-(\d{8})-(\d{6})$/.exec(last);
    // Already undone (the server is back on an older version): nothing to offer.
    if (repackUpdate.installed(folder).bots !== version) return { available: false };
    return { available: true, version, at: `${day.slice(0, 4)}-${day.slice(4, 6)}-${day.slice(6)} ${time.slice(0, 2)}:${time.slice(2, 4)}` };
  });
  handle('update:undo', async mode => {
    const folder = serverPath();
    if (update.busy) throw new Error('An update is already running.');
    const packageFolder = await packageInRepack(folder);
    if (!packageFolder) throw new Error('The update tool is not in the server folder any more: use Backups\\<backup>\\Retour-Arriere.bat.');
    update.busy = true;
    try {
      update.phase = mode === 'finish' ? 'apply' : 'undo';
      send('update:event', { event: 'phase', phase: update.phase });
      update.last = mode === 'finish' || mode === 'undo-cut'
        ? await runUpdateTool(folder, packageFolder, 'apply', ['--on-cut', mode === 'finish' ? 'finish' : 'undo', '--no-addon'])
        : await runUpdateTool(folder, packageFolder, 'rollback', []);
    } finally { update.busy = false; update.phase = null; }
    const state = repackUpdateState();
    send('update:state', state);
    return state;
  });
  // The game client where the SquidBots addon goes (Interface\AddOns): chosen once, remembered. Choosing
  // Interface or AddOns by mistake is understood (the folder above is taken).
  async function pickClient() {
    const result = await dialog.showOpenDialog(window, { title: '选择你的游戏客户端目录（内有 Ascension.exe 或 Wow.exe）', properties: ['openDirectory'], defaultPath: addonPath() || undefined });
    let folder = result.filePaths?.[0];
    if (!folder) return null;
    for (let up = 0; up < 2 && !addonSync.isClient(folder); up++) folder = path.dirname(folder);
    if (!addonSync.isClient(folder)) throw new Error('This folder has no Ascension.exe or Wow.exe: choose the folder of your game client.');
    await saveInstallPath('addon', folder);
    return folder;
  }
  handle('update:pickClient', async () => (await pickClient()) ?? (addonPath() || ''));
  // Play: starts the game client of this PC (the folder chosen for the addon), asked once when none is known.
  //By leewheel 2026年11月6日 手动/自检用：立刻按系统分辨率刷新一次 Config.wtf（返回改没改、改成了什么）
  handle('game:resolution', async () => syncDisplayResolution(path.join(launcherRootFolder(), 'Client')));
  handle('game:play', async options => {
    const known = addonPath();
    const client = known && addonSync.isClient(known) ? known : await pickClient();
    if (!client) return { started: false };
    //By leewheel 2026年11月11日 开游戏前确认这是一份完整客户端：只有 Ascension.exe 而缺 Data\*.MPQ 的目录
    // 以前会闪一下就退，玩家以为是自己机器的问题。
    const clientCheck = dirIntegrity.checkClient(client, { executable: config.game?.clientExecutable || '' });
    if (!clientCheck.ok) throw new Error(dirIntegrity.describe(null, clientCheck));
    //By leewheel 2026年11月6日 启动游戏前把 Config.wtf 的 gxResolution 对齐系统分辨率（全屏/窗口都按这个走）
    try { syncDisplayResolution(client); } catch { /* 没有 Config.wtf 就跳过 */ }
    //By leewheel 2026年11月30日 开游戏前把客户端语言钉成 zhCN。
    // 官方 11-29 更新会把 WTF\Config.wtf 里的 SET locale 重置回 enUS，
    // 客户端一旦跑英文语言：技能名/物品名读 DBC 的 enUS 槽（英文），.loc 也找不到对应文件 → 全变英文。
    // 这里只改 SET locale 这一行，玩家自己的分辨率/画面设置一律不动。
    let localeChanged = false;
    try { localeChanged = ensureChineseLocale(client); } catch { /* 没有 WTF 就跳过 */ }
    if (localeChanged) {
      try { console.log('[locale] 客户端语言已设为 zhCN（原 SET locale 被官方重置成英文）'); } catch {}
    }
    //By leewheel 2026年12月1日 中文语音包暂不启用：这一套语音有严重问题（时间轴/口型错位），
    // 老大还在改，改好之前一律留在 Data\zhCN.disabled 里不加载，这里不做任何搬动。
    //By leewheel 2026年12月2日 修复 bug_156：文字资源必须搬回 Data\zhCN\，否则整个游戏回落英文。
    // 只搬 ZHCN_TEXT_PACKS 里那 8 个文字包，语音包（*speech-zhCN.MPQ）一个都不碰。
    let packsMoved = 0;
    try { packsMoved = ensureChineseText(client); } catch { /* 目录搬不动就跳过，不影响开游戏 */ }
    if (packsMoved) {
      try { console.log(`[locale] 已把 ${packsMoved} 个中文文字资源搬回 Data\\zhCN\\（语音包仍禁用）`); } catch {}
    }
    //End By leewheel
    const exe = ['Ascension.exe', 'Wow.exe', 'WoW.exe'].map(name => path.join(client, name)).find(file => fs_exists(file));
    if (!exe) throw new Error('No Ascension.exe or Wow.exe in the game folder.');
    if (options?.startServer === true && config.server && serverPath()) {
      const world = (await requireControl().status()).find(service => /world/i.test(service.id));
      if (world && world.state !== 'running') { assertServerFree(); await startEverything(); }
    }
    const child = require('node:child_process').spawn(exe, [], { cwd: client, detached: true, stdio: 'ignore', windowsHide: false });
    child.on('error', () => {});
    child.unref();
    return { started: true, client };
  });
  // The game client also needs its realmlist on this server: 127.0.0.1 here, or the address given to the
  // other PCs (and any address of this PC) when the server is open, always with the login port.
  const clientRealmlist = async client => {
    if (!client || !serverPath()) return null;
    const net = await network.readNetwork(serverPath());
    const hosts = ['127.0.0.1', 'localhost', ...network.lanAddresses(), ...(net.mode === 'open' ? [net.address.toLowerCase()] : [])];
    return realmlistStatus(client, { hosts, port: inspectRepack(serverPath()).ports?.auth || 3724 }).catch(() => null);
  };
  // The client against the files the feed lists: present, the right size, and (files under 64 MB) the right sha256.
  // Read once per file, size and date.
  const clientChecks = new Map();
  const clientMissing = async client => {
    for (const item of feed?.clientRequires || []) {
      const file = path.join(client, ...item.file.split('/'));
      const stat = await statOrNull(file).catch(() => null);
      if (!stat?.isFile() || (item.bytes && stat.size !== item.bytes)) return item.file;
      if (!item.sha256 || stat.size > 64 * 1024 ** 2) continue;
      const key = `${file}|${stat.size}|${stat.mtimeMs}`;
      if (!clientChecks.has(key)) clientChecks.set(key, require('node:crypto').createHash('sha256').update(await fs.readFile(file)).digest('hex'));
      if (clientChecks.get(key) !== item.sha256) return item.file;
    }
    return '';
  };
  // The first file of the client that the feed lists as too new for this server (same size, and same sha256 when given).
  const clientTooNew = async client => {
    for (const item of feed?.clientIncompatible || []) {
      const file = path.join(client, ...item.file.split('/'));
      const stat = await statOrNull(file).catch(() => null);
      if (!stat?.isFile() || stat.size !== item.bytes) continue;
      if (item.sha256 && stat.size <= 300 * 1024 ** 2) {
        const key = `${file}|${stat.size}|${stat.mtimeMs}`;
        if (!clientChecks.has(key)) clientChecks.set(key, await new Promise((resolve, reject) => { const hash = require('node:crypto').createHash('sha256'); require('node:fs').createReadStream(file).on('data', chunk => hash.update(chunk)).on('end', () => resolve(hash.digest('hex'))).on('error', reject); }));
        if (clientChecks.get(key) !== item.sha256) continue;
      }
      return { file: item.file, note: item.note };
    }
    return null;
  };
  const addonStatus = async () => {
    // The game folder chosen for the server stands for the addon's game until one is chosen for the addon itself.
    const chosen = addonPath() || gamePath();
    const status = addonSync.status(serverPath(), chosen);
    //By leewheel 2026-11-02 发布版：服务器里没有 CoA-Bots\Client 的插件源，游戏目录本身就算“已知客户端”，
    // 这样“开始游戏”和 realmlist 修复不需要玩家再单独选一次目录。
    if (!status.client && addonSync.isClient(chosen)) {
      status.client = chosen;
      if (status.state === 'none') status.state = 'current';
    }
    const outdated = status.client && feed?.clientRequires?.length ? await clientMissing(status.client).catch(() => '') : '';
    const tooNew = status.client && feed?.clientIncompatible?.length ? await clientTooNew(status.client).catch(() => null) : null;
    return { ...status, realmlist: await clientRealmlist(status.client), clientOutdated: outdated, clientTooNew: tooNew };
  };
  const addonInstall = async () => {
    const installed = await addonSync.install(serverPath(), addonPath() || gamePath(), path.join(app.getPath('userData'), 'addon-backups'));
    return { installed, status: await addonStatus() };
  };
  handle('addon:status', () => addonStatus());
  // Points the chosen game at this server (the files it replaces are kept once, in the game's .coa-launcher).
  handle('addon:realmlist', async () => {
    const status = await addonStatus();
    if (!status.client || !status.realmlist) throw new Error('Choose your game folder first.');
    if (await addonSync.gameRunning()) throw new Error('Close the game first: it reads its realmlist only at start.');
    await configureRealmlist(status.client, status.realmlist.expected);
    return addonStatus();
  });
  // ---- the world console and the live state of the server
  // ---- modules: SquidBots (start with or without the bots) and Multirace (added races)
  const worldRunning = async () => {
    const found = serverControl();
    return found ? (await found.status()).some(service => /world/i.test(service.id) && ['running', 'starting', 'stopping'].includes(service.state)) : false;
  };
  const modulesStatus = async () => ({ ...(await modules.status(serverPath(), { squidbots: settings.modules?.squidbots !== false, client: addonPath() || '' })), worldRunning: await worldRunning(),
    //By leewheel 20261202 修复 bug_160：语言模型状态随模块页一起带出，失败时不显示这张卡片
    mind: await modules.mindSettingsOf(serverPath()).catch(() => ({ error: true })),
    //End By leewheel
    // Screenshot tours only (--smoke): a module of a later CoA Bots shown as installed.
    ...(smokeDir && process.env.COA_SMOKE_DUNGEON ? { dungeonclear: { available: true, enabled: true, difficulties: ['normal', 'heroic', 'mythic'], difficultyKnown: true } } : {}),
    ...(smokeDir && process.env.COA_SMOKE_ENCHANTER ? { enchanter: { available: true, enabled: false, tiers: ['60'], costs: { 60: 1, 70: 5, 80: 10 } } } : {}) });
  handle('modules:status', () => { if (!serverPath()) throw new Error('Choose the server folder first.'); return modulesStatus(); });
  // Source code of each module and of the launcher: a fixed list, nothing else is opened.
  const SOURCES = {
    launcher: 'https://github.com/Zyth45/squidbots-updates',
    squidbots: 'https://github.com/Zyth45/mod-playerbots',
    multirace: 'https://github.com/ilusixn/azerothcore-wotlk-coa',
    ahbot: 'https://github.com/NathanHandley/mod-ah-bot-plus',
    // Our AGPL version for the CoA bots, and Jared Wright's module it is based on.
    dungeonclear: 'https://github.com/Zyth45/mod-dungeon-clear',
    dungeonclearOriginal: 'https://github.com/jrad7/mod-dungeon-clear',
    // The AzerothCore module by StygianTheBest our Enchanter NPC takes its idea from (ours is rewritten).
    enchanter: 'https://github.com/azerothcore/mod-npc-enchanter',
    core: 'https://github.com/jealous-sound/azerothcore-wotlk-coa',
    botsHelp: 'https://zyth45.github.io/mod-playerbots/',
  };
  handle('source:open', async id => { const link = SOURCES[text(id, 20)]; if (link) await shell.openExternal(link); });
  handle('modules:dungeonDifficulties', async list => {
    if (await worldRunning()) throw new Error('Stop the server first: Dungeon Clear is read when it starts.');
    await modules.setDungeonDifficulties(serverPath(), Array.isArray(list) ? list.map(item => text(item, 10)) : []);
    return modulesStatus();
  });
  handle('modules:dungeonclear', async on => {
    if (await worldRunning()) throw new Error('Stop the server first: Dungeon Clear is read when it starts.');
    await modules.setDungeon(serverPath(), on === true);
    return modulesStatus();
  });
  const enchanterStopped = async () => { if (await worldRunning()) throw new Error('Stop the server first: the Enchanter NPC is read when it starts.'); };
  handle('modules:enchanter', async on => { await enchanterStopped(); await modules.setEnchanter(serverPath(), on === true); return modulesStatus(); });
  handle('modules:enchanterTiers', async list => { await enchanterStopped(); await modules.setEnchanterTiers(serverPath(), Array.isArray(list) ? list.map(item => text(item, 4)) : []); return modulesStatus(); });
  handle('modules:enchanterCost', async ({ tier, gold } = {}) => { await enchanterStopped(); await modules.setEnchanterCost(serverPath(), text(tier, 4), gold); return modulesStatus(); });
  handle('modules:ahbot', async on => {
    if (await worldRunning()) throw new Error('Stop the server first: the auction house bot is read when it starts.');
    await modules.setAhbot(serverPath(), on === true);
    return modulesStatus();
  });
  // Empties the auctions of the bot (bidders are paid back by the server): only on a running world.
  handle('ahbot:settings', async realm => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const key = realmKey(realm);
    const instantKnown = await modules.ahbotInstantKnown(serverPath());
    return key ? realms.ahbotSettingsOf(serverPath(), key, { instantKnown }) : modules.ahbotSettings(serverPath());
  });
  handle('ahbot:save', async (values, realm) => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const clean = { buyer: values?.buyer === true, pace: text(values?.pace, 10), price: Number(values?.price), coaPrices: values?.coaPrices === true, perSeller: Number(values?.perSeller), instant: values?.instant === true, size: text(values?.size, 10) };
    const key = realmKey(realm);
    const instantKnown = await modules.ahbotInstantKnown(serverPath());
    let running = false;
    let raPort = 0;
    if (key) ({ running, raPort } = await realms.setAhbotSettingsOf(serverPath(), key, clean, { instantKnown }));
    else { await modules.setAhbotSettings(serverPath(), clean); running = await worldRunning(); }
    // Applied at once on a running world; otherwise at its next start.
    const reloaded = running ? await live.raCommand(serverPath(), 'ahbot reload', 30000, raPort).then(() => true, () => false) : false;
    return { reloaded, running };
  });
  handle('modules:ahbotEmpty', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    if (!(await worldRunning())) throw new Error('Start the server to empty the auction house.');
    return live.raCommand(serverPath(), 'ahbot empty', 120000);
  });
  //By leewheel 20261202 修复 bug_160：语言模型（CoA Mind）设置，启动器里直接能改
  handle('mind:settings', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    return modules.mindSettingsOf(serverPath());
  });
  handle('mind:save', async values => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const clean = {
      enable: values?.enable === true,
      url: text(values?.url, 200),
      model: text(values?.model, 120),
      keepAlive: Number(values?.keepAlive),
      timeout: Number(values?.timeout),
    };
    const saved = await modules.setMindSettingsOf(serverPath(), clean);
    // 已经启动的服务器不会重新读这份配置，提示玩家下一次启动才生效
    return { ...saved, wasRunning: await worldRunning() };
  });
  //End By leewheel
  handle('modules:rotation', async on => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    if (await worldRunning()) throw new Error('Stop the server first: the rotation assistant is read when it starts.');
    await modules.setRotation(serverPath(), on === true);
    return modulesStatus();
  });
  handle('modules:manastorm', async on => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    if (await worldRunning()) throw new Error('Stop the server first: Manastorm is read when it starts.');
    await modules.setManastorm(serverPath(), on === true);
    return modulesStatus();
  });
  // The Manastorm files of the game, from the zip named in the signed feed (game closed).
  handle('modules:manastormClient', async () => {
    if (await addonSync.gameRunning()) throw new Error('Close the game first.');
    return manastormClient.install({ client: addonPath(), entry: feed?.manastormClient, cacheDir: path.join(app.getPath('userData'), 'downloads'), backupDir: path.join(app.getPath('userData'), 'manastorm-backups'), fetchImpl: netFetch });
  });
  handle('modules:squidbots', async on => {
    if (await worldRunning()) throw new Error('Stop the server first: the bots are chosen when it starts.');
    await persist({ ...settings, modules: { ...settings.modules, squidbots: on === true } });
    return modulesStatus();
  });
  // Characters of real players with an added race: counted (never changed) before switching Multirace off.
  handle('modules:customCharacters', async () => {
    try {
      const rows = await serverTools().backup.query("SELECT COUNT(*) FROM acore_characters.characters c JOIN acore_auth.account a ON a.id = c.account WHERE c.race NOT IN (1,2,3,4,5,6,7,8,10,11) AND a.username NOT LIKE 'RNDBOT%'");
      return Number(String(rows).match(/\d+/)?.[0] ?? 0);
    } catch { return null; }
  });
  handle('modules:multirace', async options => {
    if (!config.server?.multirace) throw new Error('This edition has no Multirace module.');
    if (!serverPath()) throw new Error('Choose the server folder first.');
    if (await worldRunning()) throw new Error('Stop the server first: the races are read when it starts.');
    const on = options?.on === true;
    // The repack's own switch when it has one (it also moves the players' characters and purges the bots).
    if (modules.hasScript(serverPath())) {
      if (on && (await modules.multiraceBlockers(serverPath())).length) throw new Error('Multirace cannot be switched on with this core.');
      const result = await modules.runScript(serverPath(), on ? 'on' : 'off', true);
      return { ...(await modulesStatus()), purged: result.purged !== false, result };
    }
    await modules.setMultirace(serverPath(), on, { bots: options?.bots !== false });
    // Both ways the random bots are recreated: no bot of an added race may stay for players without the patch,
    // and switched on, the new pool takes every race.
    let purged = false;
    if (config.server.commands.purgeBots && inspectRepack(serverPath()).bots) { await serverControl().run(config.server.commands.purgeBots, 'purge-bots'); purged = true; }
    return { ...(await modulesStatus()), purged };
  });
  // What the switch would do (nothing written): the characters that change race, the ones given back.
  handle('modules:multiracePlan', async on => {
    if (!serverPath() || !modules.hasScript(serverPath())) return null;
    return modules.runScript(serverPath(), on === true ? 'on' : 'off', false);
  });
  handle('modules:clientPatch', async on => {
    const client = addonPath();
    if (!client) throw new Error('Choose your game folder first (SquidBots addon card).');
    if (await addonSync.gameRunning()) throw new Error('Close the game first.');
    await modules.setClientPatch(client, on === true);
    return modulesStatus();
  });
  handle('live:forceStopWorld', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    await live.forceStopWorld(serverPath());
    // The rest (relay, login, database) is then stopped the normal way.
    const found = serverControl();
    if (found) await found.stopAll().catch(() => {});
    return serverInfo();
  });
  let liveRealms = { at: 0, root: '', list: [] };
  handle('live:stats', async () => {
    if (smokeDir && process.env.COA_SMOKE_LIVE) return JSON.parse(process.env.COA_SMOKE_LIVE);
    if (!serverPath()) return { running: false };
    const stats = await live.stats(serverPath());
    // The other realms that run, added up for the home page (the tiles stay those of the CoA realm).
    // Their consoles are asked at most every 15 s (a world loaded with bots answers slowly).
    if (!liveRealms.at || Date.now() - liveRealms.at > 15000 || liveRealms.root !== serverPath()) {
      const list = (await realms.status(serverPath()).catch(() => ({ realms: [] }))).realms;
      //By leewheel 20261208 bug_192 realms.status() 现在自己带 memory（一次进程表取全，见 realms.cjs），
      // 原来这里逐个国度再打一次 tasklist 纯属重复，删掉。live.cjs 的 withRealms 读的还是 realm.memory，不用改。
      liveRealms = { at: Date.now(), root: serverPath(), list };
    }
    // The crash reports of the last 7 days: does the server crash or not.
    const crashes = await require('./verify.cjs').crashes(serverPath(), 7).catch(() => []);
    return { ...live.withRealms(stats, liveRealms.list), crashes: { count: crashes.length, last: crashes[0] || null } };
  });
  handle('console:run', async (command, realm) => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const line = text(command, 500).trim();
    if (!line || /[\r\n]/.test(line)) throw new Error('One command per line.');
    // The console of another realm: its own RA port, same account.
    const target = realms.MODES[text(realm, 12)] ? (await realms.status(serverPath(), { live: false })).realms.find(item => item.key === text(realm, 12)) : null;
    if (target && target.state !== 'running') throw new Error('Start this realm first.');
    return live.raCommand(serverPath(), line.replace(/^\./, ''), 30000, target?.raPort || 0);
  });
  // First click: the game folder (the one the bots installer used is offered), then the addon is copied.
  handle('addon:setup', async useSuggested => {
    const suggested = (await addonStatus()).suggested;
    if (useSuggested === true && suggested) await saveInstallPath('addon', suggested);
    else if (!(await pickClient())) return { installed: [], status: await addonStatus() };
    return addonInstall();
  });
  handle('addon:install', () => addonInstall());
  // At start and after an update: a newer addon in the repack goes into the game by itself (not while it runs).
  handle('addon:auto', async () => {
    const state = await addonStatus();
    if (!['outdated', 'missing'].includes(state.state) || !state.client) return { installed: [], status: state };
    if (await addonSync.gameRunning()) return { installed: [], status: state, gameRunning: true };
    return addonInstall().catch(async () => ({ installed: [], status: await addonStatus() }));
  });
  handle('update:clearClient', async () => { const paths = { ...settings.installPaths }; delete paths.addon; await persist({ ...settings, installPaths: paths }); return ''; });
  handle('update:report', () => { clipboard.writeText(supportReport()); return true; });
  handle('update:openLog', async () => { if (update.last?.logFile) shell.showItemInFolder(update.last.logFile); });
  handle('feed:open', async kind => {
    const key = text(kind, 20);
    const link = key.startsWith('news:') ? feed?.news?.[Number(key.slice(5))]?.url
      : key === 'discord' ? feed?.discord?.invite || feed?.discord?.live?.invite : feed?.[key]?.url;
    if (!link) throw new Error('This link is not available yet: try again in a minute.');
    // If Windows cannot open the browser, the link is put on the clipboard instead.
    try { await shell.openExternal(link); return { opened: true }; }
    catch { clipboard.writeText(link); return { copied: true }; }
  });
  handle('repack:check', async force => {
    requireServer();
    if (!repackUpdater) return { needsUpdate: false, disabled: true };
    return repackUpdater.check(serverPath(), { force: force === true, components: settings.components.server });
  });
  handle('repack:update', async force => {
    requireServer();
    if (!repackUpdater || !serverPath()) throw new Error('Choose the server folder first.');
    if (busyFiles) throw new Error('Another file operation is running.');
    busyFiles = true;
    try { await repackUpdater.update(serverPath(), { force: force === true, components: settings.components.server }); }
    finally { busyFiles = false; }
    await network.applyNetwork(serverPath()).catch(() => {});
    return serverInfo();
  });
  handle('repack:pause', () => { repackUpdater?.cancel(); bots?.updater.cancel(); });
  // After each authserver start: the realms whose world already runs are shown online again at once.
  const realmsOnline = async () => {
    const coa = (await requireControl().status()).some(service => /world/i.test(service.id) && service.state === 'running');
    await realms.clearOffline(serverPath(), { coa }).catch(() => {});
  };
  //By leewheel 2026年11月9日 启动前统一把省电模式写进去的值还回去（休眠中开服会让机器人一直睡着）
  const prepareStart = async () => { await eco.wakeStopped(serverPath()).catch(() => {}); await fixManage(serverPath()).catch(() => {}); await applyCards(serverPath()).catch(() => {}); await network.applyNetwork(serverPath()).catch(() => {}); await modules.keepRotationOff(serverPath()); await quietLogs(serverPath()); };
  //By leewheel 2026年11月4日 老大规则：只要检测到 CoA 的世界服已经在跑（启动器起的、脚本起的、外面手动起的都算），
  // 勾了"随服务器启动"（realm.json 的 autostart）的国度就要跟着起来。
  // 以前只有首页"启动全部"才会带国度：单独启动世界服、或世界服从别处拉起来时，国度一直停着（老大实弹：
  // 03:48 主服已监听 8085，reborn/wildcard/dawnrise 三个国度全是灰的）。
  // armed 在"世界服没跑"时复位（世界服停一次再起，国度会再跟一次）；running 防重入；
  // startEverything 自己会带国度，所以它开头先解除武装，避免两处并发启动同一个国度。
  const realmsAuto = { armed: true, running: false };
  //By leewheel 20261201 赋值给模块作用域的 followWorldStart（原来写 const，只能在 registerIpc 里用，
  // 外面那个 5 秒轮询拿到的是 ReferenceError）。逻辑一行没改。
  followWorldStart = async state => {
    if (state !== 'running') { realmsAuto.armed = true; return; }
    if (!realmsAuto.armed || realmsAuto.running) return;
    realmsAuto.armed = false;
    realmsAuto.running = true;
    try {
      await realms.queueMarked(serverPath()).catch(() => {});
      const failed = await realms.startMarked(serverPath()).catch(error => [{ key: '', error: error.message }]);
      if (failed.length) send('realms:failed', failed);
      await realmsOnline().catch(() => {});
      await applyCardNames(serverPath(), await realmCards.read(serverPath())).catch(() => {});
    } finally { realmsAuto.running = false; }
  };
  //End By leewheel
  const startEverything = async () => {
    baseByRealm = false;
    realmsAuto.armed = false; // 这个流程自己会调 startMarked，别让轮询再起一次
    const mark = line => startTrace(serverPath(), `[all]     ${line}`);
    mark('准备启动：省电唤醒 / 配置 / 网络 / 日志');
    await prepareStart();
    mark('准备完成');
    // CoA left out of "Start all" when the player chose so and a realm starts with the server: MySQL and the authserver only.
    const skipCoa = await realms.skipCoaAtStart(serverPath()).catch(() => false);
    await realms.queueMarked(serverPath()).catch(() => {});
    mark(`起服务（skipCoa=${skipCoa}）`);
    // The authserver after a worldserver: the world applies the updates of the auth database.
    // A realm that did not start says why on the page (not enough memory, an error of its world).
    const startRealms = () => realms.startMarked(serverPath()).then(failed => { if (failed.length) send('realms:failed', failed); }).catch(error => send('realms:failed', [{ key: '', error: error.message }]));
    if (skipCoa) { await requireControl().start('mysql'); await startRealms(); await requireControl().start('auth'); await realmsOnline(); }
    else { try { await requireControl().startAll(); await realmsOnline(); } finally { startRealms(); } }
    mark('主服与国度都已处理');
    // MySQL runs now: the names of the cards reach the realm list, stopped realms included.
    await applyCardNames(serverPath(), await realmCards.read(serverPath())).catch(() => {});
  };
  // Stop all, then start all again (the realms marked to start with the server too).
  handle('repack:restartAll', async () => {
    await oneServerJob('the restart of the server', async () => { baseByRealm = false; await realms.stopAll(serverPath()); await requireControl().stopAll(); });
    await startEverything();
    return serverInfo();
  });
  handle('repack:start', async id => {
    //By leewheel 2026年11月26日 启动失败/卡住必须留痕：老大实弹（11-26 17:03）点了「启动服务器」，
    // 界面一直停在「正在启动服…」，可 Server\logs 里一条新日志都没有，事后无法判断断在哪一步。
    // 这里把启动的每一步（含耗时与失败原因）追加到 logs\launcher-start.log，下一次一定查得到。
    const began = Date.now();
    const say = line => startTrace(serverPath(), `[${text(id, 30)}] ${line}（+${Date.now() - began}ms）`);
    say('收到启动请求');
    try {
      assertServerFree();
      say('通过：没有别的服务作业在跑');
      //By leewheel 2026年11月11日 启动之前先查目录完整性：缺 authserver.exe / worldserver.exe / mysql 就直接报中文清单，
      // 不再等到 mysqld 拉不起来才给一句“找不到文件”（玩家根本不知道该补什么）。
      assertServerIntegrity();
      say('通过：目录完整性');
      //By leewheel 2026年11月8日 数据库和游戏数据没关系：缺 mmaps / dbc 也允许先把库起来，
      // 否则玩家点"启动数据库"只会收到一句"先准备游戏数据"，看起来就是按钮没用。
      if (text(id, 30) !== 'mysql' && assembler.state(serverPath()).needed) { say('中止：游戏数据没准备好'); throw new Error('Prepare the game data from your client first (home page).'); }
      //By leewheel 2026年11月9日 启动失败要立刻让首页出现「为什么起不来」按钮：
      // 失败时先推一条事件（带一句人话原因），界面不用等玩家自己去找日志。
      const info = await startServiceNow(id);
      say('完成');
      return info;
    } catch (error) {
      say(`失败：${String(error?.message || error)}`);
      const serviceId = text(id, 30) === 'all' ? 'all' : text(id, 30);
      send('server:failed', { id: serviceId, message: String(error?.message || error), at: Date.now() });
      throw error;
    }
  });
  // 启动轨迹：写不进去也绝不能影响启动本身。
  function startTrace(root, line) {
    try {
      const dir = path.join(root, 'logs');
      require('node:fs').mkdirSync(dir, { recursive: true });
      require('node:fs').appendFileSync(path.join(dir, 'launcher-start.log'), `${new Date().toISOString()} ${line}\n`);
    } catch { /* 日志只是辅助 */ }
  }
  //By leewheel 2026年11月9日 原来的启动主体原样搬进这个函数，只为外面能包一层 try/catch
  async function startServiceNow(id) {
    const began = Date.now();
    const say = line => startTrace(serverPath(), `[${id}]   ${line}（+${Date.now() - began}ms）`);
    //By leewheel 2026年11月5日 点“启动服务器 / 启动数据库”前先关掉数据库自动更新，否则服务端起不来
    say('关掉数据库自动更新');
    await enforceDbUpdatesOff(serverPath(), { notify: true }).catch(() => {});
    //By leewheel 2026年11月5日 启动服务器时先把“待办的数据库脚本”补导（上次更新时库没起来过），
    // 导完再拉起服务，避免玩家带着没导的 SQL 进游戏。
    const serviceId = text(id, 30);
    //By leewheel 2026年11月8日 单独启动数据库必须快：SQL 补导在库没起时只会等超时，
    // prepareStart 那一串（网络/名片/日志）对 mysqld 也没意义。以前串行跑完才拉库，
    // 玩家点了"启动"十几秒没反应，以为按钮坏了（老大实弹）。
    if (serviceId === 'mysql') {
      await modules.keepRotationOff(serverPath()).catch(() => {});
      await requireControl().start('mysql');
    } else {
      say('检查待办 SQL');
      await retryPendingSql().catch(() => {});
      if (id === 'all') { say('开始启动全部服务'); await startEverything(); }
      else { say(`启动 ${serviceId}`); await prepareStart(); await requireControl().start(serviceId); if (serviceId === 'auth') await realmsOnline(); }
    }
    return serverInfo();
  }
  // The repack's manager only stops everything (stop-all): one service alone is stopped by the launcher itself.
  const stopCoaWorld = async () => {
    const world = requireControl().services.find(service => /world/i.test(service.id));
    await live.raCommand(serverPath(), 'server shutdown 1s 0', 20000).catch(() => {});
    const deadline = Date.now() + 120000;
    while (Date.now() < deadline && await portOpen(world.port)) await new Promise(resolve => setTimeout(resolve, 1000));
    if (await portOpen(world.port)) throw new Error('The CoA world is still stopping; try Stop all on the home page.');
  };
  const stopOne = async id => {
    const root = serverPath();
    const service = requireControl().services.find(item => item.id === id);
    if (!service) throw new Error('Unknown service.');
    if (!(await portOpen(service.port))) return;
    if (/world/i.test(id)) return stopCoaWorld();
    if (id === 'auth') {
      // The authserver recorded by the repack (.state/auth.json), only when it is this repack's program.
      const record = JSON.parse(await fs.readFile(path.join(root, '.state', 'auth.json'), 'utf8').catch(() => '{}'));
      if (!record?.pid || !String(record.exe || '').toLowerCase().startsWith(root.toLowerCase())) throw new Error('The authserver was not started from this repack; stop it where it was started.');
      await require('node:util').promisify(require('node:child_process').execFile)('taskkill.exe', ['/PID', String(Number(record.pid)), '/T', '/F'], { windowsHide: true }).catch(() => {});
    } else if (id === 'mysql') {
      // The worlds need their database: MySQL alone only once every world is stopped.
      const worldOn = (await requireControl().status()).some(item => /world/i.test(item.id) && item.state !== 'stopped');
      const realmOn = (await realms.status(root, { live: false }).catch(() => ({ realms: [] }))).realms.some(realm => ['running', 'starting', 'stopping'].includes(realm.state));
      if (worldOn || realmOn) throw new Error('Stop the worlds first (CoA and the realms): they need MySQL. Or use Stop all.');
      await require('node:util').promisify(require('node:child_process').execFile)(path.join(root, 'mysql', 'bin', 'mysqladmin.exe'), [`--defaults-file=${path.join(root, 'mysql', 'admin-client.ini')}`, 'shutdown'], { windowsHide: true, timeout: 60000 });
    } else return requireControl().stop(id);
    const deadline = Date.now() + 60000;
    while (Date.now() < deadline && await portOpen(service.port)) await new Promise(resolve => setTimeout(resolve, 1000));
  };
  handle('repack:stop', async id => { if (id === 'all') { baseByRealm = false; await stopAllServices(); } else await stopOne(text(id, 30)); return serverInfo(); });
  handle('repack:tail', id => requireControl().tail(text(id, 30)));
  // ---- extra realms (Wildcard, Warcraft Reborn, Free Pick) beside the CoA realm: same MySQL, authserver and bot worldserver
  // The CoA realm (the repack's own world) beside the extra ones, for the Realms page.
  const coaRealm = async () => {
    const world = (await requireControl().status()).find(service => /world/i.test(service.id));
    const conf = await fs.readFile(path.join(serverPath(), ...`${require('./layout.cjs').serverLayout(serverPath()).botsConfigs}/modules/playerbots.conf`.split('/')), 'utf8').catch(() => '');
    const bots = Number(/^[ \t]*AiPlayerbot\.MaxRandomBots[ \t]*=[ \t]*(\d+)/m.exec(conf)?.[1]);
    const info = world?.state === 'running' ? await live.raCommand(serverPath(), 'server info', 6000).then(live.parseInfo).catch(() => null) : null;
    return { id: 1, state: world?.state || 'stopped', worldPort: world?.port, bots: Number.isFinite(bots) ? bots : null, players: info?.players ?? null, autostart: await realms.coaAutostart(serverPath()) };
  };
  const realmsStatus = async () => {
    // Screenshot tours only (--smoke): made-up realms, like COA_SMOKE_LIVE for the home page.
    if (smokeDir && process.env.COA_SMOKE_REALMS) return JSON.parse(process.env.COA_SMOKE_REALMS);
    if (!serverPath()) throw new Error('Choose the server folder first.');
    //By leewheel 2026年11月9日 省电模式的状态跟着国度列表一起回：支不支持、开关、现在有没有在休眠
    return { ...(await realms.status(serverPath())), coa: await coaRealm(), eco: await eco.status(serverPath()).catch(() => null) };
  };
  // MySQL (and the authserver to log in) of the repack, started through its own scripts when needed.
  const realmBase = async withAuth => { const c = requireControl(); await c.start('mysql'); if (withAuth) await c.start('auth'); };
  // MySQL lent to a realm task (switch on, new bots, switch off) on a stopped server, stopped again afterwards.
  const withMysql = mysqlLender({
    status: () => requireControl().status(),
    start: id => requireControl().start(id),
    stopAll: () => requireControl().stopAll(),
    realmRunning: async () => (await realms.status(serverPath(), { live: false })).realms.some(realm => ['running', 'starting'].includes(realm.state)),
  });
  handle('realms:status', realmsStatus);
  // ---- the cards of the realm list in the game (game mode, background, description, expansion)
  const cardIds = async root => ({ coa: 1, ...Object.fromEntries((await realms.status(root, { live: false }).catch(() => ({ realms: [] }))).realms.filter(realm => realm.state !== 'absent' && realm.id).map(realm => [realm.key, realm.id])) });
  // The names follow the cards: the extra realms in realm.json (and the list), CoA through the network choice.
  const applyCardNames = async (root, cards) => {
    for (const key of ['wildcard', 'reborn', 'dawnrise']) if (cards.realms[key]?.name) await realms.setRealmName(root, key, realmCards.listName(cards.realms[key])).catch(() => {});
    if (cards.realms.coa) {
      const current = await network.readNetwork(root);
      // Name left empty: the name chosen in Who can join, without an earlier subtitle (" - …").
      const base = cards.realms.coa.name || current.name.split(' - ')[0].trim();
      const name = realmCards.listName({ ...cards.realms.coa, name: base });
      if (current.name !== name) await network.saveNetwork(root, { mode: current.mode, address: current.address, name }).catch(() => {});
    }
  };
  // A launcher that knows the cards meets this server for the first time: the official look, once; the player
  // changes it afterwards in the gear of each realm card.
  //By leewheel 2026年11月19日 authserver 只在启动时读国度列表（realmlist / RealmCards）：卡片行一改，正在跑的登录服
  // 仍旧发旧列表，玩家必须把整个服重启一次才看得到。这里改成「只重启登录服」——
  // 登录服只管登录与列表，已经在游戏里的玩家不受影响。
  // 返回 'now'（已重启，列表立刻生效）/ 'later'（登录服不是本包起的，下次启动生效）/ ''（没变或在没跑）。
  const authIsRunning = async () => {
    try { return (await requireControl().status()).some(service => service.id === 'auth' && service.state === 'running'); }
    catch { return false; }
  };
  const restartAuthForCards = async () => {
    try {
      await requireControl().stop('auth');
      await requireControl().start('auth');
      await realmsOnline().catch(() => {});
      return 'now';
    } catch { return 'later'; }
  };
  applyCards = async root => {
    if (!root || !inspectRepack(root).repack) return '';
    let cards = await realmCards.read(root);
    if (!cards.version) { cards = await realmCards.save(root, realmCards.DEFAULTS); await applyCardNames(root, cards); }
    const changed = await realmCards.apply(root, await cardIds(root));
    // 卡片行没变、或改的不是正在跑的这个服，就不用动登录服
    const touched = changed.some(relative => /authserver\.conf$/i.test(relative));
    if (!touched || !(await authIsRunning())) return '';
    return restartAuthForCards();
  };
  handle('cards:get', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    return { cards: await realmCards.read(serverPath()), perRealm: realmCards.perRealmSupported(serverPath()), modes: realmCards.GAME_MODES, images: realmCards.IMAGES, descriptions: realmCards.DESCRIPTIONS, coaName: (await network.readNetwork(serverPath())).name };
  });
  handle('cards:save', async value => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const cards = await realmCards.save(serverPath(), value);
    await applyCardNames(serverPath(), cards);
    //By leewheel 2026年11月19日 走 applyCards：它会判断登录服是否在跑，并在卡片行变化后只重启登录服
    const shown = await applyCards(serverPath()).catch(() => 'later');
    return { cards, shown, authRunning: shown === 'later' };
  });
  handle('realms:create', async (key, options) => {
    if (options?.start === true) {
      await realmBase(false);
      await realms.create(serverPath(), text(key, 12), { bots: Number(options?.bots) || undefined, notify: line => send('realms:progress', line) });
      //By leewheel 2026年11月19日 新国度的卡片行必须在登录服启动之前写进配置，否则登录服一起来就没有它
      await applyCards(serverPath()).catch(() => {});
      await realms.start(serverPath(), text(key, 12));
      await requireControl().start('auth');
      await realmsOnline();
    } else {
      await withMysql(() => realms.create(serverPath(), text(key, 12), { bots: Number(options?.bots) || undefined, notify: line => send('realms:progress', line) }));
      //By leewheel 2026年11月19日 不启动的国度同样要写卡片行；登录服正在跑时由 applyCards 单独重启它，列表立刻能看到
      await applyCards(serverPath()).catch(() => {});
    }
    // A server open to other PCs: the new realm's world port joins the firewall rules (Windows asks for the
    // administrator; refused, the realm stays created and Who can join > Open the firewall does it later).
    if ((await network.readNetwork(serverPath()).catch(() => ({}))).mode === 'open') {
      const ports = inspectRepack(serverPath()).ports;
      const extra = (await realms.status(serverPath(), { live: false }).catch(() => ({ realms: [] }))).realms.filter(realm => realm.state !== 'absent').map(realm => realm.worldPort).filter(Boolean);
      await network.openFirewall(serverPath(), { auth: ports.auth || 3724, world: ports.world || 8085, extra }).catch(error => send('realms:progress', error.message));
    }
    return realmsStatus();
  });
  // MySQL and the authserver started by a realm's own Start (the server was stopped): stopped again with the last world
  // stopped from a card, so the home page does not stay on "2 of 3 services running". "Start the server" keeps them.
  let baseByRealm = false;
  const mysqlRunning = async () => (await requireControl().status()).some(service => service.id === 'mysql' && service.state === 'running');
  const releaseBase = async () => {
    if (!baseByRealm) return;
    const c = requireControl();
    const world = (await c.status()).some(service => /world/i.test(service.id) && ['running', 'starting'].includes(service.state));
    //By leewheel 2026-11-03 改用【端口】判断国度是否还在跑：realms.status() 依赖 .state.json 的 pid，
    // 一旦记录过期就会误判"没有国度在跑"，接着 stopAll() 把 MySQL 停掉 —— MySQL 一停，所有国度的世界服
    // 都会优雅退出（就是"启动第二个，第一个停了"的现场）。端口在监听就一定不停。
    const realmPorts = (await realms.status(serverPath(), { live: false }).catch(() => ({ realms: [] }))).realms.map(realm => Number(realm.worldPort)).filter(Boolean);
    let realmOn = false;
    for (const port of realmPorts) if (await portOpen(port)) { realmOn = true; break; }
    if (world || realmOn) return;
    baseByRealm = false;
    await c.stopAll().catch(() => {});
  };
  handle('realms:start', async key => {
    assertServerFree();
    await fixManage(serverPath()).catch(() => {});
    await applyCards(serverPath()).catch(() => {});
    await network.applyNetwork(serverPath()).catch(() => {});
    //By leewheel 2026年11月9日 省电模式：开服前先把休眠时写进去的 AiPlayerbot.BotActiveAlone 还成玩家自己的值，
    // 免得机器人在"休眠值"上开起来，玩家进门还是没人跟。
    await eco.wakeStopped(serverPath(), text(key, 12)).catch(() => {});
    if (!(await mysqlRunning())) baseByRealm = true;
    await realmBase(false);
    // The CoA realm alone (its own world through the repack's scripts), without the realms marked to start with the server.
    if (text(key, 12) === 'coa') { if (await realms.anotherStarting(serverPath(), '')) throw new Error('A realm is starting: wait until it runs.'); await modules.keepRotationOff(serverPath()); await quietLogs(serverPath()); await requireControl().start('world'); }
    else await realms.start(serverPath(), text(key, 12));
    // The authserver once a world is up (the world applies the auth database updates).
    await requireControl().start('auth');
    await realmsOnline();
    return realmsStatus();
  });
  handle('realms:stop', async key => {
    if (text(key, 12) !== 'coa') { await realms.stop(serverPath(), text(key, 12)); await releaseBase(); return realmsStatus(); }
    // The CoA world alone, by its console: MySQL and the authserver stay for the other realms (the repack's supervisor
    // ends with its world). Stop all, on the home page, still stops everything.
    await stopCoaWorld();
    await releaseBase();
    return realmsStatus();
  });
  handle('realms:memory', key => realms.memoryFor(serverPath(), text(key, 12)));
  handle('realms:modules', key => realms.modulesOf(serverPath(), text(key, 12)));
  handle('realms:module', (key, id, state) => realms.setModule(serverPath(), text(key, 12), text(id, 20), text(state, 4)));
  handle('realms:options', async (key, options) => { if (text(key, 12) === 'coa') { await realms.setCoaAutostart(serverPath(), options?.autostart === true); return realmsStatus(); } await realms.setOptions(serverPath(), text(key, 12), { autostart: options?.autostart, bots: options?.bots }); return realmsStatus(); });
  //By leewheel 2026年11月9日 省电模式开关：写 Settings\repack.json（主服）或 Royaumes\<国度>\realm.json，关掉时立刻还原原值
  handle('realms:eco', async (key, on) => { await eco.setEnabled(serverPath(), text(key, 12), on === true); return realmsStatus(); });
  const onePurge = (name, work) => oneServerJob(`recreating the bots of ${name}`, () => withMysql(work));
  //By leewheel 2026年11月19日 清机器人带上它们的拍卖：house=false 时保留拍卖行机器人（AHBOT）的拍卖，
  // 结果里回传清了多少拍卖、退了多少笔竞价，界面上如实显示。
  handle('realms:purge', async (key, options) => {
    const k = text(key, 12);
    const house = options?.house !== false;
    let purged = null;
    await onePurge(realms.MODES[k]?.title || k, async () => { purged = await realms.purgeBots(serverPath(), k, { house }); });
    return { ...(await realmsStatus()), purged };
  });
  //By leewheel 2026年11月19日 国度备份 / 恢复 / 重置世界（移植上游 “Reset the world” 的做法）：
  // 重置会清空这个国度的角色与机器人数据，所以必须先整包备份、并要求玩家输入国度名；世界库 acore_world 共用，绝不碰。
  const realmStopped = async key => {
    const list = (await realms.status(serverPath(), { live: false }).catch(() => ({ realms: [] }))).realms;
    const realm = list.find(item => item.key === key);
    return !realm || !['running', 'starting', 'stopping'].includes(realm.state);
  };
  handle('realms:backups', async key => ({ backups: await realmMaintenance.list(serverPath(), text(key, 12)) }));
  handle('realms:backup', async key => {
    await ensureMysql();
    return realmMaintenance.backup(serverPath(), text(key, 12), { notify: line => send('realms:progress', line) });
  });
  handle('realms:reset', async (key, typedName) => {
    const k = text(key, 12);
    if (!(await realmStopped(k))) throw new Error('这个国度还在运行：请先停止它，再重置。');
    const realm = (await realms.status(serverPath(), { live: false }).catch(() => ({ realms: [] }))).realms.find(item => item.key === k);
    await ensureMysql();
    return realmMaintenance.reset(serverPath(), k, {
      typedName: text(typedName, 32), expectName: realm?.name || '', stopped: true,
      notify: line => send('realms:progress', line),
    });
  });
  handle('realms:restore', async (key, file) => {
    const k = text(key, 12);
    if (!(await realmStopped(k))) throw new Error('这个国度还在运行：请先停止它，再恢复备份。');
    await ensureMysql();
    return realmMaintenance.restore(serverPath(), k, file, { stopped: true, notify: line => send('realms:progress', line) });
  });
  handle('realms:disable', async (key, off) => { await withMysql(() => realms.setDisabled(serverPath(), text(key, 12), off === true)); return realmsStatus(); });
  handle('realms:openLogs', async key => { const error = await shell.openPath(path.join(serverPath(), 'Royaumes', text(key, 12).replace(/[^a-z]/g, ''), 'Logs')); if (error) throw new Error(error); });
  // The world console only reads and writes a bare file name (PlayerDump.DisallowPaths = 1), in the worldserver's own
  // folder (where manage.py starts it): the launcher moves the file to <server>\Characters, or puts it there to import.
  const pdumpFolder = () => path.join(serverPath(), 'Characters');
  const worldFolder = () => {
    try { const exe = JSON.parse(require('node:fs').readFileSync(path.join(serverPath(), '.state', 'world.json'), 'utf8')).exe; if (exe && String(exe).toLowerCase().startsWith(serverPath().toLowerCase())) return path.dirname(exe); } catch {}
    //By leewheel 2026-11-02 发布版的世界程序就在服务器根目录
    return require('./layout.cjs').serverLayout(serverPath()).kind === 'flat' ? serverPath() : path.join(serverPath(), 'Core');
  };
  // The players' characters and accounts (random bots left out), to pick from instead of typing.
  handle('chars:list', async () => {
    await ensureMysql();
    const rows = await serverTools().backup.query("SELECT c.name, a.username, c.level FROM acore_characters.characters c JOIN acore_auth.account a ON a.id = c.account WHERE a.username NOT LIKE 'RNDBOT%' ORDER BY a.username, c.name");
    const accounts = await serverTools().backup.query("SELECT username FROM acore_auth.account WHERE username NOT LIKE 'RNDBOT%' ORDER BY username");
    return { characters: rows.map(row => { const [name, account, level] = row.split('\t'); return { name, account, level: Number(level) || 0 }; }), accounts };
  });
  handle('chars:export', async name => {
    // CoA names may hold a space (« Lord Lapin »): the world console is given the character's guid, never its name.
    const who = text(name, 24).trim();
    if (!/^[\p{L}][\p{L} '-]{1,23}$/u.test(who)) throw new Error('Choose the character to export.');
    await ensureMysql();
    const [guid] = await serverTools().backup.query(`SELECT guid FROM acore_characters.characters WHERE name = '${who.replace(/'/g, "''")}'`);
    if (!Number(guid)) throw new Error(`No character named ${who} on this server.`);
    const bare = `squidbots-export-${Number(guid)}-${Date.now()}.sql`;
    const answer = await live.raCommand(serverPath(), `pdump write ${bare} ${Number(guid)}`, 60000);
    const written = path.join(worldFolder(), bare);
    if (!fs_exists(written)) throw new Error(answer || 'The world did not write the character: is the world running?');
    await fs.mkdir(pdumpFolder(), { recursive: true });
    const file = path.join(pdumpFolder(), `${who.replace(/[^\p{L}\p{N}-]+/gu, '_')}-${new Date().toISOString().slice(0, 10)}-${Number(guid)}.sql`);
    await fs.rename(written, file).catch(async () => { await fs.copyFile(written, file); await fs.unlink(written).catch(() => {}); });
    shell.showItemInFolder(file);
    return { file, answer };
  });
  handle('chars:import', async account => {
    const login = text(account, 20).trim();
    if (!/^[A-Za-z0-9]{2,20}$/.test(login)) throw new Error('Choose the game account that gets the character.');
    await ensureMysql();
    const [known] = await serverTools().backup.query(`SELECT id FROM acore_auth.account WHERE username = '${login.toUpperCase()}'`);
    if (!Number(known)) throw new Error(`No game account named ${login} on this server.`);
    await fs.mkdir(pdumpFolder(), { recursive: true });
    const result = await dialog.showOpenDialog(window, { title: '选择角色文件（.sql）', properties: ['openFile'], filters: [{ name: '角色数据（sql）', extensions: ['sql'] }], defaultPath: pdumpFolder() });
    if (result.canceled || !result.filePaths[0]) return null;
    const bare = `squidbots-import-${Date.now()}.sql`;
    const copy = path.join(worldFolder(), bare);
    await fs.copyFile(path.resolve(result.filePaths[0]), copy);
    try {
      const answer = await live.raCommand(serverPath(), `pdump load ${bare} ${login}`, 60000);
      if (!/success|loaded/i.test(answer)) throw new Error(answer || 'The world did not load the character.');
      return { answer };
    } finally { await fs.unlink(copy).catch(() => {}); }
  });
  //By leewheel 2026年12月7日 角色转服（Realm transfer）：把某账号在【一个国度】上的角色搬到【另一个国度】。
  //  · transfer:realmList 列某账号在各国度的角色（不同国度分开列表）
  //  · transfer:plan      零写入预览：只读，返回将搬运的角色要点（物品/邮件/宠物数量）
  //  · transfer:run       执行转服（要求源与目标国度都已停止；先备份源角色，再搬，出错回滚）
  //  · transfer:list      列已有的转服备份（可在 UI 上一键恢复）
  //  · transfer:restore   把某份备份导回原国度
  // 铁律：只搬个人数据，公会/好友/组队/频道/竞技场等社交关系一律不搬（表清单天然保证）。
  const transferRealmTitle = key => (realmTransfer.REALMS[key] || {}).title || key;
  const transferBusy = async keys => {
    const list = (await realms.status(serverPath(), { live: false }).catch(() => ({ realms: [] }))).realms;
    return list.filter(item => keys.includes(item.key) && ['running', 'starting', 'stopping'].includes(item.state)).map(item => item.key);
  };
  const transferOptions = options => ({
    username: String(text(options?.username, 20) || '').trim(),
    from: text(options?.from, 12),
    to: text(options?.to, 12),
    guids: Array.isArray(options?.guids) ? options.guids.map(Number).filter(Number.isFinite) : [],
  });
  handle('transfer:realmList', async username => {
    await ensureMysql();
    return realmTransfer.listAccountCharacters(serverPath(), text(username, 20));
  });
  handle('transfer:plan', async options => {
    await ensureMysql();
    return realmTransfer.plan(serverPath(), transferOptions(options));
  });
  handle('transfer:run', async options => {
    const opts = transferOptions(options);
    const busy = await transferBusy([opts.from, opts.to]);
    if (busy.length) throw new Error(`转服要求源与目标国度都已停止服务：请先停掉 ${busy.map(transferRealmTitle).join('、')}，再转服。`);
    await ensureMysql();
    return realmTransfer.transfer(serverPath(), { ...opts, notify: line => send('transfer:progress', line) });
  });
  handle('transfer:list', async () => ({ backups: await realmTransfer.listTransfers(serverPath()) }));
  handle('transfer:restore', async file => {
    const name = text(file, 200);
    const list = await realmTransfer.listTransfers(serverPath());
    const entry = list.find(item => item.file === name || item.name === name);
    if (!entry) throw new Error('找不到这份转服备份。');
    const back = entry.from ? await transferBusy([entry.from]) : [];
    if (back.length) throw new Error(`恢复要求目标国度停止服务：请先停掉 ${back.map(transferRealmTitle).join('、')}，再恢复。`);
    await ensureMysql();
    return realmTransfer.restore(serverPath(), entry.file, { notify: line => send('transfer:progress', line) });
  });
  //By leewheel 2026-11-02 建号后若选了 GM：用随包的 mysql 客户端补 account_access 表的一行。
  //（上游核心的 "account set gmlevel" 在本服上只打印成功、不落表，所以这里直接写库补齐。）
  //世界控制台是异步处理的：账号可能还没建好，所以重试几次直到表里出现这个账号。
  handle('repack:account', async (name, password, gm) => {
    const login = String(text(name, 20)).replace(/[^A-Za-z0-9]/g, '').toUpperCase();
    const result = await requireControl().createAccount(text(name, 20), text(password, 20), gm === true);
    if (gm === true && login) {
      const sql = `INSERT INTO acore_auth.account_access (id, gmlevel, RealmID, comment) SELECT id, 3, -1, 'launcher' FROM acore_auth.account WHERE UPPER(username) = '${login}' ON DUPLICATE KEY UPDATE gmlevel = 3`;
      let lastError = '';
      //世界控制台在满载（500 个机器人）时可能十几秒才处理完 account create：最多等 45 秒
      for (let attempt = 0; attempt < 45; attempt++) {
        try {
          await serverTools().backup.query(sql);
          const rows = await serverTools().backup.query(`SELECT COUNT(*) FROM acore_auth.account_access WHERE gmlevel = 3 AND id IN (SELECT id FROM acore_auth.account WHERE UPPER(username) = '${login}')`);
          if (Number(String(rows[0] ?? '').trim()) > 0) return result;
          lastError = `count=${JSON.stringify(rows)}`;
        } catch (error) { lastError = error.message; }
        await new Promise(resolve => setTimeout(resolve, 1000));
      }
      //By leewheel 2026-11-02 失败时留下证据，方便排查（写到启动器日志目录）
      await fs.mkdir(path.join(app.getPath('userData'), 'logs'), { recursive: true }).catch(() => {});
      await fs.appendFile(path.join(app.getPath('userData'), 'logs', 'account.log'), `${new Date().toISOString()} gm ${login} failed: ${lastError}\n`).catch(() => {});
      send('repack:notice', { key: 'account.gmFailed', text: 'GM 等级未能写入 account_access 表：请稍后在服务器设置里重试。' });
    }
    return result;
  });
  handle('repack:accountPassword', (name, password) => requireControl().createAccount(text(name, 20), text(password, 20), false, { change: true }));
  // The server's logs (CoreLogs): the console scrolls too fast, the files keep everything.
  handle('repack:openLogs', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const error = await shell.openPath(path.join(serverPath(), ...require('./layout.cjs').serverLayout(serverPath()).logs.split('/')));
    if (error) throw new Error(error);
  });
  handle('repack:openFolder', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const error = await shell.openPath(serverPath());
    if (error) throw new Error(error);
  });
  handle('repack:purgeBots', async () => {
    const found = requireControl();
    const builtIn = builtInBots(serverPath());
    if (!config.server.commands.purgeBots && !builtIn) throw new Error('这个服务端里没有安装机器人。');
    if (!inspectRepack(serverPath()).bots && !builtIn) throw new Error('这个服务端里没有安装机器人。');
    if ((await found.status()).some(service => service.id === 'world' && service.state !== 'stopped')) throw new Error('请先停止世界服务器。');
    //By leewheel 2026年11月6日 有外部命令就照参考启动器的方式跑；核心内置版改走 purgeBuiltInBots()
    return onePurge('Conquest of Azeroth', () => config.server.commands.purgeBots
      ? found.run(config.server.commands.purgeBots, 'purge-bots')
      : purgeBuiltInBots());
  });

  // ---- the bot package ----
  //By leewheel 2026年11月8日 机器人名字前缀（acore_world.coa_bot_settings.name_prefix）。
  // 核心启动时读一次并统一应用到已有机器人，所以改完必须重启服务器才生效。
  // 存量形态是「艾泽拉斯守护者 张三」（2026-11-03 全服改的）：库表存纯词，分隔空格由核心拼接时补。
  const BOT_PREFIX_KEY = 'name_prefix';
  const BOT_PREFIX_DEFAULT = '艾泽拉斯守护者';
  //By leewheel 2026年11月8日 上限按「字符数」而不是显示宽度：角色名第一段受
  // MAX_PLAYER_NAME_PART = 12 限制（汉字算 1 个字符），默认值「艾泽拉斯守护者」本身就 7 个，
  // 按老的「6 汉字」规则连默认值都存不进去。
  const BOT_PREFIX_MAX_CHARS = 12;
  const BOT_PREFIX_MIN_CHARS = 2;
  const botPrefixTarget = () => {
    const serverRoot = path.join(launcherRootFolder(), 'Server');
    //By leewheel 2026年11月9日 连哪个库不再看 worldserver.conf 猜：按 Server\my.ini 的 port 决定，
    // 账号取配套的 admin-client.ini（老大 2026-11-09 明确要求）。
    // 以前只读 worldserver.conf，配置里写 3396 就往 3396 连，库没起/端口不对全是同一句错。
    const conn = require('./db-config.cjs').mysqlConnOf(serverRoot);
    return { serverRoot, conn };
  };
  //By leewheel 2026年11月9日 只认 MySQL 错误码，别拿错误文本里的表名当判据：
  // 以前 /coa_bot_settings/ 匹配到“命令行回显里的表名”，于是连不上库也会显示成“表还没建”，误导排查。
  const dbErrorOf = error => {
    const message = String(error?.message || error || '');
    const code = (/\bERROR\s+(\d{4})\b/.exec(message) || [])[1] || '';
    const line = message.split(/\r?\n/).map(part => part.trim()).filter(Boolean).pop() || message;
    if (code === '1146' || /Table '.*' doesn't exist/i.test(line)) return { reason: 'no-table', message: line };
    if (code === '1049' || /Unknown database/i.test(line)) return { reason: 'no-database', message: line };
    if (code === '1045' || /Access denied/i.test(line)) return { reason: 'db-auth', message: line };
    //By leewheel 2026年11月9日 1046 = 连上了但没选库。以前这条落到 db-down 分支，
    // 界面上显示成“数据库没有启动”，同样误导；现在单列一条。
    if (code === '1046' || /No database selected/i.test(line)) return { reason: 'db-no-schema', message: line };
    return { reason: 'db-down', message: line };
  };
  const connText = conn => `${conn.host}:${conn.port}（用户 ${conn.user || '(未配置)'}，来源 ${conn.source || 'my.ini'}）`;
  // 字符数：汉字与英文字母都算 1 个（与核心 CheckPlayerName 的口径一致）
  const prefixChars = text => [...String(text || '')].length;
  //By leewheel 2026年11月8日 库表只存纯词：所有空白清掉，避免存成「艾泽拉斯守护者 」再拼出两个空格
  const cleanPrefix = raw => String(raw ?? '').replace(/\s+/g, '');
  handle('bots:prefix', async () => {
    if (!serverPath()) return { ok: false, reason: 'no-server', message: '还没设置服务器目录' };
    const { serverRoot, conn } = botPrefixTarget();
    try {
      const value = await releaseUpdate.mysqlQuery(serverRoot, `SELECT setting_value FROM coa_bot_settings WHERE setting_key='${BOT_PREFIX_KEY}'`, conn);
      return { ok: true, prefix: cleanPrefix(value) || cleanPrefix(BOT_PREFIX_DEFAULT), maxChars: BOT_PREFIX_MAX_CHARS, minChars: BOT_PREFIX_MIN_CHARS, default: cleanPrefix(BOT_PREFIX_DEFAULT) };
    } catch (error) {
      // 库没起 / 表还没建 / 账号不对：分别说清是哪一种，并把连的是谁写出来
      const info = dbErrorOf(error);
      return { ok: false, reason: info.reason, message: `${info.message}｜连接 ${connText(conn)}`, target: connText(conn), maxChars: BOT_PREFIX_MAX_CHARS, minChars: BOT_PREFIX_MIN_CHARS, default: cleanPrefix(BOT_PREFIX_DEFAULT) };
    }
  });
  handle('bots:prefix:set', async value => {
    if (!serverPath()) throw new Error('还没设置服务器目录');
    const text = cleanPrefix(value);
    if (!text) throw new Error('前缀不能为空');
    if (prefixChars(text) < BOT_PREFIX_MIN_CHARS) throw new Error(`前缀太短：至少要 ${BOT_PREFIX_MIN_CHARS} 个字符`);
    if (prefixChars(text) > BOT_PREFIX_MAX_CHARS) throw new Error(`前缀太长：最多 ${BOT_PREFIX_MAX_CHARS} 个字符（汉字也算 1 个，当前 ${prefixChars(text)}）`);
    const { serverRoot, conn } = botPrefixTarget();
    // 用 UNHEX 传值，彻底避开引号/反斜杠把 SQL 拼坏
    const hex = Buffer.from(text, 'utf8').toString('hex');
    try {
      await releaseUpdate.mysqlQuery(serverRoot,
        `INSERT INTO coa_bot_settings (setting_key, setting_value) VALUES ('${BOT_PREFIX_KEY}', CONVERT(UNHEX('${hex}') USING utf8mb4)) ON DUPLICATE KEY UPDATE setting_value = VALUES(setting_value)`,
        conn);
    } catch (error) {
      const message = String(error?.message || error).split(/\r?\n/).filter(line => !/Using a password/i.test(line)).pop() || String(error?.message || error);
      throw new Error(`写入数据库失败（数据库没启动？）：${message}`);
    }
    return { ok: true, prefix: text, maxChars: BOT_PREFIX_MAX_CHARS, minChars: BOT_PREFIX_MIN_CHARS };
  });

  const requireBots = () => { if (!bots) throw new Error('No bot package is configured.'); if (!serverPath()) throw new Error('Choose the server folder first.'); };
  handle('bots:check', async force => { requireBots(); return bots.check(serverPath(), { force: force === true }); });
  handle('bots:install', async () => {
    requireBots();
    const found = requireControl();
    if (!inspectRepack(serverPath()).repack) throw new Error('Install the server first: the bots go on top of it.');
    const states = await found.status();
    const other = states.find(service => service.state === 'foreign');
    if (other) throw new Error(`Another server is running on port ${other.port} (${other.other || 'another program'}). Stop it, then install the bots.`);
    if (states.some(service => service.id === 'world' && service.state !== 'stopped')) throw new Error('Stop the worldserver first.');
    if (busyFiles) throw new Error('Another file operation is running.');
    busyFiles = true;
    upgradeState.log = [];
    try {
      // The bot installer needs the repack's database settings, written at its first start.
      if (!inspectRepack(serverPath()).started) await found.start('mysql');
      // With the repack updates (GitHub releases) the bots come inside the repack: its own installer is run,
      // nothing is downloaded from the old bots channel.
      if (config.server?.updatesUrl) await bots.runInstaller(serverPath());
      else await bots.install(serverPath());
    } finally { busyFiles = false; }
    const addonInstalled = await offerBotsAddon().catch(() => '');
    return { ...(await serverInfo()), addonInstalled };
  });

  // ---- settings of the server (.conf) ----
  // A realm other than CoA: the same page, its values inherited from CoA, its own, or set by its game mode.
  const realmKey = value => (realms.MODES[text(value, 12)] ? text(value, 12) : '');
  handle('srvconf:overview', async realm => { const overview = await serverTools().config.overview(); const memory = { totalMb: Math.round(os.totalmem() / 1048576), freeMb: Math.round(os.freemem() / 1048576) }; return { ...(realmKey(realm) ? await realms.settingsOf(serverPath(), realmKey(realm), overview) : overview), memory }; });
  handle('srvconf:save', async (changes, realm) => {
    if (!Array.isArray(changes)) throw new Error('Nothing to save.');
    if (realmKey(realm)) return realms.saveSettings(serverPath(), realmKey(realm), changes.slice(0, 200).map(change => ({ file: text(change?.file, 80), key: text(change?.key, 100), value: text(change?.value, 400), reset: change?.reset === true })));
    return serverTools().config.save(changes.slice(0, 500).map(change => ({ file: text(change?.file, 80), key: text(change?.key, 100), value: text(change?.value, 400), kind: text(change?.kind, 10) })));
  });
  handle('srvconf:backups', () => serverTools().config.backups());
  handle('srvconf:index', () => serverTools().config.index());
  // A profile: the player's own values in a file, to keep, share or put on another server.
  handle('srvconf:exportProfile', async () => {
    requireServer();
    const settingsList = await serverTools().config.profile();
    const current = await network.readNetwork(serverPath()).catch(() => null);
    const day = new Date().toISOString().slice(0, 10);
    const result = await dialog.showSaveDialog(window, { title: '保存设置配置档', defaultPath: path.join(app.getPath('documents'), `squidbots-profile-${day}.json`), filters: [{ name: 'SquidBots 配置档', extensions: ['json'] }] });
    if (result.canceled || !result.filePath) return null;
    const bots = inspectRepack(serverPath()).bots;
    await fs.writeFile(result.filePath, JSON.stringify({ format: 'squidbots-profile', version: 1, createdAt: new Date().toISOString(), launcher: app.getVersion(), bots: bots?.version || '', settings: settingsList, network: current?.chosen ? { mode: current.mode, address: current.address, name: current.name } : null }, null, 2));
    return { file: result.filePath, count: settingsList.length };
  });
  handle('srvconf:importProfile', async () => {
    requireServer();
    const result = await dialog.showOpenDialog(window, { title: '打开设置配置档', properties: ['openFile'], filters: [{ name: 'SquidBots 配置档', extensions: ['json'] }] });
    if (result.canceled || !result.filePaths[0]) return null;
    let data = null;
    try { data = JSON.parse((await fs.readFile(result.filePaths[0], 'utf8')).replace(/^\uFEFF/, '')); } catch {}
    if (data?.format !== 'squidbots-profile' || !Array.isArray(data.settings)) throw new Error('This file is not a SquidBots settings profile.');
    const settingsList = data.settings.slice(0, 3000).filter(item => item && typeof item.file === 'string' && typeof item.key === 'string').map(item => ({ file: text(item.file, 80), key: text(item.key, 100), value: text(item.value, 400) }));
    const net = data.network && typeof data.network === 'object' ? { mode: data.network.mode === 'open' ? 'open' : 'local', address: text(data.network.address, 253), name: text(data.network.name, 32) } : null;
    return { name: path.basename(result.filePaths[0]), createdAt: text(data.createdAt, 40), bots: text(data.bots, 20), settings: settingsList, network: net };
  });
  handle('srvconf:restore', id => serverTools().config.restore(text(id, 40)));

  // ---- backups ----
  const ensureMysql = async () => { const found = serverControl(); if (found && config.server.services.some(service => service.id === 'mysql')) await found.start('mysql'); };
  // SQL for the support: reading only, unless the player allowed changes (then a backup of the databases comes first).
  handle('sql:run', async (query, allowChanges) => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const { writes } = sqlConsole.check(String(query || '').slice(0, 20000), allowChanges === true);
    await ensureMysql();
    let backup = '';
    if (writes) backup = (await serverTools().backup.create({ label: 'before-sql', includeWorld: true, reason: 'automatic' }))?.name || 'done';
    return { ...(await sqlConsole.run(serverPath(), String(query).slice(0, 20000), { allowChanges: allowChanges === true })), backup };
  });
  const verify = require('./verify.cjs');
  const watch = { world: null, crashes: null, restarts: [], ecoAt: 0 };
  serverStartOnOpen = async () => {
    if (!serverPath() || !inspectRepack(serverPath()).repack || serverBusy()) return;
    const services = await requireControl().status();
    if (services.some(service => /world/i.test(service.id) && service.state !== 'stopped')) return;
    await startEverything();
    send('repack:services', await requireControl().status().catch(() => []));
  };
  serverWatch = async () => {
    const root = serverPath();
    const found = serverControl();
    // The states are always followed (a start by the launcher is seen as starting, then running); the actions wait.
    if (!root || !found) return;
    const quiet = !serverBusy() && !found.states.size;
    const services = await found.status().catch(() => null);
    if (!services) return;
    //By leewheel 2026年11月9日 省电模式每分钟看一眼（serverWatch 本身 20 秒一轮，这里自己节流）：
    // 更新、备份、国度任务进行中（quiet 为假）一律不动配置，免得和别的写配置撞车。
    // 补丁更新（releaseBusy / releaseQueueBusy）同样算“忙”：那时候正在写 playerbots.conf，
    // 省电模式再去还原原值就会把刚写进去的参数盖掉。
    if (quiet && !releaseBusy && !releaseQueueBusy && Date.now() - watch.ecoAt >= 60000) { watch.ecoAt = Date.now(); await eco.tick(root).catch(() => {}); }
    const world = services.find(service => /world/i.test(service.id))?.state || null;
    const count = (await verify.crashes(root, 2).catch(() => [])).length;
    const crashed = watch.crashes !== null && count > watch.crashes;
    const before = watch.world;
    Object.assign(watch, { world, crashes: count });
    if (before === 'starting' && world === 'running' && !window?.isFocused()) notifyUser('ready');
    if (before === 'running' && world !== 'running' && crashed) {
      // At most 3 restarts an hour: a world that crashes at every start is left stopped.
      watch.restarts = watch.restarts.filter(at => Date.now() - at < 3600000);
      if (quiet && settings.restartWorldOnCrash && world === 'stopped' && watch.restarts.length < 3) { watch.restarts.push(Date.now()); notifyUser('restarted'); startEverything().catch(() => {}); }
      else notifyUser('crash');
    }
    //By leewheel 2026年11月7日 老大明确要求：启动器**不再自动做每日备份**。
    // 原来这里每天静默跑一次 backup.create('daily')，全程占用 server 任务锁，
    // 玩家在更新/启服时会撞上「请等每日备份完成」而卡住，而且备份本身
    // 也在玩家不知情时吃磁盘 I/O。备份改为**只能手动**（界面「立即备份」按钮），
    // 需要备份时由老大自己决定。
    //End By leewheel
  };
  // ---- the achievements of the random bots (see bot-achievements.cjs): once after the update to 2.8, then on demand
  const achievementsMarker = root => path.join(root, 'Settings', 'maintenance.json');
  const cleanAchievements = root => withMysql(async () => {
    if ((await requireControl().status()).some(item => /world/i.test(item.id) && item.state !== 'stopped')) throw new Error('Stop the server first: the bots would write their achievements again while it runs.');
    if ((await realms.status(root, { live: false }).catch(() => ({ realms: [] }))).realms.some(realm => ['running', 'starting', 'stopping'].includes(realm.state))) throw new Error('Stop the realms first.');
    const done = await botAchievements.purge(root, serverTools().backup, { notify: line => send('maintenance:progress', line) });
    const marker = JSON.parse(await fs.readFile(achievementsMarker(root), 'utf8').catch(() => '{}'));
    await fs.writeFile(achievementsMarker(root), JSON.stringify({ ...marker, achievementsCleaned: new Date().toISOString() }, null, 2));
    return done;
  });
  cleanAchievementsOnce = async root => {
    const bots = repackUpdate.installed(root).bots || '';
    if (!bots || repackUpdate.compareVersions(bots, '2.8') < 0) return;
    if (JSON.parse(await fs.readFile(achievementsMarker(root), 'utf8').catch(() => '{}')).achievementsCleaned) return;
    send('update:event', { event: 'step', text: 'Cleaning the achievements of the random bots (a backup first)' });
    await cleanAchievements(root);
  };
  handle('maintenance:achievementsSize', async () => {
    if (!serverPath() || !(await requireControl().status()).some(item => item.id === 'mysql' && item.state === 'running')) return null;
    return botAchievements.sizes(serverPath(), serverTools().backup);
  });
  handle('maintenance:achievements', () => oneServerJob('the cleaning of the bots achievements', () => cleanAchievements(serverPath())));
  handle('backup:list', () => serverTools().backup.list());
  handle('backup:create', async options => { await ensureMysql(); return serverTools().backup.create({ label: text(options?.label, 40), includeWorld: options?.includeWorld === true }); });
  handle('backup:restore', name => oneServerJob('the restore of a backup', async () => {
    await ensureMysql();
    const world = config.server.services.find(service => service.id === 'world');
    await realms.stopAll(serverPath());
    return serverTools().backup.restore(text(name, 80), { worldPort: world?.port });
  }));
  handle('backup:remove', name => serverTools().backup.remove(text(name, 80)));
  handle('backup:openFolder', async () => {
    const folder = path.join(serverTools().root, 'Backups');
    await fs.mkdir(folder, { recursive: true });
    const error = await shell.openPath(folder);
    if (error) throw new Error(error);
  });

  // ---- moving to a new version of the server ----
  handle('upgrade:state', () => ({ ...upgradeState, log: upgradeState.log.slice(-200) }));
  handle('upgrade:prepare', async () => {
    requireServer();
    const folder = serverPath();
    let release = null;
    if (repackUpdater) { try { release = await repackUpdater.peek(); } catch (error) { release = { error: error.message }; } }
    let botsRelease = null;
    if (bots?.bots.manifestUrl) { try { botsRelease = await bots.updater.peek(); } catch (error) { botsRelease = { error: error.message }; } }
    let previous = null;
    try { previous = folder ? JSON.parse(await fs.readFile(path.join(folder, '.coa-launcher', 'previous.json'), 'utf8')) : null; } catch {}
    if (previous && !inspectRepack(previous.path).repack) previous = null;
    const installed = folder && repackUpdater ? await repackUpdater.installedVersion(folder) : '';
    return { previous, current: folder ? { ...inspectRepack(folder), installed } : null, release, botsRelease, suggested: folder && release?.version ? suggestFolder(folder, release.version) : '' };
  });
  handle('upgrade:chooseFolder', async purpose => {
    const result = await dialog.showOpenDialog(window, {
      title: purpose === 'old' ? '选择旧整合包目录' : '为新版本选择一个空文件夹',
      properties: purpose === 'old' ? ['openDirectory'] : ['openDirectory', 'createDirectory'],
      defaultPath: serverPath() ? path.dirname(serverPath()) : 'C:\\',
    });
    if (result.canceled || !result.filePaths[0]) return null;
    return inspectRepack(result.filePaths[0]);
  });
  handle('upgrade:migrate', async options => {
    const target = serverPath();
    if (!target) throw new Error('Choose the server folder first.');
    if (upgradeState.running) throw new Error('An upgrade is already running.');
    assertServerFree();
    upgradeState.running = true;
    upgradeState.log = [];
    upgradeNotify({ step: options?.check ? 'check' : 'migrate' });
    try {
      if ((await requireControl().status()).some(item => item.id === 'world' && item.state !== 'stopped')) throw new Error('Stop the worldserver first.');
      return await upgrade.migrate({ from: text(options?.from, 400), to: target, check: options?.check === true, force: options?.force === true, noBots: options?.noBots === true });
    } finally {
      upgradeState.running = false;
      upgradeNotify({ step: 'idle' });
    }
  });
  handle('upgrade:cancel', () => { upgrade.cancel(); repackUpdater?.cancel(); bots?.updater.cancel(); });
  handle('upgrade:revert', async () => {
    const current = serverPath();
    if (!current || upgradeState.running || busyFiles) throw new Error('Another operation is running.');
    let previous = null;
    try { previous = JSON.parse(await fs.readFile(path.join(current, '.coa-launcher', 'previous.json'), 'utf8')); } catch {}
    if (!previous?.path || !inspectRepack(previous.path).repack) throw new Error('The previous version is no longer there.');
    const found = requireControl();
    if ((await found.status()).some(service => service.state !== 'stopped' && service.state !== 'foreign')) await found.stopAll();
    await saveInstallPath('server', path.resolve(previous.path));
    return serverInfo();
  });
  handle('upgrade:run', async options => {
    requireServer();
    const oldRoot = serverPath();
    if (!oldRoot || !repackUpdater) throw new Error('Choose the server folder first.');
    if (upgradeState.running || busyFiles) throw new Error('Another operation is running.');
    assertServerFree();
    const target = path.resolve(text(options?.folder, 400));
    assertFolder(target);
    await assertLocalDrive(target);
    const old = inspectRepack(oldRoot);
    if (target.toLowerCase() === path.resolve(oldRoot).toLowerCase() || target.toLowerCase().startsWith(path.resolve(oldRoot).toLowerCase() + path.sep)) throw new Error('Install the new version next to the current one, not inside it.');
    const entries = await fs.readdir(target).catch(() => []);
    if (entries.length && !inspectRepack(target).repack && !entries.includes('.coa-launcher')) throw new Error('Choose an empty folder for the new version.');
    upgradeState.running = true;
    upgradeState.log = [];
    const warnings = [];
    const say = line => upgradeNotify({ line });
    try {
      upgradeNotify({ step: 'stop' });
      const oldControl = requireControl();
      if ((await oldControl.status()).some(service => service.state !== 'stopped' && service.state !== 'foreign')) { say('Stopping the current server…'); await oldControl.stopAll(); }

      upgradeNotify({ step: 'install' });
      say(`Installing the new version in ${target}…`);
      await repackUpdater.idle();
      busyFiles = true;
      try { await repackUpdater.update(target, { components: settings.components.server }); }
      finally { busyFiles = false; }
      try {
        await fs.copyFile(path.join(oldRoot, 'Settings/network.json'), path.join(target, 'Settings/network.json'));
        await network.applyNetwork(target);
      } catch {}

      upgradeNotify({ step: 'prepare' });
      say('First start of the new database…');
      const fresh = new ServerControl({ root: target, services: config.server.services, commands: config.server.commands });
      await fresh.start('mysql');

      // Bots that were on the old server come back on the new one: package, then its installer.
      if (bots && old.bots && options?.bots !== false) {
        upgradeNotify({ step: 'bots' });
        say(`Installing ${config.server.bots.name} on the new version…`);
        await fresh.stopAll();
        await bots.install(target);
      }
      await fresh.stopAll();

      upgradeNotify({ step: 'migrate' });
      if (options?.migrate !== false && old.hasData) {
        const result = await upgrade.migrate({ from: oldRoot, to: target, force: true, noBots: options?.bots === false });
        say(`Accounts: ${result.summary.result?.accounts ?? '?'} · characters: ${result.summary.result?.characters ?? '?'}`);
      } else say('No migration asked: the new version starts with an empty realm.');

      upgradeNotify({ step: 'settings' });
      const carried = await new ServerConfig(oldRoot).carryTo(target);
      if (carried.applied.length) say(`Settings carried over: ${carried.applied.join(', ')}`);
      if (carried.skipped.length) warnings.push(`Settings not found in the new version: ${carried.skipped.join(', ')}`);
      if (JSON.stringify(inspectRepack(target).ports) !== JSON.stringify(old.ports)) {
        await fs.copyFile(path.join(oldRoot, 'Settings/repack.json'), path.join(target, 'Settings/repack.json'));
        say('Ports carried over from the current server.');
      }
      if (old.bots && !inspectRepack(target).bots) warnings.push('The bots were on the old server and are not on the new one yet: install them from the Server tab.');
      if (options?.purgeBots && inspectRepack(target).bots && config.server.commands.purgeBots) {
        say('Deleting the random bots so they are created again with the new version…');
        await fresh.run(config.server.commands.purgeBots, 'purge-bots');
      }

      upgradeNotify({ step: 'switch' });
      await fs.writeFile(path.join(target, '.coa-launcher', 'previous.json'), JSON.stringify({ path: oldRoot, release: old.release, switchedAt: new Date().toISOString() }, null, 2));
      await saveInstallPath('server', target);
      say(`The launcher now uses ${target}. The previous version stays in ${oldRoot}.`);
      upgradeNotify({ step: 'done' });
      return { ok: true, folder: target, previous: oldRoot, warnings, info: await serverInfo() };
    } catch (error) {
      upgradeNotify({ step: 'failed', line: error.message });
      throw error;
    } finally {
      upgradeState.running = false;
      upgradeNotify({});
    }
  });

  // ---- reinstalling CoA + Bots from scratch (Verification > Troubleshooting) ----
  // Next to the current server, never over it: a fresh package prepared from the game, the bots, our navigation maps,
  // then the accounts, characters, bots, realms and settings of the current server copied in. The current folder is
  // only read: a failure puts the launcher back on it, and it is offered for deletion only once the new one started.
  const folderBytes = async folder => {
    let total = 0;
    const walk = async dir => { for (const entry of await fs.readdir(dir, { withFileTypes: true }).catch(() => [])) { const file = path.join(dir, entry.name); if (entry.isDirectory()) await walk(file); else total += (await fs.stat(file).catch(() => ({ size: 0 }))).size; } };
    await walk(folder);
    return total;
  };
  const freeBytes = folder => { try { const disk = require('node:fs').statfsSync(folder); return disk.bavail * disk.bsize; } catch { return Infinity; } };
  const reinstallTarget = current => {
    const day = new Date().toISOString().slice(0, 10).replace(/-/g, '');
    const base = path.join(path.dirname(current), `${path.basename(current).replace(/-reinstall-\d{8}(-\d+)?$/, '')}-reinstall-${day}`);
    let candidate = base;
    for (let i = 2; fs_exists(candidate) && i < 100; i++) candidate = `${base}-${i}`;
    return candidate;
  };
  const reinstallNeed = async current => {
    const entry = feed?.repack;
    // The zip and its unpacked files, the game data taken from the client (about 4 GB), our navigation maps (1.9 GB
    // downloaded, about 5 GB unpacked), and the databases copied over.
    return (entry?.bytes || 0) * 3 + 4e9 + 7e9 + await folderBytes(path.join(current, 'mysql', 'data'));
  };
  const previousOf = async current => {
    try {
      const previous = JSON.parse(await fs.readFile(path.join(current, '.coa-launcher', 'previous.json'), 'utf8'));
      return previous?.path && inspectRepack(previous.path).repack && path.resolve(previous.path).toLowerCase() !== path.resolve(current).toLowerCase() ? previous : null;
    } catch { return null; }
  };
  handle('reinstall:prepare', async () => {
    requireServer();
    const current = serverPath();
    if (!current) return null;
    const target = reinstallTarget(current);
    const previous = await previousOf(current);
    return {
      available: !!feed?.repack?.sha256 && !!config.server?.updatesUrl,
      folder: target, need: await reinstallNeed(current), free: freeBytes(path.dirname(current)),
      game: !!gameDataPath(), realms: (await realms.status(current, { live: false }).catch(() => ({ realms: [] }))).realms.filter(realm => realm.state !== 'absent').map(realm => realm.key),
      previous: previous?.reinstall ? { path: previous.path, bytes: await folderBytes(previous.path) } : null,
    };
  });
  handle('reinstall:run', async () => {
    requireServer();
    const old = serverPath();
    if (!old || !feed?.repack?.sha256) throw new Error('The full server is not on the channel yet.');
    if (!gameDataPath()) throw new Error('Choose your game folder first: the server takes its game data from it.');
    if (game) throw new Error('Close the game first.');
    if (upgradeState.running || busyFiles || assembling || update.busy) throw new Error('Another operation is running.');
    assertServerFree();
    const need = await reinstallNeed(old);
    const free = freeBytes(path.dirname(old));
    if (free < need) throw new Error(`Free at least ${Math.ceil((need - free) / 1e9)} GB more on ${path.parse(old).root.replace(/\\$/, '')}: the new install goes next to the current one.`);
    const target = reinstallTarget(old);
    assertFolder(target);
    await assertLocalDrive(target);
    const before = inspectRepack(old);
    const oldRealms = (await realms.status(old, { live: false }).catch(() => ({ realms: [] }))).realms.filter(realm => realm.state !== 'absent').map(realm => realm.key);
    upgradeState.running = true;
    upgradeState.log = [];
    const say = line => upgradeNotify({ line });
    let switched = false;
    try {
      upgradeNotify({ step: 'backup' });
      say('Backup of the databases (Backups, « before-reinstall »)…');
      await lendMysql(() => serverTools().backup.create({ label: 'before-reinstall', reason: 'automatic' }));

      upgradeNotify({ step: 'stop' });
      say('Stopping the server…');
      await realms.stopAll(old);
      await requireControl().stopAll();

      upgradeNotify({ step: 'install' });
      say(`Downloading and unpacking a fresh server in ${target}…`);
      await fs.mkdir(target, { recursive: true });
      busyFiles = true;
      try { await installPackage(target); } finally { busyFiles = false; }
      // The player's own files of the repack: ports and remote console, who can join, the realm cards, MySQL tuning,
      // the settings the admin keeps (own-settings.json, read by coa_bots.py and coa_update.py).
      for (const name of ['repack.json', 'network.json', 'realm-cards.json', 'my.ini.custom', 'own-settings.json']) {
        await fs.copyFile(path.join(old, 'Settings', name), path.join(target, 'Settings', name)).catch(() => {});
      }
      await network.applyNetwork(target).catch(() => {});
      await fs.mkdir(path.join(target, '.coa-launcher'), { recursive: true });
      await fs.writeFile(path.join(target, '.coa-launcher', 'previous.json'), JSON.stringify({ path: old, release: before.release, switchedAt: new Date().toISOString(), reinstall: true }, null, 2));
      settings.instances = [...new Set([old, target].map(item => path.normalize(item)).concat(settings.instances))].slice(0, 12);
      await saveInstallPath('server', target);
      switched = true;

      upgradeNotify({ step: 'prepare' });
      say('Preparing the server from your game, then the bots and the navigation maps (about 30 minutes)…');
      await assembleServerOnce(undefined, { inside: true });
      await requireControl().stopAll();

      upgradeNotify({ step: 'migrate' });
      if (before.hasData) {
        // The extra realms first get their (empty) databases and realm list line here, then their data with the rest.
        if (oldRealms.length) {
          await requireControl().start('mysql');
          for (const key of oldRealms) {
            const saved = JSON.parse(await fs.readFile(path.join(old, 'Royaumes', key, 'realm.json'), 'utf8').catch(() => '{}'));
            say(`Realm ${saved.name || key}…`);
            const made = await realms.create(target, key, { notify: say });
            for (const name of (await fs.readdir(path.join(old, 'Royaumes', key)).catch(() => [])).filter(item => /\.json$/i.test(item) && item !== 'realm.json')) {
              await fs.copyFile(path.join(old, 'Royaumes', key, name), path.join(target, 'Royaumes', key, name));
            }
            await fs.writeFile(path.join(target, 'Royaumes', key, 'realm.json'), JSON.stringify({ ...made, name: saved.name || made.name, autostart: saved.autostart !== false, disabled: saved.disabled === true }, null, 2));
            if (saved.disabled) await realms.setDisabled(target, key, true).catch(() => {});
          }
          await requireControl().stopAll();
        }
        const result = await upgrade.migrate({ from: old, to: target, force: true, realms: oldRealms });
        say(`Accounts: ${result.summary.result?.accounts ?? '?'} · characters: ${result.summary.result?.characters ?? '?'}`);
      } else say('The current server has no characters yet: nothing to copy.');

      upgradeNotify({ step: 'settings' });
      const edits = await new ServerConfig(old).carryEdits(target, { sameRelease: !!before.release && before.release === inspectRepack(target).release });
      const carried = await new ServerConfig(old).carryTo(target);
      const applied = [...new Set([...edits.applied, ...carried.applied])];
      say(applied.length ? `Settings carried over: ${applied.join(', ')}` : 'No changed setting to carry over.');
      const skipped = [...new Set([...edits.skipped, ...carried.skipped])];
      if (skipped.length) say(`Not carried over (absent from the new version or refused): ${skipped.join(', ')}`);

      upgradeNotify({ step: 'test' });
      say('Test start of the new server (the first one brings the copied characters up to date: it can take a few minutes)…');
      await prepareStart();
      await requireControl().startAll();
      await requireControl().stopAll();

      upgradeNotify({ step: 'done' });
      say(`Done: the launcher now uses ${target}. The previous server stays in ${old} until you delete it (Verification).`);
      return { ok: true, folder: target, previous: old, info: await serverInfo() };
    } catch (error) {
      upgradeNotify({ step: 'failed', line: error.message });
      if (switched) {
        await Promise.resolve(assembler.stopMmaps(target)).catch(() => {});
        await requireControl().stopAll().catch(() => {});
        await saveInstallPath('server', old);
        say(`The launcher is back on ${old}: nothing was changed there. The unfinished install stays in ${target} for the support.`);
      }
      throw error;
    } finally {
      upgradeState.running = false;
      upgradeNotify({});
    }
  });
  // The server left behind by a reinstall, deleted on the player's word once the new one runs. Its backups move to
  // the new server first.
  handle('reinstall:removeOld', async () => {
    requireServer();
    const current = serverPath();
    const previous = await previousOf(current);
    if (!previous?.reinstall) throw new Error('There is no previous server to delete.');
    if (upgradeState.running || busyFiles || assembling) throw new Error('Another operation is running.');
    const old = path.resolve(previous.path);
    if (current.toLowerCase().startsWith(old.toLowerCase() + path.sep) || old.toLowerCase().startsWith(path.resolve(current).toLowerCase() + path.sep)) throw new Error('The two servers are inside each other: delete the folder by hand.');
    if ((await requireControl().status()).some(service => service.state !== 'stopped' && service.state !== 'foreign')) throw new Error('Stop the server first.');
    if ((await realms.status(old, { live: false }).catch(() => ({ realms: [] }))).realms.some(realm => ['running', 'starting', 'stopping'].includes(realm.state))) throw new Error('A realm of the previous server still runs.');
    const backups = path.join(old, 'Backups');
    if (fs_exists(backups)) {
      const kept = path.join(current, 'Backups', `previous-${path.basename(old)}`);
      await fs.mkdir(path.dirname(kept), { recursive: true });
      await fs.rename(backups, kept).catch(() => fs.cp(backups, kept, { recursive: true }));
    }
    await fs.rm(old, { recursive: true, force: true, maxRetries: 3 });
    await fs.rm(path.join(current, '.coa-launcher', 'previous.json'), { force: true });
    settings.instances = settings.instances.filter(item => path.resolve(item).toLowerCase() !== old.toLowerCase());
    await persist({ ...settings });
    return serverInfo();
  });

  // ---- support report ----
  handle('support:report', async () => {
    const client = await clientInfo();
    const server = await serverInfo().catch(() => null);
    const summary = [
      `${config.appName} ${appVersion()} — ${new Date().toISOString()}`,
      support.systemSummary(),
      '',
      `Game: ${client.installed ? `installed, release ${client.version || '?'}` : 'not installed'}`,
      `Game folder: ${client.path || '-'}`,
      `Realm address: ${client.realmlist}`,
      `Game update state: ${client.progress.phase} ${client.progress.message || ''}`,
      '',
      server ? `服务器目录：${server.path || '-'}` : '未配置本地服务器。',
      server?.details ? `整合包：${server.details.release || '?'}（启动器识别版本 ${server.version || '-'}）` : '',
      server?.bots ? `机器人：${server.bots.installed ? `${server.bots.version}，适用于 ${server.bots.builtFor}` : '未安装'}` : '',
      server ? `服务：${server.services.map(service => `${service.name} ${service.state}`).join('、')}` : '',
    ].filter(line => line !== undefined).join('\n');
    const zip = await support.buildReport({ summary, gameRoot: client.installed ? client.path : '', serverRoot: server?.path || '' });
    const stamp = new Date().toISOString().slice(0, 16).replace(/[-:T]/g, '');
    const result = await dialog.showSaveDialog(window, { title: '保存支持报告', defaultPath: path.join(app.getPath('desktop'), `support-${stamp}.zip`), filters: [{ name: '压缩包', extensions: ['zip'] }] });
    if (result.canceled || !result.filePath) return null;
    await fs.writeFile(result.filePath, zip);
    shell.showItemInFolder(result.filePath);
    return { file: result.filePath, size: zip.length, discord: !!config.discordUrl };
  });
  handle('link:discord', async () => { if (config.discordUrl) await shell.openExternal(config.discordUrl); });
  handle('link:baseClient', async () => { if (config.game.baseClient) await shell.openExternal(config.game.baseClient.url); });

  handle('launcher:check', force => launcherUpdates.check({ force: force === true }));
  //By leewheel 2026年11月9日 自更新的两个操作：忽略这个版本 / 取消下载
  handle('launcher:skip', () => { launcherUpdates.skip(); return launcherUpdates.status; });
  handle('launcher:cancel', () => { launcherUpdates.cancel(); return launcherUpdates.status; });
  handle('notify:test', () => { if (!Notification.isSupported()) throw new Error('Windows notifications are not available here.'); notifyUser('ready'); return true; });
  // Clean the logs: the old ones (world-console.log.1 …) always, the big current ones only with every world stopped
  // (a running world writes in them). Only files of the Logs folders, never a folder.
  handle('verify:cleanLogs', async () => {
    if (!serverPath()) throw new Error('Choose the server folder first.');
    const root = serverPath();
    const folders = [require('./layout.cjs').serverLayout(root).logs, 'Core/Logs', 'CoA-Bots/Core/Logs', ...(await fs.readdir(path.join(root, 'Royaumes')).catch(() => [])).map(key => `Royaumes/${key}/Logs`)];
    const worldOn = (await requireControl().status()).some(service => /world/i.test(service.id) && service.state !== 'stopped')
      || (await realms.status(root, { live: false }).catch(() => ({ realms: [] }))).realms.some(realm => ['running', 'starting', 'stopping'].includes(realm.state));
    let deleted = 0;
    let freed = 0;
    let kept = 0;
    for (const folder of folders) {
      const dir = path.join(root, ...folder.split('/'));
      for (const name of await fs.readdir(dir).catch(() => [])) {
        const file = path.join(dir, name);
        const stat = await fs.lstat(file).catch(() => null);
        if (!stat?.isFile()) continue;
        const old = /\.\d+$/.test(name) || /\.log\.\d+/i.test(name);
        const big = stat.size > 100 * 1024 ** 2;
        if (!old && !big) continue;
        if (!old && worldOn) { kept++; continue; }
        if (await fs.unlink(file).then(() => true, () => false)) { deleted++; freed += stat.size; } else kept++;
      }
    }
    return { deleted, freed, kept, worldOn };
  });
  handle('verify:archiveCrashes', () => { if (!serverPath()) throw new Error('Choose the server folder first.'); return require('./verify.cjs').archiveCrashes(serverPath()); });
  handle('launcher:install', () => launcherUpdates.install());
  //By leewheel 2026-11-03 与点标题栏 X 走同一条关闭路径（隐藏窗口的自动化测试用它，验证真的会停服再退出）
  handle('debug:close', async () => { closeWithNotice().catch(() => {}); return true; });
  //By leewheel 2026-11-03 只允许从界面打开 GitHub / Discord 链接
  handle('shell:open', async url => {
    const target = String(url || '');
    if (!/^https:\/\/(github\.com|www\.github\.com|discord\.gg|discord\.com)\//i.test(target)) throw new Error('只允许打开 GitHub 或 Discord 链接。');
    await shell.openExternal(target);
    return true;
  });

  //By leewheel 2026-11-03 日志编码：AC 在中文 Windows 上写的是 ANSI(GBK)，按 UTF-8 读中文全是乱码。
  // 两种都解一次，谁的"替换符"少就用谁（GBK 文件用 GBK 解得 0 个，UTF-8 文件用 GBK 解会一大堆）。
  const decodeLog = buffer => {
    const utf8 = new TextDecoder('utf-8').decode(buffer);
    const badUtf8 = (utf8.match(/\uFFFD/g) || []).length;
    if (!badUtf8) return utf8;
    let gbk = '';
    try { gbk = new TextDecoder('gbk').decode(buffer); } catch { return utf8; }
    const badGbk = (gbk.match(/\uFFFD/g) || []).length;
    return badGbk < badUtf8 ? gbk : utf8;
  };
  handle('server:log', async (realm = '', lines = 200) => {
    const root = serverPath();
    if (!root) return { path: '', lines: [], size: 0, mtime: 0, missing: true, running: false, realm: '' };
    const layout = require('./layout.cjs').serverLayout(root);
    const control = serverControl();
    const services = control ? await control.status().catch(() => []) : [];
    const worldService = services.find(service => /world/i.test(service.id));
    let running = worldService ? ['running', 'starting'].includes(worldService.state) : false;
    let file = path.join(root, ...String(layout.logs || 'logs').split('/'), 'Server.log');
    if (realm) {
      //By leewheel 2026-11-03 国度也有自己的日志：Royaumes\<key>\Logs\Server.log（同样是 GBK），运行状态看它自己的端口
      file = path.join(root, 'Royaumes', String(realm), 'Logs', 'Server.log');
      const list = await realms.status(root, { live: false }).catch(() => ({ realms: [] }));
      running = (list.realms || []).some(item => item.key === realm && ['running', 'starting'].includes(item.state));
    }
    let stat = null;
    try { stat = await fs.stat(file); } catch { return { path: file, lines: [], size: 0, mtime: 0, missing: true, running, realm: String(realm) }; }
    const want = Math.max(20, Math.min(600, Number(lines) || 200));
    const handle = await fs.open(file, 'r').catch(() => null);
    if (!handle) return { path: file, lines: [], size: stat.size, mtime: stat.mtimeMs, missing: true, running, realm: String(realm) };
    try {
      const span = Math.min(stat.size, 96 * 1024);
      const buffer = Buffer.alloc(span);
      await handle.read(buffer, 0, span, stat.size - span);
      const text = decodeLog(buffer).replace(/^\uFEFF/, '');
      const all = text.split(/\r?\n/);
      if (stat.size > span) all.shift();
      return { path: file, lines: all.slice(-want), size: stat.size, mtime: stat.mtimeMs, missing: false, running, realm: String(realm) };
    } finally { await handle.close().catch(() => {}); }
  });
  // 这里把明细给界面：哪个文件的哪个键、现在是什么、主服（基准）是什么，玩家才知道到底改了哪些。
  handle('realm:changed', async key => {
    const root = serverPath();
    if (!root || !key) return { count: 0, items: [], configs: '' };
    const own = path.join(root, 'Royaumes', String(key), 'settings.json');
    let saved = null;
    try { saved = JSON.parse((await fs.readFile(own, 'utf8')).replace(/^\uFEFF/, '')); } catch { return { count: 0, items: [], configs: '' }; }
    const configsDir = path.join(root, ...String(require('./layout.cjs').serverLayout(root).configs || 'configs').split('/'));
    const grab = (text, wanted) => {
      const found = new RegExp(`^[ \\t]*${String(wanted).replace(/[.*+?^${}()|[\\]\\\\]/g, '\\\\$&')}[ \\t]*=[ \\t]*(.*)$`, 'm').exec(text);
      return found ? found[1].trim() : '';
    };
    const items = [];
    for (const [file, keys] of Object.entries(saved || {})) {
      if (!keys || typeof keys !== 'object') continue;
      const baseText = await fs.readFile(path.join(configsDir, ...String(file).split('/')), 'utf8').catch(() => '');
      for (const [name, value] of Object.entries(keys)) items.push({ file, key: name, value: String(value), base: grab(baseText, name) });
    }
    return { count: items.length, items, configs: configsDir };
  });
  //By leewheel 2026-11-05 本机核心的编译时间：发布包里的 worldserver.exe 时间戳。
  // 用途：补丁发布时间早于这个时间，说明补丁内容早就编进当前整合包了，不能再提示“有新版本”。
  const coreBuiltAt = async () => {
    const root = serverPath();
    if (!root) return 0;
    const relative = String(require('./layout.cjs').serverLayout(root).world || 'worldserver.exe');
    const stat = await fs.stat(path.join(root, ...relative.split('/'))).catch(() => null);
    return stat ? stat.mtimeMs : 0;
  };
  //End By leewheel
  //By leewheel 2026年11月8日 玩家点过「忽略」的版本不再提示。
  // 版本命名不一致（远端 20261108、本地 2026.11.08.11）会造成误报，比较逻辑兜不住时，
  // 必须给玩家一个能关掉横幅的出口——老大实弹：横幅一直挂着，更新完也关不掉。
  const dropIgnored = list => {
    const ignored = new Set((settings.ignoredReleases || []).map(String));
    return ignored.size ? list.filter(item => !ignored.has(String(item?.version || ''))) : list;
  };
  //By leewheel 2026年11月8日 本机基线：整合包 Server\RELEASE.json 声明的版本，
  // 或上次整轮更新成功后推进到的版本（.coa-launcher\baseline.json）。
  // 这条是“记录”，不是“猜文件时间”——取不到就返回 {date:0}，此时一个补丁都不跳过（宁可多装，绝不漏装）。
  const currentBaseline = root => releaseBaseline.readBaseline({
    root,
    serverRoot: serverPath() || (root ? path.join(root, 'Server') : ''),
  });
  handle('release:check', async () => {
    const root = launcherRootFolder();
    const installed = await releaseUpdate.installedVersion(root);
    const coreRelease = serverPath() ? String(inspectRepack(serverPath()).release || '') : '';
    //By leewheel 20261212 先对齐基线（磁盘为准），再算队列：空壳 Release 把基线推到未来之后，
    // 12.11 那条会被当成"整合包已自带"补记进历史，玩家从此收不到任何游戏更新提示。
    await releaseBaseline.reconcile({ root, serverRoot: serverPath() || path.join(root, 'Server') }).catch(() => {});
    const history = await releaseUpdate.readHistory(root);
    //By leewheel 20261212 当前版本以**磁盘上真实的**RELEASE.json 为准：历史记录可能被空壳 Release 顶高，
    // 那样会把还停在旧包的玩家判成"已是最新"。
    const current = coreRelease || installed;
    //By leewheel 2026年11月8日 基线取代 builtAt：不再用 worldserver.exe 的修改时间去猜“内容已在包里”
    const baseline = currentBaseline(root);
    let releases = [];
    let error = '';
    //By leewheel 2026-11-05 多取一些 release（最多 30 个），否则只装最新一个会漏掉中间的补丁
    try { releases = await releaseUpdate.listReleases({ fetchImpl: netFetch, token: '', api: config.githubApi, perPage: 30 }); } catch (caught) { error = caught.message; }
    //End By leewheel
    //By leewheel 2026年11月8日 整合包已经自带的老补丁：这一次补记进 history（标记来源），之后不再反复计算。
    // 只写 history，不动 last-update.json，免得主页“核心版本”被旧版本顶回去。
    //By leewheel 2026年11月9日 更新正在进行时不做这件事：history 是“读—改—写”，
    // 和 applyOnePatch 里的 recordVersion 撞在一起会丢掉刚记上的那一版，导致装过的补丁又排回队列。
    if (releases.length && baseline.date && !releaseBusy && !releaseQueueBusy) {
      const covered = releaseUpdate.baselineCovered({ releases, history, baseline: baseline.version });
      if (covered.length) await releaseUpdate.recordBaselineVersions(root, covered).catch(() => {});
    }
    const historyNow = releases.length && baseline.date ? await releaseUpdate.readHistory(root) : history;
    const latest = releases[0] || null;
    return {
      current,
      builtAt: await coreBuiltAt(),
      baseline,
      latest,
      asset: latest ? releaseUpdate.pickAsset(latest) : null,
      //By leewheel 2026-11-05 待装补丁队列：按发布顺序【旧 → 新】，供界面一次装齐
      pending: dropIgnored(releaseUpdate.pendingReleases({ releases, history: historyNow, current, baseline: baseline.version })),
      //End By leewheel
      releases: releases.slice(0, 10),
      history: historyNow,
      updateDir: path.join(root, 'Update'),
      error,
    };
  });
  handle('release:history', () => releaseUpdate.readHistory(launcherRootFolder()));
  //By leewheel 2026年11月4日 每次打开启动器自动查一次新版本：只读 releases 元数据（不下载、不改文件），
  // 没网就静默失败。函数赋值给模块级变量，供块外的启动定时器调用（见文件顶部 autoCheckRelease 声明）。
  autoCheckRelease = () => {
    if (releaseAutoPromise) return releaseAutoPromise;
    releaseAutoPromise = (async () => {
      const note = line => {
        //By leewheel 2026年11月4日 自动查更新留一行痕，出问题（比如都被墙）时能查：
        // 只写 userData\release-check.log，超过 64KB 就清空重来，不堆文件。
        // 注意：本文件的 fs 是 node:fs/promises，同步 API 要单独 require，否则这里静默失败（踩过）。
        try {
          const fsSync = require('node:fs');
          const file = path.join(app.getPath('userData'), 'release-check.log');
          const stat = fsSync.statSync(file, { throwIfNoEntry: false });
          if (stat && stat.size > 64 * 1024) fsSync.rmSync(file, { force: true });
          fsSync.appendFileSync(file, `${new Date().toISOString()} ${line}\n`);
        } catch {}
      };
      try {
        const root = launcherRootFolder();
        const installed = await releaseUpdate.installedVersion(root);
        const coreRelease = serverPath() ? String(inspectRepack(serverPath()).release || '') : '';
        //By leewheel 20261212 与 release:check 同一口径：先按磁盘对齐基线，再以磁盘版本为当前版本。
        // 自动检查是玩家最常走的路径，这里不同步的话，手动点「检查更新」能看到新版本、
        // 开机自动查却永远说「已是最新」（2026-12-12 实弹）。
        await releaseBaseline.reconcile({ root, serverRoot: serverPath() || path.join(root, 'Server') }).catch(() => {});
        const current = coreRelease || installed;
        const history = await releaseUpdate.readHistory(root);
        //By leewheel 2026-11-05 自检改按"还缺几个补丁"判断：第一次运行 history 为空时要能发现全部补丁，
        // 而不是只看最新一个；全部装完后 pending 为空就不会再弹更新。
        const releases = await releaseUpdate.listReleases({ fetchImpl: netFetch, token: '', api: config.githubApi, perPage: 30 });
        //By leewheel 2026年11月8日 同样改用基线（记录），不再看 exe 修改时间
        const baseline = currentBaseline(root);
        if (baseline.date && !releaseBusy && !releaseQueueBusy) {
          const covered = releaseUpdate.baselineCovered({ releases, history, baseline: baseline.version });
          if (covered.length) { await releaseUpdate.recordBaselineVersions(root, covered).catch(() => {}); }
        }
        const historyNow = await releaseUpdate.readHistory(root);
        const pending = dropIgnored(releaseUpdate.pendingReleases({ releases, history: historyNow, current, baseline: baseline.version }));
        const latest = pending.length ? pending[pending.length - 1] : (releases[0] || null);
        if (!latest) { note(`已是最新（未发布任何版本） current=${current || '?'}`); send('release:available', { found: false, current }); return null; }
        const asset = latest.asset || releaseUpdate.pickAsset(latest);
        const newer = pending.length > 0;
        const info = newer ? {
          version: latest.version, current, pendingCount: pending.length,
          notes: String(latest.notes || '').slice(0, 4000),
          publishedAt: latest.publishedAt, url: latest.url,
          asset,
        } : null;
        note(newer ? `发现 ${pending.length} 个待装补丁，最新 ${latest.version}（当前 ${current || '?'}，资源 ${asset?.name || '无'}）` : `已是最新 current=${current || '?'} 待装 0 个`);
        //End By leewheel
        send('release:available', info ? { found: true, info } : { found: false, current, latest: latest.version });
        return info;
      } catch (error) {
        note(`检查失败：${String(error.message || error).slice(0, 160)}`);
        send('release:available', { found: false, error: String(error.message || error).slice(0, 200) });
        return null;
      }
    })();
    return releaseAutoPromise;
  };
  handle('release:autoCheck', async () => { const info = await autoCheckRelease(); return { found: !!info, info }; });
  //By leewheel 2026年11月8日 忽略某个版本：写进设置，横幅立刻消失，之后检查也不再提示这一个版本
  handle('release:ignore', async version => {
    const v = String(version || '');
    if (!v) return false;
    const next = [...new Set([...(settings.ignoredReleases || []).map(String), v])].slice(-30);
    await persist({ ...settings, ignoredReleases: next }).catch(() => {});
    send('release:available', { found: false, current: await releaseUpdate.installedVersion(launcherRootFolder()) });
    return true;
  });
  //By leewheel 2026年11月4日 定时器就放在定义旁边（同一作用域），不再从别处引用函数名——
  // 之前把定时器写在 main 末尾、函数写在这里，跨作用域拿不到就是 ReferenceError。
  if (!smokeDir) setTimeout(() => autoCheckRelease().catch(() => {}), 3000).unref();
  handle('release:cancel', () => { try { releaseAbort?.abort(); } catch {} return true; });
  //By leewheel 2026-11-05 单个补丁的安装流程抽成函数：队列与单独安装共用同一段实现。
  // queue = { index, total, last } 时表示处于队列中，中间补丁不发"完成"进度，避免界面提前收工。
  async function applyOnePatch(options, queue = null) {
    if (releaseBusy) throw new Error('更新正在进行中，请等它完成。');
    if (!options?.asset?.url) throw new Error('没有可用的更新包。');
    const root = launcherRootFolder();
    const version = String(options.version || options.asset.version || 'latest').replace(/[^A-Za-z0-9._-]+/g, '-');
    //By leewheel 2026年11月11日 更新用的服务端目录和「启动服务器」必须同源同结果：
    // 老大实测“按启动服务器能起 MySQL，自动更新却说 mysql\bin\mysqld.exe 不存在”，
    // 就是这里自己拼 path.join(root,'Server')，遇到根目录本身就是 Server 的放法就拼成 Server\Server。
    const serverRoot = serverDirIn(root);
    const clientRoot = path.join(root, 'Client');
    if (!fs_exists(serverRoot) || !fs_exists(clientRoot)) throw new Error('先把目录整理成 Server 与 Client 两个目录（启动器会自动整理）。');
    //By leewheel 2026年11月11日 更新前先验目录完整性：缺件的目录更新到一半只会更乱，先中止说清楚缺什么。
    dirIntegrity.assertServerReady(serverRoot);
    //By leewheel 2026年11月19日 端口守卫：本包要用的端口被别的目录的程序占着就不动手（防 SQL 灌进别人的库）
    await assertUpdatePortsFree(serverRoot);
    releaseBusy = true;
    releaseAbort = new AbortController();
    Object.assign(releaseState, { busy: true, version, phase: 'download', message: '准备中', pct: 0, done: false, failed: false, error: '', errorLog: '', result: null, at: new Date().toISOString() });
    const folder = path.join(root, 'Update', version);
    const zip = path.join(folder, options.asset.name || 'update.zip');
    const extract = path.join(folder, 'extracted');
    //By leewheel 2026年11月9日 老大要求：强制更新与自动更新都必须明确显示“现在下载/执行的是哪一个压缩包”。
    // 以前界面只有“解压更新包 · 正在解压”，队列里换了包也看不出来装的是哪一版 —— 出问题根本对不上账。
    // 这里把包名、包序号、版本号一起塞进每一条进度事件，界面单独一行展示，关掉弹窗重开也能读回来。
    const assetName = String(options.asset?.name || path.basename(zip) || '更新包');
    const patchInfo = queue
      ? { pkg: assetName, pkgIndex: queue.index, pkgTotal: queue.total, pkgVersion: version }
      : { pkg: assetName, pkgIndex: 1, pkgTotal: 1, pkgVersion: version };
    const patchTag = queue && queue.total > 1 ? `（第 ${queue.index}/${queue.total} 个补丁）` : '';
    //End By leewheel
    // 每一次进度都同步进主进程状态：界面关了再打开，也能拿到“现在到哪一步了”
    const progress = payload => {
      //By leewheel 2026-11-05 队列里只有最后一个补丁才允许报"完成"，中间改为"第 n/N 个完成，继续下一个"
      //By leewheel 2026年11月8日 中间态原来借用 'apply'，界面会把指示灯整排倒退到“停止服务器”；改专用 'next'，
      // 界面据此把步骤全部标成已完成但不算整体完成（进度条停在 99%，不会跳成 100%）。
      const base = queue && !queue.last && payload.phase === 'done'
        ? { ...payload, phase: 'next', pct: 99, message: `第 ${queue.index}/${queue.total} 个补丁完成，继续下一个` }
        : payload;
      //By leewheel 2026年11月9日 包信息统一补在最后，调用点不必逐个关心
      const actual = { ...base, ...patchInfo };
      Object.assign(releaseState, {
        busy: true,
        version,
        phase: actual.phase || releaseState.phase,
        message: actual.message || releaseState.message,
        pct: typeof actual.pct === 'number' ? actual.pct : releaseState.pct,
        ...patchInfo,
      });
      send('release:progress', actual);
      //End By leewheel
    };
    try {
      await fs.rm(folder, { recursive: true, force: true });
      await fs.mkdir(folder, { recursive: true });
      progress({ phase: 'download', version, message: `正在下载 ${assetName}${patchTag}`, pct: 0 });
      //By leewheel 2026年11月6日 下载优先走测速最快的源（缓存 6 小时），并给界面带上下载速度与剩余时间。
      const ranked = await rankedMirrors(options.asset.url);
      //By leewheel 2026年11月4日 下载走“国内镜像优先、GitHub 最后”（镜像列表在 launcher.config.json 的 downloadMirrors）
      //By leewheel 2026年12月1日 下载速度原来每 0.5 秒取一次瞬时值，而且**采样窗口没到就把 kbps 置 0** ——
      // 结果是文案在「正在下载 · 7.6 MB/s，剩余约 40 秒」和光秃秃的「正在下载」之间每半秒来回切一次，
      // 老大看到的就是“速度一直在闪”。改法三条：
      //   ① 采样窗口拉到 1 秒，窗口没到时**沿用上一次的值**，绝不归零；
      //   ② 瞬时值再走一遍指数平滑（新值权重 0.4），分段并发时各段快慢不均也不会让数字乱蹦；
      //   ③ 推送节流到 200ms，减少 IPC 与重绘。
      let speedSample = { at: Date.now(), done: 0 };
      let smoothKbps = 0;
      let shownKbps = 0;
      let lastPush = 0;
      const fetched = await releaseUpdate.download(options.asset.url, zip, {
        fetchImpl: netFetch,
        signal: releaseAbort.signal,
        mirrors: ranked.length ? ranked : config.downloadMirrors,
        //By leewheel 2026年11月30日 包够大才开分段并发下载（实测 GitHub 支持 Range，4 段有 2.85x 加速）
        expectedSize: Number(options.asset.size) || 0,
        onProgress: (done, total) => {
          const now = Date.now();
          const elapsed = (now - speedSample.at) / 1000;
          if (elapsed >= 1) {
            const instant = ((done - speedSample.done) / 1024) / elapsed;
            smoothKbps = smoothKbps > 0 ? smoothKbps * 0.6 + instant * 0.4 : instant;
            speedSample = { at: now, done };
          }
          //By leewheel 2026年12月1日 滞回：显示值变化不足 15% 就不改。
          // 光平滑不够 —— 真实速度 7.5 MB/s 时，平滑后的值仍在 7680 这个取整阈值上下小幅摆动，
          // 显示就会 7/8/7/8 来回跳（实测 60 次刷新跳 26 次）。加了滞回才真正稳。
          const kbps = Math.round(smoothKbps);
          if (kbps > 0 && (shownKbps === 0 || Math.abs(kbps - shownKbps) / shownKbps >= 0.15)) shownKbps = kbps;
          const displayKbps = shownKbps || kbps;
          // 200ms 内不重复推：进度条不需要更高频，界面重绘越少越稳
          if (now - lastPush < 200 && done < total) return;
          lastPush = now;
          const pct = total ? Math.floor((done / total) * 100) : null;
          const left = displayKbps > 0 && total ? Math.max(0, Math.round((total - done) / 1024 / displayKbps)) : null;
          progress({
            phase: 'download', version, done, total, pct,
            kbps: displayKbps, left,
            //By leewheel 2026年11月9日 包名在专用那一行（release-pkg）常驻显示，这里只放速度，避免同一行太挤
            message: displayKbps > 0
              ? `正在下载 · ${formatSpeed(displayKbps)}${left !== null ? `，剩余约 ${formatLeft(left)}` : ''}`
              : '正在下载',
          });
        },
      });
      progress({ phase: 'download', version, pct: 100, message: `${assetName} 下载完成${fetched.mirror ? `（镜像 ${fetched.mirror}）` : '（GitHub 直连）'}` });
      //By leewheel 2026年11月9日 解压阶段必须写明在解压哪一个包（截图里原来只有“解压更新包 · 正在解压”）
      progress({ phase: 'extract', version, message: `正在解压 ${assetName}`, pct: null });
      await releaseUpdate.extractZip(zip, extract, line => progress({ phase: 'extract', version, message: String(line).slice(0, 200), pct: null }));
      progress({ phase: 'apply', version, message: '正在归位到 Server / Client', pct: null });
      //By leewheel 2026年11月4日 归位前必须先停服：SQL 要导库、exe/配置/MPQ 要被覆盖，
      // 世界服还在跑会锁住文件、还会往库里写数据。国度与主服世界服先停（各自存角色），
      // 然后把 MySQL 拉起来，保证按库名导入 SQL 用的是活的数据库连接。
      progress({ phase: 'apply', version, message: '正在停止服务器（世界服要存角色，可能要 1~2 分钟）', pct: null });
      const stopReport = await stopAllServices(line => progress({ phase: 'apply', version, message: String(line).slice(0, 200), pct: null }), serverRoot).catch(() => ({}));
      //By leewheel 2026年11月9日 停不下来就别动文件：世界服还占着 worldserver.exe，覆盖只会失败，
      // 更糟的是它可能还在存角色。这里当场中止，把“该怎么做”说清楚，而不是丢一句 EBUSY。
      if (stopReport?.worldStillRunning) {
        throw new Error('世界服还在运行，已中止这次更新（文件正被占用，强行覆盖会把服务端弄坏）。请先在游戏里退出、把服务器正常关掉，再点更新');
      }
      //By leewheel 2026年11月9日 国度还在存角色时数据库必须继续跑，这时候导库会把角色数据写坏。
      if (stopReport?.realmsStillSaving) {
        throw new Error('国度还在保存角色，暂时不能更新（此时数据库不能停）。请等一两分钟、确认国度都停下来，再点更新');
      }
      //By leewheel 20261228 停完服务再停仪表盘，并等它的 python.exe 真正退出，
      // 这样覆盖 Runtime/python/libcrypto-3.dll 等运行库时不会再被占用。
      progress({ phase: 'apply', version, message: '正在停止机器人仪表盘（释放 Python 运行库占用）', pct: null });
      await stopDashboardBeforeUpdate(line => progress({ phase: 'apply', version, message: String(line).slice(0, 200), pct: null }));
      //By leewheel 2026年11月8日 换文件之前先把数据库弄活：起不来就当场中止，绝不再“文件换完、库没导”。
      // 以前这里是 serverControl()?.start('mysql') + .catch(() => {})：设置里没有服务器目录时
      // serverControl() 直接是 null，整句被 ?. 短路，数据库一步都没启动，最后只报“连不上数据库”。
      progress({ phase: 'sql', version, message: '正在准备数据库（必要时自动启动 MySQL）', pct: null });
      const usableConns = await ensureUpdateDatabase(serverRoot, line => progress({ phase: 'sql', version, message: String(line).slice(0, 200), pct: null }));
      progress({ phase: 'sql', version, message: '数据库已就绪，开始更新', pct: null });
      const sqlRun = { startedAt: Date.now(), ok: 0, failed: 0 };
      //By leewheel 2026年11月8日 livePhase 记住“现在到底在哪一步”：日志行只更新文案，绝不改阶段，
      // 这样“注入客户端补丁档 / 导入数据库”的指示灯才不会被打回“停止服务器”。
      let livePhase = 'apply';
      const result = await releaseUpdate.applyUpdate({
        root, world: extract, serverRoot, clientRoot,
        onPhase: phase => {
          livePhase = phase;
          progress({ phase, version, message: RELEASE_PHASE_LABEL[phase] || '', pct: null });
        },
        onLine: line => progress({ phase: livePhase, version, message: String(line).slice(0, 300), pct: null }),
        //By leewheel 2026年11月8日 阶段内真实进度（注入补丁档逐条推进），让进度条真的在走
        onPhaseProgress: (phase, done, total) => progress({ phase, version, message: `${RELEASE_PHASE_LABEL[phase] || phase} ${done}/${total}`, pct: spanPct(phase, done, total) }),
        //By leewheel 2026年11月6日 先出清单再逐条导入：界面显示“正在导入 3/13 某文件”，日志逐条记 OK/FAIL
        onSqlPlan: (plan, meta = {}) => {
          sqlRun.total = plan.length;
          const run = sqlLog.startRun(root, { version, origin: '自动更新', files: plan });
          Object.assign(sqlRun, run);
          //By leewheel 2026年12月1日 已导入过的数量：全跳过时界面要说“已是最新”，不能显示“准备导入 0 个”
          sqlRun.skipped = Number(meta.skipped) || 0;
          const skipNote = sqlRun.skipped ? `（跳过 ${sqlRun.skipped} 个已导入过的）` : '';
          progress({
            phase: 'sql', version, pct: 86,
            message: sqlRun.skipped && !plan.length
              ? `数据脚本已是最新：跳过 ${sqlRun.skipped} 个已导入过的`
              : `准备导入 ${plan.length} 个数据脚本${skipNote}`,
            sqlPlan: plan.length, sqlSkipped: sqlRun.skipped,
          });
        },
        onSqlFileStart: file => progress({
          phase: 'sql', version,
          //By leewheel 2026年11月8日 导入数据库按文件数推进 86%→96%，不再一直钉在 90%
          pct: spanPct('sql', file.index - 1, file.total),
          message: `正在导入 ${file.index}/${file.total}：${file.label}`,
          sqlCurrent: file.label, sqlIndex: file.index, sqlTotal: file.total,
        }),
        onSqlFileDone: file => {
          if (file.ok) sqlRun.ok++; else sqlRun.failed++;
          sqlLog.recordFile(root, file);
          if (!file.ok) progress({ phase: 'sql', version, pct: null, message: `导入失败 ${file.index}/${file.total}：${file.label}（${String(file.error || '').slice(0, 120)}）`, sqlCurrent: file.label, sqlIndex: file.index, sqlTotal: file.total });
        },
        importSqlFiles: options.importSql !== false,
        conns: usableConns,
        //By leewheel 2026年11月8日 库已由 ensureUpdateDatabase 提前确认（连不上早就中止了），
        // 这里只需要一个兜底等待值；原来引用的 mysqlReady 已经在重构时删掉，残留引用会直接崩
        // “mysqlReady is not defined”（老大 2026-11-08 在线更新实弹）。
        waitMs: 120000,
      });
      //By leewheel 2026年12月1日 全跳过（total=0）也要写小计，否则日志文件里只剩标题没有结论
      if (sqlRun.total || sqlRun.skipped) {
        sqlLog.finishRun(root, sqlRun, { failed: result.sql?.failures || [], note: `数据脚本日志：${sqlLog.logFile(root)}${sqlRun.skipped ? `（本次跳过 ${sqlRun.skipped} 个已导入过的）` : ''}` });
      }
      //By leewheel 2026年11月5日 没导成的 SQL 记成待办（.coa-launcher/pending-sql.json），
      // 下次启动服务器 / 下次开启动器时自动补导，绝不要求玩家手动开库。
      //By leewheel 2026年11月6日 单个脚本导入失败不再中断整目录：这里把失败清单报给玩家，
      // 并把“还有没导成功的”记成待办（成功的不受影响，下次补导是幂等的）。
      //By leewheel 2026年11月7日 数据脚本失败必须让整次更新失败：不再记“待办”、不再写“更新成功”。
      // 旧行为“失败也记成功”正是上一个包把服务端弄坏却没人发现的原因。
      const sqlFailures = result.sql?.failures || [];
      if (sqlFailures.length) {
        const list = sqlFailures.slice(0, 3).map(item => `${item.database || '默认库'}/${item.file}`).join('、');
        throw new Error(`有 ${sqlFailures.length} 个数据脚本没导入成功：${list}${sqlFailures.length > 3 ? ' …' : ''}。更新未完成`);
      }
      if (result.sqlPending) throw new Error(`数据库未就绪，数据脚本没有导入：${result.sqlPending}。更新未完成`);
      await clearPendingSql(root);
      //By leewheel 2026年11月6日 启动器自替换：按常规做法——独立助手等本进程退出后改名替换
      // （运行中的 exe 既不能改名也不能覆盖，只有进程退出后才允许，所以必须由别的程序来做）。
      if (result.launcherPending) {
        //By leewheel 2026年11月15日 替换只有独立更新器一条路（Update\Update.exe），不再有任何兜底分支：
        // 兜底只会让两套逻辑抢同一个文件，反而谁都换不干净。
        launcherSwap.ensureUpdater(root);
        const meta = launcherSwap.readStagedMeta(root) || {};
        const stagedExe = path.join(root, launcherSwap.STAGED_NAME);
        const scheduled = launcherSwap.spawnUpdater(root, { staged: stagedExe, sha256: meta.sha256 || '', size: meta.size || 0, version, restart: false });
        progress({ phase: 'launcher', version, message: scheduled ? '启动器新版本已就位：关闭启动器后自动替换' : '更新器未能启动：关闭启动器时会再试一次', pct: null });
      }
      //By leewheel 2026年11月5日 更新包会覆盖 configs：更新完成后必须再把数据库自动更新关掉
      await enforceDbUpdatesOff(serverRoot, { notify: false }).catch(() => {});
      const entry = { version: options.version || version, tag: options.tag || '', asset: options.asset.name, assetSize: Number(options.asset.size) || 0, assetKey: releaseUpdate.assetKeyFromAsset(options.asset), at: new Date().toISOString(), files: { server: result.server, client: result.client }, dbc: result.dbc.filter(item => item.ok).map(item => `${item.table}→${item.archive}`), sql: result.sql, sqlSkipped: (result.sql?.skipped || []).length, warnings: result.warnings,
        //By leewheel 2026年11月9日 数据表核对结果一起入库：以后查“这次更新到底缺没缺表”直接看历史记录
        dbcheck: result.dbcheck ? { databases: result.dbcheck.databases, tables: result.dbcheck.tables, columns: result.dbcheck.columns, missingTables: result.dbcheck.missingTables, missingColumns: result.dbcheck.missingColumns, report: result.dbcheck.report || '' } : null,
        //By leewheel 2026年11月8日 把落地核对结果一起记下来：队列收尾要用最后一个补丁的 exe md5 做终局核对
        verify: result.verify ? { checked: result.verify.checked, hashes: result.verify.hashes || {} } : null };
      await releaseUpdate.recordVersion(root, entry);
      // 更新完是否删除 Update 临时目录（玩家在界面上勾选）
      if (options.deleteAfter !== false) {
        await fs.rm(folder, { recursive: true, force: true }).catch(() => {});
        progress({ phase: 'done', version, message: '更新完成，临时目录已删除', pct: 100, result: entry });
      } else {
        progress({ phase: 'done', version, message: `更新完成，临时文件保留在 ${folder}`, pct: 100, result: entry, kept: folder });
      }
      return { ...entry, folder: options.deleteAfter !== false ? '' : folder };
    } catch (error) {
      //By leewheel 2026年11月9日 玩家主动取消：这不是“失败”，别写成“更新失败：下载已取消”，也别落错误日志
      const cancelled = error?.code === 'CANCELLED';
      const message = cancelled ? '更新已取消（还没有改动任何文件）' : String(error?.message || error);
      //By leewheel 20261228 玩家发普通截图时常看不出用的是哪一版启动器：
      // 失败日志与界面诊断块统一带上启动器版本、整合包版本、安装目录与系统，复制一次就能定位版本。
      const diagnostic = [
        `启动器版本：${appVersion()}`,
        `整合包版本：${releaseState.version || '(未知)'}`,
        `安装目录：${launcherRootFolder()}`,
        `系统：${os.type()} ${os.release()} (${os.arch()})`,
      ].join('\n');
      Object.assign(releaseState, { busy: false, done: false, failed: !cancelled, cancelled, error: message, message: cancelled ? '已取消' : '更新失败' });
      //By leewheel 2026年11月5日 老大要能复制失败原因：除了界面可选中，再落一份日志文件，随时能打开/发人。
      //By leewheel 2026年11月9日 取消不写日志（那不是故障，写进去只会让 logs 目录越来越乱）。
      if (cancelled) {
        send('release:progress', { phase: releaseState.phase || 'apply', message, error: '', cancelled, pct: releaseState.pct });
      } else {
        try {
          const dir = path.join(app.getPath('userData'), 'logs');
          await fs.mkdir(dir, { recursive: true });
          const errorLog = path.join(dir, `release-error-${new Date().toISOString().replace(/[:.]/g, '-')}.log`);
          const text = [
            `时间：${new Date().toLocaleString('zh-CN')}`,
            diagnostic,
            `阶段：${releaseState.phase || '(未知)'}`,
            `信息：${message}`,
            '',
            String(error?.stack || ''),
          ].join('\n');
          await fs.writeFile(errorLog, text, 'utf8');
          releaseState.errorLog = errorLog;
          send('release:progress', { phase: releaseState.phase || 'apply', message: `更新失败：${message}`, error: message, errorLog, diagnostic, pct: releaseState.pct });
        } catch { /* 日志写不了也不能盖住原始错误 */ }
      }
      throw error;
    } finally {
      releaseBusy = false;
      releaseAbort = null;
      //By leewheel 2026-11-05 队列中只有最后一个补丁才把整轮标成完成，中间保持"进行中"；失败一律停
      releaseState.busy = !!(queue && !queue.last && !releaseState.error);
      if (!releaseState.error && (!queue || queue.last)) { releaseState.done = true; releaseState.phase = 'done'; releaseState.pct = 100; }
      releaseState.result = { version: releaseState.version, done: releaseState.done, error: releaseState.error };
      //End By leewheel
    }
  }
  //By leewheel 2026-11-05 补丁队列：按发布顺序【旧 → 新】算出还缺哪些，再逐个下载/归位/记录版本。
  // 一个成功才进下一个，任何一个失败立刻停止（已装的不回滚，下次重开只会补剩下的）。
  //By leewheel 2026年11月8日 抽成 runQueue：「自动补齐」和「强制更新到指定版本」共用同一套执行 + 核对手册。
  // 两处硬核对（老大要求，不通过就不许报“更新完成”）：
  //   ① 队列里每个补丁装完，applyUpdate 内部已核对包内每个文件已按字节数落地、两个 exe 的 md5 一致；
  //   ② 整轮结束后再核一次目标 Server\worldserver.exe 的 md5 = 最后一个带该 exe 的补丁里的值。
  async function verifyFinalCore(applied) {
    const expected = [...applied].reverse()
      .map(item => item?.verify?.hashes?.['worldserver.exe'])
      .find(Boolean);
    if (!expected) return { checked: false, reason: '本轮没有补丁带 worldserver.exe，跳过终局核对' };
    const serverRoot = path.join(launcherRootFolder(), 'Server');
    const relative = String(require('./layout.cjs').serverLayout(serverRoot).world || 'worldserver.exe');
    const target = path.join(serverRoot, ...relative.split('/'));
    if (!fs_exists(target)) throw new Error(`终局核对失败：Server\\${relative} 不存在`);
    const actual = await releaseUpdate.fileMd5(target);
    if (actual !== expected) {
      throw new Error(`终局核对失败：Server\\${relative} 的 md5 与更新包不一致（包内 ${expected.slice(0, 12)}… ≠ 实际 ${actual.slice(0, 12)}…）。服务端文件没换成功，更新不算完成`);
    }
    return { checked: true, hash: actual, file: relative };
  }

  async function runQueue(queue, options = {}) {
    if (!queue.length) throw new Error('没有需要安装的补丁。');
    releaseQueueBusy = true;
    const applied = [];
    try {
      for (let i = 0; i < queue.length; i++) {
        const item = queue[i];
        const step = { index: i + 1, total: queue.length, last: i === queue.length - 1 };
        //By leewheel 2026年11月8日 reset：换到下一个补丁时进度必须归零重来，
        // 否则会出现“灯回到下载更新包、进度条却还停在 99%”的错位（老大说的对不上）。
        //By leewheel 2026年11月9日 队列换包时把包名一起带出去：界面那行“更新包”要立刻跟着换
        const assetName = String(item.asset?.name || '更新包');
        send('release:progress', {
          phase: 'download', version: item.version, pct: 0, reset: true,
          pkg: assetName, pkgIndex: step.index, pkgTotal: step.total, pkgVersion: item.version,
          message: `正在安装第 ${step.index}/${step.total} 个补丁：${item.version}（${assetName}）`,
        });
        applied.push(await applyOnePatch({
          version: item.version, tag: item.tag, asset: item.asset,
          deleteAfter: options.deleteAfter !== false, importSql: options.importSql !== false,
        }, step));
      }
      const last = applied[applied.length - 1] || {};
      //By leewheel 2026年11月8日 收尾核对失败必须把“已完成”翻回去：applyOnePatch 的 finally 已经把
      //最后一个补丁标成 done=true，这里再抛错如果不同步改状态，界面重开就显示成“更新完成”，等于骗玩家。
      // 这一步不再发新的阶段事件（每个补丁内部已经跑过一轮“核对文件落地”），只在失败时改写状态。
      let core;
      try {
        core = await verifyFinalCore(applied);
      } catch (error) {
        const message = String(error?.message || error);
        Object.assign(releaseState, { busy: false, done: false, phase: 'failed', error: message, message: '核对没通过', pct: 100 });
        send('release:progress', { phase: 'failed', message: `核对没通过：${message}`, pct: 100, error: message });
        throw error;
      }
      //By leewheel 2026年11月8日 基线推进到最后装成功的那个补丁：下次检查不会再把这些算成待装。
      // 写失败不影响本次结果（下次顶多重算一次），所以不抛。
      const baseline = await releaseBaseline.writeBaseline(launcherRootFolder(), { version: last.version || '' }).catch(() => null);
      return { applied, total: queue.length, version: last.version || '', files: last.files, dbc: last.dbc, sql: last.sql, warnings: last.warnings, core, baseline };
    } finally { releaseQueueBusy = false; }
  }

  handle('release:apply', async options => {
    if (releaseQueueBusy) throw new Error('更新正在进行中，请等它完成。');
    //By leewheel 2026年11月9日 有新版启动器就不许装包（老大要求）
    await assertLauncherFresh();
    return applyOnePatch(options);
  });
  handle('release:applyAll', async options => {
    if (releaseBusy || releaseQueueBusy) throw new Error('更新正在进行中，请等它完成。');
    //By leewheel 2026年11月9日 有新版启动器就不许装包（老大要求）
    await assertLauncherFresh();
    const root = launcherRootFolder();
    // 优先用界面确认过的队列，避免检查之后又有新 release 插队；没传就现场重算一次
    let queue = Array.isArray(options?.queue) ? options.queue.filter(item => item?.asset?.url) : [];
    if (!queue.length) {
      const history = await releaseUpdate.readHistory(root);
      const installed = await releaseUpdate.installedVersion(root);
      const current = installed || (serverPath() ? String(inspectRepack(serverPath()).release || '') : '');
      let releases = [];
      try { releases = await releaseUpdate.listReleases({ fetchImpl: netFetch, token: '', api: config.githubApi, perPage: 30 }); }
      catch (error) { throw new Error(`读取 GitHub 更新列表失败：${error.message}`); }
      //By leewheel 2026年11月8日 现场重算同样按基线（记录），不再看 exe 时间
      const baseline = currentBaseline(root);
      queue = releaseUpdate.pendingReleases({ releases, history, current, baseline: baseline.version });
    }
    return runQueue(queue, options);
  });
  //End By leewheel
  //By leewheel 2026年11月5日 界面重开/重载后先问主进程：正在更新？已经更新完？——据此决定给不给“开始更新”按钮
  //By leewheel 2026年11月6日 强制更新（本地包）：GitHub 上没有 zip 资产、或者版本号相同但文件已经坏了的时候，
  // 直接把 CoA-Update-*.zip 放到 <根目录>\Update\ 里，点“强制更新”就能重装一遍——
  // 这是今天这种“启动器/服务端坏掉、玩家又没法从 GitHub 下载”的兜底。跳过版本比较，按所选 zip 直接覆盖。
  handle('release:localZip', async options => {
    if (releaseBusy || releaseQueueBusy) throw new Error('更新正在进行中，请等它完成。');
    //By leewheel 2026年11月9日 有新版启动器就不许装包（老大要求）
    await assertLauncherFresh();
    const root = launcherRootFolder();
    let zip = String(options?.path || '');
    if (!zip) {
      const syncFs = require('node:fs');
      for (const dir of [path.join(root, 'Update'), path.join(root, 'update')]) {
        if (!syncFs.existsSync(dir)) continue;
        const hit = syncFs.readdirSync(dir).filter(name => /^CoA-Update-.*\.zip$/i.test(name)).sort().pop();
        if (hit) { zip = path.join(dir, hit); break; }
      }
    }
    if (!zip || !fs_exists(zip)) throw new Error('没有找到本地更新包：把 CoA-Update-*.zip 放到 Update\\ 目录，或在弹窗里选文件。');
    const version = (/CoA-Update-([0-9.]+)/i.exec(path.basename(zip)) || [])[1] || '';
    releaseBusy = true;
    //By leewheel 2026年11月9日 本地包同样要报包名与包序号，跟远程队列保持一致的界面口径
    const localName = path.basename(zip);
    const localInfo = { pkg: localName, pkgIndex: 1, pkgTotal: 1, pkgVersion: version };
    const progress = payload => {
      const withPkg = { ...payload, ...localInfo };
      Object.assign(releaseState, { busy: true, version, ...localInfo, phase: withPkg.phase || releaseState.phase, message: withPkg.message || releaseState.message, pct: typeof withPkg.pct === 'number' ? withPkg.pct : releaseState.pct });
      send('release:progress', withPkg);
    };
    //By leewheel 2026年11月9日 开跑前把上一轮的错误抹掉。
    // 以前只在失败时写 error、成功时不清：界面重开读 release:state 看到 error 还在，
    // 明明已经更新成功，横幅却一直挂着“更新失败：…”，点“开始更新”也点不出来。
    Object.assign(releaseState, { busy: true, version, ...localInfo, phase: 'download', message: '准备中', pct: 0, done: false, failed: false, error: '', errorLog: '', result: null, at: new Date().toISOString() });
    // 临时解压目录提到 try 外面：失败时也要把它删掉，否则 Update\local-* 越攒越多
    let workDir = '';
    try {
      progress({ phase: 'download', version, message: `使用本地更新包：${localName}`, pct: 2 });
      workDir = path.join(root, 'Update', `local-${Date.now()}`);
      await fs.mkdir(workDir, { recursive: true });
      progress({ phase: 'extract', version, message: `正在解压 ${localName}`, pct: 8 });
      await releaseUpdate.extractZip(zip, workDir, line => progress({ phase: 'extract', version, message: String(line).slice(0, 200), pct: 10 }));
      //By leewheel 2026年11月11日 同上：与「启动服务器」走同一个目录判定，别再各拼一套。
      const serverRoot = serverDirIn(root);
      const clientRoot = path.join(root, 'Client');
      //By leewheel 2026年11月11日 装包前先验目录完整性（缺件的中途失败会留下半新半旧的目录）
      dirIntegrity.assertServerReady(serverRoot);
      //By leewheel 2026年11月19日 本地包更新同样先过端口守卫（同一个理由：别把 SQL 灌进别人在跑的库）
      await assertUpdatePortsFree(serverRoot);
      //By leewheel 2026年11月8日 本地包更新原来缺了两件事（老大 2026-11-08 12:54 实弹）：
      // ① 没停服——世界服还占着 exe，覆盖会 EBUSY；② 没启动 MySQL，conns 写死 null，
      // 直接拿 admin-client.ini 去连 3396，15 秒后报“连不上数据库”。
      // 现在和远程补丁走同一套：先停服 → 拉起数据库 → 连不上就中止（一个文件都不换）。
      progress({ phase: 'apply', version, message: '正在停止服务器（世界服要存角色，可能要 1~2 分钟）', pct: 20 });
      const localStop = await stopAllServices(line => progress({ phase: 'apply', version, message: String(line).slice(0, 200), pct: null }), serverRoot).catch(() => ({}));
      if (localStop?.worldStillRunning) {
        throw new Error('世界服还在运行，已中止这次更新（文件正被占用，强行覆盖会把服务端弄坏）。请先在游戏里退出、把服务器正常关掉，再点更新');
      }
      if (localStop?.realmsStillSaving) {
        throw new Error('国度还在保存角色，暂时不能更新（此时数据库不能停）。请等一两分钟、确认国度都停下来，再点更新');
      }
      progress({ phase: 'sql', version, message: '正在准备数据库（必要时自动启动 MySQL）', pct: 24 });
      const localConns = await ensureUpdateDatabase(serverRoot, line => progress({ phase: 'sql', version, message: String(line).slice(0, 200), pct: null }));
      progress({ phase: 'apply', version, message: '数据库已就绪，正在替换文件…', pct: 30 });
      const localSqlRun = { startedAt: Date.now(), ok: 0, failed: 0 };
      //By leewheel 2026年11月8日 本地包更新同样：日志行只改文案，阶段由 onPhase 独占推进
      let liveLocalPhase = 'apply';
      const result = await releaseUpdate.applyUpdate({
        root, world: workDir, serverRoot, clientRoot,
        onPhase: phase => {
          liveLocalPhase = phase;
          progress({ phase, version, message: RELEASE_PHASE_LABEL[phase] || '', pct: null });
        },
        onLine: line => progress({ phase: liveLocalPhase, version, message: String(line).slice(0, 300), pct: null }),
        onPhaseProgress: (phase, done, total) => progress({ phase, version, message: `${RELEASE_PHASE_LABEL[phase] || phase} ${done}/${total}`, pct: spanPct(phase, done, total) }),
        //By leewheel 2026年11月6日 本地包更新也先出清单、逐条显示进度、逐条写日志
        onSqlPlan: (plan, meta = {}) => {
          localSqlRun.total = plan.length;
          Object.assign(localSqlRun, sqlLog.startRun(root, { version, origin: '本地包更新', files: plan }));
          localSqlRun.skipped = Number(meta.skipped) || 0;
          const skipNote = localSqlRun.skipped ? `（跳过 ${localSqlRun.skipped} 个已导入过的）` : '';
          progress({
            phase: 'sql', version, pct: 86,
            message: localSqlRun.skipped && !plan.length
              ? `数据脚本已是最新：跳过 ${localSqlRun.skipped} 个已导入过的`
              : `准备导入 ${plan.length} 个数据脚本${skipNote}`,
            sqlPlan: plan.length, sqlSkipped: localSqlRun.skipped,
          });
        },
        onSqlFileStart: file => progress({
          phase: 'sql', version,
          pct: spanPct('sql', file.index - 1, file.total),
          message: `正在导入 ${file.index}/${file.total}：${file.label}`,
          sqlCurrent: file.label, sqlIndex: file.index, sqlTotal: file.total,
        }),
        onSqlFileDone: file => {
          if (file.ok) localSqlRun.ok++; else localSqlRun.failed++;
          sqlLog.recordFile(root, file);
        },
        importSqlFiles: options?.importSql !== false,
        //By leewheel 2026年11月8日 用 worldserver.conf 里的真实连接串（本地包原来写死 null），
        // 等库时间也放到 120 秒（首次启动 MySQL 要恢复 InnoDB，15 秒根本不够）。
        conns: localConns,
        waitMs: 120000,
      });
      if (localSqlRun.total || localSqlRun.skipped) sqlLog.finishRun(root, localSqlRun, { failed: result.sql?.failures || [] });
      await enforceDbUpdatesOff(serverRoot, { notify: false }).catch(() => {});
      //By leewheel 2026年11月7日 本地包更新同样：脚本失败就失败，不再记待办。
      const localFailures = result.sql?.failures || [];
      if (localFailures.length) {
        const list = localFailures.slice(0, 3).map(item => `${item.database || '默认库'}/${item.file}`).join('、');
        throw new Error(`有 ${localFailures.length} 个数据脚本没导入成功：${list}${localFailures.length > 3 ? ' …' : ''}。更新未完成`);
      }
      if (result.sqlPending) throw new Error(`数据库未就绪，数据脚本没有导入：${result.sqlPending}。更新未完成`);
      await clearPendingSql(root);
      if (result.launcherPending) {
        //By leewheel 2026年11月15日 本地包同样只有独立更新器一条路
        launcherSwap.ensureUpdater(root);
        const meta = launcherSwap.readStagedMeta(root) || {};
        const stagedExe = path.join(root, launcherSwap.STAGED_NAME);
        launcherSwap.spawnUpdater(root, { staged: stagedExe, sha256: meta.sha256 || '', size: meta.size || 0, version: version || '', restart: false });
      }
      const entry = { version: version || 'local', tag: 'local', asset: path.basename(zip), assetSize: (await fs.stat(zip).catch(() => ({ size: 0 }))).size || 0, assetKey: '', at: new Date().toISOString(), files: { server: result.server, client: result.client }, dbc: result.dbc.filter(item => item.ok).map(item => `${item.table}→${item.archive}`), sql: result.sql, sqlSkipped: (result.sql?.skipped || []).length, warnings: result.warnings,
        //By leewheel 2026年11月9日 本地包同样记下数据表核对结果
        dbcheck: result.dbcheck ? { databases: result.dbcheck.databases, tables: result.dbcheck.tables, columns: result.dbcheck.columns, missingTables: result.dbcheck.missingTables, missingColumns: result.dbcheck.missingColumns, report: result.dbcheck.report || '' } : null,
        verify: result.verify ? { checked: result.verify.checked, hashes: result.verify.hashes || {} } : null };
      await releaseUpdate.recordVersion(root, entry);
      //By leewheel 2026年11月8日 本地包更新成功也要推进基线（只许前进），否则下次检查会把刚装过的排回来
      await releaseBaseline.writeBaseline(root, { version: version || '' }).catch(() => null);
      await fs.rm(workDir, { recursive: true, force: true }).catch(() => {});
      progress({ phase: 'done', version: entry.version, message: '强制更新完成', pct: 100, result: entry });
      Object.assign(releaseState, { busy: false, done: true, failed: false, message: '强制更新完成', version: entry.version, error: '', errorLog: '' });
      return { ...entry };
    } catch (error) {
      const message = String(error?.message || error);
      Object.assign(releaseState, { busy: false, done: false, failed: true, message: '强制更新失败', error: message });
      //By leewheel 2026年11月9日 失败事件必须带 error：界面靠它把步骤灯标红、显示“更新失败”，
      // 只塞一句 message 的话界面会当成“还在某个阶段”，看起来像卡住了。
      progress({ phase: 'failed', version, message: `强制更新失败：${message}`, error: message, pct: 100 });
      throw new Error(message);
    } finally {
      releaseBusy = false;
      // 失败也要清掉这次的解压目录（成功那条路径前面已经删过一次，这里再删不报错）
      if (workDir) await fs.rm(workDir, { recursive: true, force: true }).catch(() => {});
    }
  });
  //By leewheel 2026年11月6日 打开“数据库导入日志”（逐条 OK/FAIL，多次更新都在这个文件里）
  handle('release:sqlLog', async () => {
    const file = sqlLog.logFile(launcherRootFolder());
    if (!fs_exists(file)) return { ok: false, message: '还没有导入日志（这次更新没有数据脚本）' };
    const error = await shell.openPath(file);
    return { ok: !error, file, message: error || '' };
  });
  handle('release:localPick', async () => {
    const result = await dialog.showOpenDialog(window, {
      title: '选择更新包（CoA-Update-*.zip）',
      properties: ['openFile'],
      filters: [{ name: '更新包', extensions: ['zip'] }],
    });
    return result.canceled ? '' : result.filePaths[0];
  });
  //By leewheel 2026年11月6日 强制更新 = **从 GitHub 重新下载安装**（老大明确：强制更新就是下载 GitHub，
  // 本机已经是最新版本、或者文件被改坏了，也照样重下一次覆盖）。本地 zip 是另一个按钮（release:localZip）。
  //By leewheel 2026年11月6日 手动测速：给“检查更新”里当前最新资产测一遍所有源，返回速度排行并缓存
  handle('mirrors:speedtest', async () => {
    const root = launcherRootFolder();
    let assetUrl = '';
    try {
      const releases = await releaseUpdate.listReleases({ fetchImpl: netFetch, token: '', api: config.githubApi, perPage: 5 });
      const latest = releases.find(release => releaseUpdate.pickAsset(release));
      assetUrl = latest ? releaseUpdate.pickAsset(latest).url : '';
    } catch (error) {
      return { ok: false, message: `读取更新列表失败：${error.message}`, list: [] };
    }
    if (!assetUrl) return { ok: false, message: '还没有可测速的更新包（GitHub 上没有 zip 资产）', list: [] };
    const list = await releaseUpdate.rankMirrors(assetUrl, {
      fetchImpl: netFetch,
      mirrors: config.downloadMirrors,
      onLine: line => send('repack:notice', { key: 'mirror.test', text: line }),
    });
    //By leewheel 2026年11月6日 给每个源补一句中文原因，界面直接显示（清华/阿里的 404 = 不收录本仓库）
    const annotated = list.map(item => ({ ...item, reason: item.ok ? '' : releaseUpdate.describeProbeFailure(item.url, item.error) }));
    await persist({ ...settings, mirrorRanking: { url: assetUrl, at: Date.now(), list: annotated } });
    return { ok: true, list: annotated, best: annotated.find(item => item.ok) || null };
  });
  //By leewheel 2026年11月8日 列出 GitHub 上所有「带 zip 且能装」的补丁，供“强制更新”里挑选。
  // 带 installed / isFull / baseline 标记，界面据此显示“已装”“全量包”“比整合包旧”等提示。
  handle('release:list', async () => {
    const root = launcherRootFolder();
    let releases = [];
    try { releases = await releaseUpdate.listReleases({ fetchImpl: netFetch, token: '', api: config.githubApi, perPage: 30 }); }
    catch (error) { return { ok: false, message: `读取 GitHub 更新列表失败：${error.message}`, list: [] }; }
    const history = await releaseUpdate.readHistory(root);
    const done = new Set(history.map(item => String(item?.version || '')).filter(Boolean));
    const baseline = currentBaseline(root);
    const list = releases
      .filter(release => releaseUpdate.pickAsset(release))
      //By leewheel 2026年11月10日 被后来的累积包包含的旧版本：标出来，界面显示“已被 X 包含”，
      // 免得老大看见一堆“未安装”的旧包以为漏装了。
      .map((release, index, all) => ({ release, covered: releaseUpdate.coverageMap({ releases: all })[String(release.version || '')] || '' }))
      .map(({ release, covered }) => {
        const version = String(release.version || '');
        const asset = releaseUpdate.pickAsset(release);
        // 日期优先取发布时间，取不到退版本号里的 20YYMMDD；界面按它排序/显示
        const date = releaseUpdate.dateOf(release.publishedAt) || releaseUpdate.dateOf(version);
        return {
          version, tag: release.tag || '', name: release.name || '',
          publishedAt: release.publishedAt || '', date,
          //By leewheel 2026年11月8日 只有全量包能单独装；增量包必须“装到这一版为止”，
          // 否则单装它等于跳过前置补丁，最后必定跑不起来（老大判断）。
          isFull: /(^|[-_.])full([-_.]|$)/i.test(asset.name),
          asset: { name: asset.name, size: asset.size, url: asset.url },
          installed: done.has(version),
          coveredByBaseline: Boolean(baseline.date && date && date < baseline.date),
          // 被哪个累积包包含（空 = 没被包含）。界面据此显示“已被 2026.11.10 包含”，不再装它。
          coveredBy: String(covered || ''),
        };
      })
      // 界面按【旧 → 新】展示，与安装顺序一致，避免玩家以为最上面的是最早发布的
      .sort((a, b) => (a.date - b.date) || String(a.publishedAt).localeCompare(String(b.publishedAt)));
    return { ok: true, baseline, list, current: await releaseUpdate.installedVersion(root) };
  });
  //By leewheel 2026年11月8日 强制更新 = 从 GitHub 重装，并且**可选装到哪一版为止**。
  // 传 version 就是“装到这一版”：目标补丁 + 它之前所有还没装的补丁，按旧→新依次装完。
  // 为什么不只装选中的那一个：补丁是叠加的，跳过前置任何一个，最后必定跑不起来（老大 2026-11-08 明确）。
  // 不传 version：取最新一版；若最新那版不是全量包，同样按“装到它为止”补齐前面所有补丁。
  handle('release:forceRemote', async options => {
    if (releaseBusy || releaseQueueBusy) throw new Error('更新正在进行中，请等它完成。');
    //By leewheel 2026年11月9日 有新版启动器就不许装包（老大要求）
    await assertLauncherFresh();
    const root = launcherRootFolder();
    let releases = [];
    try { releases = await releaseUpdate.listReleases({ fetchImpl: netFetch, token: '', api: config.githubApi, perPage: 30 }); }
    catch (error) { throw new Error(`读取 GitHub 更新列表失败：${error.message}`); }
    if (!releases.length) throw new Error('GitHub 上还没有发布任何版本。');
    const history = await releaseUpdate.readHistory(root);
    //By leewheel 2026年11月8日 队列计算抽到 release-update.queueUpTo（可单测）：目标一定重装、
    // 之前的只补没装过的、比目标新的不动，顺序始终旧→新。
    const { queue, target, isFull, reason } = releaseUpdate.queueUpTo({ releases, history, targetVersion: String(options?.version || '').trim() });
    if (!target) throw new Error(reason || 'GitHub 上找不到这个版本，或者它没有 zip 更新包。');
    if (!queue.length) throw new Error(`没有可安装的补丁（目标 ${target.version} 不在可安装列表里）。`);
    if (!isFull && queue.length > 1) {
      // 明确告诉玩家：选的是增量包，所以会连它前面的补丁一起装
      send('release:progress', {
        phase: 'download', version: target.version,
        pkg: String(target.asset?.name || ''),
        pkgIndex: 1, pkgTotal: queue.length, pkgVersion: target.version,
        message: `${target.version} 是增量包，将连同它之前未装的 ${queue.length - 1} 个补丁一起按顺序安装`,
        pct: 0, reset: true,
      });
    }
    return runQueue(queue, options);
  });
  handle('release:state', () => ({ ...releaseState }));
  //By leewheel 2026年11月6日 强制更新：仓库里放一份 force-update.json（minVersion + reason），
  // 启动器启动时读一次：本机版本低于 minVersion 就不许启动服务器/游戏，只能先更新——
  // 否则像今天这种“数据库缺表导致世界服起不来”的问题，玩家连更新入口都点不出来。
  handle('force:check', async () => {
    const root = launcherRootFolder();
    // 比的是**整合包版本**（Server\RELEASE.json 的 version，例如 2026.11.06），不是启动器自身的 1.0.1104，
    // 否则拿 1.0.x 去和 2026.x 比，永远判成“要强制更新”。
    let current = '';
    try {
      const release = JSON.parse(await fs.readFile(path.join(root, 'Server', 'RELEASE.json'), 'utf8'));
      // RELEASE.json 里没有 version 字段：从 releaseId（coa-publish-20261106）或 releaseDate（2026-11-06）取
      const fromId = String(release.releaseId || '').replace(/^coa-publish-/, '');
      const fromDate = String(release.releaseDate || '').replace(/-/g, '');
      current = /^\d{8}$/.test(fromDate) ? `${fromDate.slice(0, 4)}.${fromDate.slice(4, 6)}.${fromDate.slice(6, 8)}`
        : /^\d{8}$/.test(fromId) ? `${fromId.slice(0, 4)}.${fromId.slice(4, 6)}.${fromId.slice(6, 8)}`
        : String(release.version || '');
    } catch { current = ''; }
    if (!current) current = String(repackUpdate?.installedVersion ? await repackUpdate.installedVersion(serverPath()).catch(() => '') : '');
    const urls = [
      'https://raw.githubusercontent.com/leewheel/azerothcore-wotlk-coa/main/Document/update-packages/force-update.json',
      'https://ghfast.top/https://raw.githubusercontent.com/leewheel/azerothcore-wotlk-coa/main/Document/update-packages/force-update.json',
    ];
    let policy = null;
    for (const url of urls) {
      try {
        const controller = new AbortController();
        const timer = setTimeout(() => controller.abort(), 8000);
        const response = await fetch(url, { signal: controller.signal });
        clearTimeout(timer);
        if (!response.ok) continue;
        policy = await response.json();
        break;
      } catch { /* 换镜像再试 */ }
    }
    //By leewheel 2026年11月6日 断网也要能强制：更新包里的 Server\RELEASE.json 可以自带
    // forceMinVersion / forceReason；和远端策略取更严的那个（远端 2026.11.10、本地 2026.11.06 → 用 2026.11.10）。
    let localMin = '';
    let localReason = '';
    try {
      const release = JSON.parse(await fs.readFile(path.join(root, 'Server', 'RELEASE.json'), 'utf8'));
      localMin = String(release.forceMinVersion || '');
      localReason = String(release.forceReason || '');
    } catch { /* 没有本地策略就只认远端 */ }
    const remoteMin = String(policy?.minVersion || '');
    const minVersion = localMin && remoteMin && releaseUpdate.compareVersions(localMin, remoteMin) > 0 ? localMin
      : localMin && !remoteMin ? localMin : remoteMin;
    const reason = minVersion === localMin && localReason ? localReason : String(policy?.reason || '');
    if (!minVersion) return { needsForce: false, current, minVersion: '', reason: '' };
    const needsForce = releaseUpdate.compareVersions(current, minVersion) < 0;
    return { needsForce, current, minVersion, reason, blockStart: policy?.blockStart !== false };
  });
  //By leewheel 2026年11月11日 目录完整性自检：给「检查」页和首页提示共用一个结果
  handle('integrity:check', () => integrityReport());
  //By leewheel 2026年11月5日 界面/自检也能主动关一次数据库自动更新（三个参数），并回报改了哪些
  handle('repack:dbUpdatesOff', async () => enforceDbUpdatesOff(serverPath() || launcherRootFolder(), { notify: false }));
  //By leewheel 2026年11月5日 游戏内时间：读写 configs\modules\coa.conf 里的 CoA.Clock.Mode/Hour/Minute
  handle('clock:get', async () => readClock(serverPath()));  handle('clock:set', async options => writeClock(serverPath(), options || {}));

  //By leewheel 2026年11月6日 BUG 反馈（对齐参考启动器 PlusLauncherGeneralVersion）：
  // 产品名必须写 COA，否则上传点不认；zip 里放 BUG信息.txt / 环境信息.json / 截图 / 日志尾部。
  handle('bugreport:preview', async () => {
    const root = launcherRootFolder();
    const serverRoot = serverDirIn(root);
    const clientRoot = path.join(root, 'Client');
    const running = (await serverControl()?.status().catch(() => []) || []).some(service => /world/i.test(service.id) && service.state === 'running');
    const env = bugReport.collectEnv({ root, serverRoot, clientRoot, launcherVersion: appVersion(), running });
    return {
      endpoint: config.bugReport?.endpoint || bugReport.DEFAULT_ENDPOINT,
      product: config.bugReport?.product || bugReport.DEFAULT_PRODUCT,
      env,
    };
  });
  handle('bugreport:pickScreenshots', async () => {
    const result = await dialog.showOpenDialog(window, {
      title: '选择 BUG 截图（可多选）',
      properties: ['openFile', 'multiSelections'],
      filters: [{ name: '图片', extensions: ['png', 'jpg', 'jpeg', 'bmp', 'gif'] }],
    });
    return result.canceled ? [] : result.filePaths;
  });
  handle('bugreport:submit', async options => {
    const root = launcherRootFolder();
    const serverRoot = path.join(root, 'Server');
    const clientRoot = path.join(root, 'Client');
    const endpoint = config.bugReport?.endpoint || bugReport.DEFAULT_ENDPOINT;
    const product = config.bugReport?.product || bugReport.DEFAULT_PRODUCT;
    send('bugreport:progress', { phase: 'collect', pct: 5, message: '正在收集环境信息…' });
    const running = (await serverControl()?.status().catch(() => []) || []).some(service => /world/i.test(service.id) && service.state === 'running');
    const built = await bugReport.buildArchive({
      root, serverRoot, clientRoot,
      launcherVersion: appVersion(),
      running,
      options: options || {},
    });
    send('bugreport:progress', { phase: 'zip', pct: 20, message: `已打包（${built.zipName}），正在上传…` });
    try {
      const result = await bugReport.submit({
        endpoint, product,
        zipPath: built.zipPath, zipName: built.zipName,
        env: built.env, payload: built.payload,
        onProgress: payload => send('bugreport:progress', payload),
      });
      return { ...result, zipName: built.zipName };
    } finally {
      await fs.rm(built.zipPath, { force: true }).catch(() => {});
    }
  });
  //By leewheel 2026年11月5日 SQL 待办：更新时数据库没起来就先记下来（.coa-launcher/pending-sql.json），
  // 下次启动服务器/下次开启动器时自动补导——绝不让玩家“手动启动 MySQL 再重试”。
  retryPendingSql().catch(() => {});
  //By leewheel 2026年11月5日 启动器一启动就把数据库自动更新关掉（三份配置）
  if (serverPath()) enforceDbUpdatesOff(serverPath()).catch(() => {});
  //By leewheel 2026年11月5日 更新失败时老大要能把原因发出来：给界面“复制到剪贴板”和“打开文件”两个通用接口
  handle('clipboard:write', text => { clipboard.writeText(String(text ?? '')); return true; });
  handle('shell:openPath', async target => {
    const file = String(target || '');
    if (!file) throw new Error('没有可打开的文件');
    const error = await shell.openPath(file);
    if (error) throw new Error(error);
    return true;
  });
  // 首次运行把根目录整理成 启动器 + Client + Server（只做一次，结果写 .coa-launcher/layout.json）
  handle('layout:normalize', async () => {
    const root = launcherRootFolder();
    const report = await normalizeLayout(root, { log: line => send('repack:notice', { key: 'layout.move', text: line }) });
    if (report.done) await detectPublishedFolders();
    return { ...report, root };
  });
  handle('layout:report', async () => ({ root: launcherRootFolder(), marker: await readLayoutMarker(launcherRootFolder()), normalized: await isLayoutNormalized(launcherRootFolder()) }));
}

function registerProtocol() {
  //By leewheel 2026年12月2日 加 frame-src：机器人面板是本机的 http 服务（127.0.0.1:8088），
  // 要能作为 iframe 嵌进「机器人面板」页。原来只有 default-src 'self'，frame-src 会回落到它，
  // 于是 http://localhost 的框被 CSP 直接拦成空白（资料站能过，是因为它自己也走 conquest:// 同源）。
  // 只放行回环地址：别的站点一律不许嵌进来 —— 面板显示的是本机数据，不给外部页面开这个口子。
  const csp = ["default-src 'self'", "script-src 'self'", "style-src 'self'", "img-src 'self' data:", "font-src 'self'", "connect-src 'self'",
    "frame-src 'self' http://127.0.0.1:* http://localhost:*",
    "object-src 'none'", "base-uri 'none'", "form-action 'none'"].join('; ');
  protocol.handle(SCHEME, async request => {
    const url = new URL(request.url);
    if (url.hostname !== 'launcher' || request.method !== 'GET') return new Response('Not found', { status: 404 });
    let relative;
    try { relative = decodeURIComponent(url.pathname).replace(/^\/+/, '') || 'index.html'; } catch { return new Response('Bad request', { status: 400 }); }
    //By leewheel 2026年12月2日 COA 数据信息站也走这个协议（conquest://launcher/coa-data/…）：
    // 它是整棵树（8000 多个文件），不在 public 里，所以单独映射到 coa-data 目录；
    // 站点自己的页面不加启动器那套 CSP，否则它内联的脚本和样式全被拦掉。
    if (relative === 'coa-data' || relative.startsWith('coa-data/')) {
      const dataRoot = coaDataRoot();
      const inside = path.resolve(dataRoot, relative.slice('coa-data'.length).replace(/^\/+/, '') || 'index.html');
      if (inside !== dataRoot && !inside.startsWith(dataRoot + path.sep)) return new Response('Forbidden', { status: 403 });
      return net.fetch(pathToFileURL(inside).href).catch(() => new Response('Not found', { status: 404 }));
    }
    const file = path.resolve(publicRoot, relative);
    if (!file.startsWith(publicRoot + path.sep)) return new Response('Forbidden', { status: 403 });
    const response = await net.fetch(pathToFileURL(file).href).catch(() => new Response('Not found', { status: 404 }));
    if (!file.endsWith('.html')) return response;
    const headers = new Headers(response.headers);
    headers.set('Content-Security-Policy', csp);
    return new Response(response.body, { status: response.status, headers });
  });
}

async function runSmoke() {
  // Screenshot tour: COA_SMOKE_PAGES="play,server,click:<selector>,until:<selector>:<seconds>,wait".
  await fs.mkdir(smokeDir, { recursive: true });
  const log = line => fs.appendFile(path.join(smokeDir, 'smoke.log'), `${new Date().toISOString()} ${line}\n`).catch(() => {});
  window.webContents.on('console-message', event => log(`[page:${event.level}] ${event.message}`));
  const pages = (process.env.COA_SMOKE_PAGES || 'play,server').split(',');
  await new Promise(resolve => setTimeout(resolve, 2500));
  let index = 0;
  for (const page of pages) {
    log(`step ${page}`);
    //By leewheel 2026-11-02 巡检支持 eval:<表达式>：把页面里任意表达式的结果写进日志，方便核对状态
    //（表达式里带逗号时用 eval64:<base64>，因为步骤列表本身按逗号分隔）
    if (page.startsWith('eval:') || page.startsWith('eval64:')) {
      const code = page.startsWith('eval64:') ? Buffer.from(page.slice(7), 'base64').toString('utf8') : page.slice(5);
      const value = await window.webContents.executeJavaScript(code).catch(error => `error: ${error.message}`);
      await log(`eval: ${typeof value === 'string' ? value.slice(0, 4000) : JSON.stringify(value)?.slice(0, 4000)}`);
      continue;
    }
    const until = /^until:(.+):(\d+)$/.exec(page);
    if (until) {
      const deadline = Date.now() + Number(until[2]) * 1000;
      let found = false;
      while (!found && Date.now() < deadline) {
        found = await window.webContents.executeJavaScript(`!!document.querySelector(${JSON.stringify(until[1])})`).catch(() => false);
        if (!found) await new Promise(resolve => setTimeout(resolve, 2000));
      }
      log(`until ${until[1]}: ${found ? 'found' : 'timed out'}`);
    } else await window.webContents.executeJavaScript(`window.App && App.smoke(${JSON.stringify(page)})`).catch(error => log(`step failed: ${error.message}`));
    await new Promise(resolve => setTimeout(resolve, Number(process.env.COA_SMOKE_DELAY) || 2000));
    const image = await window.webContents.capturePage();
    index++;
    await fs.writeFile(path.join(smokeDir, `${String(index).padStart(2, '0')}-${page.replace(/[^a-z0-9-]/gi, '_').slice(0, 60)}.png`), image.toPNG());
    //By leewheel 2026-11-02 每次巡检把页面可见文字写进日志：便于核对汉化是否到位
    const seen = await window.webContents.executeJavaScript('(document.body.innerText || "").replace(/\\s+/g, " ").slice(0, 4000)').catch(() => '');
    await log(`text: ${seen}`);
  }
  app.quit();
}

// Stable or test: the test address is used only when the player chose it and the configuration has one.
function channelUrl(section) {
  return settings.channel === 'test' && section.testManifestUrl ? section.testManifestUrl : section.manifestUrl;
}

// Downloads go through Chromium's network stack: Node's own fetch (undici) can abort the whole process
// with "assert(!this.paused)" when a server closes a connection while a large download waits for the disk.
const netFetch = (url, options) => net.fetch(String(url), options);

// Built at start and again when the player changes channel (never during a file operation).
function createUpdaters() {
  updater = null;
  repackUpdater = null;
  bots = null;
  if (config.game.manifestUrl) {
    updater = new ClientUpdater({
      manifestUrl: channelUrl(config.game), requiredExecutable: config.game.clientExecutable, publicKey: config.keys.game, updatesOnly: config.game.updatesOnly, fetchImpl: netFetch,
      notify: status => send('client:progress', status),
      beforeApply: async () => { if (game) throw new Error('Close the game first.'); await requireGameClosed(config.game.processNames, gamePath()); },
    });
  }
  if (config.game.addonCatalogUrl) addons = new AddonManager({ catalogUrl: config.game.addonCatalogUrl, publicKey: config.keys.game, fetchImpl: netFetch });
  if (config.server?.manifestUrl) {
    repackUpdater = new ClientUpdater({
      manifestUrl: channelUrl(config.server), requiredExecutable: config.server.requiredExecutable, publicKey: config.keys.server, rules: 'server', area: 'repack', fetchImpl: netFetch,
      notify: status => send('repack:progress', status),
      beforeApply: async () => { const found = serverControl(); if (found && (await found.status()).some(service => service.state === 'running' || service.state === 'starting')) throw new Error('Stop the server before updating it.'); },
    });
  }
  if (config.server?.bots) bots = new BotsPackage({ bots: { ...config.server.bots, channelUrl: channelUrl(config.server.bots) }, key: config.keys.bots, fetchImpl: netFetch, notify: status => send('bots:progress', status), onLine: line => upgradeNotify({ line }) });
}

// The signed list of the latest update, read at start and every 30 minutes.
// Before a start: the repack's small log fix (only when the player has no line of his own); the window is told.
async function quietLogs(root) {
  if (await tweaks.quietPlayerLogger(root).catch(() => false)) send('repack:notice', { key: 'logs.quieted', text: 'Quieter logs: the repeated "Wrong area flag" messages of the new maps are no longer written (Settings\\worldserver.conf.template).' });
}

// The signed lists of the components, read at start and every 30 minutes (a missing one is simply not offered).
let componentLists = {};
let serverWatch = null;
let applyCards = async () => {};
let cleanAchievementsOnce = async () => {};
let serverStartOnOpen = null;
let componentsBusy = false;
const componentsState = () => ({ busy: componentsBusy, list: components.status(serverPath(), componentLists) });
async function refreshComponents() {
  const base = config.server?.componentsUrl;
  if (!base) return componentsState();
  const next = {};
  for (const name of components.NAMES) {
    try {
      const { data } = await fetchSigned(new URL(`${name}.json`, base.endsWith('/') ? base : `${base}/`), { key: config.keys.server, fetchImpl: netFetch, signal: AbortSignal.timeout(20000), maxBytes: 64 * 1024, redirect: 'follow' });
      next[name] = components.clean(name, data);
    } catch {}
  }
  componentLists = next;
  const state = componentsState();
  send('components:state', state);
  return state;
}

// Testers (betaUpdates in the settings) also read the beta list and get the newer of the two.
async function refreshRepackUpdate() {
  const url = config.server?.updatesUrl;
  if (!url) return null;
  const read = async (link, channel) => {
    const { data } = await fetchSigned(new URL(link), { key: config.keys.server, fetchImpl: netFetch, signal: AbortSignal.timeout(20000), maxBytes: 512 * 1024, redirect: 'follow' });
    const manifest = repackUpdate.cleanManifest(data);
    if (manifest.channel !== channel) throw new Error(`The ${channel} update list holds a ${manifest.channel} version: it is not used.`);
    return manifest;
  };
  try {
    let manifest = await read(url, 'stable');
    if (settings.betaUpdates && config.server.betaUpdatesUrl) {
      const beta = await read(config.server.betaUpdatesUrl, 'beta').catch(() => null);
      if (beta && repackUpdate.compareVersions(beta.version, manifest.version) > 0) manifest = beta;
    }
    update.manifest = manifest;
    update.error = null;
  } catch (error) { update.error = error.message; }
  const state = repackUpdateState();
  if (state.state === 'available' && update.manifest?.version && notifiedUpdate !== update.manifest.version) { notifiedUpdate = update.manifest.version; notifyUser('update', { version: update.manifest.version }); }
  send('update:state', state);
  return state;
}

// Screenshot tours: a pretend update, so every screen of the update can be looked at without a release.
const demoUpdate = () => (smokeDir ? process.env.COA_SMOKE_UPDATE : '') || '';
const DEMO_MANIFEST = { version: '2.4', release: 'main-20261020-0123abcd', from: ['main-20261014-ad8370da'], notes: '## CoA Bots 2.4\n\n- **Updates from the launcher**: one click, with a backup and an undo.\n- Bots and core brought up to date together.', package: { size: 73608202, folder: 'CoA-Update-2.4' } };

function repackUpdateState() {
  if (demoUpdate()) return { busy: update.busy, phase: update.phase, last: update.last, state: update.last && !update.last.error ? 'current' : demoUpdate(), here: { release: 'main-20261014-ad8370da', bots: '2.3' }, manifest: DEMO_MANIFEST };
  const folder = serverPath();
  const base = { busy: update.busy, phase: update.phase, last: update.last, listError: update.error, addonClient: addonPath() || '' };
  let diskFree = null;
  try { const disk = require('node:fs').statfsSync(folder); diskFree = disk.bavail * disk.bsize; } catch {}
  return folder && fs_exists(folder) ? { ...base, diskFree, ...repackUpdate.status(folder, update.manifest) } : { ...base, state: 'noserver', manifest: update.manifest };
}

// The newest CoA-Update-x folder already in the repack (for an undo or the end of a cut update).
async function packageInRepack(folder) {
  const names = (await fs.readdir(folder).catch(() => [])).filter(name => /^CoA-Update-[0-9A-Za-z.-]+$/.test(name) && fs_exists(path.join(folder, name, 'update', 'coa_update.py')));
  return names.sort((a, b) => a.localeCompare(b, 'en', { numeric: true })).pop() || null;
}

// One run of the update tool, with its events sent to the window and its whole log kept on disk.
async function runUpdateTool(folder, packageFolder, command, extra) {
  const result = await repackUpdate.runTool(folder, packageFolder, command, extra, event => send('update:event', event));
  const logs = path.join(app.getPath('userData'), 'logs');
  await fs.mkdir(logs, { recursive: true });
  const file = path.join(logs, `update-${new Date().toISOString().replace(/[:.]/g, '-')}-${command}.log`);
  await fs.writeFile(file, result.log.join('\n') + '\n').catch(() => {});
  return { ...result, logFile: file, command };
}

// Everything the support needs in one text: versions, the error, its details, the end of the log.
function supportReport() {
  const last = update.last || {};
  const here = serverPath() ? repackUpdate.installed(serverPath()) : {};
  return [`SquidBots Server ${appVersion()} · Windows ${require('node:os').release()}`,
    `Repack: ${serverPath() || '-'} · release ${here.release || '-'} · CoA Bots ${here.bots || '-'}`,
    `Update: ${update.manifest?.version || '-'} (${update.manifest?.release || '-'})`,
    last.error ? `Error [${last.error.code}] ${last.error.text}` : 'No error',
    ...(last.details || []).map(line => `  ${line}`), '--- log ---', ...(last.log || []).slice(-40), `Log file: ${last.logFile || '-'}`].join('\n');
}

// The last 3 patch notes: the releases of squidbots-updates (GitHub), or else the CHANGELOG of the installed bots.
// Text only, shown escaped: it needs no signature.
let notesCache = { at: 0, list: [] };
const plain = line => line.replace(/\*\*|`/g, '').trim();
function noteSummary(body) {
  // The title line of the notes ("## v2.6 — Three realms… (October 2026) — release main-…") says it best.
  const head = /^##\s+(.+)$/m.exec(body)?.[1];
  // The card already shows "CoA Bots 2.6" and the date: the version, the month and the release id are left out.
  if (head) return plain(head).replace(/\s*[—-]\s*release\s+\S+\s*$/i, '').replace(/^v?[\d.]+\s*[—-]\s*/, '').replace(/\s*\([A-Za-z]+ \d{4}\)\s*$/, '').slice(0, 300);
  const bold = [...body.matchAll(/^\s*[-*] \*\*(.+?)\*\*/gm)].map(m => plain(m[1]).replace(/[.:]$/, ''));
  if (bold.length) return bold.slice(0, 4).join(' · ');
  return plain(body.split(/\r?\n/).find(line => line.trim() && !line.startsWith('#')) || '').slice(0, 300);
}
// The notes of the installed CoA Bots (its CHANGELOG.md), newest first: read each time, so an update shows at once.
async function installedNotes() {
  if (!serverPath() || !config.server?.bots?.folder) return [];
  try {
    const text = await fs.readFile(path.join(serverPath(), config.server.bots.folder, 'CHANGELOG.md'), 'utf8');
    return text.split(/^(?=## )/m).filter(part => part.startsWith('## ')).slice(0, 3).map(part => {
      const head = part.split(/\r?\n/)[0].replace(/^## /, '');
      const [, version, date] = /^v?([\d.]+)\s*(?:\(([^)]+)\))?/.exec(head) || [];
      const body = part.split(/\r?\n/).slice(1).join('\n').trim();
      return { title: version ? `CoA Bots ${version}` : head.slice(0, 80), version: version || '', date: date || '', text: body.slice(0, 60000), summary: noteSummary(body), url: '' };
    });
  } catch { return []; }
}
async function patchNotes() {
  let list = notesCache.list;
  if (!(Date.now() - notesCache.at < 25 * 60 * 1000 && list.length)) {
    list = [];
    const repo = /github\.com\/([\w.-]+\/[\w.-]+)\/releases/.exec(config.server?.updatesUrl || '')?.[1];
    if (repo) {
      try {
        const response = await netFetch(`https://api.github.com/repos/${repo}/releases?per_page=10`, { headers: { Accept: 'application/vnd.github+json' }, signal: AbortSignal.timeout(15000) });
        if (response.ok) {
          list = (await response.json()).filter(item => !item.draft && !item.prerelease).slice(0, 3).map(item => ({
            title: String(item.name || item.tag_name || '').slice(0, 80), date: String(item.published_at || '').slice(0, 10),
            text: String(item.body || '').slice(0, 60000), summary: noteSummary(String(item.body || '')), url: /^https:\/\/github\.com\//.test(item.html_url || '') ? item.html_url : '',
          }));
        }
      } catch {}
    }
    if (list.length) notesCache = { at: Date.now(), list };
  }
  // The installed version first when the published notes do not have it yet (a test channel, or just updated).
  const local = await installedNotes();
  const own = local[0];
  const known = own?.version && list.some(note => new RegExp(`(^|[^\\d.])v?${own.version.replace(/\./g, '\\.')}($|[^\\d.])`).test(note.title));
  if (!list.length) list = local;
  else if (own?.version && !known && repackUpdate.compareVersions(own.version, (/(\d+(?:\.\d+)+)/.exec(list[0].title) || [])[1] || '0') > 0) list = [own, ...list].slice(0, 3);
  return list.map(({ version, ...note }) => ({ ...note, ...localNote(note.text) }));
}
// The part of a release text in the player's language (after <!-- fr -->), the English part (before any marker) otherwise.
function localNote(body) {
  const parts = String(body || '').split(/^<!--\s*(en|fr|ru|zh)\s*-->\s*$/m);
  if (parts.length < 3) return {};
  const byLang = { en: parts[0].trim() };
  for (let i = 1; i < parts.length; i += 2) byLang[parts[i]] = parts[i + 1].trim();
  const text = byLang[settings.language] || byLang.en || parts[0];
  return { text, summary: noteSummary(text) };
}

// The dashboard in its own window of the launcher: a local page only (localhost), links to the web go to the browser.
let dashboardWindow = null;
function openDashboardWindow(url) {
  if (dashboardWindow && !dashboardWindow.isDestroyed()) { dashboardWindow.loadURL(url); dashboardWindow.show(); dashboardWindow.focus(); return; }
  dashboardWindow = new BrowserWindow({ width: 1320, height: 860, minWidth: 900, minHeight: 600, title: 'SquidBots 控制面板', backgroundColor: '#0e0805', autoHideMenuBar: true,
    icon: path.join(__dirname, 'assets', 'icon.png'),
    webPreferences: { contextIsolation: true, nodeIntegration: false, sandbox: true, spellcheck: false } });
  dashboardWindow.removeMenu();
  const local = target => /^http:\/\/(localhost|127\.0\.0\.1)(:\d+)?\//.test(target);
  dashboardWindow.webContents.setWindowOpenHandler(({ url: target }) => { if (/^https?:\/\//.test(target)) shell.openExternal(target); return { action: 'deny' }; });
  dashboardWindow.webContents.on('will-navigate', (event, target) => { if (!local(target)) { event.preventDefault(); if (/^https?:\/\//.test(target)) shell.openExternal(target); } });
  dashboardWindow.on('closed', () => { dashboardWindow = null; });
  dashboardWindow.loadURL(url);
}

//By leewheel 2026年12月2日 COA 数据信息：群友做的 COA 中文资料站，集成进启动器（不是另开窗口、更不是另开程序）。
// 站点是纯静态页（HTML + JS + 图片，无后端），由 conquest://launcher/coa-data/… 这个协议
// 喂给启动器窗口里的 iframe，站内相对链接全部照常工作。
// 位置：跟着整合包放在启动器 exe 旁边的 coa-data\ 目录，开发时放在 launcher\coa-data；
//   ★ 绝不能打进启动器 exe 自己（不用 extraResources）：整棵树 8,000 多个文件、380 MB 左右，
//     而启动器是 portable 单文件版，每启动一次都要把内置资源解压一遍，启动器自己也会从 377MB 胀到 760MB，
//     玩家每次更新启动器都得重下 760MB —— 这是不可接受的，所以它只跟着整合包走。
function coaDataRoot() {
  if (!app.isPackaged)
    return path.join(__dirname, '..', 'coa-data');
  // portable 版会把 exe 解压到临时目录再运行，process.execPath 指向的是临时目录，
  // 不是玩家看到的那个位置；PORTABLE_EXECUTABLE_DIR 才是 exe 真实所在目录（electron-builder 注入）。
  const base = process.env.PORTABLE_EXECUTABLE_DIR || path.dirname(process.execPath);
  return path.join(base, 'coa-data');
}
//End By leewheel

// Closing the launcher only closes the launcher: the server it started keeps running (manage.py runs it on its own).
let closing = false;
let notifiedUpdate = '';
let tray = null;
let balloonIcon = null;
// Windows notifications (update, server ready, crash) in the player's language; a click brings the launcher back.
const NOTE_TEXT = {
  en: { update: ['New version {version}', 'An update of the server is ready to install in the launcher.'], ready: ['Server ready', 'The world is up: you can play.'], crash: ['The world stopped', 'The worldserver crashed. A crash report was written (Verification).'], restarted: ['The world is starting again', 'The worldserver crashed and is being started again.'], open: 'Open the launcher', quit: 'Close the launcher (the server keeps running)' },
  fr: { update: ['Nouvelle version {version}', 'Une mise à jour du serveur est prête à installer dans le launcher.'], ready: ['Serveur prêt', 'Le monde est lancé : vous pouvez jouer.'], crash: ['Le monde s\'est arrêté', 'Le worldserver a planté. Un rapport de crash a été écrit (Vérification).'], restarted: ['Le monde redémarre', 'Le worldserver a planté et redémarre.'], open: 'Ouvrir le launcher', quit: 'Fermer le launcher (le serveur continue)' },
  ru: { update: ['Новая версия {version}', 'Обновление сервера готово к установке в лаунчере.'], ready: ['Сервер готов', 'Мир запущен: можно играть.'], crash: ['Мир остановился', 'Worldserver упал. Записан отчёт о сбое (Проверка).'], restarted: ['Мир перезапускается', 'Worldserver упал и запускается снова.'], open: 'Открыть лаунчер', quit: 'Закрыть лаунчер (сервер продолжает работать)' },
  zh: { update: ['新版本 {version}', '服务器更新已就绪，可在启动器中安装。'], ready: ['服务器就绪', '世界已启动：可以开始游戏了。'], crash: ['世界已停止', 'worldserver 崩溃了。已写入崩溃报告（检查）。'], restarted: ['世界正在重新启动', 'worldserver 崩溃了，正在重新启动。'], open: '打开启动器', quit: '关闭启动器并停止服务器' },
};
const noteWords = () => NOTE_TEXT[settings?.language] || NOTE_TEXT.en;
//By leewheel 2026年11月6日 第二个实例被挡掉时，第一个实例要把窗口拉回前台：
// 只 show() 不够——窗口在后台/最小化/被游戏挡住时，玩家以为“双击没反应”。
function showWindow() {
  if (!window) return;
  if (window.isMinimized()) window.restore();
  if (!window.isVisible()) window.show();
  // Windows 上 focus() 经常抢不到前台：先置顶一下再取消置顶，强制把窗口提到最前
  try {
    window.setAlwaysOnTop(true);
    window.show();
    window.focus();
    window.moveTop();
    setTimeout(() => { try { window.setAlwaysOnTop(false); } catch { /* 窗口可能已关 */ } }, 400);
  } catch { /* 忽略：能 show 出来就行 */ }
}
function notifyUser(kind, values = {}) {
  if (smokeDir || settings?.notifications === false) return;
  const [title, body] = noteWords()[kind] || [];
  if (!title) return;
  const fill = value => value.replace(/\{(\w+)\}/g, (_m, key) => values[key] ?? '');
  // Through the notification area icon on Windows: a toast of Notification needs a Start menu shortcut with the
  // app's id, which a launcher run from its sources (or moved by hand) does not have; the icon's balloon always shows.
  if (tray && process.platform === 'win32') { tray.displayBalloon({ title: fill(title), content: fill(body), ...(balloonIcon ? { iconType: 'custom', icon: balloonIcon } : { iconType: 'info' }), respectQuietTime: true }); return; }
  if (!Notification.isSupported()) return;
  const note = new Notification({ title: fill(title), body: fill(body) });
  note.on('click', showWindow);
  note.show();
}
// The notification area: the launcher can stay there when its window is closed (Settings), and comes back on a click.
async function createTray() {
  // Drawn at 16, 24 and 32 px (tray, @1.5x, @2x) and shipped with the app: the exe's own icon read back by
  // getFileIcon came out blank in the notification area of the installed launcher.
  const drawnTray = nativeImage.createFromPath(path.join(__dirname, 'assets', 'tray.png'));
  const image = !drawnTray.isEmpty() ? drawnTray : await app.getFileIcon(process.execPath, { size: 'small' }).catch(() => nativeImage.createEmpty());
  // The octopus in the balloons, drawn at 32, 48 and 64 px (notify@1.5x, @2x) so Windows never enlarges a small icon.
  const drawn = nativeImage.createFromPath(path.join(__dirname, 'assets', 'notify.png'));
  balloonIcon = !drawn.isEmpty() ? drawn : await app.getFileIcon(process.execPath, { size: 'large' }).catch(() => null);
  tray = new Tray(image);
  tray.setToolTip(config.appName);
  tray.on('click', showWindow);
  tray.on('balloon-click', showWindow);
  const menu = () => Menu.buildFromTemplate([{ label: noteWords().open, click: showWindow }, { type: 'separator' }, { label: noteWords().quit, click: () => { closing = true; app.quit(); } }]);
  tray.setContextMenu(menu());
  tray.on('right-click', () => tray.setContextMenu(menu()));
}
//By leewheel 2026-11-02 中文发射版：关闭拦截与启动失败的系统对话框文案（中文优先，保留英文回退）
const BOX_TEXT = {
  zh: {
    updateBusy: ['更新进行中', '服务器正在更新。现在关闭会中断更新：请等它显示完成。'],
    filesApplying: ['更新进行中', '正在安装文件。请等几秒再关闭。'],
    serverBusy: ['服务器操作进行中', '服务器正在启动、停止或更新。请等它完成后再关闭。'],
    launchFailed: ['启动器无法启动'],
  },
  en: {
    updateBusy: ['Update in progress', 'The server is being updated. Closing now would cut the update: please wait until it says it is done.'],
    filesApplying: ['Update in progress', 'Files are being installed. Please wait a few seconds before closing.'],
    serverBusy: ['Server operation in progress', 'The server is starting, stopping or being updated. Please wait until it is done before closing.'],
    launchFailed: ['The launcher could not start'],
  },
};
const boxText = key => ((BOX_TEXT[settings?.language] || BOX_TEXT.zh)[key]);
const CLOSE_TEXT = {
  en: { title: 'The server keeps running', message: 'Warning: this closes only the launcher, the server keeps running.', detail: 'Open the launcher again to stop it (Stop all on the home page).', close: 'Close the launcher', cancel: 'Cancel', again: 'Do not show this again' },
  fr: { title: 'Le serveur continue de tourner', message: 'Attention : ceci ferme seulement le launcher, le serveur continue de tourner.', detail: "Rouvrez le launcher pour l'arrêter (Tout arrêter sur l'accueil).", close: 'Fermer le launcher', cancel: 'Annuler', again: 'Ne plus afficher' },
  ru: { title: 'Сервер продолжает работать', message: 'Внимание: закрывается только лаунчер, сервер продолжает работать.', detail: 'Откройте лаунчер снова, чтобы остановить его (Остановить всё на главной).', close: 'Закрыть лаунчер', cancel: 'Отмена', again: 'Больше не показывать' },
  //By leewheel 2026-11-02 本发布版的服务由启动器直接拉起（没有独立管理器），关闭启动器就要优雅停止服务器
  zh: { title: '关闭启动器会停止服务器', message: '关闭启动器会先保存并停止服务器（MySQL、登录服、世界服），然后退出。', detail: '确认后请稍等几秒，等世界服务器把角色数据保存完成。', close: '关闭并停止服务器', cancel: '取消', again: '不再显示' },
};
//By leewheel 2026-11-03 关闭启动器 = 关掉它启动的【一切】：所有国度的世界服、主服的登录服/世界服/MySQL、面板。
// 旧逻辑只停主服，国度的世界服会继续在后台跑（玩家以为关掉了，其实还占着 8185/8285…）；
// 而且等待过程窗口一直没反应，像"关不掉"。现在：先弹遮罩告诉玩家在停机，90 秒还没停完就强杀子进程退出。
function killAllChildren() {
  const found = serverControl();
  try { for (const child of found?.children?.values?.() || []) { try { child.kill(); } catch {} } } catch {}
  try { dashboard.stop(); } catch {}
}
//By leewheel 2026-11-03 「现在有没有服务在跑」用端口探测，别用 status()：
// status() 要查每个国度的远程控制台（RA 连不上要等超时），关闭时会让界面像卡死（老大的"点了没反应"就是这个）。
async function anyServiceRunning() {
  const ports = new Set();
  for (const service of serverControl()?.services || []) if (service.port) ports.add(Number(service.port));
  const root = serverPath();
  if (root) {
    try {
      for (const entry of await fs.readdir(path.join(root, 'Royaumes'), { withFileTypes: true })) {
        if (!entry.isDirectory()) continue;
        try {
          const realm = JSON.parse((await fs.readFile(path.join(root, 'Royaumes', entry.name, 'realm.json'), 'utf8')).replace(/^\uFEFF/, ''));
          if (realm?.worldPort) ports.add(Number(realm.worldPort));
        } catch {}
      }
    } catch {}
  }
  if (!ports.size) return false;
  const open = await Promise.all([...ports].map(port => portOpen(port).catch(() => false)));
  if (open.some(Boolean)) return true;
  //By leewheel 2026-11-03 端口还没开 ≠ 没有服务在跑：正在启动中的 MySQL/世界服（端口未就绪）
  // 也要算“在跑”，否则启动中途关启动器会静默跳过确认框、最后把刚就绪的数据库强杀。
  const control = serverControl();
  try { if (control?.children?.size) return true; } catch {}
  for (const service of control?.services || []) {
    try { if (await control.processAlive(service.id)) return true; } catch {}
  }
  return false;
}
//By leewheel 2026-11-03 关闭流程的日志：写在 userData\closing.log，方便排查"关了但服务还在"
function closingLog(line) {
  try { require('node:fs').appendFileSync(path.join(app.getPath('userData'), 'closing.log'), `${new Date().toISOString()} ${line}\n`); } catch {}
}
//By leewheel 2026年12月2日 引入上游 0.5.3：网络与未捕获异常的日志（launcher.log，与 closing.log 分开）。
// 代理 / 杀软回 0、600、999 这类状态码时记下地址和状态码，便于玩家反馈时定位。
function launcherLog(line) {
  try {
    const logs = path.join(app.getPath('userData'), 'logs');
    fs.mkdirSync(logs, { recursive: true });
    fs.appendFileSync(path.join(logs, 'launcher.log'), `${new Date().toISOString()} ${line}\n`);
  } catch { /* 写不了日志不影响运行 */ }
}
//By leewheel 20261228 更新归位前必须停掉机器人仪表盘的 Python 进程：
// stopAllServices 只停世界服/登录服/MySQL，不含 dashboard（dashboard.stop 原来只在关启动器时调）。
// 仪表盘加载着 <整合包>\Runtime\python\libcrypto-3.dll 等运行库，不退出就覆盖会触发 Windows 原生
// 「The process cannot access the file ... because it is being used by another process」整次更新失败。
// 实测：玩家 1.0.202612280640 装 COA-UPDATE-202612280709 时就是撞在这个文件上。
async function stopDashboardBeforeUpdate(log = () => {}) {
  try { dashboard.stop(); } catch {}
  const { processTable, exePaths, byName } = require('./proc-table.cjs');
  const py = path.join(dashboardRoot(), 'Runtime', 'python', 'python.exe').toLowerCase();
  const deadline = Date.now() + 15000;
  while (Date.now() < deadline) {
    const table = await processTable().catch(() => []);
    const paths = await exePaths(table).catch(() => new Map());
    const busy = byName(table, ['python.exe', 'pythonw.exe'])
      .some(row => String(paths.get(row.pid) || '').toLowerCase() === py);
    if (!busy && !(await dashboard.status(dashboardRoot()).catch(() => ({ running: false }))).running) return;
    await new Promise(resolve => setTimeout(resolve, 250));
  }
  log('机器人仪表盘 Python 仍在占用 Runtime/python，等待超时');
  throw new Error('机器人仪表盘（Runtime/python/python.exe）仍在运行，占用着 Python 运行库。请在任务管理器结束 python.exe 后重试更新');
}

//By leewheel 2026年11月4日 停服（国度 + 主服）统一入口：国度和主服世界服【同时】停（两边各自存角色，互不依赖），
// authserver 随后，MySQL 最后——世界服存角色要用数据库。以前是"国度全停完(最多300秒) → 再停主服(最多300秒)"，
// 串起来最坏十分钟，老大反馈"停止服务器特别慢"就是这个。返回 { realmsFailed } 让调用方决定还能不能停库。
//By leewheel 2026年11月8日 第三个参数：更新流程传整合包的 Server 目录，
// 这样即使“服务器目录”设置为空，也能按包自己的位置停服（以前会静默跳过，世界服占着 exe 导致覆盖失败）。
async function stopAllServices(log = () => {}, serverRoot = null) {
  const root = serverRoot || serverPath();
  //By leewheel 2026年11月9日 停服必须复用**当前正在用的那个** serverControl。
  // 世界服的优雅停机是往它自己的控制台管道里写 `server shutdown …`，那个管道只存在于“启动它的那个实例”里。
  // 以前这里无条件 updateServerControl() 新建一个：children 是空的 → 优雅停机发不出去 →
  // 只剩 taskkill（控制台程序不理会 WM_CLOSE）→ 白等 300 秒 → 最后 taskkill /F 硬杀。
  // 结果就是：更新前那 5 分钟“卡住”，以及角色/机器人还没存完就被打断的风险。
  const singleton = serverControl();
  const reuse = !!(singleton && serverRoot && path.resolve(singleton.root) === path.resolve(serverRoot));
  const control = serverRoot ? (reuse ? singleton : updateServerControl(serverRoot)) : singleton;
  const worldStop = control
    ? control.stop('world').then(() => log('主服世界服已停'), error => log('主服世界服停机失败: ' + error.message))
    : Promise.resolve();
  let realmsFailed = false;
  if (root) await realms.stopAll(root).then(() => log('国度已停'), error => { realmsFailed = true; log('国度停机失败: ' + error.message); });
  //By leewheel 2026年11月9日 更新路径下，国度还在存角色就多等一会儿再试：
  // 只重试一次就放弃，等于让一个“下次就好”的情况变成“更新失败”；
  // 但也不能无限等 —— 三次（约 30 秒）还停不下来，就交给上层中止，绝不带着活着的国度去导库。
  let realmsStillSaving = realmsFailed;
  if (realmsFailed && serverRoot) {
    for (let attempt = 1; attempt <= 3 && realmsStillSaving; attempt += 1) {
      log(`国度还在保存角色，10 秒后重试停服（${attempt}/3）`);
      await new Promise(resolve => setTimeout(resolve, 10000));
      realmsStillSaving = await realms.stopAll(root).then(() => { log('国度已停'); return false; }, () => true);
    }
    if (!realmsStillSaving) realmsFailed = false;
  }
  await worldStop;
  if (control) {
    await control.stop('auth').catch(error => log('登录服停机失败: ' + error.message));
    // 国度还在存角色时绝不能停库，否则角色数据直接丢。
    if (realmsFailed) log('国度仍在存角色：数据库保持运行');
    else await control.stop('mysql').catch(error => log('数据库停机失败: ' + error.message));
  }
  //By leewheel 2026年11月9日 停完要确认世界服**真的退出**再让上层替换文件：
  // 端口关了 ≠ 进程退了（worldserver 关机后还要几十秒把角色/机器人写完），
  // 这时覆盖 worldserver.exe 只会得到 EBUSY，或者更糟——把还没存完的进程打断。
  let worldStillRunning = false;
  // 只在“更新前停服”（带了 serverRoot）时做这道确认：关闭启动器那条路径不需要多等。
  if (control && serverRoot) {
    for (let attempt = 0; attempt < 30; attempt += 1) {
      const states = await control.status().catch(() => []);
      const world = states.find(item => item.id === 'world');
      // foreign = 端口被别的程序占着（不是我们这份服务），不属于“还占着要替换的文件”
      if (!world || world.state === 'stopped' || world.state === 'foreign') { worldStillRunning = false; break; }
      worldStillRunning = true;
      if (attempt === 0) log('世界服还在收尾（保存角色），等它退出再替换文件…');
      await new Promise(resolve => setTimeout(resolve, 2000));
    }
    if (worldStillRunning) log('世界服仍在运行：现在替换文件会失败，更新将中止');
  }
  return { realmsFailed, realmsStillSaving, worldStillRunning };
}
async function stopEverything() {
  const root = serverPath();
  closingLog(`stopEverything: root=${root} realms=${typeof realms?.stopAll} control=${!!serverControl()}`);
  await stopAllServices(closingLog);
  try { dashboard.stop(); } catch {}
  const control = serverControl();
  const left = control ? (await control.status().catch(() => [])).filter(service => service.state !== 'stopped' && service.state !== 'foreign') : [];
  closingLog('剩余服务: ' + JSON.stringify(left.map(service => `${service.id}:${service.state}`)));
}
async function closeWithNotice() {
  if (closing) return;
  closingLog('closeWithNotice: 开始');
  const running = await anyServiceRunning().catch(() => false);
  closingLog(`有服务在跑: ${running}`);
  if (running && !settings.hideCloseNotice) {
    const words = CLOSE_TEXT[settings.language] || CLOSE_TEXT.en;
    const answer = await dialog.showMessageBox(window, { type: 'info', title: words.title, message: words.message, detail: words.detail, buttons: [words.close, words.cancel], defaultId: 0, cancelId: 1, checkboxLabel: words.again, noLink: true });
    if (answer.response !== 0) return;
    if (answer.checkboxChecked) await persist({ ...settings, hideCloseNotice: true }).catch(() => {});
  }
  closing = true;
  if (running) {
    // 窗口先留着并显示停机进度，别让玩家以为点了没反应
    send('closing', { phase: 'stopping' });
    const stopped = await Promise.race([stopEverything().then(() => true), new Promise(resolve => setTimeout(() => resolve(false), 90000))]);
    if (!stopped) {
      console.log('[closing] 90 秒内没停完，强制结束子进程');
      send('closing', { phase: 'forcing' });
      killAllChildren();
      //By leewheel 2026-11-03 强杀后还要按 exe 路径兜底扫一遍：上一个实例拉起的 MySQL 不在
      // children 里，漏掉它就是“关了启动器 mysqld 还占着端口”的根因。
      try { const killed = await serverControl()?.killAllInside(); if (killed?.length) closingLog('兜底强杀: ' + killed.join(', ')); } catch {}
      //By leewheel 2026年11月9日 强杀退出这条路径不会走 will-quit：新版启动器必须在 app.exit 之前派出去，
      // 否则“下载好了却一直没换”会一直留着（下次打开还是老版本）。
      try { queueSwapOnQuit('强杀兜底'); } catch {}
      await new Promise(resolve => setTimeout(resolve, 1500));
      app.exit(0);
      return;
    }
    send('closing', { phase: 'done' });
  }
  window?.close();
}

// The notes of the launcher versions newer than the one the player last saw, newest first. A player updating from
// a launcher that did not record it sees the current version's notes; a fresh install sees none.
let firstRunOfLauncher = false;
function whatsNew() {
  if (smokeDir && !process.env.COA_SMOKE_WHATSNEW) return [];
  const current = appVersion();
  if (firstRunOfLauncher || settings.lastSeenVersion === current) return [];
  let list = [];
  try { list = require('./data/whats-new.json'); } catch { return []; }
  const newer = list.filter(entry => repackUpdate.compareVersions(entry.version, current) <= 0 && (!settings.lastSeenVersion || repackUpdate.compareVersions(entry.version, settings.lastSeenVersion) > 0));
  return settings.lastSeenVersion ? newer.slice(0, 4) : newer.filter(entry => entry.version === current);
}

async function main() {
  //By leewheel 20261206 老大报「启动特别慢，要好久才显示」。
  // 先量再改：下面每个 //T 打点把耗时写进 launcher.log，一轮实测后按真凶下手，
  // 不靠猜（目录扫描实测只有 2ms，不是它）。定位完成后这些打点可以保留，成本只有几次字符串拼接。
  const bootT0 = Date.now();
  let bootTPrev = bootT0;
  const bootMark = label => {
    const now = Date.now();
    launcherLog(`[boot] ${label} +${now - bootTPrev}ms (累计 ${now - bootT0}ms)`);
    bootTPrev = now;
  };
  bootMark('main 进入');
  //End By leewheel
  //By leewheel 2026年12月2日 引入上游 0.5.3 的网络保护（net-guard.cjs）：
  // 代理 / 杀软 / 强制门户会回 0、600、999 这类 Electron 装不下的状态码，
  // net.fetch 在事件回调里直接抛 "init["status"] must be in the range of 200 to 599"，
  // 玩家看到「A JavaScript error occurred in the main process」错误框，而且那个请求永远不结束。
  // 这道闸把这类状态读成 502 并记进 launcher.log，非网络类的异常仍照旧弹框，不藏真错误。
  netGuard.guardSession(session.defaultSession, launcherLog);
  // 逃出去的异常仍记日志；只有「状态码越界」这种已知网络问题不弹框，其余照旧弹框（不藏真错误）。
  netGuard.guardProcess(process, { log: launcherLog, showErrorBox: (title, body) => dialog.showErrorBox(`${title}（启动器 ${appVersion()}）`, body) });
  //By leewheel 2026年11月4日 配置跟着整合包走：<root>\Server\configs\（启动时没有就按默认生成一份）。
  // 先整理根目录（散文件 → Client\ / Server\），再定配置与设置文件的位置；目录不可写时退回 %APPDATA%。
  const portableAllowed = app.isPackaged && !smokeDir && !process.env.COA_LAUNCHER_PROFILE;
  const launchRoot = launcherRootFolder();
  //By leewheel 2026年12月2日 修复 bug_163：启动器一起来就把中文文字包搬回 Data\zhCN\。
  // 以前只在「开游戏」那一刻搬，结果更新包要往 Data\zhCN\patch-zhCN-3.MPQ 注入时目标档还不存在，
  // 整次更新中止（2026-12-02 全服更新失败实弹）。搬动规则与开游戏时完全一致：只搬文字包、只搬不删、
  // 语音包（*speech-zhCN.MPQ）一个都不碰。失败静默，不影响启动。
  try { ensureChineseText(launchRoot); } catch { /* 目录不可写就等开游戏时再搬 */ }
  bootMark('中文文字包');
  //By leewheel 2026年11月15日 自更新的准备全在这里：更新器就位 + 核对已落地新版。
  // 真正的替换发生在退出时（swapOnQuit → Update.exe 强杀整棵进程树，等句柄释放后覆盖）。
  if (!smokeDir) {
    try {
      launcherSwap.cleanupLegacy(launchRoot);
      //By leewheel 2026年11月15日 <root>\Update\Update.exe 每次启动核一遍：被误删/被杀软删掉就补回来。
      launcherSwap.ensureUpdater(launchRoot);
      //By leewheel 2026年11月15日 核对已落地的新版：半截包/坏包直接删掉重下，合法的留着等退出时换。
      // 这里不再补“替换助手”——替换只有 Update.exe 一条路，助手已从打包资源和发布目录里移除。
      launcherSwap.pruneStaged(launchRoot);
      if (launcherSwap.readStagedMeta(launchRoot)?.size) send('repack:notice', { key: 'launcher.pending', text: '启动器新版本已就位：关闭后自动替换' });
    } catch { /* 换不动不影响启动 */ }
  }
  //By leewheel 2026年11月6日 启动器一跑就把游戏分辨率对齐系统分辨率（Client\WTF\Config.wtf）。
  // 冒烟测试也执行（只读 + 改一行配置，安全），方便自动化验证这条路径。
  try { syncDisplayResolution(path.join(launchRoot, 'Client')); } catch { /* 文件不在就跳过 */ }
  bootMark('游戏分辨率');
  if (portableAllowed && !(await isLayoutNormalized(launchRoot))) {
    await normalizeLayout(launchRoot, { log: line => send('repack:notice', { key: 'layout.move', text: line }) }).catch(error => send('repack:notice', { key: 'layout.failed', text: `目录整理失败：${error.message}` }));
  }
  const portable = portableAllowed ? portableDir(launchRoot) : '';
  const bundledConfig = path.join(__dirname, '../launcher.config.json');
  config = loadConfig(bundledConfig, [ensureConfigFile(portable, bundledConfig), path.join(app.getPath('userData'), 'launcher.config.json')]);
  settingsFile = settingsFileOf(portable, path.join(app.getPath('userData'), 'settings.json'));
  // 老版本把设置锁在 %APPDATA%：便携文件还没有时先搬过来，玩家原来的选择不丢。
  if (!fs_exists(settingsFile)) migrateSettings(settingsFile, path.join(app.getPath('userData'), 'settings.json'));
  const firstRun = !(await statOrNull(settingsFile).catch(() => null));
  settings = await readSettings(settingsFile);
  //By leewheel 2026年11月6日 自动识别客户端/服务端目录：玩家把整合包解压好就行，
  // 不用再手动去选目录——扫启动器同级目录（先看 Client/Server/Game，再看两层内的子目录），
  // 找到 Ascension.exe/Wow.exe 就当客户端、找到 worldserver.exe 就当服务端，写进设置。
  if (!smokeDir) {
    try {
      const detected = await autoDetectInstallPaths(launchRoot);
      if (detected.length) send('repack:notice', { key: 'layout.detected', text: `已自动识别目录：${detected.join('；')}` });
    } catch { /* 扫不到就让玩家自己选 */ }
    bootMark('自动识别目录');
  }
  //End By leewheel
  // A fresh install of the server edition starts with the classic skin and its emblem.
  if (firstRun && config.edition === 'server') settings.theme = 'abyss';
  // A fresh install has nothing « new » to show: this version counts as seen.
  firstRunOfLauncher = firstRun;
  if (firstRun) settings.lastSeenVersion = appVersion();
  if (firstRun) {
    //By leewheel 2026-11-02 中文发射版：首次启动一律使用简体中文界面（系统语言不再决定界面语言）
    settings.language = 'zh';
    await writeSettings(settingsFile, settings).catch(() => {});
  }
  // Windows shows notifications only for an app with its own id (the installer's appId; the exe itself when run from the sources).
  if (process.platform === 'win32') app.setAppUserModelId(app.isPackaged ? (config.edition === 'server' ? 'org.squidbots.server' : 'org.coa.launcher-lite') : process.execPath);
  //By leewheel 2026-11-02 同级的 Client\ 与 Server\ 自动识别，玩家不需要再手动指目录
  await detectPublishedFolders();
  bootMark('detectPublishedFolders');
  //By leewheel 2026年11月4日 设置文件也随包生成：首次启动没有 launcher-settings.json 时写出默认配置（目录为相对写法）
  if (!fs_exists(settingsFile)) await writeSettings(settingsFile, settings).catch(() => {});
  createUpdaters();
  bootMark('createUpdaters');
  //By leewheel 2026年11月9日 启动器自身更新改成「GitHub Releases + 国内镜像 + 真自替换」：
  // 发布地址 github.com/leewheel/squidbots-launcher/releases，Release title = COA-LAUNCHER-版本号。
  // 原来的 electron-updater 通道（launcherUpdateUrl / launcherUpdateKey）是给 NSIS 包的，portable 用不了，
  // 那两个配置项仅保留在 config.cjs 里兼容老配置文件，不再参与更新。
  launcherUpdates = createLauncherUpdates(app, {
    currentVersion: appVersion(),
    root: launcherRootFolder(),
    repo: config.launcherUpdateRepo,
    branch: config.launcherUpdateBranch,
    mirrors: config.downloadMirrors,
    fetchImpl: netFetch,
    // 玩家点过「忽略这个版本」就不再提示（下次检查其余版本照常）
    skipVersion: () => settings.launcherSkipVersion || '',
    onSkip: version => { persist({ ...settings, launcherSkipVersion: version }).catch(() => {}); },
  }, status => send('launcher:update', status), async () => {
    //By leewheel 2026年11月9日 这几个理由会直接显示在首页横幅上，必须是中文
    // （自动重启被拦下时横幅写「…；停服后会自动完成升级」，玩家得看得懂在等什么）。
    if (busyFiles || updater?.busy) throw new Error('当前正在装更新包');
    // 服务器正在从客户端准备数据时重启，会把准备到一半的进程砍断（数据库要重头来）。
    if (assembler.busy.size) throw new Error('服务器正在准备数据');
    //By leewheel 2026年11月9日 世界服在跑时**绝不能**重启启动器：世界服的控制台是启动器开的管道，
    // 启动器一退管道就 EOF，核心会自己走一遍停机流程（实测约 90 秒后打印 Halting process），
    // 玩家正在打的副本就被踢下线了。这里抛 SERVER_RUNNING，launcher-updates 会把它当成“等玩家打完”
    // 而不是失败：每 60 秒看一次，等服停了自动把启动器升级补完。
    // 数据库与登录服没有这条管道（stdio 是 ignore），重启启动器不影响它们，所以不拦。
    const control = serverControl();
    if (control) {
      const live = (await control.status().catch(() => []))
        .filter(item => item.id === 'world' && ['running', 'starting', 'stopping'].includes(item.state));
      if (live.length) {
        const error = new Error('世界服正在运行，重启启动器会让它掉线');
        error.code = 'SERVER_RUNNING';
        throw error;
      }
    }
  });
  session.defaultSession.setPermissionRequestHandler((_c, _p, callback) => callback(false));
  session.defaultSession.setPermissionCheckHandler(() => false);
  registerProtocol();
  registerIpc();

  launcherLog(`[boot] 即将创建窗口`);
  launcherLog(`[boot] 即将创建窗口`);
  window = new BrowserWindow({
    // The server edition's home with the server live (its tiles and the game account) shows whole in 820 px, on a
    // screen tall enough for it.
    width: 1180, height: config.edition === 'server' ? Math.max(640, Math.min(820, screen.getPrimaryDisplay().workAreaSize.height - 16)) : 760, minWidth: 980, minHeight: 640, frame: false, show: false, backgroundColor: '#0e0805', title: config.appName,
    //By leewheel 2026-11-02 窗口与任务栏图标 =《征服艾泽拉斯》奇幻金色徽章；底色改成 1122.png 的深棕黑
    icon: path.join(__dirname, 'assets', 'icon.png'),
    webPreferences: { preload: path.join(__dirname, 'preload.cjs'), contextIsolation: true, nodeIntegration: false, sandbox: true, spellcheck: false, devTools: !app.isPackaged, backgroundThrottling: !smokeDir },
  });
  window.removeMenu();
  window.webContents.setWindowOpenHandler(({ url: target }) => { if (/^https?:\/\//.test(target)) shell.openExternal(target); return { action: 'deny' }; });
  window.webContents.on('will-navigate', event => event.preventDefault());
  window.webContents.on('will-attach-webview', event => event.preventDefault());
  // Opened by Windows at logon (--hidden): in the notification area when the player chose it, minimized otherwise.
  const hidden = process.argv.includes('--hidden') && !smokeDir;
  window.once('ready-to-show', () => {
    launcherLog(`[boot] window ready-to-show`); if (smokeDir && !process.env.COA_SMOKE_SHOW) return; if (!hidden) window.show(); else if (!settings.trayOnClose) { window.showInactive(); window.minimize(); } });
  window.on('close', event => {
    if (update.busy) {
      event.preventDefault();
      dialog.showMessageBox(window, { type: 'warning', title: boxText('updateBusy')[0], message: boxText('updateBusy')[1] });
      return;
    }
    if (updater?.status.phase === 'applying' || repackUpdater?.status.phase === 'applying') {
      event.preventDefault();
      dialog.showMessageBox(window, { type: 'info', title: boxText('filesApplying')[0], message: boxText('filesApplying')[1] });
      return;
    }
    // Closing would cut the repack's own start/stop script half-way and leave services behind.
    if (control?.states.size || bots?.child || upgradeState.running) {
      event.preventDefault();
      dialog.showMessageBox(window, { type: 'info', title: boxText('serverBusy')[0], message: boxText('serverBusy')[1] });
      return;
    }
    if (closing || smokeDir) return;
    event.preventDefault();
    closeWithNotice().catch(() => { closing = true; window?.close(); });
  });
  window.on('closed', () => { window = null; });
  await window.loadURL(APP_URL);
  if (smokeDir) { runSmoke().catch(error => { console.error(error); app.exit(1); }); return; }
  //By leewheel 2026年11月4日 世界服状态每 5 秒问一次：一旦它"在跑"，就把勾选随服务器启动的国度带起来。
  // 状态查询不再只在窗口可见/未最小化时才做（最小化到托盘时国度也要能跟着启动），推送界面仍沿用原来的可见性判断。
  setInterval(async () => {
    const found = serverControl();
    if (!found) return;
    //By leewheel 2026年11月15日 更新/拷文件期间不做服务状态轮询：那段时间机器本来就在满负荷干活
    // （解压、拷几百 MB、导数据），界面也不需要每 5 秒刷一次灯。
    if (update?.busy || busyFiles) return;
    const services = await found.status().catch(() => []);
    if (window && window.isVisible() && !window.isMinimized()) send('repack:services', services);
    const world = services.find(service => /world/i.test(service.id));
    if (world) followWorldStart(world.state).catch(() => {});
  }, 5000).unref();
  //By leewheel 2026-11-02 退出（托盘/系统关机/窗口关闭）前先优雅停止服务器，避免世界服来不及保存角色数据
  let quittingServer = false;
  app.on('before-quit', event => {
    closing = true;
    if (quittingServer) return;
    //By leewheel 2026-11-03 托盘退出/系统关机/任务杀：同样要停【国度 + 主服】
    event.preventDefault();
    quittingServer = true;
    const root = serverPath();
    Promise.race([
      (async () => { if (root) await realms.stopAll(root).catch(() => {}); dashboard.stop(); if (dashboardWindow && !dashboardWindow.isDestroyed()) dashboardWindow.destroy(); await serverControl()?.stopAll().catch(() => {}); })(),
      new Promise(resolve => setTimeout(resolve, 90000)),
    ]).then(async () => {
      killAllChildren();
      //By leewheel 2026-11-03 最后兜底：凡 exe 在整合包目录内的 worldserver/authserver/mysqld
      // 一律结束（含上一个实例拉起的 MySQL）。优雅停机已成功时这里扫不到进程，属空操作。
      try { const killed = await serverControl()?.killAllInside(); if (killed?.length) closingLog('兜底强杀: ' + killed.join(', ')); } catch {}
      app.exit(0);
    }).catch(() => app.exit(0));
  });
  //By leewheel 2026年11月9日 巡检/截图模式（--smoke）不查启动器自更新：那条链路查到新版会**真的下 375MB
  // 并把自己强制重启**，巡检跑到一半窗口就没了（同 autoCheckRelease 的处理，见 3083 行）。
  if (!smokeDir) setTimeout(() => launcherUpdates.check(), 1500).unref();
  if (config.edition === 'server' && !smokeDir) createTray().catch(() => {});
  // The server watched every 20 seconds, window shown or not: ready, crash (and restart).
  //By leewheel 2026年11月7日 自动每日备份已移除，这里只剩状态跟踪与崩溃重启。
  if (!smokeDir) setInterval(() => serverWatch?.().catch(() => {}), 20000).unref();
  //By leewheel 2026年11月11日 启动器打开 4 秒后做一次安装目录检查：不完整就弹中文提示（缺什么、该放哪），
  // 不等到玩家点「启动服务器」才撞墙。只在缺失时提示，完整时不打扰。
  if (!smokeDir) setTimeout(() => {
    try {
      const report = integrityReport();
      if (report.ok) return;
      const lacks = [report.server, report.client]
        .filter(Boolean)
        .flatMap(side => side.problems.filter(item => item.severity === 'bad').map(item => item.rel));
      const head = lacks.slice(0, 4).join('、');
      const more = lacks.length > 4 ? ` 等 ${lacks.length} 项` : '';
      send('repack:notice', { key: 'integrity.bad', text: `安装目录不完整：缺 ${head}${more}。Server\\ 与 Client\\ 要和启动器并排放在同一个目录里（详见「检查」页）。` });
    } catch { /* 检查失败绝不能挡住启动器 */ }
  }, 4000).unref();
  // Scripts/manage.py fixed at once: a realm task can start MySQL before any server start.
  if (!smokeDir) fixManage(serverPath()).catch(() => {});
  //By leewheel 2026年11月9日 启动器一打开就把没在跑的世界从省电值还原：上次断电/强杀留下的 eco 值不能带进下一次开服
  if (!smokeDir) eco.wakeStopped(serverPath()).catch(() => {});
  if (!smokeDir) setTimeout(() => applyCards(serverPath()).catch(() => {}), 5000).unref();
  if (settings.startServerOnOpen && !smokeDir) setTimeout(() => serverStartOnOpen?.().catch(() => {}), 4000).unref();
  // A new launcher and the news are looked for every 30 minutes (two small signed files).
  setInterval(() => launcherUpdates.check(), 30 * 60 * 1000).unref();
  setTimeout(() => refreshFeed(), 3000).unref();
  setInterval(() => refreshFeed(), 30 * 60 * 1000).unref();
  setInterval(() => { if (!update.busy) refreshRepackUpdate(); }, 30 * 60 * 1000).unref();
  setTimeout(() => refreshComponents(), 6000).unref();
  setInterval(() => refreshComponents(), 30 * 60 * 1000).unref();
}

//By leewheel 2026年11月15日 替换器模式（--takeover=<旧PID>）已彻底删除：替换只由 Update.exe 做，
// 启动器本身不再有任何“自己换自己”的分支（那种做法只等内层 PID，portable 外壳还映射着文件，必然 EBUSY）。
if (!smokeDir && !app.requestSingleInstanceLock()) {
  //By leewheel 2026年11月6日 老大反馈：已经有一个启动器在跑时，双击新的 build 会“进程自己消失、不弹窗”，
  // 看着像崩溃。其实是被单实例锁挡掉了（而且锁是跨版本共享的，两个 exe 用同一个 userData）。
  // 这里改成**先弹一句中文提示再退出**，玩家/我们自己都知道是“已经在运行”，不是坏了。
  app.whenReady().then(() => {
    //By leewheel 2026年11月6日 先把焦点抢过来再弹框：不然提示框可能被已打开的启动器/游戏窗口挡住，
    // 玩家还是只看到“双击没反应”。
    try { app.focus({ steal: true }); } catch { /* 旧版 Electron 忽略 */ }
    dialog.showMessageBoxSync({
      type: 'info',
      title: config?.appName || 'CoA 启动器',
      message: '启动器已经在运行',
      detail: '已经有一个启动器窗口（可能在托盘里或最小化了），这次不会再开第二个。\n请切换到已经打开的窗口；如果找不到，就看任务栏右下角的托盘图标。',
      buttons: ['好'],
      noLink: true,
      defaultId: 0,
    });
    app.quit();
  });
} else {
  app.on('second-instance', () => showWindow());
  app.whenReady().then(main).then(() => { autoHealMpq(); }).catch(error => { dialog.showErrorBox(`${boxText('launchFailed')[0]}（启动器 ${appVersion()}）`, error.message); app.quit(); });
  //By leewheel 2026年11月9日 启动器自更新的最后一步：退出前把已下载的新版换上去。
  //By leewheel 2026年11月15日 由 Update.exe 执行（唯一入口）：它会强杀整棵进程树再覆盖，
  // 所以这里只负责“把更新器拉起来”，本进程紧接着退出。
  app.on('will-quit', () => {
    if (smokeDir) return;
    queueSwapOnQuit('will-quit');
  });
  app.on('window-all-closed', () => app.quit());
}
