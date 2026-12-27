'use strict';
// The known problems of CoA repacks, as checks.
// Each one looks at files, settings, processes or the database, never changes anything, and names the
// safe fix when there is one. The fixes themselves are below, each limited to what the list calls safe.
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { execFile } = require('node:child_process');
const { promisify } = require('node:util');

const exec = promisify(execFile);
//By leewheel 2026-11-02 目录布局适配：发布版（平铺布局）与官方整合包布局都用 layout 提供的路径
const { serverLayout } = require('./layout.cjs');
const read = file => fsp.readFile(file, 'utf8').catch(() => null);
const confValue = (text, key) => {
  const match = text?.match(new RegExp(`^[ \\t]*${key.replace(/\./g, '\\.')}[ \\t]*=[ \\t]*"?([^"\\r\\n]*)"?[ \\t]*$`, 'mi'));
  return match ? match[1].trim() : null;
};
// A key glued to the line above by a lone \r (launchers before 0.3.51 on CRLF files): the server no longer sees it.
const GLUED = /\r(?!\n)(?=[ \t]*[A-Za-z][\w.]*[ \t]*=)/g;
async function gluedConfs(root) {
  const L = serverLayout(root);
  //By leewheel 2026-11-02 配置文件目录按布局取（发布版是 configs 与 configs/modules）
  const folders = [L.configs, L.modules, 'CoA-Bots/Core/configs/modules', 'Settings'];
  for (const realm of await fsp.readdir(path.join(root, 'Royaumes'), { withFileTypes: true }).catch(() => [])) {
    if (realm.isDirectory()) folders.push(`Royaumes/${realm.name}/configs`, `Royaumes/${realm.name}/configs/modules`);
  }
  const found = [];
  for (const folder of folders) {
    for (const name of await fsp.readdir(path.join(root, folder)).catch(() => [])) {
      if (!/\.conf(\.template)?$/.test(name)) continue;
      const text = await read(path.join(root, folder, name));
      if (text && new RegExp(GLUED.source).test(text)) found.push(`${folder}/${name}`);
    }
  }
  return found;
}
// The last 2 MB of a log (logs can be gigabytes).
async function tailText(file, bytes = 2 * 1024 * 1024) {
  const stat = await fsp.stat(file).catch(() => null);
  if (!stat) return null;
  const handle = await fsp.open(file, 'r');
  try {
    const size = Math.min(stat.size, bytes);
    const buffer = Buffer.alloc(size);
    await handle.read(buffer, 0, size, stat.size - size);
    return buffer.toString('utf8');
  } finally { await handle.close(); }
}
const EXPECTED_DATA =new Set(['acore_auth', 'acore_characters', 'acore_world', 'acore_playerbots', 'mysql', 'performance_schema', 'sys', 'logs', 'uploads', 'backups']);
// The databases of the launcher's extra realms (Realms tab): Wildcard, Reborn and any later one.
const REALM_DATA = /^acore_(characters|playerbots)_[a-z]+$/i;
const OLD_LFG_UPDATE = 'CoA-Bots/Database/world/updates/rev_20260925_50_lfg_wing_final_bosses.sql';

// The worldserver process that runs, and when each of our exes started (Windows).
async function processes() {
  if (process.platform !== 'win32') return [];
  const script = "Get-CimInstance Win32_Process -Filter \"Name='worldserver.exe' OR Name='authserver.exe' OR Name='mysqld.exe'\" | ForEach-Object { '{0}|{1}|{2}' -f $_.Name, $_.ExecutablePath, ([Management.ManagementDateTimeConverter]::ToDateTime($_.CreationDate)).ToString('o') }";
  const { stdout } = await exec('powershell.exe', ['-NoProfile', '-Command', script], { windowsHide: true, timeout: 15000 }).catch(() => ({ stdout: '' }));
  return stdout.split(/\r?\n/).filter(Boolean).map(line => { const [name, file, started] = line.split('|'); return { name, file: file || '', started: Date.parse(started) || 0 }; });
}

