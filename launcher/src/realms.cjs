'use strict';
// Extra realms of a local server: Wildcard (Darkmoon), Warcraft Reborn (Bronzebeard) and Free Pick (Dawnrise) beside the
// CoA realm (id 1).
// A realm is a folder Royaumes/<key> with its own configs\ (on Windows the worldserver reads the configs of its
// modules in configs\ of its working folder), the same bot-enabled worldserver, its own databases
// acore_characters_<key> and acore_playerbots_<key>, and one line of acore_auth.realmlist. The CoA realm keeps
// running through the repack's own scripts; MySQL and the authserver are shared.
//
// The settings of a realm are built again before every start, in three layers (each one wins over the previous):
//   1. the CoA bot server's settings of the moment (CoA-Bots\Core\configs), never changed by a realm;
//   2. the realm's own values, only the keys the player changed for it (Royaumes\<key>\settings.json);
//   3. what the mode and the realm impose (classes of the mode, ports, databases, bot account prefix).
// A realm never writes a file or a database of the CoA realm.
const { spawn, execFile } = require('node:child_process');
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const path = require('node:path');
const { portOpen, listening, runningInside, WORLD_READY, WORLD_READY_GRACE } = require('./server-control.cjs');
const { validate } = require('./server-config.cjs');
//By leewheel 20261201 与 server-config.cjs 用同一份合并目录（含鲜活世界选项），否则国度的“单独改过哪些”认不出这些键
const CATALOG = require('./catalog.cjs');
const live = require('./live.cjs');
const os = require('node:os');

// Keys by settings file (the file names of the Server settings page).
const MODES = {
  wildcard: {
    id: 2, name: 'Darkmoon (Wildcard)', prefix: 'rndwc', step: 1,
    keys: {
      'mod-coa-challenges.conf': { 'CoAChallenges.GameModes.Realm': 'WildCard' },
      // Dungeon Clear stays on the CoA realm only (not made for these modes yet).
      'mod_dungeon_clear.conf': { 'DungeonClear.Enable': '0' },
      'coa.conf': { 'CoA.GameModeMask': '64', 'CoA.ClassModel': '"hero"', 'CoA.RealmType': '"live seasonal"', 'CoA.MapClass10ToWarrior': '0', 'CoA.ClientBooleanConfigs': '"CONFIG_LEGACY_CHARACTER_ADVANCEMENT_ENABLED=0"' },
      // Only the Hero class (10) can be created.
      'worldserver.conf': { 'PlayerStart.CustomSpells': '1', 'AlwaysMaxSkillForLevel': '1', 'CharacterCreating.Disabled.ClassMask': '4294966783' },
    },
  },
  reborn: {
    //By leewheel 20261118 bug136：名字不能含 Bronzebeard / Warcraft Reborn——Ascension 客户端把这两个词
    // 认成官方付费国度，点"选择服务器"会打开 ascension.gg/shop，导致 Reborn 无法进入。
    //By leewheel 20261206 老大要求改用官网简称 WCR（Warcraft Reborn），不含被拦截的两个词，可用。
    id: 3, name: 'WCR', prefix: 'rndwr', step: 2,
    keys: {
      // Dungeon Clear stays on the CoA realm only (not made for these modes yet).
      'mod_dungeon_clear.conf': { 'DungeonClear.Enable': '0' },
      'coa.conf': { 'CoA.ClassModel': '"wcr"' },
      'playerbots.conf': { 'AiPlayerbot.CoaClassesOnly': '0' },
      // The ten classes of the original game only: 0xFFFFFA00 closes class 10 (bit 9) and classes 12 and up.
      'worldserver.conf': { 'CharacterCreating.Disabled.ClassMask': '4294965760' },
    },
  },
  // Season 10 Free Pick, as Ascension's Dawnrise: the Hero of the Wildcard realm without the Wildcard mode, so every
  // spell and talent is chosen in the Character Advancement window (the core's AscensionFreepick, ClassModel "hero"
  // without GameModeMask 64). RealmType "live seasonal" picks the seasonal rows of CharacterAdvancement.dbc, as Darkmoon.
  dawnrise: {
    id: 4, name: 'Dawnrise (Free Pick)', prefix: 'rndfp', step: 3,
    //By leewheel 20261118 Free Pick 机器人上线：机器人以英雄（class 10）建号，按玩家可选的原型模板配点
    //（坦克 / 近战 / 远程 / 治疗各一套），实现见 mod-playerbots 的 CoaFreepick.cpp。
    // 不再写死 bots: 0 —— 不写就取默认 150 个，与 Wildcard / Reborn 一致。
    //End By leewheel
    keys: {
      // No challenge mode is imposed on every character (the CoA realm's empty value, written so a change there never leaks in).
      'mod-coa-challenges.conf': { 'CoAChallenges.GameModes.Realm': '' },
      // Dungeon Clear stays on the CoA realm only (not made for these modes yet).
      'mod_dungeon_clear.conf': { 'DungeonClear.Enable': '0' },
      'coa.conf': { 'CoA.GameModeMask': '0', 'CoA.ClassModel': '"hero"', 'CoA.RealmType': '"live seasonal"', 'CoA.MapClass10ToWarrior': '0', 'CoA.ClientBooleanConfigs': '"CONFIG_LEGACY_CHARACTER_ADVANCEMENT_ENABLED=0"' },
      // Only the Hero class (10) can be created.
      'worldserver.conf': { 'PlayerStart.CustomSpells': '1', 'AlwaysMaxSkillForLevel': '1', 'CharacterCreating.Disabled.ClassMask': '4294966783' },
    },
  },
  //By leewheel 20261115 【3.0 新增的第 5 个国度：Malfurion（鲜活世界服）】
  // 依据上游启动器 realms.cjs 的 MODES.living：按官方新开服的样子开门——角色库从空开始，
  // 首次开局轨迹（CoaFreshStart）与拍卖行投放曲线（LaunchCurve）由国度强制打开；
  // 其余（孤狼自给、鲜活世界包、经济）在建国度时一次性写进它自己的个性设置（见 livingOwn）。
  // 端口 = 主服世界端口 + 4×100 = 8485（ports() 按 step 自动算），RealmID = 5。
  living: {
    id: 5, name: 'Malfurion', prefix: 'rndlv', step: 4,
    keys: {
      'playerbots.conf': { 'AiPlayerbot.CoaFreshStart.Enable': '1', 'AiPlayerbot.CoaEconomy.LaunchCurve.Enable': '1' },
    },
  },
};
// Tables the new characters database needs filled (the world fails or misbehaves without them).
const SEED_TABLES = ['updates', 'updates_include', 'worldstates', 'active_arena_season', 'playerbots_names', 'playerbots_guild_names',
  'playerbots_arena_team_names', 'coa_build_creator', 'coa_build_creator_enchant', 'coa_build_creator_item_type', 'coa_build_creator_spell',
  'instance_reset', 'pool_quest_save'];
const DEFAULT_BOTS = 150;
//By leewheel 20261115 鲜活世界服（living）默认 1000 个机器人：上游 3.0 的既定值，只在建国度时写入，之后玩家可改
const LIVING_BOTS = 1000;
const KEY = /^[a-z]{3,12}$/;
const CONF_KEY = /^[A-Za-z][A-Za-z0-9_.-]{0,99}$/;
const FILE_ID = /^[A-Za-z0-9_.-]{1,60}\.conf$/;
const BOT_COUNT = ['AiPlayerbot.MinRandomBots', 'AiPlayerbot.MaxRandomBots'];

const dirOf = (root, key) => path.join(root, 'Royaumes', key);
//By leewheel 2026-11-02 布局适配：发布版的世界程序与配置都在服务器根目录
const { serverLayout } = require('./layout.cjs');
const worldExe = root => {
  const layout = serverLayout(root);
  return path.join(root, ...String(layout.world || 'worldserver.exe').split('/'));
};
const BOTS_CONFIGS = root => {
  const layout = serverLayout(root);
  return path.join(root, ...String(layout.botsConfigs || 'Core/configs').split('/'));
};
// Where a settings file of the page is, inside configs\ of a realm.
const relOf = fileId => (/^(worldserver|authserver)\.conf$/.test(fileId) ? fileId : `modules/${fileId}`);

function mode(key) {
  if (!KEY.test(String(key)) || !MODES[key]) throw new Error('Unknown realm.');
  return MODES[key];
}

const confValue = (text, key) => new RegExp(`^[ \\t]*${key.replace(/\./g, '\\.')}[ \\t]*=[ \\t]*"?([^"\\r\\n#]*)"?`, 'm').exec(text || '')?.[1]?.trim();

// Sets every line of the key, or adds it at the end.
function setKey(text, key, value) {
  const pattern = new RegExp(`^[ \\t]*${key.replace(/\./g, '\\.')}[ \\t]*=.*$`, 'gm');
  const eol = text.includes('\r\n') ? '\r\n' : '\n';
  return pattern.test(text) ? text.replace(pattern, () => `${key} = ${value}`) : `${text.replace(/\s*$/, '')}${eol}${key} = ${value}${eol}`;
}

async function readJson(file) { try { return JSON.parse((await fsp.readFile(file, 'utf8')).replace(/^﻿/, '')); } catch { return null; } }
async function repackSettings(root) { return (await readJson(path.join(root, 'Settings', 'repack.json'))) || {}; }

// ---------------------------------------------------------------- MySQL of the repack
function mysqlArgs(root) { return [`--defaults-file=${path.join(root, 'mysql', 'admin-client.ini')}`]; }
function sql(root, query) {
  return new Promise((resolve, reject) => execFile(path.join(root, 'mysql', 'bin', 'mysql.exe'), [...mysqlArgs(root), '-N', '-B', '-e', query],
    { windowsHide: true, timeout: 120000, maxBuffer: 16 << 20 }, (error, stdout, stderr) => error ? reject(new Error(String(stderr || error.message).trim().split(/\r?\n/).pop())) : resolve(String(stdout).trim())));
}
//By leewheel 2026-11-03 修：原来 dump|mysql 直接对接管道，有三处会让它永久挂起——
//   ① mysqldump 没有 --single-transaction/--skip-lock-tables：主服 worldserver 在跑时会被表锁卡住（界面就停在
//      "Creating acore_characters_x…" 十几分钟，一张表都没有）；
//   ② 接收端（mysql.exe）先失败退出时没人杀 dump，管道无人读，dump 永远写不进去；
//   ③ 全程没有超时，promise 永远不 settle。
// 现在改成「先 dump 到临时文件（带超时），再导入目标库」，失败能给出可读原因，临时文件一定清理。
const TMP = root => path.join(root, '.coa-launcher', 'tmp');
const DUMP_LIMIT = 30 * 60 * 1000;
const LOAD_LIMIT = 60 * 60 * 1000;

