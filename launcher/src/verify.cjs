'use strict';
// "Is my server healthy?" A list of checks on the core, the bots, the services, the database and the
// files around them. Each check says ok / warn / bad / info, with the figures behind it and the action
// that fixes it. Quick checks read files and ports; the deep ones also verify every file of the core and
// the bots against their signed release.
const fs = require('node:fs');
const fsp = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { isNewer } = require('./updates.cjs');
const { repackChecks, playerbotsConfVersion } = require('./repack-checks.cjs');
//By leewheel 2026-11-02 布局适配：日志、崩溃报告与核心程序的位置由 layout 提供
const { serverLayout } = require('./layout.cjs');

const DAY = 24 * 3600 * 1000;

async function sha256(file) {
  const hash = crypto.createHash('sha256');
  for await (const chunk of fs.createReadStream(file, { highWaterMark: 1 << 20 })) hash.update(chunk);
  return hash.digest('hex');
}

const readJson = async file => { try { return JSON.parse((await fsp.readFile(file, 'utf8')).replace(/^﻿/, '')); } catch { return null; } };

// The end of a log, from its last start (a log can be large).
async function tail(file, bytes = 4 * 1024 * 1024) {
  const stat = await fsp.stat(file).catch(() => null);
  if (!stat) return null;
  const handle = await fsp.open(file, 'r');
  try {
    const size = Math.min(stat.size, bytes);
    const buffer = Buffer.alloc(size);
    await handle.read(buffer, 0, size, stat.size - size);
    return { text: buffer.toString('utf8'), mtime: stat.mtimeMs };
  } finally { await handle.close(); }
}

//By leewheel 20261211 采纳上游 607a1ee：文件名里带 failed 的正常更新不算失败。
//  实弹：rev_20261209_15_worldforged_failed_parachute_ground.sql 会被 DBUpdater 打成
//  「>> Applying update "rev_…_failed_…sql" '382BE0E'...」，旧判据把它当失败，
//  全服玩家的更新卡片都变红，其实是正常应用。这里先把引号里的文件名与哈希摘掉再判断；
//  另外把 MySQL 的「ERROR nnnn」也纳入真正失败的判据。
function updateFailed(line) {
  const text = line.replace(/"[^"]*"|'[0-9A-F]{4,}'/gi, '""');
  return /\bERROR \d{4}\b/.test(text) || /(failed|error).*(update|apply)|(update|apply).*(failed|error)|could not be applied/i.test(text);
}
//End By leewheel

// What the last start of the worldserver did with the database updates.
async function databaseUpdates(root) {
  const layout = serverLayout(root);
  for (const file of [`${layout.logs}/Server.log`, 'Core/Logs/Server.log', 'CoA-Bots/Core/Logs/Server.log']) {
    const log = await tail(path.join(root, ...file.split('/')));
    if (!log) continue;
    const lines = log.text.split(/\r?\n/);
    let start = -1;
    for (let i = lines.length - 1; i >= 0; i--) if (/Updating .* database|Applied \d+ quer/i.test(lines[i])) { start = i; break; }
    if (start < 0) continue;
    const from = lines.slice(0, start + 1).findLastIndex(line => /Updating .* database/i.test(line));
    // Never further back than this start's own banner: a failure of an earlier start is not this one's.
    const banner = lines.slice(0, from + 1).findLastIndex(line => /AzerothCore rev\./.test(line));
    const block = lines.slice(Math.max(0, from - 200, banner), start + 400);
    const failed = block.filter(updateFailed).slice(0, 5);
    const applied = block.map(line => line.match(/Applied (\d+) quer/i)).filter(Boolean).reduce((sum, match) => sum + Number(match[1]), 0);
    return { failed, applied, at: log.mtime };
  }
  return null;
}

const CRASH_FOLDERS = ['Core/Crashes', 'CoA-Bots/Core/Crashes', 'Crashes'];

// One crash writes a .txt and a .dmp of the same name: it is counted once.
async function crashes(root, days = 7) {
  const found = new Map();
  for (const folder of CRASH_FOLDERS) {
    const entries = await fsp.readdir(path.join(root, folder), { withFileTypes: true }).catch(() => []);
    for (const entry of entries) {
      if (!entry.isFile() || !/\.(txt|dmp)$/i.test(entry.name)) continue;
      const stat = await fsp.stat(path.join(root, folder, entry.name)).catch(() => null);
      const key = `${folder}/${entry.name.replace(/\.(txt|dmp)$/i, '')}`;
      if (stat && Date.now() - stat.mtimeMs < days * DAY) found.set(key, Math.max(found.get(key) || 0, stat.mtimeMs));
    }
  }
  return [...found.values()].sort((a, b) => b - a);
}

