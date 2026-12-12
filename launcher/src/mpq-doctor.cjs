//By leewheel 20261212 MPQ 体检与修复：客户端补丁档的"账目"检查（不碰内容，只修索引/清单/表规模）
// 为什么需要：archive 的 hash/block 表和 (listfile) 只要有一处对不上，Ladik 这类工具就会把文件显示成
// File0000001.xxx 摆在归档根目录，注入新条目时还会被安全门挡回去，越积越乱（2026-12-12 patch-B 实弹）。
// 判据只认"能不能解开、认不认得出名字、表里有没有指向不存在的块"，不靠 flags 猜。
const fs = require('fs');
const fsp = fs.promises;
const os = require('os');
const path = require('path');

const mpq = require('./mpq-inject.cjs');
const storm = require('./mpq-storm.cjs');

const RESERVED = ['(listfile)', '(attributes)', '(signature)', '(user data)', '(patch_metadata)'];
const DELETED = 0xFFFFFFFE;   // Blizzard 合法删除标记，不是坏槽

// 单档体检：只读，不开写句柄
function diagnose(file) {
  const out = {
    file, name: path.basename(file), bytes: 0, state: 'ok', issues: [], fixable: false,
    hash: 0, blocks: 0, live: 0, deleted: 0, dangling: 0, unnamed: 0, singles: 0, bloat: false, headerBroken: false,
  };
  const archive = mpq.openArchive(file);
  try {
    out.bytes = archive.size;
    out.hash = archive.hashEntries;
    out.blocks = archive.blockEntries;

    const used = new Set();
    for (let i = 0; i < archive.hashEntries; i++) {
      const b = archive.hashTable.readUInt32LE(i * 16 + 12);
      if (b === 0xFFFFFFFF) continue;
      if (b === DELETED) { out.deleted++; continue; }
      if (b >= archive.blockEntries) { out.dangling++; continue; }
      used.add(b);
    }
    out.live = used.size;
    //By leewheel 20261212 表规模判据更正：block 表按"实际文件数"分配、hash 表按"2 的幂容量"分配，
    // 所以 blockEntries < hashEntries 是正常布局，之前拿 live 当基准会冤枉大量好档。
    // 只有 block 表反而超过 hash 表容量，才说明表是坏的。
    out.bloat = out.live > 0 && archive.blockEntries > archive.hashEntries;

    // 单块压缩（原生档几乎不用；内容为 1 字节掩码 + deflate，工具兼容性差）
    for (const b of used) {
      const flags = archive.blockTable.readUInt32LE(b * 16 + 12);
      const size = archive.blockTable.readUInt32LE(b * 16 + 8);
      if (flags & 0x01000000 && size > 0) out.singles++;
    }

    // 名字覆盖度：(listfile) 里的名字能不能把每个活块认领回来
    const reserved = new Set();
    for (const special of RESERVED) {
      const r = mpq.findSlot(archive, special);
      if (r.slot < 0) continue;
      const b = archive.hashTable.readUInt32LE(r.slot * 16 + 12);
      if (b !== 0xFFFFFFFF && b < archive.blockEntries) reserved.add(b);
    }
    const target = new Set([...used].filter(b => !reserved.has(b)));
    const names = readNames(file);
    const claimed = new Set();
    for (const name of names) {
      const r = mpq.findSlot(archive, name);
      if (r.slot < 0) continue;
      const b = archive.hashTable.readUInt32LE(r.slot * 16 + 12);
      if (b === 0xFFFFFFFF || b >= archive.blockEntries || reserved.has(b)) continue;
      claimed.add(b);
    }
    out.unnamed = [...target].filter(b => !claimed.has(b)).length;
    out.names = names.length;

    // 头里的高位块表指针（2026-12-09 / 2026-12-12 实弹：坏值会让整档打不开，客户端报"文件损坏"）
    //By leewheel 20261212 判据精确化：hi 表如果存在就必须紧跟 block 表，所以偏移只能等于
    // blockPos + blockCount*16；"指向档中间"同样是坏值，光判越界会漏（add 一条目后就会踩）。
    const expectedHi = archive.blockPos + archive.blockEntries * 16;
    out.headerBroken = !!archive.hasHigh && archive.hiBlockPos !== 0
      && out.bytes < 4 * 1024 ** 3
      && archive.hiBlockPos !== expectedHi;
  } finally {
    mpq.closeArchive(archive);
  }

  if (out.dangling) out.issues.push('dangling');
  if (out.unnamed) out.issues.push('unnamed');
  if (out.headerBroken) out.issues.push('header');
  //By leewheel 20261212 单块压缩只作提示，不再算"病"：
  // 客户端能正常读（verify intact）、Ladik 也能按名字正常显示，就不该反复弹"修复"。
  // 真正会让工具显示 File0000001.xxx 的是"有块没名字"(unnamed)，不是块格式。
  out.singlesRatio = out.live ? out.singles / out.live : 0;
  if (out.singles >= 8 && out.singlesRatio > 0.25) out.issues.push('singles');
  const bad = out.dangling || out.unnamed || out.headerBroken;
  out.state = bad ? 'bad' : 'ok';
  // 能就地修的两类：名字覆盖不全（要有名字来源）、槽/头部异常（重排表即可）
  out.fixable = !!(out.dangling || out.headerBroken
    || (out.unnamed && candidateNames(file, []).length));
  return out;
}