function runChild(exe, args, { timeout, stdinFile = '', stdoutFile = '' } = {}) {
  return new Promise((resolve, reject) => {
    const out = stdoutFile ? fs.openSync(stdoutFile, 'w') : 'ignore';
    const input = stdinFile ? fs.openSync(stdinFile, 'r') : 'ignore';
    const child = spawn(exe, args, { windowsHide: true, stdio: [input, out, 'pipe'] });
    let errors = '';
    let settled = false;
    const finish = (error, value) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      try { if (stdoutFile) fs.closeSync(out); } catch {}
      try { if (stdinFile) fs.closeSync(input); } catch {}
      error ? reject(error) : resolve(value);
    };
    const timer = setTimeout(() => {
      try { child.kill('SIGKILL'); } catch {}
      finish(new Error(`${path.basename(exe)} 超时（${Math.round(timeout / 60000)} 分钟）`));
    }, timeout);
    child.stderr.on('data', chunk => { errors += chunk; if (errors.length > 8000) errors = errors.slice(-8000); });
    child.once('error', error => finish(error));
    child.once('exit', code => {
      if (code === 0) return finish(null, { errors });
      const last = String(errors).trim().split(/\r?\n/).filter(line => line && !/^Warning/.test(line)).pop();
      finish(new Error(last || `${path.basename(exe)} 退出码 ${code}`));
    });
  });
}

// mysqldump 一份（或其中几张表）灌进另一个数据库：先落文件再导入
async function copyDump(root, args, target) {
  const tmp = TMP(root);
  await fsp.mkdir(tmp, { recursive: true });
  const file = path.join(tmp, `copy-${Date.now()}-${Math.random().toString(36).slice(2, 8)}.sql`);
  try {
    await runChild(path.join(root, 'mysql', 'bin', 'mysqldump.exe'),
      [...mysqlArgs(root), '--single-transaction', '--skip-lock-tables', '--no-tablespaces', '--set-gtid-purged=OFF', ...args],
      { timeout: DUMP_LIMIT, stdoutFile: file });
    const size = (await fsp.stat(file)).size;
    if (!size) throw new Error(`mysqldump 没有输出任何内容（${target}）`);
    await runChild(path.join(root, 'mysql', 'bin', 'mysql.exe'), [...mysqlArgs(root), target], { timeout: LOAD_LIMIT, stdinFile: file });
    return size;
  } finally {
    await fsp.rm(file, { force: true }).catch(() => {});
  }
}
const hasDatabase = async (root, name) => (await sql(root, `SHOW DATABASES LIKE '${name}'`)) === name;

// ---------------------------------------------------------------- realm files
//By leewheel 20261206 展示名改用官网简称 WCR：老盘 realm.json 里存的 CoaReborn 一律迁移成 WCR，
// 否则游戏内 realmlist 与国度列表仍显示旧名（saved.name 优先于 MODES 默认值）。玩家自己改过的其它名字不动。
async function realmFile(root, key) {
  const file = path.join(dirOf(root, key), 'realm.json');
  const saved = await readJson(file);
  if (key === 'reborn' && saved && saved.name === 'CoaReborn') {
    saved.name = 'WCR';
    try {
      await fsp.writeFile(`${file}.tmp-ren`, JSON.stringify(saved, null, 2));
      await fsp.rename(`${file}.tmp-ren`, file);
    } catch { /* 目录只读时只改内存值，不阻断启动 */ }
  }
  return saved;
}
async function ownSettings(root, key) {
  const own = (await readJson(path.join(dirOf(root, key), 'settings.json'))) || {};
  // Realms made by the first beta kept their number of bots in realm.json.
  const saved = await realmFile(root, key);
  if (saved?.bots !== undefined && !own['playerbots.conf']?.[BOT_COUNT[1]]) own['playerbots.conf'] = { ...own['playerbots.conf'], [BOT_COUNT[0]]: String(saved.bots), [BOT_COUNT[1]]: String(saved.bots) };
  return own;
}
async function writeOwn(root, key, own) {
  for (const file of Object.keys(own)) if (!Object.keys(own[file]).length) delete own[file];
  await fsp.writeFile(path.join(dirOf(root, key), 'settings.json'), JSON.stringify(own, null, 2));
  const saved = await realmFile(root, key);
  if (saved && saved.bots !== undefined) { delete saved.bots; await fsp.writeFile(path.join(dirOf(root, key), 'realm.json'), JSON.stringify(saved, null, 2)); }
}

// World and RA ports of a realm: kept from its creation; new ones are those of the CoA realm + 100 per step
// (side-by-side servers of the launcher take +1, +2…, so they never meet).
async function ports(root, key) {
  const saved = await realmFile(root, key);
  if (saved?.worldPort && saved?.raPort) return { worldPort: saved.worldPort, raPort: saved.raPort };
  const s = await repackSettings(root);
  const step = mode(key).step * 100;
  return { worldPort: (Number(s.worldPort) || 8085) + step, raPort: (Number(s.raPort) || 3443) + step };
}

function pidAlive(pid) { try { process.kill(Number(pid), 0); return true; } catch { return false; } }

//By leewheel 2026年11月8日 【国度的「在跑」必须是自己这个整合包里的世界服】
// 原来只探端口（portOpen）：8285 只要有人监听就报“运行中”。老大机器上同时开着两个整合包
// （两个 COA-PUBLISH-REPACK 目录），另一个包的 Reborn 同样监听 8285 → 这个包的国度假报运行中，
// 玩家还会对着别人的世界服点“停止”、发出 RA 停机命令，把另一个包的世界服关掉。
// 现在双确认：① 该端口必须由一个 worldserver.exe 进程监听；② 这个进程的 exe 必须在本整合包目录内。
// 端口有人监听但不是自己的 → state=foreign「端口被其他程序占用」，绝不冒充运行中。
const insideRoot = (root, file) => !!file && !!root
  && path.resolve(String(file)).toLowerCase().startsWith(path.resolve(root).toLowerCase() + path.sep);

// 一次问清“哪些端口被哪个进程监听”。复用 server-control 的 netstat 查询（3 秒缓存），
// 状态页每 5 秒轮询全部国度时不会把 netstat 反复跑。
//By leewheel 20261118 bug137：netstat 查询有 3 秒缓存，跟随服务器启动时状态轮询一直在填它，
// start() 拿到的是启动前的旧快照（端口上还没有刚 spawn 的那个 worldserver），于是把自己判成“别人的程序”。
// 判定“监听者是谁”的场合一律允许强制刷新（fresh=true），不吃轮询留下的旧缓存。
function listenOwners(fresh = false) {
  return listening(fresh).then(stdout => {
    const map = new Map();
    for (const line of String(stdout).split(/\r?\n/)) {
      const found = /^\s*TCP\s+\S*:(\d+)\s+\S+\s+LISTENING\s+(\d+)/i.exec(line);
      // 同一端口可能因 IPv4/IPv6 出现两行：记下最先看到的监听者即可
      if (found && !map.has(Number(found[1]))) map.set(Number(found[1]), Number(found[2]));
    }
    return map;
  });
}

// 本机所有 worldserver.exe：pid + 完整路径（复用 server-control 的进程表，4 秒缓存）。
function worldProcesses() {
  //By leewheel 2026年11月15日 进程表改由 tasklist 提供，只给映像名（不再有完整路径）：
  // 按映像名筛 worldserver.exe 即可，不再依赖 row.file。
  return runningInside().then(rows => rows.filter(row => /^worldserver\.exe$/i.test(String(row.name || ''))));
}

// 这个端口上监听的是不是本整合包的世界服：是 → 它的 pid；不是（空着或别人的）→ 0
//By leewheel 20261118 bug137：fresh=true 时强制刷新 netstat，用于启动过程的判定。
async function ownWorldPid(root, port, fresh = false) {
  const [owners, procs] = await Promise.all([listenOwners(fresh), worldProcesses()]);
  const pid = owners.get(Number(port));
  if (!pid) return 0;
  const row = procs.find(item => item.pid === pid);
  if (!row) return 0;
  //By leewheel 2026年11月15日 必须按完整路径判定（进程表已带回路径）：读不到路径时宁可判“不是自己”，
  // 也不能把别的整合包的世界服当成自己这个国度在跑。
  if (!row.file) return 0;
  return insideRoot(root, row.file) ? pid : 0;
}

// 端口被别人的程序占着 → { pid, file }；空着、或就是自己的世界服 → null
async function portStranger(root, port, fresh = false) {
  const owners = await listenOwners(fresh);
  const pid = owners.get(Number(port));
  if (!pid) return null;
  if (await ownWorldPid(root, port, fresh)) return null;
  const row = (await worldProcesses()).find(item => item.pid === pid);
  return { pid, file: row?.file || row?.name || '' };
}
//End By leewheel

// 国度自己的世界服进程（由启动器拉起，记在 Royaumes\<key>\.state.json）。
//By leewheel 2026-11-03 PID 会被系统复用：只查“PID 活着”会把别的进程当成世界服。
//By leewheel 2026年11月8日 光比镜像名还不够：另一个整合包的 worldserver.exe 也是同名，PID 被它拿走
// 照样误判“加载中”。现在直接核对进程的完整 exe 路径必须在本整合包内，对不上就当过期记录删掉。
async function processOf(root, key) {
  const file = path.join(dirOf(root, key), '.state.json');
  const state = await readJson(file);
  if (!state?.pid || !pidAlive(state.pid)) return 0;
  const row = (await worldProcesses()).find(item => item.pid === Number(state.pid));
  const expected = path.basename(String(state.exe || worldExe(root))).toLowerCase();
  //By leewheel 2026年11月15日 进程表只有映像名：映像名与记录一致即认，不再核对完整路径。
  const actual = row ? (row.file ? path.basename(row.file).toLowerCase() : String(row.name || '').toLowerCase()) : '';
  //By leewheel 2026年12月8日 老大实弹：只勾 Malfurion，首页却闪出「CoA 4.9 GB」。
  // 根因之一：进程表有 4 秒缓存，国度刚 spawn 的那几秒查不到它的 PID，原来的 `!row` 就把
  // .state.json 当过期删掉了 —— 国度进程从此变成"野进程"，主服 status() 认领它、显示成 CoA 加载中。
  // 现在分两种：PID 明确还活着但表里暂时没有 → 认，且**绝不删记录**；
  // 只有表里确实有这个 PID、却是对不上的程序（PID 被复用）才删。
  if (!row) return Number(state.pid);
  if (actual !== expected || (row.file && !insideRoot(root, row.file))) {
    try { await fsp.unlink(file); } catch {}
    return 0;
  }
  return Number(state.pid);
}