// "Put away": the crash reports move to Crashes\archive (kept for the support, no longer counted).
async function archiveCrashes(root) {
  let moved = 0;
  for (const folder of CRASH_FOLDERS) {
    const dir = path.join(root, folder);
    const entries = await fsp.readdir(dir, { withFileTypes: true }).catch(() => []);
    for (const entry of entries) {
      if (!entry.isFile() || !/\.(txt|dmp)$/i.test(entry.name)) continue;
      await fsp.mkdir(path.join(dir, 'archive'), { recursive: true });
      await fsp.rename(path.join(dir, entry.name), path.join(dir, 'archive', entry.name));
      moved++;
    }
  }
  return moved;
}

//By leewheel 2026年11月8日 核心版本读数：优先用「最近一次成功更新」的版本。
// repack.json 的 coreVersion 是打包时写死的，玩家更新一百次也不会变，界面上永远挂着同一个旧号。
function installedReleaseLabel(root, fallback) {
  try {
    const data = JSON.parse(fs.readFileSync(path.join(path.dirname(root), '.coa-launcher', 'last-update.json'), 'utf8'));
    const raw = String(data.version || data.tag || '').trim();
    const compact = /^(?:COA-?UPDATE-?)?(\d{4})(\d{2})(\d{2})$/i.exec(raw);
    if (compact)
      return `${compact[1]}.${compact[2]}.${compact[3]}`;
    const split = /^(\d{4})[.\-_](\d{1,2})[.\-_](\d{1,2})/.exec(raw);
    if (split)
      return `${split[1]}.${String(split[2]).padStart(2, '0')}.${String(split[3]).padStart(2, '0')}`;
    const at = new Date(data.at || '');
    if (!Number.isNaN(at.getTime()))
      return `${at.getFullYear()}.${String(at.getMonth() + 1).padStart(2, '0')}.${String(at.getDate()).padStart(2, '0')}`;
  } catch {}
  return fallback;
}