function readNames(file) {
  try {
    const raw = mpq.readEntry(file, '(listfile)');
    if (!raw) return [];
    return Buffer.from(raw).toString('utf8').split(/\r?\n/).map(s => s.trim()).filter(Boolean);
  } catch { return []; }
}

// 档旁边的清单通道：<档名>.listfile.txt（一行一个档内路径），用来补历史遗留的无名条目
function manifestNames(file) {
  for (const candidate of [`${file}.listfile.txt`, file.replace(/\.mpq$/i, '.listfile.txt')]) {
    try {
      return fs.readFileSync(candidate, 'latin1').split(/\r?\n/).map(s => s.trim()).filter(Boolean);
    } catch { /* 下一处 */ }
  }
  return [];
}

// 扫整个客户端 Data：递归找 .mpq
//By leewheel 20261212 每档之间让出一次事件循环 —— 83 个档连续同步解析会把窗口卡成"未响应"，
// 分片之后单次阻塞降到几十毫秒，进度条也能正常刷新。
async function scan(dir) {
  const files = [];
  const walk = async folder => {
    let entries = [];
    try { entries = await fsp.readdir(folder, { withFileTypes: true }); } catch { return; }
    for (const entry of entries) {
      const full = path.join(folder, entry.name);
      if (entry.isDirectory()) await walk(full);
      else if (/\.mpq$/i.test(entry.name)) files.push(full);
    }
  };
  await walk(dir);
  files.sort();
  const list = [];
  for (const file of files) {
    try { list.push(diagnose(file)); }
    catch (error) { list.push({ file, name: path.basename(file), state: 'warn', issues: ['unreadable'], error: error.message, fixable: false }); }
    await new Promise(resolve => setImmediate(resolve));
  }
  return list;
}

// 候选名字来源：调用方给的名字 + 档旁清单
function candidateNames(file, extra) {
  const out = [];
  const push = value => {
    const text = String(value || '').trim();
    if (text) out.push(text);
  };
  for (const name of (Array.isArray(extra) ? extra : [])) push(name);
  for (const name of manifestNames(file)) push(name);
  return [...new Set(out)];
}

//By leewheel 20261212 导出/回填内部条目：StormLib 重排索引表时会把 (attributes) 的
// 扇区校验表重建为空（实测 44,584 → 8 字节），所以先原样取出、修完原样写回，
// 保证"内容一个字节都不动"。回填走的是 injectFile 写单条目，不重排任何表。
function exportEntry(file, name) {
  try {
    const raw = mpq.readEntry(file, name);
    return raw ? Buffer.from(raw) : null;
  } catch { return null; }
}

function restoreEntry(file, name, buffer) {
  if (!buffer || !buffer.length) return false;
  try {
    const result = mpq.injectFile(file, name, buffer, { compress: true });
    return !!(result && result.ok);
  } catch { return false; }
}

// 单档修复：所有写操作都交给 StormLib（mpqtool 子进程），不占主线程。
// 1) 有块没名字 → rescue 补清单（只补清单 + 重排表，文件数据零搬运）
// 2) 大面积单块压缩 → compact 整档归一化（逐扇区原样搬运）
async function repair(file, { extraNames = [], onLine = () => {} } = {}) {
  const before = diagnose(file);
  const actions = [];
  if (before.state === 'ok') return { ok: true, before, after: before, actions };

  if (!storm.available())
    throw new Error('缺少 mpqtool.exe（StormLib 组件），无法修复 MPQ');

  // 0) 头部高位块表偏移错了：只改 8 字节，条目内容零改动。老版注入器留下的坏档就靠这一步救回。
  if (before.headerBroken) {
    const head = await storm.repairHeader(file);
    if (head.readable === false)
      throw new Error(`${before.name} 修正头部后仍不可读`);
    actions.push('修正头部高位块表偏移（只改 8 字节，文件内容零改动）');
  }

  if (before.unnamed) {
    const names = candidateNames(file, extraNames);
    if (!names.length) {
      actions.push(`跳过补清单：${before.unnamed} 个条目没有名字来源（档旁缺 ${before.name}.listfile.txt）`);
    } else {
      const listFile = path.join(os.tmpdir(), `coa-mpq-names-${process.pid}-${Date.now()}.txt`);
      fs.writeFileSync(listFile, names.join('\r\n') + '\r\n', 'utf8');
      const attributes = exportEntry(file, '(attributes)');
      let result;
      try {
        result = await storm.rescue(file, listFile);
      } finally {
        try { fs.unlinkSync(listFile); } catch { /* 临时文件删不掉不影响结果 */ }
      }
      restoreEntry(file, '(attributes)', attributes);
      if (result.readable === false)
        throw new Error(`${before.name} 补清单之后档不可读`);
      actions.push(`补清单：候选 ${result.candidates} 个，实际登记 ${result.added} 个名字（补后清单 ${result.listedAfter} 条）`);
      if (result.headerFixed) actions.push(result.headerNote || '已修正头部高位块表偏移');
    }
  }

  const after = diagnose(file);
  actions.forEach(onLine);
  return { ok: after.state === 'ok', before, after, actions };
}

