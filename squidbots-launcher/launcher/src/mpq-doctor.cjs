//By leewheel 20261212 MPQ 体检与修复：客户端补丁档的"账目"检查（不碰内容，只修索引/清单/表规模）
// 为什么需要：archive 的 hash/block 表和 (listfile) 只要有一处对不上，Ladik 这类工具就会把文件显示成
// File0000001.xxx 摆在归档根目录，注入新条目时还会被安全门挡回去，越积越乱（2026-12-12 patch-B 实弹）。
// 判据只认"能不能解开、认不认得出名字、表里有没有指向不存在的块"，不靠 flags 猜。
const fs = require('fs');
const fsp = fs.promises;
const path = require('path');
const os = require('os');

const mpq = require('./mpq-inject.cjs');
const storm = require('./mpq-storm.cjs');
const namePool = require('./mpq-namepool.cjs');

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
  // 能就地修的三类：槽/头部异常（重排表或改 8 字节）、表规模异常（重排表）、
  // 名字覆盖不全（候选池 + 哈希反查把名字定死后并进清单）。
  //By leewheel 20261212 以前这里要求"档旁必须有 .listfile.txt"才算可修，
  // 而真实补丁档旁边从来没有这个文件 —— 结果 fixable 恒为 false，
  // 界面上点了「修复」实际什么都没做（2026-12-12 patch-B 实弹）。
  out.fixable = !!(out.dangling || out.headerBroken || out.bloat || out.unnamed);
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

//By leewheel 20261212 清越界索引槽（dangling 的兜底修法）
// 为什么要有这一步：dangling = hash 表里有槽指向一个并不存在的 block（历史上"删条目只清块标记、
// 没清 hash 索引"留下的垃圾）。工具枚举时把它当活条目列出来，点开却读不出内容。
// 首选修法是 mpq.rebuildTables()（顺带扔掉空洞块），但它要求每个活条目都能配上名字，
// 名字不全时会整份拒绝；兜底就只把这些越界槽标成空闲（0xFFFFFFFF），**块数据一个字节都不动**。
function clearDanglingSlots(file) {
  const archive = mpq.openArchive(file, { writable: true });
  try {
    const limit = archive.blockEntries;
    let cleared = 0;
    for (let i = 0; i < archive.hashEntries; i++) {
      const at = i * 16 + 12;
      const b = archive.hashTable.readUInt32LE(at);
      if (b === 0xFFFFFFFF || b === DELETED || b < limit) continue;
      archive.hashTable.writeUInt32LE(0xFFFFFFFF, at);
      cleared++;
    }
    if (!cleared) return { ok: true, cleared: 0 };
    const raw = mpq.encrypt(archive.hashTable, mpq.HASH_TABLE_KEY);
    fs.writeSync(archive.fd, raw, 0, raw.length, archive.hashPos);
    fs.fsyncSync(archive.fd);
    return { ok: true, cleared };
  } finally {
    mpq.closeArchive(archive);
  }
}
//End By leewheel