// updaters: { repack, bots } ClientUpdater-like; botsPackage: BotsPackage; control: ServerControl; backup: ServerBackup.
async function runChecks({ root, inspect, control, backup, repack, botsPackage, deep = false }) {
  const checks = [];
  const add = (group, id, state, data = {}, action = '') => checks.push({ group, id, state, data, action });
  const info = inspect(root);

  //By leewheel 2026年11月11日 目录完整性（老大要求）：先看 Server\ 的大件齐不齐，再看旁边的 Client\ 是不是完整客户端。
  // 放在最前面且不随 core.installed 一起 bail：目录摆错时玩家最需要看到的就是这两条。
  try {
    const report = require('./dir-integrity.cjs').checkIntegrity({ server: root, client: path.join(path.dirname(path.resolve(root)), 'Client'), executable: info?.clientExecutable || '' });
    const listOf = side => (side?.problems || []).filter(item => item.severity === 'bad').map(item => item.rel).join('、');
    add('setup', 'layout.server', report.server.ok ? 'ok' : 'bad', { list: listOf(report.server) || '—' });
    add('setup', 'layout.client', report.client.ok ? 'ok' : 'bad', { list: listOf(report.client) || '—' });

    //By leewheel 20261212 客户端补丁档账目体检：hash/block 表规模、清单位置、(listfile) 名字覆盖、头部指针。
    // 治的是「Ladik 里根目录多出一堆 File0000001.xxx」这类病：文件没丢，是归档账目错了，
    // 而且这种档在注入新条目时会被安全门判"清单残缺"整份拒写，越积越乱（patch-B / patch-CS 实弹）。
    // 只读扫描，2 秒内跑完 83 个档；有问题才出现「修复」按钮。
    try {
      const doctor = require('./mpq-doctor.cjs');
      const data = path.join(path.dirname(path.resolve(root)), 'Client', 'Data');
      const list = await doctor.scan(data);
      const bad = list.filter(item => item.state === 'bad');
      const warn = list.filter(item => item.state === 'warn');
      const broken = [...bad, ...warn];
      //By leewheel 20261212 只有真正能就地修的时候才给「修复」按钮：
      // fixable 以前恒为 false（要求档旁有 .listfile.txt），按钮却照样出现，
      // 点下去什么都没做还弹「已修复」——玩家看到的就是"功能无效"。
      const fixable = broken.filter(item => item.fixable).length;
      const stuck = broken.length - fixable;
      const detail = broken.map(item => item.name).slice(0, 5).join('、');
      add('mpq', 'mpq.files', bad.length ? 'bad' : warn.length ? 'warn' : 'ok',
        {
          archives: list.length, bad: bad.length, warn: warn.length, fixable, stuck,
          list: detail || '—',
          stuckText: stuck ? `其中 ${stuck} 个档的问题在索引之外（内容本身坏了），只能重新下载对应的补丁档。` : '',
        },
        fixable ? 'fix:mpq' : '');
    } catch (error) { add('mpq', 'mpq.files', 'info', { error: error.message }); }

    //By leewheel 20261212 登录端口体检：3724 是客户端写死的登录端口，服务端必须能绑上。
    // 2026-12-12 实弹：Windows 把 3721-3820 整段留给了虚拟化/容器服务（WSL2、Hyper-V、Docker），
    // authserver 绑 3724 直接 WSAEACCES 退出，而启动器只看退出码 → 误报"缺运行库或文件损坏"。
    // 这里先读系统保留表（不需要管理员），再真绑一次，能立刻说清是"被保留"还是"能起"。
    try {
      const ports = require('./port-doctor.cjs');
      //By leewheel 20261212 带 root 才能分清"登录服自己占着"和"被外人占着"：
      // 服务运行中时 3724 一定绑不上，老写法把这件事报成"被系统留走了"，检查页常年飘红。
      const rows = await ports.diagnose([3724], { root });
      const bad = rows.filter(row => row.blocked);
      const serving = rows.find(row => row.serving);
      //By leewheel 20261215 bug_228 两种大病分开处置：
      //  · 被 Windows 保留段留走（或没人监听却绑不上）→ 「修复端口」（提权重启网络转换服务，对症）；
      //  · 被另一个程序占着（EADDRINUSE + 外来 PID）→ 「强制关闭占用程序」，
      //    原来一律给「修复端口」，那个提权动作根本结束不了别人，玩家点了就是"修不好"。
      const foreign = bad.find(row => row.pid);
      const checkId = foreign ? 'services.loginPort.taken' : 'services.loginPort';
      add('services', checkId, bad.length ? 'bad' : 'ok',
        {
          port: 3724,
          reserved: bad.length ? (bad[0].reserved || '—') : '',
          code: bad.length ? (bad[0].code || '—') : '',
          serving: !!serving,
          pid: serving ? serving.pid : (foreign ? foreign.pid : 0),
          owner: foreign ? (((foreign.owner || '').split(/[\\/]/).pop()) || '某个程序') : '',
        },
        foreign ? `port-kill:${3724}` : bad.length ? 'fix:ports' : '');
    } catch (error) { add('services', 'services.loginPort', 'info', { port: 3724, error: error.message }); }
  } catch { /* 目录检查失败不影响其它自检项 */ }

  // ---- core
  if (!info.repack) {
    add('core', 'core.installed', 'bad', { missing: info.missing.slice(0, 4).join(', ') }, 'install');
    return checks;
  }
  add('core', 'core.installed', 'ok', { version: installedReleaseLabel(root, info.release || '?') });
  if (repack) {
    try {
      const [installed, release] = await Promise.all([repack.installedState(root), repack.peek()]);
      if (!installed) add('core', 'core.update', 'info', { latest: release.version }, 'check');
      else if (isNewer(installed, release)) add('core', 'core.update', 'warn', { latest: release.version, installed: installed.version }, 'upgrade');
      else add('core', 'core.update', 'ok', { installed: installed.version });
    } catch (error) { add('core', 'core.update', 'info', { error: error.message }); }
    if (deep) {
      try {
        const result = await repack.check(root, { force: true });
        add('core', 'core.files', result.needsUpdate ? 'warn' : 'ok', { files: result.files, removed: result.removed }, result.needsUpdate ? 'repair' : '');
      } catch (error) { add('core', 'core.files', 'info', { error: error.message }); }
    }
  }

  // ---- bots
  //By leewheel 2026-11-03 核心内置机器人（没有独立 CoA Bots 包）时，从 playerbots.conf 固定行读版本展示
  if (!botsPackage) {
    const botVersion = playerbotsConfVersion(root);
    if (botVersion) add('bots', 'bots.version', 'ok', { version: botVersion });
  }
  if (botsPackage) {
    const bots = await botsPackage.info(root);
    if (!bots.installed) add('bots', 'bots.installed', 'info', {}, 'bots-install');
    else {
      add('bots', 'bots.installed', 'ok', { version: bots.version, builtFor: bots.builtFor });
      try {
        const folder = botsPackage.folder(root);
        if (!botsPackage.bots.manifestUrl) throw Object.assign(new Error('updated with the repack'), { skip: true });
        const [installed, release] = await Promise.all([botsPackage.updater.installedState(folder), botsPackage.updater.peek()]);
        if (installed && isNewer(installed, release)) add('bots', 'bots.update', 'warn', { latest: release.version, installed: installed.version }, 'bots-install');
        else if (installed) add('bots', 'bots.update', 'ok', { installed: installed.version });
      } catch (error) { if (!error.skip) add('bots', 'bots.update', 'info', { error: error.message }); }
      // The bot worldserver is built from one exact core: the core's own worldserver must be that one.
      const release = await readJson(path.join(root, botsPackage.bots.folder, 'release.json'));
      const expected = String(release?.originalWorldserverSha256 || '').toLowerCase();
      const coreExe = path.join(root, ...serverLayout(root).world.split('/'));
      if (!expected) add('bots', 'bots.match', 'info', {});
      else if (!fs.existsSync(coreExe)) add('bots', 'bots.match', 'bad', {}, 'repair');
      else add('bots', 'bots.match', (await sha256(coreExe)) === expected ? 'ok' : 'bad', { release: String(release.release || '') }, 'bots-install');
      // The repack's own list (CoA-Bots\manifest.json, written by each release and each update) is the
      // reference: the download channel may hold an older version than the one the repack was updated to.
      const local = deep ? await readJson(path.join(root, botsPackage.bots.folder, 'manifest.json')) : null;
      if (local?.files && typeof local.files === 'object') {
        const bad = [];
        for (const [rel, file] of Object.entries(local.files)) {
          const full = path.join(root, botsPackage.bots.folder, ...rel.split('/'));
          if (!full.startsWith(path.join(root, botsPackage.bots.folder) + path.sep)) continue;
          const stat = await fsp.stat(full).catch(() => null);
          if (!stat || stat.size !== file.bytes || (await sha256(full)) !== String(file.sha256).toLowerCase()) bad.push(rel);
        }
        add('bots', 'bots.files', bad.length ? 'warn' : 'ok', { files: bad.length, list: bad.slice(0, 10), version: String(local.version || '') }, '');
      } else if (deep) {
        try {
          const result = await botsPackage.check(root, { force: true });
          add('bots', 'bots.files', result.needsUpdate ? 'warn' : 'ok', { files: result.files }, result.needsUpdate ? 'bots-install' : '');
        } catch (error) { add('bots', 'bots.files', 'info', { error: error.message }); }
      }
    }
  }

  // ---- services
  const services = control ? await control.status() : [];
  for (const service of services) {
    const state = service.state === 'running' ? 'ok' : service.state === 'foreign' ? 'bad' : 'info';
    //By leewheel 2026年11月8日 「启动」按钮必须只启动这一项服务。
    // 以前 action 一律是 'start'，前端映射到 service-start-all（启动全部）：
    // 玩家点 MySQL 那行，期望的是拉数据库，实际却在等整个世界服启动链路。
    add('services', `service.${service.state === 'foreign' ? 'foreign' : service.state === 'running' ? 'running' : 'stopped'}`, state, { name: service.name, port: service.port, other: service.other || '', variant: service.variant || '', serviceId: service.id }, service.state === 'stopped' ? `service-start:${service.id}` : '');
  }
  const mysql = services.find(service => service.id === 'mysql');
  let own = false;
  if (mysql?.state === 'running' && backup) {
    try { await backup.ready(); own = true; add('services', 'db.own', 'ok'); }
    catch (error) { add('services', 'db.own', 'bad', { error: error.message }); }
  }
  // The known problems of the repacks: settings, files, processes, database.
  await repackChecks({ root, add, services, mysqlQuery: own ? sql => backup.query(sql) : null });

  // ---- database updates, crashes, backups, disk
  const updates = await databaseUpdates(root);
  if (updates) add('health', 'db.updates', updates.failed.length ? 'bad' : 'ok', { applied: updates.applied, failed: updates.failed.join(' | '), at: updates.at });
  const crashList = await crashes(root);
  add('health', 'crashes', crashList.length ? 'warn' : 'ok', { count: crashList.length, last: crashList[0] || 0 }, crashList.length ? 'crashes-archive' : '');
  if (backup) {
    const list = await backup.list().catch(() => []);
    const last = list[0] ? Date.parse(list[0].createdAt) : 0;
    add('health', 'backup.age', !last ? 'warn' : Date.now() - last > 7 * DAY ? 'warn' : 'ok', { at: last, days: last ? Math.floor((Date.now() - last) / DAY) : 0 }, 'backup');
  }
  try {
    const disk = await fsp.statfs(root);
    const free = disk.bavail * disk.bsize;
    add('health', 'disk', free < 5 * 1024 ** 3 ? 'warn' : 'ok', { free });
  } catch {}
  return checks;
}

const summary = checks => ({
  bad: checks.filter(check => check.state === 'bad').length,
  warn: checks.filter(check => check.state === 'warn').length,
  ok: checks.filter(check => check.state === 'ok').length,
  total: checks.length,
});

module.exports = { runChecks, summary, databaseUpdates, updateFailed, crashes, archiveCrashes };
