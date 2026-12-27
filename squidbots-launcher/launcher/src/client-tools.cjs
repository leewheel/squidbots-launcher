'use strict';
// Small care tools for the game folder, as players know them from other launchers:
// - copies of WTF/ (settings, key bindings, macros and the addons' SavedVariables), made by hand or
//   automatically before every update and addon install, and put back in one click;
// - emptying Cache/ (the client's local copy of items and creatures, the usual cure for "ghost" items).
const fs = require('node:fs/promises');
const path = require('node:path');

const FOLDER = '.coa-launcher/wtf-backups';
const STAMP = /^\d{8}-\d{6}(-auto)?$/;
const KEEP = 10;

const stamp = () => new Date().toISOString().replace(/[-:]/g, '').replace(/\..+$/, '').replace('T', '-');

async function realDirectory(target) {
  const stat = await fs.lstat(target).catch(() => null);
  if (!stat) return false;
  if (stat.isSymbolicLink() || !stat.isDirectory()) throw new Error(`${path.basename(target)} is not a normal folder; it was left alone.`);
  return true;
}

async function size(folder) {
  let total = 0;
  for (const entry of await fs.readdir(folder, { withFileTypes: true }).catch(() => [])) {
    const target = path.join(folder, entry.name);
    total += entry.isDirectory() ? await size(target) : (await fs.stat(target)).size;
  }
  return total;
}

async function backupSettings(root, { automatic = false } = {}) {
  const source = path.join(root, 'WTF');
  if (!(await realDirectory(source))) return null;
  const name = `${stamp()}${automatic ? '-auto' : ''}`;
  const target = path.join(root, FOLDER, name);
  await fs.cp(source, path.join(target, 'WTF'), { recursive: true, errorOnExist: false, force: true, verbatimSymlinks: true });
  // Only the most recent copies are kept, manual ones before automatic ones.
  const list = await listSettingsBackups(root);
  const extra = list.filter(item => item.automatic).slice(KEEP);
  for (const item of extra) await fs.rm(path.join(root, FOLDER, item.id), { recursive: true, force: true });
  return { id: name, size: await size(target) };
}

async function listSettingsBackups(root) {
  const names = (await fs.readdir(path.join(root, FOLDER)).catch(() => [])).filter(name => STAMP.test(name)).sort().reverse();
  const list = [];
  for (const id of names) list.push({ id, automatic: id.endsWith('-auto'), size: await size(path.join(root, FOLDER, id)) });
  return list;
}

async function restoreSettings(root, id) {
  if (!STAMP.test(String(id))) throw new Error('Unknown backup.');
  const source = path.join(root, FOLDER, id, 'WTF');
  if (!(await realDirectory(source))) throw new Error('This backup no longer exists.');
  const current = await backupSettings(root);
  const target = path.join(root, 'WTF');
  if (await realDirectory(target)) await fs.rm(target, { recursive: true, force: true });
  await fs.cp(source, target, { recursive: true, verbatimSymlinks: true });
  return { restored: id, previous: current?.id || null };
}

//By leewheel 20261213 清缓存必须留下物品名与物品描述的缓存（bug_218）。
// 现场：12-12 的更新带了客户端补丁档，于是更新成功后按 bug_211 的做法把整个 Cache 删掉，
// 玩家进入游戏后幻化收藏整页显示 "Unknown Item"，刚入手的装备提示也是 Unknown —— 但点「应用」能成功。
// 病根：Cache\WDB\<语言>\itemnamecache.wdb 里存的是"物品 ID → 名称"，删掉后客户端要逐条重新问服务端；
// 收藏界面一次摆出四万多个物品，查询队列被塞满，轮到玩家眼前那几十个格子时数据还没回来，
// 客户端就统一渲染成 Unknown Item（LootCollector 的更新记录里也踩过同一个坑：Unknown 行是"排在几千条查询后面"）。
// 这两个 wdb 里只有服务端下发的物品文本，不含任何 DBC 结构，换表不会像其它缓存那样对新表，留着是安全的。
// 真正的隐患（旧 WDB 索引套新 DBC 导致卡「验证成功」）由其余缓存负责，照删不误。
const KEEP_WDB = /^(itemnamecache|itemtextcache)\.wdb$/i;

async function clearCache(root) {
  const target = path.join(root, 'Cache');
  if (!(await realDirectory(target))) return { freed: 0 };
  const total = await size(target);

  // 先把要留的文件挪到 Cache 旁边的暂存目录（同盘 rename，不占内存也不搬字节）
  const stash = path.join(root, '.coa-cache-keep');
  const kept = [];
  const wdb = path.join(target, 'WDB');
  let locales = [];
  try { locales = await fs.readdir(wdb, { withFileTypes: true }); } catch { locales = []; }
  for (const locale of locales) {
    if (!locale.isDirectory()) continue;
    let files = [];
    try { files = await fs.readdir(path.join(wdb, locale.name)); } catch { continue; }
    for (const file of files) {
      if (!KEEP_WDB.test(file)) continue;
      const from = path.join(wdb, locale.name, file);
      const to = path.join(stash, locale.name, file);
      try {
        await fs.mkdir(path.join(stash, locale.name), { recursive: true });
        await fs.rename(from, to);
        kept.push({ locale: locale.name, file });
      } catch { /* 挪不动就不留它，宁可重建也不要因此清不掉缓存 */ }
    }
  }

  let keptBytes = 0;
  for (const item of kept) {
    keptBytes += await fs.stat(path.join(stash, item.locale, item.file)).then(stat => stat.size).catch(() => 0);
  }

  await fs.rm(target, { recursive: true, force: true });

  // 放回去：目录按客户端原本的结构重建，客户端认得出就直接用
  for (const item of kept) {
    const to = path.join(target, 'WDB', item.locale, item.file);
    try {
      await fs.mkdir(path.dirname(to), { recursive: true });
      await fs.rename(path.join(stash, item.locale, item.file), to);
    } catch { /* 放不回去最坏也只是重建缓存 */ }
  }
  await fs.rm(stash, { recursive: true, force: true });

  return { freed: Math.max(0, total - keptBytes), kept: kept.length };
}

module.exports = { backupSettings, listSettingsBackups, restoreSettings, clearCache };