async function repairAll(dir, opts = {}) {
  const list = await scan(dir);
  const targets = list.filter(item => item.fixable);
  const results = [];
  for (const item of targets) {
    if (opts.onLine) opts.onLine(`修复 ${item.name}…`);
    try { results.push(await repair(item.file, { onLine: opts.onLine })); }
    catch (error) { results.push({ ok: false, file: item.file, error: error.message }); }
    await new Promise(resolve => setImmediate(resolve));
  }
  return { scanned: list.length, repaired: results.filter(r => r.ok).length, results };
}

//By leewheel 20261212 轻量头部探针：只读 64 字节，毫秒级判断高位块表偏移有没有错。
// 自动救援用它把 83 个档过一遍，不解析表、不读清单，不会卡界面。
function probeHeader(file) {
  try {
    const size = fs.statSync(file).size;
    const fd = fs.openSync(file, 'r');
    let buffer;
    try {
      buffer = Buffer.alloc(64);
      const read = fs.readSync(fd, buffer, 0, 64, 0);
      if (read < 40) return { valid: false, broken: false };
    } finally {
      fs.closeSync(fd);
    }
    if (buffer.toString('latin1', 0, 4) !== 'MPQ\x1A') return { valid: false, broken: false };
    const headerSize = buffer.readUInt32LE(4);
    const blockPos = buffer.readUInt32LE(20);
    const blockCount = buffer.readUInt32LE(28);
    if (headerSize < 40) return { valid: true, broken: false };
    const hi = Number(buffer.readBigUInt64LE(32));
    const expected = blockPos + blockCount * 16;
    const broken = hi !== 0 && size < 4 * 1024 ** 3 && hi !== expected;
    return { valid: true, broken, hi, expected, size };
  } catch {
    return { valid: false, broken: false };
  }
}

// 启动时自动救援：扫客户端 Data，把头部偏移错的档就地归零。
// 这是给"用旧版启动器注入过、整合包打不开"的玩家准备的自救手段：
// 只改 8 字节、不动任何文件内容，失败也不抛给用户（交给检查页显示）。
async function healHeaders(dir) {
  const files = [];
  const walk = async folder => {
    let entries = [];
    try { entries = await fsp.readdir(folder, { withFileTypes: true }); } catch { return; }
    for (const entry of entries) {
      const full = path.join(folder, entry.name);
      if (entry.isDirectory()) await walk(full);
      else if (/\.mpq$/i.test(entry.name)) files.push(full);
    }
  };
  await walk(dir);

  const healed = [];
  if (!storm.available()) return healed;

  for (const file of files) {
    const probe = probeHeader(file);
    if (!probe.valid || !probe.broken) continue;
    try {
      const result = await storm.repairHeader(file);
      if (result.readable) healed.push(path.basename(file));
    } catch { /* 修不了就留给检查页 */ }
  }
  return healed;
}

module.exports = { diagnose, scan, repair, repairAll, probeHeader, healHeaders };

// 命令行入口：node src/mpq-doctor.cjs <客户端Data目录> [--fix]
// 只读体检默认输出一张表；加 --fix 就地修（补清单 + 重建索引表，内容不动）。
if (require.main === module) {
  const dir = process.argv[2];
  const fix = process.argv.includes('--fix');
  if (!dir) {
    console.log('用法：node src/mpq-doctor.cjs <客户端Data目录> [--fix]');
    process.exit(2);
  }
  (async () => {
    if (fix) {
      const r = await repairAll(dir, { onLine: line => console.log('  ' + line) });
      console.log(`修复完成：扫描 ${r.scanned} 个档，成功修复 ${r.repaired} 个`);
      r.results.forEach(item => item.ok ? null : console.log('  失败：' + item.file + '：' + item.error));
    }
    const list = await scan(dir);
    const bad = list.filter(item => item.state !== 'ok');
    console.log(`体检结果：${list.length} 个档，异常 ${bad.length} 个`);
    bad.forEach(item => console.log(`  [${item.state}] ${item.name}：${item.issues.join(',')}（活条目 ${item.live}／块表 ${item.blocks}）`));
    process.exit(bad.length && !fix ? 1 : 0);
  })().catch(error => { console.error(error.message); process.exit(1); });
}
