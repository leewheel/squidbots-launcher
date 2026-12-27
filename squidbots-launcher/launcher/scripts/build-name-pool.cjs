'use strict';
//By leewheel 20261212 生成「文件名候选池」：把客户端各补丁档 (listfile) 里的全部路径收成一份名单，
// 打进启动器 resources（name-pool.txt.gz），给「补丁档修复」做名字反查用。
// 为什么必须随启动器发：档里"有块没名字"的条目，名字只以哈希形式存着，本机客户端若没有别的档
// 还写着同一个路径，就再也查不出来（2026-12-12 实弹：COA-RECHECK-PACK 的 patch-B.MPQ 里 7 个
// Ascension 官方界面文件，除这一份档之外全机没有第二处出现过这些路径）。
// 用法：node scripts/build-name-pool.cjs [客户端Data目录 ...]
// 不给参数时，按仓库相对位置找两个已知客户端；都找不到就保留上次生成的池并正常退出。
const fs = require('node:fs');
const path = require('node:path');
const zlib = require('node:zlib');
const mpq = require('../src/mpq-inject.cjs');

const launcherDir = path.resolve(__dirname, '..');
const out = path.join(launcherDir, 'tools', 'name-pool.txt.gz');

const defaults = [
  path.resolve(launcherDir, '../../../COA-PUBLISH-REPACK/Client/Data'),
  path.resolve(launcherDir, '../../../Client/Game/CoA Client chs/Data'),
];
const dirs = process.argv.slice(2).length ? process.argv.slice(2).map(item => path.resolve(item)) : defaults;

function archivesOf(dir) {
  const files = [];
  const walk = folder => {
    let entries = [];
    try { entries = fs.readdirSync(folder, { withFileTypes: true }); } catch { return; }
    for (const entry of entries) {
      const full = path.join(folder, entry.name);
      if (entry.isDirectory()) walk(full);
      else if (/\.mpq$/i.test(entry.name)) files.push(full);
    }
  };
  walk(dir);
  return files.sort();
}

const seen = new Map();
let archives = 0;
for (const dir of dirs) {
  if (!fs.existsSync(dir)) {
    console.log(`[name-pool] 跳过不存在的目录：${dir}`);
    continue;
  }
  for (const file of archivesOf(dir)) {
    archives++;
    let names = null;
    try { names = mpq.entryList(file); } catch { names = null; }
    for (const raw of (names || [])) {
      const name = String(raw).replace(/\//g, '\\').trim();
      if (!name) continue;
      const key = name.toLowerCase();
      if (!seen.has(key)) seen.set(key, name);
    }
  }
}

if (!archives || seen.size < 1000) {
  console.log(`[name-pool] 没收集到足够的名字（档 ${archives} 个 / 名字 ${seen.size} 条），保留上次生成的池不动`);
  process.exit(0);
}

const list = [...seen.values()].sort();
const raw = Buffer.from(list.join('\n') + '\n', 'utf8');
const gz = zlib.gzipSync(raw, { level: 9 });
fs.mkdirSync(path.dirname(out), { recursive: true });
fs.writeFileSync(out, gz);
console.log(`[name-pool] ${archives} 个档 → ${list.length} 个不重复路径`
  + `（原文 ${(raw.length / 1048576).toFixed(1)} MB，压缩后 ${(gz.length / 1048576).toFixed(1)} MB）→ ${path.relative(launcherDir, out)}`);