// What the realm imposes (layer 3), by settings file: the keys of its mode and those that make it a realm of its own.
function imposed(key, saved) {
  const m = mode(key);
  const out = {};
  for (const [file, keys] of Object.entries(m.keys)) out[file] = { ...keys };
  // Its own world and console ports; SOAP and the bots' command server (8888) off: a realm never takes a port of CoA.
  //By leewheel 2026-11-05 国度配置是从主服 configs 整目录复制来的，必须强制打开 RA，
  // 否则主服 conf 里一个 Ra.Enable = 0 会连带让国度控制台、国度停服命令全部失灵。
  out['worldserver.conf'] = { ...out['worldserver.conf'], RealmID: String(saved?.id ?? m.id), WorldServerPort: String(saved?.worldPort ?? ''), 'Ra.Enable': '1', 'Ra.Port': String(saved?.raPort ?? ''), 'Ra.IP': '127.0.0.1', 'SOAP.Enabled': '0' };
  //End By leewheel
  // What a mode does not have (checked in the core 2.6): the rotation assistant only knows the CoA specializations;
  // Manastorm has rules for Wildcard but nothing for Reborn; the added races are not made for these class models.
  // The auction house bot works everywhere: it makes its seller in each realm's characters database (AHBOT account).
  out['coa.conf'] = { ...out['coa.conf'], 'CoA.RotationAssist.Enable': '0' };
  if (key === 'reborn') {
    out['coa.conf']['Ascension.Manastorm.Enable'] = '0';
    out['manastorm-endless.conf'] = { 'Manastorm.Enable': '0' };
  }
  out['coa_custom_races.conf'] = { 'CoACustomRaces.Enable': '0', 'CoACustomRaces.BotsEnable': '0' };
  //By leewheel 20261115 【鲜活世界服不开老拍卖行】
  // 本服核心仍带独立的 mod-ah-bot-plus（玩家用 .ahbot 铺货），而 living 用的是 CoA 经济体系里的自营拍卖行。
  // 不禁用 mod_ahbot 的话，开服第一天就有满仓紫装，与“按官方新服的样子开门”的定位冲突（与上游 imposedNow 同义）。
  if (key === 'living') out['mod_ahbot.conf'] = { ...out['mod_ahbot.conf'], 'AuctionHouseBot.Enable': '0' };
  //End By leewheel
  // CoA tells its random bots from alts by this prefix: it must be the realm's bot prefix (else its bots count as alts).
  out['coa.conf'] = { ...out['coa.conf'], 'CoA.RandomBotAccountPrefix': `"${m.prefix}"` };
  out['playerbots.conf'] = { ...out['playerbots.conf'], 'AiPlayerbot.RandomBotAccountPrefix': `"${m.prefix}"`, 'AiPlayerbot.CoaStatusFile': '"Logs/bot-status.json"', 'AiPlayerbot.CommandServerPort': '0' };
  return out;
}

//By leewheel 20261115 【鲜活世界服（living）建国度时一次性写入的个性设置】
// 依据上游启动器 catalog：self-found-world 配方 + living 鲜活世界包 + livingOwn 的额外项，
// 全部展开成字面值写在本文件里（不新增数据文件依赖），保证本启动器单文件可跑。
// 与上游保持两处一致：
//  ① AiPlayerbot.CoaEconomy.AHBot.Enable 不写——本服核心仍带独立 mod-ah-bot-plus，
//     两套拍卖行同时开会在开服第一天互相顶货；老拍卖行由 imposed() 在 living 下强制关闭。
//  ② DungeonClear.SelfFound.* 四项（孤狼也能凑小副本队）写在 mod_dungeon_clear.conf。
// 这些值只在建国度时写一次进 settings.json；玩家之后在设置页怎么改都以玩家为准。
function livingOwn() {
  const P = 'AiPlayerbot.';
  const E = `${P}CoaEconomy.`;
  return {
    'playerbots.conf': {
      // 孤狼自给：自己打自己的，不靠交易行
      [`${P}CoaSelfFound`]: '1',
      [`${P}CoaSelfFoundMaxLevel`]: '59',
      [`${P}CoaSelfFoundBotsPercent`]: '20',
      [`${P}RandomBotXPRate`]: '2',
      // 新服开门：首杀公告、开局追赶、鲜活聊天、公会应答、新装需求改需求骰
      [`${P}CoaWorld.ServerFirst.Enable`]: '1',
      [`${P}CoaFreshStart.Enable`]: '1',
      [`${P}CoaFreshStart.CatchUp.Enable`]: '1',
      [`${P}CoaFreshStart.CatchUp.CountGameMasters`]: '1',
      [`${P}CoaLive.Chat.Enable`]: '1',
      [`${P}CoaWorld.Guilds.AnswerAsk`]: '1',
      [`${P}LootNeedRollLevel`]: '2',
      // 经济：四件套（过滤 / 买家 / 市价 / 稀有度）全开，新服金币稀缺
      [`${E}Filter.Enable`]: '1',
      [`${E}Buyer.Enable`]: '1',
      [`${E}Market.Enable`]: '1',
      [`${E}Rarity.Enable`]: '1',
      [`${E}LaunchCurve.Enable`]: '1',
      [`${E}LaunchCurve.LevelMargin`]: '5',
      [`${E}LaunchCurve.StartStockPercent`]: '15',
      [`${E}LaunchCurve.LaunchPremiumPercent`]: '0',
      [`${E}BotStartGoldPercent`]: '0',
      [`${E}BotLevelGold`]: '10:5000,15:10000,20:20000,25:30000,30:50000,35:70000,40:100000,45:120000,50:150000,55:200000,60:250000,65:300000,70:350000,75:400000,80:500000',
      [`${E}PriceScalePercent`]: '60',
      [`${E}Artisans.Enable`]: '1',
      [`${E}Artisans.Stock.Enable`]: '1',
      [`${E}Artisans.RecursiveCost.Enable`]: '1',
      [`${E}Artisans.LearnRareRecipes.Enable`]: '1',
      [`${E}Artisans.MaterialsOnDelivery`]: '1',
      [`${E}Artisans.Addon`]: '1',
      [`${E}CraftOrders.Enable`]: '1',
      [`${E}CraftOrders.AdvertiseMinutes`]: '8',
      [`${E}Materials.Enable`]: '1',
      [`${E}AuctionClock.Enable`]: '1',
      [`${E}RpgSell.Enable`]: '1',
      [`${E}BotAuctions.Enable`]: '1',
      [`${E}BotAuctions.RealHousePrices`]: '1',
      // 世界：入侵 / 资源争夺 / 副本模拟 / 恢复 / 旅行 / 野外 PvP / 刷怪密度 / 升级保护 / 首都突袭
      [`${P}CoaWorld.Invasions.Enable`]: '1',
      [`${P}CoaWorld.Invasions.Scourge.Enable`]: '1',
      [`${P}CoaWorld.Invasions.Legion.Enable`]: '1',
      [`${P}CoaWorld.Invasions.AhnQiraj.Enable`]: '1',
      [`${P}CoaWorld.Invasions.OneAtATime`]: '1',
      [`${P}CoaWorld.ResourceRush.Enable`]: '1',
      [`${P}CoaWorld.DungeonSim.Enable`]: '1',
      [`${P}CoaWorld.Recovery.Enable`]: '1',
      [`${P}CoaWorld.Travel.Enable`]: '1',
      [`${P}CoaWorld.Travel.Hearthstone`]: '1',
      [`${P}CoaWorld.WorldPvp.Enable`]: '1',
      [`${P}CoaWorld.WorldPvp.Skirmish.Enable`]: '1',
      [`${P}CoaWorld.WorldPvp.CapitalDefence.Enable`]: '1',
      [`${P}CoaWorld.Density.Enable`]: '1',
      [`${P}CoaWorld.Leveling.Enable`]: '1',
      [`${P}CoaWorld.Leveling.AreaGuard`]: '1',
      [`${P}CoaWorld.CapitalRaid.Enable`]: '1',
      [`${P}CoaWorld.SlowIdleTriggers`]: '1',
      [`${P}CoaWorld.BgSim.ReplaceAutoJoin`]: '0',
      [`${P}CoaWorld.BgSim.Shop`]: '1',
      [`${P}CoaWorld.BgSim.Announce`]: '1',
      // 公会：订单 / 装备 / 名录 / 活动 / 创建许可 / 会长在线
      [`${P}CoaWorld.Guilds.Enable`]: '1',
      [`${P}CoaWorld.Guilds.Help`]: '1',
      [`${P}CoaWorld.Guilds.Orders`]: '1',
      [`${P}CoaWorld.Guilds.Gear`]: '1',
      [`${P}CoaWorld.Guilds.GearAsk`]: '1',
      [`${P}CoaWorld.Guilds.Catalog`]: '1',
      [`${P}CoaWorld.Guilds.Activities`]: '1',
      [`${P}CoaWorld.Guilds.Charters`]: '1',
      [`${P}CoaWorld.Guilds.PlayerGuildOnline`]: '1',
      [`${P}CoaWorld.Guilds.Greetings`]: '1',
      [`${P}CoaWorld.Guilds.Addon`]: '1',
      [`${P}CoaWorld.Events.Addon`]: '1',
      // 战斗：呼吸守护 / 卡战斗清理 / 战斗清洗 / 首领与副本专项 / 装备评分 / 玩家指挥 / 拾取规则
      [`${P}CoaCombat.BreathGuard.Enable`]: '1',
      [`${P}CoaCombat.StuckCombat.Enable`]: '1',
      [`${P}CoaCombat.CombatPurge.Enable`]: '1',
      [`${P}CoaCombat.SunkenTemple.Enable`]: '1',
      [`${P}CoaCombat.MoltenCore.Enable`]: '1',
      [`${P}CoaCombat.BlackwingLair.Enable`]: '1',
      [`${P}CoaCombat.ZulGurub.Enable`]: '1',
      [`${P}CoaCombat.AhnQiraj.Enable`]: '1',
      [`${P}CoaCombat.PullGuardSight.Enable`]: '1',
      [`${P}CoaCombat.CallOfTheGrave.Enable`]: '1',
      [`${P}CoaCombat.PlayerLed.Enable`]: '1',
      [`${P}CoaCombat.GearScore.Enable`]: '1',
      [`${P}CoaCombat.LootNeedEpicOnly`]: '0',
      [`${P}CoaCombat.LootNeedMinUpgradePct`]: '10',
      // 鲜活（LIVE）与灵魂
      [`${P}CoaLive.Enable`]: '1',
      [`${P}CoaLive.Social.Enable`]: '1',
      [`${P}CoaLive.City.Enable`]: '1',
      [`${P}CoaLive.Immersion.Enable`]: '1',
      [`${P}CoaLive.Sheath.Enable`]: '1',
      [`${P}CoaLive.CleanWorld.Enable`]: '1',
      [`${P}CoaLive.NightBank.Enable`]: '1',
      [`${P}CoaLive.ChannelQuestions.Enable`]: '1',
      [`${P}CoaLive.Sessions.Enable`]: '0',
      [`${P}CoaLive.TradeMessagesPerMinute`]: '1',
      [`${P}CoaLive.MaintenanceSpread`]: '1',
      [`${P}CoaLive.NoAwayFlag`]: '1',
      [`${P}CoaSoul.Enable`]: '1',
      [`${P}CoaSoul.Addon`]: '1',
      // 杂项：机器人不显示“离开”标记、背包清理不重置、上下线不周期化
      [`${P}CoaBotSurname`]: '0',
      [`${P}CoaBotIdentify`]: '1',
      [`${P}RefreshClearsInventory`]: '0',
      [`${P}EnablePeriodicOnlineOffline`]: '0',
      [`${P}CoaAltBags.Enable`]: '1',
    },
    'mod_dungeon_clear.conf': {
      'DungeonClear.SelfFound.MaxGroups': '4',
      'DungeonClear.SelfFound.IntervalS': '90',
      'DungeonClear.SelfFound.LevelWindow': '2',
      'DungeonClear.SelfFound.RoleFallbackMaxLevel': '30',
    },
  };
}
//End By leewheel