//By leewheel 20261212 候选名字池：调用方给的名字 + 档旁清单 + **同目录其它档的 (listfile)**
// 为什么要读别人的清单：patch-B 这类档里"有块没名字"的条目，是旧注入器写完内容却没登记名字留下的，
// 名字本身并没有丢 —— 客户端别处的档里（common.MPQ、patch-A/C/... 甚至上一版同名档）都还写着同一个路径。
// 把这些路径收集起来当候选池，再用哈希撞，就能把名字定死，不用猜。
async function collectCandidateNames(file, extraNames = [], dir = null) {
  const pool = new Set();
  const push = value => {
    const text = String(value || '').replace(/\//g, '\\').trim();
    if (text) pool.add(text);
  };
  for (const name of (Array.isArray(extraNames) ? extraNames : [])) push(name);
  for (const name of manifestNames(file)) push(name);
  //By leewheel 20261212 随包发布的候选池必须一起算：真机实测（COA-RECHECK-PACK）本机 64 个档里
  // 一处都没有这些路径的明文，光靠同目录档永远反查不出来，只有池子里才有。
  for (const name of namePool.names()) push(name);
  if (!dir) return pool;

  const self = path.resolve(file).toLowerCase();
  const files = [];
  const walk = async folder => {
    let entries = [];
    try { entries = await fsp.readdir(folder, { withFileTypes: true }); } catch { return; }
    for (const entry of entries) {
      const full = path.join(folder, entry.name);
      if (entry.isDirectory()) await walk(full);
      else if (/\.mpq$/i.test(entry.name) && path.resolve(full).toLowerCase() !== self) files.push(full);
    }
  };
  await walk(dir);
  for (const other of files) {
    let names = null;
    try { names = mpq.entryList(other); } catch { names = null; }
    for (const name of (names || [])) push(name);
    await new Promise(resolve => setImmediate(resolve));
  }
  return pool;
}

//By leewheel 20261212 名字哈希反查：hash 表每个槽位存着"文件名哈希 A/B"，只要拿候选池里的名字
// 算出同样的两个哈希，就唯一确定这个名字属于这个块（哈希相等 + 落槽一致，不是猜）。
// 返回 [{ name, block }]，一个块只认第一个命中的名字。
async function recoverNames(file, { extraNames = [], dir = null } = {}) {
  const archive = mpq.openArchive(file);
  const targets = new Map();   // block -> { slot, key }
  try {
    const reserved = new Set();
    for (const special of RESERVED) {
      const r = mpq.findSlot(archive, special);
      if (r.blockIndex >= 0 && r.blockIndex !== 0xFFFFFFFF && r.blockIndex < archive.blockEntries) reserved.add(r.blockIndex);
    }
    const named = new Set();
    for (const name of (mpq.entryList(file) || [])) {
      const r = mpq.findSlot(archive, name);
      if (r.blockIndex >= 0 && r.blockIndex !== 0xFFFFFFFF) named.add(r.blockIndex);
    }
    for (let i = 0; i < archive.hashEntries; i++) {
      const b = archive.hashTable.readUInt32LE(i * 16 + 12);
      if (b === 0xFFFFFFFF || b === DELETED || b >= archive.blockEntries) continue;
      if (named.has(b) || reserved.has(b) || targets.has(b)) continue;
      targets.set(b, {
        slot: i,
        key: (archive.hashTable.readUInt32LE(i * 16) >>> 0) + '|' + (archive.hashTable.readUInt32LE(i * 16 + 4) >>> 0),
      });
    }
  } finally {
    mpq.closeArchive(archive);
  }
  if (!targets.size) return { ok: true, names: [], targets: 0, pool: 0 };

  const pool = await collectCandidateNames(file, extraNames, dir);
  const found = [];
  const wanted = new Map();
  for (const [block, info] of targets) wanted.set(info.key, block);
  for (const name of pool) {
    if (!wanted.size) break;
    const key = (mpq.hashString(name, 1) >>> 0) + '|' + (mpq.hashString(name, 2) >>> 0);
    const block = wanted.get(key);
    if (block === undefined) continue;
    wanted.delete(key);
    found.push({ name, block });
  }
  return { ok: true, names: found, targets: targets.size, pool: pool.size };
}
//End By leewheel

// 单档修复：写操作优先交给 StormLib（mpqtool 子进程），表结构类的用本进程的索引重排。
// 1) 头部高位块表偏移错了 → 只改 8 字节
// 2) 有块没名字 → 用候选池 + 哈希反查把名字定死，再并进 (listfile)
// 3) 越界索引槽 / 表规模异常 → 重排 hash/block 两表（块内容零搬运）
async function repair(file, { extraNames = [], dir = null, onLine = () => {} } = {}) {
  const before = diagnose(file);
  const actions = [];
  const fail = [];
  if (before.state === 'ok') return { ok: true, before, after: before, actions, error: '' };

  if (!storm.available())
    throw new Error('缺少 mpqtool.exe（StormLib 组件），无法修复 MPQ');

  // 0) 头部高位块表偏移错了：只改 8 字节，条目内容零改动。老版注入器留下的坏档就靠这一步救回。
  if (before.headerBroken) {
    const head = await storm.repairHeader(file);
    if (head.readable === false)
      throw new Error(`${before.name} 修正头部后仍不可读`);
    actions.push('修正头部高位块表偏移（只改 8 字节，文件内容零改动）');
  }

  // 1) 有块没名字：候选池哈希反查 → 并进 (listfile)。名字来自客户端自己的别的档，不做任何猜测。
  let afterHeader = diagnose(file);
  if (afterHeader.unnamed) {
    const recovered = await recoverNames(file, { extraNames, dir });
    if (!recovered.names.length) {
      //By leewheel 20261213 两条都补上（bug_219：玩家点了修复，只看到"修复不了"）：
      // ① 哈希反查一条都没撞上时，交给 StormLib 的 rescue 再试一遍 —— 它按候选清单逐个真打开一遍，
      //    对哈希表本身有毛病的档比我们在 JS 里算槽位更宽容；
      // ② 报错必须说人话。以前 push 的是内部错误码（listfile-incomplete），玩家看到等于没说。
      let rescued = null;
      try {
        const list = path.join(os.tmpdir(), `coa-rescue-names-${Date.now()}.txt`);
        const names = new Set([...(namePool.names() || []), ...manifestNames(file), ...readNames(file)]);
        fs.writeFileSync(list, [...names].join('\r\n'), 'utf8');
        rescued = await storm.rescue(file, list).catch(error => ({ ok: false, error: error.message }));
        if (rescued && rescued.ok) actions.push(`StormLib 按候选清单实测补名字：登记 ${rescued.rescued ?? rescued.added ?? '若干'} 条（块内容零改动）`);
        try { fs.rmSync(list, { force: true }); } catch { /* 临时清单删不掉不影响结果 */ }
      } catch (error) { rescued = { ok: false, error: error.message }; }
      const left = diagnose(file).unnamed;
      if (!left) {
        // StormLib 补上了，下面不用再报错
      } else {
        fail.push(`这份档里有 ${left} 个文件没有名字，任何已知清单里都找不到（候选池 ${recovered.pool} 条 + StormLib 兜底都没撞上），`
          + `就地补全会把索引写成残缺的，所以没动它。这些名字多半来自更早版本的补丁档，`
          + `只能重新安装一次客户端补丁（更新包里那一份），或者把客户端 Data 目录下的这个档删掉再更新一次。`
          + (rescued && !rescued.ok && rescued.error ? `（StormLib 兜底也没成功：${rescued.error}）` : ''));
      }
    } else {
      const appended = mpq.appendToListfile(file, recovered.names.map(item => item.name));
      if (appended.ok) {
        actions.push(`补名字：候选池 ${recovered.pool} 条里哈希对上 ${recovered.names.length}/${recovered.targets} 个，写回 (listfile) 共 ${appended.total} 条（块内容零改动）`);
      } else {
        //By leewheel 20261213 优先用 error（中文说明），reason 只是内部错误码
        fail.push(`补名字被拒：${appended.error || appended.message || `覆盖不全（${appended.reason || '原因不明'}）`}`);
      }
      const left = diagnose(file).unnamed;
      if (left) fail.push(`补名字后仍有 ${left} 个条目没名字`);
    }
  }

  // 2) 索引表账目错（越界槽 / 表规模异常）：重排 hash/block 两表，块内容零搬运。
  afterHeader = diagnose(file);
  if (afterHeader.dangling || afterHeader.bloat) {
    try {
      const rebuilt = mpq.rebuildTables(file);
      if (rebuilt.ok) {
        actions.push(`重排索引表：活条目 ${rebuilt.live} 个，块表 ${rebuilt.oldBlockEntries} → ${rebuilt.live}，hash 容量 ${rebuilt.oldHashEntries} → ${rebuilt.hashEntries}（块内容零搬运）`);
      } else {
        const fell = clearDanglingSlots(file);
        if (fell.ok && fell.cleared) actions.push(`清掉 ${fell.cleared} 个越界索引槽（块内容零改动；表重排被拒：${rebuilt.message || rebuilt.reason || '原因不明'}）`);
        else fail.push(`索引表没能重排：${rebuilt.message || rebuilt.reason || '原因不明'}`);
      }
    } catch (error) {
      fail.push(`索引表重排出错：${error.message}`);
    }
  }

  const after = diagnose(file);
  actions.forEach(onLine);
  if (after.state !== 'ok' && !fail.length) fail.push(after.issues.join(',') || '未查明原因');
  return { ok: after.state === 'ok', before, after, actions, error: fail.join('；') };
}

async function repairAll(dir, opts = {}) {
  const list = await scan(dir);
  const targets = list.filter(item => item.fixable);
  const results = [];
  for (const item of targets) {
    if (opts.onLine) opts.onLine(`修复 ${item.name}…`);
    try {
      //By leewheel 20261212 修一个档要知道它自己叫什么、在哪个目录 —— 名字反查要读同目录其它档的清单。
      results.push(Object.assign({ file: item.file, name: item.name }, await repair(item.file, { dir, onLine: opts.onLine })));
    } catch (error) {
      results.push({ ok: false, file: item.file, name: item.name, error: error.message, actions: [] });
    }
    await new Promise(resolve => setImmediate(resolve));
  }
  const failed = results.filter(result => !result.ok);
  return {
    scanned: list.length,
    repaired: results.filter(result => result.ok).length,
    fixable: targets.length,
    unrecoverable: list.filter(item => item.state !== 'ok' && !item.fixable).length,
    failed,
    results,
  };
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

module.exports = { diagnose, scan, repair, repairAll, probeHeader, healHeaders, recoverNames };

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