async function repackChecks({ root, add, mysqlQuery, services }) {
  const inside = file => path.resolve(file).toLowerCase().startsWith(path.resolve(root).toLowerCase() + path.sep);
  //By leewheel 2026-11-02 先识别布局：官方整合包（Core/…，含目录还没装齐的旧目录）或本项目的发布版（worldserver.exe 在根目录）
  const L = serverLayout(root);
  const standard = L.kind !== 'flat';

  // ---- where the repack lives
  const lower = root.toLowerCase();
  if (/\\program files|\\windows\\/.test(lower + '\\')) add('setup', 'path.protected', 'warn', { path: root });
  else if (/[^\x20-\x7e]/.test(root)) add('setup', 'path.ascii', 'warn', { path: root });
  else add('setup', 'path.ok', 'ok', { path: root });
  // ---- what the server needs on disk
  const missingData = [];
  for (const folder of ['maps', 'vmaps', 'mmaps', 'dbc']) {
    const entries = await fsp.readdir(path.join(root, ...`${L.data}/${folder}`.split('/'))).catch(() => []);
    if (!entries.length) missingData.push(folder);
  }
  // A server assembled from the client builds its mmaps in the background: the world starts without them (bots then
  // walk in straight lines), so that is a warning, not a fault.
  const building = missingData.length === 1 && missingData[0] === 'mmaps' && fs.existsSync(path.join(root, 'Assembler', 'coa_assemble.py'));
  add('setup', 'data.maps', building ? 'warn' : missingData.length ? 'bad' : 'ok', { missing: missingData.join(', ') });
  // 发布版没有 Runtime/python（不靠 Python 脚本管理服务），只要求世界程序与配置文件在位
  if (standard) add('setup', 'runtime.python', fs.existsSync(path.join(root, 'Runtime/python/python.exe')) ? 'ok' : 'bad');
  else add('setup', 'core.binaries', fs.existsSync(path.join(root, ...L.world.split('/'))) && fs.existsSync(path.join(root, ...L.configs.split('/'))) ? 'ok' : 'bad');

  // ---- settings (the templates are the source; the .conf files are written from them at every start)
  const worldTemplate = standard ? await read(path.join(root, 'Settings/worldserver.conf.template')) : null;
  const manage = standard ? await read(path.join(root, 'Scripts/manage.py')) : null;
  if (worldTemplate && fs.existsSync(path.join(root, 'Source/sql-tree'))) {
    const enable = confValue(worldTemplate, 'Updates.EnableDatabases');
    const source = confValue(worldTemplate, 'SourceDirectory');
    const ok = enable === '7' && source === '@SOURCE@';
    add('settings', 'conf.updates', ok ? 'ok' : 'bad', { value: enable ?? '?' }, !ok && manage?.includes('@SOURCE@') ? 'fix:updates' : '');
  }
  const confDist = [];
  for (const folder of [L.modules, 'CoA-Bots/Core/configs/modules']) {
    const entries = await fsp.readdir(path.join(root, ...folder.split('/'))).catch(() => []);
    for (const name of entries) if (name.endsWith('.conf.dist') && !entries.includes(name.slice(0, -5))) confDist.push(`${folder}/${name.slice(0, -5)}`);
  }
  add('settings', 'conf.dist', confDist.length ? 'bad' : 'ok', { files: confDist.slice(0, 6).join(', '), count: confDist.length }, confDist.length ? 'fix:conf-dist' : '');
  const glued = await gluedConfs(root);
  add('settings', 'conf.glued', glued.length ? 'bad' : 'ok', { files: glued.slice(0, 6).join(', '), count: glued.length }, glued.length ? 'fix:conf-glued' : '');

  //By leewheel 2026-11-02 机器人配置在两种布局下的位置（发布版就是 configs/modules）
  const botsConfFile = path.join(root, ...`${L.botsConfigs}/modules/playerbots.conf`.split('/'));
  const botsConf = await read(botsConfFile);
  if (botsConf) {
    const updates = confValue(botsConf, 'Playerbots.Updates.EnableDatabases');
    //By leewheel 2026-11-02 发布版由 worldserver 自己执行 Playerbots 库更新（没有 Python 安装器），这条检查不适用
    if (standard) add('settings', 'bots.dbupdates', updates && updates !== '0' ? 'bad' : 'ok', { value: updates ?? '0' }, updates && updates !== '0' ? 'fix:bots-updates' : '');
    const placeholders = /<MYSQL_PORT>|<APP_PASSWORD>/.test(botsConf);
    add('settings', 'bots.conf', placeholders ? 'bad' : 'ok', {}, placeholders ? 'bots-install' : '');
    const whisper = confValue(botsConf, 'AiPlayerbot.BotsWhisperPublic');
    if (whisper === '1') add('settings', 'bots.whisper', 'warn', {}, 'fix:whisper');
    // Memory: about 1.8 MB per bot on top of ~3 GB for the world (5 000 bots ≈ 9 GB).
    const maxBots = Number(confValue(botsConf, 'AiPlayerbot.MaxRandomBots')) || 0;
    if (maxBots) {
      const needed = 3 * 1024 ** 3 + maxBots * 1.8 * 1024 ** 2;
      const total = os.totalmem();
      add('health', 'bots.ram', needed > total * 0.7 ? 'warn' : 'ok', { bots: maxBots, needed, total });
    }
  }
  // S13: with the bots, the worldserver reads CoA-Bots\Core\configs\modules\playerbots.conf, never the repack's.
  const repackBotsConf = standard ? await read(path.join(root, 'Core/configs/modules/playerbots.conf')) : null;
  if (botsConf && repackBotsConf && repackBotsConf !== botsConf) add('settings', 'bots.which', 'warn', {});
  // S14: the installer keeps the old playerbots.conf, so the keys of a newer version stay at their defaults.
  const botsDist = await read(`${botsConfFile}.dist`);
  if (botsConf && botsDist) {
    const keys = text => new Set([...text.matchAll(/^[ \t]*([A-Za-z][\w.]*)[ \t]*=/gm)].map(match => match[1]));
    const have = keys(botsConf);
    const missing = [...keys(botsDist)].filter(key => !have.has(key));
    add('settings', 'bots.missingkeys', missing.length ? 'warn' : 'ok', { count: missing.length, keys: missing.slice(0, 5).join(', ') }, missing.length ? 'fix:bots-keys' : '');
  }
  // S6: the Ascension filter lets only this PC in.
  const coaConf = await read(path.join(root, ...`${L.modules}/coa.conf`.split('/')));
  if (confValue(coaConf, 'CoA.AllowRemoteClients') === '0') add('settings', 'coa.remote', 'info', {});
  // S7: giant logs, and the verbosity that makes them.
  const big = [];
  //By leewheel 2026-11-02 日志目录按布局取（发布版是 logs）
  for (const folder of [L.logs, 'CoA-Bots/Core/Logs']) {
    for (const name of await fsp.readdir(path.join(root, ...folder.split('/'))).catch(() => [])) {
      const stat = await fsp.stat(path.join(root, ...folder.split('/'), name)).catch(() => null);
      // An old log set aside by the start (world-console.log.1) is named as such: it can simply be deleted.
      if (stat?.isFile() && stat.size > 500 * 1024 ** 2) big.push(`${name} (${Math.round(stat.size / 1024 ** 2)} MB${/\.\d+$/.test(name) ? ', old' : ''})`);
    }
  }
  // The level that counts is the one of the bot server's own config (generated from the template, level lowered there).
  const playerbotsLogger = confValue(await read(path.join(root, ...`${L.botsConfigs}/worldserver.conf`.split('/'))), 'Logger.playerbots') || confValue(worldTemplate, 'Logger.playerbots');
  add('health', 'logs.size', big.length ? 'warn' : 'ok', { files: big.join(', '), level: playerbotsLogger || '' }, big.length ? 'logs-clean' : '');
  // S7 / entry 12: "Missing property" lines at the last start, the known harmless ones named as such.
  // Server.log keeps every start: only what follows the last one counts (an older core's lines are history).
  const sinceLastStart = text => { const at = text.lastIndexOf('AzerothCore rev.'); return at < 0 ? text : text.slice(at); };
  const logFiles = [`${L.logs}/world-console.log`, `${L.logs}/Server.log`, `${L.logs}/launcher-world.log`];
  let logText = '';
  for (const relative of logFiles) logText += sinceLastStart((await tailText(path.join(root, ...relative.split('/')))) || '');
  const missingProps = [...new Set([...logText.matchAll(/Missing property ([\w.]+)/g)].map(match => match[1]))];
  if (missingProps.length) {
    const harmless = missingProps.filter(key => /^(Spellbook\.Enable|DestinyWeaver\.|EtherealBazaar\.Enable|Dynamic\.XP\.)/.test(key));
    // A key the core reads again and again (every boss cast...) fills the log: warn, with the fix that writes
    // the defaults the server itself suggests.
    const repeats = Math.max(...missingProps.map(key => logText.split(`Missing property ${key} `).length - 1));
    // The fix applies when module .conf.dist files of the repack are not where the server reads them.
    const shipped = standard ? (await fsp.readdir(path.join(root, 'CoA-Bots/Core/configs/modules')).catch(() => [])).filter(name => name.endsWith('.conf.dist') && !name.startsWith('playerbots')) : [];
    const copyable = shipped.filter(name => !fs.existsSync(path.join(root, ...`${L.modules}/${name.slice(0, -5)}`.split('/'))));
    add('settings', 'conf.missing', repeats > 500 ? 'warn' : 'info', { count: missingProps.length, keys: missingProps.slice(0, 5).join(', '), harmless: harmless.length, repeats, copyable: copyable.length }, copyable.length ? 'fix:missing-props' : '');
  }
  // A 1.6 extracted over a 1.5 leaves a world update the installer then trips over ("Replace ... oldValue").
  // Only a problem for a 1.6 (or later) package whose installer still has the faulty Replace('', ...);
  // for a 1.5 install the file is its own.
  if (fs.existsSync(path.join(root, OLD_LFG_UPDATE))) {
    const release = JSON.parse(((await read(path.join(root, 'CoA-Bots/release.json'))) || '{}').replace(/^﻿/, ''));
    const [major, minor] = String(release.version || '0.0').split(/[.-]/).map(Number);
    const installer = await read(path.join(root, 'CoA-Bots/Installer-Bots.ps1'));
    if ((major > 1 || (major === 1 && minor >= 6)) && installer?.includes("Replace(''")) add('bots', 'bots.leftover', 'bad', {}, 'fix:bots-leftover');
  }

  // ---- MySQL's own files
  const dataEntries = await fsp.readdir(path.join(root, 'mysql', fs.existsSync(path.join(root, 'mysql', 'data')) ? 'data' : 'Data'), { withFileTypes: true }).catch(() => []);
  const strangers = dataEntries.filter(entry => entry.isDirectory() && !entry.name.startsWith('#') && !EXPECTED_DATA.has(entry.name.toLowerCase()) && !REALM_DATA.test(entry.name)).map(entry => entry.name);
  add('database', 'mysql.folders', strangers.length ? 'bad' : 'ok', { folders: strangers.slice(0, 5).join(', ') });
  let tablespace = false;
  for (const name of await fsp.readdir(path.join(root, 'mysql/logs')).catch(() => [])) {
    if (!/\.(err|log)$/i.test(name)) continue;
    const text = await read(path.join(root, 'mysql/logs', name));
    if (text?.includes('Multiple files found for the same tablespace ID')) tablespace = true;
  }
  if (tablespace) add('database', 'mysql.tablespace', 'bad');

  // ---- what runs
  const running = await processes();
  //By leewheel 2026年11月26日 老大定案：**别在进程层面判「外来 MySQL」**。
  // 机器上另开一份 MySQL（开发服 3395、系统装的 3306）跟本包毫无关系，只要它没占本包的端口就不该提一个字。
  // 端口冲突只认一件事：本包配的那个端口现在被谁占着 —— 由 server-control 的 status() 判
  // （service.state === 'foreign'，verify 里落成 service.foreign 这一条），首页出红字 + 「强制关闭占用程序」，
  // 开机时 boot.js 也会弹一条「端口 X 被其他程序占用」。这里不再重复判定，免得同一件事两套口径。
  //End By leewheel
  const world = running.find(item => item.name.toLowerCase() === 'worldserver.exe' && inside(item.file));
  if (world && standard && fs.existsSync(path.join(root, 'CoA-Bots/Core/worldserver.exe'))) {
    const withBots = world.file.toLowerCase().includes('\\coa-bots\\core\\');
    add('services', 'world.bots', withBots ? 'ok' : 'info', {});
  }
  for (const item of running.filter(entry => inside(entry.file) && entry.name.toLowerCase() !== 'mysqld.exe')) {
    const stat = await fsp.stat(item.file).catch(() => null);
    // An exe replaced by an update while the old one still runs: the old program answers players.
    if (stat && item.started && stat.mtimeMs > item.started + 60000) add('services', 'process.old', 'bad', { name: item.name }, item.name.toLowerCase() === 'authserver.exe' ? 'fix:restart-auth' : 'restart');
  }
  const settings = JSON.parse((await read(path.join(root, 'Settings/repack.json'))) || '{}');
  const worldUp = services.find(service => service.id === 'world')?.state === 'running';
  if (worldUp && settings.raPort) {
    const ra = await require('./dashboard.cjs').portOpen(Number(settings.raPort));
    add('services', 'ra', ra ? 'ok' : 'warn', { port: settings.raPort });
  }
  // Windows Firewall: a Block rule on one of our programs (Windows makes one when its "allow access" window was
  // cancelled) wins over every rule the launcher opens: other PCs cannot reach the server. Never removed without the
  // player: the fix asks Windows for the administrator.
  const blocks = await require('./network.cjs').firewallBlocks(root);
  if (blocks.length) {
    const open = JSON.parse((await read(path.join(root, 'Settings/network.json'))) || '{}').mode === 'open';
    add('services', 'firewall.block', open ? 'bad' : 'warn', { programs: [...new Set(blocks.map(rule => path.basename(rule.program)))].join(', '), count: blocks.length }, 'fix:firewall');
  }

  // ---- the database itself, when MySQL runs
  if (mysqlQuery) {
    try {
      const [flag] = await mysqlQuery('SELECT flag FROM acore_auth.realmlist WHERE id = 1');
      const value = Number(flag);
      // Offline is what the CoA realm shows while its world is stopped (the other realms may run alone): a problem
      // only when its world runs.
      const offline = value === 2 || value === 3;
      if (worldUp || !offline) add('database', 'realm.flag', offline ? 'bad' : 'ok', { flag: value }, offline ? 'fix:realm-flag' : '');
      const [address] = await mysqlQuery('SELECT address FROM acore_auth.realmlist WHERE id = 1');
      add('database', 'realm.address', 'info', { address: address || '?' });
    } catch {}
    if (botsConf) {
      // Support case 01/10: acore_playerbots there but its playerbots_* tables missing; the world stops at
      // "Could not prepare statements of the Playerbots database".
      try {
        const [tables] = await mysqlQuery("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'acore_playerbots' AND table_name LIKE 'playerbots%'");
        //By leewheel 20261201 发布版（flat 布局，机器人内置核心）没有独立的机器人安装器，
        //  bots-install 动作在 serverInfo() 里 bots=null，点了会抛 Cannot read properties of null (reading 'installed')。
        //  这里保留「数据库为空」的提示（是真问题），但不给这个用不了的按钮；标准版仍保留原动作。
        const tablesAction = Number(tables) > 0 ? '' : (standard ? 'bots-install' : '');
        add('database', 'bots.tables', Number(tables) > 0 ? 'ok' : 'bad', { count: Number(tables) }, tablesAction);
        //End By leewheel 20261201
      } catch {}
      try {
        const [accounts] = await mysqlQuery("SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE 'RNDBOT%'");
        const expected = Number(confValue(botsConf, 'AiPlayerbot.RandomBotAccountCount')) || 0;
        if (expected && Number(accounts) > 0) add('bots', 'bots.accounts', Number(accounts) === expected ? 'ok' : 'warn', { accounts: Number(accounts), expected });
        const maxLevel = Number(confValue(botsConf, 'AiPlayerbot.RandomBotMaxLevel')) || 80;
        if (maxLevel <= 60) {
          const [outland] = await mysqlQuery("SELECT COUNT(*) FROM acore_characters.characters c JOIN acore_auth.account a ON a.id = c.account WHERE a.username LIKE 'RNDBOT%' AND c.map = 530 AND c.level <= 60 AND c.zone NOT IN (3430, 3433, 3487, 3524, 3525, 3557)");
          add('bots', 'bots.outland', Number(outland) >= 10 ? 'warn' : Number(outland) > 0 ? 'info' : 'ok', { count: Number(outland) });
        }
      } catch {}
    }
  }
}