// The repack's update tool refuses a mysql\data with databases it does not know (code 15): a realm is only offered when
// the installed CoA Bots tools list the realm databases, so a realm can never block an update of CoA.
function updaterKnows(root, key) {
  //By leewheel 2026-11-02 发布版没有 Python 更新工具：国度数据库由启动器自己建，直接算作支持
  if (serverLayout(root).kind === 'flat') return true;
  try { return fs.readFileSync(path.join(root, 'CoA-Bots', 'coa_common.py'), 'utf8').includes(`acore_characters_${key}`); } catch { return false; }
}

// The realms come with CoA Bots 2.6: before it the launcher shows nothing of them (the tab is hidden), so nobody gets
// the realm options on a server we have not validated for them.
const REALMS_FROM = [2, 6];
function botsVersion(root) {
  //By leewheel 2026-11-02 发布版：以 Settings/repack.json 里的 coreVersion 表示核心版本（缺省按已就绪处理）
  const layout = serverLayout(root);
  if (layout.kind === 'flat') {
    const settings = require('./layout.cjs').readJson(path.join(root, 'Settings', 'repack.json')) || {};
    return String(settings.coreVersion || '9.9');
  }
  try { return String(JSON.parse(fs.readFileSync(path.join(root, 'CoA-Bots', 'release.json'), 'utf8').replace(/^﻿/, '')).version || ''); } catch { return ''; }
}
function versionReady(version) {
  const [major, minor] = (/^(\d+)\.(\d+)/.exec(String(version)) || []).slice(1).map(Number);
  return Number.isFinite(major) && (major > REALMS_FROM[0] || (major === REALMS_FROM[0] && minor >= REALMS_FROM[1]));
}

async function status(root, { live: withLive = true } = {}) {
  const version = botsVersion(root);
  const supported = fs.existsSync(worldExe(root)) && versionReady(version);
  //By leewheel 20261208 bug_192 国度的运行状态要有内存占用：进程表（tasklist，4 秒缓存）本来就带回 memory，
  // 但 status() 以前从不返回它 —— 只有 live:stats 那条路径事后一个个补（每个国度一次 tasklist），
  // 于是首页那条信息条上鲜活世界的灯亮着、后面却没有内存数字，国度页也一样看不到。
  // 这里一次取全，status() 的所有调用方（首页、国度页、控制台）都直接拿得到；不再需要事后补。
  // 没装世界服时不必去查进程表（absent 的国度没有内存可显示）。
  const procs = supported ? await worldProcesses() : [];
  //End By leewheel
  const list = [];
  for (const [key, m] of Object.entries(MODES)) {
    const saved = await realmFile(root, key);
    const created = !!saved && fs.existsSync(path.join(dirOf(root, key), 'configs', 'worldserver.conf'));
    if (!created) { list.push({ key, id: m.id, name: m.name, state: 'absent', autostart: false, ready: updaterKnows(root, key) }); continue; }
    const p = await ports(root, key);
    //By leewheel 2026年11月8日 端口开着 ≠ 这个国度在跑：监听者必须是本整合包的世界服进程。
    // 别人的整合包占着同一个端口时，这里只报「端口被其他程序占用」，不显示运行中、也不发 RA 命令。
    const minePid = await ownWorldPid(root, p.worldPort);
    const open = !!minePid;
    const pid = minePid || (await processOf(root, key));
    const stranger = open || pid ? null : await portStranger(root, p.worldPort);
    //End By leewheel
    const own = await ownSettings(root, key);
    const changed = Object.values(own).reduce((sum, keys) => sum + Object.keys(keys).length, 0);
    let bots = Number(own['playerbots.conf']?.[BOT_COUNT[1]]);
    if (!Number.isFinite(bots)) bots = Number(confValue(await fsp.readFile(path.join(BOTS_CONFIGS(root), 'modules', 'playerbots.conf'), 'utf8').catch(() => ''), BOT_COUNT[1])) || null;
    let info = null;
    if (open && withLive && !live.raBusy(root, p.raPort)) info = await live.raCommand(root, 'server info', 6000, p.raPort).then(live.parseInfo).catch(() => null);
    const queued = !open && !pid && !saved.disabled && queue.waiting.includes(key);
    list.push({
      key, id: saved.id, name: saved.name || m.name,
      // A world being stopped still has its process (its port may already be closed): it is « stopping », not « starting ».
      state: stopping.has(key) && (open || pid) ? 'stopping' : open ? 'running' : pid ? 'starting' : saved.disabled ? 'disabled' : stranger ? 'foreign' : queued ? 'queued' : 'stopped',
      //By leewheel 2026年11月8日 端口被别人的程序占着时，把占用者告诉界面（别让玩家以为是自己这个国度在跑）
      other: stranger?.file || '', strangerPid: stranger?.pid || 0,
      //End By leewheel
      after: queued ? queue.current : '', skipped: !open && !pid ? skipped.get(key) || null : null,
      firstStart: !saved.startedOnce, worldPort: p.worldPort, raPort: p.raPort, bots, online: open ? botsOnline(root, key) : null,
      changed, autostart: saved.autostart === true, players: info?.players ?? null, characters: info?.characters ?? null, uptime: info?.uptime || '',
      tick: info?.tick ?? null, tickMean: info?.tickMean ?? null, pid: pid || null,
      //By leewheel 20261208 bug_192 这个国度自己那份世界服的工作集（加载中也有：端口还没开、进程已经在吃内存了）。
      // 没在跑就是 0，界面据此不显示，免得一排 0 MB 反而看不懂。
      memory: pid ? (procs.find(row => row.pid === Number(pid))?.memory || 0) : 0,
      //End By leewheel
    });
  }
  // Realms made before (a beta) stay reachable even on an older CoA Bots, to stop or remove them.
  return { supported, available: supported || list.some(realm => realm.state !== 'absent'), version, realms: list };
}

// ---------------------------------------------------------------- configs
// The bot server's configs written again from the repack's templates and Settings/repack.json (what CoA Bots does
// at each start of the CoA realm), so a realm never copies ports or paths older than the server's.
const REFRESH = "import importlib.util, sys\ns = importlib.util.spec_from_file_location('coa_bots', sys.argv[1])\nm = importlib.util.module_from_spec(s)\ns.loader.exec_module(m)\nm.bots_configuration(m.manage.settings(0))\n";
function refreshBotConfigs(root) {
  const python = path.join(root, 'Runtime', 'python', 'python.exe');
  const script = path.join(root, 'CoA-Bots', 'coa_bots.py');
  if (!fs.existsSync(python) || !fs.existsSync(script)) return Promise.resolve(false);
  return new Promise(resolve => execFile(python, ['-B', '-X', 'utf8', '-c', REFRESH, script], { cwd: path.join(root, 'CoA-Bots'), windowsHide: true, timeout: 120000 }, error => resolve(!error)));
}

// configs\ of the realm = layer 1 (copy), then 2 (its own values), then 3 (imposed), written before every start.
async function writeConfigs(root, key, saved) {
  const dir = dirOf(root, key);
  const target = path.join(dir, 'configs');
  await fsp.rm(target, { recursive: true, force: true });
  //By leewheel 2026-11-03 主服正在启动/收尾时会写 Server\configs，这时复制源可能被占用（EBUSY/EPERM），
  // 原来一次失败就把整个国度启动打断（界面只看到"没起来"）。这里重试 6 次、每次等 1.5 秒。
  for (let attempt = 1; ; attempt++) {
    try { await fsp.cp(BOTS_CONFIGS(root), target, { recursive: true }); break; }
    catch (error) {
      if (attempt >= 6) throw new Error(`复制主服配置到 ${key} 失败（${error.code || error.message}）：主服可能正在启动，稍后再试。`);
      await new Promise(resolve => setTimeout(resolve, 1500));
    }
  }
  const edits = new Map();
  const add = (fileId, keys) => edits.set(fileId, { ...edits.get(fileId), ...keys });
  for (const [fileId, keys] of Object.entries(await ownSettings(root, key))) add(fileId, keys);
  for (const [fileId, keys] of Object.entries(imposed(key, saved))) add(fileId, keys);
  const ws = await fsp.readFile(path.join(target, 'worldserver.conf'), 'utf8');
  const chars = confValue(ws, 'CharacterDatabaseInfo') || '';
  if (chars.split(';').length < 5) throw new Error('CharacterDatabaseInfo cannot be read in worldserver.conf.');
  const prefix = chars.split(';').slice(0, 4).join(';');
  //By leewheel 2026年11月4日 国度世界服以 cwd = Royaumes\<key> 启动，conf 里的路径必须相对该目录，
  // 绝不写绝对路径（否则玩家换盘/换目录就崩，也违背 server-config 的"含根路径即跳过"防护）。
  // 日志目录就在国度自己的 Logs\，数据目录是共享的 Server\ClientData（从 Royaumes\<key> 上两级）。
  const toRel = value => path.relative(dir, value).replace(/\\/g, '/');
  add('worldserver.conf', { CharacterDatabaseInfo: `"${prefix};acore_characters_${key}"`, LogsDir: `"${toRel(path.join(dir, 'Logs'))}"` });
  const layout = serverLayout(root);
  if (layout.kind === 'flat') add('worldserver.conf', { DataDir: `"${toRel(path.join(root, ...String(layout.data).split('/')))}"` });
  add('playerbots.conf', { PlayerbotsDatabaseInfo: `"${prefix};acore_playerbots_${key}"` });
  for (const [fileId, keys] of edits) {
    if (!FILE_ID.test(fileId)) continue;
    const file = path.join(target, relOf(fileId));
    let text = await fsp.readFile(file, 'utf8').catch(() => null);
    if (text === null) text = await fsp.readFile(`${file}.dist`, 'utf8').catch(() => null);
    // A module without its .conf runs with its defaults (Manastorm: on): the realm's keys are written in a new one.
    if (text === null) { await fsp.mkdir(path.dirname(file), { recursive: true }); text = ''; }
    for (const [k, v] of Object.entries(keys)) if (CONF_KEY.test(k)) text = setKey(text, k, v);
    await fsp.writeFile(file, text);
  }
}

// ---------------------------------------------------------------- settings page
// The CoA settings (overview of the Server settings page) seen from a realm: each value is inherited from CoA, the
// realm's own, or imposed by its mode.
async function settingsOf(root, key, overview) {
  const saved = await realmFile(root, key);
  if (!saved) throw new Error('Create the realm first.');
  const own = await ownSettings(root, key);
  const lock = imposed(key, saved);
  const unquote = (setting, value) => (setting.kind === 'quoted' ? String(value).replace(/^"|"$/g, '') : String(value));
  const settings = overview.settings.map(setting => {
    const locked = lock[setting.file]?.[setting.key];
    const mine = own[setting.file]?.[setting.key];
    if (locked !== undefined) return { ...setting, coaValue: setting.value, value: unquote(setting, locked), origin: 'mode' };
    if (mine !== undefined) return { ...setting, coaValue: setting.value, value: unquote(setting, mine), origin: 'own' };
    return { ...setting, coaValue: setting.value, origin: 'coa' };
  });
  return { ...overview, settings, realm: { key, id: saved.id, name: saved.name } };
}

// changes: [{ file, key, value }] or { file, key, reset: true } to follow CoA again. Saved only if all are valid.
async function saveSettings(root, key, changes) {
  const saved = await realmFile(root, key);
  if (!saved) throw new Error('Create the realm first.');
  if (!Array.isArray(changes) || !changes.length || changes.length > 200) throw new Error('Nothing to save.');
  const own = await ownSettings(root, key);
  const lock = imposed(key, saved);
  const errors = {};
  for (const change of changes) {
    if (lock[change?.file]?.[change?.key] !== undefined) { errors[change.key] = 'Set by the game mode of this realm.'; continue; }
    const setting = CATALOG.settings.find(item => item.file === change?.file && item.key === change?.key);
    if (!setting) { errors[change?.key || '?'] = 'Unknown setting.'; continue; }
    if (change.reset) { if (own[setting.file]) delete own[setting.file][setting.key]; continue; }
    const text = String(change.value ?? '').trim();
    const problem = validate(setting.kind || 'text', text, setting.choices);
    if (problem) { errors[setting.key] = problem; continue; }
    own[setting.file] = { ...own[setting.file], [setting.key]: setting.kind === 'quoted' ? `"${text}"` : text };
  }
  if (Object.keys(errors).length) throw Object.assign(new Error(`Some values were refused: ${Object.entries(errors).map(([k, m]) => `${k}: ${m}`).join(' ')}`), { fields: errors });
  await writeOwn(root, key, own);
  return { written: [saved.name], backup: null };
}