// ---------------------------------------------------------------- safe fixes
// Changes one value in place in a text file, keeping a copy of the file first.
async function setConf(file, key, value) {
  const text = await fsp.readFile(file, 'utf8');
  const pattern = new RegExp(`^([ \\t]*${key.replace(/\./g, '\\.')}[ \\t]*=[ \\t]*).*$`, 'm');
  if (!pattern.test(text)) throw new Error(`${key} is not in ${path.basename(file)}.`);
  await fsp.copyFile(file, `${file}.bak-${new Date().toISOString().replace(/[:.]/g, '-')}`);
  await fsp.writeFile(file, text.replace(pattern, (_, head) => `${head}${value}`));
}

const FIXES = {
  //By leewheel 20261212 登录端口被系统保留（3721-3820 这段常被 WSL2/Hyper-V/Docker 留走）：
  // authserver 绑 3724 会 WSAEACCES 直接退出。修法走提权：动态端口范围挪到 49152 起，
  // 再重启 winnat 释放已经占着的那批。客户端端口写死 3724，服务端不能改端口，只能修系统。
  ports: async ({ root = '', onLine = () => {} } = {}) => {
    const ports = require('./port-doctor.cjs');
    //By leewheel 20261212 带 root：登录服自己在跑时 3724 绑不上是正常的，不能据此弹提权修复
    const before = await ports.diagnose([3724], { root });
    const blockedBefore = before.find(row => row.blocked);
    if (!blockedBefore) return { ok: true, alreadyFree: true, before };
    //By leewheel 20261215 bug_228「点了修复还是修不好」：被别的程序占着时这个修复动作根本无效，
    // 它做的只是调动态端口范围 + 重启网络转换服务。说清是谁、指到「强制关闭占用程序」，别再白提一次权。
    if (blockedBefore.pid) {
      const who = blockedBefore.owner ? `${blockedBefore.owner}（PID ${blockedBefore.pid}）` : `PID ${blockedBefore.pid}`;
      throw new Error(`端口 3724 被别的程序占着：${who}。它不是本整合包的服务，调整系统端口保留治不了它 —— `
        + '请点「强制关闭占用程序」结束它，或自己关掉那个程序后再试。');
    }
    const result = await ports.fix({ onLine, root });
    const after = result.diagnosed.find(row => row.port === 3724) || {};
    if (after.blocked) {
      if (after.pid) {
        const who = after.owner ? `${after.owner}（PID ${after.pid}）` : `PID ${after.pid}`;
        throw new Error(`端口 3724 还是被别的程序占着：${who}。请用「强制关闭占用程序」结束它。`);
      }
      throw new Error(`端口 3724 还是绑不上${after.reserved ? `（系统保留 ${after.reserved}）` : ''}：${after.code || ''}。`
        + '如果刚拒绝过管理员权限，请再来一次并点「是」。');
    }
    return { ok: true, before, after, elevated: result.elevated };
  },
  //By leewheel 20261212 MPQ 补丁档：先补 (listfile) 里缺的名字，再重建 hash/block 两表。
  // 块内容一根字节都不动（rebuildTables 只重排索引），修完必须仍能逐条读回原文。
  //By leewheel 20261212 MPQ 补丁档：先给"有块没名字"的条目把名字定死（候选池 + 哈希反查），
  // 再重排 hash/block 两表。块内容一根字节都不动（只重排索引 / 只并清单）。
  //By leewheel 20261212 以前这里只在"一个都没成功"时才报错，于是
  // ①没有可修目标（fixable 恒为 false）时悄悄返回成功，界面还弹「已修复」；
  // ②两个档里修好一个、另一个原样不动，也算成功。
  // 玩家看到的就是"点了修复没反应、检查还是红的"。现在只要还剩问题就如实抛错，把档名和原因说清楚。
  mpq: async ({ root, onLine = () => {} } = {}) => {
    const doctor = require('./mpq-doctor.cjs');
    const data = path.join(path.dirname(path.resolve(root)), 'Client', 'Data');
    const result = await doctor.repairAll(data, { onLine });
    if (!result.fixable) {
      throw new Error(result.unrecoverable
        ? `没有能就地修的补丁档：${result.unrecoverable} 个档的问题不是索引/清单类的（多半是内容损坏），只能重新下载对应的补丁档。`
        : '没找到需要修复的补丁档。');
    }
    if (result.failed.length) {
      const first = result.failed.slice(0, 3)
        .map(item => `${item.name || path.basename(item.file || '')}（${item.error || '原因见日志'}）`)
        .join('、');
      throw new Error(`${result.failed.length}/${result.fixable} 个补丁档没修好：${first}`);
    }
    return result;
  },
  // 7: the database updates of the core are applied by the worldserver itself.
  updates: async ({ root }) => {
    const file = path.join(root, 'Settings/worldserver.conf.template');
    await setConf(file, 'Updates.EnableDatabases', '7');
    await setConf(file, 'SourceDirectory', '"@SOURCE@"');
  },
  // 11: a module without its .conf: the .conf.dist is copied (nothing overwritten).
  'conf-dist': async ({ root }) => {
    const L = serverLayout(root);
    for (const folder of [L.modules, 'CoA-Bots/Core/configs/modules']) {
      const entries = await fsp.readdir(path.join(root, ...folder.split('/'))).catch(() => []);
      for (const name of entries) {
        if (!name.endsWith('.conf.dist') || entries.includes(name.slice(0, -5))) continue;
        await fsp.copyFile(path.join(root, ...folder.split('/'), name), path.join(root, ...folder.split('/'), name.slice(0, -5)), fs.constants.COPYFILE_EXCL);
      }
    }
  },
  // The glued keys put back on their own line (only those lines), a copy of each file kept first.
  'conf-glued': async ({ root, control }) => {
    const services = control ? await control.status().catch(() => []) : [];
    if (services.some(service => /world/i.test(service.id) && ['running', 'starting', 'stopping'].includes(service.state))) throw new Error('Stop the server first: the worldserver reads these files when it starts.');
    const stamp = new Date().toISOString().replace(/[:.]/g, '-');
    for (const relative of await gluedConfs(root)) {
      const file = path.join(root, relative);
      const text = await fsp.readFile(file, 'utf8');
      await fsp.copyFile(file, `${file}.bak-${stamp}`);
      await fsp.writeFile(file, text.replace(GLUED, text.includes('\r\n') ? '\r\n' : '\n'));
    }
  },
  // 8: the bots database is updated by the installer, never by the worldserver.
  'bots-updates': ({ root }) => setConf(path.join(root, ...`${serverLayout(root).botsConfigs}/modules/playerbots.conf`.split('/')), 'Playerbots.Updates.EnableDatabases', '0'),
  // 10: bots no longer whisper every quest step.
  whisper: ({ root }) => setConf(path.join(root, ...`${serverLayout(root).botsConfigs}/modules/playerbots.conf`.split('/')), 'AiPlayerbot.BotsWhisperPublic', '0'),
  // S14: the keys a newer bots version added, with their .dist defaults, appended to playerbots.conf.
  'bots-keys': async ({ root }) => {
    const file = path.join(root, ...`${serverLayout(root).botsConfigs}/modules/playerbots.conf`.split('/'));
    const conf = await fsp.readFile(file, 'utf8');
    const dist = await fsp.readFile(`${file}.dist`, 'utf8');
    const have = new Set([...conf.matchAll(/^[ \t]*([A-Za-z][\w.]*)[ \t]*=/gm)].map(match => match[1]));
    const lines = [...dist.matchAll(/^[ \t]*([A-Za-z][\w.]*)[ \t]*=.*$/gm)].filter(match => !have.has(match[1])).map(match => match[0].trim());
    if (!lines.length) return;
    await fsp.copyFile(file, `${file}.bak-${new Date().toISOString().replace(/[:.]/g, '-')}`);
    const eol = conf.includes('\r\n') ? '\r\n' : '\n';
    await fsp.writeFile(file, `${conf.replace(/\s*$/, '')}${eol}${eol}# Added by the launcher: keys of the newer version, with their default values.${eol}${lines.join(eol)}${eol}`);
  },
  // S7: the module settings the server looks for in Core\configs\modules ("Failed open file
  // configs/modules/X.conf"): the .conf.dist shipped in CoA-Bots\Core\configs\modules is copied there and its
  // .conf made from it. Nothing is overwritten; playerbots.conf stays where the bots read it.
  'missing-props': async ({ root }) => {
    const from = path.join(root, 'CoA-Bots/Core/configs/modules');
    const to = path.join(root, ...serverLayout(root).modules.split('/'));
    await fsp.mkdir(to, { recursive: true });
    for (const name of await fsp.readdir(from).catch(() => [])) {
      if (!name.endsWith('.conf.dist') || name.startsWith('playerbots')) continue;
      const conf = name.slice(0, -5);
      if (!fs.existsSync(path.join(to, name))) await fsp.copyFile(path.join(from, name), path.join(to, name), fs.constants.COPYFILE_EXCL);
      if (!fs.existsSync(path.join(to, conf))) await fsp.copyFile(path.join(to, name), path.join(to, conf), fs.constants.COPYFILE_EXCL);
    }
  },
  // 25: the 1.5 world update left behind (already applied by the core).
  'bots-leftover': async ({ root }) => fsp.rm(path.join(root, 'CoA-Bots/Database/world/updates'), { recursive: true, force: true }),
  // 15: the realm shows offline.
  'realm-flag': ({ mysqlQuery }) => mysqlQuery('UPDATE acore_auth.realmlist SET flag = 0 WHERE id = 1 AND flag IN (2, 3)'),
  // The Block rules of Windows Firewall on our programs removed, our programs allowed on their ports (UAC).
  firewall: async ({ root }) => {
    const network = require('./network.cjs');
    const settings = JSON.parse((await fsp.readFile(path.join(root, 'Settings/repack.json'), 'utf8').catch(() => '{}')).replace(/^\uFEFF/, '') || '{}');
    const realms = await require('./realms.cjs').status(root, { live: false }).catch(() => ({ realms: [] }));
    const extra = realms.realms.filter(realm => realm.state !== 'absent').map(realm => realm.worldPort).filter(Boolean);
    await network.openFirewall(root, { auth: Number(settings.authPort) || 3724, world: Number(settings.worldPort) || 8085, extra }, { blocks: await network.firewallBlocks(root) });
  },
  // 19: the old authserver still runs after an update: stop it and start the new one.
  'restart-auth': async ({ control }) => { await control.stop('auth'); await control.start('auth'); },
};

//By leewheel 2026-11-03 机器人版本号：核心内置的 mod-playerbots 没有独立的 release.json，
// 版本由本机打包时的 sync-bot-version.cjs 写进 playerbots.conf 的固定注释行（玩家机器上没有源码树）。
// 没有这一行（旧包）就返回空串，界面回退到“核心已内置”。
function playerbotsConfVersion(root) {
  try {
    const layout = serverLayout(root);
    const text = fs.readFileSync(path.join(root, ...`${layout.botsConfigs}/modules/playerbots.conf`.split('/')), 'utf8');
    return (/^#\s*AiPlayerbot\.Version\s*=\s*([0-9][^\s（(]*)/m.exec(text))?.[1] || '';
  } catch { return ''; }
}

module.exports = { repackChecks, FIXES, confValue, gluedConfs, playerbotsConfVersion };