// ---------------------------------------------------------------- modules of a realm
// A module of a realm is one or two keys of a module .conf, in the same three layers as the settings: as CoA (no own
// value), on or off for this realm (its own values), or set by the realm (imposed). Only the modules the CoA bot server
// has (its .conf or .conf.dist) are shown.
const isOn = value => /^(1|true)$/i.test(String(value ?? '').replace(/"/g, '').trim());
const ahSettings = require('./ahbot-settings.cjs');
const MODULE_KEYS = {
  bots: { file: 'playerbots.conf', key: 'AiPlayerbot.Enabled', on: { 'AiPlayerbot.Enabled': '1' }, off: { 'AiPlayerbot.Enabled': '0' } },
  ahbot: { file: 'mod_ahbot.conf', key: 'AuctionHouseBot.Enable', on: { 'AuctionHouseBot.Enable': 'true' }, off: { 'AuctionHouseBot.Enable': 'false' } },
  manastorm: { file: 'manastorm-endless.conf', key: 'Manastorm.Enable', on: { 'Manastorm.Enable': '1', 'Manastorm.ClientMode': '2' }, off: { 'Manastorm.Enable': '0' } },
  rotation: { file: 'coa.conf', key: 'CoA.RotationAssist.Enable', on: { 'CoA.RotationAssist.Enable': '1' }, off: { 'CoA.RotationAssist.Enable': '0' } },
  multirace: { file: 'coa_custom_races.conf', key: 'CoACustomRaces.Enable', on: { 'CoACustomRaces.Enable': '1' }, off: { 'CoACustomRaces.Enable': '0', 'CoACustomRaces.BotsEnable': '0' } },
};

async function coaModuleText(root, fileId) {
  const file = path.join(BOTS_CONFIGS(root), relOf(fileId));
  return (await fsp.readFile(file, 'utf8').catch(() => null)) ?? fsp.readFile(`${file}.dist`, 'utf8').catch(() => null);
}

async function modulesOf(root, key) {
  const saved = await realmFile(root, key);
  if (!saved) throw new Error('Create the realm first.');
  const own = await ownSettings(root, key);
  const lock = imposed(key, saved);
  const list = [];
  for (const [id, module] of Object.entries(MODULE_KEYS)) {
    const text = await coaModuleText(root, module.file);
    if (text === null) continue;
    const coaOn = isOn(confValue(text, module.key));
    const locked = lock[module.file]?.[module.key];
    const mine = own[module.file]?.[module.key];
    if (locked !== undefined) list.push({ id, origin: 'mode', on: isOn(locked), coaOn });
    else if (mine !== undefined) list.push({ id, origin: 'own', on: isOn(mine), coaOn });
    else list.push({ id, origin: 'coa', on: coaOn, coaOn });
  }
  return list;
}

// state: 'on', 'off', or 'coa' (follow Conquest of Azeroth again). The realm must be stopped: modules are read at start.
async function setModule(root, key, id, state) {
  const module = MODULE_KEYS[id];
  if (!module || !['on', 'off', 'coa'].includes(state)) throw new Error('Unknown module.');
  const saved = await realmFile(root, key);
  if (!saved) throw new Error('Create the realm first.');
  if (imposed(key, saved)[module.file]?.[module.key] !== undefined) throw new Error('Set by the game mode of this realm.');
  if (await ownWorldPid(root, saved.worldPort) || await processOf(root, key)) throw new Error('Stop this realm first: its modules are read when it starts.');
  const own = await ownSettings(root, key);
  const keys = { ...module.on, ...module.off };
  own[module.file] = { ...own[module.file] };
  for (const name of Object.keys(keys)) delete own[module.file][name];
  if (state !== 'coa') Object.assign(own[module.file], module[state]);
  await writeOwn(root, key, own);
  return modulesOf(root, key);
}

// The auction house settings of a realm: CoA's, with what this realm changed for itself on top.
async function ahbotSettingsOf(root, key, { instantKnown = false } = {}) {
  if (!(await realmFile(root, key))) throw new Error('Create the realm first.');
  const coaText = (await coaModuleText(root, 'mod_ahbot.conf')) || '';
  const own = (await ownSettings(root, key))['mod_ahbot.conf'] || {};
  const get = name => own[name] ?? confValue(coaText, name);
  return { values: ahSettings.read(get), coa: ahSettings.read(coaText), own: Object.keys(own).some(name => ahSettings.ALL_KEYS.includes(name)), instantKnown };
}
// Writes only the values that differ from CoA (the rest follows CoA); a running realm gets its files at once.
async function setAhbotSettingsOf(root, key, values, { instantKnown = false } = {}) {
  const saved = await realmFile(root, key);
  if (!saved) throw new Error('Create the realm first.');
  const coaText = (await coaModuleText(root, 'mod_ahbot.conf')) || '';
  const own = await ownSettings(root, key);
  const mine = { ...own['mod_ahbot.conf'] };
  for (const name of ahSettings.ALL_KEYS) delete mine[name];
  for (const [name, value] of Object.entries(ahSettings.keys(values, { instantKnown }))) if (String(confValue(coaText, name) ?? '') !== value) mine[name] = value;
  own['mod_ahbot.conf'] = mine;
  await writeOwn(root, key, own);
  const running = !!(await ownWorldPid(root, saved.worldPort));
  if (running) await writeConfigs(root, key, saved);
  return { running, raPort: saved.raPort };
}

// Whether "Start all" starts the CoA world too (Royaumes\coa.json). Off only counts when a realm starts with the
// server: a server never starts with nothing.
async function coaAutostart(root) {
  const value = await readJson(path.join(root, 'Royaumes', 'coa.json'));
  return value?.autostart !== false;
}
async function setCoaAutostart(root, on) {
  await fsp.mkdir(path.join(root, 'Royaumes'), { recursive: true });
  await fsp.writeFile(path.join(root, 'Royaumes', 'coa.json'), JSON.stringify({ autostart: on === true }, null, 2));
}
async function skipCoaAtStart(root) {
  if (await coaAutostart(root)) return false;
  for (const key of Object.keys(MODES)) { const saved = await realmFile(root, key); if (saved?.autostart && !saved.disabled) return true; }
  return false;
}

// ---------------------------------------------------------------- create
// MySQL must run. Never touches a database that already exists (a realm removed by hand and created again keeps
// its characters).
//By leewheel 20261115 living（Malfurion）默认 1000 个机器人，且允许玩家给这个国度起自己的名字
async function create(root, key, { bots = key === 'living' ? LIVING_BOTS : DEFAULT_BOTS, notify = () => {}, name } = {}) {
  const m = mode(key);
  // 鲜活世界服取玩家给的名字（字母、数字、空格、' 与 -）；不合法就用默认名
  const realmName = key === 'living' && typeof name === 'string' && /^[\p{L}\p{N} '-]{2,32}$/u.test(name.trim()) ? name.trim() : m.name;
  if (!fs.existsSync(worldExe(root))) throw new Error('The realms need CoA Bots installed in this server.');
  if (!versionReady(botsVersion(root)) || !updaterKnows(root, key)) throw new Error('This realm needs a newer CoA Bots: its update tool must know the realm databases.');
  await refreshBotConfigs(root);
  const dir = dirOf(root, key);
  await fsp.mkdir(path.join(dir, 'Logs'), { recursive: true });
  const p = await ports(root, key);
  //By leewheel 2026年11月8日 端口被占也要分清：是自己的世界服（同一个国度）就不算被占。
  for (const port of [p.worldPort, p.raPort]) {
    if (!(await portOpen(port))) continue;
    if (port === p.worldPort && (await ownWorldPid(root, port) || await processOf(root, key))) continue;
    const stranger = port === p.worldPort ? await portStranger(root, port) : null;
    throw new Error(`Port ${port} is already used by another program${stranger?.file ? ` (${stranger.file})` : ''}. Stop it first.`);
  }
  //End By leewheel

  // The realm id: the usual one, unless another realm of this server already has it.
  const rows = (await sql(root, 'SELECT id, name FROM acore_auth.realmlist')).split(/\r?\n/).filter(Boolean).map(line => line.split('\t'));
  let id = m.id;
  //By leewheel 20261115 用国度自己的名字（living 可由玩家命名）比对已有 realmlist，避免重名重复建
  const same = rows.find(([, listed]) => listed === realmName);
  if (same) id = Number(same[0]);
  else if (rows.some(([rid]) => Number(rid) === id)) id = Math.max(...rows.map(([rid]) => Number(rid))) + 1;

  const chars = `acore_characters_${key}`;
  const botsDb = `acore_playerbots_${key}`;
  //By leewheel 2026-11-03 修：库存在但一张表都没有 = 上次建到一半（比如被表锁卡住、程序被关掉）。
  // 以前这里只看"库是否存在"，于是半成品库会被当成建好了直接跳过，国度起来永远是空库。
  const tableCount = async name => Number(await sql(root, `SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '${name}'`).catch(() => '0')) || 0;
  if (await hasDatabase(root, chars) && await tableCount(chars) === 0) {
    notify(`清理没建完的 ${chars}，重新来一次…`);
    await sql(root, `DROP DATABASE ${chars}`);
  }
  if (await hasDatabase(root, botsDb) && await tableCount(botsDb) === 0) {
    notify(`清理没建完的 ${botsDb}，重新来一次…`);
    await sql(root, `DROP DATABASE ${botsDb}`);
  }
  if (!(await hasDatabase(root, chars))) {
    notify(`Creating ${chars}…`);
    await sql(root, `CREATE DATABASE ${chars} DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci`);
    await copyDump(root, ['--no-data', '--skip-triggers', 'acore_characters'], chars);
    const present = new Set((await sql(root, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'acore_characters'")).split(/\r?\n/));
    const seed = SEED_TABLES.filter(table => present.has(table));
    if (seed.length) await copyDump(root, ['--no-create-info', 'acore_characters', ...seed], chars);
    const built = await tableCount(chars);
    if (!built) throw new Error(`国度角色库 ${chars} 没建出任何表（请检查 MySQL 是否正常、是否有别的程序锁着 acore_characters）。`);
    notify(`${chars}：${built} 张表`);
  }
  if (!(await hasDatabase(root, botsDb))) {
    notify(`Creating ${botsDb}…`);
    await sql(root, `CREATE DATABASE ${botsDb} DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci`);
    await copyDump(root, ['acore_playerbots'], botsDb);
    // The bot state of the CoA realm is not this realm's: its bots are made again with their own prefix.
    const present = new Set((await sql(root, `SELECT table_name FROM information_schema.tables WHERE table_schema = '${botsDb}'`)).split(/\r?\n/));
    for (const table of ['playerbots_random_bots', 'playerbots_coa_brain_usage', 'playerbots_account_type']) if (present.has(table)) await sql(root, `TRUNCATE ${botsDb}.${table}`);
  }
  // The worldserver logs in as the user of its DatabaseInfo, which only has rights on the repack's own databases.
  const ws = await fsp.readFile(path.join(BOTS_CONFIGS(root), 'worldserver.conf'), 'utf8');
  const user = ((confValue(ws, 'CharacterDatabaseInfo') || '').split(';')[2] || 'acore').replace(/'/g, '');
  const hosts = (await sql(root, `SELECT host FROM mysql.user WHERE user = '${user}'`)).split(/\r?\n/).filter(Boolean);
  for (const host of hosts) for (const db of [chars, botsDb]) await sql(root, `GRANT ALL PRIVILEGES ON ${db}.* TO '${user}'@'${host.replace(/'/g, '')}'`);
  await listRealm(root, { id, name: realmName, worldPort: p.worldPort });

  const saved = { key, id, name: realmName, worldPort: p.worldPort, raPort: p.raPort, autostart: true, created: new Date().toISOString() };
  await fsp.writeFile(path.join(dir, 'realm.json'), JSON.stringify(saved, null, 2));
  // A new realm starts with fewer bots than most CoA realms: one more world costs memory.
  const own = await ownSettings(root, key);
  let changed = false;
  if (!own['playerbots.conf']?.[BOT_COUNT[1]]) {
    const count = String(Math.max(0, Math.min(2000, m.bots ?? (Number(bots) || DEFAULT_BOTS))));
    own['playerbots.conf'] = { ...own['playerbots.conf'], [BOT_COUNT[0]]: count, [BOT_COUNT[1]]: count };
    changed = true;
  }
  //By leewheel 20261115 鲜活世界服：建国度时一次性写入它的固有设置；
  // 玩家已改过的键优先（后面 own[fileId] 覆盖 defaults），之后在设置页怎么改都以玩家为准。
  if (key === 'living') {
    for (const [fileId, keys] of Object.entries(livingOwn())) own[fileId] = { ...keys, ...own[fileId] };
    changed = true;
  }
  //End By leewheel
  if (changed) await writeOwn(root, key, own);
  await writeConfigs(root, key, saved);
  return saved;
}

// Its line of the realm list, made from the CoA one (address, flags, build).
function listRealm(root, { id, name, worldPort }) {
  return sql(root, `REPLACE INTO acore_auth.realmlist (id,name,address,localAddress,localSubnetMask,port,icon,flag,timezone,allowedSecurityLevel,population,gamebuild) SELECT ${Number(id)},'${String(name).replace(/'/g, '')}',address,localAddress,localSubnetMask,${Number(worldPort)},icon,flag,timezone,allowedSecurityLevel,0,gamebuild FROM acore_auth.realmlist WHERE id=1`);
}

// The name of a realm in the game's realm list (its card): kept in realm.json, written to the list now when MySQL
// runs, otherwise at its next start.
async function setRealmName(root, key, name) {
  const file = path.join(dirOf(root, key), 'realm.json');
  const saved = await readJson(file);
  if (!saved || !name) return;
  if (saved.name !== name) { saved.name = name; await fsp.writeFile(file, JSON.stringify(saved, null, 2)); }
  await sql(root, `UPDATE acore_auth.realmlist SET name = '${String(name).replace(/'/g, '')}' WHERE id = ${Number(saved.id)}`).catch(() => {});
}

// Off: stopped and out of the realm list, everything else kept (characters, bots, settings). On: back as it was.
async function setDisabled(root, key, off) {
  mode(key);
  const file = path.join(dirOf(root, key), 'realm.json');
  const saved = await readJson(file);
  if (!saved) throw new Error('Create the realm first.');
  if (off) {
    await stop(root, key);
    if (await processOf(root, key)) throw new Error('The world of this realm is still running.');
    if (Number(saved.id) !== 1) await sql(root, `DELETE FROM acore_auth.realmlist WHERE id = ${Number(saved.id)}`);
  } else await listRealm(root, saved);
  saved.disabled = off === true;
  await fsp.writeFile(file, JSON.stringify(saved, null, 2));
  return saved;
}

// ---------------------------------------------------------------- start / stop
// The bot tables CoA Bots ships (CoA-Bots/Database/playerbots/custom: rotations, Reborn builds and mystic enchants):
// a CoA Bots update imports them into acore_playerbots only, so a realm made before it misses a new table (the
// Reborn mystic enchants of 2.7: its world stops at start) or keeps old rows. Before a realm starts, each of these
// tables that is missing or differs from acore_playerbots is copied over from it (structure and rows).
const KEEP_ROWS = new Set(['playerbots_custom_strategy']);
function shippedTables(root) {
  const dir = path.join(root, 'CoA-Bots', 'Database', 'playerbots', 'custom');
  const names = new Set();
  for (const file of fs.existsSync(dir) ? fs.readdirSync(dir).filter(name => name.endsWith('.sql')) : []) {
    const text = fs.readFileSync(path.join(dir, file), 'utf8');
    for (const m of text.matchAll(/\b(?:CREATE\s+TABLE(?:\s+IF\s+NOT\s+EXISTS)?|INSERT(?:\s+IGNORE)?\s+INTO|REPLACE\s+INTO|UPDATE|DELETE\s+FROM)\s+`?([A-Za-z_][\w]*)`?/gi)) {
      const table = m[1].toLowerCase();
      if (table.startsWith('playerbots_') && !/_bak_/.test(table)) names.add(table);
    }
  }
  return [...names];
}
async function syncShippedTables(root, key) {
  const botsDb = `acore_playerbots_${key}`;
  const wanted = shippedTables(root);
  if (!wanted.length) return [];
  const list = names => names.map(name => `'${name}'`).join(',');
  const inCoa = new Set((await sql(root, `SELECT table_name FROM information_schema.tables WHERE table_schema = 'acore_playerbots' AND table_name IN (${list(wanted)})`)).split(/\r?\n/).filter(Boolean));
  const tables = wanted.filter(name => inCoa.has(name));
  if (!tables.length) return [];
  const sums = async db => new Map((await sql(root, `CHECKSUM TABLE ${tables.map(name => `${db}.${name}`).join(', ')}`).catch(() => '')).split(/\r?\n/).filter(Boolean).map(line => line.split('\t')).map(([name, sum]) => [name.split('.').pop(), sum]));
  const theirs = await sums('acore_playerbots');
  const mine = await sums(botsDb);
  // The strategies a player made with `cs` live in playerbots_custom_strategy, per realm: that table is only made when
  // it is missing, never copied over; the data tables (Reborn builds, mystic enchants) follow acore_playerbots.
  const missing = name => !mine.get(name) || mine.get(name) === 'NULL';
  const stale = tables.filter(name => missing(name) || (!KEEP_ROWS.has(name) && mine.get(name) !== theirs.get(name)));
  if (stale.length) await copyDump(root, ['--skip-triggers', 'acore_playerbots', ...stale], botsDb);
  // The factory rotations (owner 0) of that kept table still follow CoA: every rotation fix of an update only lands in
  // acore_playerbots. The players' own strategies (owner <> 0) stay; new rows get new ids (no clash with theirs).
  const kept = tables.filter(name => KEEP_ROWS.has(name) && !stale.includes(name));
  for (const name of kept) {
    const print = db => sql(root, `SELECT COUNT(*), COALESCE(BIT_XOR(CRC32(CONCAT_WS('|', name, idx, action_line))), 0) FROM ${db}.${name} WHERE owner = 0`).catch(() => '');
    if (await print('acore_playerbots') === await print(botsDb)) continue;
    await sql(root, `START TRANSACTION; DELETE FROM ${botsDb}.${name} WHERE owner = 0; INSERT INTO ${botsDb}.${name} (name, idx, owner, action_line) SELECT name, idx, owner, action_line FROM acore_playerbots.${name} WHERE owner = 0; COMMIT`);
    stale.push(`${name} (factory rows)`);
  }
  return stale;
}

//By leewheel 2026-11-03 国度启停日志：写 Server\logs\realm-control.log，记录谁在什么时候启停了哪个国度。
// 起因：老大启动第二个国度时第一个被停了（日志里是 RA 优雅停机），必须能查出是谁发的停机。
function controlLog(root, action, key, extra = '') {
  try {
    const line = `${new Date().toISOString()} ${action} ${key}${extra ? ' ' + extra : ''}\n`;
    fs.appendFileSync(path.join(root, 'logs', 'realm-control.log'), line);
  } catch {}
}
function caller() {
  const stack = String(new Error().stack || '').split('\n').slice(3, 6).map(line => line.trim().replace(/^at\s+/, '').replace(/\(.*[\\/]([^\\/]+:\d+:\d+)\)$/, '($1)')).join(' <- ');
  return stack.slice(0, 300);
}

async function start(root, key, { timeout = 1200 } = {}) {
  controlLog(root, 'START', key, `by ${caller()}`);
  const saved = await realmFile(root, key);
  if (!saved) throw new Error('Create the realm first.');
  if (saved.disabled) throw new Error('This realm is switched off: switch it on first.');
  //By leewheel 2026年11月8日 端口开着先分清是谁：本国度的世界服 → 已在跑，直接返回；
  // 别人的程序占着 → 明确报错（原来这里直接 return，玩家点了“启动”像没反应）。
  if (await portOpen(saved.worldPort)) {
    //By leewheel 20261118 bug137：起手也强制刷新 netstat，别拿状态轮询留下的旧缓存误报“已被占用”
    if (await ownWorldPid(root, saved.worldPort, true)) return;
    if (await processOf(root, key)) throw new Error(`${saved.name} is still starting or stopping.`);
    const stranger = await portStranger(root, saved.worldPort, true);
    throw new Error(`Port ${saved.worldPort} is already used by another program${stranger?.file ? ` (${stranger.file})` : ''}. Stop it first.`);
  }
  //End By leewheel
  if (await processOf(root, key)) throw new Error(`${saved.name} is still starting or stopping.`);
  if (await portOpen(saved.raPort)) throw new Error(`Port ${saved.raPort} is already used by another program.`);
  if (await anotherStarting(root, key)) throw new Error('Another realm is starting: wait until it runs (two worlds must never apply their updates at the same time).');
  await refreshBotConfigs(root);
  await syncShippedTables(root, key);
  await writeConfigs(root, key, saved);
  // The realmlist follows the port (the address follows the CoA realm, set by the network choice).
  await sql(root, `UPDATE acore_auth.realmlist r JOIN acore_auth.realmlist c ON c.id = 1 SET r.name = '${String(saved.name || MODES[key].name).replace(/'/g, '')}', r.port = ${saved.worldPort}, r.address = c.address, r.localAddress = c.localAddress WHERE r.id = ${saved.id}`).catch(() => {});
  const child = launch(root, key, 'started by the launcher');
  const deadline = Date.now() + timeout * 1000;
  //By leewheel 20261212 国度也要等「世界初始化完成」才算启动成功：端口开了只是网络层起来了，
  // 数据库/地图/机器人还在加载。主服那边同样改成认这行（见 server-control.cjs 的 WORLD_READY）。
  const consoleLog = path.join(dirOf(root, key), 'Logs', 'world-console.log');
  let portAt = 0;
  skipped.delete(key);
  //By leewheel 20261118 bug137：判定的两次机会。跟随服务器启动时主服 worldserver 正在加载，
  // netstat/进程表都是滞后的，一次判定失败就 kill 会误杀自己的实例（老大实弹：Reborn 跟随启动报 8285 被抢占，
  // 单独点却能起）。现在连续两次（间隔 2 秒）都确认不了自己，才认定为被别的程序抢占。
  let strangerTries = 0;
  while (Date.now() < deadline) {
    if (await portOpen(saved.worldPort)) {
      //By leewheel 2026年11月8日 端口开了还要核对监听者是不是我们刚拉起的那个世界服：
      // 别人的程序抢在中间占了端口，不能当成“起好了”。查询本身失败（一个 worldserver 都查不到）时
      // 退回“端口开了 + 子进程还活着”，免得 PowerShell 抽风把我们自己的实例判成没起来。
      //By leewheel 20261118 bug137：判定用的 netstat 必须强制刷新（不吃 3 秒缓存），并加一条硬证据：
      // 端口监听者就是这个 child 的 pid → 一定是自己的实例。
      const procs = await worldProcesses();
      const ownerPid = (await listenOwners(true)).get(Number(saved.worldPort)) || 0;
      const mine = ownerPid === child.pid
        || (procs.length ? !!(await ownWorldPid(root, saved.worldPort, true)) : pidAlive(child.pid));
      if (mine) {
        //By leewheel 20261212 确认是自己的进程之后，还要等它把「World Initialized」打完。
        // 以前这里直接 markStarted 返回，跟随启动时登录服就在国度还在加载时起来了。
        // 认不到那一行（换了核心文案）时最多再等 5 分钟，然后按旧行为放行 —— 不能把已经能玩的国度判成失败。
        if (!portAt) portAt = Date.now();
        if (consoleShowsReady(consoleLog) || Date.now() - portAt >= WORLD_READY_GRACE) { await markStarted(root, key); return; }
        await new Promise(resolve => setTimeout(resolve, 1000));
        continue;
      }
      if (++strangerTries < 2) { await new Promise(resolve => setTimeout(resolve, 2000)); continue; }
      try { child.kill(); } catch {}
      throw new Error(`Port ${saved.worldPort} was taken by another program while starting. Stop it and start again.`);
    }
    //End By leewheel
    if (!pidAlive(child.pid)) throw new Error(`${saved.name} stopped while starting. Look at Royaumes\\${key}\\Logs.`);
    await new Promise(resolve => setTimeout(resolve, 2000));
  }
  throw new Error(`${saved.name} did not open port ${saved.worldPort} in time.`);
}

//By leewheel 20261212 国度的世界服日志（Royaumes\<key>\Logs\world-console.log，每次启动前换成新文件）
// 里有没有「初始化完成」那一行。只读末尾 512 KB，理由同 server-control 里那份实现。
function consoleShowsReady(file) {
  try {
    const stat = fs.statSync(file);
    if (!stat.size) return false;
    const from = Math.max(0, stat.size - 512 * 1024);
    const fd = fs.openSync(file, 'r');
    try {
      const buffer = Buffer.alloc(stat.size - from);
      fs.readSync(fd, buffer, 0, buffer.length, from);
      return WORLD_READY.test(buffer.toString('utf8'));
    } finally { fs.closeSync(fd); }
  } catch { return false; }
}

function launch(root, key, why, env) {
  const dir = dirOf(root, key);
  fs.mkdirSync(path.join(dir, 'Logs'), { recursive: true });
  //By leewheel 2026年11月4日 国度控制台日志同样只保留“上一次启动的一份”：world-console.log → world-console.log.1，
  // 同名覆盖，不生成带日期的副本；当前日志从空白开始。
  const consoleLog = path.join(dir, 'Logs', 'world-console.log');
  try { if (fs.existsSync(consoleLog) && fs.statSync(consoleLog).size > 0) fs.renameSync(consoleLog, `${consoleLog}.1`); } catch {}
  const log = fs.openSync(consoleLog, 'w');
  fs.writeSync(log, `\n==== ${new Date().toISOString()} ${why} ====\n`);
  //By leewheel 2026-11-03 关键修复：stdin 必须给 pipe。原来用 'ignore'（等于立刻 EOF），世界服的控制台线程
  // 读到 EOF 就认为"控制台断开"，加载完（约 40～60 秒）后打印 "Halting process..." 自己退出 ——
  // 这就是"国度启动一下又停"的真正原因，跟启动器、内存、端口都无关。主服一直正常，就因为它的 stdin 是管道。
  const child = spawn(worldExe(root), ['-c', 'configs\\worldserver.conf'], { cwd: dir, windowsHide: true, detached: !env, stdio: ['pipe', log, log], env: env ? { ...process.env, ...env } : process.env });
  fs.closeSync(log);
  if (child.stdin) {
    child.stdin.on('error', () => {});
    // 写一行空命令不算停机（控制台会忽略空行），却能让 stdin 保持打开状态
    try { child.stdin.write('\r\n'); } catch {}
  }
  fs.writeFileSync(path.join(dir, '.state.json'), JSON.stringify({ pid: child.pid, exe: worldExe(root), started: new Date().toISOString() }));
  if (!env) child.unref();
  return child;
}

// A realm whose world process is there but not yet open: it may be applying its database updates (the core's SQL
// updater writes a temporary file with a fixed name, so two worlds must never start at the same time).
async function anotherStarting(root, except) {
  for (const key of Object.keys(MODES)) {
    if (key === except) continue;
    const saved = await realmFile(root, key);
    if (saved && await processOf(root, key) && !(await ownWorldPid(root, saved.worldPort))) return key;
  }
  return '';
}

const stopping = new Set();
async function stop(root, key) {
  controlLog(root, 'STOP', key, `by ${caller()}`);
  const saved = await realmFile(root, key);
  if (!saved) return;
  const pid = await processOf(root, key);
  //By leewheel 2026年11月8日 端口被别人占着不算“本国度在跑”，绝不能去停别人的世界服，所以直接返回。
  if (!pid && !(await ownWorldPid(root, saved.worldPort))) return;
  //End By leewheel
  stopping.add(key);
  try { await stopWorld(root, key, saved, pid); } finally { stopping.delete(key); }
}
async function stopWorld(root, key, saved, pid) {
  // The repack's RA account (Settings/repack.json) is an account of the shared auth database: valid on every realm.
  await live.raCommand(root, 'server shutdown 1s 0', 20000, saved.raPort).catch(() => {});
  // A world is never killed: one still saving its players would lose them. MySQL stays up for it (the callers stop).
  const up = async () => (pid ? pidAlive(pid) : !!(await ownWorldPid(root, saved.worldPort)));
  const deadline = Date.now() + STOP_WAIT;
  while (Date.now() < deadline && await up()) await new Promise(resolve => setTimeout(resolve, 1000));
  if (await up()) throw Object.assign(new Error(`${saved.name} is still saving: it was left running, and MySQL with it. Press Stop again in a few minutes.`), { code: 'REALM_SAVING' });
  await fsp.rm(path.join(dirOf(root, key), '.state.json'), { force: true });
}
const STOP_WAIT = 300 * 1000;

// Every realm is asked to stop; one still running after the wait fails the whole stop, so nothing stops MySQL under it.
async function stopAll(root) {
  if (!root || !fs.existsSync(path.join(root, 'Royaumes'))) return;
  controlLog(root, 'STOP-ALL', '*', `by ${caller()}`);
  const results = await Promise.allSettled(Object.keys(MODES).map(key => stop(root, key)));
  const failed = results.filter(result => result.status === 'rejected').map(result => result.reason);
  if (failed.length) throw Object.assign(new Error(failed.map(error => error.message).join(' ')), { code: 'REALM_SAVING' });
}

// ---------------------------------------------------------------- queue, memory, bots in game
// The realms waiting their turn after "Start all" (they start one after the other, CoA first): shown on their card.
const queue = { waiting: [], current: '' };
// Realms "Start all" left stopped, and why (not enough free memory).
const skipped = new Map();

async function markedRealms(root) {
  const keys = [];
  for (const key of Object.keys(MODES)) { const saved = await realmFile(root, key); if (saved?.autostart && !saved.disabled) keys.push(key); }
  return keys;
}
// Called before the CoA world starts, so the cards say they wait for it.
async function queueMarked(root) {
  queue.waiting = await markedRealms(root);
  queue.current = 'coa';
}

// Memory a world needs, from the number of its bots (measured: a world with its maps ≈ 4.5 to 5.8 GB before any bot,
// CoA with 300 bots ≈ 6.6 GB on the LAPTOP): about 4.5 GB plus 7 MB per bot. Free memory is what Windows reports now.
const neededMb = bots => Math.round(4500 + 7 * Math.max(0, Number(bots) || 0));
async function memoryFor(root, key) {
  const realm = (await status(root, { live: false })).realms.find(item => item.key === key);
  if (!realm) throw new Error('Unknown realm.');
  const need = neededMb(realm.bots);
  const free = Math.round(os.freemem() / 1048576);
  return { need, free, enough: free >= need };
}

async function markStarted(root, key) {
  const file = path.join(dirOf(root, key), 'realm.json');
  const saved = await readJson(file);
  if (saved && !saved.startedOnce) { saved.startedOnce = true; await fsp.writeFile(file, JSON.stringify(saved, null, 2)); }
}

// The bots of a realm in game, from the status file its bots module writes (Logs/bot-status.json in its folder).
function botsOnline(root, key) {
  try {
    const data = JSON.parse(fs.readFileSync(path.join(dirOf(root, key), 'Logs', 'bot-status.json'), 'utf8'));
    if (!Array.isArray(data.bots) || (data.at && Date.now() / 1000 - Number(data.at) > 300)) return null;
    return data.bots.length;
  } catch { return null; }
}

// Realms marked to start with the server, one after the other. A realm is left stopped when the free memory is
// clearly too low for it (it would make the whole PC swap); its card says so.
async function startMarked(root, { freeMb = () => os.freemem() / 1048576 } = {}) {
  const failed = [];
  queue.waiting = await markedRealms(root);
  try {
    for (const key of [...queue.waiting]) {
      queue.current = key;
      queue.waiting = queue.waiting.filter(item => item !== key);
      const realm = (await status(root, { live: false })).realms.find(item => item.key === key);
      if (realm && realm.state === 'stopped' && freeMb() < neededMb(realm.bots)) {
        skipped.set(key, { reason: 'memory', need: neededMb(realm.bots), free: Math.round(freeMb()) });
        failed.push({ key, error: 'memory' });
        continue;
      }
      await start(root, key).catch(error => failed.push({ key, error: error.message }));
    }
  } finally { queue.waiting = []; queue.current = ''; }
  return failed;
}

//By leewheel 2026年11月19日 清机器人之前先把它们的拍卖清掉（移植上游 3c3a191 的做法）：
// 要清三类：① 本国度随机机器人的拍卖（按账号前缀认）；② 卖家已经不存在的拍卖（上次清机器人的残留，
// 核心加载时会跳过但从不删，越攒越多）；③ house=true 时连拍卖行机器人（AHBOT 账号）的一起清。
// **玩家的拍卖绝不动**；给被清掉的拍卖出过价的玩家，按“拍卖被取消”的格式发一封拍卖邮件把钱退回去
// （subject = 物品:0:4:拍卖id:数量，body = 卖家 guid/lastbid/buyout/deposit，与核心一致）。
// 全程一个事务；调用前国度必须已停止（拍卖行数据在世界服内存里，跑着改会被覆盖回去）。
// 返回值结束于一行：清的拍卖数 \t 退款的笔数 \t 退回的铜币总数。
function auctionPurgeSql(key, { house = true } = {}) {
  // 主服（coa）没有自己的后缀库，用的是 acore_characters 与 RNDBOT 前缀；其它国度各带后缀
  let chars;
  let prefix;
  if (key === 'coa') { chars = 'acore_characters'; prefix = 'RNDBOT'; }
  else {
    const m = mode(key);
    chars = `acore_characters_${key}`;
    prefix = String(m.prefix || '').toUpperCase();
  }
  if (!/^acore_characters(_[a-z]+)?$/.test(chars) || !/^[A-Z0-9]+$/.test(prefix)) throw new Error('国度的库名或机器人前缀不合法（已中止，什么都没改）。');
  const seller = `o.guid IS NULL OR oa.id IS NULL OR oa.username LIKE '${prefix}%'${house ? " OR oa.username = 'AHBOT'" : ''}`;
  return [
    //By leewheel 2026年11月19日 临时表不能用库名限定，必须先选一个默认库，否则 MySQL 报 “No database selected”
    //（在临时实例上实测抓到的：不选库时第 2 句 CREATE TEMPORARY TABLE 直接失败）
    `USE ${chars}`,
    'START TRANSACTION',
    'DROP TEMPORARY TABLE IF EXISTS purge_ah',
    `CREATE TEMPORARY TABLE purge_ah AS SELECT ah.id, ah.houseid, ah.itemguid, ah.itemowner, ah.buyguid, ah.lastbid, ah.buyoutprice, ah.deposit FROM ${chars}.auctionhouse ah LEFT JOIN ${chars}.characters o ON o.guid = ah.itemowner LEFT JOIN acore_auth.account oa ON oa.id = o.account WHERE ${seller}`,
    'DROP TEMPORARY TABLE IF EXISTS purge_refund',
    `CREATE TEMPORARY TABLE purge_refund AS SELECT p.id, p.houseid, p.itemowner, p.buyguid, p.lastbid, p.buyoutprice, p.deposit, ii.itemEntry, ii.randomPropertyId, ii.count FROM purge_ah p JOIN ${chars}.characters b ON b.guid = p.buyguid JOIN acore_auth.account ba ON ba.id = b.account LEFT JOIN ${chars}.item_instance ii ON ii.guid = p.itemguid WHERE p.buyguid <> 0 AND p.lastbid > 0 AND ba.username NOT LIKE '${prefix}%' AND ba.username <> 'AHBOT'`,
    `SET @base = (SELECT COALESCE(MAX(id), 0) FROM ${chars}.mail)`,
    `INSERT INTO ${chars}.mail (id, messageType, stationery, mailTemplateId, sender, receiver, subject, body, has_items, expire_time, deliver_time, money, cod, checked) SELECT @base + ROW_NUMBER() OVER (ORDER BY id), 2, 62, 0, houseid, buyguid, CONCAT(COALESCE(itemEntry, 0), ':', COALESCE(randomPropertyId, 0), ':4:', id, ':', COALESCE(count, 1)), CONCAT(LPAD(HEX(itemowner), 16, '0'), ':', lastbid, ':', buyoutprice, ':', deposit, ':0'), 0, UNIX_TIMESTAMP() + 2592000, UNIX_TIMESTAMP(), lastbid, 0, 4 FROM purge_refund`,
    `DELETE ii FROM ${chars}.item_instance ii JOIN purge_ah p ON p.itemguid = ii.guid`,
    `DELETE ah FROM ${chars}.auctionhouse ah JOIN purge_ah p ON p.id = ah.id`,
    'COMMIT',
    //By leewheel 2026年11月19日 临时表在**同一条语句**里只能被打开一次：原来写成两个子查询各查一遍 purge_refund，
    // MySQL 直接报 “Can't reopen table”（临时实例实测）。改成一次扫描把两个数取出来。
    'SELECT (SELECT COUNT(*) FROM purge_ah) AS auctions, COUNT(*) AS refunds, COALESCE(SUM(lastbid), 0) AS refunded FROM purge_refund',
  ].join(';\n') + ';';
}

// The random bots of this realm only (its own account prefix), the way CoA Bots purges those of CoA: the realm's
// worldserver runs once with the module's delete option given through the environment, deletes and stops.
async function purgeBots(root, key, { house = true, runSql = sql } = {}) {
  const saved = await realmFile(root, key);
  if (!saved) throw new Error('Create the realm first.');
  if (await ownWorldPid(root, saved.worldPort) || await processOf(root, key)) throw new Error('Stop this realm first.');
  //By leewheel 2026年11月19日 先清拍卖（此时机器人的账号还在，才能按前缀认出“这是谁的拍卖”）：
  // 顺序不能反 —— 账号先被删掉的话，它们的拍卖就成了“卖家不存在”，只能靠第二条规则兜底。
  const [auctions = 0, refunds = 0, refunded = 0] = String(await runSql(root, auctionPurgeSql(key, { house }))).trim().split(/\s+/).map(Number);
  await refreshBotConfigs(root);
  await writeConfigs(root, key, saved);
  const child = launch(root, key, 'deleting the random bots of this realm', { AC_AI_PLAYERBOT_DELETE_RANDOM_BOT_ACCOUNTS: '1' });
  const code = await new Promise(resolve => { const timer = setTimeout(() => { child.kill(); resolve(-1); }, 3600 * 1000); child.once('exit', value => { clearTimeout(timer); resolve(value); }); });
  await fsp.rm(path.join(dirOf(root, key), '.state.json'), { force: true });
  const left = Number(await sql(root, `SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE '${mode(key).prefix.toUpperCase()}%'`).catch(() => '-1'));
  if (left > 0) throw new Error(`${left} bot account(s) of this realm are still there (exit ${code}); see Royaumes\\${key}\\Logs.`);
  return { deleted: true, auctions, refunds, refunded };
}

async function setOptions(root, key, { autostart } = {}) {
  mode(key);
  const file = path.join(dirOf(root, key), 'realm.json');
  const saved = await readJson(file);
  if (!saved) throw new Error('Create the realm first.');
  if (autostart !== undefined) saved.autostart = autostart === true;
  await fsp.writeFile(file, JSON.stringify(saved, null, 2));
  return saved;
}

// The authserver marks every realm offline when it starts (flag | 2); a world puts its own line back only at its next
// periodic update (about 10 minutes). The worlds start before the authserver (CoA Bots 2.6), so right after the
// authserver is up, the realms whose world port answers are put back online at once.
async function onlineRunning(root) {
  const rows = (await sql(root, 'SELECT id, port FROM acore_auth.realmlist WHERE flag & 2')).split(/\r?\n/).filter(Boolean).map(line => line.split('\t').map(Number));
  const up = [];
  //By leewheel 2026年11月8日 端口在响也可能是别的整合包占着同一个端口：确认是本包的世界服才算在线，
  // 否则会把没跑起来的国度在 realmlist 里标成在线（玩家进游戏后连不上，转圈）。
  for (const [id, port] of rows) if (port && (await ownWorldPid(root, port))) up.push(id);
  if (up.length) await sql(root, `UPDATE acore_auth.realmlist SET flag = flag & ~2 WHERE id IN (${up.join(',')})`);
  return up;
}

// The authserver marks every realm offline (flag bit 2) when it starts; a world clears that bit only at its own start,
// then every UpdateUptimeInterval. Cleared again for the worlds already running, so they do not show Offline for minutes.
async function clearOffline(root, { coa = false } = {}) {
  const ids = (await status(root, { live: false })).realms.filter(realm => realm.state === 'running').map(realm => Number(realm.id)).filter(Number.isInteger);
  if (coa) ids.push(1);
  if (ids.length) await sql(root, `UPDATE acore_auth.realmlist SET flag = flag & ~2 WHERE id IN (${ids.join(',')})`);
  return ids;
}
//By leewheel 2026年11月8日 导出端口归属判定，供回归测试直接验证（别人的程序占着端口时必须判成 foreign）
module.exports = { auctionPurgeSql, clearOffline, setRealmName, ahbotSettingsOf, setAhbotSettingsOf, onlineRunning, shippedTables, syncShippedTables, MODES, queueMarked, memoryFor, neededMb, botsOnline, setDisabled, versionReady, modulesOf, setModule, coaAutostart, setCoaAutostart, skipCoaAtStart, anotherStarting, refreshBotConfigs, status, create, start, stop, stopAll, startMarked, setOptions, settingsOf, saveSettings, purgeBots, writeConfigs, setKey, ownWorldPid, portStranger };
